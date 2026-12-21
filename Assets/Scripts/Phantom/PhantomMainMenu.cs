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
		private string hostRoomName = "Phantom Arena";
		private string hostMode = "ffa";
		private int hostMaxPlayers = 8;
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
					notice = string.IsNullOrEmpty(lan.LastError) ? "Connection failed." : lan.LastError;
					noticeAt = Time.unscaledTime;
					if (lan.Role == "client" && lan.Phase == "error") lan.Leave();
					lanSub = connectingFrom == "host" ? "host" : "join";
					pendingJoinAddr = "";
					Switch("lan");
					return;
				}
				else if (lan.Phase == "closed") {
					notice = string.IsNullOrEmpty(lan.StatusLine) ? "Disconnected." : lan.StatusLine;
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
		private Button BackButton(string target, string label = "◀  BACK") {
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
		// HOME
		// ==================================================================
		private void BuildHome() {
			// Left brand block
			Sprite logo = PhantomTheme.ImageSprite("UI/logo");
			if (logo != null) {
				var img = PhantomUI.Img(content, "Logo", logo, Color.white);
				PhantomUI.Place(img.rectTransform, 0, 1, 88, -34, 320, 320);
				img.preserveAspect = true;
			}
			var name = PhantomUI.Label(content, "GameName", "SHOOTAR", 104, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(name.rectTransform, 0, 1, 400, -104, 700, 120);
			var accentBar = PhantomUI.Img(content, "AccentBar", PhantomTheme.Solid, PhantomTheme.Accent);
			PhantomUI.Place(accentBar.rectTransform, 0, 1, 404, -222, 12, 42);
			var edition = PhantomUI.Label(content, "Edition", "PHANTOM EDITION", 38, PhantomTheme.AccentSoft, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(edition.rectTransform, 0, 1, 430, -222, 640, 46);
			var tag = PhantomUI.Label(content, "Tagline", "AR SHOOTER  ·  LAN ARENA  ·  V" + PhantomSettings.Version, 22, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(tag.rectTransform, 0, 1, 404, -272, 800, 30);

			// Navigation buttons
			float bx = 100f, by = 440f, bw = 600f, bh = 88f, gap = 14f;
			var b1 = PhantomUI.Button(content, "BtnSingle", "SINGLE PLAYER   ▸", ButtonKind.Primary, delegate {
				PhantomAudio.PlayAux("ui_press", 0.7f);
				SceneManager.LoadScene(1);
			}, 32);
			PhantomUI.Place((RectTransform)b1.transform, 0, 1, bx, -by, bw, bh);
			var sub1 = PhantomUI.Label(content, "SubSingle", "Circle + gyroscope AR defence · endless rounds", 20, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(sub1.rectTransform, 0, 1, bx + 14, -by - 92 + 4, 700, 24);

			float y2 = by + 100f + 26f;
			var b2 = PhantomUI.Button(content, "BtnLan", "LAN MULTIPLAYER   ▸", ButtonKind.Cyan, delegate { lanSub = "choose"; Switch("lan"); }, 32);
			PhantomUI.Place((RectTransform)b2.transform, 0, 1, bx, -y2, bw, bh);
			var sub2 = PhantomUI.Label(content, "SubLan", "Host on this phone or join 2–8 players on the same Wi-Fi", 20, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(sub2.rectTransform, 0, 1, bx + 14, -y2 - 92 + 4, 700, 24);

			float y3 = y2 + 100f + 26f;
			var b3 = PhantomUI.Button(content, "BtnCodex", "WEAPON CODEX", ButtonKind.Secondary, delegate { Switch("codex"); }, 28);
			PhantomUI.Place((RectTransform)b3.transform, 0, 1, bx, -y3, bw, 74);
			float y4 = y3 + 86f;
			var b4 = PhantomUI.Button(content, "BtnSettings", "SETTINGS", ButtonKind.Secondary, delegate { Switch("settings"); }, 28);
			PhantomUI.Place((RectTransform)b4.transform, 0, 1, bx, -y4, 292, 74);
			var b5 = PhantomUI.Button(content, "BtnCredits", "CREDITS", ButtonKind.Ghost, delegate { Switch("credits"); }, 26);
			PhantomUI.Place((RectTransform)b5.transform, 0, 1, bx + 308, -y4, 292, 74);
			float y5 = y4 + 86f;
			var b6 = PhantomUI.Button(content, "BtnQuit", "QUIT GAME", ButtonKind.Ghost, delegate { Application.Quit(); }, 24);
			PhantomUI.Place((RectTransform)b6.transform, 0, 1, bx, -y5, bw, 64);

			// Right briefing card
			var card = PhantomUI.Panel(content, "Briefing", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.92f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1, 1, -84, -120, 700, 720);
			var badge = PhantomUI.Panel(card, "Badge", PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.16f), PhantomTheme.Accent, true, 2f);
			PhantomUI.Place(badge, 0, 1, 34, -32, 196, 42);
			var badgeT = PhantomUI.Label(badge, "T", "PHANTOM BRIEFING", 19, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.MiddleCenter);
			PhantomUI.Stretch(badgeT.rectTransform, 4, 4, 0, 0);
			var title = PhantomUI.Label(card, "H", "GHOST PROTOCOL\nOVERVIEW", 46, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft, true);
			PhantomUI.Place(title.rectTransform, 0, 1, 34, -92, 560, 120);
			var body = PhantomUI.Label(card, "Body",
				"Aim with your phone, keep the swarm out of the core and survive as long as you can.\n\n" +
				"<color=#38E0F8>LAN ARENA</color>  ·  Room-authoritative WebSocket matches. Every shot is validated by the host phone; clients only send aim and movement intent.\n\n" +
				"<color=#EAC836>21 WEAPONS</color>  ·  From burst pistols to the heavy LMG, each with its own handling, sound and recoil.",
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(body.rectTransform, 0, 1, 34, -228, 634, 250);

			// Stat tiles
			StatTile(card, 34, -494, 196, "21", "WEAPONS");
			StatTile(card, 246, -494, 196, "2–8", "PLAYERS");
			StatTile(card, 458, -494, 208, "12", "SNAP/HZ");

			var wm = PhantomUI.Label(card, "Foot", "HOST AUTHORITATIVE  ·  NO INTERNET REQUIRED  ·  NO ACCOUNT", 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleLeft);
			PhantomUI.Place(wm.rectTransform, 0, 0, 34, 30, 640, 26);

			// Bottom hints
			var hint = PhantomUI.Label(content, "BottomHint", "TIP  ·  Phones must share the same Wi-Fi or one phone's hotspot. No internet connection is used.", 20, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.MiddleLeft);
			PhantomUI.Place(hint.rectTransform, 0, 0, 100, 44, 1300, 30);
			var ver = PhantomUI.Label(content, "Version", "V" + PhantomSettings.Version + "  ·  ANDROID", 20, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ver.rectTransform, 1, 0, -64, 44, 400, 30);
			NoticeBar();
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
			Header("LAN MULTIPLAYER", "LOCAL WI-FI / HOTSPOT  ·  WEBSOCKET  ·  ROOM-AUTHORITATIVE");
			if (lanSub == "join") { BuildJoin(); NoticeBar(); return; }
			if (lanSub == "host") { BuildHostSetup(); NoticeBar(); return; }

			// Choose mode
			var hostCard = PhantomUI.Panel(content, "HostCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(hostCard, 0.5f, 0.5f, -360, 20, 660, 600);
			var hi = PhantomUI.Img(hostCard, "Icon", PhantomTheme.ImageSprite("UI/logo_accent"), Color.white);
			PhantomUI.Place(hi.rectTransform, 0.5f, 1, 0, -36, 180, 180);
			hi.preserveAspect = true;
			var ht = PhantomUI.Label(hostCard, "Title", "HOST A ROOM", 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(ht.rectTransform, 0.5f, 1, 0, -228, 600, 56);
			var hd = PhantomUI.Label(hostCard, "Desc",
				"This phone runs the authoritative server.\nPlayers on the same network join with your room code or from the room list.",
				23, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(hd.rectTransform, 0.5f, 1, 0, -292, 580, 96);
			var hb = PhantomUI.Button(hostCard, "Btn", "OPEN HOST SETUP   ▸", ButtonKind.Primary, delegate { lanSub = "host"; Switch("lan"); }, 28);
			PhantomUI.Place((RectTransform)hb.transform, 0.5f, 0, 0, 48, 560, 86);
			var hfoot = PhantomUI.Label(hostCard, "Foot", "Low-end friendly · Dedicated host option available", 19, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
			PhantomUI.Place(hfoot.rectTransform, 0.5f, 0, 0, 148, 600, 26);

			var joinCard = PhantomUI.Panel(content, "JoinCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.Cyan, false, 2f);
			PhantomUI.Place(joinCard, 0.5f, 0.5f, 360, 20, 660, 600);
			var ji = PhantomUI.Img(joinCard, "Icon", PhantomTheme.ImageSprite("UI/logo_dark"), Color.white);
			PhantomUI.Place(ji.rectTransform, 0.5f, 1, 0, -36, 180, 180);
			ji.preserveAspect = true;
			var jt = PhantomUI.Label(joinCard, "Title", "JOIN A ROOM", 44, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(jt.rectTransform, 0.5f, 1, 0, -228, 600, 56);
			var jd = PhantomUI.Label(joinCard, "Desc",
				"Pick a nearby room discovered on the LAN,\nor type the host's IP address and room code.",
				23, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperCenter, true);
			PhantomUI.Place(jd.rectTransform, 0.5f, 1, 0, -292, 580, 96);
			var jb = PhantomUI.Button(joinCard, "Btn", "FIND ROOMS   ▸", ButtonKind.Cyan, delegate { lanSub = "join"; roomScanAt = 0f; Switch("lan"); }, 28);
			PhantomUI.Place((RectTransform)jb.transform, 0.5f, 0, 0, 48, 560, 86);
			var jfoot = PhantomUI.Label(joinCard, "Foot", "UDP discovery on port " + NetProtocol.DiscoveryPort + " · TCP " + NetProtocol.DefaultTcpPort, 19, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerCenter);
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
			var h1 = PhantomUI.Label(card, "H1", "ROOM IDENTITY", 22, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(h1.rectTransform, 0, 1, 44, -36, 400, 28);
			var lName = PhantomUI.Label(card, "LName", "ROOM NAME", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lName.rectTransform, 0, 1, 44, -84, 400, 24);
			var roomInput = PhantomUI.Input(card, "RoomName", hostRoomName, "Phantom Arena", 26);
			PhantomUI.Place((RectTransform)roomInput.transform, 0, 1, 44, -114, 500, 66);
			roomInput.characterLimit = 24;
			roomInput.onValueChanged.AddListener(delegate(string v) { hostRoomName = v; });

			var lHost = PhantomUI.Label(card, "LHost", "HOST CALLSIGN", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lHost.rectTransform, 0, 1, 44, -200, 400, 24);
			var hostName = PhantomUI.Input(card, "HostCall", PhantomSettings.PlayerName, "Phantom-123", 26);
			PhantomUI.Place((RectTransform)hostName.transform, 0, 1, 44, -230, 500, 66);
			hostName.characterLimit = 16;
			hostName.onValueChanged.AddListener(delegate(string v) { PhantomSettings.PlayerName = v; joinName = PhantomSettings.PlayerName; });

			var lMode = PhantomUI.Label(card, "LMode", "GAME MODE", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lMode.rectTransform, 0, 1, 44, -320, 400, 24);
			var modeBtn = PhantomUI.Button(card, "ModeBtn", "", ButtonKind.Cyan, null, 24);
			PhantomUI.Place((RectTransform)modeBtn.transform, 0, 1, 44, -350, 500, 66);
			Action refreshMode = delegate {
				if (hostMode == "ffa") { PhantomUI.SetButtonLabel(modeBtn, "FREE FOR ALL  ·  every ghost for themselves"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Cyan); }
				else { PhantomUI.SetButtonLabel(modeBtn, "TEAM DEATHMATCH  ·  odd vs even slots"); PhantomUI.SetButtonKind(modeBtn, ButtonKind.Success); }
			};
			modeBtn.onClick.AddListener(delegate { hostMode = hostMode == "ffa" ? "tdm" : "ffa"; refreshMode(); });
			refreshMode();
			var modeHint = PhantomUI.Label(card, "ModeHint", "TDM: two teams split automatically by slot (1-3-5-7 vs 2-4-6-8). Friendly fire is off.", 19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperLeft);
			PhantomUI.Place(modeHint.rectTransform, 0, 1, 44, -424, 520, 26);

			var lOpt = PhantomUI.Label(card, "LOpt", "HOST OPTIONS", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lOpt.rectTransform, 0, 1, 44, -486, 400, 24);
			var tLow = PhantomUI.ToggleButton(card, "LowEnd", "LOW-END", hostLowEnd, delegate(bool v) { hostLowEnd = v; }, 260, 60);
			PhantomUI.Place((RectTransform)tLow.transform, 0, 1, 44, -518, 260, 60);
			var tDed = PhantomUI.ToggleButton(card, "Dedicated", "DEDICATED", hostDedicated, delegate(bool v) { hostDedicated = v; }, 260, 60);
			PhantomUI.Place((RectTransform)tDed.transform, 0, 1, 320, -518, 260, 60);
			var optHint = PhantomUI.Label(card, "OptHint",
				"LOW-END: caps snapshots at 8 Hz and trims effects.\nDEDICATED: this phone only serves the match — no 3D arena on it. Best for an old spare phone on a charger.",
				19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(optHint.rectTransform, 0, 1, 44, -594, 540, 66);

			// Right column: match rules
			var h2 = PhantomUI.Label(card, "H2", "MATCH RULES", 22, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(h2.rectTransform, 0, 1, 640, -36, 400, 28);

			BuildStepper(card, "MAX PLAYERS", 640, -84, 110, delegate { return hostMaxPlayers.ToString(); },
				delegate { if (hostMaxPlayers > 2) hostMaxPlayers--; }, delegate { if (hostMaxPlayers < 8) hostMaxPlayers++; });
			BuildStepper(card, "KILL LIMIT", 640, -176, 110, delegate { return hostKillLimit.ToString(); },
				delegate { if (hostKillLimit > 3) hostKillLimit -= 1; }, delegate { if (hostKillLimit < 50) hostKillLimit += 1; });
			BuildStepper(card, "TIME LIMIT", 640, -268, 110, delegate { return Mathf.RoundToInt(hostTimeLimit / 60f) + ":" + (Mathf.RoundToInt(hostTimeLimit) % 60 < 10 ? "0" : "") + (Mathf.RoundToInt(hostTimeLimit) % 60); },
				delegate { if (hostTimeLimit > 60f) hostTimeLimit -= 60f; }, delegate { if (hostTimeLimit < 900f) hostTimeLimit += 60f; });

			var info = PhantomUI.Label(card, "Info",
				"<color=#E7E7EA>WHAT HAPPENS NEXT</color>\n" +
				"1 · A 4-letter room code and LAN address are generated.\n" +
				"2 · Other phones join from the room list or by typing the code.\n" +
				"3 · Everyone picks a weapon and readies up in the lobby.\n" +
				"4 · You press START MATCH — the host phone validates every shot, hit, kill and respawn.",
				21, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(info.rectTransform, 0, 1, 640, -376, 540, 170);

			var back = PhantomUI.Button(card, "BackChoose", "◀  BACK", ButtonKind.Ghost, delegate { lanSub = "choose"; Switch("lan"); }, 24);
			PhantomUI.Place((RectTransform)back.transform, 0, 0, 44, 40, 220, 70);
			var open = PhantomUI.Button(card, "Open", "OPEN ROOM ON THIS PHONE   ▸", ButtonKind.Primary, delegate {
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

		private void BeginHost() {
			string err;
			var lan = LanController.Ensure();
			PhantomSettings.PlayerName = PhantomSettings.PlayerName;
			PhantomSettings.Save();
			// Dedicated host does not use the local viewmodel/arena, but still holds a loopback player slot.
			var cfg = lan.BuildHostConfig(hostRoomName, hostMode, hostMaxPlayers, hostKillLimit, hostTimeLimit, hostLowEnd, hostDedicated);
			if (!lan.StartHostSession(cfg, PhantomSettings.PlayerName, PhantomSettings.LastWeapon, out err)) {
				notice = "Could not open room: " + (err ?? "port busy / no network");
				noticeAt = Time.unscaledTime;
				Switch("lan");
				return;
			}
			PhantomAudio.PlayAux("ui_open", 0.8f);
			// JOIN_ACCEPTED arrives on the next LanController.Update; show a waiting overlay.
			connectingFrom = "host";
			lanSub = "connecting";
			ShowConnecting("OPENING ROOM…");
		}

		private void ShowConnecting(string text) {
			var overlay = PhantomUI.Panel(content, "Connecting", PhantomTheme.WithAlpha(PhantomTheme.Bg, 0.92f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(overlay, 0.5f, 0.5f, 0, 0, 640, 220);
			var t = PhantomUI.Label(overlay, "T", text, 34, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.MiddleCenter);
			PhantomUI.Place(t.rectTransform, 0.5f, 0.5f, 0, 20, 580, 50);
			var s = PhantomUI.Label(overlay, "S", "starting local WebSocket server + joining…", 21, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleCenter);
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
			var lt = PhantomUI.Label(listCard, "H", "ROOMS NEARBY", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lt.rectTransform, 0, 1, 30, -24, 500, 30);
			var lh = PhantomUI.Label(listCard, "H2", "Beacons refresh every second · tap a room to join", 19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.UpperRight);
			PhantomUI.Place(lh.rectTransform, 1, 1, -30, -26, 500, 26);
			var scroll = PhantomUI.MakeScroll(listCard, "RoomList", 10f);
			PhantomUI.Place(scroll.Root, 0, 0, 26, 24, 828, 690);
			scroll.Root.anchorMin = new Vector2(0, 0); scroll.Root.anchorMax = new Vector2(1, 1);
			scroll.Root.offsetMin = new Vector2(22, 20); scroll.Root.offsetMax = new Vector2(-22, -70);
			FillRoomList(scroll);

			// Right: manual connect
			var card = PhantomUI.Panel(content, "Manual", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 1, 1, -60, -190, 820, 780);
			var mt = PhantomUI.Label(card, "H", "DIRECT CONNECT", 24, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(mt.rectTransform, 0, 1, 34, -24, 500, 30);
			var ml = PhantomUI.Label(card, "L1", "HOST IP ADDRESS", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(ml.rectTransform, 0, 1, 34, -76, 400, 24);
			var addr = PhantomUI.Input(card, "Addr", PhantomSettings.LastHost, "192.168.1.20", 28);
			PhantomUI.Place((RectTransform)addr.transform, 0, 1, 34, -106, 750, 68);
			addr.characterLimit = 64;
			addr.onValueChanged.AddListener(delegate(string v) { pendingJoinAddr = v; });
			pendingJoinAddr = addr.text;
			var pl = PhantomUI.Label(card, "L2", "LAN PORT", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(pl.rectTransform, 0, 1, 34, -194, 200, 24);
			var portIn = PhantomUI.Input(card, "Port", pendingJoinPort.ToString(), "47800", 28);
			PhantomUI.Place((RectTransform)portIn.transform, 0, 1, 34, -224, 220, 68);
			portIn.characterLimit = 5;
			portIn.contentType = InputField.ContentType.IntegerNumber;
			portIn.onValueChanged.AddListener(delegate(string v) { int p; if (int.TryParse(v, out p)) pendingJoinPort = Mathf.Clamp(p, 1, 65535); });
			var cl = PhantomUI.Label(card, "L3", "ROOM CODE", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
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
			var nl = PhantomUI.Label(card, "L4", "YOUR CALLSIGN", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(nl.rectTransform, 0, 1, 34, -312, 300, 24);
			var nameIn = PhantomUI.Input(card, "Name", joinName, "Phantom-123", 28);
			PhantomUI.Place((RectTransform)nameIn.transform, 0, 1, 34, -342, 750, 68);
			nameIn.characterLimit = 16;
			nameIn.onValueChanged.AddListener(delegate(string v) { joinName = v; });
			var connect = PhantomUI.Button(card, "Connect", "CONNECT   ▸", ButtonKind.Primary, delegate { BeginJoin(); }, 30);
			PhantomUI.Place((RectTransform)connect.transform, 0, 0, 34, 40, 750, 88);
			var steps = PhantomUI.Label(card, "Steps",
				"<color=#E7E7EA>HOW TO GET THE IP</color>\n" +
				"Host phone: open Settings → About / Wi-Fi and read the IPv4 address (for example 192.168.43.1 on a hotspot).\n" +
				"Both phones must be on the same Wi-Fi, or both on the host phone's hotspot.",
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
				var e1 = PhantomUI.Label(empty, "E1", "SEARCHING FOR ROOMS…", 28, PhantomTheme.Dim, PhantomTheme.Title, TextAnchor.MiddleCenter);
				PhantomUI.Place(e1.rectTransform, 0.5f, 0.5f, 0, 16, 700, 40);
				var e2 = PhantomUI.Label(empty, "E2", "Make sure the host has opened a room and both phones share the same Wi-Fi / hotspot.\nYou can also type the host's IP and room code on the right.", 21, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.MiddleCenter, true);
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
				var meta = PhantomUI.Label(row, "Meta", info.HostName + "  ·  " + info.Mode.ToUpperInvariant() + "  ·  KILL " + info.KillLimit + "  ·  " + (info.Dedicated ? "DEDICATED" : info.SnapshotHz + "Hz"), 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(meta.rectTransform, 0, 0.5f, 196, -14, 480, 28);
				var players = PhantomUI.Label(row, "Players", info.Players + "/" + info.MaxPlayers, 26, info.Phase == "lobby" ? PhantomTheme.Green : PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleCenter);
				PhantomUI.Place(players.rectTransform, 1, 0.5f, -200, 10, 130, 36);
				var state = PhantomUI.Label(row, "State", info.Phase.ToUpperInvariant(), 18, info.Phase == "lobby" ? PhantomTheme.Green : PhantomTheme.Yellow, PhantomTheme.Mono, TextAnchor.MiddleCenter);
				PhantomUI.Place(state.rectTransform, 1, 0.5f, -200, -20, 130, 24);
				DiscoveredRoom captured = room;
				bool open = info.Phase == "lobby" && info.Players < info.MaxPlayers;
				var join = PhantomUI.Button(row, "Join", open ? "JOIN" : (info.Phase != "lobby" ? "IN MATCH" : "FULL"), open ? ButtonKind.Primary : ButtonKind.Ghost, delegate {
					if (!open) return;
					pendingJoinAddr = captured.Address; pendingJoinPort = captured.Info.Port; pendingJoinCode = captured.Info.RoomCode;
					BeginJoin();
				}, 22);
				PhantomUI.Place((RectTransform)join.transform, 1, 0.5f, -24, 0, 160, 68);
			}
		}

		private void BeginJoin() {
			var lan = LanController.Ensure();
			string addr = (pendingJoinAddr ?? "").Trim();
			if (addr.Length == 0) { notice = "Enter the host IP address or pick a discovered room."; noticeAt = Time.unscaledTime; Rebuild(); return; }
			string code = (pendingJoinCode ?? "").Trim().ToUpperInvariant();
			if (code.Length == 0) { notice = "Enter the 4-letter room code."; noticeAt = Time.unscaledTime; Rebuild(); return; }
			PhantomSettings.PlayerName = string.IsNullOrEmpty(joinName) ? "Phantom" : joinName;
			PhantomSettings.LastHost = addr;
			PhantomSettings.Save();
			string token = PlayerPrefs.GetString("phantom.token." + code, "");
			string err;
			if (!lan.JoinSession(addr, pendingJoinPort, code, PhantomSettings.PlayerName, PhantomSettings.LastWeapon, token, out err)) {
				notice = "Cannot connect: " + (err ?? "unknown error");
				noticeAt = Time.unscaledTime;
				lanSub = "join";
				Rebuild();
				return;
			}
			connectingFrom = "join";
			lanSub = "connecting";
			ShowConnecting("CONNECTING TO " + addr + ":" + pendingJoinPort);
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
			var home = PhantomUI.Button(content, "LeaveTop", "◀  LEAVE ROOM", ButtonKind.Danger, delegate { LeaveLan(); }, 24);
			PhantomUI.Place((RectTransform)home.transform, 0, 1, 48, -36, 250, 66);
			var hname = PhantomUI.Label(content, "RoomTitle", string.IsNullOrEmpty(lan.RoomName) ? "PHANTOM ARENA" : lan.RoomName.ToUpperInvariant(), 56, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.UpperLeft);
			PhantomUI.Place(hname.rectTransform, 0, 1, 330, -26, 900, 70);
			var sub = PhantomUI.Label(content, "RoomSub", (lan.Mode == "tdm" ? "TEAM DEATHMATCH" : "FREE FOR ALL") + "  ·  KILL LIMIT " + lan.KillLimit + "  ·  " + Mathf.RoundToInt(lan.TimeLimitSec / 60f) + " MIN  ·  " + (lan.LowEnd ? "LOW-END " : "") + lan.SnapshotHz + " HZ  ·  " + lan.PlayerCount + "/" + lan.MaxPlayers + " PLAYERS", 21, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(sub.rectTransform, 0, 1, 334, -98, 1200, 28);

			// Room code card (top right)
			var codeCard = PhantomUI.Panel(content, "CodeCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.96f), PhantomTheme.Accent, false, 2f);
			PhantomUI.Place(codeCard, 1, 1, -48, -28, 520, 126);
			var codeL = PhantomUI.Label(codeCard, "L", "ROOM CODE", 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(codeL.rectTransform, 0, 1, 22, -12, 200, 22);
			var codeV = PhantomUI.Label(codeCard, "V", Spaced(lan.RoomCode), 58, PhantomTheme.AccentSoft, PhantomTheme.Title, TextAnchor.MiddleLeft);
			PhantomUI.Place(codeV.rectTransform, 0, 0.5f, 20, -12, 300, 70);
			var ipL = PhantomUI.Label(codeCard, "IP", (lan.IsHost ? LanController.LocalIPv4() : "connected") + " : " + (lan.IsHost ? lan.HostPort.ToString() : NetProtocol.DefaultTcpPort.ToString()), 21, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(ipL.rectTransform, 1, 1, -20, -16, 220, 26);
			var ipHint = PhantomUI.Label(codeCard, "IPHint", lan.IsHost ? "Share code + IP with players" : "HOST AUTHORITATIVE", 17, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerRight);
			PhantomUI.Place(ipHint.rectTransform, 1, 0, -20, 14, 280, 24);

			// ---- Left: players panel ----
			var playersCard = PhantomUI.Panel(content, "PlayersCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(playersCard, 0, 1, 48, -158, 660, 840);
			var pt = PhantomUI.Label(playersCard, "H", "SQUAD", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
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
				var pn = PhantomUI.Label(row, "Name", p.Name + (p.Id == lan.SelfId ? "  (YOU)" : ""), 26, p.Connected ? PhantomTheme.Text : PhantomTheme.Faint, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(pn.rectTransform, 0, 0.5f, 24, 10, 330, 34);
				string tag = (p.IsHostClient ? "HOST  ·  " : "") + WeaponName(p.WeaponId) + (p.Connected ? "" : "  ·  OFFLINE");
				var pw = PhantomUI.Label(row, "Weapon", tag, 18, p.Connected ? PhantomTheme.Dim : PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(pw.rectTransform, 0, 0.5f, 24, -16, 360, 26);
				var readyT = PhantomUI.Label(row, "Ready", !p.Connected ? "…" : (p.Ready ? "READY" : "NOT READY"), 21, p.Ready ? PhantomTheme.Green : PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.MiddleRight);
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
					"Everyone must tap READY before the host can launch.\n" +
					"Late joiners are blocked while a match is running.\n" +
					"Disconnected players can rejoin with their saved session token.",
					19, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.LowerLeft, true);
				PhantomUI.Place(tip.rectTransform, 0, 0, 26, 24, 600, 82);
			}

			// ---- Right: loadout + actions ----
			var loadCard = PhantomUI.Panel(content, "LoadCard", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(loadCard, 1, 1, -48, -158, 1140, 840);
			var lt = PhantomUI.Label(loadCard, "H", "LOADOUT", 24, PhantomTheme.Cyan, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(lt.rectTransform, 0, 1, 28, -22, 300, 28);
			string curWeapon = self != null ? self.WeaponId : PhantomSettings.LastWeapon;
			WeaponSpec spec = WeaponCatalog.Get(curWeapon);
			string allowedNote = lan.AllowedWeapons.Count == WeaponCatalog.All.Count ? "ALL 21 WEAPONS UNLOCKED" : lan.AllowedWeapons.Count + " WEAPONS ALLOWED IN THIS ROOM";
			var lnote = PhantomUI.Label(loadCard, "Note", allowedNote + (playing ? "  ·  LOADOUT LOCKED WHILE ALIVE" : ""), 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperRight);
			PhantomUI.Place(lnote.rectTransform, 1, 1, -28, -22, 620, 26);

			// Selected weapon showcase
			var sel = PhantomUI.Panel(loadCard, "Selected", PhantomTheme.Hex("0F0F13"), PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.6f), true, 2f);
			PhantomUI.Place(sel, 0, 1, 28, -64, 1084, 150);
			var sIcon = PhantomUI.Img(sel, "Icon", PhantomTheme.WeaponSprite(curWeapon), Color.white);
			PhantomUI.Place(sIcon.rectTransform, 0, 0.5f, 20, 0, 118, 118);
			sIcon.preserveAspect = true;
			var sName = PhantomUI.Label(sel, "Name", spec != null ? spec.Name.ToUpperInvariant() : curWeapon.ToUpperInvariant(), 36, PhantomTheme.Text, PhantomTheme.Title, TextAnchor.LowerLeft);
			PhantomUI.Place(sName.rectTransform, 0, 0.5f, 156, 16, 480, 44);
			var sSub = PhantomUI.Label(sel, "Sub", spec != null ? (spec.Category.ToUpperInvariant() + "  ·  " + PhantomUI.FireModeLabel(spec) + "  ·  " + Mathf.RoundToInt(spec.FireRate * 60f) + " RPM") : "", 20, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(sSub.rectTransform, 0, 0.5f, 158, -16, 500, 26);
			if (spec != null) {
				StatLine(sel, 640, 16, "DMG", Mathf.RoundToInt(spec.Damage).ToString());
				StatLine(sel, 772, 16, "MAG", spec.Magazine.ToString());
				StatLine(sel, 884, 16, "RLD", spec.ReloadTime.ToString("0.0") + "s");
				StatLine(sel, 996, 16, "RNG", Mathf.RoundToInt(spec.EffectiveRange) + "m");
			}

			// Weapon grid (scroll list of rows with buttons)
			var wscroll = PhantomUI.MakeScroll(loadCard, "WeaponList", 8f);
			PhantomUI.Place(wscroll.Root, 0, 1, 28, -228, 1084, 448);
			wscroll.Root.anchorMin = new Vector2(0, 1); wscroll.Root.anchorMax = new Vector2(1, 1);
			wscroll.Root.offsetMin = new Vector2(28, 0); wscroll.Root.offsetMax = new Vector2(-28, -228);
			wscroll.Root.sizeDelta = new Vector2(-56, 448);
			var allowed = lan.AllowedWeapons;
			bool canChange = !playing && !ended;
			foreach (var id in allowed) {
				WeaponSpec w = WeaponCatalog.Get(id);
				if (w == null) continue;
				bool isSel = id == curWeapon;
				var row = PhantomUI.Panel(wscroll.Content, "W_" + id, isSel ? PhantomTheme.Hex("22171A") : PhantomTheme.Hex("101014"), isSel ? PhantomTheme.Accent : PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Layout(row.gameObject, 78, 78);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(id), Color.white);
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 14, 0, 62, 62);
				ic.preserveAspect = true;
				var wn = PhantomUI.Label(row, "N", w.Name, 25, isSel ? PhantomTheme.Text : PhantomTheme.Text, PhantomTheme.Bold, TextAnchor.LowerLeft);
				PhantomUI.Place(wn.rectTransform, 0, 0.5f, 92, 11, 300, 32);
				var wd = PhantomUI.Label(row, "D", w.Category + "  ·  " + PhantomUI.FireModeLabel(w), 17, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(wd.rectTransform, 0, 0.5f, 92, -15, 320, 24);
				var ws = PhantomUI.Label(row, "S", Mathf.RoundToInt(w.Damage) + " DMG  ·  " + w.Magazine + "/" + w.MaxReserve + "  ·  " + (w.Pellets > 1 ? w.Pellets + " PELLETS  ·  " : "") + (w.IsBurst ? w.BurstCount + "-ROUND BURST  ·  " : "") + w.ReloadTime.ToString("0.0") + "s RELOAD", 18, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.MiddleRight);
				PhantomUI.Place(ws.rectTransform, 1, 0.5f, -128, 0, 560, 26);
				if (isSel) {
					var eq = PhantomUI.Label(row, "Eq", "EQUIPPED", 18, PhantomTheme.AccentSoft, PhantomTheme.Mono, TextAnchor.MiddleCenter);
					PhantomUI.Place(eq.rectTransform, 1, 0.5f, -20, 0, 110, 26);
				}
				else {
					string capturedId = id;
					var pick = PhantomUI.Button(row, "Pick", "SELECT", canChange ? ButtonKind.Secondary : ButtonKind.Ghost, delegate {
						if (!canChange) return;
						lan.ChangeWeapon(capturedId);
						PhantomSettings.LastWeapon = capturedId;
						PhantomSettings.Save();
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
				var rb = PhantomUI.Button(bar, "ReadyBtn", isReady ? "✓  READY — CANCEL" : "READY UP", isReady ? ButtonKind.Success : ButtonKind.Secondary, delegate {
					lan.SetReady(!(lan.Self != null && lan.Self.Ready));
					PhantomAudio.PlayAux("ui_press", 0.7f);
				}, 28);
				PhantomUI.Place((RectTransform)rb.transform, 1, 0.5f, lan.IsHost ? -380 : -24, 0, 340, 78);
			}
			if (lan.IsHost) {
				if (ended && dedicated) {
					var backLobby = PhantomUI.Button(bar, "ToLobby", "RETURN TO LOBBY", ButtonKind.Secondary, delegate { lan.BackToLobby(); }, 26);
					PhantomUI.Place((RectTransform)backLobby.transform, 1, 0.5f, -380, 0, 330, 78);
				}
				if (ended) {
					var again = PhantomUI.Button(bar, "Rematch", "REMATCH   ▸", ButtonKind.Primary, delegate { lan.Rematch(); }, 28);
					PhantomUI.Place((RectTransform)again.transform, 1, 0.5f, -24, 0, 330, 78);
				}
				else if (!playing) {
					var start = PhantomUI.Button(bar, "StartBtn", "START MATCH   ▸", ButtonKind.Primary, delegate {
						lan.StartMatch();
						PhantomAudio.PlayAux("ui_press", 0.8f);
					}, 28);
					PhantomUI.Place((RectTransform)start.transform, 1, 0.5f, -24, 0, 340, 78);
				}
			}
			if (playing && !lan.IsHost) {
				var leave = PhantomUI.Button(bar, "LeaveArena", "LEAVE MATCH", ButtonKind.Danger, delegate { LeaveLan(); }, 24);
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
						status.text = "<color=#EAC836>DEDICATED HOST MODE</color>  ·  this phone only serves the match. " + ready + "/" + present + " players ready.\nClients join from their own phones; the arena is not rendered here.";
					}
					else if (lan.IsHost) {
						status.text = present + " ghost" + (present == 1 ? "" : "s") + " in the room  ·  " + ready + "/" + present + " ready.\n<color=#8B8B92>Share the room code and LAN IP. Launch when everyone is ready.</color>";
					}
					else {
						status.text = (self != null && self.Ready ? "<color=#3FE08A>YOU ARE READY</color>" : "Pick your loadout and tap READY UP.") + "  ·  " + ready + "/" + present + " ready.\n<color=#8B8B92>Waiting for the host to start the match…</color>";
					}
				}
				else if (lan.Phase == "playing") {
					var sb = new System.Text.StringBuilder();
					if (lan.IsHost && lan.DedicatedHost) sb.Append("<color=#EAC836>DEDICATED HOST</color>  ·  MATCH LIVE  ·  time left " + Mathf.CeilToInt(lan.MatchEndsIn) + "s\n");
					else sb.Append("MATCH LIVE — entering arena…\n");
					if (!string.IsNullOrEmpty(lan.LastElimSummary) && Time.unscaledTime - lan.LastElimAt < 4f) sb.Append("<color=#FF645F>" + lan.LastElimSummary + "</color>");
					status.text = sb.ToString();
					Transform pc = content.Find("PlayersCard");
					if (pc != null) {
						Transform ln = pc.Find("LiveNote");
						if (ln != null) {
							var t = ln.GetComponent<Text>();
							if (t != null) t.text = "<color=#38E0F8>LIVE STANDINGS</color>\n" + StandingsText(lan, 3);
						}
					}
				}
				else if (lan.Phase == "ended") {
					status.text = "<color=#EAC836>MATCH ENDED</color>  ·  " + (lan.IsHost ? "Tap REMATCH to launch another match with the same squad." : "Waiting for the host to start a rematch…");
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
							t.text = "<color=#38E0F8>" + (lan.Phase == "ended" ? "FINAL STANDINGS" : "LIVE STANDINGS") + "</color>\n" + StandingsText(lan, n);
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
				sb.Append(p.Name).Append("  ").Append(p.Kills).Append("K / ").Append(p.Deaths).Append("D  ·  ").Append(p.Score).Append(" pts\n");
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
			Header("WEAPON CODEX", WeaponCatalog.All.Count + " WEAPONS  ·  AUTHORITATIVE STAT SHEET  ·  BALANCE USED BY THE LAN SERVER");
			var scroll = PhantomUI.MakeScroll(content, "CodexList", 8f);
			PhantomUI.Place(scroll.Root, 0, 1, 60, -178, 1800, 820);
			scroll.Root.anchorMin = new Vector2(0, 1); scroll.Root.anchorMax = new Vector2(1, 1);
			scroll.Root.offsetMin = new Vector2(60, 0); scroll.Root.offsetMax = new Vector2(-60, -178);
			// Header row
			var hdr = PhantomUI.Rect(scroll.Content, "HeaderRow");
			PhantomUI.Layout(hdr.gameObject, 40, 40);
			Headers(hdr, new[] { "WEAPON", "CLASS", "DMG", "MODE", "RPM", "MAG", "RESERVE", "RELOAD", "RANGE", "SPREAD", "TRAIT" }, new[] { 92f, 300f, 430f, 520f, 640f, 740f, 820f, 910f, 1010f, 1110f, 1230f });
			int idx = 0;
			foreach (var w in WeaponCatalog.All) {
				var row = PhantomUI.Panel(scroll.Content, "Row_" + w.Id, idx % 2 == 0 ? PhantomTheme.Hex("0F0F13") : PhantomTheme.Hex("121217"), PhantomTheme.SurfaceLine, true, 2f);
				PhantomUI.Layout(row.gameObject, 78, 78);
				var ic = PhantomUI.Img(row, "Icon", PhantomTheme.WeaponSprite(w.Id), Color.white);
				PhantomUI.Place(ic.rectTransform, 0, 0.5f, 12, 0, 62, 62);
				ic.preserveAspect = true;
				var nm = PhantomUI.Label(row, "Name", w.Name, 24, PhantomTheme.Text, PhantomTheme.Bold, TextAnchor.MiddleLeft);
				PhantomUI.Place(nm.rectTransform, 0, 0.5f, 86, 10, 220, 30);
				var idt = PhantomUI.Label(row, "Id", w.Id, 16, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.UpperLeft);
				PhantomUI.Place(idt.rectTransform, 0, 0.5f, 86, -18, 220, 22);
				Cell(row, 300, w.Category, PhantomTheme.Dim, 20);
				Cell(row, 430, Mathf.RoundToInt(w.Damage) + (w.Pellets > 1 ? "×" + w.Pellets : ""), PhantomTheme.Text, 24);
				Cell(row, 520, PhantomUI.FireModeLabel(w), w.IsBurst ? PhantomTheme.Yellow : (w.IsAutomatic ? PhantomTheme.Cyan : PhantomTheme.Dim), 21);
				Cell(row, 640, Mathf.RoundToInt(w.FireRate * 60f).ToString(), PhantomTheme.Text, 22);
				Cell(row, 740, w.Magazine.ToString(), PhantomTheme.Text, 22);
				Cell(row, 820, w.MaxReserve.ToString(), PhantomTheme.Dim, 22);
				Cell(row, 910, w.ReloadTime.ToString("0.0") + "s", PhantomTheme.Dim, 22);
				Cell(row, 1010, Mathf.RoundToInt(w.EffectiveRange) + "m", PhantomTheme.Dim, 22);
				Cell(row, 1110, w.SpreadDeg.ToString("0.0") + "°", PhantomTheme.Dim, 22);
				string trait = w.IsBurst ? w.BurstCount + "-round burst" : (w.Pellets > 1 ? w.Pellets + " pellets" : (w.Scoped ? "Scoped" : (w.MuzzleStyle == "suppressed" ? "Suppressed" : (w.MuzzleStyle == "energy" ? "Energy" : "Standard"))));
				Cell(row, 1230, trait, PhantomTheme.AccentSoft, 20);
				idx++;
			}
			var foot = PhantomUI.Label(content, "Foot", "Sniper = 2.0× headshot · torso 1.0× · arms 0.75× · legs 0.70×. Armor absorbs 50% of incoming damage until depleted. Headshots grant +25 bonus score.", 20, PhantomTheme.Faint, PhantomTheme.Body, TextAnchor.LowerLeft);
			PhantomUI.Place(foot.rectTransform, 0, 0, 66, 22, 1700, 28);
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
			Header("SETTINGS", "AUDIO  ·  CONTROLS  ·  PERFORMANCE  ·  SAVED ON THIS DEVICE");
			var card = PhantomUI.Panel(content, "Card", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 0.5f, 0.5f, 0, -12, 1240, 820);

			// AUDIO
			SectionLabel(card, "AUDIO", 0, 30);
			SliderRow(card, "MASTER VOLUME", 0, 72, PhantomSettings.MasterVolume, delegate(float v) { PhantomSettings.MasterVolume = v; PhantomAudio.ApplyListenerVolume(); }, out masterVal, false);
			SliderRow(card, "MUSIC VOLUME", 0, 164, PhantomSettings.MusicVolume, delegate(float v) { PhantomSettings.MusicVolume = v; }, out musicVal, true);
			SliderRow(card, "SFX VOLUME", 0, 256, PhantomSettings.SfxVolume, delegate(float v) { PhantomSettings.SfxVolume = v; PhantomAudio.PlayAux("ui_click", 0.6f); }, out sfxVal, true);
			SliderRow(card, "AIM SENSITIVITY", 0, 348, PhantomSettings.Sensitivity, delegate(float v) { PhantomSettings.Sensitivity = v; }, out sensVal, false, 3f);

			// CONTROLS
			SectionLabel(card, "CONTROLS", 0, 460);
			var tInv = PhantomUI.ToggleButton(card, "InvertY", "INVERT Y", PhantomSettings.InvertY, delegate(bool v) { PhantomSettings.InvertY = v; }, 300, 62);
			PhantomUI.Place((RectTransform)tInv.transform, 0, 1, 44, -492, 300, 62);
			var tVib = PhantomUI.ToggleButton(card, "Vibration", "VIBRATION", PhantomSettings.Vibration, delegate(bool v) { PhantomSettings.Vibration = v; }, 300, 62);
			PhantomUI.Place((RectTransform)tVib.transform, 0, 1, 364, -492, 300, 62);
			var nameL = PhantomUI.Label(card, "NameL", "CALLSIGN", 19, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft);
			PhantomUI.Place(nameL.rectTransform, 0, 1, 690, -464, 200, 24);
			var nameIn = PhantomUI.Input(card, "NameIn", PhantomSettings.PlayerName, "Phantom-123", 26);
			PhantomUI.Place((RectTransform)nameIn.transform, 0, 1, 690, -494, 460, 62);
			nameIn.characterLimit = 16;
			nameIn.onValueChanged.AddListener(delegate(string v) { PhantomSettings.PlayerName = v; });

			// PERFORMANCE (right column)
			SectionLabel(card, "PERFORMANCE", 620, 30);
			var tLow = PhantomUI.ToggleButton(card, "LowEnd", "LOW-END MODE", PhantomSettings.LowEnd, delegate(bool v) { PhantomSettings.LowEnd = v; ApplyQuality(); }, 340, 62);
			PhantomUI.Place((RectTransform)tLow.transform, 0, 1, 664, -62, 340, 62);
			var tFps = PhantomUI.ToggleButton(card, "ShowFps", "FPS COUNTER", PhantomSettings.ShowFps, delegate(bool v) { PhantomSettings.ShowFps = v; }, 340, 62);
			PhantomUI.Place((RectTransform)tFps.transform, 0, 1, 664, -138, 340, 62);
			var perf = PhantomUI.Label(card, "PerfInfo",
				"PHANTOM EDITION taps a single tap to fire, drag on the right half to aim and the virtual stick on the left to move in LAN matches.\n\n" +
				"<color=#38E0F8>SINGLE PLAYER</color> keeps the original AR camera + gyroscope controls. Hold the fire button or tap it to shoot.\n\n" +
				"<color=#38E0F8>LOW-END MODE</color> limits LAN snapshots to 8 Hz, reduces particles and disables the first-person gun model wobble / muzzle sprite. Toggle it on older phones.",
				21, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Place(perf.rectTransform, 0, 1, 664, -226, 520, 250);

			SectionLabel(card, "ABOUT", 620, 500);
			var about = PhantomUI.Label(card, "About",
				"ShootAR — Phantom Edition  v" + PhantomSettings.Version + "\n" +
				"Built on the original ShootAR 0.5.1 by JohnSquared.\n" +
				"Phantom UI, LAN networking, weapons and audio are original additions.\n\n" +
				"Unity " + Application.unityVersion + "  ·  " + SystemInfo.deviceModel + "\n" +
				"Screen " + Screen.width + "×" + Screen.height + "  ·  " + SystemInfo.processorType,
				20, PhantomTheme.Dim, PhantomTheme.Mono, TextAnchor.UpperLeft, true);
			PhantomUI.Place(about.rectTransform, 0, 1, 664, -534, 530, 150);

			var reset = PhantomUI.Button(card, "Reset", "RESET DEFAULTS", ButtonKind.Danger, delegate {
				PhantomSettings.MasterVolume = 1f; PhantomSettings.MusicVolume = 0.7f; PhantomSettings.SfxVolume = 1f;
				PhantomSettings.Sensitivity = 1f; PhantomSettings.InvertY = false; PhantomSettings.LowEnd = false;
				PhantomSettings.Vibration = true; PhantomSettings.ShowFps = false; PhantomSettings.Muted = false;
				ApplyQuality(); PhantomAudio.ApplyListenerVolume(); Rebuild();
			}, 24);
			PhantomUI.Place((RectTransform)reset.transform, 0, 0, 44, 40, 320, 70);
			var done = PhantomUI.Button(card, "Done", "SAVE & CLOSE", ButtonKind.Primary, delegate { PhantomSettings.Save(); Switch("home"); }, 28);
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
			Header("CREDITS", "SHOOTAR — PHANTOM EDITION");
			Sprite logo = PhantomTheme.ImageSprite("UI/logo");
			if (logo != null) {
				var img = PhantomUI.Img(content, "Logo", logo, Color.white);
				PhantomUI.Place(img.rectTransform, 0, 1, 80, -200, 340, 340);
				img.preserveAspect = true;
			}
			var card = PhantomUI.Panel(content, "Card", PhantomTheme.WithAlpha(PhantomTheme.Surface, 0.94f), PhantomTheme.SurfaceLine, false, 2f);
			PhantomUI.Place(card, 0, 1, 470, -180, 1360, 760);
			var t = PhantomUI.Label(card, "Body",
				"<color=#E7E7EA><size=34>ORIGINAL GAME</size></color>\n" +
				"ShootAR 0.5.1 — created by JohnSquared. Single-player AR defence, camera pass-through, gyroscope aiming, enemies, capsules and scoring are preserved from the original project.\n\n" +
				"<color=#E7E7EA><size=34>PHANTOM EDITION</size></color>\n" +
				"Phantom-style interface, 21-weapon arsenal, authoritative LAN multiplayer, procedural first-person view models, runtime audio engine, single-player weapon/HUD overhaul, Android build automation and documentation.\n\n" +
				"<color=#38E0F8>ART & LOGO</color>  Phantom ghost mark supplied by the project owner. All app icons, weapon icons, splash art and generated textures are derived from that mark.\n" +
				"<color=#38E0F8>SOUND</color>  Every gunshot, foley effect and both music loops were synthesised from scratch with numpy for this edition (CC0). See Assets/Sounds/SOUND_CREDITS.md.\n" +
				"<color=#38E0F8>FONTS</color>  Tektur, Chakra Petch and JetBrains Mono — licensed under the SIL Open Font License 1.1; license texts ship in Assets/Resources/Fonts.\n" +
				"<color=#38E0F8>NETWORKING</color>  Custom RFC 6455 WebSocket server/client and UDP discovery written for LAN play. No internet service, account, or third-party SDK is required.",
				24, PhantomTheme.Dim, PhantomTheme.Body, TextAnchor.UpperLeft, true);
			PhantomUI.Stretch(t.rectTransform, 36, 36, 30, 30);
			var v = PhantomUI.Label(content, "V", "VERSION " + PhantomSettings.Version + "  ·  UNITY " + Application.unityVersion, 20, PhantomTheme.Faint, PhantomTheme.Mono, TextAnchor.LowerLeft);
			PhantomUI.Place(v.rectTransform, 0, 0, 84, 30, 900, 28);
		}
	}
}
