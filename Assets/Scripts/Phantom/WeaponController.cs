using ShootAR.Net;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Single-player weapon simulation: magazine + reserve, fire-rate cooldown, automatic fire,
	/// bursts, shotgun pellet spread, reloads and per-weapon audio/view-model feedback.
	/// Drives the original <see cref="Player"/> bullets so legacy enemies and scoring keep working.
	/// </summary>
	public class WeaponController : MonoBehaviour
	{
		public WeaponSpec Spec { get; private set; }
		public int Mag { get; private set; }
		public int Reserve { get; private set; }
		public bool Reloading { get { return reloading; } }
		public float ReloadRemaining { get { return reloading ? Mathf.Max(0f, reloadEnd - Time.time) : 0f; } }
		public float ReloadTotal { get { return reloadTotal; } }
		public float LastFireTime { get; private set; }
		public int TotalShots { get; private set; }

		private Player player;
		private Camera cam;
		private WeaponViewModel viewModel;
		private float nextFireAt;
		private bool reloading;
		private float reloadEnd, reloadTotal;
		private int burstLeft;
		private float burstNextAt;
		private int lastSyncedAmmo;
		private bool externalSync;
		private float sway;

		public string WeaponId { get { return Spec != null ? Spec.Id : ""; } }

		/// <summary>Optional single-player hit hook: (aim direction, damage, weaponId) =&gt; true when the shot is consumed.</summary>
		public System.Func<Vector3, float, string, bool> CustomHit;

		// ---- Gunsmith effective stats (base spec + purchased upgrade level) ----
		public int EffMagazine { get { return Spec == null ? 0 : ProgressionStore.UpgradedMagazine(Spec.Magazine, Spec.Id); } }
		public int EffMaxReserve { get { return Spec == null ? 0 : ProgressionStore.UpgradedReserve(Spec.MaxReserve, Spec.Id); } }
		public float EffReloadTime { get { return Spec == null ? 0f : ProgressionStore.UpgradedReloadTime(Spec.ReloadTime, Spec.Id); } }
		public float EffFireRate { get { return Spec == null ? 1f : ProgressionStore.UpgradedFireRate(Spec.FireRate, Spec.Id); } }
		public float EffDamage { get { return Spec == null ? 0f : ProgressionStore.UpgradedDamage(Spec.Damage, Spec.Id); } }
		public int UpgradeLevel { get { return Spec == null ? 0 : ProgressionStore.WeaponUpgradeLevel(Spec.Id); } }

		public void Setup(Player p, Camera c, string weaponId) {
			player = p;
			cam = c;
			Equip(weaponId, true);
		}

		public void Equip(string weaponId, bool fullAmmo) {
			WeaponSpec spec = WeaponCatalog.Get(weaponId);
			if (spec == null) spec = WeaponCatalog.Get(WeaponCatalog.DefaultId);
			Spec = spec;
			burstLeft = 0;
			reloading = false;
			nextFireAt = 0f;
			if (fullAmmo) {
				Mag = EffMagazine;
				Reserve = EffMaxReserve;
			}
			else {
				Mag = Mathf.Min(Mag, EffMagazine);
				Reserve = Mathf.Min(Mathf.Max(Reserve, 0), EffMaxReserve);
			}
			PhantomSettings.LastWeapon = spec.Id;
			PlayerPrefs.SetString("phantom.lastweapon", spec.Id);
			SyncLegacyAmmo();
			if (cam != null) {
				if (viewModel != null) Destroy(viewModel.gameObject);
				viewModel = WeaponViewModel.Attach(cam.transform, spec.Id, 0.95f);
				viewModel.SetLowEnd(PhantomSettings.LowEnd);
			}
			PhantomAudio.PlayAux("weapon_switch", 0.7f);
		}

		private void SyncLegacyAmmo() {
			if (player == null) return;
			if (!firstSyncDone) {
				// GameManager.Start() granted starting ammo (level * 15). Fold it into reserve as a bonus.
				int bonus = Mathf.Clamp(player.Ammo, 0, 999);
				Reserve = EffMaxReserve + Mathf.Max(0, bonus);
				firstSyncDone = true;
			}
			player.Ammo = Mag + Reserve;
			lastSyncedAmmo = player.Ammo;
		}

		private bool firstSyncDone;

		/// <summary>Called by the HUD every frame. <paramref name="held"/> = fire button currently touched.</summary>
		public void Tick(bool held, bool pressedThisFrame) {
			if (Spec == null || player == null) return;
			float now = Time.time;

			// Detect external ammo changes made by the legacy Capsule pickups (+10 to Player.Ammo).
			if (firstSyncDone && player.Ammo != lastSyncedAmmo) {
				int delta = player.Ammo - lastSyncedAmmo;
				if (delta > 0) Reserve = Mathf.Min(Reserve + delta, EffMaxReserve + 90);
				lastSyncedAmmo = Mag + Reserve;
				player.Ammo = Mag + Reserve;
				lastSyncedAmmo = player.Ammo;
			}

			// Reload completion.
			if (reloading && now >= reloadEnd) {
				int need = EffMagazine - Mag;
				int take = Mathf.Min(need, Reserve);
				Mag += take; Reserve -= take;
				reloading = false;
				SyncLegacyAmmo();
			}

			// Burst queue: fire remaining rounds at the burst interval.
			if (burstLeft > 0 && !reloading && now >= burstNextAt) {
				FireRound(0.75f);
				burstLeft--;
				burstNextAt = now + Mathf.Max(0.02f, Spec.BurstInterval);
			}

			// Trigger: automatic weapons fire while held; others only on press.
			if (!reloading && burstLeft == 0) {
				if (Spec.IsAutomatic) {
					if (held && now >= nextFireAt) TryTrigger(now);
				}
				else if (pressedThisFrame) {
					TryTrigger(now);
				}
			}

			// Reload progress animation + sway.
			sway += Time.deltaTime;
			if (viewModel != null) {
				viewModel.SetSway(sway);
				if (reloading && reloadTotal > 0f) viewModel.SetReloading(1f - Mathf.Clamp01((reloadEnd - now) / reloadTotal));
				else viewModel.SetReloading(0f);
			}
		}

		public bool TryTrigger(float now) {
			if (reloading || burstLeft > 0 || now < nextFireAt) return false;
			if (Mag <= 0) {
				PhantomAudio.PlayAux("empty_click", 0.8f);
				if (Reserve > 0) StartReload();
				return false;
			}
			if (Spec.IsBurst) {
				int rounds = Mathf.Min(Spec.BurstCount, Mag);
				Mag -= rounds;
				SyncLegacyAmmo();
				FireRound(1f);
				burstLeft = Mathf.Max(0, (Spec.IsBurst ? Spec.BurstCount : 1) - 1);
				// If the magazine held fewer rounds than a full burst, stop after what is loaded.
				burstLeft = rounds - 1;
				burstNextAt = now + Mathf.Max(0.02f, Spec.BurstInterval);
				nextFireAt = now + 1f / Mathf.Max(0.05f, EffFireRate);
				if (Mag <= 0) StartReload();
				return true;
			}
			Mag -= 1;
			SyncLegacyAmmo();
			FireRound(1f);
			nextFireAt = now + 1f / Mathf.Max(0.05f, EffFireRate);
			if (Mag <= 0 && Reserve > 0) StartReload();
			return true;
		}

		private void FireRound(float visualStrength) {
			float dmgScale = visualStrength;
			PhantomAudio.PlayWeaponFire(Spec.Id, 1f);
			LastFireTime = Time.time;
			TotalShots++;
			for (int i = 0; i < Mathf.Max(1, Spec.Pellets); i++) {
				Vector3 dir = AimWithSpread(Spec.SpreadDeg);
				bool consumed = false;
				if (CustomHit != null) {
					try { consumed = CustomHit(dir, EffDamage, Spec.Id); } catch (System.Exception) { consumed = false; }
				}
				if (!consumed && player != null) {
					Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
					player.SpawnBullet(rot);
				}
			}
			if (viewModel != null) {
				float recoil = Mathf.Clamp(Spec.Recoil / 4.5f, 0.25f, 1.6f);
				viewModel.Fire(recoil * dmgScale);
			}
			if (PhantomSettings.Vibration) {
				try { Handheld.Vibrate(); } catch (System.Exception) { }
			}
		}

		private Vector3 AimWithSpread(float spreadDeg) {
			Vector3 fwd = cam != null ? cam.transform.forward : transform.forward;
			Vector3 right = cam != null ? cam.transform.right : transform.right;
			Vector3 up = cam != null ? cam.transform.up : transform.up;
			if (spreadDeg <= 0.0001f) return fwd.normalized;
			float cone = Mathf.Tan(spreadDeg * Mathf.Deg2Rad);
			Vector2 r = Random.insideUnitCircle * cone;
			return (fwd + right * r.x + up * r.y).normalized;
		}

		public bool StartReload() {
			if (Spec == null || reloading) return false;
			if (Mag >= EffMagazine) { PhantomAudio.PlayAux("ui_toggle", 0.5f); return false; }
			if (Reserve <= 0) { PhantomAudio.PlayAux("ui_error", 0.6f); return false; }
			reloading = true;
			reloadTotal = EffReloadTime;
			reloadEnd = Time.time + reloadTotal;
			burstLeft = 0;
			PhantomAudio.PlayReload(Spec.Id);
			return true;
		}

		public void CancelReload() { reloading = false; }

		private void OnDestroy() {
			if (viewModel != null) Destroy(viewModel.gameObject);
		}
	}
}
