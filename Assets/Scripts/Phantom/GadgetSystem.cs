using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	public enum GadgetKind { Frag, Flash, Smoke }

	/// <summary>
	/// Stun-grenade gadget (Flash only — Frag/Smoke removed). Charges are picked up from the
	/// map (LAN supply boxes / solo world pickups), never granted by default. Detonation
	/// whites out the screen of anyone within <see cref="BlindRadius"/> metres.
	/// </summary>
	public class GadgetSystem : MonoBehaviour
	{
		public const float BlindRadius = 2.5f;

		private class ActiveGadget
		{
			public GadgetKind kind;
			public GameObject go;
			public Vector3 pos;
			public Vector3 vel;
			public float detonateAt;
			public bool detonated;
			public float cleanupAt;
		}

		private readonly List<ActiveGadget> active = new List<ActiveGadget>();
		private readonly Dictionary<GadgetKind, float> cooldownUntil = new Dictionary<GadgetKind, float>();
		private AudioClip kaboomClip;
		private bool loadedAudio;
		private float flashHoldUntil;

		public float FlashAlpha { get; private set; }
		public int FlashCharges { get; private set; }
		/// <summary>Local player position (set by the arena/solo driver each frame).</summary>
		public Vector3 LocalPlayerPos;
		public bool HasLocalPos;
		/// <summary>Fired on a local flash detonation (LAN relay / solo drone stun).</summary>
		public Action<Vector3> OnFlashDetonated;

		public static Sprite FlashSprite {
			get { return PhantomTheme.ImageSprite("LightWarsPrivate/UI/flash_bang_1"); }
		}

		public void AddFlash(int charges) {
			if (charges > 0) FlashCharges += charges;
		}

		public float CooldownRemaining(GadgetKind kind) {
			float until;
			if (!cooldownUntil.TryGetValue(kind, out until)) return 0f;
			return Mathf.Max(0f, until - Time.unscaledTime);
		}

		/// <summary>Full-white blind for a player standing within BlindRadius of a detonation.</summary>
		public void ApplyRemoteFlash(Vector3 detonationPos) {
			if (HasLocalPos && Vector3.Distance(LocalPlayerPos, detonationPos) <= BlindRadius) {
				FlashAlpha = 1f;
				flashHoldUntil = Time.unscaledTime + 0.9f;
				PhantomHaptics.Pulse(70, 220);
			}
		}

		public bool TryThrow(GadgetKind kind, Vector3 origin, Vector3 dir, Transform parent) {
			// Frag/Smoke were removed: the only throwable is the picked-up stun grenade.
			if (kind != GadgetKind.Flash) return false;
			if (FlashCharges <= 0) return false;
			if (CooldownRemaining(kind) > 0f) return false;
			if (!loadedAudio) {
				loadedAudio = true;
				kaboomClip = Resources.Load<AudioClip>("LightWarsPrivate/Audio/kaboom");
			}
			FlashCharges--;
			cooldownUntil[kind] = Time.unscaledTime + 1.2f;

			var go = BuildFlashbangVisual();
			go.name = "Gadget_Flash";
			go.transform.SetParent(parent, false);
			go.transform.position = origin + dir * 0.45f + Vector3.up * -0.05f;
			go.transform.localScale = Vector3.one * 1.15f;

			active.Add(new ActiveGadget {
				kind = kind,
				go = go,
				pos = go.transform.position,
				vel = dir.normalized * 9.5f + Vector3.up * 3.8f,
				detonateAt = Time.unscaledTime + 1.15f,
				detonated = false,
				cleanupAt = 0f
			});
			PhantomAudio.PlayAux("weapon_switch", 0.7f, 1.15f);
			return true;
		}

		/// <summary>Procedural stun-grenade model (olive body, silver fuse head, lever + pull ring) matching the reference photo.</summary>
		public static GameObject BuildFlashbangVisual() {
			var root = new GameObject("Flashbang");
			Color olive = PhantomTheme.Hex("5A6B47");
			Color oliveDark = PhantomTheme.Hex("46543A");
			Color silver = PhantomTheme.Hex("B9BDC4");
			Color darkMetal = PhantomTheme.Hex("3C4046");
			Part(root.transform, PrimitiveType.Cylinder, "Body", new Vector3(0, 0, 0), Vector3.zero, new Vector3(0.075f, 0.17f, 0.075f), olive);
			Part(root.transform, PrimitiveType.Cylinder, "CapTop", new Vector3(0, 0.105f, 0), Vector3.zero, new Vector3(0.088f, 0.045f, 0.088f), oliveDark);
			Part(root.transform, PrimitiveType.Cylinder, "CapBottom", new Vector3(0, -0.105f, 0), Vector3.zero, new Vector3(0.088f, 0.045f, 0.088f), oliveDark);
			Part(root.transform, PrimitiveType.Cylinder, "BandTop", new Vector3(0, 0.062f, 0), Vector3.zero, new Vector3(0.082f, 0.016f, 0.082f), oliveDark);
			Part(root.transform, PrimitiveType.Cylinder, "BandBottom", new Vector3(0, -0.062f, 0), Vector3.zero, new Vector3(0.082f, 0.016f, 0.082f), oliveDark);
			// Vent holes (dark discs on the front face).
			for (int r = 0; r < 3; r++) {
				for (int cix = -1; cix <= 1; cix += 2) {
					float y = 0.045f - r * 0.045f;
					Part(root.transform, PrimitiveType.Cylinder, "Vent", new Vector3(cix * 0.024f, y, 0.036f), new Vector3(90, 0, 0), new Vector3(0.016f, 0.004f, 0.016f), darkMetal);
				}
			}
			// Fuse head + spoon lever.
			Part(root.transform, PrimitiveType.Cube, "FuseHead", new Vector3(0, 0.145f, 0), Vector3.zero, new Vector3(0.055f, 0.05f, 0.055f), silver);
			Part(root.transform, PrimitiveType.Cube, "Lever", new Vector3(0.045f, 0.06f, 0), new Vector3(0, 0, -6), new Vector3(0.014f, 0.17f, 0.03f), silver);
			Part(root.transform, PrimitiveType.Cylinder, "Pin", new Vector3(0.03f, 0.135f, 0), new Vector3(0, 0, 90), new Vector3(0.018f, 0.05f, 0.018f), darkMetal);
			// Pull ring: 10-sided loop of small cylinders.
			var ring = new GameObject("PullRing").transform;
			ring.SetParent(root.transform, false);
			ring.localPosition = new Vector3(0.075f, 0.045f, 0);
			ring.localRotation = Quaternion.Euler(0, 90, 0);
			const int segs = 10;
			float ringR = 0.038f;
			for (int i = 0; i < segs; i++) {
				float a0 = i * Mathf.PI * 2f / segs;
				float a1 = (i + 1) * Mathf.PI * 2f / segs;
				Vector3 p0 = new Vector3(Mathf.Cos(a0) * ringR, Mathf.Sin(a0) * ringR, 0);
				Vector3 p1 = new Vector3(Mathf.Cos(a1) * ringR, Mathf.Sin(a1) * ringR, 0);
				Vector3 mid = (p0 + p1) * 0.5f;
				float len = Vector3.Distance(p0, p1);
				var seg = Part(ring, PrimitiveType.Cylinder, "RingSeg", mid, Vector3.zero, new Vector3(0.007f, len * 0.5f, 0.007f), silver);
				seg.transform.rotation = ring.rotation * Quaternion.FromToRotation(Vector3.up, (p1 - p0).normalized);
			}
			return root;
		}

		private static GameObject Part(Transform parent, PrimitiveType type, string name, Vector3 pos, Vector3 euler, Vector3 scale, Color color) {
			var go = GameObject.CreatePrimitive(type);
			go.name = name;
			var col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(parent, false);
			go.transform.localPosition = pos;
			go.transform.localEulerAngles = euler;
			go.transform.localScale = scale;
			var r = go.GetComponent<Renderer>();
			if (r != null) {
				r.material = PhantomMaterials.Get(color);
				r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				r.receiveShadows = false;
			}
			return go;
		}

		private void Update() {
			float dt = Time.unscaledDeltaTime;
			float now = Time.unscaledTime;
			if (now < flashHoldUntil) FlashAlpha = 1f;
			else FlashAlpha = Mathf.MoveTowards(FlashAlpha, 0f, dt * 0.55f);

			for (int i = active.Count - 1; i >= 0; i--) {
				var g = active[i];
				if (!g.detonated) {
					g.vel += Vector3.down * 11.5f * dt;
					g.pos += g.vel * dt;
					if (g.pos.y < 0.09f) {
						g.pos.y = 0.09f;
						g.vel.y = -g.vel.y * 0.35f;
						g.vel.x *= 0.72f;
						g.vel.z *= 0.72f;
					}
					if (g.go != null) {
						g.go.transform.position = g.pos;
						g.go.transform.Rotate(140f * dt, 90f * dt, 0f, Space.World);
					}
					if (now >= g.detonateAt) Detonate(g, now);
				} else if (now >= g.cleanupAt) {
					if (g.go != null) Destroy(g.go);
					active.RemoveAt(i);
				}
			}
		}

		private void Detonate(ActiveGadget g, float now) {
			g.detonated = true;
			g.cleanupAt = now + 0.25f;
			if (g.go != null) g.go.transform.localScale = Vector3.one * 3.4f;
			if (kaboomClip != null) AudioSource.PlayClipAtPoint(kaboomClip, g.pos, Mathf.Clamp01(PhantomSettings.SfxVolume));
			else PhantomAudio.PlayAux3D("explosion", g.pos, 1f, 0.9f, 2f, 35f);
			PhantomAudio.PlayAux("hitmarker", 0.9f, 1.8f);
			// Self-blind only when standing inside the blast radius; otherwise just the burst flash.
			ApplyRemoteFlash(g.pos);
			if (OnFlashDetonated != null) OnFlashDetonated(g.pos);
		}
	}
}
