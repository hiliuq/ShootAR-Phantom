using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	public enum DroneArchetype { Scout, Shield, Bomber, BossQueen }

	/// <summary>
	/// Offline Solo PvE Wave & Boss Director inspired by Light Wars AR (Scout, Shield, Bomber drones + Boss Queen).
	/// Awards XP, Coins, and kills directly to ProgressionStore.
	/// </summary>
	public class SoloDirector : MonoBehaviour
	{
		public int Wave { get; private set; }
		public int Score { get; private set; }
		public int AliveCount { get { return drones.Count; } }
		public bool BossActive { get; private set; }
		public string StatusText { get; private set; } = "";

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
			public float shootAt;
		}

		private readonly List<DroneUnit> drones = new List<DroneUnit>();
		private Transform targetCam;
		private Transform worldRoot;
		private float nextWaveAt;
		private bool running;

		public void StartSolo(Transform world, Transform cameraT) {
			worldRoot = world;
			targetCam = cameraT;
			Wave = 0;
			Score = 0;
			running = true;
			ClearAll();
			SpawnNextWave();
		}

		public void StopSolo() {
			running = false;
			ClearAll();
		}

		private void ClearAll() {
			for (int i = 0; i < drones.Count; i++) {
				if (drones[i].go != null) Destroy(drones[i].go);
			}
			drones.Clear();
			BossActive = false;
		}

		private void SpawnNextWave() {
			Wave++;
			bool isBossWave = (Wave % 3 == 0);
			if (isBossWave) {
				SpawnDrone(DroneArchetype.BossQueen);
				SpawnDrone(DroneArchetype.Scout);
				SpawnDrone(DroneArchetype.Scout);
				BossActive = true;
				StatusText = "WAVE " + Wave + "  ·  BOSS DRONE QUEEN";
			} else {
				BossActive = false;
				int count = Mathf.Min(8, 2 + Wave);
				for (int i = 0; i < count; i++) {
					DroneArchetype k = (i % 3 == 0 && Wave >= 2) ? DroneArchetype.Shield : ((i % 4 == 0 && Wave >= 2) ? DroneArchetype.Bomber : DroneArchetype.Scout);
					SpawnDrone(k);
				}
				StatusText = "WAVE " + Wave + "  ·  " + drones.Count + " DRONE";
			}
			PhantomAudio.PlayAux("match_start", 0.8f);
		}

		private void SpawnDrone(DroneArchetype kind) {
			if (worldRoot == null) return;
			float angle = Random.Range(0f, Mathf.PI * 2f);
			float radius = kind == DroneArchetype.BossQueen ? 8.5f : Random.Range(5.5f, 9.5f);
			float y = kind == DroneArchetype.BossQueen ? 2.2f : Random.Range(1.25f, 2.0f);
			Vector3 pos = new Vector3(Mathf.Sin(angle) * radius, y, Mathf.Cos(angle) * radius);

			var go = GameObject.CreatePrimitive(kind == DroneArchetype.BossQueen ? PrimitiveType.Sphere : PrimitiveType.Cube);
			go.name = "Drone_" + kind;
			var col = go.GetComponent<Collider>();
			if (col != null) Destroy(col);
			go.transform.SetParent(worldRoot, false);
			go.transform.position = pos;

			float sz = kind == DroneArchetype.BossQueen ? 1.15f : (kind == DroneArchetype.Shield ? 0.62f : 0.46f);
			go.transform.localScale = Vector3.one * sz;
			Color c = kind == DroneArchetype.BossQueen ? PhantomTheme.Purple :
				(kind == DroneArchetype.Shield ? PhantomTheme.Cyan :
				(kind == DroneArchetype.Bomber ? PhantomTheme.Danger : PhantomTheme.Yellow));
			var r = go.GetComponent<Renderer>();
			r.material = PhantomMaterials.Get(c);
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			r.receiveShadows = false;

			float hp = kind == DroneArchetype.BossQueen ? 260f + Wave * 30f :
				(kind == DroneArchetype.Shield ? 110f :
				(kind == DroneArchetype.Bomber ? 55f : 65f));
			float speed = kind == DroneArchetype.Bomber ? 2.1f : (kind == DroneArchetype.BossQueen ? 0.85f : 1.35f);

			drones.Add(new DroneUnit {
				kind = kind, go = go, pos = pos, hp = hp, maxHp = hp,
				speed = speed, orbitAngle = angle, orbitRadius = radius,
				shootAt = Time.unscaledTime + Random.Range(1.5f, 3.0f)
			});
		}

		/// <summary>Checks ray hit against active drones; returns true if a drone was hit.</summary>
		public bool TryHit(Vector3 origin, Vector3 dir, float damage, string weaponId, out bool killed) {
			killed = false;
			float bestDist = 40f;
			int bestIdx = -1;
			for (int i = 0; i < drones.Count; i++) {
				var d = drones[i];
				float rad = d.kind == DroneArchetype.BossQueen ? 0.85f : 0.48f;
				Vector3 to = d.pos - origin;
				float proj = Vector3.Dot(to, dir);
				if (proj < 0.2f || proj > bestDist) continue;
				float perpSq = to.sqrMagnitude - proj * proj;
				if (perpSq <= rad * rad) {
					bestDist = proj;
					bestIdx = i;
				}
			}
			if (bestIdx < 0) return false;
			var hit = drones[bestIdx];
			hit.hp -= damage;
			if (hit.hp <= 0f) {
				killed = true;
				int pts = hit.kind == DroneArchetype.BossQueen ? 500 : 100;
				Score += pts;
				ProgressionStore.RecordKill(weaponId, hit.kind == DroneArchetype.BossQueen);
				PhantomAudio.PlayAux3D("kill_confirm", hit.pos, 0.9f, 1f, 2f, 30f);
				if (hit.go != null) Destroy(hit.go);
				drones.RemoveAt(bestIdx);
				if (drones.Count == 0) {
					BossActive = false;
					nextWaveAt = Time.unscaledTime + 3.0f;
					StatusText = "HOÀN THÀNH WAVE " + Wave + "!";
				}
			} else {
				PhantomAudio.PlayAux("hit_target", 0.8f, 1.05f);
			}
			return true;
		}

		private void Update() {
			if (!running || targetCam == null) return;
			float dt = Time.unscaledDeltaTime;
			float now = Time.unscaledTime;
			if (drones.Count == 0 && now >= nextWaveAt && nextWaveAt > 0f) {
				nextWaveAt = 0f;
				SpawnNextWave();
			}
			Vector3 center = new Vector3(targetCam.position.x, 0f, targetCam.position.z);
			for (int i = 0; i < drones.Count; i++) {
				var d = drones[i];
				d.orbitAngle += d.speed * 0.35f * dt;
				if (d.kind == DroneArchetype.Bomber) d.orbitRadius = Mathf.Max(1.6f, d.orbitRadius - 0.55f * dt);
				float bob = Mathf.Sin(now * 2.2f + i) * 0.22f;
				d.pos = center + new Vector3(Mathf.Sin(d.orbitAngle) * d.orbitRadius, d.pos.y + bob * dt, Mathf.Cos(d.orbitAngle) * d.orbitRadius);
				if (d.go != null) {
					d.go.transform.position = d.pos;
					d.go.transform.Rotate(0f, 65f * dt, 0f, Space.World);
				}
			}
		}
	}
}
