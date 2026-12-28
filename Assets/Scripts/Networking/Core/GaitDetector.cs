using System;

namespace ShootAR.Net
{
	public enum GaitState
	{
		Idle = 0,
		Sneak = 1,
		Walk = 2,
		ShakeRejected = 3
	}

	public struct GaitSampleResult
	{
		public GaitState State;
		public bool StepAccepted;
		public bool ShakeDetected;
		public float StrideMultiplier; // 0 = blocked, ~0.48 = sneak, 1.0 = walk
		public float Crouch01;         // 0 = standing, 0.85 = sneaking
	}

	/// <summary>
	/// Pure C# accelerometer + gyro gait classifier (walk vs sneak vs shake-cheat).
	/// Prevents moving forward by simply shaking the phone in place.
	/// </summary>
	public sealed class GaitDetector
	{
		public const float WalkMinPeakG = 1.18f;
		public const float WalkMaxPeakG = 1.85f;
		public const float SneakMinPeakG = 1.06f;
		public const float SneakMaxPeakG = 1.24f;
		public const float MaxShakeGyroDegSec = 140.0f;
		public const float MaxLateralToVerticalRatio = 1.35f;
		public const float MinStepPeriodSec = 0.28f;
		public const float MaxStepPeriodSec = 1.45f;
		public const float SneakMinPeriodSec = 0.62f;

		private Vec3 gravity = new Vec3(0f, -1f, 0f);
		private bool gravInit;
		private float prevDynVert;
		private bool rising;
		private float peakMag = 1f;
		private float peakVert;
		private float peakLat;
		private float peakGyro;
		private float valleyVert;
		private double lastPeakAt = -10.0;
		private double lastStepAt = -10.0;
		private int consecutiveValidSteps;
		private float lastPeriod = -1f;

		public GaitState CurrentState { get; private set; }
		public float CurrentCrouch01 { get; private set; }
		public int AcceptedSteps { get; private set; }
		public int RejectedShakes { get; private set; }

		public void Reset() {
			gravInit = false;
			prevDynVert = 0f;
			rising = false;
			peakMag = 1f;
			peakVert = 0f;
			peakLat = 0f;
			peakGyro = 0f;
			valleyVert = 0f;
			lastPeakAt = -10.0;
			lastStepAt = -10.0;
			consecutiveValidSteps = 0;
			lastPeriod = -1f;
			CurrentState = GaitState.Idle;
			CurrentCrouch01 = 0f;
		}

