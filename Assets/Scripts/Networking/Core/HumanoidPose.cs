using System;
using System.Collections.Generic;

namespace ShootAR.Net
{
	public enum HumanoidBoneId
	{
		Root = 0,
		Pelvis = 1,
		SpineLower = 2,
		SpineUpper = 3,
		Chest = 4,
		Neck = 5,
		Head = 6,
		ClavicleL = 7,
		UpperArmL = 8,
		ForearmL = 9,
		HandL = 10,
		ClavicleR = 11,
		UpperArmR = 12,
		ForearmR = 13,
		HandR = 14,
		ThighL = 15,
		CalfL = 16,
		FootL = 17,
		ThighR = 18,
		CalfR = 19,
		FootR = 20,
		Count = 21
	}

	/// <summary>Rounded anatomical hitbox segment (capsule between A and B, or sphere at A).</summary>
	public struct CapsuleHitbox
	{
		public HitboxKind Kind;
		public HumanoidBoneId Bone;
		public float Multiplier;
		public bool IsSphere;
		public Vec3 A;
		public Vec3 B;
		public float Radius;
	}

	/// <summary>Minimal pose input shared between LAN server and Unity client.</summary>
	public struct HumanoidPoseInput
	{
		public float Speed;          // ground speed in m/s (0 = idle, ~1.4 = walk, ~3.5+ = run)
		public float Strafe;         // lateral ratio [-1..1]
		public float PitchDeg;       // aim pitch [-85..85] (+ = looking down or up; matches Unity/camera pitch)
		public float Crouch01;       // [0 = standing .. 1 = crouched]
		public float Phase;          // locomotion cycle in radians
		public bool Reloading;       // left hand pulls back to magwell
		public bool IncludeFingers;  // LOD flag: true when target distance <= 6m

		public static HumanoidPoseInput Standing {
			get {
				return new HumanoidPoseInput {
					Speed = 0f,
					Strafe = 0f,
					PitchDeg = 0f,
					Crouch01 = 0f,
					Phase = 0f,
					Reloading = false,
					IncludeFingers = false
				};
			}
		}
	}

	/// <summary>
	/// Procedural humanoid skeleton (~21 core bones + optional finger LOD capsules)
	/// in player-local space (feet = origin, +Y up, +Z forward, +X right).
	/// Unity-independent so the authoritative server and tests share identical geometry.
	/// </summary>
	public static class HumanoidPose
	{
		public const float FingerLodDistance = 6.0f;

