using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>Enemy archetypes for the offline wave survival mode (Phantom Solo PvE).</summary>
	public enum DroneArchetype { Scout, Shield, Bomber, Sniper, Swarm, BossQueen }

	/// <summary>
	/// Offline Solo PvE Wave &amp; Boss Director. Ten escalating waves built from six drone archetypes
	/// (Scout, Shield, Bomber, Sniper, Swarm and the Boss Queen on every third wave). Drones orbit
	/// the real-world player position, fire visible bolts that hurt the player through
	/// <see cref="OnPlayerDamage"/>, and award XP / coins / score through <see cref="OnKill"/>.
	/// </summary>
	public class SoloDirector : MonoBehaviour
	{
		public const int FinalWave = 10;

		public int Wave { get; private set; }
		public int Score { get; private set; }
		public int AliveCount { get { return drones.Count; } }
		public bool BossActive { get { return boss != null; } }
		public float BossHealth01 { get { return boss != null && boss.maxHp > 0f ? Mathf.Clamp01(boss.hp / boss.maxHp) : 0f; } }
		public string StatusText { get; private set; } = "";
		public bool Running { get { return running; } }
		public bool Finished { get; private set; }
		public bool BetweenWaves { get { return running && drones.Count == 0 && !Finished; } }
		public float NextWaveIn { get { return nextWaveAt > 0f ? Mathf.Max(0f, nextWaveAt - Time.unscaledTime) : 0f; } }
		public int TotalKills { get; private set; }

		// Callbacks wired by PhantomSingle (all optional).
		public Action<DroneArchetype, int, Vector3> OnKill;
		public Action<float, Vector3> OnPlayerDamage;
		public Action<int, bool> OnWaveStart;
		public Action<int, string> OnCoinsEarned;
		public Action OnAllWavesCleared;
		public int SessionCoins { get; private set; }
		private bool waveRewardClaimed;

		private class DroneUnit
		{
			public DroneArchetype kind;
			public GameObject go;
			public Vector3 pos;
			public float hp;
			public float maxHp;
			public float speed;
			public float orbitAngle;
			public float orbitRadius;
			public float height;
			public float shootAt;
			public float shootInterval;
			public float radius;
			public readonly List<Transform> rotors = new List<Transform>();
			public float stunUntil;
			public float bobbing;
		}

		private class EnemyShot
		{
			public GameObject go;
			public Vector3 from, to;
			public float t, duration, damage;
			public bool resolved;
		}

		private readonly List<DroneUnit> drones = new List<DroneUnit>();
		private readonly List<EnemyShot> shots = new List<EnemyShot>();
		private Transform targetCam;
		private Transform worldRoot;
		private DroneUnit boss;
		private float nextWaveAt;
		private bool running;
		private bool paused;
		private Vector3 lastCenter;
		private bool hasCenter;

		public void StartSolo(Transform world, Transform cameraT) {
			worldRoot = world != null ? world : (cameraT != null ? cameraT.root : null);
			targetCam = cameraT;
			Wave = 0;
			Score = 0;
			TotalKills = 0;
			SessionCoins = 0;
			waveRewardClaimed = false;
			Finished = false;
			paused = false;
			running = true;
			nextWaveAt = 0f;
			hasCenter = false;
			ClearAll();
			SpawnNextWave();
		}

		public void StopSolo() {
			running = false;
			paused = false;
			ClearAll();
		}

		/// <summary>Temporarily freeze combat (pause overlays / loading). Wave timers and shots stop too.</summary>
		public void SetPaused(bool value) { paused = value; }

		private void ClearAll() {
			for (int i = 0; i < drones.Count; i++) {
				if (drones[i].go != null) Destroy(drones[i].go);
			}
			drones.Clear();
			boss = null;
			for (int i = 0; i < shots.Count; i++) {
				if (shots[i].go != null) Destroy(shots[i].go);
			}
			shots.Clear();
		}

		// ==================================================================
		// Wave composition
		// ==================================================================
		private void SpawnNextWave() {
			if (!running) return;
			Wave++;
			nextWaveAt = 0f;
			waveRewardClaimed = false;
			bool isBossWave = Wave % 3 == 0;
			if (isBossWave) {
				boss = SpawnDrone(DroneArchetype.BossQueen);
				int guards = Wave / 3 + 1; // wave 3 -> 2, wave 6 -> 3, wave 9 -> 4
				for (int i = 0; i < guards; i++) {
					if (Wave >= 6 && i == 0) SpawnDrone(DroneArchetype.Sniper);
					else SpawnDrone(i % 2 == 0 ? DroneArchetype.Shield : DroneArchetype.Scout);
				}
				StatusText = "WAVE " + Wave + " / " + FinalWave + "  ·  BOSS DRONE QUEEN";
			}
			else {
				boss = null;
				int budget = Mathf.Min(11, 1 + Wave); // wave 1 -> 2 drones, +1 each wave, cap 11
				int spawned = 0;
				int i = 0;
				while (spawned < budget) {
					DroneArchetype k = PickArchetype(i, spawned, budget);
					if (k == DroneArchetype.Swarm) {
						// Swarm arrives as a tight pair (counts as one budget slot).
						SpawnDrone(DroneArchetype.Swarm);
						SpawnDrone(DroneArchetype.Swarm);
						spawned += 1;
					}
					else {
						SpawnDrone(k);
						spawned += 1;
					}
					i++;
				}
				StatusText = "WAVE " + Wave + " / " + FinalWave + "  ·  " + drones.Count + " DRONE";
			}
			PhantomAudio.PlayAux("match_start", 0.8f);
			if (OnWaveStart != null) OnWaveStart(Wave, isBossWave);
		}

		private DroneArchetype PickArchetype(int index, int spawned, int budget) {
			if (Wave >= 2 && index == 0) return DroneArchetype.Shield;
			if (Wave >= 2 && index == 2) return DroneArchetype.Bomber;
			if (Wave >= 3 && index == 3) return DroneArchetype.Sniper;
			if (Wave >= 4 && index == 4) return DroneArchetype.Swarm;
			if (Wave >= 5 && index == 5) return DroneArchetype.Shield;
			if (Wave >= 6 && index == 6) return DroneArchetype.Bomber;
			if (Wave >= 7 && index == 7) return DroneArchetype.Sniper;
			if (Wave >= 8 && index == 8) return DroneArchetype.Swarm;
			return DroneArchetype.Scout;
		}

		private DroneUnit SpawnDrone(DroneArchetype kind) {
			if (worldRoot == null && targetCam == null) return null;
			float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
			float radius, y, sz, hp, speed, rate;
			Color c;
			PrimitiveType shape = PrimitiveType.Cube;
			switch (kind) {
				case DroneArchetype.BossQueen:
					radius = 8.0f; y = 2.3f; sz = 1.35f; hp = 620f + Wave * 90f; speed = 0.75f; rate = 2.1f;
					c = PhantomTheme.Purple; shape = PrimitiveType.Sphere; break;
				case DroneArchetype.Shield:
					radius = UnityEngine.Random.Range(6.0f, 8.5f); y = 1.65f; sz = 0.72f; hp = 140f + Wave * 8f; speed = 1.05f; rate = 3.4f;
					c = PhantomTheme.Cyan; break;
				case DroneArchetype.Bomber:
					radius = UnityEngine.Random.Range(7.5f, 9.5f); y = 1.35f; sz = 0.58f; hp = 70f + Wave * 5f; speed = 2.35f; rate = 0f;
					c = PhantomTheme.Danger; break;
				case DroneArchetype.Sniper:
					radius = UnityEngine.Random.Range(9.5f, 12.0f); y = 2.15f; sz = 0.5f; hp = 85f + Wave * 6f; speed = 0.45f; rate = 3.2f;
					c = PhantomTheme.PhText4; shape = PrimitiveType.Capsule; break;
				case DroneArchetype.Swarm:
					radius = UnityEngine.Random.Range(4.2f, 6.4f); y = 1.2f; sz = 0.34f; hp = 34f + Wave * 3f; speed = 1.9f; rate = 2.6f;
					c = PhantomTheme.Yellow; shape = PrimitiveType.Sphere; break;
				default: // Scout
					radius = UnityEngine.Random.Range(5.5f, 9.5f); y = 1.6f; sz = 0.5f; hp = 65f + Wave * 6f; speed = 1.45f; rate = 2.9f;
					c = PhantomTheme.Yellow; break;
			}

			Vector3 pos = OrbitPoint(SpawnCenter(), angle, radius, y);
			GameObject go = null;
			List<Transform> rotors = null;
			if (worldRoot != null) {
				go = BuildDroneVisual(kind, c, sz, out rotors);
				go.name = "Drone_" + kind;
				go.transform.SetParent(worldRoot, false);
				go.transform.position = pos;
			}

			float radiusHit = kind == DroneArchetype.BossQueen ? 1.05f : sz * 0.85f + 0.14f;
			var d = new DroneUnit {
				kind = kind, go = go, pos = pos, hp = hp, maxHp = hp, speed = speed,
				orbitAngle = angle, orbitRadius = radius, height = y, radius = radiusHit,
				shootAt = Time.unscaledTime + UnityEngine.Random.Range(1.4f, 2.6f),
				shootInterval = rate, bobbing = UnityEngine.Random.Range(0f, 6.28f)
			};
			if (rotors != null) d.rotors.AddRange(rotors);
			drones.Add(d);
			return d;
		}

		private static GameObject DronePart(Transform parent, PrimitiveType type, string name, Vector3 pos, Vector3 euler, Vector3 scale, Color color) {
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

		/// <summary>Quadcopter model matching the reference photos: rounded hull, four diagonal arms,
		/// motors with spinning rotor discs, gimbal camera, landing legs; bomber/boss carry payload.</summary>
		private GameObject BuildDroneVisual(DroneArchetype kind, Color accent, float sz, out List<Transform> rotors) {
			rotors = new List<Transform>();
			var root = new GameObject("DroneBody");
			Color hull = PhantomTheme.PhSurface5;
			Color dark = PhantomTheme.PhSurface2;
			Color metal = PhantomTheme.PhLine4;
			float s = sz;
			// Hull (flattened dome shell)
			DronePart(root.transform, PrimitiveType.Sphere, "Hull", Vector3.zero, Vector3.zero, new Vector3(1.15f * s, 0.52f * s, 1.45f * s), hull);
			DronePart(root.transform, PrimitiveType.Cube, "Belly", new Vector3(0f, -0.16f * s, 0f), Vector3.zero, new Vector3(0.72f * s, 0.30f * s, 0.95f * s), dark);
			DronePart(root.transform, PrimitiveType.Cylinder, "TopDome", new Vector3(0f, 0.20f * s, -0.08f * s), Vector3.zero, new Vector3(0.62f * s, 0.22f * s, 0.62f * s), metal);
			// Accent stripe + eye sensor (kind colour kept subtle on the nose)
			DronePart(root.transform, PrimitiveType.Cube, "NoseStripe", new Vector3(0f, 0.05f * s, 0.66f * s), Vector3.zero, new Vector3(0.34f * s, 0.10f * s, 0.06f * s), accent);
			DronePart(root.transform, PrimitiveType.Sphere, "Eye", new Vector3(0f, -0.02f * s, 0.70f * s), Vector3.zero, new Vector3(0.20f * s, 0.20f * s, 0.12f * s), PhantomTheme.PhBad);
			// Four diagonal arms with motors + rotors
			float armLen = 1.05f * s;
			for (int i = 0; i < 4; i++) {
				float sx = (i == 0 || i == 3) ? 1f : -1f;
				float szn = (i < 2) ? 1f : -1f;
				Vector3 motorPos = new Vector3(sx * armLen * 0.78f, 0.10f * s, szn * armLen * 0.78f);
				var arm = DronePart(root.transform, PrimitiveType.Cylinder, "Arm" + i, motorPos * 0.5f + new Vector3(0f, 0.06f * s, 0f),
					new Vector3(52f * szn, 0f, -52f * sx), new Vector3(0.10f * s, armLen * 0.62f, 0.10f * s), dark);
				arm.transform.Rotate(0f, i * 90f, 0f, Space.Self);
				DronePart(root.transform, PrimitiveType.Cylinder, "Motor" + i, motorPos, Vector3.zero, new Vector3(0.20f * s, 0.16f * s, 0.20f * s), metal);
				var rotor = DronePart(root.transform, PrimitiveType.Cylinder, "Rotor" + i, motorPos + new Vector3(0f, 0.10f * s, 0f), Vector3.zero,
					new Vector3(0.92f * s, 0.018f * s, 0.92f * s), PhantomTheme.WithAlpha(PhantomTheme.PhText5, 0.55f));
				rotors.Add(rotor.transform);
				DronePart(root.transform, PrimitiveType.Sphere, "MotorCap" + i, motorPos + new Vector3(0f, 0.12f * s, 0f), Vector3.zero, new Vector3(0.14f * s, 0.10f * s, 0.14f * s), dark);
			}
			// Gimbal camera under the nose
			DronePart(root.transform, PrimitiveType.Sphere, "Gimbal", new Vector3(0f, -0.30f * s, 0.34f * s), Vector3.zero, new Vector3(0.26f * s, 0.26f * s, 0.26f * s), dark);
			DronePart(root.transform, PrimitiveType.Cylinder, "GimbalLens", new Vector3(0f, -0.30f * s, 0.48f * s), new Vector3(90f, 0f, 0f), new Vector3(0.13f * s, 0.06f * s, 0.13f * s), PhantomTheme.PhText2);
			// Landing legs
			for (int i = -1; i <= 1; i += 2) {
				DronePart(root.transform, PrimitiveType.Cylinder, "Leg" + i, new Vector3(i * 0.34f * s, -0.38f * s, 0f), new Vector3(0f, 0f, i * 18f), new Vector3(0.055f * s, 0.42f * s, 0.055f * s), metal);
				DronePart(root.transform, PrimitiveType.Cube, "Foot" + i, new Vector3(i * 0.46f * s, -0.58f * s, 0f), Vector3.zero, new Vector3(0.10f * s, 0.045f * s, 0.52f * s), dark);
			}
			// Antennas
			DronePart(root.transform, PrimitiveType.Cylinder, "AntennaL", new Vector3(-0.18f * s, 0.42f * s, -0.30f * s), new Vector3(0f, 0f, 14f), new Vector3(0.03f * s, 0.30f * s, 0.03f * s), dark);
			DronePart(root.transform, PrimitiveType.Cylinder, "AntennaR", new Vector3(0.18f * s, 0.42f * s, -0.30f * s), new Vector3(0f, 0f, -14f), new Vector3(0.03f * s, 0.30f * s, 0.03f * s), dark);
			if (kind == DroneArchetype.Bomber || kind == DroneArchetype.BossQueen) {
				// Underslung payload bomblets.
				DronePart(root.transform, PrimitiveType.Cylinder, "Payload", new Vector3(0f, -0.42f * s, -0.10f * s), new Vector3(90f, 0f, 0f), new Vector3(0.30f * s, 0.55f * s, 0.30f * s), PhantomTheme.PhSurface3);
				DronePart(root.transform, PrimitiveType.Sphere, "PayloadNose", new Vector3(0f, -0.42f * s, 0.20f * s), Vector3.zero, new Vector3(0.30f * s, 0.30f * s, 0.20f * s), metal);
			}
			if (kind == DroneArchetype.BossQueen) {
				DronePart(root.transform, PrimitiveType.Cylinder, "BossSpine", new Vector3(0f, 0.34f * s, -0.18f * s), new Vector3(90f, 0f, 0f), new Vector3(0.16f * s, 0.60f * s, 0.16f * s), accent);
				DronePart(root.transform, PrimitiveType.Sphere, "BossCore", new Vector3(0f, 0.10f * s, 0.30f * s), Vector3.zero, new Vector3(0.44f * s, 0.34f * s, 0.30f * s), accent);
			}
			if (kind == DroneArchetype.Shield) {
				DronePart(root.transform, PrimitiveType.Cube, "ShieldPlate", new Vector3(0f, 0f, 0.52f * s), Vector3.zero, new Vector3(0.95f * s, 0.85f * s, 0.07f * s), PhantomTheme.WithAlpha(accent, 0.85f));
			}
			if (kind == DroneArchetype.Sniper) {
				DronePart(root.transform, PrimitiveType.Cylinder, "SniperBarrel", new Vector3(0f, -0.06f * s, 0.80f * s), new Vector3(90f, 0f, 0f), new Vector3(0.07f * s, 0.55f * s, 0.07f * s), dark);
			}
			return root;
		}

		/// <summary>Stun every drone inside radius of a flashbang detonation (solo).</summary>
		public void StunDronesNear(Vector3 pos, float radius, float duration) {
			float until = Time.unscaledTime + duration;
			for (int i = 0; i < drones.Count; i++) {
				if (Vector3.Distance(drones[i].pos, pos) <= radius) drones[i].stunUntil = until;
			}
		}

		private Vector3 SpawnCenter() {
			if (targetCam != null) return new Vector3(targetCam.position.x, 0f, targetCam.position.z);
			return Vector3.zero;
		}

		private static Vector3 OrbitPoint(Vector3 center, float angle, float radius, float y) {
			return center + new Vector3(Mathf.Sin(angle) * radius, y, Mathf.Cos(angle) * radius);
		}

		// ==================================================================
		// Player shooting against drones
		// ==================================================================
		/// <summary>Sphere-casts the shot against active drones. Returns true if any drone was hit.</summary>
		public bool TryHit(Vector3 origin, Vector3 dir, float damage, string weaponId, out bool killed) {
			killed = false;
			if (Finished || paused || !running || drones.Count == 0) return false;
			if (dir.sqrMagnitude < 1e-6f) return false;
			dir.Normalize();
			float bestDist = 60f;
			int bestIdx = -1;
			for (int i = 0; i < drones.Count; i++) {
				DroneUnit d = drones[i];
				Vector3 to = d.pos - origin;
				float proj = Vector3.Dot(to, dir);
				if (proj < 0.2f || proj > bestDist) continue;
				float perpSq = Mathf.Max(0f, to.sqrMagnitude - proj * proj);
				if (perpSq <= d.radius * d.radius) {
					bestDist = proj;
					bestIdx = i;
				}
			}
			if (bestIdx < 0) return false;

			DroneUnit hit = drones[bestIdx];
			float dealt = damage;
			if (hit.kind == DroneArchetype.Shield) dealt *= 0.72f; // frontal plating shrugs off some damage
			hit.hp -= dealt;
			if (hit.hp <= 0f) {
				killed = true;
				int pts = ScoreFor(hit.kind);
				Score += pts;
				TotalKills++;
				DroneArchetype k = hit.kind;
				Vector3 deathPos = hit.pos;
				bool wasBoss = k == DroneArchetype.BossQueen;
				int extraCoins = CoinRewardFor(k);
				int killCoins = ProgressionStore.RecordKill(weaponId, false) + extraCoins;
				if (extraCoins > 0) ProgressionStore.GrantCoins(extraCoins);
				SessionCoins += killCoins;
				PhantomAudio.PlayAux3D("kill_confirm", deathPos, 0.9f, 1f, 2f, 30f);
				if (wasBoss) PhantomAudio.PlayAux("victory", 0.55f);
				if (hit.go != null) Destroy(hit.go);
				drones.RemoveAt(bestIdx);
				if (hit == boss) boss = FindBoss();
				if (OnKill != null) OnKill(k, pts, deathPos);
				if (OnCoinsEarned != null) OnCoinsEarned(killCoins, "HẠ " + KindLabel(k));
				HandleWaveCleared();
			}
			else {
				PhantomAudio.PlayAux("hit_target", 0.7f, 1.05f);
			}
			return true;
		}

		private DroneUnit FindBoss() {
			for (int i = 0; i < drones.Count; i++) if (drones[i].kind == DroneArchetype.BossQueen) return drones[i];
			return null;
		}

		public static string KindLabel(DroneArchetype k) {
			switch (k) {
				case DroneArchetype.Shield: return "KHIÊN";
				case DroneArchetype.Bomber: return "BOMBER";
				case DroneArchetype.Sniper: return "BẮN TỈA";
				case DroneArchetype.Swarm: return "SWARM";
				case DroneArchetype.BossQueen: return "BOSS QUEEN";
				default: return "SCOUT";
			}
		}

		private static int CoinRewardFor(DroneArchetype k) {
			switch (k) {
				case DroneArchetype.BossQueen: return 90;
				case DroneArchetype.Sniper: return 12;
				case DroneArchetype.Shield: return 10;
				case DroneArchetype.Bomber: return 8;
				case DroneArchetype.Scout: return 6;
				case DroneArchetype.Swarm: return 4;
				default: return 5;
			}
		}

		private void AwardWaveCoins(int coins, string reason) {
			if (coins <= 0) return;
			ProgressionStore.GrantCoins(coins);
			SessionCoins += coins;
			if (OnCoinsEarned != null) OnCoinsEarned(coins, reason);
		}

		private static int ScoreFor(DroneArchetype k) {
			switch (k) {
				case DroneArchetype.BossQueen: return 500;
				case DroneArchetype.Sniper: return 150;
				case DroneArchetype.Shield: return 120;
				case DroneArchetype.Bomber: return 80;
				case DroneArchetype.Swarm: return 50;
				default: return 100;
			}
		}

		private void HandleWaveCleared() {
			if (drones.Count > 0) return;
			boss = null;
			if (!waveRewardClaimed) {
				waveRewardClaimed = true;
				AwardWaveCoins(10 + Wave * 5, "HOÀN THÀNH WAVE " + Wave);
			}
			if (Wave >= FinalWave) {
				Finished = true;
				StatusText = "HOÀN THÀNH " + FinalWave + " WAVE!";
				nextWaveAt = 0f;
				PhantomAudio.PlayAux("victory", 0.9f);
				if (OnAllWavesCleared != null) OnAllWavesCleared();
			}
			else {
				nextWaveAt = Time.unscaledTime + 3.0f;
				StatusText = "HOÀN THÀNH WAVE " + Wave + "  ·  WAVE " + (Wave + 1) + " SAU " + Mathf.CeilToInt(NextWaveIn) + "s";
				PhantomAudio.PlayAux("ui_notify", 0.75f);
			}
		}

		// ==================================================================
		// Per-frame drone AI + enemy projectiles
		// ==================================================================
		private void Update() {
			if (!running || targetCam == null) return;
			if (Time.timeScale <= 0f) return;
			float dt = Time.unscaledDeltaTime;
			if (dt <= 0f) return;
			float now = Time.unscaledTime;
			Vector3 playerPos = targetCam.position;
			Vector3 center = new Vector3(playerPos.x, 0f, playerPos.z);

			if (drones.Count == 0 && !Finished && nextWaveAt > 0f && now >= nextWaveAt) {
				SpawnNextWave();
			}

			// ---- Drone movement & attacks ----
			for (int i = drones.Count - 1; i >= 0; i--) {
				DroneUnit d = drones[i];
				if (d == null) { drones.RemoveAt(i); continue; }
				float angSpeed = d.kind == DroneArchetype.Sniper ? 0.16f : (d.kind == DroneArchetype.Bomber ? 0.22f : 0.34f);
				d.orbitAngle += d.speed * angSpeed * dt;
				if (d.kind == DroneArchetype.Bomber) {
					d.orbitRadius = Mathf.MoveTowards(d.orbitRadius, 0.9f, 1.25f * dt);
					if (d.orbitRadius <= 1.05f) {
						// Detonates next to the player.
						Vector3 bp = d.pos;
						Destroy(d.go);
						drones.RemoveAt(i);
						if (d == boss) boss = FindBoss();
						ExplodeAt(bp, 1.5f);
						HandleWaveCleared();
						continue;
					}
				}

				float bob = Mathf.Sin(now * 2.2f + d.bobbing) * 0.16f;
				Vector3 orbit = OrbitPoint(center, d.orbitAngle, d.orbitRadius, d.height + bob);
				d.pos = Vector3.Lerp(d.pos, orbit, Mathf.Clamp01(dt * (d.kind == DroneArchetype.BossQueen ? 2.2f : 4.5f)));
				if (d.go != null) {
					d.go.transform.position = d.pos;
					d.go.transform.rotation = Quaternion.LookRotation(center - d.pos, Vector3.up);
					bool stunned = now < d.stunUntil;
					if (!stunned) d.go.transform.Rotate(0f, 20f * dt, 0f, Space.World);
				}
				for (int ri = 0; ri < d.rotors.Count; ri++) {
					if (d.rotors[ri] != null) d.rotors[ri].Rotate(0f, (ri % 2 == 0 ? 1400f : -1400f) * dt, 0f, Space.Self);
				}

				if (d.shootInterval > 0f && now >= d.shootAt && now >= d.stunUntil) {
					Vector3 toPlayer = (playerPos - d.pos);
					float dist = toPlayer.magnitude;
					if (dist <= (d.kind == DroneArchetype.Sniper ? 16f : 13f)) {
						d.shootAt = now + d.shootInterval * UnityEngine.Random.Range(0.85f, 1.2f);
						FireBolt(d, playerPos + UnityEngine.Vector3.up * -0.25f, now);
					}
					else d.shootAt = now + 0.5f;
				}
			}

			// ---- Enemy projectiles ----
			for (int i = shots.Count - 1; i >= 0; i--) {
				EnemyShot s = shots[i];
				s.t += dt / Mathf.Max(0.05f, s.duration);
				float k = Mathf.Clamp01(s.t);
				Vector3 p = Vector3.Lerp(s.from, s.to, k);
				if (s.go != null) s.go.transform.position = p;
				if (k >= 1f) {
					if (!s.resolved) {
						s.resolved = true;
						DamagePlayer(s.damage, s.to);
					}
					if (s.go != null) Destroy(s.go);
					shots.RemoveAt(i);
				}
			}

			// Update "next wave in Xs" countdown text while waiting.
			if (drones.Count == 0 && !Finished && nextWaveAt > 0f) {
				StatusText = "HOÀN THÀNH WAVE " + Wave + "  ·  WAVE " + (Wave + 1) + " SAU " + Mathf.CeilToInt(NextWaveIn) + "s";
			}
		}

		private void FireBolt(DroneUnit d, Vector3 target, float now) {
			float dmg;
			float speed;
			Color col;
			switch (d.kind) {
				case DroneArchetype.BossQueen: dmg = 1.0f; speed = 8.5f; col = PhantomTheme.Purple; break;
				case DroneArchetype.Sniper: dmg = 1.25f; speed = 15f; col = PhantomTheme.PhText4; break;
				case DroneArchetype.Shield: dmg = 0.75f; speed = 9f; col = PhantomTheme.Cyan; break;
				case DroneArchetype.Swarm: dmg = 0.35f; speed = 9f; col = PhantomTheme.Yellow; break;
				default: dmg = 0.6f; speed = 9f; col = PhantomTheme.Yellow; break;
			}
			PhantomAudio.PlayAux3D("enemy_shot", d.pos, 0.55f, 1.1f, 1.5f, 24f);

			int bolts = d.kind == DroneArchetype.BossQueen ? 3 : 1;
			for (int b = 0; b < bolts; b++) {
				Vector3 to = target;
				if (bolts > 1) {
					Vector3 side = Vector3.Cross(Vector3.up, (target - d.pos).normalized);
					to = target + side * ((b - 1) * 1.05f);
				}
				GameObject go = null;
				Transform parent = worldRoot != null ? worldRoot : transform;
				go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
				go.name = "SoloBolt";
				Collider col2 = go.GetComponent<Collider>();
				if (col2 != null) Destroy(col2);
				go.transform.SetParent(parent, false);
				go.transform.position = d.pos;
				go.transform.localScale = Vector3.one * (d.kind == DroneArchetype.BossQueen ? 0.24f : 0.16f);
				Renderer r = go.GetComponent<Renderer>();
				if (r != null) { r.material = PhantomMaterials.Get(col); r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; }
				float dist = Vector3.Distance(d.pos, to);
				shots.Add(new EnemyShot { go = go, from = d.pos, to = to, t = 0f, duration = Mathf.Max(0.12f, dist / speed), damage = dmg });
			}
		}

		private void ExplodeAt(Vector3 pos, float damage) {
			PhantomAudio.PlayAux3D("explosion", pos, 1f, 0.9f, 2f, 28f);
			DamagePlayer(damage, pos);
			// Small flash sphere for feedback.
			if (worldRoot != null) {
				GameObject fx = GameObject.CreatePrimitive(PrimitiveType.Sphere);
				fx.name = "SoloExplosion";
				Collider c = fx.GetComponent<Collider>();
				if (c != null) Destroy(c);
				fx.transform.SetParent(worldRoot, false);
				fx.transform.position = pos;
				fx.transform.localScale = Vector3.one * 1.7f;
				Renderer r = fx.GetComponent<Renderer>();
				if (r != null) { r.material = PhantomMaterials.Get(PhantomTheme.WithAlpha(PhantomTheme.Danger, 0.5f)); r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; }
				Destroy(fx, 0.16f);
			}
		}

		private void DamagePlayer(float amount, Vector3 from) {
			if (!running || amount <= 0f) return;
			if (OnPlayerDamage != null) OnPlayerDamage(amount, from);
		}
	}
}
