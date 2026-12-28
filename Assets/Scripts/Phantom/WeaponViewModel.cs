using System.Collections.Generic;
using ShootAR.Net;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>Creates unlit materials at runtime using whichever built-in shader is guaranteed to ship.</summary>
	public static class PhantomMaterials
	{
		private static Shader shader;
		private static readonly Dictionary<string, Material> cache = new Dictionary<string, Material>();

		public static Shader Unlit {
			get {
				if (shader == null) {
					shader = Shader.Find("Unlit/Color");
					if (shader == null) shader = Shader.Find("Sprites/Default");
					if (shader == null) shader = Shader.Find("Standard");
				}
				return shader;
			}
		}

		public static Material Get(Color c) {
			string key = ColorUtility.ToHtmlStringRGBA(c);
			Material m;
			if (cache.TryGetValue(key, out m) && m != null) return m;
			m = new Material(Unlit);
			if (m.HasProperty("_Color")) m.SetColor("_Color", c);
			m.color = c;
			cache[key] = m;
			return m;
		}

		public static Material Get(string hex) { return Get(PhantomTheme.Hex(hex)); }

		private static Material lineMat;
		/// <summary>Vertex-coloured material for tracers (Sprites/Default reads LineRenderer colours).</summary>
		public static Material Line {
			get {
				if (lineMat == null) {
					Shader sh = Shader.Find("Sprites/Default");
					if (sh == null) sh = Unlit;
					lineMat = new Material(sh);
					if (lineMat.HasProperty("_Color")) lineMat.SetColor("_Color", Color.white);
				}
				return lineMat;
			}
		}

		public static Color MuzzleColorFor(string style) {
			switch (style) {
				case "energy": return PhantomTheme.Cyan;
				case "heavy": return PhantomTheme.Yellow;
				case "burst": return PhantomTheme.PhText3;
				case "rapid": return PhantomTheme.PhWarn;
				case "suppressed": return PhantomTheme.PhText4;
				default: return PhantomTheme.PhText1;
			}
		}
	}

	/// <summary>
	/// Procedural first-person weapon model assembled from primitives according to the
	/// weapon's ViewModel archetype. No imported art required and low-end friendly.
	/// </summary>
	public class WeaponViewModel : MonoBehaviour
	{
		public Transform MuzzlePoint { get; private set; }
		public string Archetype { get; private set; }
		private Renderer muzzleRenderer;
		private Transform pivot;
		private bool rigMeshAttached;
		private float fpBodyLen = 0.42f, fpBodyH = 0.09f;
		private Vector3 basePos;
		private Vector3 baseEuler;
		private float kick;          // 0..1
		private float kickVel;
		private float flashTime;
		private float reload01;
		private float swayT;
		private float lowEndSway = 1f;
		private Transform[] parts;

		public static WeaponViewModel Attach(Transform cameraTransform, string weaponId, float scale = 1f) {
			WeaponSpec spec = WeaponCatalog.Get(weaponId) ?? WeaponCatalog.Get(WeaponCatalog.DefaultId);
			var root = new GameObject("PhantomViewModel");
			root.transform.SetParent(cameraTransform, false);
			root.transform.localPosition = new Vector3(0.26f, -0.25f, 0.52f) * scale;
			root.transform.localRotation = Quaternion.Euler(0f, -3f, 0f);
			root.transform.localScale = Vector3.one * scale;
			var vm = root.AddComponent<WeaponViewModel>();
			vm.Build(spec);
			return vm;
		}

		public void SetLowEnd(bool low) {
			lowEndSway = low ? 0.35f : 1f;
			if (muzzleRenderer != null) muzzleRenderer.enabled = !low;
		}

		private static GameObject Part(Transform parent, PrimitiveType type, string name, Vector3 pos, Vector3 euler, Vector3 scale, Color color) {
			var go = GameObject.CreatePrimitive(type);
			go.name = name;
			Collider col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = pos;
			go.transform.localEulerAngles = euler;
			go.transform.localScale = scale;
			var r = go.GetComponent<Renderer>();
			r.material = PhantomMaterials.Get(color);
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			r.receiveShadows = false;
			return go;
		}

		/// <summary>
		/// Unity imports .obj files as model prefabs whose main asset is a GameObject,
		/// so Resources.Load&lt;Mesh&gt; can return null on some editor/importer versions.
		/// Fall back to the mesh inside the imported prefab, then to sub-asset meshes.
		/// </summary>
		private static Mesh LoadImportedMesh(string resource) {
			Mesh mesh = Resources.Load<Mesh>(resource);
			if (mesh != null) return mesh;
			GameObject prefab = Resources.Load<GameObject>(resource);
			if (prefab != null) {
				MeshFilter[] filters = prefab.GetComponentsInChildren<MeshFilter>(true);
				for (int i = 0; i < filters.Length; i++) {
					if (filters[i] != null && filters[i].sharedMesh != null) return filters[i].sharedMesh;
				}
			}
			Mesh[] all = Resources.LoadAll<Mesh>(resource);
			if (all != null && all.Length > 0) return all[0];
			return null;
		}

		private bool TryBuildImportedModel(WeaponSpec spec, Color body, Color accent) {
			if (spec == null || string.IsNullOrEmpty(spec.Id)) return false;

			// Prefer Light Wars private models for energy/blaster/heavy or when mapped, otherwise standard imported .obj
			Mesh mesh = null;
			Texture2D tex = null;
			Texture2D emissiveTex = null;
			if (spec.Id == "energy_blaster" || spec.Id == "plasma_rifle" || spec.Id == "auto_shotgun" || spec.Id == "heavy_minigun") {
				mesh = LoadImportedMesh("LightWarsPrivate/Models/Blaster6");
				if (mesh != null) {
					tex = Resources.Load<Texture2D>("LightWarsPrivate/Textures/Blaster6_albedo");
					emissiveTex = Resources.Load<Texture2D>("LightWarsPrivate/Textures/Blaster6_emissive");
				}
			}
			if (mesh == null) {
				mesh = LoadImportedMesh("Models/Weapons/" + spec.Id);
				if (mesh == null) mesh = LoadImportedMesh("LightWarsPrivate/Models/DefaultBlaster");
				if (mesh == null) return false;
				tex = Resources.Load<Texture2D>("Textures/Weapons/" + spec.Id);
			}

			var modelGo = new GameObject("ImportedWeaponMesh");
			modelGo.transform.SetParent(pivot, false);
			var mf = modelGo.AddComponent<MeshFilter>();
			mf.sharedMesh = mesh;
			var mr = modelGo.AddComponent<MeshRenderer>();
			Shader texShader = null;
			if (tex != null) {
				texShader = Shader.Find("Standard");
				if (texShader == null) texShader = Shader.Find("Sprites/Default");
				if (texShader == null) texShader = Shader.Find("UI/Default");
			}
			Material mat = new Material(texShader != null ? texShader : PhantomMaterials.Unlit);
			if (tex != null) {
				if (mat.HasProperty("_MainTex")) mat.mainTexture = tex;
				if (mat.HasProperty("_Color")) mat.color = Color.white;
				if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0.35f);
				if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.55f);
				if (mat.HasProperty("_EmissionMap") && emissiveTex != null) {
					mat.EnableKeyword("_EMISSION");
					mat.SetTexture("_EmissionMap", emissiveTex);
					mat.SetColor("_EmissionColor", Color.white * 1.25f);
				} else if (mat.HasProperty("_EmissionColor")) {
					// Subtle self-illumination so weapons never appear pitch-black in dim rooms.
					mat.EnableKeyword("_EMISSION");
					mat.SetTexture("_EmissionMap", tex);
					mat.SetColor("_EmissionColor", new Color(0.28f, 0.28f, 0.28f, 1f));
				}
			} else {
				if (mat.HasProperty("_Color")) mat.color = body;
			}
			mr.material = mat;
			mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			mr.receiveShadows = false;

			// Normalize bounds so every imported .obj fits consistently in first-person view.
			Bounds b = mesh.bounds;
			Vector3 localPos = Vector3.zero, localEuler = Vector3.zero, localScale = Vector3.one;
			float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
			if (maxDim > 1e-4f) {
				float targetLen = 0.62f;
				if (Archetype.StartsWith("pistol") || Archetype == "revolver") targetLen = 0.36f;
				else if (Archetype.StartsWith("smg")) targetLen = 0.48f;
				else if (Archetype.StartsWith("sniper")) targetLen = 0.85f;
				float s = targetLen / maxDim;
				localScale = Vector3.one * s;
				// If the weapon's longest axis is X rather than Z, rotate to point forward along +Z.
				if (b.size.x > b.size.z * 1.2f) localEuler = new Vector3(0f, -90f, 0f);
				Quaternion rot = Quaternion.Euler(localEuler);
				localPos = rot * (-b.center * s);
				modelGo.transform.localScale = localScale;
				modelGo.transform.localPosition = localPos;
				modelGo.transform.localRotation = rot;
			}

			// Derive the true muzzle from the imported mesh bounds (front-most point along +Z).
			var muzzle = new GameObject("MuzzlePoint").transform;
			muzzle.SetParent(pivot, false);
			Matrix4x4 trs = Matrix4x4.TRS(localPos, Quaternion.Euler(localEuler), localScale);
			Bounds lb = new Bounds(trs.MultiplyPoint3x4(b.center), Vector3.zero);
			for (int i = 0; i < 8; i++) {
				Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3(
					(i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
				lb.Encapsulate(trs.MultiplyPoint3x4(corner));
			}
			muzzle.localPosition = new Vector3(lb.center.x, lb.center.y + 0.01f, lb.max.z);
			muzzle.localRotation = Quaternion.identity;
			MuzzlePoint = muzzle;
			var flash = Part(muzzle, PrimitiveType.Sphere, "MuzzleFlash", Vector3.zero, Vector3.zero, Vector3.zero, PhantomMaterials.MuzzleColorFor(spec.MuzzleStyle));
			muzzleRenderer = flash.GetComponent<Renderer>();
			muzzleRenderer.enabled = false;
			return true;
		}

		/// <summary>Attach first-person character rig (arms, sleeves, gloves) from imported mesh assets.</summary>
		private void BuildCharacterRig() {
			rigMeshAttached = true; // assume none until a mesh actually attaches
			rigMeshAttached = false;
			AttachCharacterMesh("Models/Character/sleeves", "Sleeves", new Vector3(0.14f, -0.31f, -0.25f), new Vector3(14f, -6f, -8f), 0.34f, PhantomTheme.PhSurface4);
			AttachCharacterMesh("Models/Character/arms", "Arms", new Vector3(0.08f, -0.27f, -0.19f), new Vector3(18f, -4f, 0f), 0.44f, PhantomTheme.PhText4);
			AttachCharacterMesh("Models/Character/gloves", "Gloves", new Vector3(0.015f, -0.155f, -0.05f), new Vector3(10f, 0f, 0f), 0.17f, PhantomTheme.PhSurface3);
			if (!rigMeshAttached) BuildProceduralHands();
		}

		private static GameObject Limb(Transform parent, string name, Vector3 from, Vector3 to, float radius, Color color) {
			var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
			go.name = name;
			var col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(parent, false);
			Vector3 dir = to - from;
			float len = dir.magnitude;
			go.transform.localPosition = (from + to) * 0.5f;
			go.transform.localScale = new Vector3(radius * 2f, Mathf.Max(0.01f, len * 0.5f), radius * 2f);
			if (len > 1e-5f) go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, dir / len);
			var r = go.GetComponent<Renderer>();
			if (r != null) {
				r.material = PhantomMaterials.Get(color);
				r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				r.receiveShadows = false;
			}
			return go;
		}

		/// <summary>Procedural gloved hands gripping the weapon (trigger hand + support hand under the forend), like the reference photos.</summary>
		private void BuildProceduralHands() {
			if (pivot == null) return;
			Color glove = PhantomTheme.Hex("23242A");
			Color gloveDark = PhantomTheme.Hex("17181C");
			Color sleeve = PhantomTheme.Hex("2E2F36");
			Color skin = PhantomTheme.PhText4;
			float bl = fpBodyLen, bh = fpBodyH;
			// Grip / trigger area (matches the procedural Grip part).
			Vector3 gripPos = new Vector3(0.012f, -bh * 0.5f - 0.082f, -bl * 0.26f);
			// --- Right hand on the grip ---
			Limb(pivot, "RForearm", new Vector3(0.20f, -0.38f, -0.34f), gripPos + new Vector3(0.045f, -0.03f, 0.01f), 0.038f, skin);
			Limb(pivot, "RSleeve", new Vector3(0.20f, -0.38f, -0.34f), Vector3.Lerp(new Vector3(0.20f, -0.38f, -0.34f), gripPos, 0.45f), 0.052f, sleeve);
			Part(pivot, PrimitiveType.Sphere, "RPalm", gripPos + new Vector3(0.018f, -0.012f, 0.012f), new Vector3(-18f, 0f, 0f), new Vector3(0.075f, 0.11f, 0.09f), glove);
			for (int i = 0; i < 4; i++) {
				float fy = -0.028f + i * 0.021f;
				Limb(pivot, "RFinger" + i, gripPos + new Vector3(-0.030f, fy, 0.045f), gripPos + new Vector3(0.028f, fy - 0.004f, 0.052f), 0.011f, gloveDark);
			}
			Limb(pivot, "RThumb", gripPos + new Vector3(-0.035f, 0.045f, 0.01f), gripPos + new Vector3(-0.042f, 0.005f, 0.055f), 0.013f, glove);
			// --- Left support hand under the forend ---
			Vector3 forePos = new Vector3(0f, -bh * 0.5f - 0.055f, bl * 0.30f);
			Limb(pivot, "LForearm", new Vector3(-0.22f, -0.38f, -0.30f), forePos + new Vector3(-0.03f, -0.035f, -0.02f), 0.038f, skin);
			Limb(pivot, "LSleeve", new Vector3(-0.22f, -0.38f, -0.30f), Vector3.Lerp(new Vector3(-0.22f, -0.38f, -0.30f), forePos, 0.45f), 0.052f, sleeve);
			Part(pivot, PrimitiveType.Sphere, "LPalm", forePos + new Vector3(0f, -0.028f, 0.01f), Vector3.zero, new Vector3(0.11f, 0.045f, 0.12f), glove);
			for (int i = 0; i < 4; i++) {
				float fz = -0.045f + i * 0.03f;
				Limb(pivot, "LFinger" + i, forePos + new Vector3(0.052f, -0.030f, fz), forePos + new Vector3(0.058f, 0.035f, fz + 0.004f), 0.0105f, gloveDark);
			}
			Limb(pivot, "LThumb", forePos + new Vector3(-0.055f, -0.02f, 0.045f), forePos + new Vector3(-0.058f, 0.03f, 0.02f), 0.012f, glove);
		}

		private void AttachCharacterMesh(string resource, string name, Vector3 localPos, Vector3 localEuler, float targetSize, Color fallbackColor) {
			if (pivot == null) return;
			Mesh mesh = LoadImportedMesh(resource);
			if (mesh == null) { rigMeshAttached = false; return; }
			rigMeshAttached = true;
			var go = new GameObject(name + "Mesh");
			go.transform.SetParent(pivot, false);
			var mf = go.AddComponent<MeshFilter>();
			mf.sharedMesh = mesh;
			var mr = go.AddComponent<MeshRenderer>();
			mr.material = PhantomMaterials.Get(fallbackColor);
			mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			mr.receiveShadows = false;
			Bounds b = mesh.bounds;
			float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
			float s = maxDim > 1e-4f ? targetSize / maxDim : 1f;
			go.transform.localScale = Vector3.one * s;
			go.transform.localEulerAngles = localEuler;
			go.transform.localPosition = localPos + Quaternion.Euler(localEuler) * (-b.center * s);
		}

		private void Build(WeaponSpec spec) {
			Archetype = spec.ViewModel ?? "pistol";
			pivot = new GameObject("Pivot").transform;
			pivot.SetParent(transform, false);
			basePos = Vector3.zero; baseEuler = Vector3.zero;
			pivot.localPosition = basePos; pivot.localEulerAngles = baseEuler;

			Color body = PhantomTheme.PhSurface4;
			Color bodyDark = PhantomTheme.PhSurface2;
			Color metal = PhantomTheme.PhLine4;
			Color grip = PhantomTheme.PhSurface3;
			Color accent = spec != null && spec.ViewModel != null && spec.ViewModel.StartsWith("energy") ? PhantomTheme.Cyan : PhantomTheme.Accent;
			if (spec != null && spec.MuzzleStyle == "heavy") accent = PhantomTheme.Yellow;

			// Prefer imported APK weapon model (.obj under Resources/Models/Weapons/<id>).
			if (TryBuildImportedModel(spec, PhantomTheme.PhSurface5, accent)) { BuildCharacterRig(); return; }

			string a = Archetype;
			float barLen = 0.34f, barR = 0.028f, bodyLen = 0.30f, bodyH = 0.085f, bodyW = 0.062f;
			bool scope = false, suppressor = false, stock = true, mag = true, drum = false, pump = false, revolver = false, shotgun = false;
			if (a == "pistol" || a == "pistol_heavy" || a == "pistol_suppressed") { barLen = 0.14f; bodyLen = 0.24f; stock = false; }
			if (a == "pistol_suppressed") { suppressor = true; barLen = 0.24f; }
			if (a == "pistol_heavy") { bodyW = 0.074f; bodyH = 0.10f; metal = PhantomTheme.PhText5; }
			if (a == "revolver") { barLen = 0.24f; stock = false; mag = false; revolver = true; metal = PhantomTheme.PhText3; }
			if (a.StartsWith("smg")) { barLen = 0.22f; bodyLen = 0.34f; if (a == "smg_compact") { barLen = 0.16f; bodyLen = 0.28f; } }
			if (a == "rifle" || a == "carbine" || a == "battle" || a == "dmr") { barLen = 0.42f; bodyLen = 0.42f; if (a == "carbine") { barLen = 0.32f; bodyLen = 0.36f; } }
			if (a == "bullpup") { barLen = 0.34f; bodyLen = 0.46f; }
			if (a == "sniper_bolt" || a == "sniper_semi") { barLen = 0.62f; bodyLen = 0.44f; scope = true; }
			if (a.StartsWith("shotgun")) { barLen = 0.56f; bodyLen = 0.30f; shotgun = true; pump = a == "shotgun_pump"; scope = false; }
			if (a == "shotgun_double") { barLen = 0.54f; stock = true; }
			if (a == "lmg") { barLen = 0.50f; bodyLen = 0.48f; drum = true; bodyW = 0.085f; bodyH = 0.11f; }
			if (a == "energy") { barLen = 0.32f; bodyLen = 0.36f; bodyW = 0.078f; bodyH = 0.10f; suppressor = false; }
			fpBodyLen = bodyLen; fpBodyH = bodyH;

			// Receiver
			Part(pivot, PrimitiveType.Cube, "Receiver", new Vector3(0, 0, 0), Vector3.zero, new Vector3(bodyW, bodyH, bodyLen), body);
			// Top rail accent
			Part(pivot, PrimitiveType.Cube, "Rail", new Vector3(0, bodyH * 0.5f + 0.008f, 0.02f), Vector3.zero, new Vector3(bodyW * 0.55f, 0.014f, bodyLen * 0.8f), metal);
			// Accent stripe
			Part(pivot, PrimitiveType.Cube, "Stripe", new Vector3(bodyW * 0.5f + 0.002f, 0.008f, -0.02f), Vector3.zero, new Vector3(0.008f, bodyH * 0.32f, bodyLen * 0.42f), accent);
			// Barrel(s)
			float barrelZ = bodyLen * 0.5f + barLen * 0.5f;
			if (shotgun && a == "shotgun_double") {
				Part(pivot, PrimitiveType.Cylinder, "BarrelL", new Vector3(-0.026f, 0.018f, barrelZ), new Vector3(90, 0, 0), new Vector3(0.042f, barLen * 0.5f, 0.042f), metal);
				Part(pivot, PrimitiveType.Cylinder, "BarrelR", new Vector3(0.026f, 0.018f, barrelZ), new Vector3(90, 0, 0), new Vector3(0.042f, barLen * 0.5f, 0.042f), metal);
			}
			else {
				float br = barR * (shotgun || a == "lmg" ? 1.5f : 1f);
				Part(pivot, PrimitiveType.Cylinder, "Barrel", new Vector3(0, 0.012f, barrelZ), new Vector3(90, 0, 0), new Vector3(br * 2f, barLen * 0.5f, br * 2f), metal);
				if (suppressor) {
					Part(pivot, PrimitiveType.Cylinder, "Suppressor", new Vector3(0, 0.012f, bodyLen * 0.5f + barLen * 0.72f), new Vector3(90, 0, 0), new Vector3(0.095f, barLen * 0.38f, 0.095f), bodyDark);
				}
				if (shotgun) {
					Part(pivot, PrimitiveType.Cylinder, "Tube", new Vector3(0, -0.032f, barrelZ - 0.03f), new Vector3(90, 0, 0), new Vector3(0.05f, barLen * 0.42f, 0.05f), bodyDark);
					if (pump) Part(pivot, PrimitiveType.Cube, "Pump", new Vector3(0, -0.035f, barrelZ - 0.08f), Vector3.zero, new Vector3(0.08f, 0.065f, 0.16f), grip);
				}
			}
			// Muzzle point & flash
			var muzzle = new GameObject("MuzzlePoint").transform;
			muzzle.SetParent(pivot, false);
			muzzle.localPosition = new Vector3(0, 0.012f, bodyLen * 0.5f + barLen + (suppressor ? 0.06f : 0.02f));
			muzzle.localRotation = Quaternion.identity;
			MuzzlePoint = muzzle;
			var flash = Part(muzzle, PrimitiveType.Sphere, "MuzzleFlash", Vector3.zero, Vector3.zero, Vector3.zero, PhantomMaterials.MuzzleColorFor(spec != null ? spec.MuzzleStyle : ""));
			muzzleRenderer = flash.GetComponent<Renderer>();
			muzzleRenderer.enabled = false;

			// Grip
			Part(pivot, PrimitiveType.Cube, "Grip", new Vector3(0, -bodyH * 0.5f - 0.075f, -bodyLen * 0.26f), new Vector3(-16, 0, 0), new Vector3(bodyW * 0.9f, 0.17f, 0.06f), grip);
			// Trigger guard
			Part(pivot, PrimitiveType.Cube, "TriggerGuard", new Vector3(0, -bodyH * 0.5f - 0.035f, -bodyLen * 0.08f), Vector3.zero, new Vector3(bodyW * 0.5f, 0.018f, 0.09f), metal);
			if (stock) {
				Part(pivot, PrimitiveType.Cube, "Stock", new Vector3(0, -0.012f, -bodyLen * 0.5f - 0.11f), new Vector3(4, 0, 0), new Vector3(bodyW * 0.85f, bodyH * 0.95f, 0.22f), grip);
				Part(pivot, PrimitiveType.Cube, "ButtPad", new Vector3(0, -0.024f, -bodyLen * 0.5f - 0.225f), Vector3.zero, new Vector3(bodyW * 0.95f, bodyH * 1.25f, 0.03f), metal);
			}
			if (mag) {
				if (drum) {
					Part(pivot, PrimitiveType.Cylinder, "Drum", new Vector3(0, -bodyH * 0.5f - 0.06f, -0.02f), new Vector3(0, 0, 90), new Vector3(0.21f, 0.07f, 0.21f), bodyDark);
				} else {
					Part(pivot, PrimitiveType.Cube, "Magazine", new Vector3(0, -bodyH * 0.5f - 0.085f, bodyLen * 0.08f), new Vector3(10, 0, 0), new Vector3(bodyW * 0.72f, 0.19f, 0.075f), bodyDark);
				}
			}
			if (revolver) {
				Part(pivot, PrimitiveType.Cylinder, "Cylinder", new Vector3(0, 0.01f, 0.02f), new Vector3(90, 0, 0), new Vector3(0.10f, 0.055f, 0.10f), metal);
				Part(pivot, PrimitiveType.Cube, "Hammer", new Vector3(0, 0.06f, -0.09f), new Vector3(-25, 0, 0), new Vector3(0.018f, 0.05f, 0.03f), metal);
			}
			if (scope) {
				Part(pivot, PrimitiveType.Cylinder, "Scope", new Vector3(0, bodyH * 0.5f + 0.055f, 0.02f), new Vector3(90, 0, 0), new Vector3(0.068f, bodyLen * 0.30f, 0.068f), bodyDark);
				Part(pivot, PrimitiveType.Cylinder, "ScopeLens", new Vector3(0, bodyH * 0.5f + 0.055f, 0.02f - bodyLen * 0.30f - 0.002f), new Vector3(90, 0, 0), new Vector3(0.058f, 0.004f, 0.058f), PhantomTheme.Cyan);
			}
			else if (!revolver && bodyLen > 0.2f) {
				// Iron sight posts
				Part(pivot, PrimitiveType.Cube, "SightRear", new Vector3(0, bodyH * 0.5f + 0.028f, -bodyLen * 0.32f), Vector3.zero, new Vector3(0.01f, 0.028f, 0.02f), metal);
				Part(pivot, PrimitiveType.Cube, "SightFront", new Vector3(0, bodyH * 0.5f + 0.034f, bodyLen * 0.36f), Vector3.zero, new Vector3(0.01f, 0.03f, 0.02f), metal);
			}
			if (a == "energy") {
				Part(pivot, PrimitiveType.Cylinder, "Cell", new Vector3(0, bodyH * 0.5f + 0.03f, 0.02f), new Vector3(90, 0, 0), new Vector3(0.05f, bodyLen * 0.24f, 0.05f), PhantomTheme.Cyan);
				Part(pivot, PrimitiveType.Cube, "Emitter", new Vector3(0, 0.012f, bodyLen * 0.5f + barLen * 0.55f), Vector3.zero, new Vector3(0.085f, 0.085f, 0.07f), accent);
			}
			if (a.StartsWith("smg") || a == "carbine" || a == "battle") {
				Part(pivot, PrimitiveType.Cube, "ForeGrip", new Vector3(0, -bodyH * 0.5f - 0.04f, bodyLen * 0.16f), new Vector3(8, 0, 0), new Vector3(bodyW * 0.7f, 0.10f, 0.05f), grip);
			}

			for (int i = 0; i < pivot.childCount; i++) { /* parts already parented */ }
			BuildCharacterRig();
		}

		/// <summary>Trigger a visual shot: recoil kick + muzzle flash.</summary>
		public void Fire(float strength = 1f) {
			kick = Mathf.Clamp01(kick + 0.55f * strength + 0.25f);
			kickVel += 5.5f * strength;
			flashTime = 0.055f;
			if (muzzleRenderer != null) {
				muzzleRenderer.enabled = !PhantomSettings.LowEnd;
				muzzleRenderer.transform.localScale = Vector3.one * (0.10f + 0.10f * strength);
				muzzleRenderer.transform.localRotation = Quaternion.Euler(0, 0, Random.Range(0f, 360f));
			}
		}

		public void SetReloading(float progress01) {
			progress01 = Mathf.Clamp01(progress01);
			reload01 = (progress01 <= 0f || progress01 >= 1f) ? 0f : Mathf.Sin(progress01 * Mathf.PI);
		}

		public void SetSway(float t) { swayT = t; }

		private void Update() {
			if (pivot == null) return;
			// Critically damped-ish recovery toward rest.
			kick = Mathf.MoveTowards(kick, 0f, Time.deltaTime * 7.5f);
			float swayScale = PhantomSettings.LowEnd ? 0.25f * lowEndSway : 1f * lowEndSway;
			float bobX = Mathf.Sin(swayT * 1.8f) * 0.006f * swayScale;
			float bobY = Mathf.Abs(Mathf.Cos(swayT * 1.8f)) * 0.007f * swayScale;
			// Reload dips the weapon down and rolls it.
			float dip = reload01 * 0.22f;
			float roll = reload01 * 28f;
			pivot.localPosition = basePos + new Vector3(bobX, bobY, -kick * 0.085f) + new Vector3(0.02f, -dip, -dip * 0.25f);
			pivot.localEulerAngles = baseEuler + new Vector3(-kick * 9f, roll * 0.5f, roll);
			if (flashTime > 0f) {
				flashTime -= Time.deltaTime;
				if (flashTime <= 0f && muzzleRenderer != null) muzzleRenderer.enabled = false;
			}
		}

		/// <summary>Reload animation duration aware countdown helper used by owners.</summary>
		public static float EaseReload(float remaining, float total) {
			if (total <= 0f) return 0f;
			return Mathf.Clamp01(remaining / total);
		}
	}
}
