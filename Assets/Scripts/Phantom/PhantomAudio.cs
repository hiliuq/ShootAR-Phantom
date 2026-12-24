using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Persistent audio hub: pooled SFX, per-weapon shot variant rotation, looping music
	/// with fade, and master/music/SFX volume wiring. Clips live under Resources/Audio.
	/// </summary>
	public class PhantomAudio : MonoBehaviour
	{
		private static PhantomAudio inst;
		private const int PoolSize = 10;
		private const int Pool3DSize = 8;
		private readonly List<AudioSource> pool = new List<AudioSource>();
		private readonly List<AudioSource> pool3d = new List<AudioSource>();
		private int pool3dIndex;
		private readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
		private readonly Dictionary<string, int> lastVariant = new Dictionary<string, int>();
		private AudioSource music;
		private string currentMusicKey = "";
		private string wantedMusic = "";
		private float musicGain;
		private int poolIndex;
		private bool init;

		public static PhantomAudio Instance {
			get {
				Ensure();
				return inst;
			}
		}

		public static void Ensure() {
			if (inst != null) return;
			var existing = FindObjectOfType<PhantomAudio>();
			if (existing != null) { inst = existing; inst.Init(); return; }
			var go = new GameObject("PhantomAudio");
			DontDestroyOnLoad(go);
			inst = go.AddComponent<PhantomAudio>();
			inst.Init();
		}

		private void Awake() { if (inst == null) inst = this; Init(); }

		private void Init() {
			if (init) return;
			init = true;
			if (inst == null) inst = this;
			for (int i = 0; i < PoolSize; i++) {
				var s = gameObject.AddComponent<AudioSource>();
				s.playOnAwake = false;
				s.spatialBlend = 0f;
				s.ignoreListenerPause = true;
				pool.Add(s);
			}
			for (int i = 0; i < Pool3DSize; i++) {
				var child = new GameObject("Sfx3D_" + i);
				child.transform.SetParent(transform, false);
				var s = child.AddComponent<AudioSource>();
				s.playOnAwake = false;
				s.spatialBlend = 1f;
				s.rolloffMode = AudioRolloffMode.Logarithmic;
				s.dopplerLevel = 0f;
				s.ignoreListenerPause = true;
				pool3d.Add(s);
			}
			music = gameObject.AddComponent<AudioSource>();
			music.playOnAwake = false; music.loop = true; music.spatialBlend = 0f; music.volume = 0f;
			music.ignoreListenerPause = true;
			ApplyListenerVolume();
		}

		public static void ApplyListenerVolume() {
			AudioListener.volume = PhantomSettings.Muted ? 0f : PhantomSettings.MasterVolume;
			Configuration.SoundMuted = PhantomSettings.Muted;
		}

		private AudioClip LoadClip(string resourcePath) {
			AudioClip c;
			if (clips.TryGetValue(resourcePath, out c)) return c;
			c = Resources.Load<AudioClip>(resourcePath);
			clips[resourcePath] = c;
			return c;
		}

		private AudioSource NextSource() {
			for (int i = 0; i < pool.Count; i++) {
				poolIndex = (poolIndex + 1) % pool.Count;
				var s = pool[poolIndex];
				if (!s.isPlaying) return s;
			}
			poolIndex = (poolIndex + 1) % pool.Count;
			return pool[poolIndex];
		}

		private AudioSource NextSource3D() {
			for (int i = 0; i < pool3d.Count; i++) {
				pool3dIndex = (pool3dIndex + 1) % pool3d.Count;
				var s = pool3d[pool3dIndex];
				if (!s.isPlaying) return s;
			}
			pool3dIndex = (pool3dIndex + 1) % pool3d.Count;
			return pool3d[pool3dIndex];
		}

		public static AudioClip Clip(string auxName) {
			Ensure();
			return inst.LoadClip("Audio/Aux/" + auxName);
		}

		/// <summary>Play an auxiliary clip from Resources/Audio/Aux.</summary>
		public static void PlayAux(string name, float volume = 1f, float pitch = 1f) {
			Ensure();
			inst.PlayClipInternal(inst.LoadClip("Audio/Aux/" + name), volume, pitch);
		}

		public static void PlayUi(string name) {
			float v = name == "ui_click" ? 0.55f : 0.7f;
			PlayAux(name, v, 1f);
		}

		private void PlayClipInternal(AudioClip clip, float volume, float pitch) {
			if (clip == null) return;
			var s = NextSource();
			Configure2D(s);
			s.pitch = pitch;
			s.volume = Mathf.Clamp01(volume * PhantomSettings.SfxVolume);
			s.clip = clip;
			s.Play();
		}

		private static void Configure2D(AudioSource s) {
			s.spatialBlend = 0f;
			s.rolloffMode = AudioRolloffMode.Logarithmic;
			s.dopplerLevel = 0f;
		}

		/// <summary>Play an auxiliary clip positionally in 3D (distance attenuation + stereo panning).</summary>
		public static void PlayAux3D(string name, Vector3 worldPos, float volume = 1f, float pitch = 1f, float minDist = 1.5f, float maxDist = 26f) {
			Ensure();
			AudioClip clip = inst.LoadClip("Audio/Aux/" + name);
			if (clip == null) return;
			AudioSource s = inst.NextSource3D();
			s.transform.position = worldPos;
			s.minDistance = Mathf.Max(0.1f, minDist);
			s.maxDistance = Mathf.Max(s.minDistance + 0.5f, maxDist);
			s.pitch = pitch;
			s.volume = Mathf.Clamp01(volume * PhantomSettings.SfxVolume);
			s.clip = clip;
			s.Play();
		}

		public static void PlayWeaponFire3D(string weaponId, Vector3 worldPos, float volume = 0.9f) {
			Ensure();
			var spec = Net.WeaponCatalog.Get(weaponId);
			string baseName = spec != null && !string.IsNullOrEmpty(spec.FireSound) ? spec.FireSound : weaponId;
			AudioClip clip = inst.LoadClip("Audio/Weapons/" + weaponId + "_1");
			if (clip == null) clip = inst.LoadClip("Audio/Weapons/" + baseName + "_1");
			if (clip == null) return;
			AudioSource s = inst.NextSource3D();
			s.transform.position = worldPos;
			s.minDistance = 2f;
			s.maxDistance = 32f;
			s.pitch = 1f + Random.Range(-0.04f, 0.04f);
			s.volume = Mathf.Clamp01(volume * PhantomSettings.SfxVolume);
			s.clip = clip;
			s.Play();
		}

		/// <summary>Play a weapon fire clip (<c>Audio/Weapons/&lt;id&gt;_&lt;n&gt;</c>) rotating variants so repeats sound less mechanical.</summary>
		public static void PlayWeaponFire(string weaponId, float volume = 1f, float pitchJitter = 0.04f) {
			Ensure();
			inst.PlayWeaponInternal(weaponId, volume, pitchJitter);
		}

		private void PlayWeaponInternal(string weaponId, float volume, float pitchJitter) {
			if (string.IsNullOrEmpty(weaponId)) return;
			var spec = Net.WeaponCatalog.Get(weaponId);
			int variants = spec != null ? Mathf.Max(1, spec.FireVariants) : 3;
			int last;
			lastVariant.TryGetValue(weaponId, out last);
			int pick = Random.Range(1, variants + 1);
			if (variants > 1 && pick == last) pick = (pick % variants) + 1;
			lastVariant[weaponId] = pick;
			AudioClip clip = LoadClip("Audio/Weapons/" + weaponId + "_" + pick);
			if (clip == null) clip = LoadClip("Audio/Weapons/" + weaponId + "_1");
			if (clip == null) {
				// Some catalogue ids share another clip name prefix (e.g. compact_smg); try first three variants of base sound.
				string baseName = spec != null && !string.IsNullOrEmpty(spec.FireSound) ? spec.FireSound : weaponId;
				for (int i = 1; i <= 3 && clip == null; i++) clip = LoadClip("Audio/Weapons/" + baseName + "_" + i);
			}
			float pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
			PlayClipInternal(clip, volume, pitch);
		}

		public static void PlayReload(string weaponId) {
			var spec = Net.WeaponCatalog.Get(weaponId);
			string sound = spec != null && !string.IsNullOrEmpty(spec.ReloadSound) ? spec.ReloadSound : "reload_mag_out";
			Now(sound, 0.8f);
			if (sound != "reload_mag_in") Now("reload_mag_in", 0.7f);
		}

		private static void Now(string aux, float vol) {
			Ensure();
			inst.PlayClipInternal(inst.LoadClip("Audio/Aux/" + aux), vol, 1f);
		}

		/// <summary>Play (or keep) a looping track from Resources/Audio/Music; pass null/empty to fade out.</summary>
		public static void PlayMusic(string track) {
			Ensure();
			inst.wantedMusic = track ?? "";
		}

		public static void StopMusic() { PlayMusic(""); }

		private void Update() {
			ApplyListenerVolume();
			float target = string.IsNullOrEmpty(wantedMusic) ? 0f : PhantomSettings.MusicVolume;
			musicGain = Mathf.MoveTowards(musicGain, target, Time.unscaledDeltaTime * 1.6f);
			music.volume = musicGain;
			if (!string.IsNullOrEmpty(wantedMusic) && wantedMusic != currentMusicKey) {
				if (musicGain <= 0.01f) {
					AudioClip c = LoadClip("Audio/Music/" + wantedMusic);
					currentMusicKey = wantedMusic;
					if (c != null) {
						music.clip = c; music.loop = true; music.time = 0f; music.Play();
					}
				}
			}
			else if (string.IsNullOrEmpty(wantedMusic) && musicGain <= 0.01f && music.isPlaying) {
				music.Stop(); currentMusicKey = "";
			}
		}
	}
}
