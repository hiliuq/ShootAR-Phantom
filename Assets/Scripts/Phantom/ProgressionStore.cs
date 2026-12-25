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

		public static void RecordKill(string weaponId, bool headshot) {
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

		public static bool SpendCoins(int amount) {
			if (amount <= 0) return true;
			if (Coins < amount) return false;
			PlayerPrefs.SetInt(Prefix + "coins", Coins - amount);
			PlayerPrefs.Save();
			return true;
		}
	}
}
