using System.Collections.Generic;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>Pause, mid-match loadout picker and end-of-match result overlay for the LAN arena.</summary>
	public partial class PhantomArena
	{
		private void ClearOverlayChildren() {
			if (overlay == null) return;
			for (int i = overlay.childCount - 1; i >= 0; i--) {
				GameObject go = overlay.GetChild(i).gameObject;
				go.SetActive(false);
				Destroy(go);
			}
		}

		private void CloseAllOverlays() {
			pauseOpen = false;
			pickerOpen = false;
			resultOpen = false;
			ClearOverlayChildren();
		}

		// ==================================================================
		// Pause
		// ==================================================================
		private void TogglePause(bool open) {
			if (open && resultOpen) return;
			pauseOpen = open;
			if (!open) {
				if (!resultOpen) ClearOverlayChildren();
				return;
			}
			pickerOpen = false;
			BuildPauseOverlay();
		}

		private void BuildPauseOverlay() {
			ClearOverlayChildren();
			pauseOpen = true;

			PhantomUI.StretchImg(overlay, "PauseDim", PhantomTheme.Solid, new Color(0.015f, 0.015f, 0.025f, 0.84f), true);

			var panelRt = PhantomUI.Panel(overlay, "PausePanel", PhantomTheme.Surface, PhantomTheme.Accent, false, 3f);
			PhantomUI.Center(panelRt, 0f, 0f, 1040f, 860f);

			var title = PhantomUI.Label(panelRt, "Title", "PAUSED", 62, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(title.rectTransform, 0f, 1f, 44f, -26f, 520f, 76f);
			var sub = PhantomUI.Label(panelRt, "Sub", lan.RoomCode + "  ·  " + (lan.Mode == "tdm" ? "TEAM DEATHMATCH" : "FREE FOR ALL") + "  ·  " + (lan.IsHost ? "HOSTING" : "CLIENT"), 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(sub.rectTransform, 1f, 1f, -44f, -40f, 560f, 28f);

			// ---- Controls box ----
			var boxRt = PhantomUI.Panel(panelRt, "SettingsBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.92f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(boxRt, 0f, 1f, 44f, -128f, 952f, 382f);

			var sensLabel = PhantomUI.Label(boxRt, "SensLabel", "LOOK SENSITIVITY  " + PhantomSettings.Sensitivity.ToString("0.00") + "x", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(sensLabel.rectTransform, 0f, 1f, 28f, -18f, 600f, 30f);
			var slider = PhantomUI.Slider(boxRt, "SensSlider", 0.4f, 2.6f, PhantomSettings.Sensitivity, delegate(float v) {
				PhantomSettings.Sensitivity = v;
				if (sensLabel != null) sensLabel.text = "LOOK SENSITIVITY  " + v.ToString("0.00") + "x";
			});
			PhantomUI.Place((RectTransform)slider.transform, 0f, 1f, 28f, -62f, 896f, 44f);

			PhantomUI.ToggleButton(boxRt, "InvertY", "INVERT Y", PhantomSettings.InvertY, delegate(bool on) { PhantomSettings.InvertY = on; PhantomSettings.Save(); }, 290f, 62f);
			PhantomUI.Place((RectTransform)boxRt.Find("InvertY"), 0f, 1f, 28f, -136f, 290f, 62f);

			PhantomUI.ToggleButton(boxRt, "Gyro", "GYRO AIM", gyroOn, delegate(bool on) {
				gyroOn = on && SystemInfo.supportsGyroscope;
				PlayerPrefs.SetInt("phantom.gyro", gyroOn ? 1 : 0);
				if (SystemInfo.supportsGyroscope) Input.gyro.enabled = gyroOn;
				ShowToast(gyroOn ? "GYRO AIM ENABLED" : (on ? "NO GYROSCOPE ON THIS DEVICE" : "GYRO AIM DISABLED"));
			}, 290f, 62f);
			PhantomUI.Place((RectTransform)boxRt.Find("Gyro"), 0.5f, 1f, 0f, -136f, 290f, 62f);

			PhantomUI.ToggleButton(boxRt, "LowEnd", "LOW-END MODE", PhantomSettings.LowEnd, delegate(bool on) {
				PhantomSettings.LowEnd = on;
				ApplyQualitySettings();
				PhantomSettings.Save();
			}, 290f, 62f);
			PhantomUI.Place((RectTransform)boxRt.Find("LowEnd"), 1f, 1f, -28f, -136f, 290f, 62f);

			var note = PhantomUI.Label(boxRt, "Note", "THE HOST IS AUTHORITATIVE. THE MATCH CONTINUES WHILE THIS MENU IS OPEN.\nDRAG THE RIGHT SIDE TO AIM · LEFT STICK TO MOVE · KEYBOARD WASD + SPACE", 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Place(note.rectTransform, 0f, 1f, 28f, -224f, 890f, 74f);

			// ---- Actions ----
			PhantomUI.Button(panelRt, "ResumeBtn", "RESUME MATCH", ButtonKind.Primary, delegate { TogglePause(false); }, 28);
			PhantomUI.Place((RectTransform)panelRt.Find("ResumeBtn"), 0f, 1f, 44f, -540f, 952f, 84f);

			PhantomUI.Button(panelRt, "LeaveBtn", lan.IsHost ? "END MATCH & CLOSE ROOM" : "LEAVE MATCH", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 24);
			PhantomUI.Place((RectTransform)panelRt.Find("LeaveBtn"), 0f, 1f, 44f, -650f, 600f, 76f);

			if (lan.HasOtherHumans) {
				var info = PhantomUI.Label(panelRt, "Info", lan.PlayerCount + " PLAYERS CONNECTED", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(info.rectTransform, 1f, 1f, -44f, -672f, 320f, 30f);
			}
			var ver = PhantomUI.Label(panelRt, "Ver", "SHOOTAR PHANTOM EDITION  v" + PhantomSettings.Version, 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(ver.rectTransform, 0f, 0f, 44f, 22f, 600f, 24f);
		}

		// ==================================================================
		// Loadout picker (mid-match, only while waiting to respawn)
		// ==================================================================
		private void OpenPicker() {
			if (resultOpen) return;
			LanPlayer self = lan.Self;
			if (self != null && lan.Phase == "playing" && self.Alive) {
				ShowToast("YOU CAN ONLY SWITCH LOADOUT WHILE WAITING TO RESPAWN");
				return;
			}
			pauseOpen = false;
			pickerOpen = true;
			BuildPickerOverlay();
		}

		private void ClosePicker() {
			pickerOpen = false;
			if (!pauseOpen && !resultOpen) ClearOverlayChildren();
		}

		private void BuildPickerOverlay() {
			ClearOverlayChildren();
			pickerOpen = true;

			PhantomUI.StretchImg(overlay, "PickerDim", PhantomTheme.Solid, new Color(0.015f, 0.015f, 0.025f, 0.86f), true);
			var panelRt = PhantomUI.Panel(overlay, "PickerPanel", PhantomTheme.Surface, PhantomTheme.Cyan, false, 3f);
			PhantomUI.Center(panelRt, 0f, 0f, 1500f, 900f);

			var title = PhantomUI.Label(panelRt, "Title", "SELECT LOADOUT", 52, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(title.rectTransform, 0f, 1f, 36f, -22f, 760f, 64f);
			var sub = PhantomUI.Label(panelRt, "Sub", "SWITCHING IS ALLOWED ONLY WHILE YOU ARE WAITING TO RESPAWN  ·  AMMO RESETS TO A FULL MAGAZINE", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight, true);
			PhantomUI.Place(sub.rectTransform, 1f, 1f, -36f, -34f, 760f, 46f);

			var list = PhantomUI.MakeScroll(panelRt, "WeaponList", 10f);
			PhantomUI.Place(list.Root, 0f, 1f, 36f, -104f, 1428f, 682f);

			List<string> allowed = lan.AllowedWeapons;
			for (int i = 0; i < allowed.Count; i++) {
				string id = allowed[i];
				WeaponSpec w = WeaponCatalog.Get(id);
				if (w == null) continue;
				BuildPickerRow(list, w);
			}

			PhantomUI.Button(panelRt, "ClosePickerBtn", "BACK", ButtonKind.Secondary, delegate { ClosePicker(); }, 24);
			PhantomUI.Place((RectTransform)panelRt.Find("ClosePickerBtn"), 0f, 0f, 36f, 26f, 240f, 66f);
			var cur = PhantomUI.Label(panelRt, "Current", "CURRENT: " + (spec != null ? spec.Name.ToUpperInvariant() : curWeapon), 19, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(cur.rectTransform, 1f, 0f, -36f, 38f, 900f, 34f);
		}

		private void BuildPickerRow(PhantomUI.ScrollList list, WeaponSpec w) {
			string wid = w.Id;
			bool selected = wid == curWeapon;
			var row = PhantomUI.Panel(list.Content, "W_" + wid, selected ? PhantomTheme.Hex("1A2228") : PhantomTheme.Hex("131318"), selected ? PhantomTheme.Cyan : PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Layout(row.gameObject, 88f, 88f);

			var icon = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(wid), Color.white);
			PhantomUI.Place(icon.rectTransform, 0f, 0.5f, 14f, 0f, 72f, 72f);
			icon.preserveAspect = true;

			var name = PhantomUI.Label(row, "Name", w.Name.ToUpperInvariant(), 25, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(name.rectTransform, 0f, 0.5f, 102f, 10f, 420f, 34f);
			var cat = PhantomUI.Label(row, "Class", PhantomUI.WeaponClassLabel(w) + "  ·  " + PhantomUI.FireModeLabel(w), 15, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(cat.rectTransform, 0f, 0.5f, 102f, -16f, 460f, 24f);

			var stats = PhantomUI.Label(row, "Stats", PhantomUI.ShortStat(w), 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(stats.rectTransform, 0f, 0.5f, 560f, 0f, 660f, 30f);

			var btn = PhantomUI.Button(row, "Equip", selected ? "EQUIPPED" : "EQUIP", selected ? ButtonKind.Ghost : ButtonKind.Cyan, delegate {
				if (lan != null) lan.ChangeWeapon(wid);
				ClosePicker();
			}, 20);
			PhantomUI.Place((RectTransform)btn.transform, 1f, 0.5f, -14f, 0f, 172f, 62f);
			if (selected) PhantomUI.SetButtonEnabled(btn, false);
		}

		// ==================================================================
		// End-of-match results
		// ==================================================================
		private void BuildResultOverlay() {
			CloseAllOverlays();
			resultOpen = true;

			bool tdm = lan.Mode == "tdm";
			bool draw, win;
			if (tdm) {
				draw = lan.WinnerTeam < 0;
				win = !draw && lan.Self != null && lan.WinnerTeam == lan.Self.Team;
			}
			else {
				draw = string.IsNullOrEmpty(lan.WinnerId);
				win = !draw && lan.WinnerId == lan.SelfId;
			}
			Color headCol = draw ? PhantomTheme.Yellow : (win ? PhantomTheme.Cyan : PhantomTheme.Danger);
			string headline = draw ? "DRAW" : (win ? "VICTORY" : "DEFEAT");
			string reason = lan.EndReason == "time" ? "TIME EXPIRED" : (lan.EndReason == "kill_limit" ? "KILL LIMIT REACHED" : (lan.EndReason == "players" ? "NOT ENOUGH PLAYERS" : lan.EndReason.ToUpperInvariant()));

			PhantomUI.StretchImg(overlay, "ResultDim", PhantomTheme.Solid, new Color(0.015f, 0.015f, 0.025f, 0.88f), true);
			var panelRt = PhantomUI.Panel(overlay, "ResultPanel", PhantomTheme.Surface, headCol, false, 3f);
			PhantomUI.Center(panelRt, 0f, 0f, 1540f, 900f);

			// ---- Left column: headline + summary ----
			var tag = PhantomUI.Label(panelRt, "Tag", "MATCH COMPLETE", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(tag.rectTransform, 0f, 1f, 44f, -30f, 400f, 26f);
			var head = PhantomUI.Label(panelRt, "Headline", headline, 112, headCol, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(head.rectTransform, 0f, 1f, 40f, -62f, 700f, 130f);
			var headLine = PhantomUI.Img(panelRt, "HeadRule", PhantomTheme.Solid, headCol);
			PhantomUI.Place(headLine.rectTransform, 0f, 1f, 44f, -202f, 280f, 5f);

			var mode = PhantomUI.Label(panelRt, "Mode", (tdm ? "TEAM DEATHMATCH" : "FREE FOR ALL") + "  ·  " + reason, 24, PhantomTheme.Text, PhantomTheme.Bold, TextAnchor.UpperLeft);
			PhantomUI.Place(mode.rectTransform, 0f, 1f, 44f, -226f, 640f, 34f);

			int dur = Mathf.RoundToInt(Mathf.Max(0f, lan.MatchDuration));
			var durT = PhantomUI.Label(panelRt, "Dur", "DURATION  " + (dur / 60).ToString("00") + ":" + (dur % 60).ToString("00") + "  ·  KILL LIMIT " + lan.KillLimit, 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(durT.rectTransform, 0f, 1f, 44f, -270f, 640f, 28f);

			var scoreHead = PhantomUI.Label(panelRt, "ScoreHead", "SCOREBOARD", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(scoreHead.rectTransform, 0f, 1f, 44f, -328f, 400f, 28f);

			var scoreBox = PhantomUI.Panel(panelRt, "ScoreBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(scoreBox, 0f, 1f, 44f, -368f, 620f, 256f);
			var scoreTxt = PhantomUI.Label(scoreBox, "ScoreText", BuildScoreSummary(tdm, draw), 21, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(scoreTxt.rectTransform, 20f, 16f, 16f, 12f);

			// Action buttons.
			if (lan.IsHost) {
				PhantomUI.Button(panelRt, "RematchBtn", "REMATCH", ButtonKind.Primary, delegate {
					if (lan != null) lan.Rematch();
					CloseAllOverlays();
					ShowBanner("STARTING REMATCH", "WAITING FOR THE SERVER...");
				}, 28);
				PhantomUI.Place((RectTransform)panelRt.Find("RematchBtn"), 0f, 0f, 44f, 112f, 300f, 78f);

				PhantomUI.Button(panelRt, "LobbyBtn", "RETURN TO LOBBY", ButtonKind.Cyan, delegate {
					if (lan != null) lan.BackToLobby();
					CloseAllOverlays();
					ShowBanner("RETURNING TO LOBBY", "WAITING FOR THE SERVER...");
				}, 24);
				PhantomUI.Place((RectTransform)panelRt.Find("LobbyBtn"), 0f, 0f, 360f, 112f, 304f, 78f);

				PhantomUI.Button(panelRt, "LeaveResultBtn", "CLOSE ROOM", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 22);
				PhantomUI.Place((RectTransform)panelRt.Find("LeaveResultBtn"), 0f, 0f, 44f, 28f, 620f, 66f);
			}
			else {
				var wait = PhantomUI.Panel(panelRt, "WaitBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Place(wait, 0f, 0f, 44f, 112f, 620f, 78f);
				var waitT = PhantomUI.Label(wait, "W", "WAITING FOR HOST TO START A REMATCH OR RETURN TO LOBBY...", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter, true);
				PhantomUI.Stretch(waitT.rectTransform, 14f, 14f, 6f, 6f);
				PhantomUI.Button(panelRt, "LeaveResultBtn", "LEAVE MATCH", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 24);
				PhantomUI.Place((RectTransform)panelRt.Find("LeaveResultBtn"), 0f, 0f, 44f, 28f, 620f, 66f);
			}

			// ---- Right column: standings ----
			var stHead = PhantomUI.Label(panelRt, "StHead", tdm ? "TEAM SCORE" : "STANDINGS", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(stHead.rectTransform, 0f, 1f, 712f, -30f, 400f, 28f);
			var stBox = PhantomUI.Panel(panelRt, "StandBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(stBox, 0f, 1f, 712f, -68f, 784f, 778f);
			var stTxt = PhantomUI.Label(stBox, "StandText", BuildStandingsText(tdm), 24, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperLeft, false);
			PhantomUI.Stretch(stTxt.rectTransform, 22f, 18f, 18f, 16f);

			var ver = PhantomUI.Label(panelRt, "Ver", "SHOOTAR PHANTOM EDITION  v" + PhantomSettings.Version + "  ·  ROOM " + lan.RoomCode, 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ver.rectTransform, 1f, 0f, -30f, 24f, 760f, 24f);
		}

		private string BuildScoreSummary(bool tdm, bool draw) {
			var sb = new System.Text.StringBuilder();
			if (tdm) {
				int a = lan.TeamScores.Count > 0 ? lan.TeamScores[0] : 0;
				int b = lan.TeamScores.Count > 1 ? lan.TeamScores[1] : 0;
				sb.Append("<color=#38E0F8>CYAN</color>   ").Append(a.ToString().PadLeft(3)).Append('\n');
				sb.Append("<color=#FFB02E>AMBER</color>  ").Append(b.ToString().PadLeft(3)).Append('\n');
				sb.Append('\n');
				sb.Append(draw ? "NO WINNER" : (lan.WinnerTeam == 0 ? "CYAN TAKES THE MATCH" : "AMBER TAKES THE MATCH")).Append('\n');
				if (lan.Self != null) sb.Append("YOUR TEAM: ").Append(lan.Self.Team == 0 ? "CYAN" : "AMBER");
			}
			else {
				List<LanPlayer> st = SourceStandings();
				if (st.Count > 0) {
					LanPlayer top = st[0];
					sb.Append("WINNER  ").Append(top.Name.ToUpperInvariant()).Append("  ·  ").Append(top.Kills).Append(" KILLS").Append('\n');
					sb.Append("SCORE   ").Append(top.Score).Append('\n');
				}
				else sb.Append(draw ? "NO WINNER" : "MATCH OVER").Append('\n');
				LanPlayer self = lan.Self;
				if (self != null) {
					sb.Append('\n');
					sb.Append("<color=#EAC836>YOU</color>     ").Append(self.Kills).Append(" K  ·  ").Append(self.Deaths).Append(" D  ·  ").Append(self.Score).Append(" PTS").Append('\n');
					int rank = 1;
					List<LanPlayer> all = SourceStandings();
					for (int i = 0; i < all.Count; i++) if (all[i].Id == self.Id) { rank = i + 1; break; }
					sb.Append("RANK    #").Append(rank).Append(" OF ").Append(all.Count);
				}
			}
			return sb.ToString();
		}

		private List<LanPlayer> SourceStandings() {
			var list = new List<LanPlayer>();
			List<LanPlayer> src = (lan.Standings != null && lan.Standings.Count > 0) ? lan.Standings : lan.Players;
			if (src != null) for (int i = 0; i < src.Count; i++) if (src[i] != null) list.Add(src[i]);
			list.Sort(delegate(LanPlayer a, LanPlayer b) {
				int c = b.Kills.CompareTo(a.Kills);
				if (c != 0) return c;
				c = b.Score.CompareTo(a.Score);
				if (c != 0) return c;
				return a.Deaths.CompareTo(b.Deaths);
			});
			return list;
		}

		private string BuildStandingsText(bool tdm) {
			List<LanPlayer> list = SourceStandings();
			var sb = new System.Text.StringBuilder();
			if (tdm) {
				int a = lan.TeamScores.Count > 0 ? lan.TeamScores[0] : 0;
				int b = lan.TeamScores.Count > 1 ? lan.TeamScores[1] : 0;
				sb.Append("<color=#38E0F8>CYAN ").Append(a).Append("</color>   —   <color=#FFB02E>").Append(b).Append(" AMBER</color>\n\n");
			}
			sb.Append("<color=#8B8B92> #   GHOST            K   D   PTS</color>\n");
			for (int i = 0; i < list.Count && i < 9; i++) {
				LanPlayer p = list[i];
				string mark = p.Id == lan.SelfId ? "▸" : " ";
				string row = mark + (i + 1).ToString().PadLeft(2) + "  " + Fit(p.Name.ToUpperInvariant(), 14) + " " + p.Kills.ToString().PadLeft(3) + " " + p.Deaths.ToString().PadLeft(3) + " " + p.Score.ToString().PadLeft(5);
				if (tdm) row = "<color=" + (p.Team == 0 ? "#38E0F8" : "#FFB02E") + ">" + row + "</color>";
				if (p.Id == lan.SelfId) row = "<color=#EAC836>" + row + "</color>";
				sb.Append(row).Append('\n');
			}
			return sb.ToString();
		}
	}
}
