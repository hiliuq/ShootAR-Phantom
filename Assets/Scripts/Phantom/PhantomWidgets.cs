using UnityEngine;
using UnityEngine.EventSystems;

namespace ShootAR.Phantom
{
	/// <summary>Touch/mouse hold detector for fire buttons (supports automatic fire while held).</summary>
	public class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler {
		public bool Held;
		public bool PressedPulse;
		public System.Action OnDown;
		public System.Action OnUp;

		public void OnPointerDown(PointerEventData e) {
			Held = true; PressedPulse = true;
			if (OnDown != null) OnDown();
		}
		public void OnPointerUp(PointerEventData e) { Release(); }
		public void OnPointerExit(PointerEventData e) { if (Held) Release(); }
		private void Release() { if (!Held) return; Held = false; if (OnUp != null) OnUp(); }
		private void OnDisable() { Held = false; }

		/// <summary>Returns true once for every touch-down since the last call.</summary>
		public bool ConsumePulse() {
			if (!PressedPulse) return false;
			PressedPulse = false;
			return true;
		}
	}

	/// <summary>Invisible drag surface that reports per-frame pointer deltas (for look/aim).</summary>
	public class DragPad : MonoBehaviour, IDragHandler, IPointerDownHandler, IPointerUpHandler {
		public Vector2 Accumulated;
		public bool Active;
		public int PointerId = -1;
		public System.Action OnTap;

		public void OnPointerDown(PointerEventData e) { Active = true; PointerId = e.pointerId; }
		public void OnDrag(PointerEventData e) { Accumulated += e.delta; }
		public void OnPointerUp(PointerEventData e) {
			if (Accumulated.sqrMagnitude < 16f && OnTap != null) OnTap();
			Active = false; PointerId = -1;
		}
		public void OnDisable() { Active = false; Accumulated = Vector2.zero; }

		public Vector2 Consume() {
			Vector2 d = Accumulated;
			Accumulated = Vector2.zero;
			return d;
		}
	}

	/// <summary>On-screen analog stick: outputs a -1..1 vector in both axes.</summary>
	public class VirtualStick : MonoBehaviour, IDragHandler, IPointerDownHandler, IPointerUpHandler {
		public RectTransform knob;
		public float radius = 110f;
		public Vector2 Value;
		private RectTransform baseRect;

		private void Awake() { baseRect = (RectTransform)transform; }

		public void OnPointerDown(PointerEventData e) { UpdateFromPointer(e); }
		public void OnDrag(PointerEventData e) { UpdateFromPointer(e); }
		public void OnPointerUp(PointerEventData e) { Value = Vector2.zero; if (knob != null) knob.anchoredPosition = Vector2.zero; }
		private void OnDisable() { Value = Vector2.zero; if (knob != null) knob.anchoredPosition = Vector2.zero; }

		private void UpdateFromPointer(PointerEventData e) {
			if (baseRect == null) baseRect = (RectTransform)transform;
			Vector2 local;
			if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(baseRect, e.position, e.pressEventCamera, out local)) return;
			// Convert from pivot-relative local space to offset from the stick base center.
			Vector2 center = new Vector2((0.5f - baseRect.pivot.x) * baseRect.rect.width, (0.5f - baseRect.pivot.y) * baseRect.rect.height);
			Vector2 clamped = Vector2.ClampMagnitude(local - center, radius);
			Value = clamped / radius;
			if (knob != null) knob.anchoredPosition = clamped;
		}
	}
}
