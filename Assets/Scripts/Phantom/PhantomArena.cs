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

		// ---- AR Camera ----
		private WebCamTexture arCamTex;
		private RawImage arCamImage;
		private AspectRatioFitter arCamFitter;
		private Canvas arCamCanvas;
		private bool arCamRequested;
		private int arCamFailFrames;

		// ---- Non-ARCore motion tracking (PDR / compass / GPS) ----
		private float stepLowPass = 1f;
		private float stepCooldown;
		private int stepCount;
		private float compassYawOffset;
		private bool compassOffsetReady;
		private float lastLookAt;
		private float gpsLastLat, gpsLastLon;
		private bool gpsHasFix;
		private double gpsLastTs;
		private bool locationStarted;

		// ---- Camera colour-vest / motion aim assist ----
		private readonly float[] camPrevLum = new float[25];
		private readonly float[] camCurLum = new float[25];
		private bool camSamplesReady;
		private float camSampleAt;
		private float motionAssist;
		private float vestAssist;

		// ---- CTF flags ----
		private readonly Dictionary<int, GameObject> flagObjs = new Dictionary<int, GameObject>();
		private readonly Dictionary<int, Text> flagLabels = new Dictionary<int, Text>();

		// ---- AR Ammo / Supply Boxes ----
		private readonly Dictionary<string, GameObject> ammoBoxObjs = new Dictionary<string, GameObject>();
		private readonly List<string> ammoBoxScratch = new List<string>();
		private string nearestBoxId = "";
		private string nearestBoxKind = "ammo";
		private float nearestBoxDist = 999f;
		private bool reticleOnTarget;
		private float lastPickupToastShownAt;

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
		private bool gyroAttitudeReady;
		private float gyroYawOffset;
		private float gyroPitchOffset;
		private float rollPeek;          // -1..1 lateral lean from phone roll
		private int zoomLevel = 1;       // 1x | 2x | 4x digital scope zoom
		private float lastSafeWarnAt = -10f;
		private Mesh cachedCrateMesh;
		private GadgetSystem gadgets;
		private SoloDirector soloDir;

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
		private float lastEnemyRevealAt = -10f;
		private float fireFlashAt = -10f;
		private bool matchRecorded;

		// ---- Host-only hitbox debug ----
		private bool debugHitboxes;
		private Material debugLineMat;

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
			public float animPhase;
			public float animSpeed;
			public GameObject skelRoot;
			public LineRenderer[] skelLines;
			public Transform[] jointDots;
			public Vector3[] boneBuf;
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
			debugHitboxes = PhantomSettings.DebugHitboxes;
			lastLookAt = Time.unscaledTime;
			if (PhantomSettings.Torch) PhantomTorch.SetSafe(true);
			BuildWorld();
			BuildHud();
			BuildFx();
			if (PhantomSettings.Gps) StartLocationTracking();
			PhantomBle.StartBeaconScan();
			gadgets = gameObject.AddComponent<GadgetSystem>();
			gadgets.OnFlashDetonated = delegate(Vector3 detPos) {
				if (lan != null) lan.SendFlashBang(detPos);
			};
			soloDir = gameObject.AddComponent<SoloDirector>();
			curWeapon = lan.Self != null ? lan.Self.WeaponId : (PhantomSettings.LastWeapon ?? WeaponCatalog.DefaultId);
			if (!ProgressionStore.IsWeaponUnlocked(curWeapon)) {
				curWeapon = ProgressionStore.NormalizeEquipped(curWeapon);
				PhantomSettings.LastWeapon = curWeapon;
			}
			EquipViewModel(curWeapon);
			wasAlive = IsAlive;
			if (IsAlive && lan.Self != null) SyncFromServerSpawn(lan.Self.Pos, lan.Self.Yaw);
			PhantomAudio.PlayMusic("bgm_arena");
			ApplyQualitySettings();
			ShowBanner("TRẬN ĐẤU BẮT ĐẦU", "HẠ GỤC TẤT CẢ ĐỐI THỦ");
			entered = true;
		}

		private void OnDestroy() {
			if (lan != null) lan.OnNet -= HandleNet;
			StopArCamera();
			StopLocationTracking();
			PhantomBle.StopScan();
			PhantomTorch.Set(false);
		}

		// ==================================================================
		// AR Camera Background (rear WebCamTexture passthrough)
		// ==================================================================
		private void BuildArCameraBackground() {
#if UNITY_2018_3_OR_NEWER && UNITY_ANDROID && !UNITY_EDITOR
			if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera)) {
				if (!arCamRequested) {
					arCamRequested = true;
					UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera);
				}
			}
#endif
			var cgo = new GameObject("ArCameraCanvas", typeof(Canvas), typeof(CanvasScaler));
			cgo.transform.SetParent(world, false);
			arCamCanvas = cgo.GetComponent<Canvas>();
			arCamCanvas.renderMode = RenderMode.ScreenSpaceCamera;
			arCamCanvas.worldCamera = cam;
			arCamCanvas.planeDistance = 120f;
			arCamCanvas.sortingOrder = -100;

			var rgo = new GameObject("ArCameraFeed", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
			rgo.transform.SetParent(cgo.transform, false);
			var rt = (RectTransform)rgo.transform;
			rt.anchorMin = Vector2.zero;
			rt.anchorMax = Vector2.one;
			rt.offsetMin = Vector2.zero;
			rt.offsetMax = Vector2.zero;

			arCamImage = rgo.GetComponent<RawImage>();
			arCamImage.color = Color.white;
			arCamImage.raycastTarget = false;
			arCamFitter = rgo.GetComponent<AspectRatioFitter>();
			arCamFitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
			arCamFitter.aspectRatio = 16f / 9f;

			TryStartArCamera();
		}

		private void TryStartArCamera() {
			if (arCamTex != null) return;
#if UNITY_2018_3_OR_NEWER && UNITY_ANDROID && !UNITY_EDITOR
			if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera)) return;
#elif UNITY_ANDROID && !UNITY_EDITOR
			// Unity 2018.2 has no UnityEngine.Android.Permission API; the bootstrap requests
			// camera access through the legacy authorization path and WebCamTexture.Play()
			// triggers the native Android 6+ camera permission prompt as a fallback.
			if (!arCamRequested) {
				arCamRequested = true;
				try {
					if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
						Application.RequestUserAuthorization(UserAuthorization.WebCam);
				} catch (System.Exception) { }
			}
