using System;
using System.Reflection;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Phantom HUD and controls for the original single-player AR scene. The legacy GameManager
	/// logic (camera pass-through, gyroscope aiming, spawners, score, win/lose rules) keeps running
	/// underneath; this layer replaces the old uGUI with the Phantom interface and drives weapons.
	/// </summary>
	public class PhantomSingle : MonoBehaviour
	{
		private Canvas canvas;
		private RectTransform hud;
		private RectTransform overlay;
		private Player player;
		private GameManager gm;
		private GameState gs;
		private ScoreManager score;
		private Button legacyFireButton;
		private WeaponController weapon;
		private Camera cam;

		private HoldButton fireHold;
		private Text healthText, ammoText, weaponName, weaponClass, scoreText, roundText, reloadLabel, banner, hint, fpsText, weaponTrait;
		private Image healthFill, reloadFill, weaponIcon;
		private RectTransform reloadBarRoot, reloadBtnRoot;
		private float bannerUntil;
		private int lastLevel = -1;
		private string lastWeaponShown = "";
		private bool resultShowing, overlayOpen, pauseOpen, pickerOpen;
		private bool resultWasWin;
		private bool oldPausedState;
		private const int HealthMax = 6;
		private float fpsAccum; private int fpsFrames;

		public static PhantomSingle Create(Transform root, out string error) {
			error = null;
			Player p = FindObjectOfType<Player>();
			GameManager g = FindObjectOfType<GameManager>();
			GameState s = FindObjectOfType<GameState>();
			if (p == null || g == null || s == null) {
				error = "Không tìm thấy đối tượng cảnh chơi đơn (Player/GameManager/GameState).";
				return null;
			}
			var go = new GameObject("PhantomSingle");
			go.transform.SetParent(root, false);
			var inst = go.AddComponent<PhantomSingle>();
			inst.player = p; inst.gm = g; inst.gs = s; inst.score = FindObjectOfType<ScoreManager>();
			inst.cam = Camera.main;
			inst.Setup();
			return inst;
		}

		private void Setup() {
			canvas = PhantomUI.NewCanvas(transform, "SingleHudCanvas", 60);
			// Keep only the camera pass-through canvas alive from the legacy scene.
			Canvas[] all = FindObjectsOfType<Canvas>();
			foreach (var c in all) {
				if (c == null || c == canvas) continue;
				if (c.gameObject.name == "Background Canvas") continue;
				c.gameObject.SetActive(false);
			}
			// Legacy UI helper should not react to hidden buttons; leave GameManager + GameState + Player active.
			if (gm != null) {
				FieldInfo f = typeof(GameManager).GetField("fireButton", BindingFlags.Instance | BindingFlags.NonPublic);
				if (f != null) legacyFireButton = f.GetValue(gm) as Button;
			}
			if (legacyFireButton == null) {
				foreach (var b in Resources.FindObjectsOfTypeAll<Button>()) {
					if (b != null && b.gameObject.name == "FireButton" && b.gameObject.scene.IsValid()) { legacyFireButton = b; break; }
				}
			}

			// Attach weapon controller (only ever equip unlocked weapons).
			weapon = player.gameObject.AddComponent<WeaponController>();
			string startWeapon = ProgressionStore.NormalizeEquipped(PhantomSettings.LastWeapon);
			PhantomSettings.LastWeapon = startWeapon;
			weapon.Setup(player, cam, startWeapon);

			hud = PhantomUI.Rect(canvas.transform, "Hud");
			PhantomUI.Stretch(hud);
			BuildHud();
			overlay = PhantomUI.Rect(canvas.transform, "Overlay");
			PhantomUI.Stretch(overlay);

			PhantomAudio.PlayMusic("bgm_arena");
			PhantomAudio.PlayAux("match_start", 0.55f);
			ShowBanner("VÒNG " + Mathf.Max(1, gs.Level).ToString("00") + "  ·  BẢO VỆ LÕI");
			ApplyQuality();
		}

		private static void ApplyQuality() {
			bool low = PhantomSettings.LowEnd;
			Application.targetFrameRate = low ? 30 : 60;
			QualitySettings.vSyncCount = low ? 0 : 1;
		}

		// ==================================================================
		// HUD construction
		// ==================================================================
		private void BuildHud() {
			// Crosshair
			var ch = PhantomUI.Rect(hud, "Crosshair");
			PhantomUI.Center(ch, 0, 0, 64, 64);
			CrosshairLine(ch, "Up", 0, 15, 3, 12);
			CrosshairLine(ch, "Down", 0, -15, 3, 12);
			CrosshairLine(ch, "Left", -15, 0, 12, 3);
			CrosshairLine(ch, "Right", 15, 0, 12, 3);
			var dot = PhantomUI.Img(ch, "Dot", PhantomTheme.Solid, PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.95f));
			PhantomUI.Center(dot.rectTransform, 0, 0, 5, 5);

			// ---- Top-left: vitals ----
			var vit = PhantomUI.Panel(hud, "Vitals", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.9f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(vit, 0, 1, 36, -28, 470, 132);
			var vt = PhantomUI.Label(vit, "T", "ĐỘ BỀN MA", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(vt.rectTransform, 0, 1, 22, -14, 300, 24);
			healthText = PhantomUI.Label(vit, "V", "6 / 6", 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperRight);
			PhantomUI.Place(healthText.rectTransform, 1, 1, -22, -8, 180, 40);
			Image hf;
			var bar = PhantomUI.Bar(vit, "HealthBar", PhantomTheme.AccentSoft, out hf);
			PhantomUI.Place(bar, 0, 0, 22, 18, 426, 30);
			healthFill = hf;
			var segments = PhantomUI.Rect(vit, "Segments");
			PhantomUI.Place(segments, 0, 0, 22, 18, 426, 30);
			for (int i = 1; i < HealthMax; i++) {
				var s = PhantomUI.Img(segments, "S" + i, PhantomTheme.Solid, PhantomTheme.WithAlpha(PhantomTheme.Bg, 0.9f));
				s.rectTransform.anchorMin = new Vector2(i / (float)HealthMax, 0.15f);
				s.rectTransform.anchorMax = new Vector2(i / (float)HealthMax, 0.85f);
				s.rectTransform.sizeDelta = new Vector2(4, 0);
				s.rectTransform.anchoredPosition = Vector2.zero;
			}

			// ---- Top-centre: round + score ----
			var top = PhantomUI.Panel(hud, "TopCenter", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.9f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(top, 0.5f, 1, 0, -28, 620, 104);
			roundText = PhantomUI.Label(top, "Round", "VÒNG 01", 38, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(roundText.rectTransform, 0, 0.5f, 26, 0, 280, 52);
			var sep = PhantomUI.Img(top, "Sep", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(sep.rectTransform, 0.5f, 0.5f, -40, 0, 4, 56);
			scoreText = PhantomUI.Label(top, "Score", "ĐIỂM 0", 34, PhantomTheme.Yellow, PhantomTheme.Title, TextAnchor.MiddleRight);
			PhantomUI.Place(scoreText.rectTransform, 1, 0.5f, -26, 0, 300, 48);

			// ---- Top-right: pause ----
			var pause = PhantomUI.Button(hud, "PauseBtn", "II   TẠM DỪNG", ButtonKind.Secondary, delegate { TogglePause(); }, 24);
			PhantomUI.Place((RectTransform)pause.transform, 1, 1, -36, -28, 210, 66);

			// ---- Bottom-right: weapon card ----
			var card = PhantomUI.Panel(hud, "WeaponCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.92f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1, 0, -44, 286, 600, 188);
			weaponIcon = PhantomUI.Img(card, "Icon", null, Color.white);
			PhantomUI.Place(weaponIcon.rectTransform, 0, 0.5f, 18, 0, 132, 132);
			weaponIcon.preserveAspect = true;
			weaponName = PhantomUI.Label(card, "Name", "", 32, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(weaponName.rectTransform, 0, 0.5f, 166, 42, 300, 40);
			weaponClass = PhantomUI.Label(card, "Class", "", 19, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(weaponClass.rectTransform, 0, 0.5f, 168, 8, 300, 26);
			weaponTrait = PhantomUI.Label(card, "Trait", "", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(weaponTrait.rectTransform, 0, 0, 166, 24, 260, 24);
			ammoText = PhantomUI.Label(card, "Ammo", "12 / 48", 42, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerRight);
			PhantomUI.Place(ammoText.rectTransform, 1, 0.5f, -22, 34, 210, 52);
			reloadLabel = PhantomUI.Label(card, "ReloadLabel", "", 18, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(reloadLabel.rectTransform, 1, 0.5f, -22, -16, 210, 26);
			Image rf;
			reloadBarRoot = PhantomUI.Bar(card, "ReloadBar", PhantomTheme.Yellow, out rf);
			PhantomUI.Place(reloadBarRoot, 1, 0, -22, 16, 150, 14);
			reloadBarRoot.anchorMin = new Vector2(1, 0); reloadBarRoot.anchorMax = new Vector2(1, 0);
			reloadFill = rf;
			reloadBarRoot.gameObject.SetActive(false);

			// ---- Bottom-right: fire + reload + swap ----
			var firePanel = PhantomUI.Panel(hud, "FireBtn", PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.92f), PhantomTheme.AccentSoft, false, 3f);
			PhantomUI.Place(firePanel, 1, 0, -46, 48, 216, 216);
			var ft = PhantomUI.Label(firePanel, "T", "BẮN", 44, Color.white, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(ft.rectTransform, 6, 6, 0, 6);
			var fsub = PhantomUI.Label(firePanel, "S", "GIỮ ĐỂ BẮN LIÊN", 16, PhantomTheme.WithAlpha(Color.white, 0.75f), PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Stretch(fsub.rectTransform, 6, 6, 0, 28);
			fireHold = firePanel.gameObject.AddComponent<HoldButton>();
			fireHold.OnDown += delegate { PhantomAudio.PlayAux("ui_press", 0.4f); };

			var reloadBtn = PhantomUI.Button(hud, "ReloadBtn", "NẠP ĐẠN", ButtonKind.Secondary, delegate { if (weapon != null) weapon.StartReload(); }, 26);
			PhantomUI.Place((RectTransform)reloadBtn.transform, 1, 0, -282, 48, 196, 86);
			reloadBtnRoot = (RectTransform)reloadBtn.transform;
			var swapBtn = PhantomUI.Button(hud, "SwapBtn", "TRANG BỊ", ButtonKind.Cyan, delegate { OpenWeaponPicker(); }, 26);
			PhantomUI.Place((RectTransform)swapBtn.transform, 1, 0, -282, 146, 196, 86);

			// ---- Bottom-left: hint ----
			hint = PhantomUI.Label(hud, "Hint", "NGẮM GYRO  ·  CHẠM ĐỂ BẮN  ·  GIỮ ĐỂ BẮN TỰ ĐỘNG", 19, PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.9f), PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(hint.rectTransform, 0, 0, 40, 40, 900, 28);

			// Banner
			banner = PhantomUI.Label(hud, "Banner", "", 54, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(banner.rectTransform, 0.5f, 1, 0, -190, 1400, 80);
			banner.gameObject.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.8f);

			// FPS
			fpsText = PhantomUI.Label(hud, "Fps", "", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(fpsText.rectTransform, 1, 0, -290, 42, 180, 24);
		}

		private void CrosshairLine(Transform parent, string name, float x, float y, float w, float h) {
			var shadow = PhantomUI.Img(parent, name + "S", PhantomTheme.Solid, new Color(0, 0, 0, 0.55f));
			PhantomUI.Center(shadow.rectTransform, x, y, w + 2, h + 2);
			var img = PhantomUI.Img(parent, name, PhantomTheme.Solid, new Color(1, 1, 1, 0.9f));
			PhantomUI.Center(img.rectTransform, x, y, w, h);
		}

		// ==================================================================
		// Per-frame logic
		// ==================================================================
		private void Update() {
			if (gs == null || weapon == null) return;
			float dt = Time.unscaledDeltaTime;

			// Pause toggle via Android back / Escape.
			if (Input.GetKeyDown(KeyCode.Escape) && !resultShowing) {
				if (pickerOpen) CloseOverlay();
				else if (pauseOpen) TogglePause();
				else TogglePause();
			}

			// Round banner lifecycle.
			if (bannerUntil > 0f && Time.unscaledTime > bannerUntil) { bannerUntil = 0f; banner.text = ""; }
			if (gs.Level != lastLevel) {
				if (lastLevel != -1) ShowBanner("VÒNG " + gs.Level.ToString("00") + "  ·  ĐANG TỚI");
				lastLevel = gs.Level;
			}

			// Win / lose overlay.
			if (!resultShowing && !overlayOpen && (gs.GameOver || gs.RoundWon)) {
				ShowResult(gs.RoundWon && !gs.GameOver);
			}
			else if (resultShowing && !gs.GameOver && !gs.RoundWon) {
				// Legacy handler accepted the continue (new round started or scene reloaded).
				HideOverlayInternal();
				resultShowing = false;
			}

			// Weapon input (only during live gameplay).
			bool live = !gs.Paused && !resultShowing && !overlayOpen;
			bool pulse = fireHold != null && fireHold.ConsumePulse();
			bool held = fireHold != null && fireHold.Held && live;
			if (Input.GetKeyDown(KeyCode.Space)) { pulse = true; held = true; }
			if (live) weapon.Tick(held, pulse);

			RefreshHud(dt);
		}

		private void RefreshHud(float dt) {
			// Vitals
			int hp = Mathf.Clamp(player.Health, 0, HealthMax);
			if (healthText != null) healthText.text = hp + " / " + HealthMax;
			PhantomUI.SetBar(healthFill, hp / (float)HealthMax);
			if (healthFill != null) healthFill.color = hp <= 1 ? PhantomTheme.Danger : (hp <= 3 ? PhantomTheme.Yellow : PhantomTheme.AccentSoft);

			// Top
			if (roundText != null) roundText.text = "VÒNG " + Mathf.Max(1, gs.Level).ToString("00");
			if (scoreText != null) scoreText.text = "ĐIỂM " + (score != null ? score.Score : 0).ToString("000000");

			// Weapon
			var spec = weapon.Spec;
			if (spec != null) {
				if (lastWeaponShown != spec.Id) {
					lastWeaponShown = spec.Id;
					weaponName.text = spec.Name.ToUpperInvariant();
					weaponClass.text = PhantomUI.CategoryLabel(spec.Category) + "  ·  " + PhantomUI.FireModeLabel(spec) + "  ·  " + Mathf.RoundToInt(spec.FireRate * 60f) + " PHÁT/PHÚT";
					weaponTrait.text = spec.IsBurst ? "Loạt " + spec.BurstCount + " viên" : (spec.Pellets > 1 ? spec.Pellets + " viên / phát" : (spec.Scoped ? "Có ống ngắm · tầm xa" : "Tầm hiệu quả " + Mathf.RoundToInt(spec.EffectiveRange) + "m"));
					var sprite = PhantomTheme.WeaponSprite(spec.Id);
					if (weaponIcon != null) { weaponIcon.sprite = sprite; weaponIcon.enabled = sprite != null; }
				}
				ammoText.text = "<color=" + (weapon.Mag <= spec.Magazine * 0.25f ? "#FF645F" : "#E7E7EA") + ">" + weapon.Mag + "</color> / " + weapon.Reserve;
			}
			bool rel = weapon.Reloading;
			if (reloadBarRoot != null && reloadBarRoot.gameObject.activeSelf != rel) reloadBarRoot.gameObject.SetActive(rel);
			if (reloadBtnRoot != null) {
				// swap the visuals of the reload button when reloading
			}
			if (rel) {
				float total = Mathf.Max(0.01f, weapon.ReloadTotal);
				float done = 1f - Mathf.Clamp01(weapon.ReloadRemaining / total);
				PhantomUI.SetBar(reloadFill, done);
				reloadLabel.text = "ĐANG NẠP " + weapon.ReloadRemaining.ToString("0.0") + "s";
				reloadLabel.color = PhantomTheme.Yellow;
			}
			else if (spec != null && weapon.Mag == 0) {
				reloadLabel.text = weapon.Reserve > 0 ? "HẾT ĐẠN — NẠP" : "KHÔNG CÒN ĐẠN";
				reloadLabel.color = PhantomTheme.Danger;
			}
			else if (spec != null && weapon.Mag <= spec.Magazine * 0.25f) {
				reloadLabel.text = "SẮP HẾT ĐẠN";
				reloadLabel.color = PhantomTheme.Yellow;
			}
			else { reloadLabel.text = "SẴN SÀNG"; reloadLabel.color = PhantomTheme.Green; }

			// FPS
			if (PhantomSettings.ShowFps) {
				fpsAccum += dt; fpsFrames++;
				if (fpsAccum >= 0.5f) { fpsText.text = Mathf.RoundToInt(fpsFrames / fpsAccum) + " FPS"; fpsAccum = 0f; fpsFrames = 0; }
			}
			else if (fpsText.text.Length > 0) fpsText.text = "";
		}

		private void ShowBanner(string text) {
			if (banner == null) return;
			banner.text = text;
			bannerUntil = Time.unscaledTime + 2.4f;
		}

		// ==================================================================
		// Overlays
		// ==================================================================
		private void CloseOverlay() {
			HideOverlayInternal();
			resultShowing = false;
		}

		private void HideOverlayInternal() {
			pauseOpen = false; pickerOpen = false; overlayOpen = false;
			if (overlay != null) PhantomUI.DestroyChildren(overlay);
			if (gs != null) gs.Paused = oldPausedState && false;
			ApplyLegacyVisibility(true);
		}

		private void ApplyLegacyVisibility(bool visible) {
			// Hidden legacy canvases stay disabled; nothing to toggle. Kept for clarity.
			_ = visible;
		}

		private RectTransform DimBackdrop(string name) {
			PhantomUI.DestroyChildren(overlay);
			overlayOpen = true;
			var bg = PhantomUI.StretchImg(overlay, name, PhantomTheme.Solid, new Color(0.02f, 0.02f, 0.03f, 0.82f), true);
			return (RectTransform)bg.transform;
		}

		private void TogglePause() {
			if (resultShowing) return;
			if (pauseOpen) { HideOverlayInternal(); return; }
			if (pickerOpen) { HideOverlayInternal(); return; }
			pauseOpen = true;
			oldPausedState = gs.Paused;
			gs.Paused = true;
			PhantomAudio.PlayAux("ui_open", 0.8f);
			DimBackdrop("PauseBackdrop");
			var card = PhantomUI.Panel(overlay, "PauseCard", PhantomTheme.Surface, PhantomTheme.Accent, false, 2f);
			PhantomUI.Center(card, 0, 0, 760, 640);
			var title = PhantomUI.Label(card, "T", "TẠM DỪNG", 64, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(title.rectTransform, 0.5f, 1, 0, -36, 700, 80);
			var sub = PhantomUI.Label(card, "S", "VÒNG " + Mathf.Max(1, gs.Level).ToString("00") + "  ·  ĐIỂM " + (score != null ? score.Score : 0), 22, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(sub.rectTransform, 0.5f, 1, 0, -122, 700, 30);
			var b1 = PhantomUI.Button(card, "Resume", "TIẾP TỤC", ButtonKind.Primary, delegate { HideOverlayInternal(); }, 30);
			PhantomUI.Place((RectTransform)b1.transform, 0.5f, 1, 0, -190, 600, 86);
			var b2 = PhantomUI.Button(card, "Restart", "CHƠI LẠI VÒNG", ButtonKind.Secondary, delegate {
				gs.Paused = false;
				SceneManager.LoadScene(1);
			}, 28);
			PhantomUI.Place((RectTransform)b2.transform, 0.5f, 1, 0, -292, 600, 82);
			var b3 = PhantomUI.Button(card, "Picker", "ĐỔI TRANG BỊ", ButtonKind.Cyan, delegate { OpenWeaponPicker(); }, 28);
			PhantomUI.Place((RectTransform)b3.transform, 0.5f, 1, 0, -390, 600, 82);
			var b4 = PhantomUI.Button(card, "Menu", "THOÁT VỀ MENU CHÍNH", ButtonKind.Danger, delegate {
				gs.Paused = false;
				Time.timeScale = 1f;
				SceneManager.LoadScene(0);
			}, 28);
			PhantomUI.Place((RectTransform)b4.transform, 0.5f, 1, 0, -488, 600, 82);
		}

		private void ShowResult(bool win) {
			resultShowing = true; resultWasWin = win;
			ProgressionStore.RecordMatchEnd(win, 0);
			ProgressionStore.GrantBonus(win ? 35 : 10, win ? 20 : 5);
			if (gs.Paused) { oldPausedState = true; gs.Paused = false; }
			DimBackdrop("ResultBackdrop");
			overlay.localScale = Vector3.one;
			var card = PhantomUI.Panel(overlay, "ResultCard", PhantomTheme.Surface, win ? PhantomTheme.Green : PhantomTheme.Danger, false, 2f);
			PhantomUI.Center(card, 0, 0, 860, 560);
			var tag = PhantomUI.Label(card, "Tag", win ? "KHU VỰC ĐÃ DỌN SẠCH" : "MẤT TÍN HIỆU", 20, win ? PhantomTheme.Green : PhantomTheme.Danger, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(tag.rectTransform, 0.5f, 1, 0, -44, 700, 28);
			var title = PhantomUI.Label(card, "Title", win ? "THẮNG VÒNG" : "KẾT THÚC", 84, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(title.rectTransform, 0.5f, 1, 0, -84, 800, 100);
			int survived = Mathf.Max(0, gs.Level - Configuration.StartingLevel);
			var stats = PhantomUI.Label(card, "Stats",
				(win ? "Đã hạ toàn bộ địch. Thu hồi tiếp tế." : "Bầy quái đã áp đảo vị trí của bạn.") + "\n\n" +
				"VÒNG  " + Mathf.Max(1, gs.Level).ToString("00") + "     ĐIỂM  " + (score != null ? score.Score : 0) + "\n" +
				"SỐ VÒNG SỐNG SÓT  " + (win ? survived : survived),
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(stats.rectTransform, 0.5f, 1, 0, -212, 780, 160);
			// Continue -> original GameManager handler (advance level or reload on defeat).
			var go = PhantomUI.Button(card, "Continue", win ? "VÀO VÒNG TIẾP   ▸" : "TRIỂN KHAI LẠI   ▸", win ? ButtonKind.Primary : ButtonKind.Danger, delegate {
				PhantomAudio.PlayAux(win ? "ui_press" : "respawn", 0.8f);
				if (legacyFireButton != null) {
					legacyFireButton.onClick.Invoke();
					// RoundWon / GameOver are cleared synchronously for RoundWon; scene reload handles defeat.
					HideOverlayInternal();
					resultShowing = false;
					if (win) ShowBanner("VÒNG " + Mathf.Max(1, gs.Level).ToString("00") + "  ·  ĐANG TỚI");
				}
				else {
					SceneManager.LoadScene(1);
				}
			}, 32);
			PhantomUI.Place((RectTransform)go.transform, 0.5f, 0, 0, 44, 620, 92);
		}

		private void OpenWeaponPicker() {
			if (weapon == null) return;
			bool cameFromPause = pauseOpen;
			pauseOpen = false;
			pickerOpen = true;
			oldPausedState = gs.Paused;
			gs.Paused = true;
			PhantomAudio.PlayAux("ui_open", 0.8f);
			DimBackdrop("PickerBackdrop");
			var card = PhantomUI.Panel(overlay, "PickerCard", PhantomTheme.Surface, PhantomTheme.Cyan, false, 2f);
			PhantomUI.Center(card, 0, 0, 1720, 940);
			var title = PhantomUI.Label(card, "T", "CHỌN TRANG BỊ", 46, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(title.rectTransform, 0, 1, 110, -22, 800, 60);
			var sub = PhantomUI.Label(card, "S", "23 VŨ KHÍ  ·  THỜI GIAN ĐÓNG BĂNG KHI CHỌN  ·  VŨ KHÍ MỚI ĐẦY ĐẠN", 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(sub.rectTransform, 1, 1, -44, -38, 900, 28);
			var close = PhantomUI.Button(card, "Close", "✕  ĐÓNG", ButtonKind.Ghost, delegate {
				HideOverlayInternal();
				if (cameFromPause) TogglePause();
			}, 24);
			PhantomUI.Place((RectTransform)close.transform, 1, 1, -30, -80, 190, 56);
			var scroll = PhantomUI.MakeScroll(card, "List", 8f);
			AnchorFill(scroll.Root, 30, 30, 150, 30);
			string current = weapon.WeaponId;
			foreach (var w in WeaponCatalog.All) {
				WeaponSpec ww = w;
				bool sel = ww.Id == current;
				bool unlocked = ProgressionStore.IsWeaponUnlocked(ww.Id);
				var row = PhantomUI.Panel(scroll.Content, "W_" + ww.Id, sel ? PhantomTheme.Hex("1B1D22") : PhantomTheme.Hex("101014"), sel ? PhantomTheme.Cyan : (unlocked ? PhantomTheme.SurfaceLine : PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.3f)), true, 2f);
				PhantomUI.Layout(row.gameObject, 84, 84);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(ww.Id), unlocked ? Color.white : new Color(1f, 1f, 1f, 0.3f));
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 14, 0, 68, 68);
				ic.preserveAspect = true;
				var wn = PhantomUI.Label(row, "N", ww.Name, 27, unlocked ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(wn.rectTransform, 0, 0.5f, 98, 12, 380, 34);
				var wc = PhantomUI.Label(row, "C", PhantomUI.CategoryLabel(ww.Category) + "  ·  " + PhantomUI.FireModeLabel(ww) + "  ·  " + Mathf.RoundToInt(ww.FireRate * 60f) + " PHÁT/PHÚT  ·  " + (ww.Pellets > 1 ? ww.Pellets + " VIÊN" : (ww.IsBurst ? "LOẠT " + ww.BurstCount + " VIÊN" : "ĐƠN PHÁT")), 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(wc.rectTransform, 0, 0.5f, 98, -16, 760, 26);
				var ws = PhantomUI.Label(row, "S", Mathf.RoundToInt(ww.Damage) + " SÁT THƯƠNG  ·  BĂNG " + ww.Magazine + "  ·  DỰ TRỮ " + ww.MaxReserve + "  ·  NẠP " + ww.ReloadTime.ToString("0.0") + "s  ·  " + Mathf.RoundToInt(ww.EffectiveRange) + "m", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(ws.rectTransform, 1, 0.5f, -160, 0, 700, 28);
				if (sel) {
					var t = PhantomUI.Label(row, "Eq", "ĐANG DÙNG", 19, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleCenter);
					PhantomUI.Place(t.rectTransform, 1, 0.5f, -24, 0, 120, 28);
				}
				else if (!unlocked) {
					var ck = PhantomUI.Label(row, "Ck", "KHÓA · CẤP " + ww.UnlockLevel, 16, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
					PhantomUI.Place(ck.rectTransform, 1, 0.5f, -200, 0, 180, 28);
					var unlock = PhantomUI.Button(row, "Unlock", "MỞ KHÓA · " + ww.UnlockCost + " XU", ButtonKind.Danger, delegate {
						string msg;
						bool ok = ProgressionStore.TryUnlockWeapon(ww.Id, out msg);
						ShowBanner(msg);
						PhantomAudio.PlayAux("ui_click", 0.8f);
						if (ok) { HideOverlayInternal(); OpenWeaponPicker(); }
					}, 19);
					PhantomUI.Place((RectTransform)unlock.transform, 1, 0.5f, -22, 0, 180, 58);
					PhantomUI.SetButtonEnabled(unlock, ww.UnlockCost > 0 && ProgressionStore.Coins >= ww.UnlockCost);
				}
				else {
					var pick = PhantomUI.Button(row, "Pick", "CHỌN", ButtonKind.Secondary, delegate {
						weapon.Equip(ww.Id, true);
						ProgressionStore.SetEquipped(ww.Id);
						PhantomAudio.PlayAux("ui_press", 0.7f);
						HideOverlayInternal();
						if (cameFromPause) TogglePause();
					}, 22);
					PhantomUI.Place((RectTransform)pick.transform, 1, 0.5f, -22, 0, 124, 58);
				}
			}
		}

		private static void AnchorFill(RectTransform rt, float l, float r, float t, float b) {
			rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
			rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
		}
	}
}
