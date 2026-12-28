using System;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Local progression store: XP, Level, Coins, Kills, Matches Played, and per-weapon Mastery.
	/// Persisted in PlayerPrefs so progress survives app restarts without any backend account.
	/// </summary>
	public static class ProgressionStore
	{
		private const string Prefix = "phantom.prog.";

		public static int Xp { get { return PlayerPrefs.GetInt(Prefix + "xp", 0); } }
		public static int Coins { get { return PlayerPrefs.GetInt(Prefix + "coins", 250); } }
		public static int TotalKills { get { return PlayerPrefs.GetInt(Prefix + "kills", 0); } }
		public static int MatchesPlayed { get { return PlayerPrefs.GetInt(Prefix + "matches", 0); } }
		public static int Wins { get { return PlayerPrefs.GetInt(Prefix + "wins", 0); } }

		public static int Level {
			get {
				int xp = Mathf.Max(0, Xp);
				return 1 + Mathf.FloorToInt(Mathf.Sqrt(xp / 120f));
			}
		}

		public static int XpForLevel(int level) {
			if (level <= 1) return 0;
			int n = level - 1;
			return n * n * 120;
		}

		public static float LevelProgress01 {
			get {
				int lv = Level;
				int cur = XpForLevel(lv);
				int next = XpForLevel(lv + 1);
				if (next <= cur) return 1f;
				return Mathf.Clamp01((float)(Xp - cur) / (next - cur));
			}
		}

		public static int WeaponMasteryKills(string weaponId) {
			if (string.IsNullOrEmpty(weaponId)) return 0;
			return PlayerPrefs.GetInt(Prefix + "wm." + weaponId, 0);
		}

		public static int RecordKill(string weaponId, bool headshot) {
			int xpGain = headshot ? 35 : 25;
			int coinGain = headshot ? 15 : 10;
			PlayerPrefs.SetInt(Prefix + "xp", Xp + xpGain);
			PlayerPrefs.SetInt(Prefix + "coins", Coins + coinGain);
			PlayerPrefs.SetInt(Prefix + "kills", TotalKills + 1);
			if (!string.IsNullOrEmpty(weaponId)) {
				string k = Prefix + "wm." + weaponId;
				PlayerPrefs.SetInt(k, PlayerPrefs.GetInt(k, 0) + 1);
			}
			PlayerPrefs.Save();
			return coinGain;
		}

		public static void RecordMatchEnd(bool won, int kills) {
			int bonusXp = won ? 120 : 50;
			int bonusCoins = won ? 80 : 30;
			PlayerPrefs.SetInt(Prefix + "xp", Xp + bonusXp + Mathf.Max(0, kills) * 5);
			PlayerPrefs.SetInt(Prefix + "coins", Coins + bonusCoins);
			PlayerPrefs.SetInt(Prefix + "matches", MatchesPlayed + 1);
			if (won) PlayerPrefs.SetInt(Prefix + "wins", Wins + 1);
			PlayerPrefs.Save();
		}

		// ==================================================================
		// Loadout & weapon unlocks
		// ==================================================================
		private const string UnlockedKey = Prefix + "w.";
		private const string LoadoutKey = Prefix + "loadout";
		private const string LastLoadoutKey = Prefix + "loadout.last";

		/// <summary>True when the weapon can be equipped right now (free, bought, or account level reached).</summary>
		public static bool IsWeaponUnlocked(string weaponId) {
			var spec = Net.WeaponCatalog.Get(weaponId);
			if (spec == null) return false;
			if (Net.WeaponCatalog.IsFree(spec)) return true;
			if (PlayerPrefs.GetInt(UnlockedKey + weaponId, 0) == 1) return true;
			// Reaching the required level unlocks the weapon automatically (no coin purchase needed).
			return Level >= spec.UnlockLevel;
		}

		public static bool IsWeaponBought(string weaponId) {
			return PlayerPrefs.GetInt(UnlockedKey + weaponId, 0) == 1;
		}

		/// <summary>Unlock with coins (allowed once the level requirement is met, or as an early buy).</summary>
		public static bool TryUnlockWeapon(string weaponId, out string message) {
			message = "";
			var spec = Net.WeaponCatalog.Get(weaponId);
			if (spec == null) { message = "Không tìm thấy vũ khí."; return false; }
			if (IsWeaponUnlocked(weaponId)) { message = "Đã mở khóa."; return true; }
			int cost = spec.UnlockCost;
			if (cost <= 0) { message = "Cần đạt cấp " + spec.UnlockLevel + "."; return false; }
			if (!SpendCoins(cost)) { message = "Không đủ xu (" + Coins + "/" + cost + ")."; return false; }
			PlayerPrefs.SetInt(UnlockedKey + weaponId, 1);
			PlayerPrefs.Save();
			message = "Đã mở khóa " + spec.Name + "!";
			return true;
		}

		public static int MasteryKills(string weaponId) { return WeaponMasteryKills(weaponId); }

		/// <summary>Mastery rank 0..5 (Bạc → Kim cương) from lifetime kills with one weapon.</summary>
		public static int MasteryRank(string weaponId) {
			int k = WeaponMasteryKills(weaponId);
			if (k >= 500) return 5;
			if (k >= 250) return 4;
			if (k >= 120) return 3;
			if (k >= 50) return 2;
			if (k >= 15) return 1;
			return 0;
		}

		public static int KillsForMasteryRank(int rank) {
			switch (rank) {
				case 1: return 15;
				case 2: return 50;
				case 3: return 120;
				case 4: return 250;
				case 5: return 500;
				default: return 0;
			}
		}

		public static string MasteryTitle(string weaponId) {
			switch (MasteryRank(weaponId)) {
				case 5: return "KIM CƯƠNG";
				case 4: return "BẠCH KIM";
				case 3: return "VÀNG";
				case 2: return "BẠC";
				case 1: return "ĐỒNG";
				default: return "CHƯA XẾP HẠNG";
			}
		}

		/// <summary>0..1 progress towards the next mastery rank (1 at max rank).</summary>
		public static float MasteryProgress(string weaponId) {
			int r = MasteryRank(weaponId);
			if (r >= 5) return 1f;
			int cur = KillsForMasteryRank(r);
			int next = KillsForMasteryRank(r + 1);
			if (next <= cur) return 1f;
			return Mathf.Clamp01((WeaponMasteryKills(weaponId) - cur) / (float)(next - cur));
		}

		// ---- 3-slot loadout (primary / secondary / wildcard) persisted per device ----
		public static string GetLoadoutSlot(int slot) {
			string raw = PlayerPrefs.GetString(LoadoutKey, "");
			string[] parts = raw.Split('|');
			if (slot >= 0 && slot < parts.Length && !string.IsNullOrEmpty(parts[slot])) return parts[slot];
			return slot == 0 ? NormalizeEquipped(PhantomSettings.LastWeapon) : "";
		}

		public static void SetLoadoutSlot(int slot, string weaponId) {
			if (slot < 0 || slot > 2) return;
			string[] parts = new string[3];
			for (int i = 0; i < 3; i++) parts[i] = GetLoadoutSlot(i);
			parts[slot] = NormalizeEquipped(weaponId);
			PlayerPrefs.SetString(LoadoutKey, string.Join("|", parts));
			PlayerPrefs.SetString(LastLoadoutKey, parts[0]);
			PlayerPrefs.Save();
		}

		/// <summary>Falls back to the standard pistol if the requested weapon is unknown or still locked.</summary>
		public static string NormalizeEquipped(string weaponId) {
			if (IsWeaponUnlocked(weaponId)) return weaponId;
			return Net.WeaponCatalog.DefaultId;
		}

		public static void SetEquipped(string weaponId) {
			string id = NormalizeEquipped(weaponId);
			PhantomSettings.LastWeapon = id;
			PlayerPrefs.SetString(LastLoadoutKey, id);
			string[] parts = new string[3];
			for (int i = 0; i < 3; i++) parts[i] = GetLoadoutSlot(i);
			parts[0] = id;
			PlayerPrefs.SetString(LoadoutKey, string.Join("|", parts));
			PlayerPrefs.Save();
		}

		public static void ResetProgress() {
			foreach (var w in Net.WeaponCatalog.All) PlayerPrefs.DeleteKey(UnlockedKey + w.Id);
			PlayerPrefs.DeleteKey(Prefix + "xp");
			PlayerPrefs.DeleteKey(Prefix + "coins");
			PlayerPrefs.DeleteKey(Prefix + "kills");
			PlayerPrefs.DeleteKey(Prefix + "matches");
			PlayerPrefs.DeleteKey(Prefix + "wins");
			PlayerPrefs.DeleteKey(LoadoutKey);
			PlayerPrefs.DeleteKey(LastLoadoutKey);
			foreach (var w in Net.WeaponCatalog.All) PlayerPrefs.DeleteKey(Prefix + "wm." + w.Id);
			foreach (var w in Net.WeaponCatalog.All) PlayerPrefs.DeleteKey(Prefix + "up." + w.Id);
			PhantomSettings.LastWeapon = Net.WeaponCatalog.DefaultId;
			PlayerPrefs.Save();
		}

		/// <summary>Direct coin reward (solo kill bonuses, wave clear, boss).</summary>
		public static void GrantCoins(int coins) {
			if (coins > 0) PlayerPrefs.SetInt(Prefix + "coins", Coins + coins);
			PlayerPrefs.Save();
		}

		/// <summary>Bonus XP/coins from killstreak milestones (does not count as another kill).</summary>
		public static void GrantBonus(int xp, int coins) {
			if (xp > 0) PlayerPrefs.SetInt(Prefix + "xp", Xp + xp);
			if (coins > 0) PlayerPrefs.SetInt(Prefix + "coins", Coins + coins);
			PlayerPrefs.Save();
		}

		public static int BestKillstreak {
			get { return PlayerPrefs.GetInt(Prefix + "beststreak", 0); }
		}

		public static void RecordKillstreak(int streak) {
			if (streak <= BestKillstreak) return;
			PlayerPrefs.SetInt(Prefix + "beststreak", streak);
			PlayerPrefs.Save();
		}

		public static bool SpendCoins(int amount) {
			if (amount <= 0) return true;
			if (Coins < amount) return false;
			PlayerPrefs.SetInt(Prefix + "coins", Coins - amount);
			PlayerPrefs.Save();
			return true;
		}

		// ==================================================================
		// Gunsmith upgrades (single-player weapon tuning paid with coins)
		// ==================================================================
		public const int MaxUpgradeLevel = 5;

		public static int WeaponUpgradeLevel(string weaponId) {
			if (string.IsNullOrEmpty(weaponId)) return 0;
			return Mathf.Clamp(PlayerPrefs.GetInt(Prefix + "up." + weaponId, 0), 0, MaxUpgradeLevel);
		}

		/// <summary>Coin cost for the next Gunsmith level of a weapon (0 when maxed).</summary>
		public static int UpgradeCost(string weaponId) {
			int lv = WeaponUpgradeLevel(weaponId);
			if (lv >= MaxUpgradeLevel) return 0;
			return 60 + lv * 55;
		}

		public static bool TryUpgradeWeapon(string weaponId, out string message) {
			message = "";
			var spec = Net.WeaponCatalog.Get(weaponId);
			if (spec == null) { message = "Không tìm thấy vũ khí."; return false; }
			if (!IsWeaponUnlocked(weaponId)) { message = "Cần mở khóa " + spec.Name + " trước khi nâng cấp."; return false; }
			int lv = WeaponUpgradeLevel(weaponId);
			if (lv >= MaxUpgradeLevel) { message = spec.Name + " đã nâng cấp tối đa."; return false; }
			int cost = UpgradeCost(weaponId);
			if (!SpendCoins(cost)) { message = "Không đủ xu (" + Coins + "/" + cost + ")."; return false; }
			PlayerPrefs.SetInt(Prefix + "up." + weaponId, lv + 1);
			PlayerPrefs.Save();
			message = "Đã nâng cấp " + spec.Name + " lên cấp " + (lv + 1) + "/" + MaxUpgradeLevel + "!";
			return true;
		}

		/// <summary>Effective single-player Damage multiplier from Gunsmith upgrades (+7% per level).</summary>
		public static float UpgradedDamage(float baseDamage, string weaponId) {
			return baseDamage * (1f + 0.07f * WeaponUpgradeLevel(weaponId));
		}

		public static int UpgradedMagazine(int baseMag, string weaponId) {
			int lv = WeaponUpgradeLevel(weaponId);
			return baseMag + (lv + 1) / 2; // +1 round at levels 1, 3, 5
		}

		public static int UpgradedReserve(int baseReserve, string weaponId) {
			int lv = WeaponUpgradeLevel(weaponId);
			return baseReserve + Mathf.RoundToInt(baseReserve * 0.06f * lv);
		}

		public static float UpgradedReloadTime(float baseReload, string weaponId) {
			int lv = WeaponUpgradeLevel(weaponId);
			return baseReload * (1f - 0.05f * lv);
		}

		public static float UpgradedFireRate(float baseRate, string weaponId) {
			int lv = WeaponUpgradeLevel(weaponId);
			return baseRate * (1f + 0.02f * lv);
		}
	}
}