#endif
			WebCamDevice[] devices = WebCamTexture.devices;
			if (devices == null || devices.Length == 0) {
				if (arCamImage != null) arCamImage.color = PhantomTheme.PhBg;
				return;
			}
			string picked = devices[0].name;
			for (int i = 0; i < devices.Length; i++) {
				if (!devices[i].isFrontFacing) { picked = devices[i].name; break; }
			}
			bool lowRes = PhantomSettings.LowEnd || (lan != null && lan.LowEnd);
			int camFps = (!lowRes && PhantomSettings.HighRefresh && PhantomSettings.DisplayHz >= 89) ? 60 : 30;
			arCamTex = lowRes
				? new WebCamTexture(picked, 640, 480, 24)
				: new WebCamTexture(picked, 1280, 720, camFps);
			arCamTex.Play();
			if (arCamImage != null) {
				arCamImage.texture = arCamTex;
				arCamImage.color = Color.white;
			}
		}

		private void UpdateArCamera() {
			if (arCamTex == null) { TryStartArCamera(); return; }
			if (arCamImage == null || arCamTex.width <= 16) return;
			float ratio = (float)arCamTex.width / Mathf.Max(1f, arCamTex.height);
			if (arCamFitter != null) arCamFitter.aspectRatio = ratio;
			float scaleY = arCamTex.videoVerticallyMirrored ? -1f : 1f;
			arCamImage.rectTransform.localEulerAngles = new Vector3(0f, 0f, -arCamTex.videoRotationAngle);
			arCamImage.rectTransform.localScale = new Vector3(1f, scaleY, 1f);
		}

		private void StopArCamera() {
			if (arCamTex != null) {
				if (arCamTex.isPlaying) arCamTex.Stop();
				Destroy(arCamTex);
				arCamTex = null;
			}
		}

		// ==================================================================
		// AR Ammo Boxes (synced from server)
		// ==================================================================
		private Mesh LoadCrateMesh() {
			if (cachedCrateMesh != null) return cachedCrateMesh;
			Mesh m = Resources.Load<Mesh>("LightWarsPrivate/Models/crate");
			if (m == null) {
				GameObject pf = Resources.Load<GameObject>("LightWarsPrivate/Models/crate");
				if (pf != null) {
					var mf = pf.GetComponentInChildren<MeshFilter>(true);
					if (mf != null) m = mf.sharedMesh;
				}
			}
			cachedCrateMesh = m;
			return m;
		}

		/// <summary>Red first-aid case like the reference photo: open lid with white cross, handle, latches and supplies inside.</summary>
		private void BuildMedkitVisual(Transform root) {
			Color red = PhantomTheme.Hex("C1272D");
			Color redDark = PhantomTheme.Hex("9E1F24");
			Color white = PhantomTheme.Hex("F2F2F3");
			Color steel = PhantomTheme.PhText3;
			Color inner = PhantomTheme.Hex("7E161B");
			// Base case
			Prim(PrimitiveType.Cube, "CaseBase", root, new Vector3(0f, -0.04f, 0f), Vector3.zero, new Vector3(0.62f, 0.20f, 0.44f), red);
			Prim(PrimitiveType.Cube, "CaseInner", root, new Vector3(0f, 0.065f, 0f), Vector3.zero, new Vector3(0.56f, 0.02f, 0.38f), inner);
			Prim(PrimitiveType.Cube, "BaseTrimTop", root, new Vector3(0f, 0.055f, 0f), Vector3.zero, new Vector3(0.64f, 0.025f, 0.46f), redDark);
			// White cross on the front face
			Prim(PrimitiveType.Cube, "CrossV", root, new Vector3(0f, -0.04f, 0.225f), Vector3.zero, new Vector3(0.09f, 0.15f, 0.012f), white);
			Prim(PrimitiveType.Cube, "CrossH", root, new Vector3(0f, -0.04f, 0.225f), Vector3.zero, new Vector3(0.19f, 0.06f, 0.012f), white);
			// Open lid hinged at the back edge, leaning back ~105 degrees
			var lidPivot = new GameObject("LidPivot").transform;
			lidPivot.SetParent(root, false);
			lidPivot.localPosition = new Vector3(0f, 0.06f, -0.22f);
			lidPivot.localEulerAngles = new Vector3(-105f, 0f, 0f);
			Prim(PrimitiveType.Cube, "Lid", lidPivot, new Vector3(0f, 0.02f, 0.22f), Vector3.zero, new Vector3(0.62f, 0.045f, 0.44f), red);
			// White cross inside the lid (facing forward when open)
			Prim(PrimitiveType.Cube, "LidCrossV", lidPivot, new Vector3(0f, -0.008f, 0.22f), Vector3.zero, new Vector3(0.13f, 0.012f, 0.24f), white);
			Prim(PrimitiveType.Cube, "LidCrossH", lidPivot, new Vector3(0f, -0.008f, 0.22f), Vector3.zero, new Vector3(0.30f, 0.012f, 0.11f), white);
			// Handle on the front top edge: two posts + grip bar
			Prim(PrimitiveType.Cylinder, "HandlePostL", root, new Vector3(-0.13f, -0.015f, 0.24f), new Vector3(0f, 0f, 0f), new Vector3(0.03f, 0.035f, 0.03f), redDark);
			Prim(PrimitiveType.Cylinder, "HandlePostR", root, new Vector3(0.13f, -0.015f, 0.24f), new Vector3(0f, 0f, 0f), new Vector3(0.03f, 0.035f, 0.03f), redDark);
			Prim(PrimitiveType.Cylinder, "HandleBar", root, new Vector3(0f, 0.01f, 0.265f), new Vector3(0f, 0f, 90f), new Vector3(0.035f, 0.15f, 0.035f), red);
			// Steel latches
			Prim(PrimitiveType.Cube, "LatchL", root, new Vector3(-0.20f, 0.045f, 0.23f), Vector3.zero, new Vector3(0.07f, 0.05f, 0.02f), steel);
			Prim(PrimitiveType.Cube, "LatchR", root, new Vector3(0.20f, 0.045f, 0.23f), Vector3.zero, new Vector3(0.07f, 0.05f, 0.02f), steel);
			// Supplies inside: bottles, bandage roll, small box
			Prim(PrimitiveType.Cylinder, "BottleA", root, new Vector3(-0.18f, 0.12f, -0.08f), Vector3.zero, new Vector3(0.07f, 0.09f, 0.07f), white);
			Prim(PrimitiveType.Cylinder, "BottleACap", root, new Vector3(-0.18f, 0.185f, -0.08f), Vector3.zero, new Vector3(0.05f, 0.03f, 0.05f), redDark);
			Prim(PrimitiveType.Cylinder, "BottleB", root, new Vector3(-0.05f, 0.115f, -0.10f), Vector3.zero, new Vector3(0.065f, 0.08f, 0.065f), white);
			Prim(PrimitiveType.Cylinder, "BottleBCap", root, new Vector3(-0.05f, 0.17f, -0.10f), Vector3.zero, new Vector3(0.045f, 0.028f, 0.045f), steel);
			Prim(PrimitiveType.Cylinder, "BandageRoll", root, new Vector3(0.16f, 0.11f, 0.02f), new Vector3(90f, 0f, 0f), new Vector3(0.11f, 0.07f, 0.11f), white);
			Prim(PrimitiveType.Cube, "SupplyBox", root, new Vector3(0.12f, 0.105f, -0.11f), new Vector3(0f, 18f, 0f), new Vector3(0.16f, 0.05f, 0.10f), white);
			Prim(PrimitiveType.Cube, "SupplyBoxCross", root, new Vector3(0.12f, 0.132f, -0.11f), new Vector3(0f, 18f, 0f), new Vector3(0.07f, 0.006f, 0.025f), red);
		}

		private GameObject BuildAmmoBoxVisual(string id, string kind, Vector3 p) {
			var root = new GameObject("SupplyBox_" + id);
			root.transform.SetParent(world, false);
			root.transform.position = new Vector3(p.x, 0.32f, p.z);

			Color crate = PhantomTheme.PhSurface4;
			Color band = PhantomTheme.Yellow;
			Color glow = PhantomTheme.PhOk;
			if (kind == "shield") { crate = PhantomTheme.PhSurface4; band = PhantomTheme.Cyan; glow = PhantomTheme.Cyan; }
			else if (kind == "medkit") { crate = PhantomTheme.PhSurface5; band = PhantomTheme.Danger; glow = PhantomTheme.Green; }
			else if (kind == "uav") { crate = PhantomTheme.PhSurface5; band = PhantomTheme.Yellow; glow = PhantomTheme.Purple; }
			else if (kind == "flash") { crate = PhantomTheme.PhSurface4; band = PhantomTheme.PhWarn; glow = PhantomTheme.PhWarn; }

			// Dedicated models: red first-aid case (medkit) and loose stun grenade (flash).
			if (kind == "medkit") {
				BuildMedkitVisual(root.transform);
			}
			else if (kind == "flash") {
				var fg = GadgetSystem.BuildFlashbangVisual();
				fg.transform.SetParent(root.transform, false);
				fg.transform.localScale = Vector3.one * 2.0f;
				fg.transform.localPosition = new Vector3(0f, 0.02f, 0f);
				fg.transform.localEulerAngles = new Vector3(90f, 0f, 0f); // lying on its side
			}

			Mesh crateMesh = (kind == "medkit" || kind == "flash") ? null : LoadCrateMesh();
			if (crateMesh != null) {
				var mg = new GameObject("LightWarsCrate");
				mg.transform.SetParent(root.transform, false);
				var mf = mg.AddComponent<MeshFilter>();
				mf.sharedMesh = crateMesh;
				var mr = mg.AddComponent<MeshRenderer>();
				Shader sh = Shader.Find("Standard");
				if (sh == null) sh = Shader.Find("Sprites/Default");
				if (sh == null) sh = PhantomMaterials.Unlit;
				var mat = new Material(sh);
				if (mat.HasProperty("_Color")) mat.color = crate;
				if (mat.HasProperty("_EmissionColor")) {
					mat.EnableKeyword("_EMISSION");
					mat.SetColor("_EmissionColor", glow * 0.45f);
				}
				mr.material = mat;
				mr.shadowCastingMode = ShadowCastingMode.Off;
				mr.receiveShadows = false;
				Bounds b = crateMesh.bounds;
				float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
				float sc = maxDim > 1e-4f ? 0.56f / maxDim : 0.25f;
				mg.transform.localScale = Vector3.one * sc;
				mg.transform.localPosition = -b.center * sc;
			}
			else if (kind != "medkit" && kind != "flash") {
				Prim(PrimitiveType.Cube, "Crate", root.transform, Vector3.zero, Vector3.zero, new Vector3(0.46f, 0.30f, 0.32f), crate);
				Prim(PrimitiveType.Cube, "Band", root.transform, new Vector3(0f, 0.02f, 0f), Vector3.zero, new Vector3(0.48f, 0.07f, 0.34f), band);
				Prim(PrimitiveType.Cube, "TopLatch", root.transform, new Vector3(0f, 0.17f, 0f), Vector3.zero, new Vector3(0.18f, 0.05f, 0.12f), glow);
			}
			Prim(PrimitiveType.Cylinder, "GroundRing", root.transform, new Vector3(0f, -0.30f, 0f), Vector3.zero, new Vector3(0.75f, 0.015f, 0.75f), glow);
			// Contact shadow disc grounds the 3D crate on the real floor (no tall X-ray beacon).
			Prim(PrimitiveType.Cylinder, "ContactShadow", root.transform, new Vector3(0f, -0.31f, 0f), Vector3.zero, new Vector3(0.68f, 0.005f, 0.56f), new Color(0f, 0f, 0f, 0.45f));
			return root;
		}

		private void UpdateAmmoBoxes(float dt) {
			if (lan == null) return;
			if (lan.LastPickupToastAt > lastPickupToastShownAt && !string.IsNullOrEmpty(lan.LastPickupToast)) {
				lastPickupToastShownAt = lan.LastPickupToastAt;
				ShowToast(lan.LastPickupToast);
			}
			float t = Time.unscaledTime;
			nearestBoxId = "";
			nearestBoxKind = "ammo";
			nearestBoxDist = 999f;
			foreach (var kv in lan.AmmoBoxes) {
				string kind;
				if (!lan.AmmoBoxKinds.TryGetValue(kv.Key, out kind)) kind = "ammo";
				GameObject go;
				if (!ammoBoxObjs.TryGetValue(kv.Key, out go) || go == null) {
					go = BuildAmmoBoxVisual(kv.Key, kind, kv.Value);
					ammoBoxObjs[kv.Key] = go;
				}
				float bob = 0.34f + Mathf.Sin(t * 2.6f + kv.Value.x) * 0.07f;
				go.transform.position = new Vector3(kv.Value.x, bob, kv.Value.z);
				go.transform.Rotate(0f, 45f * dt, 0f, Space.World);

				float dx = pos.x - kv.Value.x;
				float dz = pos.z - kv.Value.z;
				float d = Mathf.Sqrt(dx * dx + dz * dz);
				// Server-authoritative proximity reveal: only show crate when physically near it.
				bool visible = d <= LanServerCore.SupplyRevealRadius;
				if (go.activeSelf != visible) go.SetActive(visible);
				if (d < nearestBoxDist) {
					nearestBoxDist = d;
					nearestBoxId = kv.Key;
					nearestBoxKind = kind;
				}
			}
			PhantomBle.UpdateFallbackProximity(nearestBoxKind, nearestBoxDist);
			ammoBoxScratch.Clear();
			foreach (var kv in ammoBoxObjs) {
				if (!lan.AmmoBoxes.ContainsKey(kv.Key)) ammoBoxScratch.Add(kv.Key);
			}
			for (int i = 0; i < ammoBoxScratch.Count; i++) {
				string key = ammoBoxScratch[i];
				if (ammoBoxObjs[key] != null) Destroy(ammoBoxObjs[key]);
				ammoBoxObjs.Remove(key);
			}
		}

		// ==================================================================
		// Non-ARCore tracking: step counting (PDR), compass, optional GPS
		// ==================================================================
		private void UpdateTracking(float dt, bool alive) {
			// --- Shake-to-reload + pedometer step pulse ---
			if (!alive || !posInit) { stepLowPass = 1f; return; }
			Vector3 acc = Input.acceleration;
			float mag = acc.magnitude;
			stepLowPass = Mathf.Lerp(stepLowPass, mag, Mathf.Clamp01(dt * 11f));
			stepCooldown -= dt;
			if (stepCooldown <= 0f && mag > 1.34f && stepLowPass < mag) {
				stepCooldown = 0.30f;
				stepCount++;
				// Real-world step dead-reckoning using height-derived stride (0.58–0.83m per step).
				if (PhantomSettings.Pdr) {
					float yr = yaw * Mathf.Deg2Rad;
					float playerH = (lan != null && lan.Self != null) ? lan.Self.Height : Hitboxes.DefaultPlayerHeight;
					float stride = Mathf.Clamp(playerH * 0.415f, 0.58f, 0.83f);
					float stepLen = movingNow ? stride * 0.32f : stride * 0.85f;
					Vector3 np = pos + new Vector3(Mathf.Sin(yr), 0f, Mathf.Cos(yr)) * stepLen;
					np.y = 0f;
					pos = np;
					poseTimer = Mathf.Min(poseTimer, 0.03f);
				}
				// Vigorous shake reloads the current weapon (when not full and not already reloading).
				if (PhantomSettings.ShakeReload && mag > 2.35f && !reloading && spec != null && visMag < spec.Magazine && visReserve > 0) {
					StartReload();
					ShowToast("LẮC ĐIỆN THOẠI ĐỂ NẠP ĐẠN");
				}
			}
		}

		private void UpdateCompass(float dt, bool canPlay) {
			if (!canPlay || !PhantomSettings.Compass) { compassOffsetReady = false; return; }
			try {
				if (!Input.compass.enabled) Input.compass.enabled = true;
				float heading = Input.compass.trueHeading;
				if (float.IsNaN(heading) || heading < 0f) return;
				if (!compassOffsetReady) {
					compassOffsetReady = true;
					compassYawOffset = yaw - heading;
					return;
				}
				// Only gently nudge heading when the player is not actively dragging/gyro aiming.
				if (!gyroOn && Time.unscaledTime - lastLookAt > 0.6f) {
					float target = compassYawOffset + heading;
					yaw = Mathf.LerpAngle(yaw, target, Mathf.Clamp01(dt * 1.6f));
				}
			}
			catch (System.Exception) { }
		}

		private void StartLocationTracking() {
			locationStarted = true;
#if UNITY_2018_3_OR_NEWER && UNITY_ANDROID && !UNITY_EDITOR
			try {
				if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.ACCESS_FINE_LOCATION"))
					UnityEngine.Android.Permission.RequestUserPermission("android.permission.ACCESS_FINE_LOCATION");
			} catch (System.Exception) { }
#endif
			try {
				if (!Input.location.isEnabledByUser) { ShowToast("GPS ĐANG TẮT TRÊN THIẾT BỊ"); return; }
				if (Input.location.status == LocationServiceStatus.Stopped) Input.location.Start(2f, 0.5f);
			}
			catch (System.Exception) { }
		}

		private void StopLocationTracking() {
			if (!locationStarted) return;
			locationStarted = false;
			try { Input.location.Stop(); } catch (System.Exception) { }
		}

		private void UpdateGps(float dt, bool canPlay) {
			if (!PhantomSettings.Gps || !locationStarted || !canPlay) return;
			try {
				if (Input.location.status != LocationServiceStatus.Running) return;
				LocationInfo d = Input.location.lastData;
				if (d.timestamp == gpsLastTs || d.timestamp <= 0.0) return;
				gpsLastTs = d.timestamp;
				// Require a reasonably accurate fix (< 15 m) before applying displacement.
				if (d.horizontalAccuracy > 15f || d.horizontalAccuracy < 0f) return;
				if (!gpsHasFix) {
					gpsHasFix = true; gpsLastLat = d.latitude; gpsLastLon = d.longitude; return;
				}
				double dLat = d.latitude - gpsLastLat;
				double dLon = d.longitude - gpsLastLon;
				gpsLastLat = d.latitude; gpsLastLon = d.longitude;
				double metersN = dLat * 111320.0;
				double metersE = dLon * 111320.0 * System.Math.Cos(d.latitude * System.Math.PI / 180.0);
				double dist = System.Math.Sqrt(metersN * metersN + metersE * metersE);
				if (dist < 0.6 || dist > 25.0) return; // ignore jitter & teleport jumps
				Vector3 np = pos + new Vector3((float)metersE, 0f, (float)metersN);
				np.y = 0f;
				pos = np;
				poseTimer = Mathf.Min(poseTimer, 0.04f);
			}
			catch (System.Exception) { }
		}

		// ==================================================================
		// Colour-vest / motion aim assist (samples AR camera without ARCore)
		// ==================================================================
		private void UpdateAimAssist() {
			if (overlayBlocksPlay) { motionAssist = 0f; vestAssist = 0f; camSamplesReady = false; return; }
			if (!PhantomSettings.AimAssist || arCamTex == null || !arCamTex.isPlaying || arCamTex.width <= 16 || arCamTex.height <= 16) {
				motionAssist = 0f; vestAssist = 0f; camSamplesReady = false; return;
			}
			float now = Time.unscaledTime;
			if (now < camSampleAt) return;
			camSampleAt = now + (PhantomSettings.LowEnd ? 0.40f : 0.30f);
			Color32[] px;
			try { px = arCamTex.GetPixels32(); }
			catch (System.Exception) { return; }
			if (px == null) return;
			int w = arCamTex.width, h = arCamTex.height;
			int sx = Mathf.Clamp((int)(w * 0.30f), 2, w - 3);
			int ex = Mathf.Clamp((int)(w * 0.70f), 2, w - 3);
			int sy = Mathf.Clamp((int)(h * 0.28f), 2, h - 3);
			int ey = Mathf.Clamp((int)(h * 0.72f), 2, h - 3);
			int idx = 0, vivid = 0;
			for (int gy = 0; gy < 5; gy++) {
				int y = sy + (ey - sy) * gy / 4;
				for (int gx = 0; gx < 5; gx++) {
					int x = sx + (ex - sx) * gx / 4;
					Color32 c = px[y * w + x];
					float r = c.r / 255f, g = c.g / 255f, b = c.b / 255f;
					float maxc = Mathf.Max(r, Mathf.Max(g, b));
					float minc = Mathf.Min(r, Mathf.Min(g, b));
					camCurLum[idx++] = 0.299f * r + 0.587f * g + 0.114f * b;
					float sat = maxc > 0.05f ? (maxc - minc) / maxc : 0f;
					if (sat > 0.42f && maxc > 0.26f) vivid++;
				}
			}
			if (camSamplesReady) {
				float diff = 0f;
				for (int i = 0; i < 25; i++) diff += Mathf.Abs(camCurLum[i] - camPrevLum[i]);
				diff /= 25f;
				motionAssist = Mathf.Lerp(motionAssist, Mathf.Clamp01((diff - 0.030f) * 11f), 0.55f);
			}
			else camSamplesReady = true;
			for (int i = 0; i < 25; i++) camPrevLum[i] = camCurLum[i];
			vestAssist = Mathf.Lerp(vestAssist, Mathf.Clamp01((vivid / 25f - 0.16f) * 1.9f), 0.45f);
		}

		private float AimAssistStrength { get { return PhantomSettings.AimAssist ? Mathf.Max(vestAssist, motionAssist * 0.85f) : 0f; } }

		private Vec3 ApplyAimAssist(Vec3 dir) {
			float assist = AimAssistStrength;
			if (assist <= 0.04f || lan == null) return dir;
			LanPlayer self = lan.Self;
			if (self == null) return dir;
			Vec3 eye = Hitboxes.EyeFor(new Vec3(pos.x, 0f, pos.z), self.Height);
			Vec3 bestDir = dir;
			float bestAng = 999f;
			foreach (var op in lan.Players) {
				if (op.Id == lan.SelfId || !op.Alive) continue;
				if ((lan.Mode == "tdm" || lan.Mode == "ctf" || lan.Mode == "infection") && op.Team == self.Team) continue;
				float sc = Hitboxes.ScaleForHeight(op.Height);
				Vec3 aimAt = new Vec3(op.Pos.x, op.Pos.y + 1.20f * sc, op.Pos.z);
				Vec3 to = aimAt - eye;
				float l = to.Length();
				if (l < 0.5f) continue;
				Vec3 nd = to / l;
				float dot = Mathf.Clamp(Vec3.Dot(dir, nd), -1f, 1f);
				float ang = Mathf.Acos(dot) * Mathf.Rad2Deg;
				if (ang < bestAng) { bestAng = ang; bestDir = nd; }
			}
			float cone = 5.5f + 4.5f * assist;
			if (bestAng > cone) return dir;
			float k = Mathf.Clamp01((1f - bestAng / cone) * (0.22f + 0.26f * assist));
			return new Vec3(dir.X + (bestDir.X - dir.X) * k, dir.Y + (bestDir.Y - dir.Y) * k, dir.Z + (bestDir.Z - dir.Z) * k).Normalized();
		}

		private void SetArAnchor() {
			yaw = 0f;
			pitch = 0f;
			compassOffsetReady = false;
			PhantomSettings.ArAnchorYaw = 0f;
			if (SystemInfo.supportsGyroscope && gyroOn) Input.gyro.enabled = true;
			PhantomSettings.Save();
			ShowToast("ĐÃ ĐẶT GỐC AR");
			PhantomAudio.PlayUi("ui_click");
		}

		// ==================================================================
		// CTF flags (world visuals synced from server snapshots)
		// ==================================================================
		private GameObject BuildFlagVisual(int team) {
			var root = new GameObject("Flag_" + team);
			root.transform.SetParent(world, false);
			Color col = TeamColor(team);
			Prim(PrimitiveType.Cylinder, "Pole", root.transform, new Vector3(0f, 1.15f, 0f), Vector3.zero, new Vector3(0.055f, 1.15f, 0.055f), PhantomTheme.PhText4);
			Prim(PrimitiveType.Cube, "Banner", root.transform, new Vector3(0.34f, 1.82f, 0f), Vector3.zero, new Vector3(0.68f, 0.44f, 0.045f), col);
			Prim(PrimitiveType.Cylinder, "Base", root.transform, new Vector3(0f, 0.025f, 0f), Vector3.zero, new Vector3(1.25f, 0.025f, 1.25f), PhantomTheme.WithAlpha(col, 1f));
			return root;
		}

		private void UpdateFlags() {
			if (lan == null) return;
			bool ctf = lan.Mode == "ctf";
			for (int t = 0; t < 2; t++) {
				GameObject go;
				if (!flagObjs.TryGetValue(t, out go) || go == null) {
					if (!ctf) continue;
					go = BuildFlagVisual(t);
					flagObjs[t] = go;
				}
				if (go.activeSelf != ctf) go.SetActive(ctf);
				if (!ctf) continue;
				LanFlag f = lan.Flags[t];
				float bob = f.AtHome ? Mathf.Sin(Time.unscaledTime * 2.2f + t) * 0.035f : 0f;
				go.transform.position = new Vector3(f.Pos.x, bob, f.Pos.z);
			}
		}

		// ==================================================================
		// Host-only hitbox debug wireframes (10-part boxes, height-scaled)
		// ==================================================================
		private void OnRenderObject() {
			if (!debugHitboxes || lan == null || cam == null || Camera.current != cam) return;
			if (debugLineMat == null) {
				Shader sh = Shader.Find("Hidden/Internal-Colored");
				if (sh == null) return;
				debugLineMat = new Material(sh);
				debugLineMat.hideFlags = HideFlags.HideAndDontSave;
				debugLineMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
				debugLineMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
				debugLineMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
				debugLineMat.SetInt("_ZWrite", 0);
				debugLineMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
			}
			if (!debugLineMat.SetPass(0)) return;
			GL.PushMatrix();
			GL.LoadProjectionMatrix(cam.projectionMatrix);
			GL.modelview = cam.worldToCameraMatrix;
			GL.Begin(GL.LINES);
			foreach (var p in lan.Players) {
				if (!p.Alive) continue;
				float sc = Hitboxes.ScaleForHeight(p.Height);
				Vector3 feet = new Vector3(p.Pos.x, p.Pos.y, p.Pos.z);
				Quaternion rot = Quaternion.Euler(0f, p.Yaw, 0f);
				for (int i = 0; i < Hitboxes.Defs.Length; i++) {
					HitboxDef h = Hitboxes.Defs[i];
					Color col;
					switch (h.Kind) {
						case HitboxKind.Head: col = PhantomTheme.Danger; break;
						case HitboxKind.Torso: col = PhantomTheme.Cyan; break;
						case HitboxKind.ArmLeft: case HitboxKind.ArmRight: col = PhantomTheme.Yellow; break;
						default: col = PhantomTheme.Green; break;
					}
					GL.Color(col);
					Vector3 c = feet + rot * (new Vector3(h.Center.X, h.Center.Y, h.Center.Z) * sc);
					if (h.IsSphere) DrawDebugSphere(c, h.HalfExtents.X * sc, rot);
					else DrawDebugBox(c, new Vector3(h.HalfExtents.X, h.HalfExtents.Y, h.HalfExtents.Z) * sc, rot);
				}
			}
			GL.End();
			GL.PopMatrix();
		}

		private static void DrawDebugBox(Vector3 c, Vector3 he, Quaternion rot) {
			Vector3[] p = new Vector3[8];
			for (int i = 0; i < 8; i++) {
				Vector3 l = new Vector3((i & 1) == 0 ? -he.x : he.x, (i & 2) == 0 ? -he.y : he.y, (i & 4) == 0 ? -he.z : he.z);
				p[i] = c + rot * l;
			}
			int[] e = { 0,1,1,3,3,2,2,0, 4,5,5,7,7,6,6,4, 0,4,1,5,2,6,3,7 };
			for (int i = 0; i < e.Length; i += 2) { GL.Vertex(p[e[i]]); GL.Vertex(p[e[i+1]]); }
		}

		private static void DrawDebugSphere(Vector3 c, float r, Quaternion rot) {
			const int seg = 12;
			for (int axis = 0; axis < 3; axis++) {
				for (int i = 0; i < seg; i++) {
					float a0 = i * Mathf.PI * 2f / seg, a1 = (i + 1) * Mathf.PI * 2f / seg;
					Vector3 v0, v1;
					if (axis == 0) { v0 = new Vector3(0f, Mathf.Cos(a0) * r, Mathf.Sin(a0) * r); v1 = new Vector3(0f, Mathf.Cos(a1) * r, Mathf.Sin(a1) * r); }
					else if (axis == 1) { v0 = new Vector3(Mathf.Cos(a0) * r, 0f, Mathf.Sin(a0) * r); v1 = new Vector3(Mathf.Cos(a1) * r, 0f, Mathf.Sin(a1) * r); }
					else { v0 = new Vector3(Mathf.Cos(a0) * r, Mathf.Sin(a0) * r, 0f); v1 = new Vector3(Mathf.Cos(a1) * r, Mathf.Sin(a1) * r, 0f); }
					GL.Vertex(c + rot * v0); GL.Vertex(c + rot * v1);
				}
			}
		}

		// ==================================================================
		// World
		// ==================================================================
		private static Color SlotColor(int slot) {
			Color[] c = {
				PhantomTheme.PhAccent, PhantomTheme.PhText4, PhantomTheme.PhWarn, PhantomTheme.PhText3,
				PhantomTheme.PhOk, PhantomTheme.PhText5, PhantomTheme.PhText2, PhantomTheme.PhText6
			};
			return c[Mathf.Abs(slot) % c.Length];
		}

		private Color TeamColor(int team) { return (team & 1) == 0 ? PhantomTheme.PhAccent : PhantomTheme.PhText4; }

		private Color PlayerColor(int slot, int team) {
			if (lan != null) {
				if (lan.Mode == "infection") return (team & 1) == 0 ? PhantomTheme.PhAccent : PhantomTheme.PhBad;
				if (lan.Mode == "tdm" || lan.Mode == "ctf") return TeamColor(team);
			}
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
			cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
			cam.fieldOfView = 72f;
			cam.nearClipPlane = 0.05f;
			cam.farClipPlane = 140f;
			cam.allowMSAA = !PhantomSettings.LowEnd;
			cam.transform.position = new Vector3(0f, Hitboxes.EyeHeightFor(lan != null && lan.Self != null ? lan.Self.Height : Hitboxes.DefaultPlayerHeight), 0f);
			camT = cam.transform;

			// Camera-only play: the real camera feed is always the arena background.
			BuildArCameraBackground();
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

			Color suit = PhantomTheme.PhSurface4;
			Color dark = PhantomTheme.PhSurface2;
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
			Prim(PrimitiveType.Cube, "Gun", body, new Vector3(0.22f, 1.28f, 0.42f), Vector3.zero, new Vector3(0.07f, 0.12f, 0.5f), PhantomTheme.PhSurface5);
			Prim(PrimitiveType.Cube, "GunTip", body, new Vector3(0.22f, 1.30f, 0.68f), Vector3.zero, new Vector3(0.05f, 0.05f, 0.08f), accent);

			// Camera-only play: each remote player stays an invisible humanoid hitbox on the real feed.
			body.gameObject.SetActive(false);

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
			var bar = PhantomUI.Panel(npRt, "Bar", PhantomTheme.PhSurfaceTray, border, true, 2f);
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
					av.animSpeed = 0f;
				}
				else if (dt > 0.001f) {
					float spd = (p.Pos - av.targetPos).magnitude / dt;
					av.animSpeed = Mathf.Lerp(av.animSpeed, Mathf.Clamp(spd, 0f, 6f), Mathf.Clamp01(dt * 10f));
				}
				av.animPhase += (av.animSpeed > 0.1f ? av.animSpeed * 3.1f : 1.2f) * dt;
				av.targetPos = p.Pos;
				av.targetYaw = p.Yaw;
				Transform rt = av.root.transform;
				rt.position = Vector3.Lerp(rt.position, av.targetPos, k);
				float curYaw = rt.eulerAngles.y;
				float y = Mathf.LerpAngle(curYaw, av.targetYaw, k);
				rt.rotation = Quaternion.Euler(0f, y, 0f);
				float hScale = Hitboxes.ScaleForHeight(p.Height);
				rt.localScale = Vector3.one * hScale;
				if (av.nameText != null) av.nameText.text = p.Name + " (" + Mathf.RoundToInt(p.Height * 100f) + "cm)";
				if (av.nameplate != null && camT != null) av.nameplate.rotation = camT.rotation;
				if (av.hpFill != null) av.hpFill.rectTransform.localScale = new Vector3(Mathf.Clamp01(p.Health / 100f), 1f, 1f);
				UpdateDebugSkeleton(av, p);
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

		private static readonly int[,] BoneEdges = new int[,] {
			{ (int)HumanoidBoneId.Pelvis, (int)HumanoidBoneId.SpineLower },
			{ (int)HumanoidBoneId.SpineLower, (int)HumanoidBoneId.SpineUpper },
			{ (int)HumanoidBoneId.SpineUpper, (int)HumanoidBoneId.Chest },
			{ (int)HumanoidBoneId.Chest, (int)HumanoidBoneId.Neck },
			{ (int)HumanoidBoneId.Neck, (int)HumanoidBoneId.Head },
			{ (int)HumanoidBoneId.Chest, (int)HumanoidBoneId.ClavicleL },
			{ (int)HumanoidBoneId.ClavicleL, (int)HumanoidBoneId.UpperArmL },
			{ (int)HumanoidBoneId.UpperArmL, (int)HumanoidBoneId.ForearmL },
			{ (int)HumanoidBoneId.ForearmL, (int)HumanoidBoneId.HandL },
			{ (int)HumanoidBoneId.Chest, (int)HumanoidBoneId.ClavicleR },
			{ (int)HumanoidBoneId.ClavicleR, (int)HumanoidBoneId.UpperArmR },
			{ (int)HumanoidBoneId.UpperArmR, (int)HumanoidBoneId.ForearmR },
			{ (int)HumanoidBoneId.ForearmR, (int)HumanoidBoneId.HandR },
			{ (int)HumanoidBoneId.Pelvis, (int)HumanoidBoneId.ThighL },
			{ (int)HumanoidBoneId.ThighL, (int)HumanoidBoneId.CalfL },
			{ (int)HumanoidBoneId.CalfL, (int)HumanoidBoneId.FootL },
			{ (int)HumanoidBoneId.Pelvis, (int)HumanoidBoneId.ThighR },
			{ (int)HumanoidBoneId.ThighR, (int)HumanoidBoneId.CalfR },
			{ (int)HumanoidBoneId.CalfR, (int)HumanoidBoneId.FootR }
		};

		private void UpdateDebugSkeleton(Avatar av, LanPlayer p) {
			if (!debugHitboxes) {
				if (av.skelRoot != null && av.skelRoot.activeSelf) av.skelRoot.SetActive(false);
				return;
			}
			if (av.skelRoot == null) {
				av.skelRoot = new GameObject("DebugSkeleton");
				av.skelRoot.transform.SetParent(av.root.transform, false);
				int edgeCount = BoneEdges.GetLength(0);
				av.skelLines = new LineRenderer[edgeCount];
				Material mat = lineMat != null ? lineMat : PhantomMaterials.Line;
				for (int i = 0; i < edgeCount; i++) {
					var go = new GameObject("B_" + i);
					go.transform.SetParent(av.skelRoot.transform, false);
					var lr = go.AddComponent<LineRenderer>();
					lr.material = mat;
					lr.useWorldSpace = false;
					lr.positionCount = 2;
					lr.startWidth = 0.022f;
					lr.endWidth = 0.018f;
					lr.startColor = PhantomTheme.PhOk;
					lr.endColor = PhantomTheme.PhText1;
					av.skelLines[i] = lr;
				}
				int boneCount = (int)HumanoidBoneId.Count;
				av.jointDots = new Transform[boneCount];
				for (int i = 1; i < boneCount; i++) {
					var sp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
					sp.name = "J_" + i;
					Destroy(sp.GetComponent<Collider>());
					sp.transform.SetParent(av.skelRoot.transform, false);
					sp.transform.localScale = Vector3.one * (i == (int)HumanoidBoneId.Head ? 0.22f : 0.055f);
					var rend = sp.GetComponent<Renderer>();
					if (rend != null) rend.sharedMaterial = PhantomMaterials.Get(i == (int)HumanoidBoneId.Head ? PhantomTheme.PhWarn : PhantomTheme.PhOk);
					av.jointDots[i] = sp.transform;
				}
				av.boneBuf = new Vector3[boneCount];
			}
			if (!av.skelRoot.activeSelf) av.skelRoot.SetActive(true);

			// Build animated local skeleton using the shared ShootAR.Net HumanoidPose math.
			float dist = camT != null ? Vector3.Distance(camT.position, av.root.transform.position) : 99f;
			var pose = new HumanoidPoseInput {
				Speed = av.animSpeed,
				PitchDeg = p.Pitch,
				Crouch01 = 0f,
				Phase = av.animPhase,
				Reloading = false,
				IncludeFingers = dist <= HumanoidPose.FingerLodDistance
			};
			Vec3[] bones = new Vec3[(int)HumanoidBoneId.Count];
			HumanoidPose.ComputeBones(pose, p.Height, bones);
			float invScale = 1f / Mathf.Max(0.5f, Hitboxes.ScaleForHeight(p.Height));
			for (int i = 0; i < bones.Length; i++) {
				av.boneBuf[i] = new Vector3(bones[i].X * invScale, bones[i].Y * invScale, bones[i].Z * invScale);
				if (av.jointDots[i] != null) av.jointDots[i].localPosition = av.boneBuf[i];
			}
			for (int i = 0; i < av.skelLines.Length; i++) {
				av.skelLines[i].SetPosition(0, av.boneBuf[BoneEdges[i, 0]]);
				av.skelLines[i].SetPosition(1, av.boneBuf[BoneEdges[i, 1]]);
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
					SpawnTracer(start, point, PhantomTheme.PhText2, 0.10f);
					SpawnSpark(point, PhantomTheme.PhText4, 0.16f);
				}
				else {
					SpawnTracer(start, point, new Color(col.r, col.g, col.b, 0.65f), 0.09f);
					SpawnSpark(point, col, 0.09f);
					if (!playedWall && now - wallHitSoundAt > 0.06f) {
						playedWall = true; wallHitSoundAt = now;
						Vector3 worldPoint = point;
						PhantomAudio.PlayAux3D("impact_wall", worldPoint, 0.55f, 1f, 1.5f, 26f);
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
				matchRecorded = false;
				BreakKillstreak();
				if (lan.Self != null) SyncFromServerSpawn(lan.Self.Pos, lan.Self.Yaw);
				ShowBanner("BẮT ĐẦU TRẬN ĐẤU", lan.Mode == "infection" ? "SINH TỒN TRƯỚC DỊCH BỆNH" : (lan.Mode == "ctf" ? "CƯỚP CỜ VỀ CĂN CỨ" : "HẠ GỤC ĐỐI THỦ"));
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
					lastEnemyRevealAt = now;
					if (!Json.GetBool(p, "killed", false)) PhantomAudio.PlayAux("hit_armor", 0.55f);
					PhantomHaptics.Damage();
				}
			}
			else if (type == NetProtocol.AmmoUpdate) {
				ResyncAmmo();
			}
			else if (type == NetProtocol.AmmoBoxCollected) {
				if (Json.GetString(p, "playerId", "") == lan.SelfId) {
					int added = Json.GetInt(p, "added", 0);
					string kind = Json.GetString(p, "kind", "ammo");
					ResyncAmmo();
					if (kind == "flash") {
						if (gadgets != null) gadgets.AddFlash(Mathf.Max(1, added));
						ShowToast("NHẶT ĐẠN CHOÁNG +" + Mathf.Max(1, added));
					} else if (kind == "medkit") ShowToast("HỒI MÁU +" + added);
					else if (kind == "shield") ShowToast("GIÁP +" + added);
					else if (kind == "uav") ShowToast("KÍCH HOẠT UAV");
					else ShowToast("+" + added + " ĐẠN");
				}
			}
			else if (type == NetProtocol.FlashBang) {
				if (gadgets != null) gadgets.ApplyRemoteFlash(lan.FlashBangPos);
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
						ShowToast("ĐÃ ĐỔI VŨ KHÍ: " + (ws != null ? ws.Name.ToUpperInvariant() : wid));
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
				bool ownKill = killerId == lan.SelfId;
				PushFeed(killerName, victimName, head, ownKill);
				if (ownKill && victimId != lan.SelfId) {
					OnOwnKill(head);
					PhantomAudio.PlayAux("kill_confirm", 0.9f, 1f);
					ProgressionStore.RecordKill(wid, head);
					WeaponSpec kw = WeaponCatalog.Get(wid);
					ShowToast("+" + (head ? 35 : 25) + " XP  ·  +" + (head ? 15 : 10) + " XU"
						+ (kw != null ? "  ·  TINH THÔNG " + ProgressionStore.MasteryTitle(wid) + " (" + ProgressionStore.MasteryKills(wid) + " HẠ)" : ""));
				}
				if (victimId == lan.SelfId) BreakKillstreak();
				LanPlayer vp = lan != null ? lan.GetPlayer(victimId) : null;
				Vector3 vpos = vp != null ? vp.Pos : (lan != null && lan.Self != null ? lan.Self.Pos : Vector3.zero);
				if (!ownKill) PhantomAudio.PlayAux3D(victimId == lan.SelfId ? "player_down" : "hit_target", vpos, 0.75f, 1f, 2f, 28f);
				if (Json.GetBool(p, "converted", false)) ShowToast(victimName + " ĐÃ BIẾN THÀNH NHIỄM!");
				if (victimId == lan.SelfId) {
					WeaponSpec kw = WeaponCatalog.Get(wid);
					float kdist = Json.GetFloat(p, "distance", -1f);
					if (kdist < 0f) {
						LanPlayer kp = !string.IsNullOrEmpty(killerId) ? lan.GetPlayer(killerId) : null;
						if (kp != null && lan.Self != null) kdist = Vector3.Distance(lan.Self.Pos, kp.Pos);
					}
					deathKillerName = killerName;
					deathWeaponName = kw != null ? kw.Name : wid;
					deathHeadshot = head;
					deathDistance = kdist;
					deathKillerText = killerName + "  ·  " + (kw != null ? kw.Name : wid) + (head ? "  ·  BẮN ĐẦU" : "");
					reloading = false;
					FlashDamage();
					if (PhantomSettings.Vibration) { try { Handheld.Vibrate(); } catch (System.Exception) { } }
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
				RecordMatchResult();
				BuildResultOverlay();
			}
			else if (type == NetProtocol.ServerShutdown) {
				ShowToast("CHỦ PHÒNG ĐÃ ĐÓNG PHÒNG");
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
		}

		private void ApplyQualitySettings() {
			bool low = PhantomSettings.LowEnd;
			PhantomSettings.ApplyFrameRate();
			if (cam != null) cam.allowMSAA = !low;
			if (vm != null) vm.SetLowEnd(low);
		}

		// ==================================================================
		// Weapon simulation (requests only; the host validates everything)
		// ==================================================================
		private void StartReload() {
			if (!IsAlive || reloading || spec == null || !posInit || overlayBlocksPlay) return;
			if (visMag >= spec.Magazine) { ShowToast("BĂNG ĐẠN ĐÃ ĐẦY"); return; }
			if (visReserve <= 0) {
				PhantomAudio.PlayAux("empty_click", 0.8f);
				ShowToast("KHÔNG CÒN ĐẠN DỰ TRỮ");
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
			d = ApplyAimAssist(d);
			lan.SendShoot(new Vector3(d.X, d.Y, d.Z));
			if (soloDir != null && soloDir.AliveCount > 0 && camT != null) {
				bool dk;
				if (soloDir.TryHit(camT.position, camT.forward, spec.Damage, spec.Id, out dk)) FlashHitmarker(dk, false);
			}
			visMag = Mathf.Max(0, visMag - rounds);
			PhantomAudio.PlayWeaponFire(spec.Id, 1f);
			if (vm != null) vm.Fire(Mathf.Clamp(spec.Recoil / 4.5f, 0.25f, 1.6f));
			recoilVis = Mathf.Min(7f, recoilVis + spec.Recoil * 0.22f + 0.25f);
			fireFlashAt = now;
			if (PhantomSettings.Torch) PhantomTorch.SetSafe(true);
			PhantomHaptics.Recoil(spec != null ? spec.Recoil : 1.2f);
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
			if (!wasAlive && alive && posInit) {
				deathKillerText = ""; deathKillerName = ""; deathWeaponName = ""; deathDistance = -1f; deathHeadshot = false;
			}
			wasAlive = alive;

			// Reload timer.
			if (reloading && now >= reloadEnd) reloading = false;

			// Keep the local weapon id in sync with snapshots/lobby choices.
			if (self != null && !string.IsNullOrEmpty(self.WeaponId) && self.WeaponId != curWeapon && (lan.Phase != "playing" || !alive)) {
				EquipViewModel(self.WeaponId);
			}

			UpdateArCamera();
			UpdateAvatars(dt);
			UpdateAmmoBoxes(dt);
			UpdateFlags();
			UpdateAimAssist();
			UpdateFx(dt);

			// Camera.
			if (camT != null) {
				recoilVis = Mathf.SmoothDamp(recoilVis, 0f, ref recoilVel, 0.10f, 100f, dt);
				float bob = (movingNow && alive) ? Mathf.Sin(Time.unscaledTime * 9.5f) * 0.028f : 0f;
				float eyeH = Hitboxes.EyeHeightFor(lan != null && lan.Self != null ? lan.Self.Height : Hitboxes.DefaultPlayerHeight);
				// Smooth roll-peek offset lets leaning the phone peek around corners.
				float yrRad = yaw * Mathf.Deg2Rad;
				Vector3 peekRight = new Vector3(Mathf.Cos(yrRad), 0f, -Mathf.Sin(yrRad)) * (rollPeek * 0.32f);
				Vector3 eye = new Vector3(pos.x, eyeH + bob, pos.z) + peekRight;
				camT.position = eye;
				camT.rotation = Quaternion.Euler(-(pitch + recoilVis), yaw, -rollPeek * 12f);
				if (cam != null) {
					float targetFov = zoomLevel == 4 ? 16f : (zoomLevel == 2 ? 32f : 60f);
					cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, targetFov, Mathf.Clamp01(dt * 12f));
				}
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
