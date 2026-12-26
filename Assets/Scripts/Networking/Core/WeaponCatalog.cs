using System;
using System.Collections.Generic;

namespace ShootAR.Net
{
	/// <summary>Pure data description of one weapon (shared by client UI and server validation).</summary>
	public sealed class WeaponSpec
	{
		public string Id;
		public string Name;
		public string Category;
		public string FireMode;      // Single | Auto | Burst
		public float Damage;         // per pellet
		public float FireRate;       // trigger pulls per second (or full-auto rounds per second)
		public int Magazine;         // magazine capacity
		public int MaxReserve;       // maximum reserve ammo (and starting reserve)
		public float ReloadTime;     // seconds
		public float BulletSpeed;    // m/s (used by single-player projectiles)
		public float Accuracy;       // 0..1 (UI stat, also scales spread)
		public float SpreadDeg;      // cone half-angle in degrees
		public float Recoil;         // arbitrary kick units
		public float EffectiveRange; // meters before falloff starts
		public int Pellets;          // >1 for shotguns
		public int BurstCount;       // >1 for burst weapons
		public float BurstInterval;  // seconds between burst rounds
		public string FireSound;     // base clip name (variants: _1.._n)
		public int FireVariants;
		public string ReloadSound;
		public string EmptySound;
		public string MuzzleStyle;   // color/style tag for muzzle flash
		public string HitEffect;     // impact style tag
		public string ViewModel;     // archetype for the procedural 3D view model
		public bool Scoped;
		public int UnlockLevel = 1;  // account level required before it can be unlocked (or bought early with coins)
		public int UnlockCost = 0;   // coin price to unlock early; 0 = free / level-only

		public bool IsAutomatic { get { return FireMode == "Auto"; } }
		public bool IsBurst { get { return FireMode == "Burst"; } }
		public int AmmoPerTrigger { get { return IsBurst ? BurstCount : 1; } }
	}

	/// <summary>All 21 weapons. Every weapon is playable in single-player and validated by the LAN server.</summary>
	public static class WeaponCatalog
	{
		public static readonly List<WeaponSpec> All = Build();

		private static readonly Dictionary<string, WeaponSpec> ById = BuildIndex();

		private static Dictionary<string, WeaponSpec> BuildIndex() {
			var d = new Dictionary<string, WeaponSpec>();
			foreach (var w in All) d[w.Id] = w;
			return d;
		}

		public static WeaponSpec Get(string id) {
			if (string.IsNullOrEmpty(id)) return null;
			WeaponSpec w;
			return ById.TryGetValue(id, out w) ? w : null;
		}

		public static string DefaultId { get { return "standard_pistol"; } }

		private static WeaponSpec W(string id, string name, string category, string mode,
			float damage, float fireRate, int magazine, int maxReserve, float reloadTime,
			float bulletSpeed, float accuracy, float spreadDeg, float recoil, float range,
			int pellets, int burstCount, float burstInterval, string viewModel) {
			return new WeaponSpec {
				Id = id, Name = name, Category = category, FireMode = mode,
				Damage = damage, FireRate = fireRate, Magazine = magazine, MaxReserve = maxReserve,
				ReloadTime = reloadTime, BulletSpeed = bulletSpeed, Accuracy = accuracy,
				SpreadDeg = spreadDeg, Recoil = recoil, EffectiveRange = range,
				Pellets = pellets, BurstCount = burstCount, BurstInterval = burstInterval,
				FireSound = id, FireVariants = 3, ReloadSound = "reload_mag_out",
				EmptySound = "empty_click", MuzzleStyle = "kinetic", HitEffect = "impact_metal",
				ViewModel = viewModel, Scoped = (category == "Sniper" || category == "Marksman")
			};
		}

