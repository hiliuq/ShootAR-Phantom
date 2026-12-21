using System.Collections.Generic;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>
	/// LAN arena (scene "Multiplayer"). Builds the whole 3D arena at runtime, renders remote
	/// players from authoritative snapshots, and drives the local player as an input client:
	/// movement + aim go out as PLAYER_POSE, shots as SHOOT_REQUEST, reloads as RELOAD_REQUEST.
	/// Every hit, kill, respawn and the match clock are decided by the host phone (LanServerCore).
	/// This file holds state, world building, avatars, effects, networking and weapon simulation;
	/// PhantomArena.Hud.cs holds the input, HUD and overlay screens.
	/// </summary>
	public partial class PhantomArena : MonoBehaviour
	{
		private const float MoveSpeed = 4.3f;
		private const float DragSensitivity = 0.14f;
		private const float PoseHzNormal = 20f, PoseHzLowEnd = 10f;

		// ---- Session / world ----
		private LanController lan;
		private Transform world;
		private Camera cam;
		private Transform camT;
		private bool leaving;
		private bool entered;

		// ---- Local player ----
		private Vector3 pos;
		private float yaw, pitch;
		private bool posInit;
		private bool wasAlive = true;
		private float poseTimer;
		private float timeLeft;
		private float gyroGain = 0.85f;
		private bool gyroOn;

		// ---- Weapon (client prediction, server authoritative) ----
		private string curWeapon = "";
		private WeaponSpec spec;
		private WeaponViewModel vm;
		private int visMag, visReserve, srvMag = -1, srvReserve = -1;
		private float nextFireAt;
		private bool reloading;
		private float reloadEnd, reloadTotal;
		private float recoilVis, recoilVel;
		private float wallHitSoundAt;

		// ---- Avatars ----
		private class Avatar
		{
			public string Id;
			public GameObject root;
			public Transform body;
			public Transform nameplate;
			public Text nameText;
			public Image hpFill;
			public Color accent;
			public Vector3 targetPos;
			public float targetYaw;
			public bool placed;
			public int team;
		}
		private readonly Dictionary<string, Avatar> avatars = new Dictionary<string, Avatar>();
		private readonly List<string> avatarScratch = new List<string>();

		// ---- Effects ----
		private class TracerFx { public LineRenderer line; public float endAt; public float life; }
		private readonly List<TracerFx> tracers = new List<TracerFx>();
		private class SparkFx { public GameObject go; public float bornAt; public float life; public float size; }
		private readonly List<SparkFx> sparks = new List<SparkFx>();
		private int tracerCursor;
		private Material lineMat;

		// ---- Public accessors for the HUD partial ----
		private bool IsAlive { get { return lan != null && lan.Phase == "playing" && lan.Self != null && lan.Self.Alive; } }

		public static PhantomArena Create(Transform parent) {
			var go = new GameObject("PhantomArena");
			go.transform.SetParent(parent, false);
			var arena = go.AddComponent<PhantomArena>();
			arena.Init();
			return arena;
		}

		private void Init() {
			lan = LanController.Ensure();
			lan.OnNet += HandleNet;
			gyroGain = PlayerPrefs.GetFloat("phantom.gyroGain", 0.85f);
			gyroOn = PlayerPrefs.GetInt("phantom.gyro", SystemInfo.supportsGyroscope ? 1 : 0) == 1;
			BuildWorld();
			BuildHud();
			BuildFx();
			curWeapon = lan.Self != null ? lan.Self.WeaponId : (PhantomSettings.LastWeapon ?? WeaponCatalog.DefaultId);
			EquipViewModel(curWeapon);
			wasAlive = IsAlive;
			if (IsAlive && lan.Self != null) SyncFromServerSpawn(lan.Self.Pos, lan.Self.Yaw);
			PhantomAudio.PlayMusic("bgm_arena");
			ApplyQualitySettings();
			ShowBanner("MATCH LIVE", "ELIMINATE THE OTHER GHOSTS");
			entered = true;
		}

		private void OnDestroy() {
			if (lan != null) lan.OnNet -= HandleNet;
		}

		// ==================================================================
		// World
		// ==================================================================
		private static Color SlotColor(int slot) {
			Color[] c = {
				PhantomTheme.Cyan, PhantomTheme.Hex("FF8A3D"), PhantomTheme.Yellow, PhantomTheme.Purple,
				PhantomTheme.Green, PhantomTheme.Hex("FF5FA2"), PhantomTheme.Hex("7AA2FF"), PhantomTheme.Hex("B8FF5A")
			};
			return c[Mathf.Abs(slot) % c.Length];
		}

		private Color TeamColor(int team) { return (team & 1) == 0 ? PhantomTheme.Cyan : PhantomTheme.Hex("FFB02E"); }

		private Color PlayerColor(int slot, int team) {
			if (lan != null && lan.Mode == "tdm") return TeamColor(team);
			return SlotColor(slot);
		}

		private static Vector3 XZ(float angleDeg, float radius) {
			float a = angleDeg * Mathf.Deg2Rad;
			return new Vector3(Mathf.Sin(a) * radius, 0f, Mathf.Cos(a) * radius);
		}

		private GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 p, Vector3 e, Vector3 s, Color color) {
			var go = GameObject.CreatePrimitive(type);
			go.name = name;
			Collider col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = p;
			go.transform.localEulerAngles = e;
			go.transform.localScale = s;
			var r = go.GetComponent<Renderer>();
			r.material = PhantomMaterials.Get(color);
			r.shadowCastingMode = ShadowCastingMode.Off;
			r.receiveShadows = false;
			return go;
		}

		private void BuildWorld() {
			var w = new GameObject("ArenaWorld");
			world = w.transform;

			// ---- Rendering / ambient ----
			RenderSettings.ambientMode = AmbientMode.Flat;
			RenderSettings.ambientLight = new Color(0.34f, 0.37f, 0.46f);
			RenderSettings.fog = false;

			var lightGo = new GameObject("ArenaSun");
			lightGo.transform.SetParent(world, false);
			lightGo.transform.rotation = Quaternion.Euler(52f, -34f, 0f);
			var light = lightGo.AddComponent<Light>();
			light.type = LightType.Directional;
			light.color = new Color(0.92f, 0.95f, 1f);
			light.intensity = 1.05f;
			light.shadows = LightShadows.None;

			var camGo = new GameObject("ArenaCamera");
			camGo.tag = "MainCamera";
			camGo.transform.SetParent(world, false);
			cam = camGo.AddComponent<Camera>();
			cam.clearFlags = CameraClearFlags.SolidColor;
			cam.backgroundColor = PhantomTheme.Hex("07090E");
			cam.fieldOfView = 72f;
			cam.nearClipPlane = 0.05f;
			cam.farClipPlane = 140f;
			cam.allowMSAA = !PhantomSettings.LowEnd;
			cam.transform.position = new Vector3(0f, Hitboxes.EyeHeight, 0f);
			camT = cam.transform;

			// ---- Floor discs (cylinder: height 2 * scale.y, diameter scale.xz) ----
			Prim(PrimitiveType.Cylinder, "FloorOuterGlow", world, new Vector3(0, -0.075f, 0), Vector3.zero, new Vector3(30.2f, 0.02f, 30.2f), PhantomTheme.Hex("3A100E"));
			Prim(PrimitiveType.Cylinder, "FloorRim", world, new Vector3(0, -0.06f, 0), Vector3.zero, new Vector3(29.6f, 0.04f, 29.6f), PhantomTheme.Hex("0A0B10"));
			Prim(PrimitiveType.Cylinder, "Floor", world, new Vector3(0, -0.05f, 0), Vector3.zero, new Vector3(29.0f, 0.05f, 29.0f), PhantomTheme.Hex("14161D"));

			// Grid lines every 3 m.
			Color grid = PhantomTheme.Hex("20232D");
			for (int i = -4; i <= 4; i++) {
				if (i == 0) continue;
				Prim(PrimitiveType.Cube, "GridX" + i, world, new Vector3(0, 0.003f, i * 3f), Vector3.zero, new Vector3(24.9f, 0.004f, 0.035f), grid);
				Prim(PrimitiveType.Cube, "GridZ" + i, world, new Vector3(i * 3f, 0.003f, 0), Vector3.zero, new Vector3(0.035f, 0.004f, 24.9f), grid);
			}

			// Centre pad.
			Prim(PrimitiveType.Cylinder, "CenterPadRing", world, new Vector3(0, 0.002f, 0), Vector3.zero, new Vector3(5.2f, 0.004f, 5.2f), PhantomTheme.Hex("1B2130"));
			Prim(PrimitiveType.Cylinder, "CenterPad", world, new Vector3(0, 0.004f, 0), Vector3.zero, new Vector3(4.2f, 0.004f, 4.2f), PhantomTheme.Hex("0E1016"));
			Prim(PrimitiveType.Cylinder, "CenterCore", world, new Vector3(0, 0.008f, 0), Vector3.zero, new Vector3(1.1f, 0.008f, 1.1f), PhantomTheme.WithAlpha(PhantomTheme.Accent, 1f));

			// Spawn pads (slot ring radius 9 m, matching Hitboxes.SpawnPosition).
			for (int slot = 0; slot < Hitboxes.SlotCount; slot++) {
				float deg = slot * (360f / Hitboxes.SlotCount);
				Vector3 p = XZ(deg, 9f);
				Color sc = PlayerColor(slot, slot & 1);
				Prim(PrimitiveType.Cylinder, "SpawnPad" + slot, world, new Vector3(p.x, 0.004f, p.z), Vector3.zero, new Vector3(2.2f, 0.004f, 2.2f), sc * 0.55f);
				Prim(PrimitiveType.Cylinder, "SpawnPadIn" + slot, world, new Vector3(p.x, 0.006f, p.z), Vector3.zero, new Vector3(1.5f, 0.004f, 1.5f), PhantomTheme.Hex("0E1016"));
				// Small outward-facing marker tick.
				Vector3 dir = p.normalized;
				Quaternion face = Quaternion.LookRotation(dir, Vector3.up);
				GameObject tick = Prim(PrimitiveType.Cube, "SpawnTick" + slot, world, p + dir * 1.45f + Vector3.up * 0.35f, Vector3.zero, new Vector3(0.16f, 0.7f, 0.16f), sc);
				tick.transform.rotation = face;
				tick.transform.position = new Vector3(p.x + dir.x * 1.45f, 0.35f, p.z + dir.z * 1.45f);
			}

			// Boundary wall segments + neon strip + pillars.
			int segs = 32;
			for (int i = 0; i < segs; i++) {
				float deg = i * (360f / segs);
				Vector3 p = XZ(deg, 14.75f);
				float chord = 2f * 14.75f * Mathf.Sin(Mathf.PI / segs) + 0.05f;
				GameObject wall = Prim(PrimitiveType.Cube, "Wall" + i, world, new Vector3(p.x, 0.45f, p.z), Vector3.zero, new Vector3(chord, 0.9f, 0.22f), PhantomTheme.Hex("1A1D27"));
				wall.transform.rotation = Quaternion.Euler(0f, deg, 0f);
				Color strip = (i % 8 < 4) ? PhantomTheme.Accent : PhantomTheme.Cyan;
				GameObject neon = Prim(PrimitiveType.Cube, "WallNeon" + i, world, new Vector3(p.x, 0.92f, p.z), Vector3.zero, new Vector3(chord, 0.05f, 0.2f), PhantomTheme.WithAlpha(strip, 1f));
				neon.transform.rotation = Quaternion.Euler(0f, deg, 0f);
			}
			for (int i = 0; i < 16; i++) {
				float deg = i * 22.5f + 11.25f;
				Vector3 p = XZ(deg, 14.9f);
				Prim(PrimitiveType.Cube, "Pillar" + i, world, new Vector3(p.x, 2.9f, p.z), Vector3.zero, new Vector3(0.72f, 5.8f, 0.72f), PhantomTheme.Hex("1C2029"));
				Color cap = (i % 2 == 0) ? PhantomTheme.Accent : PhantomTheme.Hex("2BB7D6");
				Prim(PrimitiveType.Cube, "PillarCap" + i, world, new Vector3(p.x, 5.86f, p.z), Vector3.zero, new Vector3(0.9f, 0.18f, 0.9f), cap);
				Prim(PrimitiveType.Cube, "PillarBand" + i, world, new Vector3(p.x, 1.3f, p.z), Vector3.zero, new Vector3(0.78f, 0.08f, 0.78f), cap);
			}

			// Four gate banners (unlit slabs with accent top) at cardinal directions.
			for (int i = 0; i < 4; i++) {
				float deg = i * 90f;
				Vector3 p = XZ(deg, 14.55f);
				GameObject gate = Prim(PrimitiveType.Cube, "Gate" + i, world, new Vector3(p.x, 3.6f, p.z), Vector3.zero, new Vector3(3.6f, 0.22f, 0.34f), i % 2 == 0 ? PhantomTheme.Accent : PhantomTheme.Cyan);
				gate.transform.rotation = Quaternion.Euler(0f, deg, 0f);
				Vector3 gp = XZ(deg, 14.55f);
				Vector3 gt = new Vector3(Mathf.Cos(deg * Mathf.Deg2Rad), 0f, -Mathf.Sin(deg * Mathf.Deg2Rad));
				Prim(PrimitiveType.Cube, "GatePostA" + i, world, new Vector3(gp.x + gt.x * 1.85f, 1.8f, gp.z + gt.z * 1.85f), Vector3.zero, new Vector3(0.26f, 3.6f, 0.26f), PhantomTheme.Hex("262B38"));
				Prim(PrimitiveType.Cube, "GatePostB" + i, world, new Vector3(gp.x - gt.x * 1.85f, 1.8f, gp.z - gt.z * 1.85f), Vector3.zero, new Vector3(0.26f, 3.6f, 0.26f), PhantomTheme.Hex("262B38"));
			}
		}

		// ==================================================================
		// Avatars
		// ==================================================================
		private Avatar BuildAvatar(LanPlayer p) {
			var av = new Avatar { Id = p.Id, accent = PlayerColor(p.Slot, p.Team), team = p.Team };
			GameObject root = new GameObject("Avatar_" + p.Name);
			root.transform.SetParent(world, false);
			av.root = root;
			var body = new GameObject("Body").transform;
			body.SetParent(root.transform, false);
			av.body = body;

			Color suit = PhantomTheme.Hex("1E212B");
			Color dark = PhantomTheme.Hex("101218");
			Color accent = av.accent;
			// Legs
			Prim(PrimitiveType.Cube, "LegL", body, new Vector3(-0.13f, 0.4f, 0f), Vector3.zero, new Vector3(0.17f, 0.8f, 0.22f), dark);
			Prim(PrimitiveType.Cube, "LegR", body, new Vector3(0.13f, 0.4f, 0f), Vector3.zero, new Vector3(0.17f, 0.8f, 0.22f), dark);
			// Torso
			Prim(PrimitiveType.Cube, "Torso", body, new Vector3(0f, 1.02f, 0f), Vector3.zero, new Vector3(0.46f, 0.56f, 0.26f), suit);
			Prim(PrimitiveType.Cube, "ChestStrip", body, new Vector3(0f, 1.14f, 0.135f), Vector3.zero, new Vector3(0.30f, 0.07f, 0.02f), accent);
			Prim(PrimitiveType.Cube, "Belt", body, new Vector3(0f, 0.76f, 0f), Vector3.zero, new Vector3(0.48f, 0.07f, 0.28f), accent);
			// Arms
			Prim(PrimitiveType.Cube, "ArmL", body, new Vector3(-0.32f, 1.17f, 0.02f), new Vector3(-18f, 0f, 0f), new Vector3(0.11f, 0.52f, 0.13f), suit);
			Prim(PrimitiveType.Cube, "ArmR", body, new Vector3(0.32f, 1.2f, 0.14f), new Vector3(-58f, 0f, 0f), new Vector3(0.11f, 0.50f, 0.13f), suit);
			// Head + visor
			Prim(PrimitiveType.Sphere, "Head", body, new Vector3(0f, 1.62f, 0f), Vector3.zero, new Vector3(0.34f, 0.36f, 0.34f), dark);
			Prim(PrimitiveType.Cube, "Visor", body, new Vector3(0f, 1.64f, 0.15f), Vector3.zero, new Vector3(0.26f, 0.07f, 0.05f), accent);
			Prim(PrimitiveType.Cube, "ShoulderL", body, new Vector3(-0.27f, 1.32f, 0f), Vector3.zero, new Vector3(0.14f, 0.10f, 0.24f), accent);
			Prim(PrimitiveType.Cube, "ShoulderR", body, new Vector3(0.27f, 1.32f, 0f), Vector3.zero, new Vector3(0.14f, 0.10f, 0.24f), accent);
			// Weapon held forward-right.
			Prim(PrimitiveType.Cube, "Gun", body, new Vector3(0.22f, 1.28f, 0.42f), Vector3.zero, new Vector3(0.07f, 0.12f, 0.5f), PhantomTheme.Hex("2C303B"));
			Prim(PrimitiveType.Cube, "GunTip", body, new Vector3(0.22f, 1.30f, 0.68f), Vector3.zero, new Vector3(0.05f, 0.05f, 0.08f), accent);

			// World-space nameplate + health bar.
			var npGo = new GameObject("Nameplate", typeof(RectTransform), typeof(Canvas));
			npGo.transform.SetParent(root.transform, false);
			var npCanvas = npGo.GetComponent<Canvas>();
			npCanvas.renderMode = RenderMode.WorldSpace;
			npCanvas.worldCamera = cam;
			npCanvas.sortingOrder = 5;
			var npRt = (RectTransform)npGo.transform;
			npRt.sizeDelta = new Vector2(360f, 96f);
			npRt.localScale = Vector3.one * 0.0042f;
			npRt.localPosition = new Vector3(0f, 2.16f, 0f);
			npRt.localRotation = Quaternion.identity;
			av.nameplate = npRt;
			av.nameText = PhantomUI.Label(npRt, "Name", p.Name, 40, accent, PhantomTheme.Bold, TextAnchor.LowerCenter);
			PhantomUI.Place(av.nameText.rectTransform, 0.5f, 1f, 0f, -2f, 360f, 48f);
			Color border = new Color(accent.r, accent.g, accent.b, 0.9f);
			var bar = PhantomUI.Panel(npRt, "Bar", PhantomTheme.Hex("0A0B10"), border, true, 2f);
			PhantomUI.Place(bar, 0.5f, 0f, 0f, 10f, 300f, 22f);
			var fill = PhantomUI.Img(bar, "Fill", PhantomTheme.Solid, accent);
			fill.rectTransform.anchorMin = new Vector2(0, 0);
			fill.rectTransform.anchorMax = new Vector2(1, 1);
			fill.rectTransform.pivot = new Vector2(0, 0.5f);
			fill.rectTransform.offsetMin = new Vector2(3, 3);
			fill.rectTransform.offsetMax = new Vector2(-3, -3);
			av.hpFill = fill;

			av.targetPos = p.Pos;
			av.targetYaw = p.Yaw;
			root.transform.position = p.Pos;
			root.transform.rotation = Quaternion.Euler(0f, p.Yaw, 0f);
			av.placed = true;
			return av;
		}

		private void UpdateAvatars(float dt) {
			if (lan == null) return;
			List<LanPlayer> list = lan.Players;
			float k = 1f - Mathf.Exp(-dt * 16f);
			for (int i = 0; i < list.Count; i++) {
				LanPlayer p = list[i];
				if (p.Id == lan.SelfId) continue;
				Avatar av;
				if (!avatars.TryGetValue(p.Id, out av)) {
					av = BuildAvatar(p);
					avatars[p.Id] = av;
				}
				bool show = p.Alive;
				if (av.root.activeSelf != show) av.root.SetActive(show);
				if (!show) { av.targetPos = p.Pos; continue; }
				// Snap on respawn/teleport, otherwise smooth.
				if ((av.targetPos - p.Pos).sqrMagnitude > 16f) {
					av.root.transform.position = p.Pos;
					av.root.transform.rotation = Quaternion.Euler(0f, p.Yaw, 0f);
				}
				av.targetPos = p.Pos;
				av.targetYaw = p.Yaw;
				Transform rt = av.root.transform;
				rt.position = Vector3.Lerp(rt.position, av.targetPos, k);
				float curYaw = rt.eulerAngles.y;
				float y = Mathf.LerpAngle(curYaw, av.targetYaw, k);
				rt.rotation = Quaternion.Euler(0f, y, 0f);
				if (av.nameplate != null && camT != null) av.nameplate.rotation = camT.rotation;
				if (av.hpFill != null) av.hpFill.rectTransform.localScale = new Vector3(Mathf.Clamp01(p.Health / 100f), 1f, 1f);
			}
			// Remove avatars for players who left the room.
			avatarScratch.Clear();
			foreach (var kv in avatars) {
				if (lan.GetPlayer(kv.Key) == null || kv.Key == lan.SelfId) avatarScratch.Add(kv.Key);
			}
			for (int i = 0; i < avatarScratch.Count; i++) {
				Avatar av = avatars[avatarScratch[i]];
				if (av.root != null) Destroy(av.root);
				avatars.Remove(avatarScratch[i]);
			}
		}

		// ==================================================================
		// Effects: tracers, impacts
		// ==================================================================
		private void BuildFx() {
			lineMat = PhantomMaterials.Line;
			for (int i = 0; i < 16; i++) {
				var go = new GameObject("Tracer" + i);
				go.transform.SetParent(world, false);
				var lr = go.AddComponent<LineRenderer>();
				lr.material = lineMat;
				lr.positionCount = 2;
				lr.useWorldSpace = true;
				lr.startWidth = 0.045f;
				lr.endWidth = 0.02f;
				lr.numCapVertices = 0;
				lr.alignment = LineAlignment.View;
				lr.textureMode = LineTextureMode.Stretch;
				lr.shadowCastingMode = ShadowCastingMode.Off;
				lr.receiveShadows = false;
				lr.enabled = false;
				tracers.Add(new TracerFx { line = lr, endAt = 0f, life = 0.12f });
			}
		}

		private void SpawnTracer(Vector3 a, Vector3 b, Color color, float life = 0.12f) {
			if (tracers.Count == 0) return;
			TracerFx t = null;
			for (int i = 0; i < tracers.Count; i++) {
				if (!tracers[i].line.enabled) { t = tracers[i]; break; }
			}
			if (t == null) { tracerCursor = (tracerCursor + 1) % tracers.Count; t = tracers[tracerCursor]; }
			t.line.enabled = true;
			t.life = life;
			t.endAt = Time.unscaledTime + life;
			t.line.SetPosition(0, a);
			t.line.SetPosition(1, b);
			t.line.startColor = color;
			t.line.endColor = color;
		}

		private void SpawnSpark(Vector3 p, Color color, float size) {
			if (sparks.Count > 40) return;
			GameObject go = Prim(PrimitiveType.Sphere, "Spark", world, p, Vector3.zero, Vector3.one * size, color);
			sparks.Add(new SparkFx { go = go, bornAt = Time.unscaledTime, life = 0.16f, size = size });
		}

		private void UpdateFx(float dt) {
			float now = Time.unscaledTime;
			for (int i = 0; i < tracers.Count; i++) {
				TracerFx t = tracers[i];
				if (!t.line.enabled) continue;
				float left = (t.endAt - now) / Mathf.Max(0.01f, t.life);
				if (left <= 0f) { t.line.enabled = false; continue; }
				Color c = t.line.startColor;
				c.a = Mathf.Clamp01(left);
				t.line.endColor = c;
			}
			for (int i = sparks.Count - 1; i >= 0; i--) {
				SparkFx s = sparks[i];
				float age = (now - s.bornAt) / s.life;
				if (age >= 1f || s.go == null) { if (s.go != null) Destroy(s.go); sparks.RemoveAt(i); continue; }
				s.go.transform.localScale = Vector3.one * Mathf.Lerp(s.size, s.size * 0.15f, age);
			}
		}

		private static bool TryVec3(object o, out Vector3 v) {
			v = Vector3.zero;
			var list = Json.AsList(o);
			if (list == null || list.Count < 3) return false;
			double x = Json.GetDouble(Json.Obj("v", list[0]), "v", double.NaN);
			double y = Json.GetDouble(Json.Obj("v", list[1]), "v", double.NaN);
			double z = Json.GetDouble(Json.Obj("v", list[2]), "v", double.NaN);
			if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z)) return false;
			v = new Vector3((float)x, (float)y, (float)z);
			return true;
		}

		private void DrawShotRays(Dictionary<string, object> p) {
			var rays = Json.AsList(p.ContainsKey("rays") ? p["rays"] : null);
			if (rays == null || spec == null) return;
			Color col = PhantomMaterials.MuzzleColorFor(spec.MuzzleStyle);
			Vector3 start = camT.position + camT.forward * 0.55f - camT.up * 0.14f + camT.right * 0.20f;
			bool playedWall = false;
			float now = Time.unscaledTime;
			for (int i = 0; i < rays.Count; i++) {
				var d = Json.AsDict(rays[i]);
				if (d == null) continue;
				string hit = Json.GetString(d, "hit", "arena");
				Vector3 point;
				if (!TryVec3(d.ContainsKey("point") ? d["point"] : null, out point)) continue;
				float dist = Vector3.Distance(start, point);
				if (dist < 0.5f) continue;
				if (hit == "player") {
					SpawnTracer(start, point, PhantomTheme.Hex("FFE27A"), 0.10f);
					SpawnSpark(point, PhantomTheme.Hex("FFB02E"), 0.16f);
				}
				else {
					SpawnTracer(start, point, new Color(col.r, col.g, col.b, 0.65f), 0.09f);
					SpawnSpark(point, col, 0.09f);
					if (!playedWall && now - wallHitSoundAt > 0.06f) {
						playedWall = true; wallHitSoundAt = now;
						PhantomAudio.PlayAux("impact_wall", 0.45f);
					}
				}
			}
		}

		// ==================================================================
		// Network events
		// ==================================================================
		private void HandleNet(string type, NetMessage m) {
			Dictionary<string, object> p = m.Payload ?? new Dictionary<string, object>();
			float now = Time.unscaledTime;
			if (type == NetProtocol.MatchStart) {
				// Rematch launched without leaving arena (host pressed Rematch).
				if (resultOpen || pauseOpen || pickerOpen) CloseAllOverlays();
				string wid = lan.Self != null ? lan.Self.WeaponId : curWeapon;
				if (wid != curWeapon) EquipViewModel(wid);
				reloading = false;
				nextFireAt = 0f;
				wasAlive = true;
				if (lan.Self != null) SyncFromServerSpawn(lan.Self.Pos, lan.Self.Yaw);
				ShowBanner("REMATCH LIVE", "ELIMINATE THE OTHER GHOSTS");
			}
			else if (type == NetProtocol.PlayerRespawned) {
				if (Json.GetString(p, "playerId", "") == lan.SelfId) {
					Vector3 rp; float ryaw = 0f;
					if (TryVec3(p.ContainsKey("pos") ? p["pos"] : null, out rp)) SyncFromServerSpawn(rp, Json.GetFloat(p, "yaw", yaw));
					else if (lan.Self != null) SyncFromServerSpawn(lan.Self.Pos, ryaw);
					reloading = false;
					nextFireAt = 0f;
					ResyncAmmo();
					if (gyroOn && SystemInfo.supportsGyroscope) Input.gyro.enabled = true;
				}
			}
			else if (type == NetProtocol.ShotResult) {
				DrawShotRays(p);
			}
			else if (type == NetProtocol.HitConfirmed) {
				bool killed = Json.GetBool(p, "killed", false);
				bool head = Json.GetBool(p, "headshot", false);
				int hits = Json.GetInt(p, "hits", 0);
				FlashHitmarker(killed, head);
				if (killed) { /* kill_confirm handled on PLAYER_ELIMINATED for the killer */ }
				else if (head) PhantomAudio.PlayAux("hitmarker", 0.9f, 1.35f);
				else if (hits > 0) PhantomAudio.PlayAux("hit_target", 0.8f, 1f);
				if (PhantomSettings.Vibration && hits > 0) { try { Handheld.Vibrate(); } catch (System.Exception) { } }
			}
			else if (type == NetProtocol.HealthUpdate) {
				if (m.PlayerId == lan.SelfId) {
					FlashDamage();
					if (!Json.GetBool(p, "killed", false)) PhantomAudio.PlayAux("hit_armor", 0.55f);
				}
			}
			else if (type == NetProtocol.AmmoUpdate) {
				ResyncAmmo();
			}
			else if (type == NetProtocol.ReloadConfirmed) {
				reloading = true;
				reloadTotal = Mathf.Max(0.1f, Json.GetFloat(p, "reloadTime", spec != null ? spec.ReloadTime : 1.5f));
				reloadEnd = now + reloadTotal + 0.12f;
				ResyncAmmo();
			}
			else if (type == NetProtocol.WeaponChanged) {
				if (m.PlayerId == lan.SelfId) {
					string wid = Json.GetString(p, "weaponId", "");
					if (wid.Length > 0) {
						EquipViewModel(wid);
						reloading = false;
						ResyncAmmo();
						if (pickerOpen) ClosePicker();
						WeaponSpec ws = WeaponCatalog.Get(wid);
						ShowToast("LOADOUT: " + (ws != null ? ws.Name.ToUpperInvariant() : wid));
					}
				}
			}
			else if (type == NetProtocol.PlayerEliminated) {
				string victimId = Json.GetString(p, "victimId", "");
				string victimName = Json.GetString(p, "victimName", "?");
				string killerName = Json.GetString(p, "killerName", "?");
				string killerId = Json.GetString(p, "killerId", "");
				bool head = Json.GetBool(p, "headshot", false);
				string wid = Json.GetString(p, "weaponId", "");
				PushFeed(killerName, victimName, head, killerId == lan.SelfId);
				if (victimId == lan.SelfId) {
					WeaponSpec kw = WeaponCatalog.Get(wid);
					deathKillerText = killerName + "  ·  " + (kw != null ? kw.Name : wid) + (head ? "  ·  HEADSHOT" : "");
					reloading = false;
					FlashDamage();
				}
			}
			else if (type == NetProtocol.Error) {
				string code = Json.GetString(p, "code", "");
				string msg = Json.GetString(p, "message", code);
				if (code == "cooldown" || code == "reloading" || code == "already_reloading" || code == "dead") {
					// Out-of-sync prediction: resync quietly.
					if (code == "reloading") ResyncAmmo();
				}
				else if (code == "empty_magazine" || code == "low_ammo") {
					ResyncAmmo();
					ShowToast(msg);
				}
				else if (code == "cannot_change_while_alive" || code == "weapon_not_allowed" || code == "magazine_full" || code == "no_reserve" || code == "not_in_match") {
					ShowToast(msg);
				}
			}
			else if (type == NetProtocol.MatchEnd) {
				BuildResultOverlay();
			}
			else if (type == NetProtocol.ServerShutdown) {
				ShowToast("HOST CLOSED THE ROOM");
			}
		}

		private void SyncFromServerSpawn(Vector3 p, float y) {
			pos = new Vector3(p.x, 0f, p.z);
			yaw = y;
			pitch = 0f;
			posInit = true;
			poseTimer = 0f;
			recoilVis = 0f; recoilVel = 0f;
		}

		private void ResyncAmmo() {
			if (lan == null) return;
			LanPlayer self = lan.Self;
			if (self == null) return;
			srvMag = self.Mag; srvReserve = self.Reserve;
			visMag = Mathf.Max(0, self.Mag); visReserve = Mathf.Max(0, self.Reserve);
		}

		private void EquipViewModel(string weaponId) {
			WeaponSpec ws = WeaponCatalog.Get(weaponId);
			if (ws == null) ws = WeaponCatalog.Get(WeaponCatalog.DefaultId);
			curWeapon = ws.Id;
			spec = ws;
			if (vm != null) { Destroy(vm.gameObject); vm = null; }
			if (camT != null) {
				vm = WeaponViewModel.Attach(camT, ws.Id, 0.95f);
				vm.SetLowEnd(PhantomSettings.LowEnd);
			}
			PhantomSettings.LastWeapon = ws.Id;
		}

		private void ApplyQualitySettings() {
			bool low = PhantomSettings.LowEnd;
			Application.targetFrameRate = low ? 30 : 60;
			QualitySettings.vSyncCount = low ? 0 : 1;
			if (cam != null) cam.allowMSAA = !low;
			if (vm != null) vm.SetLowEnd(low);
		}

		// ==================================================================
		// Weapon simulation (requests only; the host validates everything)
		// ==================================================================
		private void StartReload() {
			if (!IsAlive || reloading || spec == null || !posInit || overlayBlocksPlay) return;
			if (visMag >= spec.Magazine) { ShowToast("MAGAZINE FULL"); return; }
			if (visReserve <= 0) {
				PhantomAudio.PlayAux("empty_click", 0.8f);
				ShowToast("NO RESERVE AMMO");
				return;
			}
			reloading = true;
			reloadTotal = Mathf.Max(0.1f, spec.ReloadTime);
			reloadEnd = Time.unscaledTime + reloadTotal + 0.12f;
			lan.SendReload();
			PhantomAudio.PlayReload(spec.Id);
		}

		private void TryShoot() {
			if (!IsAlive || reloading || spec == null || !posInit || overlayBlocksPlay) return;
			float now = Time.unscaledTime;
			if (now < nextFireAt) return;
			int rounds = spec.IsBurst ? Mathf.Max(1, spec.BurstCount) : 1;
			if (visMag < rounds) {
				if (visReserve > 0) StartReload();
				else { PhantomAudio.PlayAux("empty_click", 0.8f); nextFireAt = now + 0.25f; }
				return;
			}
			float cycle = spec.IsBurst
				? Mathf.Max(1f / Mathf.Max(0.05f, spec.FireRate), rounds * spec.BurstInterval + 0.10f)
				: Mathf.Max(0.05f, 1f / Mathf.Max(0.05f, spec.FireRate));
			nextFireAt = now + cycle + 0.012f;
			Vec3 d = WeaponCatalog.AimDirection(yaw, pitch);
			lan.SendShoot(new Vector3(d.X, d.Y, d.Z));
			visMag = Mathf.Max(0, visMag - rounds);
			PhantomAudio.PlayWeaponFire(spec.Id, 1f);
			if (vm != null) vm.Fire(Mathf.Clamp(spec.Recoil / 4.5f, 0.25f, 1.6f));
			recoilVis = Mathf.Min(7f, recoilVis + spec.Recoil * 0.22f + 0.25f);
			if (PhantomSettings.Vibration) { try { Handheld.Vibrate(); } catch (System.Exception) { } }
		}

		private void LeaveToMenu(bool toLobby) {
			if (leaving) return;
			leaving = true;
			PhantomMainMenu.PendingScreen = toLobby ? "lobby" : "";
			if (!toLobby && lan != null) {
				lan.Leave();
			}
			SceneManager.LoadScene(0);
		}

		// ==================================================================
		// Per-frame world tick (input comes from PhantomArena.Hud.cs)
		// ==================================================================
		private void TickArena(float dt) {
			if (lan == null) return;
			float now = Time.unscaledTime;
			bool alive = IsAlive;
			LanPlayer self = lan.Self;

			// Local match clock ticks smoothly between snapshots (each snapshot overwrites it).
			if (lan.Phase == "playing") lan.MatchEndsIn = Mathf.Max(0f, lan.MatchEndsIn - dt);
			timeLeft = Mathf.Max(0f, lan.MatchEndsIn);

			if (wasAlive && !alive && lan.Phase == "playing") reloading = false;
			if (!wasAlive && alive && posInit) deathKillerText = "";
			wasAlive = alive;

			// Reload timer.
			if (reloading && now >= reloadEnd) reloading = false;

			// Keep the local weapon id in sync with snapshots/lobby choices.
			if (self != null && !string.IsNullOrEmpty(self.WeaponId) && self.WeaponId != curWeapon && (lan.Phase != "playing" || !alive)) {
				EquipViewModel(self.WeaponId);
			}

			UpdateAvatars(dt);
			UpdateFx(dt);

			// Camera.
			if (camT != null) {
				recoilVis = Mathf.SmoothDamp(recoilVis, 0f, ref recoilVel, 0.10f, 100f, dt);
				float bob = (movingNow && alive) ? Mathf.Sin(Time.unscaledTime * 9.5f) * 0.028f : 0f;
				Vector3 eye = new Vector3(pos.x, Hitboxes.EyeHeight + bob, pos.z);
				camT.position = eye;
				camT.rotation = Quaternion.Euler(-(pitch + recoilVis), yaw, 0f);
				if (vm != null) {
					vm.gameObject.SetActive(alive);
					vm.SetSway(Time.unscaledTime * (movingNow ? 1.5f : 0.35f));
					if (reloading && reloadTotal > 0f) vm.SetReloading(1f - Mathf.Clamp01((reloadEnd - now) / (reloadTotal + 0.12f)));
					else vm.SetReloading(0f);
				}
			}
		}
	}
}
