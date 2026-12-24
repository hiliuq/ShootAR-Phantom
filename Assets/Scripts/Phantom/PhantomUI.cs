using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	public enum ButtonKind { Primary, Secondary, Ghost, Danger, Cyan, Success }

	/// <summary>Tiny hover/press feedback + click sound for Phantom buttons.</summary>
	public class PhantomButtonFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler {
		public float hoverScale = 1.03f;
		private float target = 1f;
		private Vector3 baseScale = Vector3.one;
		private bool hovered;
		private void Start() { baseScale = transform.localScale; }
		private void OnDisable() { transform.localScale = baseScale; hovered = false; target = 1f; }
		public void OnPointerEnter(PointerEventData e) { hovered = true; target = hoverScale; }
		public void OnPointerExit(PointerEventData e) { hovered = false; target = 1f; }
		public void OnPointerDown(PointerEventData e) { target = 0.96f; }
		public void OnPointerUp(PointerEventData e) { target = hovered ? hoverScale : 1f; }
		private void Update() {
			float s = Mathf.MoveTowards(transform.localScale.x / Mathf.Max(0.001f, baseScale.x), target, Time.unscaledDeltaTime * 10f);
			transform.localScale = baseScale * s;
		}
	}

	/// <summary>Runtime UGUI construction helpers with the Phantom cut-corner look.</summary>
	public static class PhantomUI
	{
		public const float RefW = 1920f;
		public const float RefH = 1080f;

		// ---- Rect helpers ----
		public static RectTransform Rect(Transform parent, string name) {
			var go = new GameObject(name, typeof(RectTransform));
			var rt = (RectTransform)go.transform;
			rt.SetParent(parent, false);
			return rt;
		}

		public static RectTransform Rect(Transform parent, string name, RectTransform template) {
			var go = new GameObject(name, typeof(RectTransform));
			var rt = (RectTransform)go.transform;
			rt.SetParent(parent, false);
			if (template != null) {
				rt.anchorMin = template.anchorMin; rt.anchorMax = template.anchorMax;
				rt.pivot = template.pivot; rt.anchoredPosition = template.anchoredPosition;
				rt.sizeDelta = template.sizeDelta;
			}
			return rt;
		}

		public static void Stretch(RectTransform rt, float left = 0, float right = 0, float top = 0, float bottom = 0) {
			rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 1);
			rt.offsetMin = new Vector2(left, bottom); rt.offsetMax = new Vector2(-right, -top);
		}

		/// <summary>Anchor at normalized point (ax, ay) with the same pivot; px/py offset; w/h size.</summary>
		public static void Place(RectTransform rt, float ax, float ay, float px, float py, float w, float h) {
			rt.anchorMin = new Vector2(ax, ay); rt.anchorMax = new Vector2(ax, ay);
			rt.pivot = new Vector2(ax, ay);
			rt.anchoredPosition = new Vector2(px, py);
			rt.sizeDelta = new Vector2(w, h);
		}

		public static void Center(RectTransform rt, float cx, float cy, float w, float h) { Place(rt, 0.5f, 0.5f, cx, cy, w, h); }

		// ---- Canvas ----
		public static void EnsureEventSystem() {
			var existing = UnityEngine.Object.FindObjectOfType<EventSystem>();
			if (existing != null) {
				if (EventSystem.current == null) EventSystem.current = existing;
				return;
			}
			var es = new GameObject("PhantomEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
			UnityEngine.Object.DontDestroyOnLoad(es);
			EventSystem.current = es.GetComponent<EventSystem>();
		}

		public static Canvas NewCanvas(Transform parent, string name, int sortOrder, float match = 0.5f) {
			var go = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
			go.transform.SetParent(parent, false);
			var c = go.GetComponent<Canvas>();
			c.renderMode = RenderMode.ScreenSpaceOverlay;
			c.sortingOrder = sortOrder;
			c.pixelPerfect = false;
			var scaler = go.GetComponent<CanvasScaler>();
			scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
			scaler.referenceResolution = new Vector2(RefW, RefH);
			scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
			scaler.matchWidthOrHeight = match;
			EnsureEventSystem();
			return c;
		}

		// ---- Basic graphics ----
		public static Image Img(Transform parent, string name, Sprite sprite, Color color, bool raycast = false) {
			var rt = Rect(parent, name);
			var img = rt.gameObject.AddComponent<Image>();
			img.sprite = sprite;
			img.color = color;
			img.raycastTarget = raycast;
			if (sprite != null && sprite.border.sqrMagnitude > 0.01f) img.type = Image.Type.Sliced;
			return img;
		}

		public static Image StretchImg(Transform parent, string name, Sprite sprite, Color color, bool raycast = false) {
			var img = Img(parent, name, sprite, color, raycast);
			Stretch(img.rectTransform);
			return img;
		}

		/// <summary>Subtle diagonal accent stripe backdrop (runtime-only decorative layer).</summary>
		public static RectTransform Background(Transform parent, bool withLogoWatermark = true) {
			var root = Rect(parent, "Background");
			Stretch(root);
			var baseImg = StretchImg(root, "Base", PhantomTheme.Solid, PhantomTheme.Bg, true);
			baseImg.raycastTarget = true;
			Sprite bg = PhantomTheme.ImageSprite("UI/splash_bg");
			if (bg != null) {
				var splash = StretchImg(root, "SplashArt", PhantomTheme.Solid, Color.white);
				splash.sprite = bg;
				splash.color = new Color(0.55f, 0.55f, 0.6f, 0.22f);
				splash.preserveAspect = false;
				splash.raycastTarget = false;
			}
			var topGlow = StretchImg(root, "TopGlow", PhantomTheme.GradientDown, PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.10f));
			topGlow.raycastTarget = false;
			var bottomShade = StretchImg(root, "BottomShade", PhantomTheme.GradientDown, new Color(0, 0, 0, 0.55f));
			bottomShade.raycastTarget = false;
			if (withLogoWatermark) {
				Sprite mark = PhantomTheme.ImageSprite("UI/logo_dark");
				if (mark != null) {
					var wm = Img(root, "Watermark", mark, new Color(1f, 1f, 1f, 0.045f));
					Place(wm.rectTransform, 1f, 0.5f, -40f, 0f, 760f, 760f);
					wm.preserveAspect = true;
				}
			}
			// Bottom hazard line.
			var line = Img(root, "AccentLine", PhantomTheme.Solid, PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.85f));
			Place(line.rectTransform, 0f, 0f, 0f, 0f, 0f, 4f);
			line.rectTransform.anchorMin = new Vector2(0f, 0f); line.rectTransform.anchorMax = new Vector2(0f, 0f);
			line.rectTransform.sizeDelta = new Vector2(280f, 4f);
			return root;
		}

		/// <summary>Cut-corner panel: border layer + inner fill layer. Children added later render on top.</summary>
		public static RectTransform Panel(Transform parent, string name, Color fill, Color border, bool small = false, float borderWidth = 2f) {
			var root = Rect(parent, name);
			var b = Img(root, "Border", small ? PhantomTheme.CutSmall : PhantomTheme.Cut, border);
			Stretch(b.rectTransform);
			var f = Img(root, "Fill", small ? PhantomTheme.CutSmall : PhantomTheme.Cut, fill);
			Stretch(f.rectTransform, borderWidth, borderWidth, borderWidth, borderWidth);
			// The fill is the pointer hit target: Button / InputField / Slider on `root` receive bubbled events.
			f.raycastTarget = true;
			return root;
		}

		public static RectTransform Panel(Transform parent, string name, Color fill, bool small = false) {
			return Panel(parent, name, fill, PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.55f), small, 2f);
		}

		public static Text Label(Transform parent, string name, string text, int size, Color color, Font font = null, TextAnchor align = TextAnchor.MiddleLeft, bool wrap = false) {
			var rt = Rect(parent, name);
			var t = rt.gameObject.AddComponent<Text>();
			t.font = font ?? PhantomTheme.Body;
			t.fontSize = size;
			t.color = color;
			t.text = text;
			t.alignment = align;
			t.supportRichText = true;
			t.horizontalOverflow = wrap ? HorizontalWrapMode.Wrap : HorizontalWrapMode.Overflow;
			t.verticalOverflow = VerticalWrapMode.Overflow;
			t.raycastTarget = false;
			return t;
		}

		public static Button Button(Transform parent, string name, string label, ButtonKind kind, Action onClick, int fontSize = 26) {
			Color bg, border, fg;
			ButtonColors(kind, out bg, out border, out fg);
			var root = Panel(parent, name, bg, border, false, 2f);
			var btn = root.gameObject.AddComponent<Button>();
			btn.transition = Selectable.Transition.ColorTint;
			var cb = btn.colors;
			cb.normalColor = Color.white;
			cb.highlightedColor = new Color(1f, 1f, 1f, 1f);
			cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f);
			cb.selectedColor = Color.white;
			cb.disabledColor = new Color(0.45f, 0.45f, 0.45f, 0.6f);
			cb.fadeDuration = 0.06f;
			cb.colorMultiplier = 1.2f;
			btn.colors = cb;
			Transform fillT = root.Find("Fill");
			btn.targetGraphic = fillT != null ? fillT.GetComponent<Image>() : root.GetComponentInChildren<Image>();
			var text = Label(root, "Label", label, fontSize, fg, PhantomTheme.Bold, TextAnchor.MiddleCenter, false);
			Stretch(text.rectTransform, 10, 10, 2, 2);
			// Accent tick on the left for the primary button.
			if (kind == ButtonKind.Primary) {
				var tick = Img(root, "Tick", PhantomTheme.Solid, Color.white);
				tick.rectTransform.anchorMin = new Vector2(0, 0); tick.rectTransform.anchorMax = new Vector2(0, 1);
				tick.rectTransform.pivot = new Vector2(0, 0.5f);
				tick.rectTransform.offsetMin = new Vector2(0, 0); tick.rectTransform.offsetMax = new Vector2(8, 0);
			}
			root.gameObject.AddComponent<PhantomButtonFx>();
			btn.onClick.AddListener(delegate {
				PhantomAudio.PlayUi("ui_click");
				if (onClick != null) onClick();
			});
			return btn;
		}

		public static void ButtonColors(ButtonKind kind, out Color bg, out Color border, out Color fg) {
			switch (kind) {
				case ButtonKind.Primary: bg = PhantomTheme.Accent; border = PhantomTheme.AccentSoft; fg = Color.white; break;
				case ButtonKind.Danger: bg = PhantomTheme.Hex("2A1112"); border = PhantomTheme.Danger; fg = PhantomTheme.Danger; break;
				case ButtonKind.Cyan: bg = PhantomTheme.Hex("10262B"); border = PhantomTheme.Cyan; fg = PhantomTheme.Cyan; break;
				case ButtonKind.Success: bg = PhantomTheme.Hex("10261B"); border = PhantomTheme.Green; fg = PhantomTheme.Green; break;
				case ButtonKind.Ghost: bg = new Color(1f, 1f, 1f, 0.035f); border = PhantomTheme.SurfaceLine; fg = PhantomTheme.Dim; break;
				default: bg = PhantomTheme.SurfaceRaised; border = PhantomTheme.Hex("3A3A44"); fg = PhantomTheme.Text; break;
			}
		}

		public static Text ButtonLabel(Button btn) {
			if (btn == null) return null;
			Transform t = btn.transform.Find("Label");
			return t != null ? t.GetComponent<Text>() : btn.GetComponentInChildren<Text>();
		}

		public static void SetButtonEnabled(Button btn, bool enabled) {
			if (btn == null) return;
			btn.interactable = enabled;
			if (btn.targetGraphic != null) btn.targetGraphic.color = enabled ? Color.white : new Color(0.5f, 0.5f, 0.5f, 0.75f);
		}

		public static void SetButtonLabel(Button btn, string text) {
			var t = ButtonLabel(btn);
			if (t != null) t.text = text;
		}

		public static void SetButtonKind(Button btn, ButtonKind kind) {
			if (btn == null) return;
			Color bg, border, fg;
			ButtonColors(kind, out bg, out border, out fg);
			Transform b = btn.transform.Find("Border"), f = btn.transform.Find("Fill"), l = btn.transform.Find("Label");
			if (b != null) b.GetComponent<Image>().color = border;
			if (f != null) f.GetComponent<Image>().color = bg;
			if (l != null) l.GetComponent<Text>().color = fg;
		}

		// ---- Inputs ----
		public static InputField Input(Transform parent, string name, string value, string placeholder, int fontSize = 24) {
			var root = Panel(parent, name, PhantomTheme.Hex("0D0D10"), PhantomTheme.SurfaceLine, false, 2f);
			var textRt = Rect(root, "Text");
			Stretch(textRt, 18, 18, 4, 4);
			var text = textRt.gameObject.AddComponent<Text>();
			text.font = PhantomTheme.Body; text.fontSize = fontSize; text.color = PhantomTheme.Text;
			text.alignment = TextAnchor.MiddleLeft; text.supportRichText = false;
			text.horizontalOverflow = HorizontalWrapMode.Overflow; text.verticalOverflow = VerticalWrapMode.Truncate;
			var phRt = Rect(root, "Placeholder");
			Stretch(phRt, 18, 18, 4, 4);
			var ph = phRt.gameObject.AddComponent<Text>();
			ph.font = PhantomTheme.Body; ph.fontSize = fontSize; ph.color = PhantomTheme.Faint; ph.fontStyle = FontStyle.Italic;
			ph.alignment = TextAnchor.MiddleLeft; ph.text = placeholder ?? ""; ph.supportRichText = false;
			var field = root.gameObject.AddComponent<InputField>();
			Transform fillT = root.Find("Fill");
			field.textComponent = text; field.placeholder = ph; field.text = value ?? ""; field.targetGraphic = fillT != null ? fillT.GetComponent<Image>() : root.GetComponentInChildren<Image>();
			field.characterLimit = 32; field.customCaretColor = true; field.caretColor = PhantomTheme.AccentSoft; field.selectionColor = PhantomTheme.WithAlpha(PhantomTheme.Accent, 0.45f);
			return field;
		}

		public static Slider Slider(Transform parent, string name, float min, float max, float value, Action<float> onChange) {
			var root = Rect(parent, name);
			var bg = Img(root, "Track", PhantomTheme.Solid, PhantomTheme.Hex("2A2A32"), true);
			bg.rectTransform.anchorMin = new Vector2(0, 0.5f); bg.rectTransform.anchorMax = new Vector2(1, 0.5f);
			bg.rectTransform.offsetMin = new Vector2(0, -5); bg.rectTransform.offsetMax = new Vector2(0, 5);
			var fillArea = Rect(root, "FillArea");
			fillArea.anchorMin = new Vector2(0, 0.5f); fillArea.anchorMax = new Vector2(1, 0.5f);
			fillArea.offsetMin = new Vector2(0, -5); fillArea.offsetMax = new Vector2(0, 5);
			var fill = Img(fillArea, "Fill", PhantomTheme.Solid, PhantomTheme.Accent, true);
			fill.rectTransform.anchorMin = Vector2.zero; fill.rectTransform.anchorMax = Vector2.one;
			fill.rectTransform.offsetMin = Vector2.zero; fill.rectTransform.offsetMax = Vector2.zero;
			fill.rectTransform.pivot = new Vector2(0.5f, 0.5f);
			var handleArea = Rect(root, "HandleArea");
			Stretch(handleArea, 12, 12, 0, 0);
			var handle = Img(handleArea, "Handle", PhantomTheme.CutSmall, PhantomTheme.Text, true);
			handle.rectTransform.sizeDelta = new Vector2(28, 40);
			var s = root.gameObject.AddComponent<Slider>();
			s.fillRect = fill.rectTransform; s.handleRect = handle.rectTransform; s.targetGraphic = handle;
			s.direction = UnityEngine.UI.Slider.Direction.LeftToRight; s.minValue = min; s.maxValue = max; s.wholeNumbers = false; s.value = value;
			if (onChange != null) s.onValueChanged.AddListener(delegate(float v) { onChange(v); });
			return s;
		}

		public static Button ToggleButton(Transform parent, string name, string label, bool initial, Action<bool> onChange, float width = 120f, float height = 56f) {
			bool state = initial;
			Button btn = null;
			Action refresh = delegate {
				SetButtonKind(btn, state ? ButtonKind.Primary : ButtonKind.Ghost);
				SetButtonLabel(btn, (state ? "BẬT" : "TẮT") + "  " + label);
			};
			btn = Button(parent, name, "", ButtonKind.Primary, delegate {
				state = !state;
				refresh();
				PhantomAudio.PlayUi("ui_toggle");
				if (onChange != null) onChange(state);
			}, 20);
			btn.GetComponent<RectTransform>().sizeDelta = new Vector2(width, height);
			refresh();
			return btn;
		}

		// ---- Bars ----
		public static RectTransform Bar(Transform parent, string name, Color fillColor, out Image fillImage) {
			var root = Panel(parent, name, PhantomTheme.Hex("0E0E12"), PhantomTheme.SurfaceLine, true, 2f);
			fillImage = Img(root, "Fill", PhantomTheme.Solid, fillColor);
			var frt = fillImage.rectTransform;
			frt.anchorMin = new Vector2(0, 0); frt.anchorMax = new Vector2(1, 1);
			frt.offsetMin = new Vector2(4, 4); frt.offsetMax = new Vector2(-4, -4);
			return root;
		}

		public static void SetBar(Image fill, float t) {
			if (fill == null) return;
			t = Mathf.Clamp01(t);
			var rt = fill.rectTransform;
			rt.anchorMax = new Vector2(Mathf.Max(0.0001f, t), 1f);
			rt.offsetMin = new Vector2(4, 4); rt.offsetMax = new Vector2(t > 0.999f ? -4 : -4, -4);
		}

		// ---- Scroll list ----
		public class ScrollList {
			public RectTransform Root;
			public RectTransform Content;
			public ScrollRect Scroll;
			public void Clear() {
				for (int i = Content.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(Content.GetChild(i).gameObject);
			}
		}

		public static ScrollList MakeScroll(Transform parent, string name, float spacing = 12f, bool horizontal = false) {
			var root = Rect(parent, name);
			var viewport = Rect(root, "Viewport");
			Stretch(viewport);
			viewport.gameObject.AddComponent<RectMask2D>();
			var content = Rect(viewport, "Content");
			content.anchorMin = new Vector2(0, 1); content.anchorMax = new Vector2(1, 1);
			content.pivot = new Vector2(0.5f, 1f); content.offsetMin = new Vector2(0, 0); content.offsetMax = new Vector2(0, 0);
			content.sizeDelta = new Vector2(0, 0);
			var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
			layout.spacing = spacing; layout.padding = new RectOffset(6, 6, 6, 6);
			layout.childControlWidth = true; layout.childControlHeight = true;
			layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;
			var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
			fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
			fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
			var scroll = root.gameObject.AddComponent<ScrollRect>();
			scroll.viewport = viewport; scroll.content = content; scroll.horizontal = false; scroll.vertical = true;
			scroll.movementType = ScrollRect.MovementType.Elastic; scroll.elasticity = 0.08f;
			scroll.scrollSensitivity = 45f; scroll.inertia = true; scroll.decelerationRate = 0.12f;
			// Transparent raycast catcher over the viewport so drags scroll instead of hitting the background.
			var catcher = StretchImg(viewport, "Catcher", PhantomTheme.Solid, new Color(0, 0, 0, 0.001f), true);
			catcher.transform.SetAsFirstSibling();
			return new ScrollList { Root = root, Content = content, Scroll = scroll };
		}

		public static LayoutElement Layout(GameObject go, float minH, float prefH = -1) {
			var le = go.GetComponent<LayoutElement>();
			if (le == null) le = go.AddComponent<LayoutElement>();
			le.minHeight = minH;
			if (prefH >= 0) le.preferredHeight = prefH;
			return le;
		}

		// ---- Misc ----
		public static CanvasGroup Group(GameObject go) {
			var g = go.GetComponent<CanvasGroup>();
			if (g == null) g = go.AddComponent<CanvasGroup>();
			return g;
		}

		public static void DestroyChildren(Transform t) {
			for (int i = t.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(t.GetChild(i).gameObject);
		}

		public static string WeaponClassLabel(Net.WeaponSpec w) {
			if (w == null) return "";
			return CategoryLabel(w.Category);
		}

		public static string CategoryLabel(string category) {
			switch (category) {
				case "Pistol": return "SÚNG LỤC";
				case "Revolver": return "Ổ XOAY";
				case "SMG": return "TIỂU LIÊN";
				case "Assault Rifle": return "SÚNG TRƯỜNG";
				case "Battle Rifle": return "SÚNG CHIẾN ĐẤU";
				case "Shotgun": return "SÚNG ĐẠN";
				case "Sniper": return "BẮN TỈA";
				case "LMG": return "SÚNG MÁY";
				case "Marksman": return "XẠ THỦ";
				case "Energy": return "NĂNG LƯỢNG";
				default: return (category ?? "").ToUpperInvariant();
			}
		}

		public static string FireModeLabel(Net.WeaponSpec w) {
			if (w == null) return "";
			if (w.IsAutomatic) return "TỰ ĐỘNG";
			if (w.IsBurst) return "LOẠT";
			if (w.Category == "Shotgun") return "BƠM";
			return "ĐƠN PHÁT";
		}

		public static string ShortStat(Net.WeaponSpec w) {
			return "SÁT THƯƠNG " + Mathf.RoundToInt(w.Damage) + "  ·  " + FireModeLabel(w);
		}
	}
}
