using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Phantom HUD and controls for the single-player wave survival mode (PvE).
	/// Keeps the original Player / GameState / camera pass-through objects, disables the legacy
	/// spawner loop and drives <see cref="SoloDirector"/> waves with the Phantom WeaponController.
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
		private SoloDirector solo;
		private GadgetSystem gadgets;
		private Button soloFlashBtn;
		private Image soloFlashImg;
		private readonly List<GameObject> flashPickups = new List<GameObject>();
		private float nextFlashPickupAt;
		private Transform soloWorld;

		private HoldButton fireHold;
		private Text healthText, ammoText, weaponName, weaponClass, scoreText, roundText, reloadLabel, banner, hint, fpsText, weaponTrait;
		private Text statusText, bossLabel, comboText, coinText;
		private Image healthFill, reloadFill, weaponIcon, hitFlash, bossFill;
		private RectTransform reloadBarRoot, reloadBtnRoot, bossRoot;
		private float bannerUntil;
		private int lastLevel = -1;
		private string lastWeaponShown = "";
		private int lastUpgradeShown = -1;
		private bool resultShowing, overlayOpen, pauseOpen, pickerOpen;
		private bool resultWasWin;
		private bool oldPausedState;
		private bool victoryReached, defeatReached, endRecorded;
		private float hitFlashAt = -10f;
		private float damageAccum;
		private int killCombo;
		private float lastKillAt = -10f;
		private string comboMsg = "";
		private float comboUntil;
		private float coinPopAt = -10f;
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
			ApplyQuality();
		}

		private IEnumerator Start() {
			// Wait one frame so the legacy GameManager.Start() finishes setting up the AR camera
			// background, then neutralize its spawners/round loop and boot the Phantom PvE director.
			yield return null;
			DisableLegacyLoop();
			BootSolo();
		}

		private void DisableLegacyLoop() {
			Spawner[] spawners = FindObjectsOfType<Spawner>();
			if (spawners != null) {
				foreach (var sp in spawners) {
					if (sp == null) continue;
					try { sp.StopSpawning(); } catch (Exception) { }
					sp.enabled = false;
				}
			}
			Spawnable[] spawned = FindObjectsOfType<Spawnable>();
			if (spawned != null) {
				foreach (var s in spawned) if (s != null) Destroy(s.gameObject);
			}
			if (gm != null) gm.enabled = false;
			if (gs != null) {
				gs.Paused = false;
				gs.GameOver = false;
				gs.RoundWon = false;
			}
		}

		private void BootSolo() {
			if (defeatReached || victoryReached) return;
			var worldGo = new GameObject("SoloWorld");
			soloWorld = worldGo.transform;
			solo = gameObject.AddComponent<SoloDirector>();
			solo.OnKill = HandleSoloKill;
			solo.OnPlayerDamage = HandlePlayerDamage;
			solo.OnWaveStart = HandleWaveStart;
			solo.OnCoinsEarned = HandleCoinsEarned;
			solo.OnAllWavesCleared = HandleAllWavesCleared;
			gadgets = gameObject.AddComponent<GadgetSystem>();
			gadgets.OnFlashDetonated = delegate(Vector3 detPos) {
				if (solo != null) solo.StunDronesNear(detPos, GadgetSystem.BlindRadius, 2.5f);
			};
			Transform camT = cam != null ? cam.transform : null;
			if (weapon != null) {
				weapon.CustomHit = delegate(Vector3 dir, float dmg, string wid) {
					if (solo == null || cam == null) return false;
					bool killed;
					solo.TryHit(cam.transform.position, dir, dmg, wid, out killed);
					// Single-player shots are always resolved against SoloDirector; never spawn legacy bullets.
					return true;
				};
			}
			lastLevel = -1;
			solo.StartSolo(soloWorld, camT);
			ShowBanner("WAVE 01  ·  BẢO VỆ LÕI");
		}

		private void OnDestroy() {
			if (soloWorld != null) Destroy(soloWorld.gameObject);
		}

		private static void ApplyQuality() {
			PhantomSettings.ApplyFrameRate();
		}

		// ==================================================================
		// SoloDirector callbacks
		// ==================================================================
		private void HandleWaveStart(int wave, bool isBoss) {
			if (gs != null) gs.Level = wave;
			ShowBanner("WAVE " + wave.ToString("00") + " / " + SoloDirector.FinalWave + (isBoss ? "  ·  BOSS DRONE QUEEN" : ""));
			if (isBoss) PhantomAudio.PlayAux("boss_roar", 0.8f);
		}

		private void HandleSoloKill(DroneArchetype kind, int pts, Vector3 pos) {
			if (score != null) {
				try { score.AddScore(pts); } catch (Exception) { }
			}
			float now = Time.unscaledTime;
			if (now - lastKillAt <= 3.5f) killCombo++; else killCombo = 1;
			lastKillAt = now;
			string name = SoloDirector.KindLabel(kind);
			if (kind == DroneArchetype.BossQueen) {
				ShowBanner("HẠ BOSS DRONE QUEEN  ·  +" + pts + " ĐIỂM");
				comboMsg = "BOSS HẠ GỤC!  +500 ĐIỂM";
				comboUntil = now + 3f;
			}
			else {
				string extra = killCombo >= 2 ? "  ·  CHUỖI ×" + killCombo : "";
				comboMsg = "HẠ " + name + "  +" + pts + " ĐIỂM" + extra;
				comboUntil = now + 1.8f;
			}
			hitFlashAt = now + 10f;
		}

		private void HandleCoinsEarned(int coins, string reason) {
			coinPopAt = Time.unscaledTime;
			if (coinText != null) coinText.text = "+" + coins + " XU  ·  " + reason;
		}

		private void HandlePlayerDamage(float amount, Vector3 from) {
			if (defeatReached || victoryReached || gs == null || player == null) return;
			damageAccum += amount;
			int whole = Mathf.FloorToInt(damageAccum + 0.0001f);
			if (whole <= 0) {
				hitFlashAt = Time.unscaledTime;
				return;
			}
			damageAccum -= whole;
			int hp = Mathf.Max(0, player.Health - whole);
			player.Health = hp;
			hitFlashAt = Time.unscaledTime;
			PhantomAudio.PlayAux("player_hurt", 0.85f);
			if (PhantomSettings.Vibration) { try { Handheld.Vibrate(); } catch (Exception) { } }
			if (hp <= 0) {
				defeatReached = true;
				gs.GameOver = true;
			}
		}

		private void HandleAllWavesCleared() {
			if (defeatReached) return;
			victoryReached = true;
			if (gs != null) gs.RoundWon = true;
		}


		// ==================================================================
		// HUD construction
		// ==================================================================
		private void BuildHud() {
			// Fullscreen red damage vignette.
			hitFlash = PhantomUI.StretchImg(hud, "HitFlash", PhantomTheme.Solid, PhantomTheme.WithAlpha(PhantomTheme.PhBad, 0f));
			hitFlash.raycastTarget = false;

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

			// ---- Top-centre: wave + score ----
			var top = PhantomUI.Panel(hud, "TopCenter", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.9f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(top, 0.5f, 1, 0, -28, 660, 104);
			roundText = PhantomUI.Label(top, "Round", "WAVE 01", 36, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(roundText.rectTransform, 0, 0.5f, 26, 0, 300, 52);
			var sep = PhantomUI.Img(top, "Sep", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(sep.rectTransform, 0.5f, 0.5f, -40, 0, 4, 56);
			scoreText = PhantomUI.Label(top, "Score", "ĐIỂM 0", 34, PhantomTheme.Yellow, PhantomTheme.Title, TextAnchor.MiddleRight);
			PhantomUI.Place(scoreText.rectTransform, 1, 0.5f, -26, 0, 300, 48);

			// Wave status + boss health bar under the top panel.
			statusText = PhantomUI.Label(hud, "WaveStatus", "", 23, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(statusText.rectTransform, 0.5f, 1, 0, -140, 1100, 30);
			statusText.gameObject.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.8f);

			bossRoot = PhantomUI.Rect(hud, "BossBar");
			PhantomUI.Place(bossRoot, 0.5f, 1, 0, -176, 620, 46);
			bossLabel = PhantomUI.Label(bossRoot, "Lbl", "BOSS · DRONE QUEEN", 19, PhantomTheme.Purple, PhantomTheme.Mono, TextAnchor.UpperCenter);
			PhantomUI.Place(bossLabel.rectTransform, 0.5f, 1, 0, 0, 620, 24);
			Image bf;
			var bbar = PhantomUI.Bar(bossRoot, "Bar", PhantomTheme.Purple, out bf);
			PhantomUI.Place(bbar, 0.5f, 0, 0, 0, 620, 16);
			bossFill = bf;
			bossRoot.gameObject.SetActive(false);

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
			PhantomUI.Place(weaponClass.rectTransform, 0, 0.5f, 168, 8, 400, 26);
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

			// ---- Bottom-left: hint + combat feed ----
			hint = PhantomUI.Label(hud, "Hint", "NGẮM ĐIỆN THOẠI  ·  CHẠM ĐỂ BẮN  ·  GIỮ ĐỂ BẮN TỰ ĐỘNG  ·  HẠ DRONE & WAVE ĐỂ KIẾM XU", 19, PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.9f), PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(hint.rectTransform, 0, 0, 40, 40, 1100, 28);
			comboText = PhantomUI.Label(hud, "Combo", "", 26, PhantomTheme.Yellow, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(comboText.rectTransform, 0, 0, 40, 84, 1000, 34);
			comboText.gameObject.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.8f);
			coinText = PhantomUI.Label(hud, "CoinEarned", "", 24, PhantomTheme.WithAlpha(PhantomTheme.PhWarn, 0f), PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(coinText.rectTransform, 0, 0, 40, 116, 1000, 32);
			coinText.gameObject.AddComponent<Shadow>().effectColor = new Color(0, 0, 0, 0.8f);
			soloFlashImg = PhantomUI.StretchImg(hud, "SoloFlashWhite", GadgetSystem.FlashSprite ?? PhantomTheme.Solid, new Color(1f, 1f, 1f, 0f));
			soloFlashImg.raycastTarget = false;
			soloFlashBtn = PhantomUI.Button(hud, "FlashBtn", "CHOÁNG ×0", ButtonKind.Primary, delegate {
				if (gadgets != null && cam != null) {
					if (gadgets.FlashCharges <= 0) { ShowBanner("NHẶT ĐẠN CHOÁNG TRÊN MẶT ĐẤT"); return; }
					gadgets.TryThrow(GadgetKind.Flash, cam.transform.position, cam.transform.forward, soloWorld);
				}
			}, 24);
			PhantomUI.Place((RectTransform)soloFlashBtn.transform, 0, 0, 40, 150, 240, 72);

			// Banner
			banner = PhantomUI.Label(hud, "Banner", "", 54, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(banner.rectTransform, 0.5f, 1, 0, -240, 1400, 80);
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

			// Banner lifetime.
			if (bannerUntil > 0f && Time.unscaledTime > bannerUntil) { bannerUntil = 0f; banner.text = ""; }
			int wave = solo != null ? solo.Wave : Mathf.Max(1, gs.Level);
			if (wave != lastLevel) lastLevel = wave;

			// Result overlay: victory (all waves cleared) or defeat (GameOver / health 0).
			if (!resultShowing && !overlayOpen && (victoryReached || gs.GameOver || gs.RoundWon)) {
				ShowResult(victoryReached || (!gs.GameOver && gs.RoundWon));
			}

			// Weapon input (only during live gameplay).
			bool live = !gs.Paused && !resultShowing && !overlayOpen && solo != null && !victoryReached && !defeatReached;
			bool pulse = fireHold != null && fireHold.ConsumePulse();
			bool held = fireHold != null && fireHold.Held && live;
			if (Input.GetKeyDown(KeyCode.Space)) { pulse = true; held = true; }
			if (live) weapon.Tick(held, pulse);
			else if (fireHold != null) fireHold.ConsumePulse();

			RefreshHud(dt);
		}

		private void UpdateFlashPickups() {
			if (solo == null || cam == null || soloWorld == null) return;
			float now = Time.unscaledTime;
			if (flashPickups.Count < 2 && now >= nextFlashPickupAt) {
				nextFlashPickupAt = now + 6f;
				float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
				float dist = UnityEngine.Random.Range(2.6f, 5.0f);
				Vector3 c = cam.transform.position;
				Vector3 pp = new Vector3(c.x + Mathf.Sin(ang) * dist, 0.18f, c.z + Mathf.Cos(ang) * dist);
				var go = GadgetSystem.BuildFlashbangVisual();
				go.name = "FlashPickup";
				go.transform.SetParent(soloWorld, false);
				go.transform.position = pp;
				go.transform.localScale = Vector3.one * 2.2f;
				flashPickups.Add(go);
			}
			Vector3 cp = cam.transform.position;
			for (int i = flashPickups.Count - 1; i >= 0; i--) {
				var go = flashPickups[i];
				if (go == null) { flashPickups.RemoveAt(i); continue; }
				go.transform.Rotate(0f, 90f * Time.unscaledDeltaTime, 0f, Space.World);
				Vector3 gp = go.transform.position;
				float dx = gp.x - cp.x, dz = gp.z - cp.z;
				if (dx * dx + dz * dz <= 1.8f * 1.8f) {
					Destroy(go);
					flashPickups.RemoveAt(i);
					if (gadgets != null) gadgets.AddFlash(1);
					ShowBanner("+1 ĐẠN CHOÁNG  ·  CHOÁNG DRONE TRONG 2,5M");
					PhantomAudio.PlayAux("ammo_pickup", 0.9f);
					nextFlashPickupAt = Time.unscaledTime + 14f;
				}
			}
		}

		private void RefreshHud(float dt) {
			float now = Time.unscaledTime;
			UpdateFlashPickups();
			if (gadgets != null) {
				gadgets.LocalPlayerPos = cam != null ? cam.transform.position : Vector3.zero;
				gadgets.HasLocalPos = cam != null;
				if (soloFlashImg != null) soloFlashImg.color = new Color(1f, 1f, 1f, gadgets.FlashAlpha);
				if (soloFlashBtn != null) {
					soloFlashBtn.interactable = gadgets.FlashCharges > 0 && gadgets.CooldownRemaining(GadgetKind.Flash) <= 0f;
					PhantomUI.SetButtonLabel(soloFlashBtn, "CHOÁNG ×" + gadgets.FlashCharges);
				}
			}
			// Vitals
			int hp = Mathf.Clamp(player.Health, 0, HealthMax);
			if (healthText != null) healthText.text = hp + " / " + HealthMax;
			PhantomUI.SetBar(healthFill, hp / (float)HealthMax);
			if (healthFill != null) healthFill.color = hp <= 1 ? PhantomTheme.Danger : (hp <= 3 ? PhantomTheme.Yellow : PhantomTheme.AccentSoft);

			// Damage flash
			if (hitFlash != null) {
				float t = 1f - (now - hitFlashAt) / 0.45f;
				float a = t > 0f ? Mathf.Clamp01(t) * 0.42f : 0f;
				if (hp <= 1 && !defeatReached && solo != null) a = Mathf.Max(a, 0.10f + 0.05f * Mathf.Sin(now * 6f));
				hitFlash.color = PhantomTheme.WithAlpha(PhantomTheme.PhBad, a);
			}

			// Top
			int wave = solo != null ? Mathf.Max(1, solo.Wave) : Mathf.Max(1, gs.Level);
			if (roundText != null) roundText.text = "WAVE " + wave.ToString("00") + " / " + SoloDirector.FinalWave;
			if (scoreText != null) scoreText.text = "ĐIỂM " + (score != null ? score.Score : 0).ToString("000000");
			if (statusText != null) statusText.text = solo != null ? solo.StatusText : "";
			bool bossOn = solo != null && solo.BossActive;
			if (bossRoot != null && bossRoot.gameObject.activeSelf != bossOn) bossRoot.gameObject.SetActive(bossOn);
			if (bossOn) {
				PhantomUI.SetBar(bossFill, solo.BossHealth01);
				bossLabel.text = "BOSS · DRONE QUEEN   " + Mathf.CeilToInt(solo.BossHealth01 * 100f) + "%";
			}

			// Combo / kill feed toast
			if (comboText != null) {
				if (comboUntil > now) {
					comboText.text = comboMsg;
					comboText.color = killCombo >= 3 ? PhantomTheme.Danger : (killCombo >= 2 ? PhantomTheme.Cyan : PhantomTheme.Yellow);
				}
				else if (comboText.text.Length > 0) comboText.text = "";
			}

			// Weapon
			WeaponSpec spec = weapon.Spec;
			if (spec != null) {
				int up = weapon.UpgradeLevel;
				if (lastWeaponShown != spec.Id || lastUpgradeShown != up) {
					lastWeaponShown = spec.Id;
					lastUpgradeShown = up;
					weaponName.text = spec.Name.ToUpperInvariant();
					int mag = weapon.EffMagazine;
					weaponClass.text = PhantomUI.CategoryLabel(spec.Category) + "  ·  " + PhantomUI.FireModeLabel(spec) + "  ·  " + Mathf.RoundToInt(weapon.EffFireRate * 60f) + " PHÁT/PHÚT" + (up > 0 ? "  ·  NÂNG CẤP +" + up : "");
					weaponTrait.text = spec.IsBurst ? "Loạt " + spec.BurstCount + " viên" : (spec.Pellets > 1 ? spec.Pellets + " viên / phát" : (spec.Scoped ? "Có ống ngắm · tầm xa" : "Tầm hiệu quả " + Mathf.RoundToInt(spec.EffectiveRange) + "m")) + (up > 0 ? "  ·  ST " + Mathf.RoundToInt(weapon.EffDamage) : "");
					var sprite = PhantomTheme.WeaponSprite(spec.Id);
					if (weaponIcon != null) { weaponIcon.sprite = sprite; weaponIcon.enabled = sprite != null; }
				}
				ammoText.text = "<color=" + (weapon.Mag <= weapon.EffMagazine * 0.25f ? "#FF645F" : "#E7E7EA") + ">" + weapon.Mag + "</color> / " + weapon.Reserve;
			}
			bool rel = weapon.Reloading;
			if (reloadBarRoot != null && reloadBarRoot.gameObject.activeSelf != rel) reloadBarRoot.gameObject.SetActive(rel);
			if (rel) {
				float total = Mathf.Max(0.01f, weapon.ReloadTotal);
				float done = 1f - Mathf.Clamp01(weapon.ReloadRemaining / total);
				PhantomUI.SetBar(reloadFill, done);
				reloadLabel.text = "ĐANG NẠP " + weapon.ReloadRemaining.ToString("0.0") + "s";
				reloadLabel.color = PhantomTheme.Yellow;
			}
			else if (spec != null && weapon.Mag == 0) {
				reloadLabel.text = weapon.Reserve > 0 ? "HẾT ĐẠN — NẠP" : "HẾT ĐẠN DỰ TRỮ — TIẾP TẾ";
				reloadLabel.color = PhantomTheme.Danger;
			}
			else if (spec != null && weapon.Mag <= weapon.EffMagazine * 0.25f) {
				reloadLabel.text = "SẮP HẾT ĐẠN";
				reloadLabel.color = PhantomTheme.Yellow;
			}
			else { reloadLabel.text = "SẴN SÀNG"; reloadLabel.color = PhantomTheme.Green; }

			// Coin reward popup (solo only)
			if (coinText != null) {
				float ct = 1f - (now - coinPopAt) / 3.2f;
				if (ct > 0f) coinText.color = PhantomTheme.WithAlpha(PhantomTheme.PhWarn, Mathf.Clamp01(ct));
				else if (coinText.text.Length > 0) { coinText.text = ""; coinText.color = PhantomTheme.WithAlpha(PhantomTheme.PhWarn, 0f); }
			}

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
			bannerUntil = Time.unscaledTime + 2.6f;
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
			if (solo != null && !resultShowing) solo.SetPaused(false);
		}

		private RectTransform DimBackdrop(string name) {
			PhantomUI.DestroyChildren(overlay);
			overlayOpen = true;
			var bg = PhantomUI.StretchImg(overlay, name, PhantomTheme.Solid, new Color(0.027f, 0.027f, 0.031f, 0.84f), true);
			return (RectTransform)bg.transform;
		}

		private void TogglePause() {
			if (resultShowing) return;
			if (pauseOpen) { HideOverlayInternal(); return; }
			if (pickerOpen) { HideOverlayInternal(); return; }
			pauseOpen = true;
			oldPausedState = gs.Paused;
			gs.Paused = true;
			if (solo != null) solo.SetPaused(true);
			PhantomAudio.PlayAux("ui_open", 0.8f);
			DimBackdrop("PauseBackdrop");
			var card = PhantomUI.Panel(overlay, "PauseCard", PhantomTheme.Surface, PhantomTheme.Accent, false, 2f);
			PhantomUI.Center(card, 0, 0, 760, 640);
			var title = PhantomUI.Label(card, "T", "TẠM DỪNG", 64, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(title.rectTransform, 0.5f, 1, 0, -36, 700, 80);
			var sub = PhantomUI.Label(card, "S", "WAVE " + Mathf.Max(1, solo != null ? solo.Wave : gs.Level).ToString("00") + "  ·  ĐIỂM " + (score != null ? score.Score : 0) + "  ·  HẠ " + (solo != null ? solo.TotalKills : 0), 22, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(sub.rectTransform, 0.5f, 1, 0, -122, 700, 30);
			var b1 = PhantomUI.Button(card, "Resume", "TIẾP TỤC", ButtonKind.Primary, delegate { HideOverlayInternal(); }, 30);
			PhantomUI.Place((RectTransform)b1.transform, 0.5f, 1, 0, -190, 600, 86);
			var b2 = PhantomUI.Button(card, "Restart", "CHƠI LẠI TỪ WAVE 01", ButtonKind.Secondary, delegate {
				gs.Paused = false; Time.timeScale = 1f; SceneManager.LoadScene(1);
			}, 28);
			PhantomUI.Place((RectTransform)b2.transform, 0.5f, 1, 0, -292, 600, 82);
			var b3 = PhantomUI.Button(card, "Picker", "ĐỔI TRANG BỊ & NÂNG CẤP", ButtonKind.Cyan, delegate { OpenWeaponPicker(); }, 28);
			PhantomUI.Place((RectTransform)b3.transform, 0.5f, 1, 0, -390, 600, 82);
			var b4 = PhantomUI.Button(card, "Menu", "THOÁT VỀ MENU CHÍNH", ButtonKind.Danger, delegate {
				gs.Paused = false; Time.timeScale = 1f; SceneManager.LoadScene(0);
			}, 28);
			PhantomUI.Place((RectTransform)b4.transform, 0.5f, 1, 0, -488, 600, 82);
		}

		private void ShowResult(bool win) {
			if (resultShowing) return;
			resultShowing = true; resultWasWin = win;
			if (solo != null) solo.SetPaused(true);
			if (!endRecorded) {
				endRecorded = true;
				ProgressionStore.RecordMatchEnd(win, solo != null ? solo.TotalKills : 0);
				ProgressionStore.GrantBonus(win ? 60 : 8, win ? 40 : 0);
			}
			if (gs.Paused) { oldPausedState = true; gs.Paused = false; }
			overlayOpen = true;
			DimBackdrop("ResultBackdrop");
			overlay.localScale = Vector3.one;
			var card = PhantomUI.Panel(overlay, "ResultCard", PhantomTheme.Surface, win ? PhantomTheme.Green : PhantomTheme.Danger, false, 2f);
			PhantomUI.Center(card, 0, 0, 900, 620);
			var tag = PhantomUI.Label(card, "Tag", win ? "TOÀN BỘ 10 WAVE ĐÃ BỊ QUÉT SẠCH" : "KẾT NỐI LÕI THẤT BẠI", 20, win ? PhantomTheme.Green : PhantomTheme.Danger, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(tag.rectTransform, 0.5f, 1, 0, -40, 760, 28);
			var title = PhantomUI.Label(card, "Title", win ? "CHIẾN THẮNG" : "BỊ HẠ GỤC", 84, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(title.rectTransform, 0.5f, 1, 0, -74, 840, 100);
			int waveReached = solo != null ? solo.Wave : Mathf.Max(1, gs.Level);
			int kills = solo != null ? solo.TotalKills : 0;
			int shownXp = (win ? 180 : 58) + kills * 5;
			int shownCoins = (solo != null ? solo.SessionCoins : 0) + (win ? 120 : 30);
			var stats = PhantomUI.Label(card, "Stats",
				(win ? "Bầy drone và Boss Drone Queen đã bị loại bỏ. Lõi Phantom an toàn." : "Bạn đã trụ tới wave " + waveReached + ". Hãy thử lại với nâng cấp vũ khí mới.") + "\n\n" +
				"WAVE ĐẠT  " + waveReached.ToString("00") + " / " + SoloDirector.FinalWave + "     HẠ GỤC  " + kills + "     ĐIỂM  " + (score != null ? score.Score : 0) + "\n" +
				"THƯỞNG  +" + shownXp + " XP  ·  +" + shownCoins + " XU (CẢ TRẬN)     CẤP HIỆN TẠI  " + ProgressionStore.Level,
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(stats.rectTransform, 0.5f, 1, 0, -190, 820, 170);
			var again = PhantomUI.Button(card, "Continue", win ? "CHƠI LẠI TỪ WAVE 01   ▸" : "TRIỂN KHAI LẠI   ▸", win ? ButtonKind.Primary : ButtonKind.Danger, delegate {
				PhantomAudio.PlayAux(win ? "ui_press" : "respawn", 0.8f);
				gs.Paused = false; Time.timeScale = 1f;
				SceneManager.LoadScene(1);
			}, 32);
			PhantomUI.Place((RectTransform)again.transform, 0.5f, 0, -330, 56, 540, 92);
			var menu = PhantomUI.Button(card, "MenuResult", "VỀ MENU", ButtonKind.Secondary, delegate {
				gs.Paused = false; Time.timeScale = 1f;
				SceneManager.LoadScene(0);
			}, 28);
			PhantomUI.Place((RectTransform)menu.transform, 0.5f, 0, 250, 56, 360, 92);
		}

		private void OpenWeaponPicker() {
			if (weapon == null) return;
			bool cameFromPause = pauseOpen;
			pauseOpen = false;
			pickerOpen = true;
			oldPausedState = gs.Paused;
			gs.Paused = true;
			if (solo != null) solo.SetPaused(true);
			PhantomAudio.PlayAux("ui_open", 0.8f);
			DimBackdrop("PickerBackdrop");
			var card = PhantomUI.Panel(overlay, "PickerCard", PhantomTheme.Surface, PhantomTheme.Cyan, false, 2f);
			PhantomUI.Center(card, 0, 0, 1720, 940);
			var title = PhantomUI.Label(card, "T", "CHỌN TRANG BỊ  ·  XƯỞNG NÂNG CẤP", 46, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(title.rectTransform, 0, 1, 110, -22, 1000, 60);
			var sub = PhantomUI.Label(card, "S", "23 VŨ KHÍ  ·  NÂNG CẤP TỐI ĐA 5 BẬC BẰNG XU  ·  XU: " + ProgressionStore.Coins + "  ·  THỜI GIAN ĐÓNG BĂNG KHI CHỌN", 20, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(sub.rectTransform, 1, 1, -44, -38, 1100, 28);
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
				int upLv = ProgressionStore.WeaponUpgradeLevel(ww.Id);
				var row = PhantomUI.Panel(scroll.Content, "W_" + ww.Id, sel ? PhantomTheme.PhSurface5 : PhantomTheme.PhSurface1, sel ? PhantomTheme.Cyan : (unlocked ? PhantomTheme.SurfaceLine : PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.3f)), true, 2f);
				PhantomUI.Layout(row.gameObject, 92, 92);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(ww.Id), unlocked ? Color.white : new Color(1f, 1f, 1f, 0.3f));
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 14, 0, 72, 72);
				ic.preserveAspect = true;
				var wn = PhantomUI.Label(row, "N", ww.Name + (upLv > 0 ? "  <color=#EDEDED>+" + upLv + "</color>" : ""), 27, unlocked ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(wn.rectTransform, 0, 0.5f, 98, 14, 420, 34);
				wn.supportRichText = true;
				var wc = PhantomUI.Label(row, "C", PhantomUI.CategoryLabel(ww.Category) + "  ·  " + PhantomUI.FireModeLabel(ww) + "  ·  " + Mathf.RoundToInt(ProgressionStore.UpgradedFireRate(ww.FireRate, ww.Id) * 60f) + " PHÁT/PHÚT" + (upLv > 0 ? "  ·  NÂNG CẤP " + upLv + "/" + ProgressionStore.MaxUpgradeLevel : ""), 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(wc.rectTransform, 0, 0.5f, 98, -14, 720, 26);
				var ws = PhantomUI.Label(row, "S", "ST " + Mathf.RoundToInt(ProgressionStore.UpgradedDamage(ww.Damage, ww.Id)) + (ww.Pellets > 1 ? "×" + ww.Pellets : "") + "  ·  BĂNG " + ProgressionStore.UpgradedMagazine(ww.Magazine, ww.Id) + "  ·  DỰ TRỮ " + ProgressionStore.UpgradedReserve(ww.MaxReserve, ww.Id) + "  ·  NẠP " + ProgressionStore.UpgradedReloadTime(ww.ReloadTime, ww.Id).ToString("0.00") + "s", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(ws.rectTransform, 1, 0.5f, -318, 0, 560, 28);
				if (!unlocked) {
					var ck = PhantomUI.Label(row, "Ck", "KHÓA · CẤP " + ww.UnlockLevel, 16, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
					PhantomUI.Place(ck.rectTransform, 1, 0.5f, -220, 0, 190, 28);
					var unlock = PhantomUI.Button(row, "Unlock", "MỞ KHÓA · " + ww.UnlockCost + " XU", ButtonKind.Danger, delegate {
						string msg;
						bool ok = ProgressionStore.TryUnlockWeapon(ww.Id, out msg);
						ShowBanner(msg);
						PhantomAudio.PlayAux("ui_click", 0.8f);
						if (ok) { HideOverlayInternal(); OpenWeaponPicker(); }
					}, 19);
					PhantomUI.Place((RectTransform)unlock.transform, 1, 0.5f, -22, 0, 190, 60);
					PhantomUI.SetButtonEnabled(unlock, ww.UnlockCost > 0 && ProgressionStore.Coins >= ww.UnlockCost);
					continue;
				}

				// Upgrade button
				int cost = ProgressionStore.UpgradeCost(ww.Id);
				bool maxed = upLv >= ProgressionStore.MaxUpgradeLevel;
				var upBtn = PhantomUI.Button(row, "Upgrade", maxed ? "TỐI ĐA" : ("NÂNG CẤP · " + cost + " XU"), ButtonKind.Secondary, delegate {
					string msg;
					bool ok = ProgressionStore.TryUpgradeWeapon(ww.Id, out msg);
					ShowBanner(msg);
					PhantomAudio.PlayAux(ok ? "ui_click" : "empty_click", 0.8f);
					if (ok) { HideOverlayInternal(); OpenWeaponPicker(); }
				}, 17);
				PhantomUI.Place((RectTransform)upBtn.transform, 1, 0.5f, -152, 0, 132, 60);
				PhantomUI.SetButtonEnabled(upBtn, !maxed && ProgressionStore.Coins >= cost);

				if (sel) {
					var t = PhantomUI.Label(row, "Eq", "ĐANG DÙNG", 19, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleCenter);
					PhantomUI.Place(t.rectTransform, 1, 0.5f, -22, 0, 130, 28);
				}
				else {
					var pick = PhantomUI.Button(row, "Pick", "CHỌN", ButtonKind.Cyan, delegate {
						weapon.Equip(ww.Id, true);
						ProgressionStore.SetEquipped(ww.Id);
						PhantomAudio.PlayAux("ui_press", 0.7f);
						HideOverlayInternal();
						if (cameFromPause) TogglePause();
					}, 20);
					PhantomUI.Place((RectTransform)pick.transform, 1, 0.5f, -22, 0, 126, 60);
				}
			}
		}

		private static void AnchorFill(RectTransform rt, float l, float r, float t, float b) {
			rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
			rt.offsetMin = new Vector2(l, b); rt.offsetMax = new Vector2(-r, -t);
		}
	}
}
