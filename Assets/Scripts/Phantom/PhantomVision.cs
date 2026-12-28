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
