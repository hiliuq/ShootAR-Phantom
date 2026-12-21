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
		private DragPad lookPad;
		private VirtualStick stick;
		private HoldButton fireHold;
		private Button pauseBtn, reloadBtn, loadoutBtn;
		private Image dmgFlash, hpFill, armorFill, reloadFill, weaponIcon;
		private Image[] crossLines = new Image[4];
		private RectTransform crossRoot, hitRoot, reloadBar, deathPanel;
		private CanvasGroup hitGroup;
		private Text hpText, armorText, statsText, timerText, modeText, modeText2, scoreText, kdText, pingText;
		private Text feedText, boardText, banner, bannerSub, toast, deathText, weaponName, weaponTrait, ammoText, reloadLabel;
		private string lastCardWeapon = "";
		private string lastLoadoutState = "";

		// ---- Screen state ----
		private bool pauseOpen, pickerOpen, resultOpen;
		private bool movingNow;
		private string deathKillerText = "";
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

			// Drag-anywhere surface for aiming (behind every other widget).
			var lookImg = PhantomUI.StretchImg(hud, "LookPad", PhantomTheme.Solid, new Color(0f, 0f, 0f, 0.001f), true);
			lookPad = lookImg.gameObject.AddComponent<DragPad>();

			// Red damage vignette (never blocks input).
			dmgFlash = PhantomUI.StretchImg(hud, "DamageFlash", PhantomTheme.Solid, new Color(0.85f, 0.08f, 0.06f, 0f));
			dmgFlash.raycastTarget = false;

			// ---- Vitals (top-left) ----
			var vit = PhantomUI.Panel(hud, "Vitals", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.86f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(vit, 0f, 1f, 28f, -22f, 430f, 168f);
			var vt = PhantomUI.Label(vit, "T", "GHOST INTEGRITY", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(vt.rectTransform, 0f, 1f, 22f, -12f, 280f, 24f);
			hpText = PhantomUI.Label(vit, "HP", "100", 36, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperRight);
			PhantomUI.Place(hpText.rectTransform, 1f, 1f, -22f, -6f, 160f, 42f);
			Image hpImg;
			var hpBar = PhantomUI.Bar(vit, "HpBar", PhantomTheme.AccentSoft, out hpImg);
			PhantomUI.Place(hpBar, 0f, 1f, 22f, -50f, 386f, 28f);
			hpFill = hpImg;
			Image arImg;
			var arBar = PhantomUI.Bar(vit, "ArBar", PhantomTheme.Yellow, out arImg);
			PhantomUI.Place(arBar, 0f, 1f, 22f, -84f, 386f, 20f);
			armorFill = arImg;
			armorText = PhantomUI.Label(vit, "Armor", "ARMOR 50", 17, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(armorText.rectTransform, 0f, 1f, 22f, -110f, 200f, 24f);
			statsText = PhantomUI.Label(vit, "Stats", "0 K  ·  0 D", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(statsText.rectTransform, 1f, 1f, -22f, -110f, 200f, 24f);

			// ---- Centre top: clock + mode ----
			var top = PhantomUI.Panel(hud, "TopCenter", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.86f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(top, 0.5f, 1f, 0f, -18f, 660f, 104f);
			modeText = PhantomUI.Label(top, "Mode", "FREE FOR ALL", 18, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(modeText.rectTransform, 0f, 0.5f, 20f, 14f, 200f, 26f);
			modeText2 = PhantomUI.Label(top, "Mode2", "KILL LIMIT 15", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(modeText2.rectTransform, 0f, 0.5f, 20f, -14f, 200f, 24f);
			timerText = PhantomUI.Label(top, "Timer", "05:00", 48, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(timerText.rectTransform, 0.5f, 0.5f, 0f, 0f, 200f, 66f);
			scoreText = PhantomUI.Label(top, "Score", "SCORE 0", 19, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(scoreText.rectTransform, 1f, 0.5f, -20f, 14f, 210f, 26f);
			kdText = PhantomUI.Label(top, "KD", "0 K  ·  0 D", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(kdText.rectTransform, 1f, 0.5f, -20f, -14f, 210f, 24f);

			// ---- Pause + kill feed + standings (right / left) ----
			pauseBtn = PhantomUI.Button(hud, "PauseBtn", "II  PAUSE", ButtonKind.Secondary, delegate { TogglePause(true); }, 22);
			PhantomUI.Place((RectTransform)pauseBtn.transform, 1f, 1f, -28f, -22f, 176f, 64f);
			feedText = PhantomUI.Label(hud, "KillFeed", "", 21, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperRight, true);
			PhantomUI.Place(feedText.rectTransform, 1f, 1f, -28f, -100f, 560f, 150f);

			var board = PhantomUI.Panel(hud, "Board", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.72f), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(board, 0f, 1f, 28f, -202f, 430f, 226f);
			boardText = PhantomUI.Label(board, "B", "", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(boardText.rectTransform, 14f, 12f, 10f, 8f);
			pingText = PhantomUI.Label(hud, "Ping", "", 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(pingText.rectTransform, 0f, 1f, 32f, -436f, 420f, 22f);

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

			// ---- Virtual stick (bottom-left) ----
			var stickBase = PhantomUI.Panel(hud, "Stick", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.48f), PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.45f), true, 2f);
			PhantomUI.Place(stickBase, 0f, 0f, 36f, 36f, 260f, 260f);
			var ring = PhantomUI.Img(stickBase, "Ring", PhantomTheme.Circle, new Color(1f, 1f, 1f, 0.05f));
			PhantomUI.Center(ring.rectTransform, 0f, 0f, 190f, 190f);
			var knob = PhantomUI.Img(stickBase, "Knob", PhantomTheme.Circle, PhantomTheme.WithAlpha(PhantomTheme.Text, 0.55f));
			PhantomUI.Center(knob.rectTransform, 0f, 0f, 104f, 104f);
			stick = stickBase.gameObject.AddComponent<VirtualStick>();
			stick.knob = knob.rectTransform;
			stick.radius = 92f;

			var hint = PhantomUI.Label(hud, "Hint", "DRAG RIGHT TO AIM  ·  STICK TO MOVE  ·  HOLD FIRE FOR AUTO", 17, PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.9f), PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(hint.rectTransform, 0f, 0f, 314f, 42f, 620f, 26f);

			// ---- Fire / reload / loadout (bottom-right) ----
			var fire = PhantomUI.Panel(hud, "FireBtn", PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.93f), PhantomTheme.AccentSoft, false, 3f);
			PhantomUI.Place(fire, 1f, 0f, -28f, 24f, 188f, 188f);
			var fireT = PhantomUI.Label(fire, "T", "FIRE", 42, Color.white, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(fireT.rectTransform, 6f, 6f, 0f, 24f);
			var fireS = PhantomUI.Label(fire, "S", "HOLD FOR AUTO", 14, PhantomTheme.WithAlpha(Color.white, 0.78f), PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Stretch(fireS.rectTransform, 6f, 6f, 0f, 20f);
			fireHold = fire.gameObject.AddComponent<HoldButton>();
			fireHold.OnDown = delegate { PhantomAudio.PlayAux("ui_press", 0.35f); };

			reloadBtn = PhantomUI.Button(hud, "ReloadBtn", "RELOAD", ButtonKind.Secondary, delegate { StartReload(); }, 24);
			PhantomUI.Place((RectTransform)reloadBtn.transform, 1f, 0f, -226f, 24f, 152f, 82f);
			loadoutBtn = PhantomUI.Button(hud, "LoadoutBtn", "LOADOUT", ButtonKind.Cyan, delegate { OpenPicker(); }, 21);
			PhantomUI.Place((RectTransform)loadoutBtn.transform, 1f, 0f, -226f, 116f, 152f, 70f);

			// ---- Weapon card ----
			var card = PhantomUI.Panel(hud, "WeaponCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.9f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1f, 0f, -28f, 224f, 520f, 162f);
			weaponIcon = PhantomUI.Img(card, "Icon", null, Color.white);
			PhantomUI.Place(weaponIcon.rectTransform, 0f, 0.5f, 14f, 4f, 116f, 116f);
			weaponIcon.preserveAspect = true;
			weaponName = PhantomUI.Label(card, "Name", "", 27, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(weaponName.rectTransform, 0f, 0.5f, 140f, 26f, 240f, 36f);
			weaponTrait = PhantomUI.Label(card, "Trait", "", 16, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(weaponTrait.rectTransform, 0f, 0.5f, 140f, -10f, 250f, 24f);
			ammoText = PhantomUI.Label(card, "Ammo", "0 / 0", 38, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerRight);
			PhantomUI.Place(ammoText.rectTransform, 1f, 0.5f, -18f, 22f, 200f, 50f);
			reloadLabel = PhantomUI.Label(card, "ReloadLabel", "ARMED", 16, PhantomTheme.Green, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(reloadLabel.rectTransform, 1f, 0.5f, -18f, -24f, 200f, 24f);
			Image rf;
			reloadBar = PhantomUI.Bar(card, "ReloadBar", PhantomTheme.Yellow, out rf);
			PhantomUI.Place(reloadBar, 1f, 0f, -18f, 12f, 180f, 14f);
			reloadFill = rf;
			reloadBar.gameObject.SetActive(false);

			// ---- Death panel ----
			deathPanel = PhantomUI.Panel(hud, "DeathPanel", PhantomTheme.WithAlpha(PhantomTheme.Hex("1B0C0D"), 0.92f), PhantomTheme.Danger, false, 2f);
			PhantomUI.Center(deathPanel, 0f, 40f, 760f, 200f);
			var dt = PhantomUI.Label(deathPanel, "T", "ELIMINATED", 56, PhantomTheme.Danger, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(dt.rectTransform, 0.5f, 1f, 0f, -14f, 720f, 68f);
			deathText = PhantomUI.Label(deathPanel, "D", "", 23, PhantomTheme.Text, PhantomTheme.Body, TextAnchor.MiddleCenter, true);
			PhantomUI.Place(deathText.rectTransform, 0.5f, 0.5f, 0f, -28f, 710f, 84f);
			var dh = PhantomUI.Label(deathPanel, "H", "LOADOUT CAN BE CHANGED WHILE WAITING", 16, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(dh.rectTransform, 0.5f, 0f, 0f, 12f, 700f, 22f);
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
				string note = !string.IsNullOrEmpty(lan.StatusLine) ? lan.StatusLine : "Disconnected from the host.";
				PhantomMainMenu.PendingNotice = note;
				SceneManager.LoadScene(0);
				return;
			}
			if (lan.Phase == "error" && lan.Role != "client") {
				leaving = true;
				PhantomMainMenu.PendingNotice = string.IsNullOrEmpty(lan.LastError) ? "Connection lost." : lan.LastError;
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

			// ---- Look (drag anywhere) ----
			float lookDx = 0f, lookDy = 0f;
			if (lookPad != null) { Vector2 ld = lookPad.Consume(); lookDx = ld.x; lookDy = ld.y; }
			Vector2 stickV = stick != null ? stick.Value : Vector2.zero;
			float kx = 0f, ky = 0f;
			if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) kx += 1f;
			if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) kx -= 1f;
			if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) ky += 1f;
			if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) ky -= 1f;

			movingNow = false;
			if (canPlay) {
				float sens = PhantomSettings.Sensitivity;
				yaw += lookDx * DragSensitivity * sens;
				pitch += (PhantomSettings.InvertY ? -lookDy : lookDy) * DragSensitivity * sens;
				if (gyroOn && SystemInfo.supportsGyroscope) {
					if (!Input.gyro.enabled) Input.gyro.enabled = true;
					Vector3 rate = Input.gyro.rotationRateUnbiased;
					yaw += -rate.y * dt * gyroGain * sens;
					pitch += rate.x * dt * gyroGain * sens;
				}
				pitch = Mathf.Clamp(pitch, -82f, 82f);
				if (yaw > 360f) yaw -= 360f; else if (yaw < -360f) yaw += 360f;

				Vector2 mv = stickV + new Vector2(kx, ky);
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
			armorText.text = "ARMOR " + Mathf.CeilToInt(Mathf.Max(0f, armor));
			PhantomUI.SetBar(armorFill, Mathf.Clamp01(armor / 50f));
			statsText.text = (self != null ? self.Kills : 0) + " K  ·  " + (self != null ? self.Deaths : 0) + " D";

			// Clock + top bar.
			int secs = Mathf.CeilToInt(Mathf.Max(0f, timeLeft));
			timerText.text = (secs / 60).ToString("00") + ":" + (secs % 60).ToString("00");
			timerText.color = (timeLeft <= 15f && lan.Phase == "playing") ? PhantomTheme.Danger : PhantomTheme.Text;
			modeText.text = lan.Mode == "tdm" ? "TEAM DEATHMATCH" : "FREE FOR ALL";
			modeText2.text = "KILL LIMIT " + lan.KillLimit + "  ·  " + lan.PlayerCount + " GHOSTS";
			scoreText.text = "SCORE " + (self != null ? self.Score : 0);
			kdText.text = (self != null ? self.Kills : 0) + " K  ·  " + (self != null ? self.Deaths : 0) + " D";
			pingText.text = "RTT " + lan.RttMs + "ms  ·  " + lan.SnapshotHz + " Hz" + (PhantomSettings.LowEnd ? "  ·  LOW-END" : "") + "  ·  " + lan.RoomCode;

			// Weapon card.
			if (spec != null) {
				if (lastCardWeapon != curWeapon) {
					lastCardWeapon = curWeapon;
					weaponName.text = spec.Name.ToUpperInvariant();
					string trait = spec.Category.ToUpperInvariant() + "  ·  " + PhantomUI.FireModeLabel(spec);
					if (spec.Pellets > 1) trait += "  ·  " + spec.Pellets + " PELLETS";
					if (spec.IsBurst) trait += "  ·  " + spec.BurstCount + "-ROUND";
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
					reloadLabel.text = "RELOADING " + Mathf.Max(0f, reloadEnd - Time.unscaledTime).ToString("0.0") + "s";
					reloadLabel.color = PhantomTheme.Yellow;
				}
				else if (visMag <= 0) {
					reloadLabel.text = visReserve > 0 ? "EMPTY — RELOAD" : "NO AMMO";
					reloadLabel.color = PhantomTheme.Danger;
				}
				else if (visMag <= lowMark) {
					reloadLabel.text = "LOW AMMO";
					reloadLabel.color = PhantomTheme.Yellow;
				}
				else {
					reloadLabel.text = "ARMED";
					reloadLabel.color = PhantomTheme.Green;
				}
				reloadBtn.interactable = alive && !reloading;
			}

			// Crosshair spread.
			float gap = 8f + (spec != null ? spec.SpreadDeg * 6f : 0f) + (movingNow ? 4f : 0f) + (reloading ? 10f : 0f);
			if (crossLines[0] != null) {
				crossLines[0].rectTransform.anchoredPosition = new Vector2(0f, gap);
				crossLines[1].rectTransform.anchoredPosition = new Vector2(0f, -gap);
				crossLines[2].rectTransform.anchoredPosition = new Vector2(-gap, 0f);
				crossLines[3].rectTransform.anchoredPosition = new Vector2(gap, 0f);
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
				string by = string.IsNullOrEmpty(deathKillerText) ? "KILLED IN ACTION" : ("KILLED BY  " + deathKillerText.ToUpperInvariant());
				deathText.text = by + "\n<color=#FF645F>RESPAWNING IN " + Mathf.Max(0f, self.RespawnIn).ToString("0.0") + "s</color>";
			}

			// Banner / toast lifetimes.
			if (bannerUntil > 0f && now >= bannerUntil) { bannerUntil = 0f; banner.text = ""; bannerSub.text = ""; }
			if (toastUntil > 0f && now >= toastUntil) { toastUntil = 0f; toast.text = ""; }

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
			standingsSb.Append("<color=#38E0F8>STANDINGS</color>  K / D   PTS\n");
			for (int i = 0; i < list.Count && i < 8; i++) {
				LanPlayer p = list[i];
				string nm = p.Id == lan.SelfId ? "<color=#EAC836>" + Fit(p.Name, 12) + "</color>" : Fit(p.Name, 12);
				standingsSb.Append(nm).Append(' ').Append(p.Kills.ToString().PadLeft(2)).Append('/').Append(p.Deaths.ToString().PadLeft(2)).Append("  ").Append(p.Score.ToString().PadLeft(4)).Append('\n');
			}
			boardText.text = standingsSb.ToString();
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

		private void PushFeed(string killer, string victim, bool headshot, bool selfKill) {
			string line = killer + "  ⟶  " + victim + (headshot ? "  [HS]" : "");
			string colored = selfKill ? "<color=#EAC836>▸ " + line + "</color>" : line;
			feed.Insert(0, new FeedEntry { line = colored, until = Time.unscaledTime + 7f });
			while (feed.Count > 5) feed.RemoveAt(feed.Count - 1);
			feedDirty = true;
		}
	}
}
