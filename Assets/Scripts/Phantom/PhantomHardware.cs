using System;
using UnityEngine;

namespace ShootAR.Phantom
{
	/// <summary>Best-effort Android torch control (uses CameraManager.setTorchMode on API 23+).</summary>
	public static class PhantomTorch
	{
		private static AndroidJavaObject cameraManager;
		private static bool initialized;
		private static bool failed;

		public static bool Supported { get { return !failed && Application.platform == RuntimePlatform.Android; } }

		public static void Set(bool on) {
			if (Application.platform != RuntimePlatform.Android) return;
			if (!initialized) {
				initialized = true;
				try {
					using (var activity = new AndroidJavaClass("com.unity3d.player.UnityPlayer").GetStatic<AndroidJavaObject>("currentActivity")) {
						AndroidJavaObject ctx = activity.Call<AndroidJavaObject>("getApplicationContext");
						using (var mgrClass = new AndroidJavaClass("android.hardware.camera2.CameraManager")) {
							cameraManager = ctx.Call<AndroidJavaObject>("getSystemService", "camera");
						}
					}
				}
				catch (Exception) { failed = true; cameraManager = null; }
			}
			if (failed || cameraManager == null) { failed = true; return; }
			try { cameraManager.Call("setTorchMode", "0", on); }
			catch (Exception) { failed = true; }
		}

		public static void SetSafe(bool on) {
			if (!on) { Set(false); return; }
			if (!PhantomSettings.Torch) return;
			Set(true);
		}
	}
}