		private static List<WeaponSpec> Build() {
			var list = new List<WeaponSpec>();

			// --- Pistols -------------------------------------------------------
			list.Add(W("standard_pistol", "Standard Pistol", "Pistol", "Single",
				24f, 4.0f, 12, 48, 1.4f, 90f, 0.88f, 0.65f, 1.2f, 35f, 1, 1, 0f, "pistol"));
			list.Add(W("heavy_pistol", "Heavy Pistol", "Pistol", "Single",
				46f, 2.0f, 8, 32, 1.8f, 80f, 0.82f, 1.05f, 2.6f, 32f, 1, 1, 0f, "pistol_heavy"));
			var sup = W("suppressed_pistol", "Suppressed Pistol", "Pistol", "Single",
				20f, 3.2f, 12, 48, 1.6f, 75f, 0.95f, 0.35f, 0.7f, 28f, 1, 1, 0f, "pistol_suppressed");
			sup.FireVariants = 2; sup.MuzzleStyle = "suppressed"; sup.HitEffect = "impact_wall";
			list.Add(sup);
			var bp = W("burst_pistol", "Burst Pistol", "Pistol", "Burst",
				17f, 2.2f, 15, 45, 1.6f, 88f, 0.82f, 0.85f, 1.3f, 32f, 1, 3, 0.06f, "pistol");
			bp.FireVariants = 2; bp.MuzzleStyle = "burst";
			list.Add(bp);
			list.Add(W("revolver", "Revolver", "Revolver", "Single",
				68f, 1.35f, 6, 24, 2.4f, 105f, 0.90f, 0.5f, 4.2f, 45f, 1, 1, 0f, "revolver"));

			// --- SMGs ----------------------------------------------------------
			var csmg = W("compact_smg", "Compact SMG", "SMG", "Auto",
				14f, 11f, 24, 96, 1.6f, 70f, 0.72f, 1.6f, 0.8f, 22f, 1, 1, 0f, "smg_compact");
			csmg.FireSound = "compact_smg"; csmg.FireVariants = 3;
			list.Add(csmg);
			var rsmg = W("rapid_smg", "Rapid SMG", "SMG", "Auto",
				12f, 15f, 30, 120, 1.9f, 72f, 0.68f, 2.0f, 0.9f, 20f, 1, 1, 0f, "smg_rapid");
			rsmg.MuzzleStyle = "rapid";
			list.Add(rsmg);
			var tsmg = W("tactical_smg", "Tactical SMG", "SMG", "Auto",
				18f, 9f, 30, 90, 1.7f, 80f, 0.86f, 1.0f, 1.0f, 30f, 1, 1, 0f, "smg");
			tsmg.HitEffect = "hit_target";
			list.Add(tsmg);

			// --- Assault rifles / carbines ------------------------------------
			list.Add(W("assault_rifle", "Assault Rifle", "Assault Rifle", "Auto",
				26f, 8.5f, 30, 120, 2.1f, 110f, 0.88f, 0.9f, 1.4f, 55f, 1, 1, 0f, "rifle"));
			var bar = W("burst_assault_rifle", "Burst Assault Rifle", "Assault Rifle", "Burst",
				24f, 6.0f, 30, 120, 2.1f, 110f, 0.91f, 0.7f, 1.2f, 55f, 1, 3, 0.055f, "rifle");
			bar.MuzzleStyle = "burst";
			list.Add(bar);
			list.Add(W("carbine_rifle", "Carbine Rifle", "Assault Rifle", "Auto",
				22f, 7.5f, 24, 96, 1.9f, 100f, 0.86f, 0.8f, 1.0f, 42f, 1, 1, 0f, "carbine"));
			list.Add(W("bullpup_rifle", "Bullpup Rifle", "Assault Rifle", "Auto",
				28f, 8.0f, 30, 120, 2.2f, 112f, 0.84f, 0.95f, 1.6f, 50f, 1, 1, 0f, "bullpup"));
			list.Add(W("battle_rifle", "Battle Rifle", "Battle Rifle", "Single",
				42f, 3.6f, 20, 80, 2.4f, 125f, 0.90f, 0.6f, 2.8f, 70f, 1, 1, 0f, "battle"));
			var dmr = W("dmr", "DMR", "Marksman", "Single",
				58f, 2.6f, 10, 40, 2.3f, 150f, 0.96f, 0.25f, 3.4f, 90f, 1, 1, 0f, "dmr");
			dmr.HitEffect = "hit_armor";
			list.Add(dmr);

			// --- Snipers -------------------------------------------------------
			var bolt = W("bolt_sniper", "Bolt Action Sniper", "Sniper", "Single",
				110f, 0.8f, 5, 20, 2.9f, 200f, 0.99f, 0.08f, 5.5f, 140f, 1, 1, 0f, "sniper_bolt");
			bolt.FireVariants = 2; bolt.ReloadSound = "bolt_pull"; bolt.HitEffect = "hit_armor";
			list.Add(bolt);
			var semi = W("semi_sniper", "Semi Auto Sniper", "Sniper", "Single",
				82f, 1.6f, 8, 32, 2.6f, 170f, 0.96f, 0.2f, 4.0f, 110f, 1, 1, 0f, "sniper_semi");
			semi.FireVariants = 2; semi.HitEffect = "hit_armor";
			list.Add(semi);

			// --- Shotguns ------------------------------------------------------
			var pump = W("pump_shotgun", "Pump Shotgun", "Shotgun", "Single",
				13f, 0.9f, 6, 24, 2.8f, 65f, 0.60f, 3.2f, 6.0f, 18f, 9, 1, 0f, "shotgun_pump");
			pump.FireVariants = 2; pump.ReloadSound = "reload_shell"; pump.ViewModel = "shotgun";
			list.Add(pump);
			var auto = W("auto_shotgun", "Automatic Shotgun", "Shotgun", "Auto",
				10f, 2.0f, 8, 32, 3.0f, 62f, 0.55f, 3.8f, 3.5f, 16f, 7, 1, 0f, "shotgun_auto");
			auto.FireVariants = 2; auto.ReloadSound = "reload_shell"; auto.ViewModel = "shotgun";
			list.Add(auto);
			var dbl = W("double_barrel", "Double Barrel Shotgun", "Shotgun", "Single",
				16f, 1.8f, 2, 12, 2.2f, 68f, 0.58f, 3.6f, 7.5f, 15f, 10, 1, 0f, "shotgun_double");
			dbl.FireVariants = 2; dbl.ReloadSound = "reload_shell"; dbl.ViewModel = "shotgun";
			list.Add(dbl);

			// --- Heavy & energy -------------------------------------------------
			var lmg = W("light_machine_gun", "Light Machine Gun", "LMG", "Auto",
				24f, 10.5f, 75, 225, 4.2f, 95f, 0.70f, 2.1f, 1.3f, 48f, 1, 1, 0f, "lmg");
			lmg.FireVariants = 3; lmg.MuzzleStyle = "heavy";
			list.Add(lmg);
			var energy = W("energy_blaster", "Energy Blaster", "Energy", "Single",
				38f, 3.0f, 18, 72, 2.0f, 150f, 0.97f, 0.15f, 0.5f, 75f, 1, 1, 0f, "energy");
			energy.MuzzleStyle = "energy"; energy.HitEffect = "hit_armor";
			list.Add(energy);
			var minigun = W("heavy_minigun", "Heavy Minigun", "LMG", "Auto",
				19f, 16.0f, 120, 360, 4.6f, 105f, 0.64f, 2.6f, 1.1f, 45f, 1, 1, 0f, "lmg");
			minigun.FireSound = "light_machine_gun"; minigun.FireVariants = 3; minigun.MuzzleStyle = "heavy";
			list.Add(minigun);
			var plasma = W("plasma_rifle", "Plasma Rifle", "Energy", "Auto",
				30f, 7.2f, 28, 112, 2.2f, 140f, 0.93f, 0.45f, 0.85f, 68f, 1, 1, 0f, "energy");
			plasma.FireSound = "energy_blaster"; plasma.FireVariants = 3; plasma.MuzzleStyle = "energy"; plasma.HitEffect = "hit_armor";
			list.Add(plasma);

			// Progression ladder: first four weapons are free, the rest unlock by level or coins.
			ApplyUnlocks(list, new Dictionary<string, int[]> {
				{ "standard_pistol", new[] { 1, 0 } }, { "heavy_pistol", new[] { 1, 0 } },
				{ "suppressed_pistol", new[] { 1, 0 } }, { "burst_pistol", new[] { 1, 0 } },
				{ "revolver", new[] { 2, 180 } }, { "compact_smg", new[] { 2, 220 } },
				{ "rapid_smg", new[] { 3, 260 } }, { "tactical_smg", new[] { 4, 300 } },
				{ "assault_rifle", new[] { 3, 320 } }, { "burst_assault_rifle", new[] { 5, 360 } },
				{ "carbine_rifle", new[] { 4, 360 } }, { "bullpup_rifle", new[] { 5, 420 } },
				{ "battle_rifle", new[] { 6, 480 } }, { "dmr", new[] { 7, 540 } },
				{ "bolt_sniper", new[] { 8, 620 } }, { "semi_sniper", new[] { 7, 600 } },
				{ "pump_shotgun", new[] { 5, 440 } }, { "auto_shotgun", new[] { 7, 560 } },
				{ "double_barrel", new[] { 6, 500 } }, { "light_machine_gun", new[] { 8, 650 } },
				{ "energy_blaster", new[] { 9, 750 } }, { "heavy_minigun", new[] { 11, 950 } },
				{ "plasma_rifle", new[] { 12, 1100 } }
			});
			return list;
		}

