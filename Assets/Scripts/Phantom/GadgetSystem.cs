using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	public enum GadgetKind { Frag, Flash, Smoke }

	/// <summary>
	/// Combat gadgets (Frag Grenade, Flashbang, Smoke) inspired by Light Wars AR.
	/// Handles throw arc, fuse timer, detonation VFX/SFX (using LightWarsPrivate kaboom.wav when present),
	/// flashbang screen blinding, and smoke cloud occlusion.
	/// </summary>
	public class GadgetSystem : MonoBehaviour
	{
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

		public float FlashAlpha { get; private set; }
		public static Sprite FlashSprite {
			get { return PhantomTheme.ImageSprite("LightWarsPrivate/UI/flash_bang_1"); }
		}

		public float CooldownRemaining(GadgetKind kind) {
			float until;
			if (!cooldownUntil.TryGetValue(kind, out until)) return 0f;
			return Mathf.Max(0f, until - Time.unscaledTime);
		}

		public bool TryThrow(GadgetKind kind, Vector3 origin, Vector3 dir, Transform parent) {
			if (CooldownRemaining(kind) > 0f) return false;
			if (!loadedAudio) {
				loadedAudio = true;
				kaboomClip = Resources.Load<AudioClip>("LightWarsPrivate/Audio/kaboom");
			}
			float cd = kind == GadgetKind.Frag ? 6f : (kind == GadgetKind.Flash ? 7f : 8f);
			cooldownUntil[kind] = Time.unscaledTime + cd;

			var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
			go.name = "Gadget_" + kind;
			var col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(parent, false);
			go.transform.position = origin + dir * 0.45f;
			go.transform.localScale = Vector3.one * 0.16f;
			var r = go.GetComponent<Renderer>();
			Color c = kind == GadgetKind.Frag ? PhantomTheme.Danger : (kind == GadgetKind.Flash ? PhantomTheme.Yellow : PhantomTheme.Dim);
			r.material = PhantomMaterials.Get(c);
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			r.receiveShadows = false;

			active.Add(new ActiveGadget {
				kind = kind,
				go = go,
				pos = go.transform.position,
				vel = dir.normalized * 9.5f + Vector3.up * 3.8f,
				detonateAt = Time.unscaledTime + 1.35f,
				detonated = false,
				cleanupAt = 0f
			});
			PhantomAudio.PlayAux("weapon_switch", 0.7f, 1.15f);
			return true;
		}

		private void Update() {
			float dt = Time.unscaledDeltaTime;
			float now = Time.unscaledTime;
			FlashAlpha = Mathf.MoveTowards(FlashAlpha, 0f, dt * 0.65f);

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
					if (g.go != null) g.go.transform.position = g.pos;
					if (now >= g.detonateAt) Detonate(g, now);
				} else if (now >= g.cleanupAt) {
					if (g.go != null) Destroy(g.go);
					active.RemoveAt(i);
				}
			}
		}

		private void Detonate(ActiveGadget g, float now) {
			g.detonated = true;
			if (g.kind == GadgetKind.Frag) {
				g.cleanupAt = now + 0.35f;
				if (g.go != null) g.go.transform.localScale = Vector3.one * 2.4f;
				if (kaboomClip != null) AudioSource.PlayClipAtPoint(kaboomClip, g.pos, Mathf.Clamp01(PhantomSettings.SfxVolume));
				else PhantomAudio.PlayAux3D("impact_metal", g.pos, 1f, 0.7f, 2f, 35f);
				PhantomHaptics.Pulse(90, 240);
			} else if (g.kind == GadgetKind.Flash) {
				g.cleanupAt = now + 0.25f;
				if (g.go != null) g.go.transform.localScale = Vector3.one * 3.0f;
				FlashAlpha = 0.92f;
				PhantomAudio.PlayAux("hitmarker", 0.9f, 1.8f);
				PhantomHaptics.Pulse(55, 200);
			} else {
				// Smoke cloud persists for 6s to block line of sight.
				g.cleanupAt = now + 6.0f;
				if (g.go != null) {
					g.go.transform.localScale = new Vector3(3.6f, 2.4f, 3.6f);
					var r = g.go.GetComponent<Renderer>();
					if (r != null) r.material = PhantomMaterials.Get(PhantomTheme.WithAlpha(PhantomTheme.PhText5, 0.65f));
				}
				PhantomAudio.PlayAux3D("impact_wall", g.pos, 0.7f, 0.8f, 2f, 24f);
			}
		}
	}
}
