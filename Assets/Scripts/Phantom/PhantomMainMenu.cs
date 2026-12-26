using System;
using System.Collections.Generic;
using ShootAR.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Runtime-built Phantom main menu: Home, LAN host/join/lobby, Weapon Codex,
	/// Settings and Credits. Completely replaces the legacy uGUI menu while
	/// keeping the original scene and MenuManager untouched underneath.
	/// </summary>
	public class PhantomMainMenu : MonoBehaviour
	{
		private Canvas canvas;
		private RectTransform safe;      // usable content area (accounts for notch insets)
		private RectTransform content;   // current screen root
		private string screen = "home";
		private string lanSub = "choose"; // choose | host | join
		private string pendingJoinAddr = "";
		private int pendingJoinPort = NetProtocol.DefaultTcpPort;
		private string pendingJoinCode = "";
		private string notice = "";
		private float noticeAt;
		private string connectingFrom = "join";
		private float roomScanAt;
		private float lobbyPollAt;
		private string lastPhase = "";

		// LAN host setup state
		private string hostRoomName = "Đấu Trường Phantom";
		private string hostMode = "ffa";
		private int hostMaxPlayers = 8;
		private int hostBotCount;
		private int hostKillLimit = 15;
		private float hostTimeLimit = 300f;
		private bool hostLowEnd;
		private bool hostDedicated;
		private string joinName = "";

		// Lobby state
		private PhantomUI.ScrollList lobbyWeaponList;
		private string lobbyWeaponSel;
		private float lobbyRefreshAt;
		private string lobbySignature = "";
		private bool rebuilding;

		// Settings
		private Text masterVal, musicVal, sfxVal, sensVal, nameHint;

		// Tutorial overlay (shown automatically on first launch, replayable from Home).
		private RectTransform tutorialRoot;
		private int tutorialStep;
		private static readonly string[] TutorialTitles = {
			"01  ·  DI CHUYỂN THỰC TẾ",
			"02  ·  NGẮM & BẮN",
			"03  ·  CHẾ ĐỘ CHƠI",
			"04  ·  TIẾN TRÌNH & XUỞNG SÚNG"
		};
		private static readonly string[] TutorialBodies = {
			"Bước đi ngoài đời thật để nhân vật di chuyển trong sân AR (cảm biến bước chân PDR + GPS).\n\nXoay người / xoay điện thoại để xoay góc nhìn. Ngẩng lên hoặc cúi xuống để ngắm theo chiều cao thật.\n\nĐiện thoại không có ARCore vẫn chạy: camera thật làm nền, sân đấu vẽ chồng lên không gian quanh bạn.",
			"Giữ nút BẮN để xả đạn tự động · bấm NẠP ĐẠN khi hết băng.\n\nNút 1X / 2X / 4X đổi mức thu phóng. Tâm ngắm đổi màu khi khóa mục tiêu.\n\nGóc dưới trái: LỰU ĐẠN, FLASH và KHÓI (mỗi loại có thời gian hồi). Tiếp tế rơi quanh sân: đạn, khiên, y tế, UAV — lại gần để nhặt.",
			"CHƠI MỘT NGƯỜI: 10 wave, 6 loại drone (Scout, Khiên, Bomber, Bắn tỉa, Swarm) và Boss Drone Queen mỗi 3 wave.\n\nCHƠI LAN: Tự do, Đấu đội, Nhiễm, Cướp cờ, Súng tiến (23 khẩu).\n\nChủ phòng có thể thêm BOT tự động để lấp đầy phòng khi không đủ người.",
			"Hạ địch nhận XP + xu; kết thúc trận nhận thưởng thêm. Lên cấp hoặc dùng xu để mở khóa 23 vũ khí.\n\nMỗi khẩu có hạng tinh thông (Đồng → Kim Cương) theo số lần hạ và 5 bậc nâng cấp trong Xưởng súng: tăng sát thương, băng đạn, dự trữ và tốc độ nạp.\n\nVào KHO VŨ KHÍ để xem chỉ số, mở khóa và nâng cấp."
		};

		// FPS overlay
		private Text fpsLabel;
		private float fpsAccum; private int fpsFrames;

		/// <summary>When the arena sends the player back to the main menu, open this screen instead of Home.</summary>
		public static string PendingScreen = "";
		/// <summary>Optional notice shown once when the menu opens (e.g. the host closed the room).</summary>
		public static string PendingNotice = "";

		public static PhantomMainMenu Create(Transform parent) {
			PhantomUI.EnsureEventSystem();
			var go = new GameObject("PhantomMainMenu");
			go.transform.SetParent(parent, false);
			var m = go.AddComponent<PhantomMainMenu>();
			return m;
		}

		private void Start() {
			canvas = PhantomUI.NewCanvas(transform, "MenuCanvas", 100);
			HideLegacyMenu();
			// Full-screen backdrop.
			var bg = PhantomUI.Background(canvas.transform);
			PhantomUI.Stretch((RectTransform)bg.transform);
			safe = PhantomUI.Rect(canvas.transform, "Safe");
			PhantomUI.Stretch(safe);
			content = PhantomUI.Rect(canvas.transform, "Content");
			PhantomUI.Stretch(content);

			PhantomAudio.PlayMusic("bgm_menu");
			joinName = PhantomSettings.PlayerName;
			var lan = LanController.Ensure();
			lan.OnChanged += OnLanChanged;
			lastPhase = lan.Phase;

			// FPS counter label (optional).
			fpsLabel = PhantomUI.Label(canvas.transform, "Fps", "", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(fpsLabel.rectTransform, 1, 1, -36, -18, 220, 30);

			if (!string.IsNullOrEmpty(notice) && Time.unscaledTime - noticeAt > 12f) notice = "";
			if (!string.IsNullOrEmpty(PendingNotice)) {
				notice = PendingNotice;
				noticeAt = Time.unscaledTime;
				PendingNotice = "";
			}
			string initial = PendingScreen;
			PendingScreen = "";
			if (initial == "lobby" && lan.FullSession) { lanSub = "lobby"; Switch("lobby"); }
			else Switch(string.IsNullOrEmpty(initial) ? "home" : initial);
			if (PlayerPrefs.GetInt("phantom.tutorialDone", 0) == 0) ShowTutorial();
		}

		private void OnDestroy() {
			if (LanController.Instance != null) LanController.Instance.OnChanged -= OnLanChanged;
		}

		private void HideLegacyMenu() {
			// Deactivate every Canvas that came with the original MainMenu scene (old logo, buttons).
			Canvas[] old = FindObjectsOfType<Canvas>();
			foreach (var c in old) {
				if (c != null && c != canvas) c.gameObject.SetActive(false);
			}
			// Disable legacy MenuManager so it cannot play old sounds or re-enable its canvases.
			MonoBehaviour[] all = FindObjectsOfType<MonoBehaviour>();
			foreach (var mb in all) {
				if (mb == null) continue;
				if (mb is ShootAR.Menu.MenuManager || mb is ShootAR.Menu.MuteButton || mb is ShootAR.Menu.RoundSelectButton || mb is ShootAR.Menu.RoundSelectMenu)
					mb.enabled = false;
			}
			AudioListener[] listeners = FindObjectsOfType<AudioListener>();
			foreach (var l in listeners) { if (l != null && l.gameObject != gameObject) l.enabled = false; }
		}

		private void OnLanChanged() {
			// Only mark dirty; actual rebuilds happen in Update to avoid re-entrancy.
		}

		// ==================================================================
		// Frame polling
		// ==================================================================
		private void Update() {
			var lan = LanController.Instance;
			if (lan == null) return;

			// FPS label
			if (PhantomSettings.ShowFps) {
				fpsAccum += Time.unscaledDeltaTime; fpsFrames++;
				if (fpsAccum >= 0.5f) {
					fpsLabel.text = Mathf.RoundToInt(fpsFrames / fpsAccum) + " FPS";
					fpsAccum = 0f; fpsFrames = 0;
				}
			}
			else if (fpsLabel.text.Length > 0) fpsLabel.text = "";

			if (rebuilding) return;

			// Phase transitions.
			if (lan.Phase != lastPhase) {
				string prev = lastPhase;
				lastPhase = lan.Phase;
				if (lan.Phase == "playing") {
					if (lan.IsHost && lan.DedicatedHost) {
						// Dedicated host stays in the lobby control room.
						if (screen != "lobby") Switch("lobby");
					}
					else {
						LoadArena();
						return;
					}
				}
				else if (lan.Phase == "lobby") {
					if (screen != "lobby") Switch("lobby");
					else RefreshLobbyForce();
				}
				else if (lan.Phase == "error") {
					notice = string.IsNullOrEmpty(lan.LastError) ? "Kết nối thất bại." : lan.LastError;
					noticeAt = Time.unscaledTime;
					if (lan.Role == "client" && lan.Phase == "error") lan.Leave();
					lanSub = connectingFrom == "host" ? "host" : "join";
					pendingJoinAddr = "";
					Switch("lan");
					return;
				}
				else if (lan.Phase == "closed") {
					notice = string.IsNullOrEmpty(lan.StatusLine) ? "Đã ngắt kết nối." : lan.StatusLine;
					noticeAt = Time.unscaledTime;
					bool wasConnecting = lanSub == "connecting";
					if (lan.Role == "host") lan.Leave();
					lanSub = wasConnecting ? (connectingFrom == "host" ? "host" : "join") : "choose";
					Switch("lan");
					return;
				}
				else if (lan.Phase == "ended" && screen != "lobby" && lan.DedicatedHost && lan.IsHost) {
					Switch("lobby");
				}
			}

			if (screen == "lan" && lanSub == "join" && Time.unscaledTime >= roomScanAt) {
				roomScanAt = Time.unscaledTime + 1.0f;
				if (content != null && content.Find("RoomList") != null) RebuildJoinRoomList();
			}
			if (screen == "lobby" && lan.FullSession) {
				if (lan.Phase == "lobby") {
					if (Time.unscaledTime >= lobbyRefreshAt && LobbySignature(lan) != lobbySignature) RefreshLobbyForce();
				}
				else if (Time.unscaledTime >= lobbyPollAt) {
					lobbyPollAt = Time.unscaledTime + 0.4f;
					RefreshLobbyDynamics(lan);
				}
			}
		}

		private void LoadArena() {
			PhantomAudio.PlayAux("ui_press", 0.6f);
			SceneManager.LoadScene(2);
		}

		private void Switch(string target) {
			screen = target;
			lobbySignature = "";
			if (rebuiltScreen()) return;
		}

		private bool rebuiltScreen() {
			rebuilding = true;
			PhantomUI.DestroyChildren(content);
			switch (screen) {
				case "gate": BuildPhantomGate(); break;
				case "home": BuildHome(); break;
				case "lan": BuildLan(); break;
				case "lobby": BuildLobby(); break;
				case "codex": BuildCodex(); break;
				case "settings": BuildSettings(); break;
				case "credits": BuildCredits(); break;
			}
			rebuilding = false;
			return true;
		}

		private void Rebuild() { rebuiltScreen(); }

		// ==================================================================
		// Shared pieces
		// ==================================================================
		private Button BackButton(string target, string label = "◀  QUAY LẠI") {
			var b = PhantomUI.Button(content, "Back", label, ButtonKind.Ghost, delegate { Switch(target); }, 24);
			PhantomUI.Place((RectTransform)b.transform, 0, 1, 48, -36, 190, 64);
			return b;
		}

		private void Header(string title, string subtitle) {
			var t = PhantomUI.Label(content, "Title", title, 64, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(t.rectTransform, 0, 1, 270, -24, 1100, 80);
			var s = PhantomUI.Label(content, "Sub", subtitle, 24, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(s.rectTransform, 0, 1, 274, -102, 1200, 34);
			var line = PhantomUI.Img(content, "TitleLine", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(line.rectTransform, 0, 1, 274, -140, 90, 4);
			var line2 = PhantomUI.Img(content, "TitleLine2", PhantomTheme.Solid, PhantomTheme.SurfaceLine);
			PhantomUI.Place(line2.rectTransform, 0, 1, 372, -141, 600, 2);
		}

		private void NoticeBar() {
			if (string.IsNullOrEmpty(notice)) return;
			var p = PhantomUI.Panel(content, "Notice", PhantomTheme.Hex("1D1416"), PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.8f), false, 2f);
			PhantomUI.Place(p, 0.5f, 0f, 0, 34, 1100, 62);
			var t = PhantomUI.Label(p, "T", notice, 24, PhantomTheme.Hex("FFD9D6"), PhantomTheme.Body, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(t.rectTransform, 16, 16, 2, 2);
		}

		private Text Chip(Transform parent, string text, Color border, float x, float y, float w, float h, out RectTransform chipRoot) {
			var p = PhantomUI.Panel(parent, "Chip_" + text, PhantomTheme.WithAlpha(border, 0.12f), border, true, 2f);
			PhantomUI.Place(p, 0, 1, x, -y, w, h);
			var t = PhantomUI.Label(p, "L", text, 20, border, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(t.rectTransform, 8, 8, 0, 0);
			chipRoot = p;
			return t;
		}

		// ==================================================================
		// PHANTOM GATE (100% clone of PHANTOM.mhtml access-key screen)
		// ==================================================================
		private string gateKey = "PHTM-DEMO-0000-0001";
		private void BuildPhantomGate() {
			var bg = PhantomUI.StretchImg(content, "PhBg", PhantomTheme.Solid, PhantomTheme.PhBg);
			bg.raycastTarget = false;

			// Top status banner (from ph-banner)
			var ban = PhantomUI.Panel(content, "PhBanner", PhantomTheme.PhSurface2, PhantomTheme.PhLine2, true, 1f);
			PhantomUI.Place(ban, 0.5f, 1, 0, -18, 920, 44);
			var banTxt = PhantomUI.Label(ban, "T", "!   PHANTOM BY NULLDASH  ·  CHẾ ĐỘ AR OFFLINE / LAN SẴN SÀNG", 18, PhantomTheme.PhWarn, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(banTxt.rectTransform, 16, 16, 0, 0);

			// Top-right language pill
			var langBtn = PhantomUI.Button(content, "PhLang", "VI / EN", ButtonKind.Ghost, delegate {
				PhantomAudio.PlayUi("ui_click");
			}, 17);
			PhantomUI.Place((RectTransform)langBtn.transform, 1, 1, -40, -18, 128, 44);

			Sprite ghost = PhantomTheme.PhantomLogo ?? PhantomTheme.ImageSprite("UI/logo");
			if (ghost != null) {
				// Subtle large watermark behind center
				var wm = PhantomUI.Img(content, "PhWatermark", ghost, new Color(1f, 1f, 1f, 0.035f));
				PhantomUI.Place(wm.rectTransform, 0.5f, 0.5f, 0, 40, 620, 620);
				wm.preserveAspect = true;
				wm.raycastTarget = false;

				// Center glowing ghost logo
				var glow = PhantomUI.Img(content, "PhGlow", PhantomTheme.Glow, new Color(1f, 1f, 1f, 0.14f));
				PhantomUI.Place(glow.rectTransform, 0.5f, 0.5f, 0, 185, 320, 320);
				glow.raycastTarget = false;

				var logo = PhantomUI.Img(content, "PhLogo", ghost, PhantomTheme.PhAccent);
				PhantomUI.Place(logo.rectTransform, 0.5f, 0.5f, 0, 185, 190, 190);
				logo.preserveAspect = true;
				logo.raycastTarget = false;
			}

			var wordmark = PhantomUI.Label(content, "PhWordmark", "P H A N T O M", 56, PhantomTheme.PhAccent, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(wordmark.rectTransform, 0.5f, 0.5f, 0, 52, 700, 64);
			var sub = PhantomUI.Label(content, "PhTag", "NO ACCOUNT. NO PASSWORD. JUST YOUR KEY.", 18, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(sub.rectTransform, 0.5f, 0.5f, 0, 4, 720, 30);

			// Access key form
			var lbl = PhantomUI.Label(content, "PhKeyLabel", "■  ACCESS KEY", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(lbl.rectTransform, 0.5f, 0.5f, -150, -68, 360, 28);

			var keyPanel = PhantomUI.Panel(content, "PhKeyBox", PhantomTheme.PhSurface1, PhantomTheme.PhLine3, true, 2f);
			PhantomUI.Place(keyPanel, 0.5f, 0.5f, 0, -118, 660, 66);
			var keyText = PhantomUI.Input(keyPanel, "PhKeyInput", gateKey, "PHTM-XXXX-XXXX-XXXX", 22);
			keyText.onValueChanged.AddListener(delegate(string v) { gateKey = v; });
			PhantomUI.Place((RectTransform)keyText.transform, 0, 0.5f, 16, 0, 490, 52);

			var pasteBtn = PhantomUI.Button(keyPanel, "PhPaste", "PASTE", ButtonKind.Secondary, delegate {
				if (!string.IsNullOrEmpty(GUIUtility.systemCopyBuffer)) {
					gateKey = GUIUtility.systemCopyBuffer.Trim().ToUpperInvariant();
					keyText.text = gateKey;
				}
				PhantomAudio.PlayUi("ui_click");
			}, 18);
			PhantomUI.Place((RectTransform)pasteBtn.transform, 1, 0.5f, -12, 0, 126, 46);

			var unlockBtn = PhantomUI.Button(content, "PhUnlock", "UNLOCK", ButtonKind.Primary, delegate {
				PlayerPrefs.SetInt("phantom.gateUnlocked", 1);
				PlayerPrefs.Save();
				PhantomAudio.PlayAux("ui_press", 0.7f);
				Switch("home");
			}, 26);
			PhantomUI.Place((RectTransform)unlockBtn.transform, 0.5f, 0.5f, 0, -198, 660, 68);

			var foot1 = PhantomUI.Label(content, "PhFoot1", "no key? contact your seller.", 18, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.MiddleCenter);
			PhantomUI.Place(foot1.rectTransform, 0.5f, 0.5f, 0, -258, 660, 26);
			var foot2 = PhantomUI.Label(content, "PhFoot2", "your time starts when you connect.", 16, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.MiddleCenter);
			PhantomUI.Place(foot2.rectTransform, 0.5f, 0.5f, 0, -286, 660, 24);
		}

		// ==================================================================
		// HOME
		// ==================================================================
		private void BuildHome() {
			// Subtle PHANTOM ghost watermark from PHANTOM.mhtml
			Sprite ghostWm = PhantomTheme.PhantomLogo;
			if (ghostWm != null) {
				var ghostBg = PhantomUI.Img(content, "PhWatermark", ghostWm, new Color(1f, 1f, 1f, 0.03f));
				PhantomUI.Place(ghostBg.rectTransform, 0.5f, 0.5f, 140, 20, 680, 680);
				ghostBg.preserveAspect = true;
				ghostBg.raycastTarget = false;
			}

			// Left brand block
			Sprite logo = PhantomTheme.PhantomLogo ?? PhantomTheme.ImageSprite("UI/logo");
			if (logo != null) {
				var img = PhantomUI.Img(content, "Logo", logo, PhantomTheme.PhAccent);
				PhantomUI.Place(img.rectTransform, 0, 1, 108, -56, 260, 260);
				img.preserveAspect = true;
			}
			var name = PhantomUI.Label(content, "GameName", "SHOOTAR", 104, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(name.rectTransform, 0, 1, 400, -104, 700, 120);
			var accentBar = PhantomUI.Img(content, "AccentBar", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(accentBar.rectTransform, 0, 1, 404, -222, 12, 42);
			var edition = PhantomUI.Label(content, "Edition", "BẢN PHANTOM", 38, PhantomTheme.AccentSoft, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(edition.rectTransform, 0, 1, 430, -222, 640, 46);
			var tag = PhantomUI.Label(content, "Tagline", "BẮN SÚNG AR  ·  ĐẤU TRƯỜNG LAN  ·  V" + PhantomSettings.Version, 22, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(tag.rectTransform, 0, 1, 404, -272, 800, 30);

			// Navigation buttons
			float bx = 100f, by = 440f, bw = 600f, bh = 88f, gap = 14f;
			var b1 = PhantomUI.Button(content, "BtnSingle", "CHƠI MỘT NGƯỜI   ▸", ButtonKind.Primary, delegate {
				PhantomAudio.PlayAux("ui_press", 0.7f);
				SceneManager.LoadScene(1);
			}, 32);
			PhantomUI.Place((RectTransform)b1.transform, 0, 1, bx, -by, bw, bh);
			var sub1 = PhantomUI.Label(content, "SubSingle", "Phòng thủ AR bằng con quay hồi chuyển · vô tận đợt quái", 20, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(sub1.rectTransform, 0, 1, bx + 14, -by - 92 + 4, 700, 24);

			float y2 = by + 100f + 26f;
			var b2 = PhantomUI.Button(content, "BtnLan", "CHƠI LAN   ▸", ButtonKind.Cyan, delegate { lanSub = "choose"; Switch("lan"); }, 32);
			PhantomUI.Place((RectTransform)b2.transform, 0, 1, bx, -y2, bw, bh);
			var sub2 = PhantomUI.Label(content, "SubLan", "Mở phòng trên máy này hoặc vào phòng 2–8 người cùng Wi-Fi", 20, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(sub2.rectTransform, 0, 1, bx + 14, -y2 - 92 + 4, 700, 24);

			float y3 = y2 + 100f + 26f;
			var b3 = PhantomUI.Button(content, "BtnCodex", "KHO VŨ KHÍ", ButtonKind.Secondary, delegate { Switch("codex"); }, 28);
			PhantomUI.Place((RectTransform)b3.transform, 0, 1, bx, -y3, 372, 74);
			var bTut = PhantomUI.Button(content, "BtnTutorial", "HƯỚNG DẪN", ButtonKind.Secondary, delegate { ShowTutorial(); }, 26);
			PhantomUI.Place((RectTransform)bTut.transform, 0, 1, bx + 386, -y3, 214, 74);
			float y4 = y3 + 86f;
			var b4 = PhantomUI.Button(content, "BtnSettings", "CÀI ĐẶT", ButtonKind.Secondary, delegate { Switch("settings"); }, 28);
			PhantomUI.Place((RectTransform)b4.transform, 0, 1, bx, -y4, 292, 74);
			var b5 = PhantomUI.Button(content, "BtnCredits", "GHI CÔNG", ButtonKind.Ghost, delegate { Switch("credits"); }, 26);
			PhantomUI.Place((RectTransform)b5.transform, 0, 1, bx + 308, -y4, 292, 74);
			float y5 = y4 + 86f;
			var b6 = PhantomUI.Button(content, "BtnGate", "GIAO DIỆN PHANTOM", ButtonKind.Ghost, delegate { Switch("gate"); }, 22);
			PhantomUI.Place((RectTransform)b6.transform, 0, 1, bx, -y5, 292, 64);
			var b7 = PhantomUI.Button(content, "BtnQuit", "THOÁT GAME", ButtonKind.Ghost, delegate { Application.Quit(); }, 22);
			PhantomUI.Place((RectTransform)b7.transform, 0, 1, bx + 308, -y5, 292, 64);

			// Right briefing card
			var card = PhantomUI.Panel(content, "Briefing", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.92f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1, 1, -84, -120, 700, 720);
			var badge = PhantomUI.Panel(card, "Badge", PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.16f), PhantomTheme.Accent, true, 2f);
			PhantomUI.Place(badge, 0, 1, 34, -32, 196, 42);
			var badgeT = PhantomUI.Label(badge, "T", "TỔNG QUAN PHANTOM", 19, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(badgeT.rectTransform, 4, 4, 0, 0);
			var progLbl = PhantomUI.Label(card, "Prog", "CẤP " + ProgressionStore.Level + "  ·  " + ProgressionStore.Coins + " XU  ·  " + ProgressionStore.Xp + " XP", 19, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(progLbl.rectTransform, 1, 1, -28, -32, 460, 42);
			var title = PhantomUI.Label(card, "H", "GIAO THỨC MA\nTỔNG QUAN", 46, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft, true);
			PhantomUI.Place(title.rectTransform, 0, 1, 34, -92, 560, 120);
			var body = PhantomUI.Label(card, "Body",
				"Ngắm bằng điện thoại, giữ bầy quái khỏi lõi và sống càng lâu càng tốt.\n\n" +
				"<color=#38E0F8>ĐẤU TRƯỜNG LAN</color>  ·  Trận đấu WebSocket do máy chủ phòng quyết định. Mọi phát bắn đều được điện thoại chủ phòng kiểm tra; máy khách chỉ gửi ý định ngắm và di chuyển.\n\n" +
				"<color=#EAC836>23 VŨ KHÍ</color>  ·  Từ súng lục bắn loạt đến súng máy hạng nặng & plasma, mỗi khẩu có độ giật, âm thanh và cách xử lý riêng.",
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(body.rectTransform, 0, 1, 34, -228, 634, 250);

			// Stat tiles
			StatTile(card, 34, -494, 196, "23", "VŨ KHÍ");
			StatTile(card, 246, -494, 196, "2–8", "NGƯỜI CHƠI");
			StatTile(card, 458, -494, 208, "12", "MẪU/GIÂY");

			var wm = PhantomUI.Label(card, "Foot", "MÁY CHỦ QUYẾT ĐỊNH  ·  KHÔNG CẦN INTERNET  ·  KHÔNG CẦN TÀI KHOẢN", 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(wm.rectTransform, 0, 0, 34, 30, 640, 26);

			// Bottom hints
			var hint = PhantomUI.Label(content, "BottomHint", "MẸO  ·  Các điện thoại phải cùng Wi-Fi hoặc dùng điểm phát sóng của một máy. Không dùng kết nối internet.", 20, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.MiddleLeft);
			PhantomUI.Place(hint.rectTransform, 0, 0, 100, 44, 1300, 30);
			var ver = PhantomUI.Label(content, "Version", "V" + PhantomSettings.Version + "  ·  HỆ ĐIỀU HÀNH ANDROID", 20, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ver.rectTransform, 1, 0, -64, 44, 400, 30);
			NoticeBar();
		}

		// ==================================================================
		// TUTORIAL OVERLAY
		// ==================================================================
		private void ShowTutorial() {
			if (tutorialRoot == null) {
				tutorialRoot = PhantomUI.Rect(canvas.transform, "TutorialRoot");
				PhantomUI.Stretch(tutorialRoot);
			}
			tutorialRoot.SetAsLastSibling();
			tutorialRoot.gameObject.SetActive(true);
			if (tutorialStep < 0 || tutorialStep >= TutorialTitles.Length) tutorialStep = 0;
			BuildTutorialPage();
		}

		private void CloseTutorial() {
			if (tutorialRoot != null) {
				PhantomUI.DestroyChildren(tutorialRoot);
				tutorialRoot.gameObject.SetActive(false);
			}
			PlayerPrefs.SetInt("phantom.tutorialDone", 1);
			PlayerPrefs.Save();
		}

		private void BuildTutorialPage() {
			if (tutorialRoot == null) return;
			PhantomUI.DestroyChildren(tutorialRoot);
			var dim = PhantomUI.StretchImg(tutorialRoot, "TutDim", PhantomTheme.Solid, new Color(0.01f, 0.01f, 0.02f, 0.86f), true);
			dim.raycastTarget = true;
			var card = PhantomUI.Panel(tutorialRoot, "TutCard", PhantomTheme.Surface, PhantomTheme.Accent, false, 3f);
			PhantomUI.Center(card, 0f, 0f, 1060f, 720f);

			var tag = PhantomUI.Label(card, "Tag", "HƯỚNG DẪN PHANTOM  ·  " + (tutorialStep + 1) + " / " + TutorialTitles.Length, 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(tag.rectTransform, 0f, 1f, 44f, -32f, 700f, 28f);
			var title = PhantomUI.Label(card, "Title", TutorialTitles[tutorialStep], 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(title.rectTransform, 0f, 1f, 44f, -74f, 960f, 60f);
			var rule = PhantomUI.Img(card, "Rule", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(rule.rectTransform, 0f, 1f, 44f, -146f, 972f, 3f);
			var body = PhantomUI.Label(card, "Body", TutorialBodies[tutorialStep], 26, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(body.rectTransform, 0f, 1f, 44f, -176f, 972f, 390f);

			// Progress dots.
			for (int i = 0; i < TutorialTitles.Length; i++) {
				var dot = PhantomUI.Img(card, "Dot" + i, PhantomTheme.Circle, i == tutorialStep ? PhantomTheme.AccentSoft : PhantomTheme.SurfaceLine);
				PhantomUI.Place(dot.rectTransform, 0f, 0f, 46f + i * 26f, 52f, 14f, 14f);
			}

			var skip = PhantomUI.Button(card, "Skip", "BỎ QUA", ButtonKind.Ghost, delegate { CloseTutorial(); }, 22);
			PhantomUI.Place((RectTransform)skip.transform, 1f, 0f, -360f, 30f, 180f, 72f);
			if (tutorialStep > 0) {
				var prev = PhantomUI.Button(card, "Prev", "◀  TRƯỚC", ButtonKind.Secondary, delegate {
					tutorialStep = Mathf.Max(0, tutorialStep - 1);
					BuildTutorialPage();
				}, 24);
				PhantomUI.Place((RectTransform)prev.transform, 1f, 0f, -180f, 30f, 190f, 72f);
			}
			bool last = tutorialStep >= TutorialTitles.Length - 1;
			var next = PhantomUI.Button(card, "Next", last ? "BẮT ĐẦU   ▸" : "TIẾP THEO   ▸", last ? ButtonKind.Primary : ButtonKind.Cyan, delegate {
				if (last) CloseTutorial();
				else { tutorialStep++; BuildTutorialPage(); }
			}, 26);
			PhantomUI.Place((RectTransform)next.transform, 1f, 0f, -40f, 30f, 280f, 72f);
		}

		private void StatTile(Transform parent, float x, float y, float w, string big, string small) {
			var p = PhantomUI.Panel(parent, "Stat_" + small, PhantomTheme.Hex("0E0E12"), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(p, 0, 1, x, y, w, 104);
			var a = PhantomUI.Label(p, "Big", big, 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperCenter);
			PhantomUI.Place(a.rectTransform, 0.5f, 1, 0, -10, w, 52);
			var b = PhantomUI.Label(p, "Small", small, 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(b.rectTransform, 0.5f, 0, 0, 14, w, 26);
		}

		// ==================================================================
		// LAN (choose / host setup / join)
		// ==================================================================
		private void BuildLan() {
			var lan = LanController.Instance;
			BackButton("home");
			Header("CHƠI LAN", "WI-FI NỘI BỘ / ĐIỂM PHÁT SÓNG  ·  WEBSOCKET  ·  MÁY CHỦ PHÒNG QUYẾT ĐỊNH");
			if (lanSub == "join") { BuildJoin(); NoticeBar(); return; }
			if (lanSub == "host") { BuildHostSetup(); NoticeBar(); return; }

			// Choose mode
			var hostCard = PhantomUI.Panel(content, "HostCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(hostCard, 0.5f, 0.5f, -360, 20, 660, 600);
			var hi = PhantomUI.Img(hostCard, "Icon", PhantomTheme.ImageSprite("UI/logo_accent"), Color.white);
			PhantomUI.Place(hi.rectTransform, 0.5f, 1, 0, -36, 180, 180);
			hi.preserveAspect = true;
			var ht = PhantomUI.Label(hostCard, "Title", "MỞ PHÒNG", 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(ht.rectTransform, 0.5f, 1, 0, -228, 600, 56);
			var hd = PhantomUI.Label(hostCard, "Desc",
				"Điện thoại này chạy máy chủ quyết định.\nNgười chơi cùng mạng vào bằng mã phòng hoặc chọn trong danh sách phòng.",
				23, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(hd.rectTransform, 0.5f, 1, 0, -292, 580, 96);
			var hb = PhantomUI.Button(hostCard, "Btn", "MỞ CÀI ĐẶT PHÒNG   ▸", ButtonKind.Primary, delegate { lanSub = "host"; Switch("lan"); }, 28);
			PhantomUI.Place((RectTransform)hb.transform, 0.5f, 0, 0, 48, 560, 86);
			var hfoot = PhantomUI.Label(hostCard, "Foot", "Thân thiện máy yếu · Có tùy chọn máy chủ riêng", 19, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(hfoot.rectTransform, 0.5f, 0, 0, 148, 600, 26);

			var joinCard = PhantomUI.Panel(content, "JoinCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.Cyan, false, 2f);
			PhantomUI.Place(joinCard, 0.5f, 0.5f, 360, 20, 660, 600);
			var ji = PhantomUI.Img(joinCard, "Icon", PhantomTheme.ImageSprite("UI/logo_dark"), Color.white);
			PhantomUI.Place(ji.rectTransform, 0.5f, 1, 0, -36, 180, 180);
			ji.preserveAspect = true;
			var jt = PhantomUI.Label(joinCard, "Title", "VÀO PHÒNG", 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(jt.rectTransform, 0.5f, 1, 0, -228, 600, 56);
			var jd = PhantomUI.Label(joinCard, "Desc",
				"Chọn phòng gần đó được tìm thấy trong mạng LAN,\nhoặc nhập địa chỉ IP của chủ phòng và mã phòng.",
				23, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(jd.rectTransform, 0.5f, 1, 0, -292, 580, 96);
			var jb = PhantomUI.Button(joinCard, "Btn", "TÌM PHÒNG   ▸", ButtonKind.Cyan, delegate { lanSub = "join"; roomScanAt = 0f; Switch("lan"); }, 28);
			PhantomUI.Place((RectTransform)jb.transform, 0.5f, 0, 0, 48, 560, 86);
			var jfoot = PhantomUI.Label(joinCard, "Foot", "Dò tìm UDP cổng " + NetProtocol.DiscoveryPort + " · TCP " + NetProtocol.DefaultTcpPort, 19, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(jfoot.rectTransform, 0.5f, 0, 0, 148, 600, 26);
		}

		private void StepButton(Transform parent, string name, string label, float x, float y, Action onClick) {
			var b = PhantomUI.Button(parent, name, label, ButtonKind.Secondary, onClick, 28);
			PhantomUI.Place((RectTransform)b.transform, 0, 1, x, -y, 56, 56);
		}

		private void BuildHostSetup() {
			var card = PhantomUI.Panel(content, "HostSetup", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 0.5f, 0.5f, 0, -16, 1240, 790);

			// Left column: identity
			var h1 = PhantomUI.Label(card, "H1", "THÔNG TIN PHÒNG", 22, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(h1.rectTransform, 0, 1, 44, -36, 400, 28);
			var lName = PhantomUI.Label(card, "LName", "TÊN PHÒNG", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lName.rectTransform, 0, 1, 44, -84, 400, 24);
			var roomInput = PhantomUI.Input(card, "RoomName", hostRoomName, "Đấu Trường Phantom", 26);
			PhantomUI.Place((RectTransform)roomInput.transform, 0, 1, 44, -114, 500, 66);
			roomInput.characterLimit = 24;
			roomInput.onValueChanged.AddListener(delegate(string v) { hostRoomName = v; });

			var lHost = PhantomUI.Label(card, "LHost", "TÊN HIỂN THỊ (CHỦ PHÒNG)", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lHost.rectTransform, 0, 1, 44, -200, 300, 24);
			var hostName = PhantomUI.Input(card, "HostCall", PhantomSettings.PlayerName, "Phantom-123", 26);
			PhantomUI.Place((RectTransform)hostName.transform, 0, 1, 44, -230, 330, 66);
			hostName.characterLimit = 16;
			hostName.onValueChanged.AddListener(delegate(string v) { PhantomSettings.PlayerName = v; joinName = PhantomSettings.PlayerName; });

			var lHostH = PhantomUI.Label(card, "LHostH", "CHIỀU CAO (CM, 141-199)", 18, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lHostH.rectTransform, 0, 1, 388, -200, 220, 24);
			string savedHeightCm = PlayerPrefs.GetString("phantom.heightCm", "");
			var hostHeightIn = PhantomUI.Input(card, "HostHeight", savedHeightCm, "170", 26);
			PhantomUI.Place((RectTransform)hostHeightIn.transform, 0, 1, 388, -230, 156, 66);
			hostHeightIn.characterLimit = 3;
			hostHeightIn.contentType = InputField.ContentType.IntegerNumber;
			hostHeightIn.onValueChanged.AddListener(delegate(string v) { PlayerPrefs.SetString("phantom.heightCm", v ?? ""); });

			var lMode = PhantomUI.Label(card, "LMode", "CHẾ ĐỘ CHƠI", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lMode.rectTransform, 0, 1, 44, -320, 400, 24);
			var modeBtn = PhantomUI.Button(card, "ModeBtn", "", ButtonKind.Cyan, null, 24);
			PhantomUI.Place((RectTransform)modeBtn.transform, 0, 1, 44, -350, 500, 66);
			var modeHint = PhantomUI.Label(card, "ModeHint", "", 19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(modeHint.rectTransform, 0, 1, 44, -424, 520, 26);
			Action refreshMode = delegate {
				string hint;
				if (hostMode == "ffa") {
					PhantomUI.SetButtonLabel(modeBtn, "TỰ DO  ·  mạnh ai nấy bắn"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Cyan);
					hint = "TỰ DO: mọi người là đối thủ. Hạ đủ số mạng hoặc hết giờ.";
				}
				else if (hostMode == "tdm") {
					PhantomUI.SetButtonLabel(modeBtn, "ĐẤU ĐỘI  ·  tự chia 2 đội"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Success);
					hint = "ĐẤU ĐỘI: tự chia đội theo slot chẵn/lẻ. Tắt bắn đồng đội.";
				}
				else if (hostMode == "infection") {
					PhantomUI.SetButtonLabel(modeBtn, "NHIỄM  ·  1 kẻ nhiễm săn người sống"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Danger);
					hint = "NHIỄM: 1 người nhiễm săn người sống; trúng đạn sẽ bị lây nhiễm.";
				}
				else if (hostMode == "ctf") {
					PhantomUI.SetButtonLabel(modeBtn, "CƯỚP CỜ  ·  mang cờ địch về căn cứ"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Secondary);
					hint = "CƯỚP CỜ: lấy cờ địch mang về căn cứ đội mình (3 lần thắng).";
				}
				else {
					PhantomUI.SetButtonLabel(modeBtn, "SÚNG TIẾN  ·  hạ địch để đổi súng"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Primary);
					hint = "SÚNG TIẾN (GUN GAME): mỗi mạng hạ tự đổi sang khẩu kế tiếp trong 23 khẩu; hạ bằng khẩu cuối để thắng.";
				}
				modeHint.text = hint;
			};
			modeBtn.onClick.AddListener(delegate {
				hostMode = hostMode == "ffa" ? "tdm" : (hostMode == "tdm" ? "infection" : (hostMode == "infection" ? "ctf" : (hostMode == "ctf" ? "gungame" : "ffa")));
				refreshMode();
			});
			refreshMode();

			var lOpt = PhantomUI.Label(card, "LOpt", "TÙY CHỌN CHỦ PHÒNG", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lOpt.rectTransform, 0, 1, 44, -486, 400, 24);
			var tLow = PhantomUI.ToggleButton(card, "LowEnd", "MÁY YẾU", hostLowEnd, delegate(bool v) { hostLowEnd = v; }, 260, 60);
			PhantomUI.Place((RectTransform)tLow.transform, 0, 1, 44, -518, 260, 60);
			var tDed = PhantomUI.ToggleButton(card, "Dedicated", "MÁY CHỦ RIÊNG", hostDedicated, delegate(bool v) { hostDedicated = v; }, 260, 60);
			PhantomUI.Place((RectTransform)tDed.transform, 0, 1, 320, -518, 260, 60);
			var optHint = PhantomUI.Label(card, "OptHint",
				"MÁY YẾU: giảm tần suất mẫu xuống 8 Hz, camera 640×480.\nMÁY CHỦ RIÊNG: điện thoại này chỉ làm máy chủ, không hiển thị AR.",
				19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(optHint.rectTransform, 0, 1, 44, -594, 540, 66);

			// Right column: match rules
			var h2 = PhantomUI.Label(card, "H2", "LUẬT TRẬN", 22, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(h2.rectTransform, 0, 1, 640, -36, 400, 28);

			BuildStepper(card, "SỐ NGƯỜI TỐI ĐA", 640, -84, 110, delegate { return hostMaxPlayers.ToString(); },
				delegate { if (hostMaxPlayers > 2) { hostMaxPlayers--; if (hostBotCount > hostMaxPlayers - 1) hostBotCount = Mathf.Max(0, hostMaxPlayers - 1); } },
				delegate { if (hostMaxPlayers < 8) hostMaxPlayers++; });
			BuildStepper(card, "BOT TỰ ĐỘNG LẤP PHÒNG", 640, -176, 110, delegate { return hostBotCount.ToString(); },
				delegate { if (hostBotCount > 0) hostBotCount--; },
				delegate { if (hostBotCount < Mathf.Min(3, hostMaxPlayers - 1)) hostBotCount++; });
			BuildStepper(card, "GIỚI HẠN HẠ GỤC", 640, -268, 110, delegate { return hostKillLimit.ToString(); },
				delegate { if (hostKillLimit > 3) hostKillLimit -= 1; }, delegate { if (hostKillLimit < 50) hostKillLimit += 1; });
			BuildStepper(card, "GIỚI HẠN THỜI GIAN", 640, -360, 110, delegate { return Mathf.RoundToInt(hostTimeLimit / 60f) + ":" + (Mathf.RoundToInt(hostTimeLimit) % 60 < 10 ? "0" : "") + (Mathf.RoundToInt(hostTimeLimit) % 60); },
				delegate { if (hostTimeLimit > 60f) hostTimeLimit -= 60f; }, delegate { if (hostTimeLimit < 900f) hostTimeLimit += 60f; });

			var info = PhantomUI.Label(card, "Info",
				"<color=#E7E7EA>DIỄN BIẾN TIẾP THEO</color>\n" +
				"1 · Hệ thống tạo mã phòng 4 ký tự và địa chỉ LAN.\n" +
				"2 · Điện thoại khác vào từ danh sách phòng hoặc nhập mã.\n" +
				"3 · Mọi người chọn vũ khí và bấm SẴN SÀNG; chủ phòng bấm BẮT ĐẦU TRẬN.\n" +
				"4 · BOT tự động chiếm chỗ trống khi vào trận (máy chủ điều khiển).",
				19, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(info.rectTransform, 0, 1, 640, -480, 540, 140);

			var back = PhantomUI.Button(card, "BackChoose", "◀  QUAY LẠI", ButtonKind.Ghost, delegate { lanSub = "choose"; Switch("lan"); }, 24);
			PhantomUI.Place((RectTransform)back.transform, 0, 0, 44, 40, 220, 70);
			var open = PhantomUI.Button(card, "Open", "MỞ PHÒNG TRÊN MÁY NÀY   ▸", ButtonKind.Primary, delegate {
				BeginHost();
			}, 28);
			PhantomUI.Place((RectTransform)open.transform, 1, 0, -44, 40, 640, 86);
			NoticeBar();
		}

		private void BuildStepper(Transform parent, string label, float x, float y, float labelW, Func<string> value, Action minus, Action plus) {
			var l = PhantomUI.Label(parent, "L_" + label, label, 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(l.rectTransform, 0, 1, x, -y, 400, 24);
			var val = PhantomUI.Label(parent, "V_" + label, value(), 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			var vp = PhantomUI.Panel(parent, "VP_" + label, PhantomTheme.Hex("0D0D10"), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(vp, 0, 1, x, -y - 30, 340, 70);
			PhantomUI.Stretch(val.rectTransform, 8, 8, 0, 0);
			var bm = PhantomUI.Button(parent, "Minus_" + label, "−", ButtonKind.Secondary, delegate { minus(); val.text = value(); }, 34);
			PhantomUI.Place((RectTransform)bm.transform, 0, 1, x + 352, -y - 30, 76, 70);
			var bp = PhantomUI.Button(parent, "Plus_" + label, "+", ButtonKind.Secondary, delegate { plus(); val.text = value(); }, 34);
			PhantomUI.Place((RectTransform)bp.transform, 0, 1, x + 440, -y - 30, 76, 70);
		}

		private static bool TryParseHeightMeters(out float meters) {
			meters = 0f;
			string raw = (PlayerPrefs.GetString("phantom.heightCm", "") ?? "").Trim().Replace(',', '.');
			if (raw.Length == 0) return false;
			float v;
			if (!float.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return false;
			// Accept either centimeters (e.g. 170) or meters (e.g. 1.70).
			if (v > 10f) v /= 100f;
			if (!Hitboxes.IsValidHeight(v)) return false;
			meters = v;
			return true;
		}

		private void BeginHost() {
			float heightM;
			if (!TryParseHeightMeters(out heightM)) {
				notice = "Bắt buộc nhập chiều cao cơ thể hợp lệ (141 - 199 cm, tức 1.40m < x < 2.00m).";
				noticeAt = Time.unscaledTime;
				Switch("lan");
				return;
			}
			string err;
			var lan = LanController.Ensure();
			PhantomSettings.PlayerName = PhantomSettings.PlayerName;
			PhantomSettings.Save();
			// Dedicated host does not use the local viewmodel/arena, but still holds a loopback player slot.
			var cfg = lan.BuildHostConfig(hostRoomName, hostMode, hostMaxPlayers, hostKillLimit, hostTimeLimit, hostLowEnd, hostDedicated, hostBotCount);
			if (!lan.StartHostSession(cfg, PhantomSettings.PlayerName, ProgressionStore.NormalizeEquipped(PhantomSettings.LastWeapon), out err, heightM)) {
				notice = "Không mở được phòng: " + (err ?? "cổng bận / không có mạng");
				noticeAt = Time.unscaledTime;
				Switch("lan");
				return;
			}
			PhantomAudio.PlayAux("ui_open", 0.8f);
			// JOIN_ACCEPTED arrives on the next LanController.Update; show a waiting overlay.
			connectingFrom = "host";
			lanSub = "connecting";
			ShowConnecting("ĐANG MỞ PHÒNG…");
		}

		private void ShowConnecting(string text) {
			var overlay = PhantomUI.Panel(content, "Connecting", PhantomTheme.WithAlpha(PhantomTheme.Bg, 0.92f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(overlay, 0.5f, 0.5f, 0, 0, 640, 220);
			var t = PhantomUI.Label(overlay, "T", text, 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(t.rectTransform, 0.5f, 0.5f, 0, 20, 580, 50);
			var s = PhantomUI.Label(overlay, "S", "đang khởi động máy chủ WebSocket cục bộ + vào phòng…", 21, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Place(s.rectTransform, 0.5f, 0.5f, 0, -36, 600, 30);
			Invoke("ForceRefresh", 0.6f);
		}

		private void ForceRefresh() { if (!rebuilding) rebuiltScreen(); }

		private void BuildJoin() {
			string err;
			var lan = LanController.Instance;
			lan.ScanRooms();
			// Left: discovered rooms
			var listCard = PhantomUI.Panel(content, "Discovered", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(listCard, 0, 1, 60, -190, 880, 780);
			var lt = PhantomUI.Label(listCard, "H", "PHÒNG LAN GẦN ĐÂY", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lt.rectTransform, 0, 1, 30, -24, 500, 30);
			var lh = PhantomUI.Label(listCard, "H2", "Tự làm mới mỗi giây · chạm để vào", 19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperRight);
			PhantomUI.Place(lh.rectTransform, 1, 1, -30, -26, 500, 26);
			var scroll = PhantomUI.MakeScroll(listCard, "RoomList", 10f);
			PhantomUI.Place(scroll.Root, 0, 0, 26, 24, 828, 690);
			scroll.Root.anchorMin = new Vector2(0, 0); scroll.Root.anchorMax = new Vector2(1, 1);
			scroll.Root.offsetMin = new Vector2(22, 20); scroll.Root.offsetMax = new Vector2(-22, -70);
			FillRoomList(scroll);

			// Right: manual connect
			var card = PhantomUI.Panel(content, "Manual", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1, 1, -60, -190, 820, 780);
			var mt = PhantomUI.Label(card, "H", "KẾT NỐI TRỰC TIẾP", 24, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(mt.rectTransform, 0, 1, 34, -24, 500, 30);
			var ml = PhantomUI.Label(card, "L1", "ĐỊA CHỈ IP CHỦ PHÒNG", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(ml.rectTransform, 0, 1, 34, -76, 400, 24);
			var addr = PhantomUI.Input(card, "Addr", PhantomSettings.LastHost, "192.168.1.20", 28);
			PhantomUI.Place((RectTransform)addr.transform, 0, 1, 34, -106, 750, 68);
			addr.characterLimit = 64;
			addr.onValueChanged.AddListener(delegate(string v) { pendingJoinAddr = v; });
			pendingJoinAddr = addr.text;
			var pl = PhantomUI.Label(card, "L2", "CỔNG LAN", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(pl.rectTransform, 0, 1, 34, -194, 200, 24);
			var portIn = PhantomUI.Input(card, "Port", pendingJoinPort.ToString(), "47800", 28);
			PhantomUI.Place((RectTransform)portIn.transform, 0, 1, 34, -224, 220, 68);
			portIn.characterLimit = 5;
			portIn.contentType = InputField.ContentType.IntegerNumber;
			portIn.onValueChanged.AddListener(delegate(string v) { int p; if (int.TryParse(v, out p)) pendingJoinPort = Mathf.Clamp(p, 1, 65535); });
			var cl = PhantomUI.Label(card, "L3", "MÃ PHÒNG", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(cl.rectTransform, 0, 1, 280, -194, 200, 24);
			var codeIn = PhantomUI.Input(card, "Code", pendingJoinCode, "ABCD", 30);
			PhantomUI.Place((RectTransform)codeIn.transform, 0, 1, 280, -224, 250, 68);
			codeIn.characterLimit = 8;
			codeIn.onValueChanged.AddListener(delegate(string v) {
				// Force upper-case.
				string up = (v ?? "").ToUpperInvariant();
				pendingJoinCode = up;
				if (up != v) codeIn.text = up;
			});
			var nl = PhantomUI.Label(card, "L4", "TÊN HIỂN THỊ", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(nl.rectTransform, 0, 1, 34, -312, 300, 24);
			var nameIn = PhantomUI.Input(card, "Name", joinName, "Phantom-123", 28);
			PhantomUI.Place((RectTransform)nameIn.transform, 0, 1, 34, -342, 470, 68);
			nameIn.characterLimit = 16;
			nameIn.onValueChanged.AddListener(delegate(string v) { joinName = v; });

			var hl = PhantomUI.Label(card, "L5", "CHIỀU CAO (CM, 141-199)*", 18, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(hl.rectTransform, 0, 1, 520, -312, 270, 24);
			var heightIn = PhantomUI.Input(card, "HeightCm", PlayerPrefs.GetString("phantom.heightCm", ""), "170", 28);
			PhantomUI.Place((RectTransform)heightIn.transform, 0, 1, 520, -342, 264, 68);
			heightIn.characterLimit = 3;
			heightIn.contentType = InputField.ContentType.IntegerNumber;
			heightIn.onValueChanged.AddListener(delegate(string v) { PlayerPrefs.SetString("phantom.heightCm", v ?? ""); });
			var connect = PhantomUI.Button(card, "Connect", "VÀO PHÒNG   ▸", ButtonKind.Primary, delegate { BeginJoin(); }, 30);
			PhantomUI.Place((RectTransform)connect.transform, 0, 0, 34, 40, 750, 88);
			var steps = PhantomUI.Label(card, "Steps",
				"<color=#E7E7EA>CÁCH LẤY ĐỊA CHỈ IP</color>\n" +
				"Điện thoại chủ phòng: mở Cài đặt → Giới thiệu / Wi-Fi và xem địa chỉ IPv4 (ví dụ 192.168.43.1 khi phát điểm phát sóng).\n" +
				"Hai máy phải cùng một Wi-Fi, hoặc cùng nối vào điểm phát sóng của điện thoại chủ phòng.",
				21, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(steps.rectTransform, 0, 0, 34, 150, 750, 160);
			NoticeBar();
		}

		private void RebuildJoinRoomList() {
			Transform t = content != null ? content.Find("Discovered") : null;
			if (t == null) return;
			Transform list = t.Find("RoomList");
			if (list == null) return;
			ScrollRect sc = list.GetComponent<ScrollRect>();
			if (sc == null || sc.content == null) return;
			for (int i = sc.content.childCount - 1; i >= 0; i--) Destroy(sc.content.GetChild(i).gameObject);
			FillRoomListData(sc.content);
		}

		private void FillRoomList(PhantomUI.ScrollList scroll) {
			FillRoomListData(scroll.Content);
		}

		private void FillRoomListData(RectTransform list) {
			List<DiscoveredRoom> rooms = LanController.Instance != null ? LanController.Instance.ScanRooms() : new List<DiscoveredRoom>();
			// Never show our own host as joinable.
			if (LanController.Instance != null && LanController.Instance.IsHost) rooms.Clear();
			if (rooms.Count == 0) {
				var empty = PhantomUI.Rect(list, "Empty");
				PhantomUI.Layout(empty.gameObject, 180);
				var e1 = PhantomUI.Label(empty, "E1", "ĐANG TÌM PHÒNG…", 28, PhantomTheme.Dim, PhantomTheme.Title, TextAnchor.MiddleCenter);
				PhantomUI.Place(e1.rectTransform, 0.5f, 0.5f, 0, 16, 700, 40);
				var e2 = PhantomUI.Label(empty, "E2", "Hãy chắc chắn chủ phòng đã mở phòng và hai máy cùng Wi-Fi / điểm phát sóng.\nBạn cũng có thể nhập IP chủ phòng và mã phòng ở bên phải.", 21, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.MiddleCenter, true);
				PhantomUI.Place(e2.rectTransform, 0.5f, 0.5f, 0, -34, 760, 70);
				return;
			}
			foreach (var room in rooms) {
				var info = room.Info;
				var row = PhantomUI.Panel(list, "Room_" + info.RoomCode, PhantomTheme.Hex("0F0F13"), PhantomTheme.WithAlpha(PhantomTheme.Cyan, 0.55f), true, 2f);
				PhantomUI.Layout(row.gameObject, 116, 116);
				var code = PhantomUI.Label(row, "Code", info.RoomCode, 44, PhantomTheme.Cyan, PhantomTheme.Title, TextAnchor.MiddleCenter);
				PhantomUI.Place(code.rectTransform, 0, 0.5f, 24, 0, 150, 70);
				var rname = PhantomUI.Label(row, "Name", info.RoomName, 28, PhantomTheme.Text, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(rname.rectTransform, 0, 0.5f, 196, 16, 380, 36);
				var meta = PhantomUI.Label(row, "Meta", info.HostName + "  ·  " + ModeTitle(info.Mode) + "  ·  HẠ " + info.KillLimit + "  ·  " + (info.Dedicated ? "MÁY CHỦ RIÊNG" : info.SnapshotHz + "Hz"), 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(meta.rectTransform, 0, 0.5f, 196, -14, 480, 28);
				var players = PhantomUI.Label(row, "Players", info.Players + "/" + info.MaxPlayers, 26, info.Phase == "lobby" ? PhantomTheme.Green : PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleCenter);
				PhantomUI.Place(players.rectTransform, 1, 0.5f, -200, 10, 130, 36);
				var state = PhantomUI.Label(row, "State", PhaseLabel(info.Phase), 18, info.Phase == "lobby" ? PhantomTheme.Green : PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleCenter);
				PhantomUI.Place(state.rectTransform, 1, 0.5f, -200, -20, 130, 24);
				DiscoveredRoom captured = room;
				bool open = info.Phase == "lobby" && info.Players < info.MaxPlayers;
				var join = PhantomUI.Button(row, "Join", open ? "VÀO" : (info.Phase != "lobby" ? "ĐANG ĐẤU" : "ĐẦY"), open ? ButtonKind.Primary : ButtonKind.Ghost, delegate {
					if (!open) return;
					pendingJoinAddr = captured.Address; pendingJoinPort = captured.Info.Port; pendingJoinCode = captured.Info.RoomCode;
					BeginJoin();
				}, 22);
				PhantomUI.Place((RectTransform)join.transform, 1, 0.5f, -24, 0, 160, 68);
			}
		}

		private void BeginJoin() {
			float heightM;
			if (!TryParseHeightMeters(out heightM)) {
				notice = "Bắt buộc nhập chiều cao cơ thể hợp lệ (141 - 199 cm, tức 1.40m < x < 2.00m).";
				noticeAt = Time.unscaledTime;
				lanSub = "join";
				Rebuild();
				return;
			}
			var lan = LanController.Ensure();
			string addr = (pendingJoinAddr ?? "").Trim();
			if (addr.Length == 0) { notice = "Hãy nhập địa chỉ IP của chủ phòng hoặc chọn phòng đã tìm thấy."; noticeAt = Time.unscaledTime; Rebuild(); return; }
			string code = (pendingJoinCode ?? "").Trim().ToUpperInvariant();
			if (code.Length == 0) { notice = "Hãy nhập mã phòng 4 ký tự."; noticeAt = Time.unscaledTime; Rebuild(); return; }
			PhantomSettings.PlayerName = string.IsNullOrEmpty(joinName) ? "Phantom" : joinName;
			PhantomSettings.LastHost = addr;
			PhantomSettings.Save();
			string token = PlayerPrefs.GetString("phantom.token." + code, "");
			string err;
			if (!lan.JoinSession(addr, pendingJoinPort, code, PhantomSettings.PlayerName, ProgressionStore.NormalizeEquipped(PhantomSettings.LastWeapon), token, out err, heightM)) {
				notice = "Không kết nối được: " + (err ?? "lỗi không xác định");
				noticeAt = Time.unscaledTime;
				lanSub = "join";
				Rebuild();
				return;
			}
			connectingFrom = "join";
			lanSub = "connecting";
			ShowConnecting("ĐANG KẾT NỐI TỚI " + addr + ":" + pendingJoinPort);
		}

		// ==================================================================
		// LOBBY
		// ==================================================================
		private string LobbySignature(LanController lan) {
			var sb = new System.Text.StringBuilder();
			sb.Append(lan.Phase).Append('|').Append(lan.RoomCode).Append('|');
			foreach (var p in lan.Players) {
				sb.Append(p.Id).Append(':').Append(p.Name).Append(':').Append(p.Ready ? '1' : '0').Append(':').Append(p.Connected ? '1' : '0').Append(':').Append(p.WeaponId).Append(';');
			}
			var self = lan.Self;
			if (self != null) sb.Append("me:").Append(self.WeaponId).Append(':').Append(self.Ready ? '1' : '0');
			return sb.ToString();
		}

		private void RefreshLobbyForce() {
			lobbySignature = LobbySignature(LanController.Instance);
			rebuiltScreen();
		}

		private void BuildLobby() {
			var lan = LanController.Instance;
			if (lan == null || !lan.FullSession) { screen = "lan"; BuildLan(); return; }
			// Refresh signature so we don't rebuild every frame.
			lobbySignature = LobbySignature(lan);
			var self = lan.Self;
			bool dedicated = lan.IsHost && lan.DedicatedHost;
			bool playing = lan.Phase == "playing";
			bool ended = lan.Phase == "ended";

			// Header row
			var home = PhantomUI.Button(content, "LeaveTop", "◀  RỜI PHÒNG", ButtonKind.Danger, delegate { LeaveLan(); }, 24);
			PhantomUI.Place((RectTransform)home.transform, 0, 1, 48, -36, 250, 66);
			var hname = PhantomUI.Label(content, "RoomTitle", string.IsNullOrEmpty(lan.RoomName) ? "ĐẤU TRƯỜNG PHANTOM" : lan.RoomName.ToUpperInvariant(), 56, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(hname.rectTransform, 0, 1, 330, -26, 900, 70);
			string roomRules = lan.Mode == "ctf" ? "THẮNG " + lan.CaptureLimit + " LẦN CƯỚP CỜ"
				: (lan.Mode == "infection" ? "1 KẺ NHIỄM SĂN NGƯỜI SỐNG"
				: (lan.Mode == "gungame" ? ServerConfig.GunGameLadder.Length + " KHẨU  ·  HẠ ĐỊCH ĐỂ ĐỔI SÚNG" : "GIỚI HẠN HẠ GỤC " + lan.KillLimit));
			var sub = PhantomUI.Label(content, "RoomSub", ModeTitle(lan.Mode) + "  ·  " + roomRules + "  ·  " + Mathf.RoundToInt(lan.TimeLimitSec / 60f) + " PHÚT  ·  " + (lan.LowEnd ? "MÁY YẾU " : "") + lan.SnapshotHz + " HZ  ·  " + lan.PlayerCount + "/" + lan.MaxPlayers + " NGƯỜI CHƠI", 21, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(sub.rectTransform, 0, 1, 334, -98, 1200, 28);

			// Room code card (top right)
			var codeCard = PhantomUI.Panel(content, "CodeCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.96f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(codeCard, 1, 1, -48, -28, 520, 126);
			var codeL = PhantomUI.Label(codeCard, "L", "MÃ PHÒNG", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(codeL.rectTransform, 0, 1, 22, -12, 200, 22);
			var codeV = PhantomUI.Label(codeCard, "V", Spaced(lan.RoomCode), 58, PhantomTheme.AccentSoft, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(codeV.rectTransform, 0, 0.5f, 20, -12, 300, 70);
			var ipL = PhantomUI.Label(codeCard, "IP", (lan.IsHost ? LanController.LocalIPv4() : "đã kết nối") + " : " + (lan.IsHost ? lan.HostPort.ToString() : NetProtocol.DefaultTcpPort.ToString()), 21, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(ipL.rectTransform, 1, 1, -20, -16, 220, 26);
			var ipHint = PhantomUI.Label(codeCard, "IPHint", lan.IsHost ? "Chia sẻ mã + IP cho người chơi" : "MÁY CHỦ QUYẾT ĐỊNH", 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ipHint.rectTransform, 1, 0, -20, 14, 280, 24);

			// ---- Left: players panel ----
			var playersCard = PhantomUI.Panel(content, "PlayersCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(playersCard, 0, 1, 48, -158, 660, 840);
			var pt = PhantomUI.Label(playersCard, "H", "NGƯỜI CHƠI", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(pt.rectTransform, 0, 1, 26, -22, 300, 28);
			var pcount = PhantomUI.Label(playersCard, "C", lan.PlayerCount + " / " + lan.MaxPlayers, 22, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(pcount.rectTransform, 1, 1, -26, -22, 200, 28);
			float ry = -66f;
			foreach (var p in lan.Players) {
				var row = PhantomUI.Panel(playersCard, "P_" + p.Id, p.Id == lan.SelfId ? PhantomTheme.Hex("1B1416") : PhantomTheme.Hex("0F0F13"), p.Id == lan.SelfId ? PhantomTheme.Accent : PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Place(row, 0, 1, 22, ry, 616, 84);
				Color tc = p.Team == 0 ? PhantomTheme.Cyan : PhantomTheme.Yellow;
				if (lan.Mode == "ffa") tc = SlotColor(p.Slot);
				var stripe = PhantomUI.Img(row, "Stripe", PhantomTheme.Solid, tc);
				stripe.rectTransform.anchorMin = new Vector2(0, 0); stripe.rectTransform.anchorMax = new Vector2(0, 1);
				stripe.rectTransform.pivot = new Vector2(0, 0.5f); stripe.rectTransform.offsetMin = new Vector2(0, 0); stripe.rectTransform.offsetMax = new Vector2(8, 0);
				var pn = PhantomUI.Label(row, "Name", p.Name + (p.Id == lan.SelfId ? "  (BẠN)" : ""), 26, p.Connected ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(pn.rectTransform, 0, 0.5f, 24, 10, 330, 34);
				string tag = (p.IsBot ? "BOT  ·  " : (p.IsHostClient ? "CHỦ PHÒNG  ·  " : "")) + WeaponName(p.WeaponId) + (p.Connected ? "" : "  ·  MẤT KẾT NỐI");
				var pw = PhantomUI.Label(row, "Weapon", tag, 18, p.Connected ? PhantomTheme.Dim : PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(pw.rectTransform, 0, 0.5f, 24, -16, 360, 26);
				var readyT = PhantomUI.Label(row, "Ready", p.IsBot ? "MÁY CHỦ ĐIỀU KHIỂN" : (!p.Connected ? "…" : (p.Ready ? "SẴN SÀNG" : "CHƯA SẴN SÀNG")), 21, p.Ready ? PhantomTheme.Green : PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(readyT.rectTransform, 1, 0.5f, -20, 0, 190, 30);
				ry -= 94f;
			}
			if (playing || ended) {
				// Show live standings / hint in the lower part of the left card.
				var note = PhantomUI.Label(playersCard, "LiveNote", "", 22, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
				PhantomUI.Place(note.rectTransform, 0, 0, 26, 26, 600, 140);
				note.name = "LiveNote";
				RefreshLobbyDynamics(lan);
			}
			else {
				var tip = PhantomUI.Label(playersCard, "Tip",
					"Mọi người phải bấm SẴN SÀNG trước khi chủ phòng bắt đầu.\n" +
					"Người vào muộn bị chặn khi trận đang diễn ra.\n" +
					"Người mất kết nối có thể vào lại bằng mã phiên đã lưu.",
					19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.LowerLeft, true);
				PhantomUI.Place(tip.rectTransform, 0, 0, 26, 24, 600, 82);
			}

			// ---- Right: loadout + actions ----
			var loadCard = PhantomUI.Panel(content, "LoadCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(loadCard, 1, 1, -48, -158, 1140, 840);
			var lt = PhantomUI.Label(loadCard, "H", "TRANG BỊ", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lt.rectTransform, 0, 1, 28, -22, 300, 28);
			string curWeapon = self != null ? ProgressionStore.NormalizeEquipped(self.WeaponId) : ProgressionStore.NormalizeEquipped(PhantomSettings.LastWeapon);
			WeaponSpec spec = WeaponCatalog.Get(curWeapon);
			string allowedNote = lan.Mode == "gungame" ? "SÚNG TIẾN TỰ ĐỔI SÚNG KHI HẠ ĐỊCH"
				: (lan.AllowedWeapons.Count == WeaponCatalog.All.Count ? "ĐÃ MỞ KHÓA CẢ " + WeaponCatalog.All.Count + " VŨ KHÍ" : "PHÒNG NÀY CHO PHÉP " + lan.AllowedWeapons.Count + " VŨ KHÍ");
			var lnote = PhantomUI.Label(loadCard, "Note", allowedNote + (playing ? "  ·  KHÓA TRANG BỊ KHI CÒN SỐNG" : ""), 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(lnote.rectTransform, 1, 1, -28, -22, 620, 26);

			// Selected weapon showcase
			var sel = PhantomUI.Panel(loadCard, "Selected", PhantomTheme.Hex("0F0F13"), PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.6f), true, 2f);
			PhantomUI.Place(sel, 0, 1, 28, -64, 1084, 150);
			var sIcon = PhantomUI.Img(sel, "Icon", PhantomTheme.WeaponSprite(curWeapon), Color.white);
			PhantomUI.Place(sIcon.rectTransform, 0, 0.5f, 20, 0, 118, 118);
			sIcon.preserveAspect = true;
			var sName = PhantomUI.Label(sel, "Name", spec != null ? spec.Name.ToUpperInvariant() : curWeapon.ToUpperInvariant(), 36, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(sName.rectTransform, 0, 0.5f, 156, 16, 480, 44);
			var sSub = PhantomUI.Label(sel, "Sub", spec != null ? (PhantomUI.CategoryLabel(spec.Category) + "  ·  " + PhantomUI.FireModeLabel(spec) + "  ·  " + Mathf.RoundToInt(spec.FireRate * 60f) + " PHÁT/PHÚT") : "", 20, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(sSub.rectTransform, 0, 0.5f, 158, -16, 500, 26);
			if (spec != null) {
				StatLine(sel, 632, 16, "SÁT THƯƠNG", Mathf.RoundToInt(spec.Damage).ToString());
				StatLine(sel, 768, 16, "BĂNG ĐẠN", spec.Magazine.ToString());
				StatLine(sel, 892, 16, "NẠP ĐẠN", spec.ReloadTime.ToString("0.0") + "s");
				StatLine(sel, 1012, 16, "TẦM BẮN", Mathf.RoundToInt(spec.EffectiveRange) + "m");
			}

			// Weapon grid (scroll list of rows with buttons)
			var wscroll = PhantomUI.MakeScroll(loadCard, "WeaponList", 8f);
			PhantomUI.Place(wscroll.Root, 0, 1, 28, -228, 1084, 448);
			wscroll.Root.anchorMin = new Vector2(0, 1); wscroll.Root.anchorMax = new Vector2(1, 1);
			wscroll.Root.offsetMin = new Vector2(28, 0); wscroll.Root.offsetMax = new Vector2(-28, -228);
			wscroll.Root.sizeDelta = new Vector2(-56, 448);
			var allowed = lan.AllowedWeapons;
			bool canChange = !playing && !ended && lan.Mode != "gungame";
			foreach (var id in allowed) {
				WeaponSpec w = WeaponCatalog.Get(id);
				if (w == null) continue;
				bool isSel = id == curWeapon;
				bool unlocked = ProgressionStore.IsWeaponUnlocked(id);
				var row = PhantomUI.Panel(wscroll.Content, "W_" + id, isSel ? PhantomTheme.Hex("22171A") : PhantomTheme.Hex("101014"), isSel ? PhantomTheme.Accent : (unlocked ? PhantomTheme.SurfaceLine : PhantomTheme.WithAlpha(PhantomTheme.Dim, 0.3f)), true, 2f);
				PhantomUI.Layout(row.gameObject, 78, 78);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(id), unlocked ? Color.white : new Color(1f, 1f, 1f, 0.28f));
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 14, 0, 62, 62);
				ic.preserveAspect = true;
				var wn = PhantomUI.Label(row, "N", w.Name, 25, unlocked ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(wn.rectTransform, 0, 0.5f, 92, 11, 300, 32);
				var wd = PhantomUI.Label(row, "D", PhantomUI.CategoryLabel(w.Category) + "  ·  " + PhantomUI.FireModeLabel(w), 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(wd.rectTransform, 0, 0.5f, 92, -15, 320, 24);
				var ws = PhantomUI.Label(row, "S", Mathf.RoundToInt(w.Damage) + " SÁT THƯƠNG  ·  " + w.Magazine + "/" + w.MaxReserve + "  ·  " + (w.Pellets > 1 ? w.Pellets + " VIÊN  ·  " : "") + (w.IsBurst ? "LOẠT " + w.BurstCount + " VIÊN  ·  " : "") + "NẠP " + w.ReloadTime.ToString("0.0") + "s", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(ws.rectTransform, 1, 0.5f, -128, 0, 560, 26);
				if (isSel) {
					var eq = PhantomUI.Label(row, "Eq", "ĐANG DÙNG", 18, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.MiddleCenter);
					PhantomUI.Place(eq.rectTransform, 1, 0.5f, -20, 0, 110, 26);
				}
				else if (!unlocked) {
					var lk = PhantomUI.Label(row, "Lk", "CẤP " + w.UnlockLevel, 16, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
					PhantomUI.Place(lk.rectTransform, 1, 0.5f, -238, 0, 110, 26);
					var unlock = PhantomUI.Button(row, "Unlock", "MỞ KHÓA · " + w.UnlockCost + " XU", ButtonKind.Danger, delegate {
						string msg;
						bool ok = ProgressionStore.TryUnlockWeapon(w.Id, out msg);
						notice = msg; noticeAt = Time.unscaledTime;
						PhantomAudio.PlayAux(ok ? "ui_click" : "empty_click", 0.8f);
						RefreshLobbyForce();
					}, 17);
					PhantomUI.Place((RectTransform)unlock.transform, 1, 0.5f, -20, 0, 210, 52);
					PhantomUI.SetButtonEnabled(unlock, w.UnlockCost > 0 && ProgressionStore.Coins >= w.UnlockCost);
				}
				else {
					string capturedId = id;
					var pick = PhantomUI.Button(row, "Pick", "CHỌN", canChange ? ButtonKind.Secondary : ButtonKind.Ghost, delegate {
						if (!canChange) return;
						lan.ChangeWeapon(capturedId);
						ProgressionStore.SetEquipped(capturedId);
						PhantomAudio.PlayAux("weapon_switch", 0.8f);
					}, 20);
					PhantomUI.Place((RectTransform)pick.transform, 1, 0.5f, -20, 0, 108, 52);
				}
			}
			growHeight(loadCard);

			// ---- Bottom action bar ----
			var bar = PhantomUI.Panel(content, "ActionBar", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(bar, 0.5f, 0f, 0, 26, 1752, 108);
			// bar anchored bottom-center width limited; use stretch instead for wide screens
			PhantomUI.Stretch(bar, 48, 48, 0, 26);
			bar.offsetMin = new Vector2(48, 26); bar.offsetMax = new Vector2(-48, -0);
			((RectTransform)bar.transform).anchorMin = new Vector2(0, 0); ((RectTransform)bar.transform).anchorMax = new Vector2(1, 0);
			((RectTransform)bar.transform).sizeDelta = new Vector2(-96, 108);

			var status = PhantomUI.Label(bar, "Status", "", 22, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.MiddleLeft);
			PhantomUI.Place(status.rectTransform, 0, 0.5f, 28, 0, 700, 80);
			status.name = "LobbyStatus";
			status.rectTransform.anchorMin = new Vector2(0, 0); status.rectTransform.anchorMax = new Vector2(0.5f, 1);
			status.rectTransform.offsetMin = new Vector2(28, 0); status.rectTransform.offsetMax = new Vector2(-10, 0);
			status.horizontalOverflow = HorizontalWrapMode.Wrap;

			// Ready toggle (all non-dedicated players, lobby only)
			if (!dedicated && !playing && !ended) {
				bool isReady = self != null && self.Ready;
				var rb = PhantomUI.Button(bar, "ReadyBtn", isReady ? "✓  ĐÃ SẴN SÀNG — HỦY" : "SẴN SÀNG", isReady ? ButtonKind.Success : ButtonKind.Secondary, delegate {
					lan.SetReady(!(lan.Self != null && lan.Self.Ready));
					PhantomAudio.PlayAux("ui_press", 0.7f);
				}, 28);
				PhantomUI.Place((RectTransform)rb.transform, 1, 0.5f, lan.IsHost ? -380 : -24, 0, 340, 78);
			}
			if (lan.IsHost) {
				if (ended && dedicated) {
					var backLobby = PhantomUI.Button(bar, "ToLobby", "VỀ PHÒNG CHỜ", ButtonKind.Secondary, delegate { lan.BackToLobby(); }, 26);
					PhantomUI.Place((RectTransform)backLobby.transform, 1, 0.5f, -380, 0, 330, 78);
				}
				if (ended) {
					var again = PhantomUI.Button(bar, "Rematch", "ĐẤU LẠI   ▸", ButtonKind.Primary, delegate { lan.Rematch(); }, 28);
					PhantomUI.Place((RectTransform)again.transform, 1, 0.5f, -24, 0, 330, 78);
				}
				else if (!playing) {
					var start = PhantomUI.Button(bar, "StartBtn", "BẮT ĐẦU TRẬN   ▸", ButtonKind.Primary, delegate {
						lan.StartMatch();
						PhantomAudio.PlayAux("ui_press", 0.8f);
					}, 28);
					PhantomUI.Place((RectTransform)start.transform, 1, 0.5f, -24, 0, 340, 78);
				}
			}
			if (playing && !lan.IsHost) {
				var leave = PhantomUI.Button(bar, "LeaveArena", "RỜI TRẬN", ButtonKind.Danger, delegate { LeaveLan(); }, 24);
				PhantomUI.Place((RectTransform)leave.transform, 1, 0.5f, -24, 0, 250, 72);
			}
			RefreshLobbyDynamics(lan);
		}

		private void growHeight(Transform loadCard) {
			// Place weapon list relative to load card bottom (leave room for action bar).
			Transform list = loadCard.Find("WeaponList");
			if (list != null) {
				var rt = (RectTransform)list;
				rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 1);
				rt.offsetMin = new Vector2(26, 16); rt.offsetMax = new Vector2(-26, -226);
			}
		}

		private void StatLine(Transform parent, float x, float y, string label, string value) {
			var v = PhantomUI.Label(parent, "V_" + label, value, 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerCenter);
			PhantomUI.Place(v.rectTransform, 0, 0.5f, x - 50, 10, 100, 40);
			v.rectTransform.anchorMin = new Vector2(0, 0.5f); v.rectTransform.anchorMax = new Vector2(0, 0.5f);
			var l = PhantomUI.Label(parent, "L_" + label, label, 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperCenter);
			PhantomUI.Place(l.rectTransform, 0, 0.5f, x - 50, -22, 100, 24);
			l.rectTransform.anchorMin = new Vector2(0, 0.5f); l.rectTransform.anchorMax = new Vector2(0, 0.5f);
		}

		private void RefreshLobbyDynamics(LanController lan) {
			Transform bar = content != null ? content.Find("ActionBar") : null;
			if (bar == null) return;
			Transform st = bar.Find("LobbyStatus");
			Text status = st != null ? st.GetComponent<Text>() : null;
			var self = lan.Self;
			if (status != null) {
				if (lan.Phase == "lobby") {
					int ready = 0, present = 0;
					foreach (var p in lan.Players) { if (p.Connected) { present++; if (p.Ready) ready++; } }
					if (lan.IsHost && lan.DedicatedHost) {
						status.text = "<color=#EAC836>CHẾ ĐỘ MÁY CHỦ RIÊNG</color>  ·  điện thoại này chỉ phục vụ trận đấu. " + ready + "/" + present + " người chơi đã sẵn sàng.\nMáy khách vào bằng điện thoại của họ; đấu trường không hiển thị ở đây.";
					}
					else if (lan.IsHost) {
						status.text = present + " người trong phòng  ·  " + ready + "/" + present + " đã sẵn sàng.\n<color=#8B8B92>Chia sẻ mã phòng và địa chỉ IP LAN. Bắt đầu khi mọi người sẵn sàng.</color>";
					}
					else {
						status.text = (self != null && self.Ready ? "<color=#3FE08A>BẠN ĐÃ SẴN SÀNG</color>" : "Chọn trang bị và bấm SẴN SÀNG.") + "  ·  " + ready + "/" + present + " đã sẵn sàng.\n<color=#8B8B92>Đang chờ chủ phòng bắt đầu trận…</color>";
					}
				}
				else if (lan.Phase == "playing") {
					var sb = new System.Text.StringBuilder();
					if (lan.IsHost && lan.DedicatedHost) sb.Append("<color=#EAC836>MÁY CHỦ RIÊNG</color>  ·  TRẬN ĐANG DIỄN RA  ·  còn " + Mathf.CeilToInt(lan.MatchEndsIn) + " giây\n");
					else sb.Append("TRẬN ĐANG DIỄN RA — đang vào đấu trường…\n");
					if (!string.IsNullOrEmpty(lan.LastElimSummary) && Time.unscaledTime - lan.LastElimAt < 4f) sb.Append("<color=#FF645F>" + lan.LastElimSummary + "</color>");
					status.text = sb.ToString();
					Transform pc = content.Find("PlayersCard");
					if (pc != null) {
						Transform ln = pc.Find("LiveNote");
						if (ln != null) {
							var t = ln.GetComponent<Text>();
							if (t != null) t.text = "<color=#38E0F8>BXH TRỰC TIẾP</color>\n" + StandingsText(lan, 3);
						}
					}
				}
				else if (lan.Phase == "ended") {
					status.text = "<color=#EAC836>TRẬN ĐÃ KẾT THÚC</color>  ·  " + (lan.IsHost ? "Bấm ĐẤU LẠI để mở trận mới với cùng đội hình." : "Đang chờ chủ phòng mở trận tái đấu…");
				}
			}
			if (lan.IsHost && lan.DedicatedHost && (lan.Phase == "playing" || lan.Phase == "ended")) {
				Transform pc = content.Find("PlayersCard");
				if (pc != null) {
					Transform ln = pc.Find("LiveNote");
					if (ln != null) {
						var t = ln.GetComponent<Text>();
						if (t != null) {
							int n = lan.Phase == "ended" ? 99 : 5;
							t.text = "<color=#38E0F8>" + (lan.Phase == "ended" ? "BXH CHUNG CUỘC" : "BXH TRỰC TIẾP") + "</color>\n" + StandingsText(lan, n);
						}
					}
				}
			}
		}

		private static string StandingsText(LanController lan, int max) {
			var list = new List<LanPlayer>(lan.Players);
			list.Sort(delegate(LanPlayer a, LanPlayer b) {
				int c = b.Kills.CompareTo(a.Kills);
				return c != 0 ? c : b.Score.CompareTo(a.Score);
			});
			var sb = new System.Text.StringBuilder();
			int count = 0;
			foreach (var p in list) {
				if (count >= max) break;
				sb.Append(p.Name).Append("  ").Append(p.Kills).Append("H / ").Append(p.Deaths).Append("C  ·  ").Append(p.Score).Append(" điểm\n");
				count++;
			}
			return sb.ToString();
		}

		private void LeaveLan() {
			var lan = LanController.Instance;
			if (lan != null) {
				if (lan.IsHost && lan.Phase == "playing" && !lan.DedicatedHost) {
					// leaving drops the server; clients get SERVER_SHUTDOWN.
				}
				string code = lan.RoomCode;
				if (lan.Token.Length > 0 && code.Length > 0) PlayerPrefs.SetString("phantom.token." + code, lan.Token);
				lan.Leave();
			}
			PhantomSettings.Save();
			lanSub = "choose";
			Switch("lan");
		}

		private static string ModeTitle(string mode) {
			if (mode == "tdm") return "ĐẤU ĐỘI";
			if (mode == "infection") return "NHIỄM";
			if (mode == "ctf") return "CƯỚP CỜ";
			if (mode == "gungame") return "SÚNG TIẾN";
			return "TỰ DO";
		}

		private static string PhaseLabel(string phase) {
			if (phase == "lobby") return "PHÒNG CHỜ";
			if (phase == "playing") return "ĐANG ĐẤU";
			if (phase == "ended") return "ĐÃ KẾT THÚC";
			return (phase ?? "").ToUpperInvariant();
		}

		private static string Spaced(string s) {
			if (string.IsNullOrEmpty(s)) return "";
			var sb = new System.Text.StringBuilder();
			for (int i = 0; i < s.Length; i++) { if (i > 0) sb.Append(' '); sb.Append(s[i]); }
			return sb.ToString();
		}

		private static string WeaponName(string id) {
			var w = WeaponCatalog.Get(id);
			return w != null ? w.Name : id;
		}

		private static Color SlotColor(int slot) {
			Color[] c = { PhantomTheme.Cyan, PhantomTheme.Hex("FF8A3D"), PhantomTheme.Yellow, PhantomTheme.Purple, PhantomTheme.Green, PhantomTheme.Hex("FF5FA2"), PhantomTheme.Hex("7AA2FF"), PhantomTheme.Hex("B8FF5A") };
			return c[Mathf.Abs(slot) % c.Length];
		}

		// ==================================================================
		// WEAPON CODEX
		// ==================================================================
		private void BuildCodex() {
			BackButton("home");
			int unlockedCount = 0;
			foreach (var w in WeaponCatalog.All) if (ProgressionStore.IsWeaponUnlocked(w.Id)) unlockedCount++;
			Header("KHO VŨ KHÍ & PHAO SÚNG", "CẤP " + ProgressionStore.Level + "  ·  " + ProgressionStore.Coins + " XU  ·  ĐÃ MỞ KHÓA " + unlockedCount + "/" + WeaponCatalog.All.Count + "  ·  HẠ ĐỊCH ĐỂ TĂNG CẤP VÀ TINH THÔNG");
			// Level progress strip
			var strip = PhantomUI.Panel(content, "LevelStrip", PhantomTheme.Hex("0F0F13"), PhantomTheme.SurfaceLine, true, 2f);
			PhantomUI.Place(strip, 0, 1, 60, -166, 1800, 58);
			var lt = PhantomUI.Label(strip, "Lvl", "CẤP " + ProgressionStore.Level + "   ·   " + ProgressionStore.Xp + " XP", 21, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(lt.rectTransform, 0, 0.5f, 20, 0, 380, 30);
			Image xpImg;
			var xpBar = PhantomUI.Bar(strip, "XpBar", PhantomTheme.AccentSoft, out xpImg);
			PhantomUI.Place(xpBar, 0, 0.5f, 420, 0, 560, 18);
			PhantomUI.SetBar(xpImg, ProgressionStore.LevelProgress01);
			var ct = PhantomUI.Label(strip, "Coins", "XU: " + ProgressionStore.Coins + "   ·   TỔNG HẠ: " + ProgressionStore.TotalKills + "   ·   THẮNG: " + ProgressionStore.Wins, 20, PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleRight);
			PhantomUI.Place(ct.rectTransform, 1, 0.5f, -20, 0, 900, 30);

			var scroll = PhantomUI.MakeScroll(content, "CodexList", 8f);
			PhantomUI.Place(scroll.Root, 0, 1, 60, -238, 1800, 760);
			scroll.Root.anchorMin = new Vector2(0, 1); scroll.Root.anchorMax = new Vector2(1, 1);
			scroll.Root.offsetMin = new Vector2(60, 0); scroll.Root.offsetMax = new Vector2(-60, -238);
			// Header row
			var hdr = PhantomUI.Rect(scroll.Content, "HeaderRow");
			PhantomUI.Layout(hdr.gameObject, 36, 36);
			Headers(hdr, new[] { "VŨ KHÍ", "LOẠI", "SÁT THƯƠNG", "CHẾ ĐỘ", "PHÁT/PHÚT", "BĂNG/DỰ TRỮ", "TINH THÔNG", "TRẠNG THÁI" }, new[] { 86f, 330f, 470f, 610f, 740f, 860f, 1030f, 1300f });
			int idx = 0;
			foreach (var w in WeaponCatalog.All) {
				WeaponSpec ww = w;
				bool unlocked = ProgressionStore.IsWeaponUnlocked(ww.Id);
				bool equipped = PhantomSettings.LastWeapon == ww.Id;
				var row = PhantomUI.Panel(scroll.Content, "Row_" + ww.Id, equipped ? PhantomTheme.Hex("1B2026") : (idx % 2 == 0 ? PhantomTheme.Hex("0F0F13") : PhantomTheme.Hex("121217")), equipped ? PhantomTheme.Cyan : PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Layout(row.gameObject, 82, 82);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(ww.Id), unlocked ? Color.white : new Color(1f, 1f, 1f, 0.28f));
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 12, 0, 64, 64);
				ic.preserveAspect = true;
				var nm = PhantomUI.Label(row, "Name", ww.Name, 23, unlocked ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.MiddleLeft);
				PhantomUI.Place(nm.rectTransform, 0, 0.5f, 86, 11, 230, 28);
				var idt = PhantomUI.Label(row, "Id", ww.Id, 14, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft);
				PhantomUI.Place(idt.rectTransform, 0, 0.5f, 86, -15, 230, 20);
				Cell(row, 330, PhantomUI.CategoryLabel(ww.Category), PhantomTheme.Dim, 19);
				Cell(row, 470, Mathf.RoundToInt(ww.Damage) + (ww.Pellets > 1 ? "×" + ww.Pellets : ""), PhantomTheme.Text, 22);
				Cell(row, 610, PhantomUI.FireModeLabel(ww), ww.IsBurst ? PhantomTheme.Yellow : (ww.IsAutomatic ? PhantomTheme.Cyan : PhantomTheme.Dim), 20);
				Cell(row, 740, Mathf.RoundToInt(ww.FireRate * 60f).ToString(), PhantomTheme.Text, 21);
				Cell(row, 860, ww.Magazine + " / " + ww.MaxReserve, PhantomTheme.Dim, 20);
				int mk = ProgressionStore.WeaponMasteryKills(ww.Id);
				int mr = ProgressionStore.MasteryRank(ww.Id);
				var mt = PhantomUI.Label(row, "Mastery", ProgressionStore.MasteryTitle(ww.Id), 17, mr > 0 ? PhantomTheme.Yellow : PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft);
				PhantomUI.Place(mt.rectTransform, 0, 0.5f, 1030, 10, 260, 24);
				Image mbImg;
				var mb = PhantomUI.Bar(row, "MasteryBar", mr > 0 ? PhantomTheme.Yellow : PhantomTheme.Dim, out mbImg);
				PhantomUI.Place(mb, 0, 0.5f, 1030, -14, 190, 10);
				PhantomUI.SetBar(mbImg, unlocked ? ProgressionStore.MasteryProgress(ww.Id) : 0f);
				var mkl = PhantomUI.Label(row, "MKills", unlocked ? mk + " HẠ" : "CẦN CẤP " + ww.UnlockLevel, 15, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleLeft);
				PhantomUI.Place(mkl.rectTransform, 0, 0.5f, 1232, -14, 140, 22);

				if (equipped) {
					var eq = PhantomUI.Label(row, "Eq", "ĐANG TRANG BỊ", 19, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.MiddleCenter);
					PhantomUI.Place(eq.rectTransform, 1, 0.5f, -20, 0, 190, 30);
				}
				else if (unlocked) {
					var eqBtn = PhantomUI.Button(row, "Equip", "TRANG BỊ", ButtonKind.Cyan, delegate {
						ProgressionStore.SetEquipped(ww.Id);
						PhantomAudio.PlayAux("weapon_switch", 0.8f);
						Rebuild();
					}, 20);
					PhantomUI.Place((RectTransform)eqBtn.transform, 1, 0.5f, -18, 0, 190, 56);
				}
				else {
					var unlockBtn = PhantomUI.Button(row, "Unlock", "MỞ KHÓA · " + ww.UnlockCost + " XU", ButtonKind.Danger, delegate {
						string msg;
						bool ok = ProgressionStore.TryUnlockWeapon(ww.Id, out msg);
						notice = msg; noticeAt = Time.unscaledTime;
						PhantomAudio.PlayAux(ok ? "ui_click" : "empty_click", 0.8f);
						Rebuild();
					}, 19);
					PhantomUI.Place((RectTransform)unlockBtn.transform, 1, 0.5f, -18, 0, 230, 56);
					PhantomUI.SetButtonEnabled(unlockBtn, ww.UnlockCost > 0 && ProgressionStore.Coins >= ww.UnlockCost);
				}
				idx++;
			}
			var foot = PhantomUI.Label(content, "Foot", "Đạt đủ cấp sẽ tự mở khóa vũ khí  ·  hoặc dùng xu mở sớm  ·  Tinh thông: Đồng 15 · Bạc 50 · Vàng 120 · Bạch Kim 250 · Kim Cương 500 hạ.", 19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.LowerLeft);
			PhantomUI.Place(foot.rectTransform, 0, 0, 66, 18, 1750, 28);
			NoticeBar();
		}

		private void Headers(Transform row, string[] labels, float[] xs) {
			for (int i = 0; i < labels.Length && i < xs.Length; i++) {
				var t = PhantomUI.Label(row, "H" + i, labels[i], 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft);
				PhantomUI.Place(t.rectTransform, 0, 0.5f, xs[i], 0, 200, 26);
			}
		}

		private void Cell(Transform row, float x, string text, Color c, int size) {
			var t = PhantomUI.Label(row, "C" + x, text, size, c, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(t.rectTransform, 0, 0.5f, x, 0, 260, 30);
		}

		// ==================================================================
		// SETTINGS
		// ==================================================================
		private void BuildSettings() {
			BackButton("home");
			Header("CÀI ĐẶT", "ÂM THANH  ·  ĐIỀU KHIỂN  ·  HIỆU NĂNG  ·  LƯU TRÊN MÁY NÀY");
			var card = PhantomUI.Panel(content, "Card", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 0.5f, 0.5f, 0, -12, 1240, 820);

			// AUDIO
			SectionLabel(card, "ÂM THANH", 0, 30);
			SliderRow(card, "ÂM LƯỢNG TỔNG", 0, 72, PhantomSettings.MasterVolume, delegate(float v) { PhantomSettings.MasterVolume = v; PhantomAudio.ApplyListenerVolume(); }, out masterVal, false);
			SliderRow(card, "ÂM LƯỢNG NHẠC", 0, 164, PhantomSettings.MusicVolume, delegate(float v) { PhantomSettings.MusicVolume = v; }, out musicVal, true);
			SliderRow(card, "ÂM LƯỢNG HIỆU ỨNG", 0, 256, PhantomSettings.SfxVolume, delegate(float v) { PhantomSettings.SfxVolume = v; PhantomAudio.PlayAux("ui_click", 0.6f); }, out sfxVal, true);
			SliderRow(card, "ĐỘ NHẠY NGẮM", 0, 348, PhantomSettings.Sensitivity, delegate(float v) { PhantomSettings.Sensitivity = v; }, out sensVal, false, 3f);

			// CONTROLS
			SectionLabel(card, "ĐIỀU KHIỂN", 0, 460);
			var tInv = PhantomUI.ToggleButton(card, "InvertY", "ĐẢO TRỤC Y", PhantomSettings.InvertY, delegate(bool v) { PhantomSettings.InvertY = v; }, 300, 62);
			PhantomUI.Place((RectTransform)tInv.transform, 0, 1, 44, -492, 300, 62);
			var tVib = PhantomUI.ToggleButton(card, "Vibration", "RUNG", PhantomSettings.Vibration, delegate(bool v) { PhantomSettings.Vibration = v; }, 300, 62);
			PhantomUI.Place((RectTransform)tVib.transform, 0, 1, 364, -492, 300, 62);
			var nameL = PhantomUI.Label(card, "NameL", "TÊN HIỂN THỊ", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(nameL.rectTransform, 0, 1, 690, -464, 200, 24);
			var nameIn = PhantomUI.Input(card, "NameIn", PhantomSettings.PlayerName, "Phantom-123", 26);
			PhantomUI.Place((RectTransform)nameIn.transform, 0, 1, 690, -494, 460, 62);
			nameIn.characterLimit = 16;
			nameIn.onValueChanged.AddListener(delegate(string v) { PhantomSettings.PlayerName = v; });

			// PERFORMANCE (right column)
			SectionLabel(card, "HIỆU NĂNG", 620, 30);
			var tLow = PhantomUI.ToggleButton(card, "LowEnd", "CHẾ ĐỘ MÁY YẾU", PhantomSettings.LowEnd, delegate(bool v) { PhantomSettings.LowEnd = v; ApplyQuality(); }, 340, 62);
			PhantomUI.Place((RectTransform)tLow.transform, 0, 1, 664, -62, 340, 62);
			var tFps = PhantomUI.ToggleButton(card, "ShowFps", "BỘ ĐẾM FPS", PhantomSettings.ShowFps, delegate(bool v) { PhantomSettings.ShowFps = v; }, 340, 62);
			PhantomUI.Place((RectTransform)tFps.transform, 0, 1, 664, -138, 340, 62);
			var perf = PhantomUI.Label(card, "PerfInfo",
				"Bản Phantom: chạm một lần để bắn, kéo nửa phải màn hình để ngắm và cần ảo bên trái để di chuyển trong các trận LAN.\n\n" +
				"<color=#38E0F8>CHƠI MỘT NGƯỜI</color> giữ camera AR gốc + điều khiển bằng con quay hồi chuyển. Giữ hoặc chạm nút bắn để nhả đạn.\n\n" +
				"<color=#38E0F8>CHẾ ĐỘ MÁY YẾU</color> giới hạn mẫu LAN còn 8 Hz, giảm hạt hiệu ứng và tắt rung mô hình súng góc nhìn thứ nhất / hình nòng. Bật trên máy cũ.",
				21, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(perf.rectTransform, 0, 1, 664, -226, 520, 250);

			SectionLabel(card, "GIỚI THIỆU", 620, 500);
			var about = PhantomUI.Label(card, "About",
				"ShootAR — Bản Phantom  v" + PhantomSettings.Version + "\n" +
				"Xây dựng trên ShootAR 0.5.1 gốc của JohnSquared.\n" +
				"Giao diện Phantom, mạng LAN, vũ khí và âm thanh là các bổ sung của bản này.\n\n" +
				"Unity " + Application.unityVersion + "  ·  " + SystemInfo.deviceModel + "\n" +
				"Màn hình " + Screen.width + "×" + Screen.height + "  ·  " + SystemInfo.processorType,
				20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Place(about.rectTransform, 0, 1, 664, -534, 530, 150);

			var reset = PhantomUI.Button(card, "Reset", "ĐẶT LẠI MẶC ĐỊNH", ButtonKind.Danger, delegate {
				PhantomSettings.MasterVolume = 1f; PhantomSettings.MusicVolume = 0.7f; PhantomSettings.SfxVolume = 1f;
				PhantomSettings.Sensitivity = 1f; PhantomSettings.InvertY = false; PhantomSettings.LowEnd = false;
				PhantomSettings.Vibration = true; PhantomSettings.ShowFps = false; PhantomSettings.Muted = false;
				ApplyQuality(); PhantomAudio.ApplyListenerVolume(); Rebuild();
			}, 24);
			PhantomUI.Place((RectTransform)reset.transform, 0, 0, 44, 40, 320, 70);
			var done = PhantomUI.Button(card, "Done", "LƯU & ĐÓNG", ButtonKind.Primary, delegate { PhantomSettings.Save(); Switch("home"); }, 28);
			PhantomUI.Place((RectTransform)done.transform, 1, 0, -44, 40, 400, 78);
		}

		private void SectionLabel(Transform card, string text, float x, float y) {
			var t = PhantomUI.Label(card, "Sec_" + text, text, 22, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(t.rectTransform, 0, 1, x + 44, -y, 400, 28);
			var line = PhantomUI.Img(card, "SecLine_" + text, PhantomTheme.Solid, PhantomTheme.SurfaceLine);
			PhantomUI.Place(line.rectTransform, 0, 1, x + 44, -y - 32, 520, 2);
		}

		private void SliderRow(Transform card, string label, float x, float y, float value, Action<float> onChange, out Text valueLabel, bool percent, float max = 1f) {
			var l = PhantomUI.Label(card, "L_" + label, label, 20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(l.rectTransform, 0, 1, x + 44, -y, 360, 26);
			Text v = PhantomUI.Label(card, "V_" + label, FormatValue(value, max, percent), 24, PhantomTheme.Text, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(v.rectTransform, 0, 1, x + 420, -y - 2, 140, 28);
			valueLabel = v;
			var s = PhantomUI.Slider(card, "S_" + label, 0f, max, Mathf.Clamp(value, 0f, max), delegate(float nv) {
				v.text = FormatValue(nv, max, percent);
				onChange(nv);
			});
			PhantomUI.Place((RectTransform)s.transform, 0, 1, x + 44, -y - 38, 520, 46);
		}

		private static string FormatValue(float v, float max, bool percent) {
			if (max > 1.01f) return v.ToString("0.00") + "×";
			return Mathf.RoundToInt(v * 100f) + "%";
		}

		public static void ApplyQuality() {
			bool low = PhantomSettings.LowEnd;
			QualitySettings.vSyncCount = low ? 0 : 1;
			Application.targetFrameRate = low ? 30 : 60;
			// Cap the shadow distance / pixel lights lightly if present.
			try { QualitySettings.shadowDistance = low ? 0f : 30f; } catch (Exception) { }
		}

		// ==================================================================
		// CREDITS
		// ==================================================================
		private void BuildCredits() {
			BackButton("home");
			Header("GHI CÔNG", "SHOOTAR — BẢN PHANTOM");
			Sprite logo = PhantomTheme.ImageSprite("UI/logo");
			if (logo != null) {
				var img = PhantomUI.Img(content, "Logo", logo, Color.white);
				PhantomUI.Place(img.rectTransform, 0, 1, 80, -200, 340, 340);
				img.preserveAspect = true;
			}
			var card = PhantomUI.Panel(content, "Card", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 0, 1, 470, -180, 1360, 760);
			var t = PhantomUI.Label(card, "Body",
				"<color=#E7E7EA><size=34>GAME GỐC</size></color>\n" +
				"ShootAR 0.5.1 — sáng tạo bởi JohnSquared. Phòng thủ AR một người, xuyên camera, ngắm bằng con quay hồi chuyển, quái, viên nang và tính điểm được giữ nguyên từ dự án gốc.\n\n" +
				"<color=#E7E7EA><size=34>BẢN PHANTOM</size></color>\n" +
				"Giao diện phong cách Phantom, kho 21 vũ khí, nhiều người chơi LAN do máy chủ quyết định, mô hình vũ khí góc nhìn thứ nhất tạo bằng thủ tục, động cơ âm thanh chạy lúc chạy, đại tu vũ khí/HUD chơi đơn, tự động hóa build Android và tài liệu.\n\n" +
				"<color=#38E0F8>HÌNH ẢNH & BIỂU TƯỢNG</color>  Biểu tượng ma Phantom do chủ dự án cung cấp. Mọi biểu tượng ứng dụng, biểu tượng vũ khí, hình khởi động và họa tiết được tạo đều dẫn xuất từ biểu tượng đó.\n" +
				"<color=#38E0F8>ÂM THANH</color>  Mọi tiếng súng, hiệu ứng tiếng động và hai bản nhạc nền đều được tổng hợp từ đầu bằng numpy cho bản này (CC0). Xem Assets/Sounds/SOUND_CREDITS.md.\n" +
				"<color=#38E0F8>PHÔNG CHỮ</color>  Tektur, Chakra Petch và JetBrains Mono — giấy phép SIL Open Font License 1.1; văn bản giấy phép đi kèm trong Assets/Resources/Fonts.\n" +
				"<color=#38E0F8>MẠNG</color>  Máy chủ/máy khách WebSocket chuẩn RFC 6455 và bộ dò UDP viết riêng cho chơi LAN. Không cần dịch vụ internet, tài khoản hay SDK bên thứ ba.",
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(t.rectTransform, 36, 36, 30, 30);
			var v = PhantomUI.Label(content, "V", "PHIÊN BẢN " + PhantomSettings.Version + "  ·  UNITY " + Application.unityVersion, 20, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(v.rectTransform, 0, 0, 84, 30, 900, 28);
		}
	}
}