		private static void ApplyUnlocks(List<WeaponSpec> list, Dictionary<string, int[]> table) {
			foreach (var w in list) {
				int[] v;
				if (table.TryGetValue(w.Id, out v)) {
					w.UnlockLevel = Math.Max(1, v[0]);
					w.UnlockCost = Math.Max(0, v[1]);
				}
			}
		}

		/// <summary>Weapons available from the very first launch (no level or coin requirement).</summary>
		public static bool IsFree(WeaponSpec w) {
			return w != null && w.UnlockLevel <= 1 && w.UnlockCost <= 0;
		}

		public static List<string> Ids() {
			var ids = new List<string>();
			foreach (var w in All) ids.Add(w.Id);
			return ids;
		}

		/// <summary>Weapon restriction presets offered in the room setup UI.</summary>
		public static List<string> Preset(string presetName) {
			var ids = new List<string>();
			string p = (presetName ?? "all").ToLowerInvariant();
			foreach (var w in All) {
				bool add = true;
				if (p == "pistols") add = (w.Category == "Pistol" || w.Category == "Revolver");
				else if (p == "cqb") add = (w.Category == "SMG" || w.Category == "Shotgun" || w.Category == "Pistol");
				else if (p == "rifles") add = (w.Category == "Assault Rifle" || w.Category == "Battle Rifle" || w.Category == "Marksman" || w.Category == "Sniper");
				else if (p == "no_shotguns") add = (w.Category != "Shotgun");
				else if (p == "snipers") add = (w.Category == "Sniper" || w.Category == "Marksman");
				if (add) ids.Add(w.Id);
			}
			if (ids.Count == 0) ids.AddRange(Ids());
			return ids;
		}

		/// <summary>Camera forward vector from yaw/pitch in degrees (yaw 0 = +Z).</summary>
		public static Vec3 AimDirection(float yawDeg, float pitchDeg) {
			const float D2R = (float)(Math.PI / 180.0);
			float yaw = yawDeg * D2R;
			float pitch = pitchDeg * D2R;
			float cp = (float)Math.Cos(pitch);
			return new Vec3((float)Math.Sin(yaw) * cp, (float)Math.Sin(pitch), (float)Math.Cos(yaw) * cp);
		}

		public static void YawPitchFromDirection(Vec3 dir, out float yawDeg, out float pitchDeg) {
			const float R2D = (float)(180.0 / Math.PI);
			Vec3 d = dir.Normalized();
			yawDeg = (float)(Math.Atan2(d.X, d.Z) * R2D);
			pitchDeg = (float)(Math.Asin(Math.Max(-1f, Math.Min(1f, d.Y))) * R2D);
		}
	}
}
