using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ShootAR.Phantom
{
	[StructLayout(LayoutKind.Sequential)]
	public struct VisionTarget
	{
		public int Id;
		public float X;          // normalized center [0..1]
		public float Y;
		public float W;
		public float H;
		public float DistanceM;  // pinhole height estimate
		public float Confidence;
		public int TeamTag;      // -1 unknown, 0 alpha, 1 bravo
		public float Vx;
		public float Vy;
	}

	public enum VisionObstacleKind
	{
		Open = 0,
		WallConcrete = 1,
		VehicleMetal = 2,
		VehicleGlass = 3,
		WoodFurniture = 4,
		Foliage = 5,
		Person = 6
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct VisionOcclusion
	{
		public VisionObstacleKind Kind;
		public float Confidence;
		public float EstimatedDistM;
		public float FrameAgeMs;
		public float BlurScore;
		public float EdgeDensity;
		public int IsOccluded;
		public int FromCache;
	}

		[StructLayout(LayoutKind.Sequential)]
	public struct VisionFloorPlane
	{
		public float Nx, Ny, Nz;
		public float DistM;
		public float Confidence;
		public float InlierRatio;
		public int Inliers;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct VisionDepthStats
	{
		public float MedianDepthM;
		public float CenterDepthM;
		public float ReprojErrPx;
		public int TrackedPoints;
		public int MatchedOrb;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct VisionLighting
	{
		public float AvgLuma;
		public float P10, P50, P90;
		public float Gain;
		public float TemperatureK;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct VisionFusedOrientation
	{
		public float YawDeg, PitchDeg, RollDeg;
		public float Qw, Qx, Qy, Qz;
		public long TimestampNs;
	}

	[StructLayout(LayoutKind.Sequential)]
	public struct VisionAnchorStatus
	{
		public float DxPx, DyPx;
		public float Confidence;
		public int Tracking;
		public int Id;
	}

[StructLayout(LayoutKind.Sequential)]
	public struct VisionStats
	{
		public int TargetHz;
		public int ThermalTier;
		public float LastInferMs;
		public float AvgLuma;
		public int TargetCount;
		public int FramesProcessed;
	}

	/// <summary>
	/// Unity bridge to libphantom_vision.so (Android NDK) with safe no-op fallback
	/// when running in Editor or before the native library is bundled.
	/// </summary>
	public static class PhantomVision
	{
		public const int MaxTargets = 8;

#if UNITY_ANDROID && !UNITY_EDITOR
		[DllImport("phantom_vision")] private static extern void pv_init(float refHeightM);
		[DllImport("phantom_vision")] private static extern void pv_shutdown();
		[DllImport("phantom_vision")] private static extern void pv_set_ref_height(float refHeightM);
		[DllImport("phantom_vision")] private static extern void pv_set_team_colors(float alphaHueDeg, float bravoHueDeg, float hueTolDeg);
		[DllImport("phantom_vision")] private static extern int pv_get_latest_targets([Out] VisionTarget[] outTargets, int maxCount, out VisionStats outStats);
		[DllImport("phantom_vision")] private static extern int pv_get_occlusion(out VisionOcclusion outOcc);
		[DllImport("phantom_vision")] private static extern VisionFloorPlane pv_get_floor_plane();
		[DllImport("phantom_vision")] private static extern VisionDepthStats pv_get_depth_stats();
		[DllImport("phantom_vision")] private static extern VisionLighting pv_get_lighting();
		[DllImport("phantom_vision")] private static extern VisionFusedOrientation pv_get_fused_orientation();
		[DllImport("phantom_vision")] private static extern void pv_anchor_capture(int anchorId);
		[DllImport("phantom_vision")] private static extern void pv_anchor_reset();
		[DllImport("phantom_vision")] private static extern VisionAnchorStatus pv_get_anchor_status();
		[DllImport("phantom_vision")] private static extern void pv_submit_imu_raw(float gx, float gy, float gz, float ax, float ay, float az, float mx, float my, float mz, int hasMag, long tsNs);
#endif

		private static bool available;
		private static bool checkedOnce;

		public static bool Available {
			get {
				if (!checkedOnce) {
					checkedOnce = true;
					available = false;
#if UNITY_ANDROID && !UNITY_EDITOR
					try {
						pv_set_ref_height(1.72f);
						available = true;
					} catch (DllNotFoundException) {
						available = false;
					} catch (EntryPointNotFoundException) {
						available = false;
					}
#endif
				}
				return available;
			}
		}

		public static void Init(float refHeightM) {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_init(refHeightM);
#endif
		}

		public static void Shutdown() {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_shutdown();
#endif
		}

		public static void SetReferenceHeight(float refHeightM) {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_set_ref_height(refHeightM);
#endif
		}

		public static void SetTeamColors(float alphaHueDeg, float bravoHueDeg, float hueTolDeg = 28f) {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_set_team_colors(alphaHueDeg, bravoHueDeg, hueTolDeg);
#endif
		}

		public static int GetLatestTargets(VisionTarget[] buffer, out VisionStats stats) {
			stats = default(VisionStats);
			if (buffer == null || buffer.Length == 0 || !Available) return 0;
#if UNITY_ANDROID && !UNITY_EDITOR
			return pv_get_latest_targets(buffer, Mathf.Min(MaxTargets, buffer.Length), out stats);
#else
			return 0;
#endif
		}


		/// <summary>Idea 4: floor plane in camera space (normal up-ish, distance scaled by assumed 1.55 m cam height).</summary>
		public static bool GetFloorPlane(out VisionFloorPlane plane) {
			plane = default(VisionFloorPlane);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			plane = pv_get_floor_plane();
			return plane.Confidence > 0.01f;
#else
			return false;
#endif
		}

		/// <summary>Idea 6: depth-from-motion statistics (scaled estimates).</summary>
		public static bool GetDepthStats(out VisionDepthStats stats) {
			stats = default(VisionDepthStats);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			stats = pv_get_depth_stats();
			return stats.TrackedPoints > 0;
#else
			return false;
#endif
		}

		/// <summary>Idea 9: adaptive lighting gain to tint virtual objects to the room.</summary>
		public static bool GetLighting(out VisionLighting lighting) {
			lighting = default(VisionLighting);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			lighting = pv_get_lighting();
			return lighting.P50 > 0f;
#else
			return false;
#endif
		}

		/// <summary>Idea 7: fused gyro+accel+compass orientation (deg).</summary>
		public static bool GetFusedOrientation(out VisionFusedOrientation orientation) {
			orientation = default(VisionFusedOrientation);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			orientation = pv_get_fused_orientation();
			return true;
#else
			return false;
#endif
		}

		/// <summary>Idea 7: feed raw IMU when the Java bridge is not running.</summary>
		public static void SubmitImuRaw(Vector3 gyroRadPerSec, Vector3 accelMs2, Vector3 magMicroTesla, bool hasMag, long timestampNs) {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_submit_imu_raw(gyroRadPerSec.x, gyroRadPerSec.y, gyroRadPerSec.z,
				accelMs2.x, accelMs2.y, accelMs2.z,
				magMicroTesla.x, magMicroTesla.y, magMicroTesla.z, hasMag ? 1 : 0, timestampNs);
#endif
		}

		/// <summary>Idea 10: capture a world anchor patch at the reticle center.</summary>
		public static void CaptureAnchor(int anchorId) {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_anchor_capture(anchorId);
#endif
		}

		public static void ResetAnchor() {
			if (!Available) return;
#if UNITY_ANDROID && !UNITY_EDITOR
			pv_anchor_reset();
#endif
		}

		/// <summary>Idea 10: anchor drift correction/status.</summary>
		public static bool GetAnchorStatus(out VisionAnchorStatus status) {
			status = default(VisionAnchorStatus);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			status = pv_get_anchor_status();
			return status.Id != 0;
#else
			return false;
#endif
		}

		public static bool GetOcclusion(out VisionOcclusion occ) {
			occ = default(VisionOcclusion);
			if (!Available) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
			return pv_get_occlusion(out occ) != 0;
#else
			return false;
#endif
		}
	}
}
