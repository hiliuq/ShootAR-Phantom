using System;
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

			var title = PhantomUI.Label(panelRt, "Title", "TẠM DỪNG", 58, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(title.rectTransform, 0f, 1f, 44f, -26f, 520f, 76f);
			var sub = PhantomUI.Label(panelRt, "Sub", lan.RoomCode + "  ·  " + ModeLabel(lan.Mode) + "  ·  " + (lan.IsHost ? "CHỦ PHÒNG" : "KHÁCH"), 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(sub.rectTransform, 1f, 1f, -44f, -40f, 560f, 28f);

			// ---- Controls box ----
			var boxRt = PhantomUI.Panel(panelRt, "SettingsBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.92f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(boxRt, 0f, 1f, 44f, -128f, 952f, 382f);

			var sensLabel = PhantomUI.Label(boxRt, "SensLabel", "ĐỘ NHẠY NGẮM  " + PhantomSettings.Sensitivity.ToString("0.00") + "x", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(sensLabel.rectTransform, 0f, 1f, 28f, -18f, 600f, 30f);
			var slider = PhantomUI.Slider(boxRt, "SensSlider", 0.4f, 2.6f, PhantomSettings.Sensitivity, delegate(float v) {
				PhantomSettings.Sensitivity = v;
				if (sensLabel != null) sensLabel.text = "ĐỘ NHẠY NGẮM  " + v.ToString("0.00") + "x";
			});
			PhantomUI.Place((RectTransform)slider.transform, 0f, 1f, 28f, -62f, 896f, 44f);

			PhantomUI.ToggleButton(boxRt, "InvertY", "ĐẢO TRỤC Y", PhantomSettings.InvertY, delegate(bool on) { PhantomSettings.InvertY = on; PhantomSettings.Save(); }, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("InvertY"), 0f, 1f, 28f, -126f, 290f, 54f);

			PhantomUI.ToggleButton(boxRt, "Gyro", "CON QUAY GYRO", gyroOn, delegate(bool on) {
				gyroOn = on && SystemInfo.supportsGyroscope;
				PlayerPrefs.SetInt("phantom.gyro", gyroOn ? 1 : 0);
				if (SystemInfo.supportsGyroscope) Input.gyro.enabled = gyroOn;
				ShowToast(gyroOn ? "ĐÃ BẬT CON QUAY GYRO" : (on ? "THIẾT BỊ KHÔNG CÓ GYRO" : "ĐÃ TẮT CON QUAY GYRO"));
			}, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("Gyro"), 0.5f, 1f, 0f, -126f, 290f, 54f);

			PhantomUI.ToggleButton(boxRt, "LowEnd", "CHẾ ĐỘ MÁY YẾU", PhantomSettings.LowEnd, delegate(bool on) {
				PhantomSettings.LowEnd = on;
				ApplyQualitySettings();
				PhantomSettings.Save();
			}, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("LowEnd"), 1f, 1f, -28f, -126f, 290f, 54f);

			PhantomUI.ToggleButton(boxRt, "ShakeReload", "LẮC ĐIỆN THOẠI NẠP ĐẠN", PhantomSettings.ShakeReload, delegate(bool on) {
				PhantomSettings.ShakeReload = on;
				PhantomSettings.Save();
				ShowToast(on ? "ĐÃ BẬT LẮC ĐỂ NẠP ĐẠN" : "ĐÃ TẮT LẮC ĐỂ NẠP ĐẠN");
			}, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("ShakeReload"), 0f, 1f, 28f, -190f, 290f, 54f);

			PhantomUI.ToggleButton(boxRt, "AimAssist", "HỖ TRỢ NGẮM MÀU ÁO", PhantomSettings.AimAssist, delegate(bool on) {
				PhantomSettings.AimAssist = on;
				PhantomSettings.Save();
				ShowToast(on ? "ĐÃ BẬT HỖ TRỢ NGẮM" : "ĐÃ TẮT HỖ TRỢ NGẮM");
			}, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("AimAssist"), 0.5f, 1f, 0f, -190f, 290f, 54f);

			bool realAr = ArCameraMode;
			Button arBtn = null;
			Action refreshAr = delegate {
				PhantomUI.SetButtonKind(arBtn, realAr ? ButtonKind.Primary : ButtonKind.Ghost);
				PhantomUI.SetButtonLabel(arBtn, realAr ? "CAMERA: THỰC TẾ" : "CAMERA: CẦN ẢO");
			};
			arBtn = PhantomUI.Button(boxRt, "ArMode", "", ButtonKind.Primary, delegate {
				realAr = !realAr;
				refreshAr();
				PhantomAudio.PlayUi("ui_toggle");
				ShowToast(realAr ? "ĐANG CHUYỂN SANG CAMERA THỰC TẾ…" : "ĐANG CHUYỂN SANG CẢNH ẢO…");
				SwitchArCameraMode(realAr);
			}, 20);
			arBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(290f, 54f);
			PhantomUI.Place((RectTransform)arBtn.transform, 1f, 1f, -28f, -190f, 290f, 54f);
			refreshAr();

			PhantomUI.ToggleButton(boxRt, "Torch", "ĐÈN PIN", PhantomSettings.Torch, delegate(bool on) {
				PhantomSettings.Torch = on;
				PhantomSettings.Save();
				PhantomTorch.SetSafe(on);
				ShowToast(on ? "ĐÃ BẬT ĐÈN PIN" : "ĐÃ TẮT ĐÈN PIN");
			}, 290f, 54f);
			PhantomUI.Place((RectTransform)boxRt.Find("Torch"), 0f, 1f, 28f, -254f, 290f, 54f);

			if (lan.IsHost) {
				PhantomUI.ToggleButton(boxRt, "DebugHitboxes", "HIỆN HỘP VA CHẠM", PhantomSettings.DebugHitboxes, delegate(bool on) {
					PhantomSettings.DebugHitboxes = on;
					PhantomSettings.Save();
					debugHitboxes = on;
					ShowToast(on ? "ĐÃ BẬT HỘP VA CHẠM (CHỈ CHỦ PHÒNG)" : "ĐÃ TẮT HỘP VA CHẠM");
				}, 290f, 54f);
				PhantomUI.Place((RectTransform)boxRt.Find("DebugHitboxes"), 0.5f, 1f, 0f, -254f, 290f, 54f);
			}

			var note = PhantomUI.Label(boxRt, "Note", "MÁY CHỦ PHÒNG KIỂM SOÁT MỌI PHÁT BẮN · TRẬN ĐẤU VẪN TIẾP DIỄN KHI TẠM DỪNG", 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft, false);
			PhantomUI.Place(note.rectTransform, 0f, 1f, 28f, -326f, 890f, 34f);

			// ---- Actions ----
			PhantomUI.Button(panelRt, "ResumeBtn", "TIẾP TỤC TRẬN ĐẤU", ButtonKind.Primary, delegate { TogglePause(false); }, 28);
			PhantomUI.Place((RectTransform)panelRt.Find("ResumeBtn"), 0f, 1f, 44f, -540f, 952f, 84f);

			PhantomUI.Button(panelRt, "LeaveBtn", lan.IsHost ? "KẾT THÚC & ĐÓNG PHÒNG" : "RỜI TRẬN ĐẤU", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 24);
			PhantomUI.Place((RectTransform)panelRt.Find("LeaveBtn"), 0f, 1f, 44f, -650f, 600f, 76f);

			if (lan.HasOtherHumans) {
				var info = PhantomUI.Label(panelRt, "Info", lan.PlayerCount + " NGƯỜI ĐANG KẾT NỐI", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(info.rectTransform, 1f, 1f, -44f, -672f, 320f, 30f);
			}
			var ver = PhantomUI.Label(panelRt, "Ver", "SHOOTAR BẢN PHANTOM  v" + PhantomSettings.Version, 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(ver.rectTransform, 0f, 0f, 44f, 22f, 600f, 24f);
		}

		// ==================================================================
		// Loadout picker (mid-match, only while waiting to respawn)
		// ==================================================================
		private void OpenPicker() {
			if (resultOpen) return;
			if (lan != null && lan.Mode == "gungame") {
				ShowToast("SÚNG TIẾN TỰ ĐỔI SÚNG SAU MỖI MẠNG HẠ");
				return;
			}
			LanPlayer self = lan.Self;
			if (self != null && lan.Phase == "playing" && self.Alive) {
				ShowToast("CHỈ ĐƯỢC ĐỔI VŨ KHÍ KHI ĐANG CHỜ HỒI SINH");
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

			var title = PhantomUI.Label(panelRt, "Title", "CHỌN VŨ KHÍ", 50, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(title.rectTransform, 0f, 1f, 36f, -22f, 760f, 64f);
			var sub = PhantomUI.Label(panelRt, "Sub", "CHỈ ĐỔI KHI ĐANG CHỜ HỒI SINH  ·  ĐẠN TỰ NẠP ĐẦY BĂNG", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight, true);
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

			PhantomUI.Button(panelRt, "ClosePickerBtn", "QUAY LẠI", ButtonKind.Secondary, delegate { ClosePicker(); }, 24);
			PhantomUI.Place((RectTransform)panelRt.Find("ClosePickerBtn"), 0f, 0f, 36f, 26f, 240f, 66f);
			var cur = PhantomUI.Label(panelRt, "Current", "HIỆN TẠI: " + (spec != null ? spec.Name.ToUpperInvariant() : curWeapon), 19, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(cur.rectTransform, 1f, 0f, -36f, 38f, 900f, 34f);
		}

		private void BuildPickerRow(PhantomUI.ScrollList list, WeaponSpec w) {
			string wid = w.Id;
			bool selected = wid == curWeapon;
			bool unlocked = ProgressionStore.IsWeaponUnlocked(wid);
			var row = PhantomUI.Panel(list.Content, "W_" + wid, selected ? PhantomTheme.Hex("1A2228") : PhantomTheme.Hex("131318"), selected ? PhantomTheme.Cyan : (unlocked ? PhantomTheme.SurfaceLine : PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.35f)), true, 2f);
			PhantomUI.Layout(row.gameObject, 88f, 88f);

			var icon = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(wid), unlocked ? Color.white : new Color(1f, 1f, 1f, 0.32f));
			PhantomUI.Place(icon.rectTransform, 0f, 0.5f, 14f, 0f, 72f, 72f);
			icon.preserveAspect = true;

			var name = PhantomUI.Label(row, "Name", w.Name.ToUpperInvariant(), 25, unlocked ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(name.rectTransform, 0f, 0.5f, 102f, 10f, 420f, 34f);
			var cat = PhantomUI.Label(row, "Class", PhantomUI.WeaponClassLabel(w) + "  ·  " + PhantomUI.FireModeLabel(w), 15, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(cat.rectTransform, 0f, 0.5f, 102f, -16f, 460f, 24f);

			var stats = PhantomUI.Label(row, "Stats", PhantomUI.ShortStat(w), 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(stats.rectTransform, 0f, 0.5f, 560f, 0f, 660f, 30f);

			if (!unlocked) {
				var lockLbl = PhantomUI.Label(row, "Lock", "CẦN CẤP " + w.UnlockLevel + "  ·  " + ProgressionStore.MasteryKills(wid) + " HẠ", 15, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(lockLbl.rectTransform, 1f, 0.5f, -196f, 0f, 240f, 30f);
				var unlock = PhantomUI.Button(row, "Unlock", "MỞ KHÓA · " + w.UnlockCost + " XU", ButtonKind.Danger, delegate {
					string msg;
					bool ok = ProgressionStore.TryUnlockWeapon(wid, out msg);
					ShowToast(msg);
					PhantomAudio.PlayAux("ui_click", 0.8f);
					if (ok) BuildPickerOverlay();
				}, 18);
				PhantomUI.Place((RectTransform)unlock.transform, 1f, 0.5f, -14f, 0f, 220f, 62f);
				PhantomUI.SetButtonEnabled(unlock, w.UnlockCost > 0 && ProgressionStore.Coins >= w.UnlockCost);
				return;
			}

			var btn = PhantomUI.Button(row, "Equip", selected ? "ĐANG DÙNG" : "CHỌN", selected ? ButtonKind.Ghost : ButtonKind.Cyan, delegate {
				if (lan != null) lan.ChangeWeapon(wid);
				ProgressionStore.SetEquipped(wid);
				ClosePicker();
			}, 20);
			PhantomUI.Place((RectTransform)btn.transform, 1f, 0.5f, -14f, 0f, 172f, 62f);
			if (selected) PhantomUI.SetButtonEnabled(btn, false);
		}

		// ==================================================================
		// End-of-match results
		// ==================================================================
		/// <summary>Mirrors the result overlay win/draw rules so progression is awarded to the right side.</summary>
		private void ComputeMatchOutcome(out bool draw, out bool win) {
			bool teamMode = lan.Mode == "tdm" || lan.Mode == "ctf";
			if (lan.Mode == "infection") {
				draw = false;
				win = lan.WinnerTeam >= 0 && lan.Self != null && lan.WinnerTeam == lan.Self.Team;
			}
			else if (teamMode) {
				draw = lan.WinnerTeam < 0;
				win = !draw && lan.Self != null && lan.WinnerTeam == lan.Self.Team;
			}
			else {
				draw = string.IsNullOrEmpty(lan.WinnerId);
				win = !draw && lan.WinnerId == lan.SelfId;
			}
		}

		private void RecordMatchResult() {
			if (matchRecorded || lan == null) return;
			matchRecorded = true;
			bool draw, win;
			ComputeMatchOutcome(out draw, out win);
			ProgressionStore.RecordMatchEnd(win, lan.Self != null ? lan.Self.Kills : 0);
		}

		private void BuildResultOverlay() {
			CloseAllOverlays();
			resultOpen = true;

			bool tdm = lan.Mode == "tdm" || lan.Mode == "ctf";
			bool draw, win;
			ComputeMatchOutcome(out draw, out win);
			Color headCol = draw ? PhantomTheme.Yellow : (win ? PhantomTheme.Cyan : PhantomTheme.Danger);
			string headline = draw ? "HÒA" : (win ? "CHIẾN THẮNG" : "THẤT BẠI");
			string reason = EndReasonLabel(lan.EndReason);

			PhantomUI.StretchImg(overlay, "ResultDim", PhantomTheme.Solid, new Color(0.015f, 0.015f, 0.025f, 0.88f), true);
			var panelRt = PhantomUI.Panel(overlay, "ResultPanel", PhantomTheme.Surface, headCol, false, 3f);
			PhantomUI.Center(panelRt, 0f, 0f, 1540f, 900f);

			// ---- Left column: headline + summary ----
			var tag = PhantomUI.Label(panelRt, "Tag", "KẾT THÚC TRẬN ĐẤU", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(tag.rectTransform, 0f, 1f, 44f, -30f, 400f, 26f);
			var head = PhantomUI.Label(panelRt, "Headline", headline, 112, headCol, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(head.rectTransform, 0f, 1f, 40f, -62f, 700f, 130f);
			var headLine = PhantomUI.Img(panelRt, "HeadRule", PhantomTheme.Solid, headCol);
			PhantomUI.Place(headLine.rectTransform, 0f, 1f, 44f, -202f, 280f, 5f);

			var mode = PhantomUI.Label(panelRt, "Mode", ModeLabel(lan.Mode) + "  ·  " + reason, 24, PhantomTheme.Text, PhantomTheme.Bold, TextAnchor.UpperLeft);
			PhantomUI.Place(mode.rectTransform, 0f, 1f, 44f, -226f, 640f, 34f);

			int dur = Mathf.RoundToInt(Mathf.Max(0f, lan.MatchDuration));
			string ruleTxt = lan.Mode == "ctf" ? "MỤC TIÊU " + lan.CaptureLimit + " LẦN CƯỚP CỜ"
				: (lan.Mode == "infection" ? "KẺ NHIỄM HẠ HẾT NGƯỜI SỐNG"
				: (lan.Mode == "gungame" ? "VƯỢT QUA " + ServerConfig.GunGameLadder.Length + " KHẨU SÚNG" : "GIỚI HẠN HẠ GỤC " + lan.KillLimit));
			var durT = PhantomUI.Label(panelRt, "Dur", "THỜI LƯỢNG  " + (dur / 60).ToString("00") + ":" + (dur % 60).ToString("00") + "  ·  " + ruleTxt, 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(durT.rectTransform, 0f, 1f, 44f, -270f, 640f, 28f);

			var scoreHead = PhantomUI.Label(panelRt, "ScoreHead", "BẢNG ĐIỂM", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(scoreHead.rectTransform, 0f, 1f, 44f, -328f, 400f, 28f);

			var scoreBox = PhantomUI.Panel(panelRt, "ScoreBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(scoreBox, 0f, 1f, 44f, -368f, 620f, 256f);
			var scoreTxt = PhantomUI.Label(scoreBox, "ScoreText", BuildScoreSummary(tdm, draw), 21, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(scoreTxt.rectTransform, 20f, 16f, 16f, 12f);

			// Action buttons.
			if (lan.IsHost) {
				PhantomUI.Button(panelRt, "RematchBtn", "ĐẤU LẠI", ButtonKind.Primary, delegate {
					if (lan != null) lan.Rematch();
					CloseAllOverlays();
					ShowBanner("BẮT ĐẦU VÁN MỚI", "ĐANG CHỜ MÁY CHỦ...");
				}, 28);
				PhantomUI.Place((RectTransform)panelRt.Find("RematchBtn"), 0f, 0f, 44f, 112f, 300f, 78f);

				PhantomUI.Button(panelRt, "LobbyBtn", "VỀ PHÒNG CHỜ", ButtonKind.Cyan, delegate {
					if (lan != null) lan.BackToLobby();
					CloseAllOverlays();
					ShowBanner("QUAY LẠI PHÒNG CHỜ", "ĐANG CHỜ MÁY CHỦ...");
				}, 24);
				PhantomUI.Place((RectTransform)panelRt.Find("LobbyBtn"), 0f, 0f, 360f, 112f, 304f, 78f);

				PhantomUI.Button(panelRt, "LeaveResultBtn", "ĐÓNG PHÒNG", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 22);
				PhantomUI.Place((RectTransform)panelRt.Find("LeaveResultBtn"), 0f, 0f, 44f, 28f, 620f, 66f);
			}
			else {
				var wait = PhantomUI.Panel(panelRt, "WaitBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Place(wait, 0f, 0f, 44f, 112f, 620f, 78f);
				var waitT = PhantomUI.Label(wait, "W", "ĐANG CHỜ CHỦ PHÒNG BẮT ĐẦU VÁN MỚI HOẶC VỀ PHÒNG CHỜ...", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter, true);
				PhantomUI.Stretch(waitT.rectTransform, 14f, 14f, 6f, 6f);
				PhantomUI.Button(panelRt, "LeaveResultBtn", "RỜI TRẬN ĐẤU", ButtonKind.Danger, delegate { LeaveToMenu(false); }, 24);
				PhantomUI.Place((RectTransform)panelRt.Find("LeaveResultBtn"), 0f, 0f, 44f, 28f, 620f, 66f);
			}

			// ---- Right column: standings ----
			var stHead = PhantomUI.Label(panelRt, "StHead", tdm ? "ĐIỂM ĐỘI" : "XẾP HẠNG", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(stHead.rectTransform, 0f, 1f, 712f, -30f, 400f, 28f);
			var stBox = PhantomUI.Panel(panelRt, "StandBox", PhantomTheme.WithAlpha(PhantomTheme.Hex("0E0E12"), 0.94f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(stBox, 0f, 1f, 712f, -68f, 784f, 778f);
			var stTxt = PhantomUI.Label(stBox, "StandText", BuildStandingsText(tdm), 24, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperLeft, false);
			PhantomUI.Stretch(stTxt.rectTransform, 22f, 18f, 18f, 16f);

			var ver = PhantomUI.Label(panelRt, "Ver", "SHOOTAR BẢN PHANTOM  v" + PhantomSettings.Version + "  ·  PHÒNG " + lan.RoomCode, 15, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ver.rectTransform, 1f, 0f, -30f, 24f, 760f, 24f);
		}

		private string BuildScoreSummary(bool tdm, bool draw) {
			var sb = new System.Text.StringBuilder();
			if (lan.Mode == "infection") {
				int infected = 0, survivors = 0;
				for (int i = 0; i < lan.Players.Count; i++) {
					LanPlayer p = lan.Players[i];
					if (p == null || !p.Connected) continue;
					if (p.Team == 1) infected++; else survivors++;
				}
				sb.Append("<color=#FF4D4D>NHIỄM</color>  ").Append(infected.ToString().PadLeft(3)).Append('\n');
				sb.Append("<color=#38E0F8>SỐNG SÓT</color> ").Append(survivors.ToString().PadLeft(3)).Append('\n');
				sb.Append('\n');
				LanPlayer selfInf = lan.Self;
				if (selfInf != null) sb.Append("BẠN: ").Append(selfInf.Team == 1 ? "KẺ NHIỄM" : "NGƯỜI SỐNG SÓT").Append('\n');
				sb.Append(infected > 0 && survivors == 0 ? "BẦY NHIỄM ĐÃ LAN HẾT" : "NGƯỜI SỐNG SÓT ĐÃ TRỤ ĐƯỢC");
			}
			else if (lan.Mode == "ctf") {
				int a = lan.CtfScores != null && lan.CtfScores.Length > 0 ? lan.CtfScores[0] : 0;
				int b = lan.CtfScores != null && lan.CtfScores.Length > 1 ? lan.CtfScores[1] : 0;
				sb.Append("<color=#38E0F8>LAM</color>   ").Append(a.ToString().PadLeft(3)).Append('\n');
				sb.Append("<color=#FFB02E>CAM</color>  ").Append(b.ToString().PadLeft(3)).Append('\n');
				sb.Append('\n');
				sb.Append(draw ? "KHÔNG CÓ ĐỘI THẮNG" : (lan.WinnerTeam == 0 ? "ĐỘI LAM THẮNG TRẬN" : "ĐỘI CAM THẮNG TRẬN")).Append('\n');
				if (lan.Self != null) sb.Append("ĐỘI CỦA BẠN: ").Append(lan.Self.Team == 0 ? "LAM" : "CAM");
				sb.Append('\n').Append("CƯỚP CỜ THẮNG: ").Append(lan.CaptureLimit);
			}
			else if (tdm) {
				int a = lan.TeamScores.Count > 0 ? lan.TeamScores[0] : 0;
				int b = lan.TeamScores.Count > 1 ? lan.TeamScores[1] : 0;
				sb.Append("<color=#38E0F8>LAM</color>   ").Append(a.ToString().PadLeft(3)).Append('\n');
				sb.Append("<color=#FFB02E>CAM</color>   ").Append(b.ToString().PadLeft(3)).Append('\n');
				sb.Append('\n');
				sb.Append(draw ? "KHÔNG CÓ ĐỘI THẮNG" : (lan.WinnerTeam == 0 ? "ĐỘI LAM THẮNG TRẬN" : "ĐỘI CAM THẮNG TRẬN")).Append('\n');
				if (lan.Self != null) sb.Append("ĐỘI CỦA BẠN: ").Append(lan.Self.Team == 0 ? "LAM" : "CAM");
			}
			else {
				List<LanPlayer> st = SourceStandings();
				if (st.Count > 0) {
					LanPlayer top = st[0];
					sb.Append("NGƯỜI THẮNG  ").Append(top.Name.ToUpperInvariant()).Append("  ·  ").Append(top.Kills).Append(" MẠNG HẠ").Append('\n');
					sb.Append("ĐIỂM        ").Append(top.Score).Append('\n');
				}
				else sb.Append(draw ? "KHÔNG CÓ NGƯỜI THẮNG" : "TRẬN ĐẤU KẾT THÚC").Append('\n');
				LanPlayer self = lan.Self;
				if (self != null) {
					sb.Append('\n');
					sb.Append("<color=#EAC836>BẠN</color>      ").Append(self.Kills).Append(" H  ·  ").Append(self.Deaths).Append(" C  ·  ").Append(self.Score).Append(" ĐIỂM").Append('\n');
					int rank = 1;
					List<LanPlayer> all = SourceStandings();
					for (int i = 0; i < all.Count; i++) if (all[i].Id == self.Id) { rank = i + 1; break; }
					sb.Append("HẠNG    #").Append(rank).Append(" / ").Append(all.Count);
				}
			}
			sb.Append("\n<color=#8B8B92>──────────────────────────</color>\n");
			sb.Append("<color=#EAC836>TIẾN TRÌNH</color>  CẤP ").Append(ProgressionStore.Level)
				.Append("  ·  ").Append(ProgressionStore.Xp).Append(" XP  ·  ").Append(ProgressionStore.Coins).Append(" XU")
				.Append("  ·  KỶ LỤC CHUỖI ").Append(ProgressionStore.BestKillstreak);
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
			if (lan.Mode == "infection") {
				int infected = 0, survivors = 0;
				for (int i = 0; i < lan.Players.Count; i++) {
					LanPlayer p = lan.Players[i];
					if (p == null || !p.Connected) continue;
					if (p.Team == 1) infected++; else survivors++;
				}
				sb.Append("<color=#FF4D4D>NHIỄM ").Append(infected).Append("</color>   —   <color=#38E0F8>SỐNG SÓT ").Append(survivors).Append("</color>\n\n");
			}
			else if (lan.Mode == "ctf") {
				int a = lan.CtfScores != null && lan.CtfScores.Length > 0 ? lan.CtfScores[0] : 0;
				int b = lan.CtfScores != null && lan.CtfScores.Length > 1 ? lan.CtfScores[1] : 0;
				sb.Append("<color=#38E0F8>LAM ").Append(a).Append("</color>   —   <color=#FFB02E>CAM ").Append(b).Append("</color>  ·  THẮNG ").Append(lan.CaptureLimit).Append(" LẦN\n\n");
			}
			else if (lan.Mode == "tdm") {
				int a = lan.TeamScores.Count > 0 ? lan.TeamScores[0] : 0;
				int b = lan.TeamScores.Count > 1 ? lan.TeamScores[1] : 0;
				sb.Append("<color=#38E0F8>LAM ").Append(a).Append("</color>   —   <color=#FFB02E>CAM ").Append(b).Append("</color>\n\n");
			}
			sb.Append("<color=#8B8B92> #   NGƯỜI CHƠI        H   C   ĐIỂM</color>\n");
			for (int i = 0; i < list.Count && i < 9; i++) {
				LanPlayer p = list[i];
				string mark = p.Id == lan.SelfId ? "▸" : " ";
				string row = mark + (i + 1).ToString().PadLeft(2) + "  " + Fit(p.Name.ToUpperInvariant(), 14) + " " + p.Kills.ToString().PadLeft(3) + " " + p.Deaths.ToString().PadLeft(3) + " " + p.Score.ToString().PadLeft(5);
				bool teamColor = lan.Mode == "tdm" || lan.Mode == "ctf";
				if (lan.Mode == "infection") row = "<color=" + (p.Team == 1 ? "#FF4D4D" : "#38E0F8") + ">" + row + "</color>";
				else if (teamColor) row = "<color=" + (p.Team == 0 ? "#38E0F8" : "#FFB02E") + ">" + row + "</color>";
				if (p.Id == lan.SelfId) row = "<color=#EAC836>" + row + "</color>";
				sb.Append(row).Append('\n');
			}
			return sb.ToString();
		}

		private static string ModeLabel(string mode) {
			if (mode == "tdm") return "ĐẤU ĐỘI";
			if (mode == "infection") return "NHIỄM";
			if (mode == "ctf") return "CƯỚP CỜ";
			if (mode == "gungame") return "SÚNG TIẾN";
			return "TỰ DO";
		}

		private static string EndReasonLabel(string reason) {
			if (reason == "time") return "HẾT THỜI GIAN";
			if (reason == "kills" || reason == "kill_limit") return "ĐẠT GIỚI HẠN HẠ GỤC";
			if (reason == "captures") return "ĐẠT SỐ LẦN CƯỚP CỜ";
			if (reason == "infection") return "BẦY NHIỄM ĐÃ LAN HẾT";
			if (reason == "gungame") return "HOÀN THÀNH CHUỖI SÚNG TIẾN";
			if (reason == "players") return "KHÔNG ĐỦ NGƯỜI CHƠI";
			if (string.IsNullOrEmpty(reason)) return "KẾT THÚC";
			return (reason ?? "").ToUpperInvariant();
		}
	}
}