		public static void ComputeBones(HumanoidPoseInput pose, float heightMeters, Vec3[] bones) {
			if (bones == null || bones.Length < (int)HumanoidBoneId.Count)
				throw new ArgumentException("bones array must hold at least HumanoidBoneId.Count entries");

			float s = Hitboxes.ScaleForHeight(heightMeters);
			float crouch = Clamp01(pose.Crouch01);
			float speed = pose.Speed < 0f ? 0f : pose.Speed;
			float stride = Clamp01(speed / 3.2f);
			float ph = pose.Phase;
			float sinP = (float)Math.Sin(ph);
			float cosP = (float)Math.Cos(ph);

			// Idle breathing + slight run bob.
			float bob = (stride > 0.05f ? (float)Math.Abs(sinP) * 0.045f * stride : (float)Math.Sin(ph * 0.4f) * 0.008f) * s;
			float leanFwd = (0.04f * stride + 0.08f * crouch) * s;
			float pelvisY = (0.95f - 0.34f * crouch) * s + bob;

			Vec3 root = Vec3.Zero;
			Vec3 pelvis = new Vec3(0f, pelvisY, 0f);
			Vec3 spineLower = pelvis + new Vec3(0f, 0.16f * s, leanFwd * 0.35f);
			Vec3 spineUpper = spineLower + new Vec3(0f, 0.17f * s, leanFwd * 0.45f);
			Vec3 chest = spineUpper + new Vec3(0f, 0.14f * s, leanFwd * 0.25f);

			// Aim pitch rotates neck/head and weapon arms smoothly around the chest pivot.
			float pitchRad = Hitboxes.ClampPitch(pose.PitchDeg) * (float)(Math.PI / 180.0);
			float sinPitch = (float)Math.Sin(pitchRad);
			float cosPitch = (float)Math.Cos(pitchRad);

			Vec3 neck = chest + RotatePitch(new Vec3(0f, 0.08f * s, 0.01f * s), sinPitch * 0.45f, (float)Math.Sqrt(Math.Max(0.1f, 1f - (sinPitch * 0.45f) * (sinPitch * 0.45f))));
			Vec3 head = neck + RotatePitch(new Vec3(0f, 0.13f * s, 0.02f * s), sinPitch, cosPitch);

			Vec3 clavL = chest + new Vec3(-0.14f * s, 0.05f * s, 0f);
			Vec3 clavR = chest + new Vec3(0.14f * s, 0.05f * s, 0f);

			// Right arm aims forward along pitch; left arm supports front grip (or pulls back when reloading).
			Vec3 armAimDir = RotatePitch(new Vec3(0f, 0f, 1f), sinPitch, cosPitch);
			Vec3 upperArmR = clavR + new Vec3(0.08f * s, -0.02f * s, 0.01f * s);
			Vec3 forearmR = upperArmR + new Vec3(0.04f * s, -0.20f * s, 0.14f * s) + armAimDir * (0.06f * s);
			Vec3 handR = forearmR + armAimDir * (0.24f * s) + new Vec3(-0.02f * s, 0.03f * s, 0f);

			float armSwing = stride * sinP * 0.06f * s;
			Vec3 upperArmL = clavL + new Vec3(-0.08f * s, -0.02f * s, 0.01f * s + armSwing);
			Vec3 forearmL = upperArmL + new Vec3(-0.02f * s, -0.20f * s, 0.16f * s) + armAimDir * (0.07f * s);
			Vec3 handL = pose.Reloading
				? forearmL + new Vec3(0.10f * s, 0.04f * s, 0.05f * s)
				: forearmL + armAimDir * (0.25f * s) + new Vec3(0.04f * s, 0.03f * s, 0f);

			// Legs swing symmetrically during walk/run and bend forward when crouched.
			float legL_fwd = sinP * 0.28f * stride * s;
			float legR_fwd = -sinP * 0.28f * stride * s;
			float kneeLiftL = Math.Max(0f, cosP) * 0.14f * stride * s + 0.14f * crouch * s;
			float kneeLiftR = Math.Max(0f, -cosP) * 0.14f * stride * s + 0.14f * crouch * s;

			Vec3 thighL = pelvis + new Vec3(-0.105f * s, -0.05f * s, 0f);
			Vec3 calfL = new Vec3(-0.105f * s, pelvisY * 0.50f + kneeLiftL * 0.35f, legL_fwd + 0.16f * crouch * s);
			Vec3 footL = new Vec3(-0.105f * s, 0.055f * s + Math.Max(0f, cosP) * 0.06f * stride * s, legL_fwd * 1.15f);

			Vec3 thighR = pelvis + new Vec3(0.105f * s, -0.05f * s, 0f);
			Vec3 calfR = new Vec3(0.105f * s, pelvisY * 0.50f + kneeLiftR * 0.35f, legR_fwd + 0.16f * crouch * s);
			Vec3 footR = new Vec3(0.105f * s, 0.055f * s + Math.Max(0f, -cosP) * 0.06f * stride * s, legR_fwd * 1.15f);

			bones[(int)HumanoidBoneId.Root] = root;
			bones[(int)HumanoidBoneId.Pelvis] = pelvis;
			bones[(int)HumanoidBoneId.SpineLower] = spineLower;
			bones[(int)HumanoidBoneId.SpineUpper] = spineUpper;
			bones[(int)HumanoidBoneId.Chest] = chest;
			bones[(int)HumanoidBoneId.Neck] = neck;
			bones[(int)HumanoidBoneId.Head] = head;
			bones[(int)HumanoidBoneId.ClavicleL] = clavL;
			bones[(int)HumanoidBoneId.UpperArmL] = upperArmL;
			bones[(int)HumanoidBoneId.ForearmL] = forearmL;
			bones[(int)HumanoidBoneId.HandL] = handL;
			bones[(int)HumanoidBoneId.ClavicleR] = clavR;
			bones[(int)HumanoidBoneId.UpperArmR] = upperArmR;
			bones[(int)HumanoidBoneId.ForearmR] = forearmR;
			bones[(int)HumanoidBoneId.HandR] = handR;
			bones[(int)HumanoidBoneId.ThighL] = thighL;
			bones[(int)HumanoidBoneId.CalfL] = calfL;
			bones[(int)HumanoidBoneId.FootL] = footL;
			bones[(int)HumanoidBoneId.ThighR] = thighR;
			bones[(int)HumanoidBoneId.CalfR] = calfR;
			bones[(int)HumanoidBoneId.FootR] = footR;
		}