		/// <summary>
		/// Process one IMU sample (acceleration in g, gyro angular speed magnitude in deg/s).
		/// </summary>
		public GaitSampleResult Update(Vec3 accG, float gyroDegSec, double nowSec, float dt) {
			var res = new GaitSampleResult {
				State = CurrentState,
				StepAccepted = false,
				ShakeDetected = false,
				StrideMultiplier = 0f,
				Crouch01 = CurrentCrouch01
			};

			if (dt <= 0f || dt > 0.5f) return res;

			float mag = accG.Length();
			if (!gravInit) {
				if (mag > 0.1f) gravity = accG / mag;
				gravInit = true;
				return res;
			}

			// Slow low-pass gravity vector so vertical vs lateral works regardless of how the phone is held.
			float gAlpha = Clamp01(dt * 2.5f);
			gravity = (gravity * (1f - gAlpha) + accG * gAlpha);
			float gLen = gravity.Length();
			Vec3 gUnit = gLen > 0.1f ? gravity / gLen : new Vec3(0f, -1f, 0f);

			Vec3 lin = accG - gUnit;
			float dynVert = Math.Abs(Vec3.Dot(lin, gUnit));
			Vec3 latVec = lin - gUnit * Vec3.Dot(lin, gUnit);
			float dynLat = latVec.Length();

			// Reset to idle when no steps occurred for a while.
			if (nowSec - lastStepAt > 1.8) {
				CurrentState = GaitState.Idle;
				CurrentCrouch01 = MoveTowards(CurrentCrouch01, 0f, dt * 3.0f);
				consecutiveValidSteps = 0;
				lastPeriod = -1f;
			}

			// Track waveform peak/valley on vertical linear acceleration.
			if (dynVert >= prevDynVert) {
				rising = true;
				if (mag > peakMag) peakMag = mag;
				if (dynVert > peakVert) peakVert = dynVert;
				if (dynLat > peakLat) peakLat = dynLat;
				if (gyroDegSec > peakGyro) peakGyro = gyroDegSec;
			}
			else if (rising) {
				// Just passed a peak -> evaluate whether it is a real step or phone shake.
				rising = false;
				float p2v = peakVert - valleyVert;
				double period = nowSec - lastPeakAt;

				// Fast rejection of clear shake gestures (excessive jerk, lateral shake, rapid wrist twist).
				bool tooStrong = peakMag > WalkMaxPeakG;
				bool lateralDominant = peakVert > 0.04f && (peakLat / peakVert) > MaxLateralToVerticalRatio;
				bool wristShake = peakGyro > MaxShakeGyroDegSec && peakMag > 1.15f;
				bool tooFast = lastPeakAt > 0.0 && period < MinStepPeriodSec;

				bool bigEnough = peakMag >= SneakMinPeakG && p2v >= 0.045f;
				if (bigEnough) {
					if (tooStrong || lateralDominant || wristShake || tooFast) {
						RejectedShakes++;
						consecutiveValidSteps = 0;
						CurrentState = GaitState.ShakeRejected;
						res.State = GaitState.ShakeRejected;
						res.ShakeDetected = true;
						lastPeakAt = nowSec;
					}
					else if (lastPeakAt < 0.0 || period <= MaxStepPeriodSec) {
						// Check cadence consistency across consecutive steps when we have history.
						bool cadenceOk = true;
						if (lastPeriod > 0f && period > 0.0 && period <= MaxStepPeriodSec) {
							float ratio = (float)(period / lastPeriod);
							if (ratio < 0.48f || ratio > 2.15f) cadenceOk = false;
						}

						bool isSneak = peakMag >= SneakMinPeakG && peakMag <= SneakMaxPeakG &&
							(lastPeakAt < 0.0 || period >= SneakMinPeriodSec);

						if (!cadenceOk) {
							RejectedShakes++;
							consecutiveValidSteps = 1;
							res.ShakeDetected = true;
							CurrentState = GaitState.ShakeRejected;
						}
						else {
							consecutiveValidSteps++;
							lastPeriod = lastPeakAt > 0.0 ? (float)period : -1f;
							lastStepAt = nowSec;

							// Require 2 consistent steps before awarding forward movement (blocks single-bump cheats).
							if (consecutiveValidSteps >= 2) {
								AcceptedSteps++;
								res.StepAccepted = true;
								if (isSneak) {
									CurrentState = GaitState.Sneak;
									CurrentCrouch01 = MoveTowards(CurrentCrouch01, 0.85f, 0.5f);
									res.StrideMultiplier = 0.48f;
								}
								else {
									CurrentState = GaitState.Walk;
									CurrentCrouch01 = MoveTowards(CurrentCrouch01, 0f, 0.6f);
									res.StrideMultiplier = 1.0f;
								}
							}
						}
						lastPeakAt = nowSec;
					}
					else {
						// Long pause -> start a new gait sequence on this first step (no movement yet).
						consecutiveValidSteps = 1;
						lastPeriod = -1f;
						lastPeakAt = nowSec;
					}
				}

				peakMag = mag;
				peakVert = dynVert;
				peakLat = dynLat;
				peakGyro = gyroDegSec;
				valleyVert = dynVert;
			}
			else {
				if (dynVert < valleyVert) valleyVert = dynVert;
			}

			prevDynVert = dynVert;
			res.State = CurrentState;
			res.Crouch01 = CurrentCrouch01;
			return res;
		}

		private static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
		private static float MoveTowards(float cur, float target, float maxDelta) {
			if (Math.Abs(target - cur) <= maxDelta) return target;
			return cur + (target > cur ? maxDelta : -maxDelta);
		}
	}
}
