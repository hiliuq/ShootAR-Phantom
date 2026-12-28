using System.Collections.Generic;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>Phantom design tokens: colours, fonts, runtime sprites.</summary>
	public static class PhantomTheme
	{
		// Legacy aliases mapped onto the PHANTOM neutral palette (no red/orange/purple/cyan/yellow).
		public static readonly Color Bg = Hex("070708");
		public static readonly Color Surface = Hex("121215");
		public static readonly Color SurfaceRaised = Hex("16161A");
		public static readonly Color SurfaceLine = Hex("222227");
		public static readonly Color Text = Hex("E7E7EA");
		public static readonly Color Dim = Hex("8B8B92");
		public static readonly Color Faint = Hex("5D5D64");
		public static readonly Color Accent = Hex("EDEDED");
		public static readonly Color AccentSoft = Hex("C9C9CF");
		public static readonly Color AccentDark = Hex("16161A");
		public static readonly Color Cyan = Hex("C9C9CF");
		public static readonly Color Yellow = Hex("F7BC50");
		public static readonly Color Purple = Hex("EDEDED");
		public static readonly Color Green = Hex("66DA85");
		public static readonly Color Danger = Hex("FF645F");
		public static readonly Color Armor = Hex("F7BC50");

		// Exact PHANTOM web UI tokens (from PHANTOM.mhtml / ph4nt0m.lol)
		public static readonly Color PhBg = Hex("070708");
		public static readonly Color PhSurfaceTray = Hex("0A0A0C");
		public static readonly Color PhSurface1 = Hex("0D0D10");
		public static readonly Color PhSurface2 = Hex("0F0F12");
		public static readonly Color PhSurface3 = Hex("121215");
		public static readonly Color PhSurface4 = Hex("16161A");
		public static readonly Color PhSurface5 = Hex("1C1C20");
		public static readonly Color PhLine1 = Hex("16161A");
		public static readonly Color PhLine2 = Hex("1F1F24");
		public static readonly Color PhLine3 = Hex("222227");
		public static readonly Color PhLine4 = Hex("2A2A30");
		public static readonly Color PhText1 = Hex("F2F2F3");
		public static readonly Color PhText2 = Hex("E7E7EA");
		public static readonly Color PhText3 = Hex("C9C9CF");
		public static readonly Color PhText4 = Hex("A9A9B0");
		public static readonly Color PhText5 = Hex("8B8B92");
		public static readonly Color PhText6 = Hex("6A6A72");
		public static readonly Color PhText7 = Hex("5D5D64");
		public static readonly Color PhText8 = Hex("4A4A52");
		public static readonly Color PhAccent = Hex("EDEDED");
		public static readonly Color PhAccentInk = Hex("0B0B0C");
		public static readonly Color PhOk = Hex("66DA85");
		public static readonly Color PhWarn = Hex("F7BC50");
		public static readonly Color PhWarnInk = Hex("15120A");
		public static readonly Color PhBad = Hex("FF645F");
		public static readonly Color PhBadText = Hex("FF948C");
		public static readonly Color PhDangerFill = Hex("E23439");
		public static readonly Color PhScanline = new Color(1f, 1f, 1f, 0.025f);

		public static Sprite PhantomLogo { get { return ImageSprite("UI/phantom_logo"); } }

		public static Color Hex(string hex, float alpha = 1f) {
			hex = hex.TrimStart('#');
			var c = new Color(
				int.Parse(hex.Substring(0, 2), System.Globalization.NumberStyles.HexNumber) / 255f,
				int.Parse(hex.Substring(2, 2), System.Globalization.NumberStyles.HexNumber) / 255f,
				int.Parse(hex.Substring(4, 2), System.Globalization.NumberStyles.HexNumber) / 255f,
				alpha);
			return c;
		}

		public static Color WithAlpha(Color c, float a) { c.a = a; return c; }

		private static Font fontTitle, fontDisplay, fontBody, fontBold, fontMono;

		/// <summary>Display face (Tektur when usable, otherwise Chakra Petch Bold).</summary>
		public static Font Title {
			get {
				if (fontTitle == null) {
					Font tektur = Resources.Load<Font>("Fonts/Tektur");
					if (tektur != null) {
						try { if (tektur.HasCharacter('A')) fontTitle = tektur; }
						catch (System.Exception) { fontTitle = null; }
					}
					if (fontTitle == null) fontTitle = Display;
				}
				return fontTitle;
			}
		}

		public static Font Display {
			get { if (fontDisplay == null) fontDisplay = Load("Fonts/ChakraPetch-Bold"); return fontDisplay; }
		}
		public static Font Bold {
			get { if (fontBold == null) fontBold = Load("Fonts/ChakraPetch-SemiBold"); return fontBold; }
		}
		public static Font Body {
			get { if (fontBody == null) fontBody = Load("Fonts/ChakraPetch-Medium"); return fontBody; }
		}
		public static Font Mono {
			get { if (fontMono == null) fontMono = Load("Fonts/JetBrainsMono-Regular"); return fontMono; }
		}

		private static Font Load(string path) {
			Font f = Resources.Load<Font>(path);
			if (f == null) {
				Debug.LogWarning("[Phantom] Missing font " + path + ", falling back to builtin Arial");
				f = Resources.GetBuiltinResource<Font>("Arial.ttf");
			}
			return f;
		}

		// ---- Runtime sprites (cached, generated in memory; no importer setup needed) ----
		private static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>();

		public static Sprite Solid { get { return GetSprite("solid", 8, 8, 0, 0, true); } }
		public static Sprite Cut { get { return GetSprite("cut", 64, 64, 14, 24, true); } }
		public static Sprite CutSmall { get { return GetSprite("cut_small", 40, 40, 8, 14, true); } }
		public static Sprite Circle { get { return GetSprite("circle", 64, 64, 0, 0, false); } }
		public static Sprite Glow { get { return GetSprite("glow", 128, 128, 0, 0, false); } }
		public static Sprite GradientUp { get { return GetGradient("grad_up", true); } }
		public static Sprite GradientDown { get { return GetGradient("grad_down", false); } }

		/// <summary>Loads a PNG from Resources and wraps it as a Sprite (with caching).</summary>
		public static Sprite ImageSprite(string resourcePath) {
			if (string.IsNullOrEmpty(resourcePath)) return null;
			Sprite s;
			if (sprites.TryGetValue("img:" + resourcePath, out s)) return s;
			Texture2D tex = Resources.Load<Texture2D>(resourcePath);
			if (tex == null) return null;
			s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
			sprites["img:" + resourcePath] = s;
			return s;
		}

		public static Sprite WeaponSprite(string weaponId) { return ImageSprite("UI/WeaponIcons/" + weaponId); }

		private static Sprite GetGradient(string key, bool up) {
			Sprite s;
			if (sprites.TryGetValue(key, out s)) return s;
			const int h = 64;
			var tex = new Texture2D(4, h, TextureFormat.RGBA32, false);
			tex.wrapMode = TextureWrapMode.Clamp;
			tex.filterMode = FilterMode.Bilinear;
			var px = new Color[4 * h];
			for (int y = 0; y < h; y++) {
				float t = y / (float)(h - 1);
				float a = up ? t * t : (1f - t) * (1f - t);
				for (int x = 0; x < 4; x++) px[y * 4 + x] = new Color(1f, 1f, 1f, a);
			}
			tex.SetPixels(px); tex.Apply();
			s = Sprite.Create(tex, new Rect(0, 0, 4, h), new Vector2(0.5f, 0.5f), 100f);
			sprites[key] = s;
			return s;
		}

		private static Sprite GetSprite(string key, int w, int h, int cut, int border, bool cutShape) {
			Sprite s;
			if (sprites.TryGetValue(key, out s)) return s;
			var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
			tex.wrapMode = cut > 0 ? TextureWrapMode.Clamp : TextureWrapMode.Clamp;
			tex.filterMode = FilterMode.Bilinear;
			var px = new Color[w * h];
			float cx = (w - 1) * 0.5f, cy = (h - 1) * 0.5f;
			for (int y = 0; y < h; y++) {
				for (int x = 0; x < w; x++) {
					float a = 1f;
					if (cut > 0) {
						int dxL = x, dxR = w - 1 - x, dyB = y, dyT = h - 1 - y;
						if (dxL + dyB < cut || dxR + dyB < cut || dxL + dyT < cut || dxR + dyT < cut) a = 0f;
					}
					else if (key == "circle" || key == "glow") {
						float dx = (x - cx) / cx, dy = (y - cy) / cy;
						float d = Mathf.Sqrt(dx * dx + dy * dy);
						if (key == "circle") a = Mathf.Clamp01((1f - d) * cx);
						else { a = Mathf.Clamp01(1f - d); a = a * a; }
					}
					px[y * w + x] = new Color(1f, 1f, 1f, a);
				}
			}
			tex.SetPixels(px); tex.Apply();
			if (border > 0)
				s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(border, border, border, border));
			else
				s = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
			s.name = key;
			sprites[key] = s;
			return s;
		}
	}

	/// <summary>Persistent player preferences (PlayerPrefs backed).</summary>
	public static class PhantomSettings
	{
		public const string Version = "0.6.0";

		public static float MasterVolume {
			get { return PlayerPrefs.GetFloat("phantom.master", 1f); }
			set { PlayerPrefs.SetFloat("phantom.master", Mathf.Clamp01(value)); }
		}
		public static float MusicVolume {
			get { return PlayerPrefs.GetFloat("phantom.music", 0.7f); }
			set { PlayerPrefs.SetFloat("phantom.music", Mathf.Clamp01(value)); }
		}
		public static float SfxVolume {
			get { return PlayerPrefs.GetFloat("phantom.sfx", 1f); }
			set { PlayerPrefs.SetFloat("phantom.sfx", Mathf.Clamp01(value)); }
		}
		public static float Sensitivity {
			get { return PlayerPrefs.GetFloat("phantom.sensitivity", 1f); }
			set { PlayerPrefs.SetFloat("phantom.sensitivity", Mathf.Clamp(value, 0.25f, 3f)); }
		}
		public static bool InvertY {
			get { return PlayerPrefs.GetInt("phantom.inverty", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.inverty", value ? 1 : 0); }
		}
		public static bool LowEnd {
			get { return PlayerPrefs.GetInt("phantom.lowend", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.lowend", value ? 1 : 0); }
		}
		public static bool Vibration {
			get { return PlayerPrefs.GetInt("phantom.vibrate", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.vibrate", value ? 1 : 0); }
		}
		public static bool ShowFps {
			get { return PlayerPrefs.GetInt("phantom.fps", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.fps", value ? 1 : 0); }
		}
		public static bool Muted {
			get { return PlayerPrefs.GetInt("phantom.muted", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.muted", value ? 1 : 0); }
		}
		public static bool ShakeReload {
			get { return PlayerPrefs.GetInt("phantom.shakereload", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.shakereload", value ? 1 : 0); }
		}
		public static bool Compass {
			get { return PlayerPrefs.GetInt("phantom.compass", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.compass", value ? 1 : 0); }
		}
		public static bool Pdr {
			get { return PlayerPrefs.GetInt("phantom.pdr", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.pdr", value ? 1 : 0); }
		}
		public static bool Gps {
			get { return PlayerPrefs.GetInt("phantom.gps", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.gps", value ? 1 : 0); }
		}
		public static bool Torch {
			get { return PlayerPrefs.GetInt("phantom.torch", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.torch", value ? 1 : 0); }
		}
		public static bool DebugHitboxes {
			get { return PlayerPrefs.GetInt("phantom.debughitboxes", 0) == 1; }
			set { PlayerPrefs.SetInt("phantom.debughitboxes", value ? 1 : 0); }
		}
		public static bool AimAssist {
			get { return PlayerPrefs.GetInt("phantom.aimassist", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.aimassist", value ? 1 : 0); }
		}
		public static float ArAnchorYaw {
			get { return PlayerPrefs.GetFloat("phantom.aranchoryaw", 0f); }
			set { PlayerPrefs.SetFloat("phantom.aranchoryaw", value); }
		}
		public static string PlayerName {
			get {
				string n = PlayerPrefs.GetString("phantom.name", "");
				if (string.IsNullOrEmpty(n)) {
					n = "Phantom-" + Random.Range(100, 999);
					PlayerPrefs.SetString("phantom.name", n);
				}
				return n;
			}
			set {
				string clean = Net.NetProtocol.SanitizeName(value, "Phantom");
				PlayerPrefs.SetString("phantom.name", clean);
			}
		}
		public static string LastHost {
			get { return PlayerPrefs.GetString("phantom.lasthost", "127.0.0.1"); }
			set { PlayerPrefs.SetString("phantom.lasthost", value ?? "127.0.0.1"); }
		}
		public static bool HighRefresh {
			get { return PlayerPrefs.GetInt("phantom.highrefresh", 1) == 1; }
			set { PlayerPrefs.SetInt("phantom.highrefresh", value ? 1 : 0); }
		}

		private static int displayHz = -1;
		/// <summary>Current display refresh rate in Hz (0 when unknown).</summary>
		public static int DisplayHz {
			get {
				if (displayHz < 0) {
					displayHz = 0;
					try {
						float v = (float)Screen.currentResolution.refreshRateRatio.value;
						if (v > 0f) displayHz = Mathf.RoundToInt(v);
					} catch (System.Exception) { }
				}
				return displayHz;
			}
		}

		/// <summary>Central frame-rate policy: LowEnd 30, else 60, or up to 120 on high-refresh panels.</summary>
		public static void ApplyFrameRate() {
			if (LowEnd) {
				QualitySettings.vSyncCount = 0;
				Application.targetFrameRate = 30;
				return;
			}
			int hz = DisplayHz;
			if (HighRefresh && hz >= 89) {
				QualitySettings.vSyncCount = 0;
				Application.targetFrameRate = Mathf.Min(120, hz);
				return;
			}
			QualitySettings.vSyncCount = 1;
			Application.targetFrameRate = 60;
		}

		public static string LastWeapon {
			get { return PlayerPrefs.GetString("phantom.lastweapon", "standard_pistol"); }
			set { PlayerPrefs.SetString("phantom.lastweapon", value ?? "standard_pistol"); }
		}
		public static void Save() { PlayerPrefs.Save(); }
	}
}
