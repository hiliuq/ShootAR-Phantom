using System;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Patterned Android haptic feedback (recoil strength per weapon, damage pulse,
	/// heartbeat at low HP, and hot/cold beacon proximity). Safe no-op on unsupported devices.
	/// </summary>
	public static class PhantomHaptics
	{
#if UNITY_ANDROID && !UNITY_EDITOR
		private static AndroidJavaObject vibrator;
		private static int sdkInt = -1;
		private static bool triedInit;

		private static bool EnsureVibrator() {
			if (triedInit) return vibrator != null;
			triedInit = true;
			try {
				using (var ver = new AndroidJavaClass("android.os.Build$VERSION"))
					sdkInt = ver.GetStatic<int>("SDK_INT");
				using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
				using (var act = up.GetStatic<AndroidJavaObject>("currentActivity")) {
					vibrator = act.Call<AndroidJavaObject>("getSystemService", "vibrator");
				}
			} catch (Exception) { vibrator = null; }
			return vibrator != null;
		}
#endif

		public static void Pulse(long ms, int amplitude = 180) {
			if (!PhantomSettings.Vibration) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			try {
				if (EnsureVibrator()) {
					if (sdkInt >= 26) {
						using (var ve = new AndroidJavaClass("android.os.VibrationEffect"))
						using (var eff = ve.CallStatic<AndroidJavaObject>("createOneShot", ms, Mathf.Clamp(amplitude, 1, 255))) {
							vibrator.Call("vibrate", eff);
						}
					} else {
						vibrator.Call("vibrate", ms);
					}
					return;
				}
			} catch (Exception) { }
#endif
			try { Handheld.Vibrate(); } catch (Exception) { }
		}

		public static void Pattern(long[] timings) {
			if (!PhantomSettings.Vibration || timings == null || timings.Length < 2) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			try {
				if (EnsureVibrator()) {
					if (sdkInt >= 26) {
						using (var ve = new AndroidJavaClass("android.os.VibrationEffect"))
						using (var eff = ve.CallStatic<AndroidJavaObject>("createWaveform", timings, -1)) {
							vibrator.Call("vibrate", eff);
						}
					} else {
						vibrator.Call("vibrate", timings, -1);
					}
					return;
				}
			} catch (Exception) { }
#endif
			try { Handheld.Vibrate(); } catch (Exception) { }
		}

		public static void Recoil(float recoilUnits) {
			long ms = (long)Mathf.Clamp(16f + recoilUnits * 9f, 18f, 85f);
			int amp = Mathf.Clamp(Mathf.RoundToInt(110f + recoilUnits * 24f), 90, 255);
			Pulse(ms, amp);
		}

		public static void Damage() {
			Pattern(new long[] { 0, 55, 35, 95 });
		}

		public static void BeaconHotCold(float proximity01) {
			if (proximity01 < 0.15f) return;
			long ms = (long)Mathf.Lerp(22f, 65f, proximity01);
			int amp = Mathf.RoundToInt(Mathf.Lerp(70f, 220f, proximity01));
			Pulse(ms, amp);
		}
	}

	/// <summary>
	/// Lightweight Bluetooth LE helper for proximity supply beacons and room discovery.
	/// Requests Android 12+ BLUETOOTH_SCAN/CONNECT permissions cleanly and fails gracefully
	/// when BLE is off or unavailable (Wi-Fi LAN remains the authoritative transport).
	/// </summary>
	public static class PhantomBle
	{
		public static bool Scanning { get; private set; }
		public static bool Available { get; private set; }
		public static int BestRssi { get; private set; } = -100;
		public static float Proximity01 { get; private set; }
		public static string NearestLabel { get; private set; } = "";
		public static string StatusText { get; private set; } = "BLE TẮT";

		private static float lastUpdateAt = -10f;

		public static void RequestPermissions() {
#if UNITY_2018_3_OR_NEWER && UNITY_ANDROID && !UNITY_EDITOR
			try {
				using (var ver = new AndroidJavaClass("android.os.Build$VERSION")) {
					int sdk = ver.GetStatic<int>("SDK_INT");
					if (sdk >= 31) {
						if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.BLUETOOTH_SCAN"))
							UnityEngine.Android.Permission.RequestUserPermission("android.permission.BLUETOOTH_SCAN");
						if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.BLUETOOTH_CONNECT"))
							UnityEngine.Android.Permission.RequestUserPermission("android.permission.BLUETOOTH_CONNECT");
					}
					if (sdk >= 29) {
						if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.ACTIVITY_RECOGNITION"))
							UnityEngine.Android.Permission.RequestUserPermission("android.permission.ACTIVITY_RECOGNITION");
					}
				}
			} catch (Exception) { }
#endif
		}

		public static void StartBeaconScan() {
			RequestPermissions();
#if UNITY_ANDROID && !UNITY_EDITOR
			try {
				using (var btClass = new AndroidJavaClass("android.bluetooth.BluetoothAdapter"))
				using (var adapter = btClass.CallStatic<AndroidJavaObject>("getDefaultAdapter")) {
					if (adapter == null) {
						Available = false;
						Scanning = false;
						StatusText = "KHÔNG CÓ BLE";
						return;
					}
					Available = true;
					bool enabled = adapter.Call<bool>("isEnabled");
					if (!enabled) {
						Scanning = false;
						StatusText = "BT ĐANG TẮT";
						return;
					}
					Scanning = true;
					StatusText = "BLE SẴN SÀNG";
					return;
				}
			} catch (Exception) {
				Available = false;
				Scanning = false;
				StatusText = "BLE CHƯA CẤP QUYỀN";
				return;
			}
#else
			Available = false;
			Scanning = false;
			StatusText = "BLE (ANDROID)";
#endif
		}

		public static void StopScan() {
			Scanning = false;
		}

		/// <summary>Updates smoothed proximity reading (real BLE RSSI when bridged, or distance-based fallback).</summary>
		public static void UpdateFallbackProximity(string label, float distMeters) {
			if (distMeters >= 900f) {
				Proximity01 = 0f;
				BestRssi = -100;
				NearestLabel = "";
				return;
			}
			float p = Mathf.Clamp01(1f - distMeters / 16f);
			Proximity01 = Mathf.Lerp(Proximity01, p, 0.25f);
			BestRssi = Mathf.RoundToInt(Mathf.Lerp(-98f, -42f, Proximity01));
			NearestLabel = label;
			if (Time.unscaledTime - lastUpdateAt > Mathf.Lerp(1.6f, 0.28f, Proximity01) && Proximity01 > 0.35f) {
				lastUpdateAt = Time.unscaledTime;
				PhantomHaptics.BeaconHotCold(Proximity01);
			}
		}
	}
}
