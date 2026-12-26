using System.Collections.Generic;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>HUD construction, input handling and per-frame refresh for the LAN arena.</summary>
	public partial class PhantomArena
	{
		// ---- HUD widgets ----
		private Canvas hudCanvas;
		private RectTransform hud, overlay;
		private HoldButton fireHold;
		private Button pauseBtn, reloadBtn, loadoutBtn, pickupBtn, calibrateBtn, anchorBtn, zoomBtn, fragBtn, flashBtn, smokeBtn;
		private Text uavText, bleCompassText;
		private Image flashImg;
		private Image dmgFlash, hpFill, armorFill, reloadFill, weaponIcon;
		private Image[] crossLines = new Image[4];
		private RectTransform crossRoot, hitRoot, reloadBar, deathPanel;
		private CanvasGroup hitGroup;
		private Text hpText, armorText, statsText, timerText, modeText, modeText2, scoreText, kdText, pingText, streakText;
		private Text feedText, boardText, banner, bannerSub, toast, deathText, weaponName, weaponTrait, ammoText, reloadLabel;
		private string lastCardWeapon = "";
		private string lastLoadoutState = "";

		// ---- Screen muzzle flash + mini-radar ----
		private Image fireFlash;
		private RectTransform radarRoot, radarSweep;
		private Text radarLabel;
		private readonly List<Image> radarDots = new List<Image>();
		private Image radarSelfDot;
		private float radarPulse;

		// ---- Screen state ----
		private bool pauseOpen, pickerOpen, resultOpen;
		private bool movingNow;
		private string deathKillerText = "";
		private string deathKillerName = "";
		private string deathWeaponName = "";
		private float deathDistance = -1f;
		private bool deathHeadshot;
		private int killstreak, multiKillCount, lastStreakReward;
		private float lastKillAt = -10f;
		private float hitAt = -10f;
		private Color hitColor = Color.white;
		private float dmgAt = -10f;
		private float bannerUntil, toastUntil;
		private string bannerMain = "", bannerSmall = "";
		private float boardAt;

		private class FeedEntry { public string line; public float until; }
		private readonly List<FeedEntry> feed = new List<FeedEntry>();
		private bool feedDirty = true;

		private bool overlayBlocksPlay { get { return pauseOpen || pickerOpen || resultOpen; } }

		// ==================================================================
		// HUD construction
		// ==================================================================
		private void BuildHud() {
			hudCanvas = PhantomUI.NewCanvas(transform, "ArenaCanvas", 70);
			hud = PhantomUI.Rect(hudCanvas.transform, "Hud");
			PhantomUI.Stretch(hud);

			// Swipe-to-look (DragPad) removed: camera rotates ONLY with real phone movement/gyro.
			// Flashbang blinding overlay (never blocks input).
			flashImg = PhantomUI.StretchImg(hud, "FlashBangOverlay", GadgetSystem.FlashSprite ?? PhantomTheme.Solid, new Color(1f, 1f, 1f, 0f));
			flashImg.raycastTarget = false;

			// Red damage vignette (never blocks input).
			dmgFlash = PhantomUI.StretchImg(hud, "DamageFlash", PhantomTheme.Solid, new Color(0.85f, 0.08f, 0.06f, 0f));
			dmgFlash.raycastTarget = false;

			// ---- Vitals (top-left, compact) ----
			var vit = PhantomUI.Panel(hud, "Vitals", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.86f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(vit, 0f, 1f, 22f, -18f, 380f, 146f);
			var vt = PhantomUI.Label(vit, "T", "SINH LỰC", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(vt.rectTransform, 0f, 1f, 18f, -10f, 220f, 22f);
			hpText = PhantomUI.Label(vit, "HP", "100", 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperRight);
			PhantomUI.Place(hpText.rectTransform, 1f, 1f, -18f, -4f, 140f, 40f);
			Image hpImg;
			var hpBar = PhantomUI.Bar(vit, "HpBar", PhantomTheme.AccentSoft, out hpImg);
			PhantomUI.Place(hpBar, 0f, 1f, 18f, -46f, 344f, 24f);
			hpFill = hpImg;
			Image arImg;
			var arBar = PhantomUI.Bar(vit, "ArBar", PhantomTheme.Yellow, out arImg);
			PhantomUI.Place(arBar, 0f, 1f, 18f, -76f, 344f, 18f);
			armorFill = arImg;
			armorText = PhantomUI.Label(vit, "Armor", "GIÁP 50", 16, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(armorText.rectTransform, 0f, 1f, 18f, -102f, 170f, 24f);
			statsText = PhantomUI.Label(vit, "Stats", "0 HẠ · 0 CHẾT", 16, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(statsText.rectTransform, 1f, 1f, -18f, -102f, 180f, 24f);

			// ---- Centre top: clock + mode (compact) ----
			var top = PhantomUI.Panel(hud, "TopCenter", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.86f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(top, 0.5f, 1f, 0f, -18f, 600f, 96f);
			modeText = PhantomUI.Label(top, "Mode", "TỰ DO", 18, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(modeText.rectTransform, 0f, 0.5f, 18f, 13f, 180f, 24f);
			modeText2 = PhantomUI.Label(top, "Mode2", "GIỚI HẠN 15", 16, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(modeText2.rectTransform, 0f, 0.5f, 18f, -13f, 190f, 22f);
			timerText = PhantomUI.Label(top, "Timer", "05:00", 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(timerText.rectTransform, 0.5f, 0.5f, 0f, 0f, 180f, 60f);
			scoreText = PhantomUI.Label(top, "Score", "ĐIỂM 0", 18, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(scoreText.rectTransform, 1f, 0.5f, -18f, 13f, 190f, 24f);
			kdText = PhantomUI.Label(top, "KD", "0 HẠ · 0 CHẾT", 16, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(kdText.rectTransform, 1f, 0.5f, -18f, -13f, 190f, 22f);

			// ---- Pause + Quick Calibrate + UAV + Kill Feed (right) ----
			pauseBtn = PhantomUI.Button(hud, "PauseBtn", "II TẠM DỪNG", ButtonKind.Secondary, delegate { TogglePause(true); }, 20);
			PhantomUI.Place((RectTransform)pauseBtn.transform, 1f, 1f, -22f, -18f, 190f, 56f);
			calibrateBtn = PhantomUI.Button(hud, "CalibrateBtn", "CÂN GÓC", ButtonKind.Cyan, delegate {
				if (SystemInfo.supportsGyroscope) Input.gyro.enabled = gyroOn;
				gyroAttitudeReady = false;
				compassOffsetReady = false;
				lastLookAt = -10f;
				ShowToast("ĐÃ ĐỒNG BỘ HƯỚNG 0°");
				PhantomAudio.PlayUi("ui_click");
			}, 18);
			PhantomUI.Place((RectTransform)calibrateBtn.transform, 1f, 1f, -218f, -18f, 138f, 56f);
			anchorBtn = PhantomUI.Button(hud, "AnchorBtn", "GỐC AR", ButtonKind.Success, delegate { SetArAnchor(); }, 18);
			PhantomUI.Place((RectTransform)anchorBtn.transform, 1f, 1f, -364f, -18f, 138f, 56f);
			uavText = PhantomUI.Label(hud, "UavStatus", "", 17, PhantomTheme.Purple, PhantomTheme.Mono, TextAnchor.UpperRight, true);
			PhantomUI.Place(uavText.rectTransform, 1f, 1f, -22f, -82f, 440f, 48f);
			feedText = PhantomUI.Label(hud, "KillFeed", "", 20, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperRight, true);
			PhantomUI.Place(feedText.rectTransform, 1f, 1f, -22f, -134f, 520f, 140f);

			var board = PhantomUI.Panel(hud, "Board", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.72f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(board, 0f, 1f, 22f, -174f, 380f, 200f);
			boardText = PhantomUI.Label(board, "B", "", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(boardText.rectTransform, 12f, 10f, 8f, 8f);
			pingText = PhantomUI.Label(hud, "Ping", "", 16, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(pingText.rectTransform, 0f, 1f, 24f, -382f, 380f, 22f);
			streakText = PhantomUI.Label(hud, "Killstreak", "", 22, PhantomTheme.Yellow, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(streakText.rectTransform, 0.5f, 1f, 0f, -122f, 640f, 32f);

			// ---- Screen flash (muzzle) ----
			fireFlash = PhantomUI.StretchImg(hud, "FireFlash", PhantomTheme.Solid, new Color(1f, 0.85f, 0.55f, 0f));
			fireFlash.raycastTarget = false;

			// ---- Mini-radar (supplies, teammates, enemies on UAV/reveal) ----
			radarRoot = PhantomUI.Rect(hud, "Radar");
			PhantomUI.Place(radarRoot, 0f, 0.5f, 24f, 4f, 178f, 178f);
			var radarDisc = PhantomUI.Img(radarRoot, "Disc", PhantomTheme.Circle, new Color(0.025f, 0.035f, 0.055f, 0.78f));
			PhantomUI.Stretch(radarDisc.rectTransform);
			radarDisc.raycastTarget = false;
			var radarInner = PhantomUI.Img(radarRoot, "InnerRing", PhantomTheme.Circle, new Color(1f, 1f, 1f, 0.055f));
			PhantomUI.Center(radarInner.rectTransform, 0f, 0f, 118f, 118f);
			radarInner.raycastTarget = false;
			var radarCore = PhantomUI.Img(radarRoot, "Core", PhantomTheme.Circle, new Color(0.025f, 0.035f, 0.055f, 0.95f));
			PhantomUI.Center(radarCore.rectTransform, 0f, 0f, 112f, 112f);
			radarCore.raycastTarget = false;
			radarSweep = PhantomUI.Rect(radarRoot, "Sweep");
			PhantomUI.Center(radarSweep, 0f, 0f, 168f, 2f);
			var sweepImg = radarSweep.gameObject.AddComponent<Image>();
			sweepImg.sprite = PhantomTheme.Solid;
			sweepImg.color = new Color(0.22f, 0.88f, 0.97f, 0.14f);
			sweepImg.raycastTarget = false;
			radarSelfDot = PhantomUI.Img(radarRoot, "Self", PhantomTheme.Circle, PhantomTheme.Yellow);
			PhantomUI.Center(radarSelfDot.rectTransform, 0f, 0f, 13f, 13f);
			radarSelfDot.raycastTarget = false;
			radarLabel = PhantomUI.Label(radarRoot, "Lbl", "RA-ĐA", 13, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperCenter);
			PhantomUI.Place(radarLabel.rectTransform, 0.5f, 1f, 0f, -4f, 160f, 18f);

			// ---- Crosshair ----
			crossRoot = PhantomUI.Rect(hud, "Crosshair");
			PhantomUI.Center(crossRoot, 0f, 0f, 10f, 10f);
			Color crossCol = new Color(1f, 1f, 1f, 0.9f);
			for (int i = 0; i < 4; i++) {
				bool vert = i < 2;
				var img = PhantomUI.Img(crossRoot, "L" + i, PhantomTheme.Solid, crossCol);
				PhantomUI.Center(img.rectTransform, 0f, 0f, vert ? 3f : 13f, vert ? 13f : 3f);
				crossLines[i] = img;
			}
			var dot = PhantomUI.Img(crossRoot, "Dot", PhantomTheme.Circle, crossCol);
			PhantomUI.Center(dot.rectTransform, 0f, 0f, 5f, 5f);

			// ---- Hitmarker (diagonal X) ----
			hitRoot = PhantomUI.Rect(hud, "Hitmarker");
			PhantomUI.Center(hitRoot, 0f, 0f, 10f, 10f);
			hitGroup = PhantomUI.Group(hitRoot.gameObject);
			hitGroup.alpha = 0f;
			hitGroup.blocksRaycasts = false;
			hitGroup.interactable = false;
			HitLine("H0", -12f, 12f, -45f);
			HitLine("H1", 12f, 12f, 45f);
			HitLine("H2", -12f, -12f, 45f);
			HitLine("H3", 12f, -12f, -45f);

			// Virtual joystick REMOVED: player moves strictly by real-world walking (PDR steps + gyro).
			// Bottom-left holds Combat Gadgets (Frag, Flashbang, Smoke).
			fragBtn = PhantomUI.Button(hud, "FragBtn", "LỰU ĐẠN", ButtonKind.Primary, delegate {
				if (gadgets != null && camT != null && gadgets.TryThrow(GadgetKind.Frag, camT.position, camT.forward, world))
					ShowToast("ĐÃ NÉM LỰU ĐẠN!");
			}, 18);
			PhantomUI.Place((RectTransform)fragBtn.transform, 0f, 0f, 22f, 52f, 136f, 64f);

			flashBtn = PhantomUI.Button(hud, "FlashBtn", "FLASH", ButtonKind.Cyan, delegate {
				if (gadgets != null && camT != null && gadgets.TryThrow(GadgetKind.Flash, camT.position, camT.forward, world))
					ShowToast("ĐÃ NÉM FLASHBANG!");
			}, 18);
			PhantomUI.Place((RectTransform)flashBtn.transform, 0f, 0f, 166f, 52f, 118f, 64f);

			smokeBtn = PhantomUI.Button(hud, "SmokeBtn", "KHÓI", ButtonKind.Secondary, delegate {
				if (gadgets != null && camT != null && gadgets.TryThrow(GadgetKind.Smoke, camT.position, camT.forward, world))
					ShowToast("ĐÃ THẢ KHÓI!");
			}, 18);
			PhantomUI.Place((RectTransform)smokeBtn.transform, 0f, 0f, 292f, 52f, 112f, 64f);

			zoomBtn = PhantomUI.Button(hud, "ZoomBtn", "1X", ButtonKind.Secondary, delegate {
				zoomLevel = zoomLevel == 1 ? 2 : (zoomLevel == 2 ? 4 : 1);
				PhantomUI.SetButtonLabel(zoomBtn, zoomLevel + "X");
				PhantomAudio.PlayUi("ui_click");
			}, 16);
			PhantomUI.Place((RectTransform)zoomBtn.transform, 1f, 0f, -372f, 22f, 88f, 52f);

			bleCompassText = PhantomUI.Label(hud, "BleCompass", "", 16, PhantomTheme.PhOk, PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(bleCompassText.rectTransform, 0f, 0f, 22f, 128f, 540f, 24f);

			var hint = PhantomUI.Label(hud, "Hint", "DI CHUYỂN & XOAY ĐIỆN THOẠI THẬT  ·  GIỮ NÚT BẮN", 16, PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.9f), PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(hint.rectTransform, 0f, 0f, 22f, 16f, 680f, 22f);

			// ---- Manual Supply Pickup Button (bottom-center, auto-shows near crate) ----
			pickupBtn = PhantomUI.Button(hud, "PickupBtn", "NHẶT TIẾP TẾ", ButtonKind.Success, delegate {
				if (lan != null && !string.IsNullOrEmpty(nearestBoxId)) {
					lan.SendPickup(nearestBoxId);
					PhantomAudio.PlayUi("ui_click");
				}
			}, 24);
			PhantomUI.Place((RectTransform)pickupBtn.transform, 0.5f, 0f, 0f, 120f, 320f, 74f);
			pickupBtn.gameObject.SetActive(false);

			// ---- Fire / reload / loadout (bottom-right, compact) ----
			var fire = PhantomUI.Panel(hud, "FireBtn", PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.93f), PhantomTheme.AccentSoft, false, 3f);
			PhantomUI.Place(fire, 1f, 0f, -22f, 22f, 180f, 180f);
			var fireT = PhantomUI.Label(fire, "T", "BẮN", 40, Color.white, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(fireT.rectTransform, 6f, 6f, 0f, 22f);
			var fireS = PhantomUI.Label(fire, "S", "GIỮ ĐỂ XẢ ĐẠN", 13, PhantomTheme.WithAlpha(Color.white, 0.82f), PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Stretch(fireS.rectTransform, 6f, 6f, 0f, 18f);
			fireHold = fire.gameObject.AddComponent<HoldButton>();
			fireHold.OnDown = delegate { PhantomAudio.PlayAux("ui_press", 0.35f); };

			reloadBtn = PhantomUI.Button(hud, "ReloadBtn", "NẠP ĐẠN", ButtonKind.Secondary, delegate { StartReload(); }, 22);
			PhantomUI.Place((RectTransform)reloadBtn.transform, 1f, 0f, -214f, 22f, 148f, 80f);
			loadoutBtn = PhantomUI.Button(hud, "LoadoutBtn", "VŨ KHÍ", ButtonKind.Cyan, delegate { OpenPicker(); }, 20);
			PhantomUI.Place((RectTransform)loadoutBtn.transform, 1f, 0f, -214f, 110f, 148f, 70f);

			// ---- Weapon card (compact) ----
			var card = PhantomUI.Panel(hud, "WeaponCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.9f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1f, 0f, -22f, 212f, 470f, 142f);
			weaponIcon = PhantomUI.Img(card, "Icon", null, Color.white);
			PhantomUI.Place(weaponIcon.rectTransform, 0f, 0.5f, 12f, 2f, 102f, 102f);
			weaponIcon.preserveAspect = true;
			weaponName = PhantomUI.Label(card, "Name", "", 24, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(weaponName.rectTransform, 0f, 0.5f, 124f, 22f, 210f, 34f);
			weaponTrait = PhantomUI.Label(card, "Trait", "", 15, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(weaponTrait.rectTransform, 0f, 0.5f, 124f, -12f, 220f, 22f);
			ammoText = PhantomUI.Label(card, "Ammo", "0 / 0", 36, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerRight);
			PhantomUI.Place(ammoText.rectTransform, 1f, 0.5f, -16f, 20f, 180f, 46f);
			reloadLabel = PhantomUI.Label(card, "ReloadLabel", "SẴN SÀNG", 15, PhantomTheme.Green, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(reloadLabel.rectTransform, 1f, 0.5f, -16f, -20f, 180f, 22f);
			Image rf;
			reloadBar = PhantomUI.Bar(card, "ReloadBar", PhantomTheme.Yellow, out rf);
			PhantomUI.Place(reloadBar, 1f, 0f, -16f, 10f, 168f, 12f);
			reloadFill = rf;
			reloadBar.gameObject.SetActive(false);

			// ---- Death panel ----
			deathPanel = PhantomUI.Panel(hud, "DeathPanel", PhantomTheme.WithAlpha(PhantomTheme.Hex("1B0C0D"), 0.92f), PhantomTheme.Danger, false, 2f);
			PhantomUI.Center(deathPanel, 0f, 40f, 760f, 250f);
			var dt = PhantomUI.Label(deathPanel, "T", "BẠN ĐÃ BỊ HẠ", 48, PhantomTheme.Danger, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(dt.rectTransform, 0.5f, 1f, 0f, -12f, 720f, 58f);
			deathText = PhantomUI.Label(deathPanel, "D", "", 22, PhantomTheme.Text, PhantomTheme.Body, TextAnchor.MiddleCenter, true);
			PhantomUI.Place(deathText.rectTransform, 0.5f, 0.5f, 0f, -8f, 710f, 138f);
			var dh = PhantomUI.Label(deathPanel, "H", "CÓ THỂ ĐỔI VŨ KHÍ KHI CHỜ HỒI SINH", 16, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(dh.rectTransform, 0.5f, 0f, 0f, 10f, 700f, 22f);
			deathPanel.gameObject.SetActive(false);

			// ---- Banner ----
			banner = PhantomUI.Label(hud, "Banner", "", 66, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(banner.rectTransform, 0.5f, 1f, 0f, -142f, 1500f, 84f);
			banner.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.85f);
			bannerSub = PhantomUI.Label(hud, "BannerSub", "", 23, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(bannerSub.rectTransform, 0.5f, 1f, 0f, -228f, 1500f, 32f);
			bannerSub.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.85f);

			// ---- Toast ----
			toast = PhantomUI.Label(hud, "Toast", "", 24, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(toast.rectTransform, 0.5f, 0f, 0f, 330f, 1100f, 34f);
			toast.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.85f);

			// ---- Overlay root (pause / loadout picker / results) ----
			overlay = PhantomUI.Rect(hudCanvas.transform, "Overlay");
			PhantomUI.Stretch(overlay);
		}

		private void HitLine(string name, float x, float y, float angle) {
			var img = PhantomUI.Img(hitRoot, name, PhantomTheme.Solid, Color.white);
			PhantomUI.Center(img.rectTransform, x, y, 20f, 4f);
			img.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
		}

		// ==================================================================
		// Per-frame
		// ==================================================================
		private void Update() {
			if (lan == null) return;
			if (leaving) return;
			float dt = Time.unscaledDeltaTime;
			float now = Time.unscaledTime;

			// Session ended from underneath us (host returned to lobby / closed the room / socket dropped).
			if (lan.Phase == "lobby") {
				leaving = true;
				PhantomMainMenu.PendingScreen = "lobby";
				SceneManager.LoadScene(0);
				return;
			}
			if (lan.Phase == "closed" || (lan.Phase == "idle" && lan.Role == "idle")) {
				leaving = true;
				PhantomMainMenu.PendingScreen = "";
				string note = !string.IsNullOrEmpty(lan.StatusLine) ? lan.StatusLine : "Mất kết nối với chủ phòng.";
				PhantomMainMenu.PendingNotice = note;
				SceneManager.LoadScene(0);
				return;
			}
			if (lan.Phase == "error" && lan.Role != "client") {
				leaving = true;
				PhantomMainMenu.PendingNotice = string.IsNullOrEmpty(lan.LastError) ? "Đã mất kết nối." : lan.LastError;
				SceneManager.LoadScene(0);
				return;
			}
			if (lan.Phase == "ended" && !resultOpen) BuildResultOverlay();

			// Hardware / editor back button.
			if (Input.GetKeyDown(KeyCode.Escape)) {
				if (pickerOpen) ClosePicker();
				else if (pauseOpen) TogglePause(false);
				else if (!resultOpen) TogglePause(true);
			}

			LanPlayer self = lan.Self;
			bool alive = IsAlive;
			bool canPlay = alive && posInit && !overlayBlocksPlay && !pickerOpen;

			// ---- Look (strictly physical phone rotation via gyro; swipe aiming removed) ----
			float kx = 0f, ky = 0f;
			if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) kx += 1f;
			if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) kx -= 1f;
			if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) ky += 1f;
			if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) ky -= 1f;

			movingNow = false;
			if (canPlay) {
				float sens = PhantomSettings.Sensitivity;
				if (gyroOn && SystemInfo.supportsGyroscope) {
					if (!Input.gyro.enabled) Input.gyro.enabled = true;
					Quaternion q = Input.gyro.attitude;
					if (q.x != 0f || q.y != 0f || q.z != 0f || q.w != 0f) {
						Quaternion uq = Quaternion.Euler(90f, 0f, 0f) * new Quaternion(q.x, q.y, -q.z, -q.w);
						Vector3 e = uq.eulerAngles;
						float gy = e.y;
						float gp = e.x > 180f ? e.x - 360f : e.x;
						float gr = e.z > 180f ? e.z - 360f : e.z;
						float targetPeek = Mathf.Abs(gr) < 8f ? 0f : Mathf.Clamp(gr / 28f, -1f, 1f);
						rollPeek = Mathf.Lerp(rollPeek, targetPeek, Mathf.Clamp01(dt * 10f));
						if (!gyroAttitudeReady) {
							gyroAttitudeReady = true;
							gyroYawOffset = yaw - gy;
							gyroPitchOffset = pitch - (-gp);
						} else {
							float targetYaw = gyroYawOffset + gy;
							float targetPitch = Mathf.Clamp(gyroPitchOffset + (-gp), -82f, 82f);
							yaw = Mathf.LerpAngle(yaw, targetYaw, Mathf.Clamp01(dt * 18f));
							pitch = Mathf.Lerp(pitch, targetPitch, Mathf.Clamp01(dt * 18f));
						}
					} else {
						Vector3 rate = Input.gyro.rotationRateUnbiased * Mathf.Rad2Deg;
						yaw += -rate.y * dt * gyroGain * sens;
						pitch += rate.x * dt * gyroGain * sens;
					}
				}
				pitch = Mathf.Clamp(pitch, -82f, 82f);
				if (yaw > 360f) yaw -= 360f; else if (yaw < -360f) yaw += 360f;
				UpdateCompass(dt, canPlay && !movingNow);

				Vector2 mv = new Vector2(kx, ky);
				if (mv.sqrMagnitude > 1f) mv.Normalize();
				if (mv.sqrMagnitude > 0.0025f) {
					movingNow = true;
					float yr = yaw * Mathf.Deg2Rad;
					Vector3 fwd = new Vector3(Mathf.Sin(yr), 0f, Mathf.Cos(yr));
					Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
					Vector3 np = pos + (fwd * mv.y + right * mv.x) * MoveSpeed * dt;
					np.y = 0f;
					float r = Mathf.Sqrt(np.x * np.x + np.z * np.z);
					if (r > Hitboxes.BoundsRadius) {
						float k = Hitboxes.BoundsRadius / r;
						np.x *= k; np.z *= k;
					}
					pos = np;
				}

				// ---- Fire ----
				bool pulse = fireHold != null && fireHold.ConsumePulse();
				bool held = fireHold != null && fireHold.Held;
				if (Input.GetKeyDown(KeyCode.Space)) pulse = true;
				if (Input.GetKey(KeyCode.Space)) held = true;
				if (spec != null) {
					if (spec.IsAutomatic) { if (held) TryShoot(); }
					else if (pulse) TryShoot();
				}
			}
			else {
				if (fireHold != null) fireHold.ConsumePulse();
			}

			UpdateTracking(dt, alive && posInit);
			UpdateGps(dt, canPlay);

			// ---- Pose upload (also while standing still / paused so the host keeps us fresh) ----
			if (alive && posInit) {
				poseTimer -= dt;
				if (poseTimer <= 0f) {
					poseTimer = 1f / (PhantomSettings.LowEnd ? PoseHzLowEnd : PoseHzNormal);
					lan.SendPose(pos, yaw, pitch);
				}
			}

			TickArena(dt);
			RefreshHud(dt, now);
		}

		private void RefreshHud(float dt, float now) {
			LanPlayer self = lan.Self;
			bool alive = IsAlive;
			float hp = self != null ? self.Health : 0f;
			float armor = self != null ? self.Armor : 0f;

			// Vitals.
			hpText.text = Mathf.CeilToInt(Mathf.Max(0f, hp)).ToString();
			PhantomUI.SetBar(hpFill, hp / 100f);
			if (hpFill != null) hpFill.color = hp <= 25f ? PhantomTheme.Danger : (hp <= 50f ? PhantomTheme.Yellow : PhantomTheme.AccentSoft);
			armorText.text = "GIÁP " + Mathf.CeilToInt(Mathf.Max(0f, armor));
			PhantomUI.SetBar(armorFill, Mathf.Clamp01(armor / 100f));
			statsText.text = (self != null ? self.Kills : 0) + " HẠ · " + (self != null ? self.Deaths : 0) + " CHẾT";

			// Clock + top bar.
			int secs = Mathf.CeilToInt(Mathf.Max(0f, timeLeft));
			timerText.text = (secs / 60).ToString("00") + ":" + (secs % 60).ToString("00");
			timerText.color = (timeLeft <= 15f && lan.Phase == "playing") ? PhantomTheme.Danger : PhantomTheme.Text;
			modeText.text = lan.Mode == "tdm" ? "ĐẤU ĐỘI" : (lan.Mode == "ctf" ? "CƯỚP CỜ" : (lan.Mode == "infection" ? "NHIỄM" : (lan.Mode == "gungame" ? "SÚNG TIẾN" : "TỰ DO")));
			modeText.color = lan.Mode == "infection" ? PhantomTheme.Danger : (lan.Mode == "ctf" ? PhantomTheme.Yellow : (lan.Mode == "gungame" ? PhantomTheme.AccentSoft : PhantomTheme.Cyan));
			if (lan.Mode == "ctf") {
				modeText2.text = "ĐIỂM " + lan.CtfScores[0] + " - " + lan.CtfScores[1] + " · MỤC TIÊU " + lan.CaptureLimit;
				modeText2.color = PhantomTheme.Yellow;
			}
			else if (lan.Mode == "infection") {
				bool infectedSelf = self != null && self.Team == 1;
				int survivors = 0;
				foreach (var op in lan.Players) if (op.Team == 0) survivors++;
				modeText2.text = (infectedSelf ? "BẠN LÀ NHIỄM · LÂY LAN" : "SINH TỒN · CÒN " + survivors + " NGƯỜI");
				modeText2.color = infectedSelf ? PhantomTheme.Danger : PhantomTheme.Green;
			}
			else if (lan.Mode == "gungame") {
				int gi = System.Array.IndexOf(ServerConfig.GunGameLadder, curWeapon);
				modeText2.text = gi >= 0
					? "KHẨU " + (gi + 1) + " / " + ServerConfig.GunGameLadder.Length + "  ·  " + (spec != null ? spec.Name.ToUpperInvariant() : curWeapon.ToUpperInvariant())
					: "HẠ ĐỊCH ĐỂ ĐỔI SÚNG";
				modeText2.color = PhantomTheme.AccentSoft;
			}
			else {
				modeText2.text = "GIỚI HẠN " + lan.KillLimit + " · " + lan.PlayerCount + " NGƯỜI";
				modeText2.color = PhantomTheme.Dim;
			}
			scoreText.text = lan.Mode == "ctf"
				? ("CỜ " + lan.CtfScores[0] + " - " + lan.CtfScores[1])
				: (lan.Mode == "infection" ? (self != null && self.Team == 1 ? "PHE NHIỄM" : "PHE SỐNG SÓT") : ("ĐIỂM " + (self != null ? self.Score : 0)));
			kdText.text = (self != null ? self.Kills : 0) + " HẠ · " + (self != null ? self.Deaths : 0) + " CHẾT";
			pingText.text = "PING " + lan.RttMs + "ms · " + lan.SnapshotHz + " Hz" + (PhantomSettings.LowEnd ? " · NHẸ" : "") + " · " + lan.RoomCode;

			// Screen muzzle flash.
			if (fireFlash != null) {
				float ft = 1f - (now - fireFlashAt) / 0.085f;
				fireFlash.color = new Color(1f, 0.84f, 0.48f, ft > 0f ? Mathf.Clamp01(ft) * 0.22f : 0f);
			}

			// Flashbang screen blinding effect + gadget cooldown labels.
			if (flashImg != null && gadgets != null) {
				float fa = gadgets.FlashAlpha;
				flashImg.color = new Color(1f, 1f, 1f, fa);
			}
			if (fragBtn != null && gadgets != null) {
				float cd = gadgets.CooldownRemaining(GadgetKind.Frag);
				fragBtn.interactable = alive && cd <= 0f;
				PhantomUI.SetButtonLabel(fragBtn, cd > 0f ? "LỰU " + Mathf.CeilToInt(cd) + "s" : "LỰU ĐẠN");
			}
			if (flashBtn != null && gadgets != null) {
				float cd = gadgets.CooldownRemaining(GadgetKind.Flash);
				flashBtn.interactable = alive && cd <= 0f;
				PhantomUI.SetButtonLabel(flashBtn, cd > 0f ? "FL " + Mathf.CeilToInt(cd) + "s" : "FLASH");
			}
			if (smokeBtn != null && gadgets != null) {
				float cd = gadgets.CooldownRemaining(GadgetKind.Smoke);
				smokeBtn.interactable = alive && cd <= 0f;
				PhantomUI.SetButtonLabel(smokeBtn, cd > 0f ? "KH " + Mathf.CeilToInt(cd) + "s" : "KHÓI");
			}

			// Manual supply pickup button.
			bool showPickup = alive && !overlayBlocksPlay && !string.IsNullOrEmpty(nearestBoxId) && nearestBoxDist <= LanServerCore.PickupButtonRadius;
			if (pickupBtn != null) {
				if (pickupBtn.gameObject.activeSelf != showPickup) pickupBtn.gameObject.SetActive(showPickup);
				if (showPickup) {
					string lbl = "NHẶT ĐẠN";
					if (nearestBoxKind == "shield") lbl = "NHẶT KHIÊN";
					else if (nearestBoxKind == "medkit") lbl = "NHẶT MÁU";
					else if (nearestBoxKind == "uav") lbl = "KÍCH HOẠT UAV";
					PhantomUI.SetButtonLabel(pickupBtn, lbl + " (" + nearestBoxDist.ToString("0.0") + "m)");
				}
			}

			// Real-world supply crate direction arrow + BLE RSSI proximity readout.
			if (bleCompassText != null) {
				Vector3 bp;
				if (!string.IsNullOrEmpty(nearestBoxId) && lan.AmmoBoxes.TryGetValue(nearestBoxId, out bp)) {
					Vector3 rel = bp - pos;
					float bear = Mathf.DeltaAngle(yaw, Mathf.Atan2(rel.x, rel.z) * Mathf.Rad2Deg);
					string arrow = Mathf.Abs(bear) < 30f ? "▲" : (Mathf.Abs(bear) > 150f ? "▼" : (bear > 0f ? "▶" : "◀"));
					string kName = nearestBoxKind == "shield" ? "KHIÊN" : (nearestBoxKind == "medkit" ? "MÁU" : (nearestBoxKind == "uav" ? "UAV" : "ĐẠN"));
					bleCompassText.text = arrow + " " + kName + " " + nearestBoxDist.ToString("0.0") + "m  ·  " + PhantomBle.StatusText + " (" + PhantomBle.BestRssi + " dBm)";
				} else {
					bleCompassText.text = PhantomBle.StatusText + "  ·  BƯỚC: " + stepCount;
				}
			}

			// UAV status ping text.
			if (uavText != null) {
				float uavLeft = lan.UavEndTime - now;
				if (uavLeft > 0f) {
					var ub = new System.Text.StringBuilder();
					ub.Append("<color=#C678FF>UAV " + Mathf.CeilToInt(uavLeft) + "s</color>");
					foreach (var op in lan.Players) {
						if (op.Id == lan.SelfId || !op.Alive) continue;
						Vector3 rel = op.Pos - pos;
						float dist = Mathf.Sqrt(rel.x * rel.x + rel.z * rel.z);
						float bear = Mathf.DeltaAngle(yaw, Mathf.Atan2(rel.x, rel.z) * Mathf.Rad2Deg);
						string dirTxt = Mathf.Abs(bear) < 35f ? "TRƯỚC" : (Mathf.Abs(bear) > 145f ? "SAU" : (bear > 0f ? "PHẢI" : "TRÁI"));
						ub.Append("  ·  ").Append(op.Name).Append(" ").Append(dirTxt).Append(" ").Append(Mathf.RoundToInt(dist)).Append("m");
					}
					uavText.text = ub.ToString();
				}
				else uavText.text = "";
			}

			// Soft reticle target detection (non-ARCore aiming aid).
			reticleOnTarget = false;
			if (alive && camT != null && lan.PlayerCount > 1) {
				var tgts = new List<PlayerTarget>();
				foreach (var op in lan.Players) {
					if (op.Id == lan.SelfId || !op.Alive) continue;
					if ((lan.Mode == "tdm" || lan.Mode == "ctf" || lan.Mode == "infection") && !lan.FriendlyFire && self != null && op.Team == self.Team) continue;
					tgts.Add(new PlayerTarget { PlayerId = op.Id, Pos = new Vec3(op.Pos.x, op.Pos.y, op.Pos.z), YawDeg = op.Yaw, Height = op.Height });
				}
				TargetHit th;
				Vec3 rOrig = new Vec3(camT.position.x, camT.position.y, camT.position.z);
				Vec3 rDir = new Vec3(camT.forward.x, camT.forward.y, camT.forward.z);
				reticleOnTarget = Hitboxes.RaycastTargets(rOrig, rDir, tgts, 60f, lan.SelfId, out th);
			}

			// Weapon card.
			if (spec != null) {
				if (lastCardWeapon != curWeapon) {
					lastCardWeapon = curWeapon;
					weaponName.text = spec.Name.ToUpperInvariant();
					string trait = PhantomUI.CategoryLabel(spec.Category) + "  ·  " + PhantomUI.FireModeLabel(spec);
					if (spec.Pellets > 1) trait += "  ·  " + spec.Pellets + " VIÊN";
					if (spec.IsBurst) trait += "  ·  LOẠT " + spec.BurstCount;
					weaponTrait.text = trait;
					Sprite sp = PhantomTheme.WeaponSprite(spec.Id);
					if (weaponIcon != null) { weaponIcon.sprite = sp; weaponIcon.enabled = sp != null; }
				}
				float lowMark = spec.Magazine * 0.25f;
				string magCol = visMag <= 0 ? "#FF645F" : (visMag <= lowMark ? "#EAC836" : "#E7E7EA");
				ammoText.text = "<color=" + magCol + ">" + visMag + "</color> / " + visReserve;
				bool rel = reloading;
				if (reloadBar.gameObject.activeSelf != rel) reloadBar.gameObject.SetActive(rel);
				if (rel) {
					float total = reloadTotal + 0.12f;
					PhantomUI.SetBar(reloadFill, 1f - Mathf.Clamp01((reloadEnd - Time.unscaledTime) / Mathf.Max(0.01f, total)));
					reloadLabel.text = "ĐANG NẠP " + Mathf.Max(0f, reloadEnd - Time.unscaledTime).ToString("0.0") + "s";
					reloadLabel.color = PhantomTheme.Yellow;
				}
				else if (visMag <= 0) {
					reloadLabel.text = visReserve > 0 ? "HẾT ĐẠN — NẠP NGAY" : "KHÔNG CÒN ĐẠN";
					reloadLabel.color = PhantomTheme.Danger;
				}
				else if (visMag <= lowMark) {
					reloadLabel.text = "SẮP HẾT ĐẠN";
					reloadLabel.color = PhantomTheme.Yellow;
				}
				else {
					reloadLabel.text = "SẴN SÀNG";
					reloadLabel.color = PhantomTheme.Green;
				}
				reloadBtn.interactable = alive && !reloading;
			}

			// Crosshair spread + soft reticle target tint.
			float gap = 8f + (spec != null ? spec.SpreadDeg * 6f : 0f) + (movingNow ? 4f : 0f) + (reloading ? 10f : 0f);
			Color retCol = reticleOnTarget ? PhantomTheme.Danger : (AimAssistStrength > 0.28f ? PhantomTheme.Yellow : new Color(1f, 1f, 1f, 0.9f));
			if (crossLines[0] != null) {
				crossLines[0].rectTransform.anchoredPosition = new Vector2(0f, gap);
				crossLines[1].rectTransform.anchoredPosition = new Vector2(0f, -gap);
				crossLines[2].rectTransform.anchoredPosition = new Vector2(-gap, 0f);
				crossLines[3].rectTransform.anchoredPosition = new Vector2(gap, 0f);
				for (int i = 0; i < 4; i++) if (crossLines[i] != null) crossLines[i].color = retCol;
			}
			if (crossRoot != null) crossRoot.gameObject.SetActive(alive || !overlayBlocksPlay);

			// Loadout button enabled only while waiting to respawn.
			string wantLoadout = (!alive && lan.Phase == "playing") ? "on" : "off";
			if (wantLoadout != lastLoadoutState) {
				lastLoadoutState = wantLoadout;
				PhantomUI.SetButtonEnabled(loadoutBtn, wantLoadout == "on");
			}
			PhantomUI.SetButtonEnabled(reloadBtn, alive && !reloading);

			// Hitmarker fade.
			if (hitGroup != null) {
				float t = 1f - (now - hitAt) / 0.30f;
				hitGroup.alpha = t > 0f ? Mathf.Clamp01(t * 1.7f) : 0f;
			}

			// Damage vignette: hit flash + low health warning.
			float dmgA = 0f;
			float dtHit = (now - dmgAt) / 0.45f;
			if (dtHit < 1f) dmgA = (1f - dtHit) * 0.38f;
			if (alive && hp < 35f) dmgA = Mathf.Max(dmgA, 0.12f + 0.06f * Mathf.Sin(now * 6f));
			if (!alive && lan.Phase == "playing") dmgA = Mathf.Max(dmgA, 0.26f);
			dmgFlash.color = new Color(0.85f, 0.08f, 0.06f, Mathf.Clamp01(dmgA));

			// Death panel.
			bool showDeath = !alive && lan.Phase == "playing" && self != null && !overlayBlocksPlay;
			if (deathPanel.gameObject.activeSelf != showDeath) deathPanel.gameObject.SetActive(showDeath);
			if (showDeath) {
				string by = string.IsNullOrEmpty(deathKillerText) ? "BỊ HẠ GỤC" : ("BỊ HẠ BỞI  " + (string.IsNullOrEmpty(deathKillerName) ? deathKillerText : deathKillerName).ToUpperInvariant());
				var detail = new System.Text.StringBuilder();
				if (!string.IsNullOrEmpty(deathWeaponName)) detail.Append(deathWeaponName.ToUpperInvariant());
				if (deathHeadshot) { if (detail.Length > 0) detail.Append("  ·  "); detail.Append("BẮN ĐẦU"); }
				if (deathDistance >= 0f) { if (detail.Length > 0) detail.Append("  ·  "); detail.Append("KHOẢNG CÁCH ").Append(deathDistance.ToString("0.0")).Append("m"); }
				string detailLine = detail.Length > 0 ? "\n<color=#EAC836>" + detail + "</color>" : "";
				deathText.text = by + detailLine + "\n<color=#FF645F>HỒI SINH SAU " + Mathf.Max(0f, self.RespawnIn).ToString("0.0") + "s</color>";
			}

			// Banner / toast lifetimes.
			if (bannerUntil > 0f && now >= bannerUntil) { bannerUntil = 0f; banner.text = ""; bannerSub.text = ""; }
			if (toastUntil > 0f && now >= toastUntil) { toastUntil = 0f; toast.text = ""; }

			UpdateRadar(now);

			// Kill feed + standings (refreshed at 4 Hz or when dirty).
			if (feedDirty || now >= boardAt) {
				feedDirty = false;
				boardAt = now + 0.25f;
				RefreshFeedAndBoard(now);
			}
		}

		private void RefreshFeedAndBoard(float now) {
			bool expired = false;
			for (int i = feed.Count - 1; i >= 0; i--) {
				if (feed[i].until > 0f && now >= feed[i].until) { feed.RemoveAt(i); expired = true; }
			}
			if (expired || feedDirty) {
				for (int i = feed.Count - 1; i >= 1; i--) feed[i].until = 0f;
				var feedSb = new System.Text.StringBuilder();
				for (int i = 0; i < feed.Count; i++) { if (i > 0) feedSb.Append('\n'); feedSb.Append(feed[i].line); }
				feedText.text = feedSb.ToString();
				feedDirty = false;
			}
			if (lan == null) return;
			List<LanPlayer> list = lan.Players;
			list.Sort(delegate(LanPlayer a, LanPlayer b) {
				int c = b.Kills.CompareTo(a.Kills);
				return c != 0 ? c : b.Score.CompareTo(a.Score);
			});
			var standingsSb = new System.Text.StringBuilder();
			standingsSb.Append("<color=#38E0F8>BẢNG XẾP HẠNG</color>  H/C   ĐIỂM\n");
			for (int i = 0; i < list.Count && i < 8; i++) {
				LanPlayer p = list[i];
				string nm = p.Id == lan.SelfId ? "<color=#EAC836>" + Fit(p.Name, 12) + "</color>" : Fit(p.Name, 12);
				standingsSb.Append(nm).Append(' ').Append(p.Kills.ToString().PadLeft(2)).Append('/').Append(p.Deaths.ToString().PadLeft(2)).Append("  ").Append(p.Score.ToString().PadLeft(4)).Append('\n');
			}
			boardText.text = standingsSb.ToString();
		}

		private Image RadarDot(int index) {
			while (radarDots.Count <= index) {
				var img = PhantomUI.Img(radarRoot, "Dot" + radarDots.Count, PhantomTheme.Circle, Color.white);
				PhantomUI.Center(img.rectTransform, 0f, 0f, 10f, 10f);
				img.raycastTarget = false;
				radarDots.Add(img);
			}
			return radarDots[index];
		}

		private void PlaceRadarContact(int index, float relX, float relZ, Color color, float size) {
			const float range = 16f;
			const float radius = 72f;
			float yr = yaw * Mathf.Deg2Rad;
			float right = relX * Mathf.Cos(yr) - relZ * Mathf.Sin(yr);
			float fwd = relX * Mathf.Sin(yr) + relZ * Mathf.Cos(yr);
			float px = right / range * radius;
			float py = fwd / range * radius;
			float len = Mathf.Sqrt(px * px + py * py);
			if (len > radius) { px *= radius / len; py *= radius / len; }
			Image dot = RadarDot(index);
			dot.gameObject.SetActive(true);
			dot.color = color;
			dot.rectTransform.sizeDelta = new Vector2(size, size);
			dot.rectTransform.anchoredPosition = new Vector2(px, py);
		}

		private void UpdateRadar(float now) {
			if (radarRoot == null || lan == null) return;
			int used = 0;
			LanPlayer self = lan.Self;
			bool uav = lan.UavEndTime > now;
			bool reveal = uav || (now - lastEnemyRevealAt < 2.2f);
			bool teamMode = lan.Mode == "tdm" || lan.Mode == "ctf" || lan.Mode == "infection";
			List<LanPlayer> list = lan.Players;
			for (int i = 0; i < list.Count; i++) {
				LanPlayer p = list[i];
				if (p.Id == lan.SelfId || !p.Alive) continue;
				bool friendly = teamMode && self != null && p.Team == self.Team;
				if (!friendly && !reveal && lan.Mode != "infection") continue;
				float rx = p.Pos.x - pos.x, rz = p.Pos.z - pos.z;
				Color c = friendly ? PhantomTheme.Green : PhantomTheme.Danger;
				PlaceRadarContact(used++, rx, rz, c, friendly ? 9f : 11f);
			}
			foreach (var kv in lan.AmmoBoxes) {
				if (used >= 20) break;
				string kind;
				if (!lan.AmmoBoxKinds.TryGetValue(kv.Key, out kind)) kind = "ammo";
				Color c = kind == "shield" ? PhantomTheme.Cyan : (kind == "medkit" ? PhantomTheme.Green : (kind == "uav" ? PhantomTheme.Purple : PhantomTheme.Yellow));
				PlaceRadarContact(used++, kv.Value.x - pos.x, kv.Value.z - pos.z, c, 8f);
			}
			for (int i = used; i < radarDots.Count; i++) radarDots[i].gameObject.SetActive(false);
			if (radarSweep != null) radarSweep.localEulerAngles = new Vector3(0f, 0f, -now * 110f);
			if (radarLabel != null) {
				radarLabel.text = uav ? "UAV QUÉT" : "RA-ĐA";
				radarLabel.color = uav ? PhantomTheme.Purple : PhantomTheme.Dim;
			}
		}

		private static string Fit(string s, int width) {
			if (s == null) s = "";
			if (s.Length > width) return s.Substring(0, width);
			return s.PadRight(width);
		}

		// ==================================================================
		// Small feedback helpers
		// ==================================================================
		private void ShowBanner(string main, string small) {
			bannerMain = main; bannerSmall = small ?? "";
			if (banner != null) { banner.text = bannerMain; bannerSub.text = bannerSmall; }
			bannerUntil = Time.unscaledTime + 2.6f;
		}

		private void ShowToast(string text) {
			if (toast == null) return;
			toast.text = text ?? "";
			toastUntil = Time.unscaledTime + 2.4f;
		}

		private void FlashHitmarker(bool killed, bool headshot) {
			hitAt = Time.unscaledTime;
			hitColor = killed ? PhantomTheme.Danger : (headshot ? PhantomTheme.Yellow : Color.white);
			if (hitRoot != null) {
				for (int i = 0; i < hitRoot.childCount; i++) {
					var img = hitRoot.GetChild(i).GetComponent<Image>();
					if (img != null) img.color = hitColor;
				}
			}
		}

		private void FlashDamage() { dmgAt = Time.unscaledTime; }

		/// <summary>Local killstreak + multi-kill medals + milestone bonuses (called from PLAYER_ELIMINATED).</summary>
		private void OnOwnKill(bool headshot) {
			float now = Time.unscaledTime;
			if (now - lastKillAt <= 4f) multiKillCount++; else multiKillCount = 1;
			lastKillAt = now;
			killstreak++;
			ProgressionStore.RecordKillstreak(killstreak);
			string medal = "";
			if (multiKillCount == 2) medal += "  ·  DOUBLE KILL";
			else if (multiKillCount == 3) medal += "  ·  TRIPLE KILL";
			else if (multiKillCount >= 4) medal += "  ·  MULTI KILL ×" + multiKillCount;
			if (headshot) medal += "  ·  BẮN ĐẦU";
			int bonusXp = 0, bonusCoins = 0;
			string milestone = "";
			if (killstreak == 3 && lastStreakReward < 3) { bonusXp = 15; bonusCoins = 15; milestone = "CHUỖI 3 HẠ · TIẾP TẾ"; lastStreakReward = 3; }
			else if (killstreak == 5 && lastStreakReward < 5) { bonusXp = 30; bonusCoins = 30; milestone = "CHUỖI 5 HẠ · SĂN MỒI"; lastStreakReward = 5; }
			else if (killstreak == 8 && lastStreakReward < 8) { bonusXp = 50; bonusCoins = 50; milestone = "CHUỖI 8 HẠ · HỦY DIỆT"; lastStreakReward = 8; }
			else if (killstreak == 12 && lastStreakReward < 12) { bonusXp = 80; bonusCoins = 80; milestone = "CHUỖI 12 HẠ · BẤT KHẢ CHẠM"; lastStreakReward = 12; }
			else if (killstreak == 16 && lastStreakReward < 16) { bonusXp = 120; bonusCoins = 120; milestone = "CHUỖI 16 HẠ · PHANTOM TỐI THƯỢNG"; lastStreakReward = 16; }
			if (bonusXp > 0 || bonusCoins > 0) {
				ProgressionStore.GrantBonus(bonusXp, bonusCoins);
				ShowBanner(milestone, "+" + bonusXp + " XP  ·  +" + bonusCoins + " XU");
				PhantomAudio.PlayAux("kill_confirm", 0.9f, 1.15f);
			}
			else if (medal.Length > 0) {
				ShowToast(medal.TrimStart(' ', '·', ' '));
			}
			if (streakText != null) {
				streakText.text = killstreak >= 2 ? ("CHUỖI HẠ ×" + killstreak + "   ·   KỶ LỤC " + Mathf.Max(ProgressionStore.BestKillstreak, killstreak) + medal) : "";
				streakText.color = killstreak >= 8 ? PhantomTheme.Danger : (killstreak >= 5 ? PhantomTheme.Cyan : PhantomTheme.Yellow);
			}
		}

		private void BreakKillstreak() {
			killstreak = 0; multiKillCount = 0; lastStreakReward = 0; lastKillAt = -10f;
			if (streakText != null) streakText.text = "";
		}

		private void PushFeed(string killer, string victim, bool headshot, bool selfKill) {
			string line = killer + "  ⟶  " + victim + (headshot ? "  [ĐẦU]" : "");
			string colored = selfKill ? "<color=#EAC836>▸ " + line + "</color>" : line;
			feed.Insert(0, new FeedEntry { line = colored, until = Time.unscaledTime + 7f });
			while (feed.Count > 5) feed.RemoveAt(feed.Count - 1);
			feedDirty = true;
		}
	}
}