		/// <summary>Builds rounded anatomical capsules (no boxy AABBs) + optional finger LOD capsules.</summary>
		public static int BuildCapsules(HumanoidPoseInput pose, float heightMeters, IList<CapsuleHitbox> outCapsules) {
			outCapsules.Clear();
			float s = Hitboxes.ScaleForHeight(heightMeters);
			Vec3[] b = new Vec3[(int)HumanoidBoneId.Count];
			ComputeBones(pose, heightMeters, b);

			// Head (sphere) & Neck (capsule)
			outCapsules.Add(Sphere(HitboxKind.Head, HumanoidBoneId.Head, 2.00f, b[(int)HumanoidBoneId.Head], 0.125f * s));
			outCapsules.Add(Cap(HitboxKind.Head, HumanoidBoneId.Neck, 1.50f, b[(int)HumanoidBoneId.Chest], b[(int)HumanoidBoneId.Neck], 0.056f * s));

			// Rounded torso (chest + abdomen/pelvis capsules)
			outCapsules.Add(Cap(HitboxKind.Torso, HumanoidBoneId.Chest, 1.00f, b[(int)HumanoidBoneId.SpineLower], b[(int)HumanoidBoneId.Chest], 0.165f * s));
			outCapsules.Add(Cap(HitboxKind.Torso, HumanoidBoneId.SpineLower, 0.95f, b[(int)HumanoidBoneId.Pelvis], b[(int)HumanoidBoneId.SpineLower], 0.145f * s));

			// Left arm (upper arm, forearm, rounded palm)
			outCapsules.Add(Cap(HitboxKind.ArmLeft, HumanoidBoneId.UpperArmL, 0.75f, b[(int)HumanoidBoneId.ClavicleL], b[(int)HumanoidBoneId.ForearmL], 0.056f * s));
			outCapsules.Add(Cap(HitboxKind.ArmLeft, HumanoidBoneId.ForearmL, 0.70f, b[(int)HumanoidBoneId.ForearmL], b[(int)HumanoidBoneId.HandL], 0.046f * s));
			outCapsules.Add(Sphere(HitboxKind.ArmLeft, HumanoidBoneId.HandL, 0.55f, b[(int)HumanoidBoneId.HandL], 0.042f * s));

			// Right arm (upper arm, forearm, rounded palm)
			outCapsules.Add(Cap(HitboxKind.ArmRight, HumanoidBoneId.UpperArmR, 0.75f, b[(int)HumanoidBoneId.ClavicleR], b[(int)HumanoidBoneId.ForearmR], 0.056f * s));
			outCapsules.Add(Cap(HitboxKind.ArmRight, HumanoidBoneId.ForearmR, 0.70f, b[(int)HumanoidBoneId.ForearmR], b[(int)HumanoidBoneId.HandR], 0.046f * s));
			outCapsules.Add(Sphere(HitboxKind.ArmRight, HumanoidBoneId.HandR, 0.55f, b[(int)HumanoidBoneId.HandR], 0.042f * s));

			// Legs (thigh, calf, foot)
			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.ThighL, 0.75f, b[(int)HumanoidBoneId.ThighL], b[(int)HumanoidBoneId.CalfL], 0.078f * s));
			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.CalfL, 0.65f, b[(int)HumanoidBoneId.CalfL], b[(int)HumanoidBoneId.FootL], 0.058f * s));
			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.FootL, 0.55f, b[(int)HumanoidBoneId.FootL], b[(int)HumanoidBoneId.FootL] + new Vec3(0f, 0f, 0.14f * s), 0.045f * s));

			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.ThighR, 0.75f, b[(int)HumanoidBoneId.ThighR], b[(int)HumanoidBoneId.CalfR], 0.078f * s));
			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.CalfR, 0.65f, b[(int)HumanoidBoneId.CalfR], b[(int)HumanoidBoneId.FootR], 0.058f * s));
			outCapsules.Add(Cap(HitboxKind.Legs, HumanoidBoneId.FootR, 0.55f, b[(int)HumanoidBoneId.FootR], b[(int)HumanoidBoneId.FootR] + new Vec3(0f, 0f, 0.14f * s), 0.045f * s));

			// Close-range finger LOD (thumb + index + grouped middle/ring/pinky per hand)
			if (pose.IncludeFingers) {
				AddFingerLod(outCapsules, HitboxKind.ArmLeft, HumanoidBoneId.HandL, b[(int)HumanoidBoneId.HandL], -1f, s);
				AddFingerLod(outCapsules, HitboxKind.ArmRight, HumanoidBoneId.HandR, b[(int)HumanoidBoneId.HandR], 1f, s);
			}

			return outCapsules.Count;
		}

		private static void AddFingerLod(IList<CapsuleHitbox> list, HitboxKind kind, HumanoidBoneId bone, Vec3 hand, float sideSign, float s) {
			// Thumb
			list.Add(Cap(kind, bone, 0.50f, hand + new Vec3(sideSign * 0.025f * s, 0.01f * s, 0.015f * s),
				hand + new Vec3(sideSign * 0.055f * s, 0.03f * s, 0.055f * s), 0.013f * s));
			// Index finger
			list.Add(Cap(kind, bone, 0.50f, hand + new Vec3(sideSign * 0.012f * s, 0.008f * s, 0.032f * s),
				hand + new Vec3(sideSign * 0.014f * s, 0.008f * s, 0.095f * s), 0.011f * s));
			// Middle / Ring / Pinky cluster
			list.Add(Cap(kind, bone, 0.50f, hand + new Vec3(-sideSign * 0.012f * s, 0.0f, 0.028f * s),
				hand + new Vec3(-sideSign * 0.016f * s, -0.01f * s, 0.092f * s), 0.018f * s));
		}

		private static CapsuleHitbox Cap(HitboxKind k, HumanoidBoneId bone, float mult, Vec3 a, Vec3 b, float r) {
			return new CapsuleHitbox { Kind = k, Bone = bone, Multiplier = mult, IsSphere = false, A = a, B = b, Radius = r };
		}

		private static CapsuleHitbox Sphere(HitboxKind k, HumanoidBoneId bone, float mult, Vec3 c, float r) {
			return new CapsuleHitbox { Kind = k, Bone = bone, Multiplier = mult, IsSphere = true, A = c, B = c, Radius = r };
		}

		private static Vec3 RotatePitch(Vec3 v, float sinPitch, float cosPitch) {
			return new Vec3(v.X, v.Y * cosPitch - v.Z * sinPitch, v.Y * sinPitch + v.Z * cosPitch);
		}

		private static float Clamp01(float v) {
			return v < 0f ? 0f : (v > 1f ? 1f : v);
		}
	}
}
