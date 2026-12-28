using System;
using System.Collections.Generic;

namespace ShootAR.Net
{
	public enum HitboxKind { None = 0, Head = 1, Torso = 2, ArmLeft = 3, ArmRight = 4, Legs = 5 }

	/// <summary>Shape of one server-authoritative hitbox in player-local space (feet = origin, +Z forward).</summary>
	public struct HitboxDef
	{
		public HitboxKind Kind;
		public float Multiplier;
		public bool IsSphere;
		public Vec3 Center;
		public Vec3 HalfExtents; // box half extents, or (radius, radius, radius) for sphere
	}

	public struct PlayerHit
	{
		public HitboxKind Kind;
		public float Distance;
		public float Multiplier;
		public Vec3 Point;
	}

	public struct PlayerTarget
	{
		public string PlayerId;
		public Vec3 Pos;      // feet position
		public float YawDeg;
		public float Height;  // player height in meters (1.40 < h < 2.00; 0 => BasePlayerHeight)
		public bool HasPose;
		public HumanoidPoseInput Pose;
	}

	public struct TargetHit
	{
		public string PlayerId;
		public HitboxKind Kind;
		public float Distance;
		public float Multiplier;
		public Vec3 Point;
	}

	/// <summary>
	/// Pure hitbox math shared by the LAN server (damage validation) and tests.
	/// Player-local space: origin at the feet, +Y up, +Z forward, +X right.
	/// </summary>
	public static class Hitboxes
	{
		public const float EyeHeight = 1.62f;
		public const float BasePlayerHeight = 1.75f;
		public const float DefaultPlayerHeight = 1.70f;
		public const float MinPlayerHeight = 1.40f;
		public const float MaxPlayerHeight = 2.00f;
		public const float ArenaRadius = 14.5f;
		public const float BoundsRadius = 13.0f;
		public const float MaxPitch = 85f;

		public static bool IsValidHeight(float h) {
			return !float.IsNaN(h) && !float.IsInfinity(h) && h > MinPlayerHeight && h < MaxPlayerHeight;
		}

		public static float ScaleForHeight(float heightMeters) {
			float h = heightMeters > 0f ? heightMeters : BasePlayerHeight;
			if (h < MinPlayerHeight) h = MinPlayerHeight;
			if (h > MaxPlayerHeight) h = MaxPlayerHeight;
			return h / BasePlayerHeight;
		}

		public static float EyeHeightFor(float heightMeters) {
			return EyeHeight * ScaleForHeight(heightMeters);
		}

		// 10-part standing humanoid silhouette hitbox (~1.75 m tall, player-local space: feet = origin).
		// Proportions match the anatomical silhouette: head, neck, chest, waist/pelvis, upper arms, forearms/hands, left/right legs.
		public static readonly HitboxDef[] Defs = new HitboxDef[] {
			// Head + neck
			new HitboxDef { Kind = HitboxKind.Head,     Multiplier = 2.00f, IsSphere = true,  Center = new Vec3(0f, 1.63f, 0f),     HalfExtents = new Vec3(0.125f, 0.125f, 0.125f) },
			new HitboxDef { Kind = HitboxKind.Head,     Multiplier = 1.50f, IsSphere = false, Center = new Vec3(0f, 1.49f, 0f),     HalfExtents = new Vec3(0.055f, 0.055f, 0.055f) },
			// Upper torso / chest & shoulders
			new HitboxDef { Kind = HitboxKind.Torso,    Multiplier = 1.00f, IsSphere = false, Center = new Vec3(0f, 1.28f, 0f),     HalfExtents = new Vec3(0.20f, 0.17f, 0.115f) },
			// Waist / pelvis
			new HitboxDef { Kind = HitboxKind.Torso,    Multiplier = 0.95f, IsSphere = false, Center = new Vec3(0f, 0.96f, 0f),     HalfExtents = new Vec3(0.155f, 0.15f, 0.105f) },
			// Left arm (upper arm + forearm/hand)
			new HitboxDef { Kind = HitboxKind.ArmLeft,  Multiplier = 0.75f, IsSphere = false, Center = new Vec3(-0.275f, 1.25f, 0f), HalfExtents = new Vec3(0.06f, 0.15f, 0.06f) },
			new HitboxDef { Kind = HitboxKind.ArmLeft,  Multiplier = 0.70f, IsSphere = false, Center = new Vec3(-0.315f, 0.94f, 0f), HalfExtents = new Vec3(0.05f, 0.16f, 0.05f) },
			// Right arm (upper arm + forearm/hand)
			new HitboxDef { Kind = HitboxKind.ArmRight, Multiplier = 0.75f, IsSphere = false, Center = new Vec3(0.275f, 1.25f, 0f),  HalfExtents = new Vec3(0.06f, 0.15f, 0.06f) },
			new HitboxDef { Kind = HitboxKind.ArmRight, Multiplier = 0.70f, IsSphere = false, Center = new Vec3(0.315f, 0.94f, 0f),  HalfExtents = new Vec3(0.05f, 0.16f, 0.05f) },
			// Left & right legs (thigh + calf/foot)
			new HitboxDef { Kind = HitboxKind.Legs,     Multiplier = 0.70f, IsSphere = false, Center = new Vec3(-0.10f, 0.41f, 0f),  HalfExtents = new Vec3(0.08f, 0.41f, 0.085f) },
			new HitboxDef { Kind = HitboxKind.Legs,     Multiplier = 0.70f, IsSphere = false, Center = new Vec3(0.10f, 0.41f, 0f),   HalfExtents = new Vec3(0.08f, 0.41f, 0.085f) }
		};

		public static HitboxDef Def(HitboxKind kind) {
			for (int i = 0; i < Defs.Length; i++) if (Defs[i].Kind == kind) return Defs[i];
			return Defs[0];
		}

		public static Vec3 Eye(Vec3 feet) { return new Vec3(feet.X, feet.Y + EyeHeight, feet.Z); }
		public static Vec3 EyeFor(Vec3 feet, float heightMeters) { return new Vec3(feet.X, feet.Y + EyeHeightFor(heightMeters), feet.Z); }

		/// <summary>World delta -> player-local delta (inverse of yaw rotation around +Y).</summary>
		public static Vec3 ToLocal(Vec3 worldDelta, float yawDeg) {
			float yaw = yawDeg * (float)(Math.PI / 180.0);
			float c = (float)Math.Cos(yaw), s = (float)Math.Sin(yaw);
			return new Vec3(worldDelta.X * c - worldDelta.Z * s, worldDelta.Y, worldDelta.X * s + worldDelta.Z * c);
		}

		public static Vec3 ToWorld(Vec3 localDelta, float yawDeg) {
			float yaw = yawDeg * (float)(Math.PI / 180.0);
			float c = (float)Math.Cos(yaw), s = (float)Math.Sin(yaw);
			return new Vec3(localDelta.X * c + localDelta.Z * s, localDelta.Y, -localDelta.X * s + localDelta.Z * c);
		}

		/// <summary>Ray (world space) against one player's hitboxes scaled to their body height. Returns nearest hit.</summary>
		public static bool RaycastPlayer(Vec3 origin, Vec3 dir, Vec3 feetPos, float yawDeg, float maxDist, out PlayerHit best, float heightMeters = BasePlayerHeight) {
			best = default(PlayerHit);
			float bestT = maxDist;
			bool any = false;
			float scale = ScaleForHeight(heightMeters);

			// Work in player-local space (ray origin/direction rotated by -yaw).
			Vec3 lo = ToLocal(origin - feetPos, yawDeg);
			Vec3 ld = ToLocal(dir, yawDeg);
			float ldLen = ld.Length();
			if (ldLen < 1e-6f) return false;
			ld = ld / ldLen;
			// Parameter t stays identical because rotation preserves length.

			for (int i = 0; i < Defs.Length; i++) {
				HitboxDef h = Defs[i];
				Vec3 c = h.Center * scale;
				Vec3 he = h.HalfExtents * scale;
				float t;
				if (h.IsSphere) {
					if (!RaySphere(lo, ld, c, he.X, out t)) continue;
				}
				else {
					if (!RayBox(lo, ld, c, he, out t)) continue;
				}
				if (t >= 0f && t <= bestT) {
					bestT = t;
					best.Kind = h.Kind;
					best.Distance = t;
					best.Multiplier = h.Multiplier;
					any = true;
				}
			}

			if (any) best.Point = origin + dir * bestT;
			return any;
		}

		/// <summary>Ray (world space) against an animated capsule-based humanoid skeleton (with close-range finger LOD).</summary>
		public static bool RaycastPlayerPose(Vec3 origin, Vec3 dir, Vec3 feetPos, float yawDeg, float maxDist,
			HumanoidPoseInput pose, out PlayerHit best, float heightMeters = BasePlayerHeight) {
			best = default(PlayerHit);
			float bestT = maxDist;
			bool any = false;

			Vec3 lo = ToLocal(origin - feetPos, yawDeg);
			Vec3 ld = ToLocal(dir, yawDeg);
			float ldLen = ld.Length();
			if (ldLen < 1e-6f) return false;
			ld = ld / ldLen;

			var capsules = new List<CapsuleHitbox>(24);
			HumanoidPose.BuildCapsules(pose, heightMeters, capsules);

			for (int i = 0; i < capsules.Count; i++) {
				CapsuleHitbox cap = capsules[i];
				float t;
				if (cap.IsSphere) {
					if (!RaySphere(lo, ld, cap.A, cap.Radius, out t)) continue;
				}
				else {
					if (!RayCapsule(lo, ld, cap.A, cap.B, cap.Radius, out t)) continue;
				}
				if (t >= 0f && t <= bestT) {
					bestT = t;
					best.Kind = cap.Kind;
					best.Distance = t;
					best.Multiplier = cap.Multiplier;
					any = true;
				}
			}

			if (any) best.Point = origin + dir.Normalized() * bestT;
			return any;
		}

		/// <summary>Exact ray-capsule intersection (infinite cylinder clipped to [A,B] + end-cap spheres).</summary>
		public static bool RayCapsule(Vec3 o, Vec3 d, Vec3 a, Vec3 b, float r, out float t) {
			t = 0f;
			Vec3 ba = b - a;
			float baLenSq = Vec3.Dot(ba, ba);
			if (baLenSq < 1e-6f) return RaySphere(o, d, a, r, out t);

			float bestT = float.PositiveInfinity;
			bool hit = false;

			Vec3 oa = o - a;
			float baba = baLenSq;
			float bard = Vec3.Dot(ba, d);
			float baoa = Vec3.Dot(ba, oa);
			float rdoa = Vec3.Dot(d, oa);
			float oaoa = Vec3.Dot(oa, oa);

			float aa = baba - bard * bard;
			float bb = baba * rdoa - baoa * bard;
			float cc = baba * oaoa - baoa * baoa - r * r * baba;
			float h = bb * bb - aa * cc;

			if (h >= 0f && aa > 1e-6f) {
				float ct = (-bb - (float)Math.Sqrt(h)) / aa;
				if (ct >= 0f) {
					float y = baoa + ct * bard;
					if (y >= 0f && y <= baba) {
						bestT = ct;
						hit = true;
					}
				}
			}

			float ts;
			if (RaySphere(o, d, a, r, out ts) && ts < bestT) { bestT = ts; hit = true; }
			if (RaySphere(o, d, b, r, out ts) && ts < bestT) { bestT = ts; hit = true; }

			if (hit) { t = bestT; return true; }
			return false;
		}

		/// <summary>Nearest hit across several players.</summary>
		public static bool RaycastTargets(Vec3 origin, Vec3 dir, IList<PlayerTarget> targets, float maxDist,
			string ignorePlayerId, out TargetHit hit) {
			hit = default(TargetHit);
			bool found = false;
			float bestT = maxDist;
			for (int i = 0; i < targets.Count; i++) {
				PlayerTarget tgt = targets[i];
				if (tgt.PlayerId == null || tgt.PlayerId == ignorePlayerId) continue;
				PlayerHit ph;
				bool hitOk;
				if (tgt.HasPose) {
					HumanoidPoseInput pose = tgt.Pose;
					pose.IncludeFingers = (tgt.Pos - origin).Length() <= HumanoidPose.FingerLodDistance;
					hitOk = RaycastPlayerPose(origin, dir, tgt.Pos, tgt.YawDeg, bestT, pose, out ph, tgt.Height);
				}
				else {
					hitOk = RaycastPlayer(origin, dir, tgt.Pos, tgt.YawDeg, bestT, out ph, tgt.Height);
				}
				if (!hitOk) continue;
				if (ph.Distance <= bestT) {
					bestT = ph.Distance;
					hit.PlayerId = tgt.PlayerId;
					hit.Kind = ph.Kind;
					hit.Distance = ph.Distance;
					hit.Multiplier = ph.Multiplier;
					hit.Point = ph.Point;
					found = true;
				}
			}
			return found;
		}

		public static bool RaySphere(Vec3 o, Vec3 d, Vec3 center, float radius, out float t) {
			t = 0f;
			Vec3 oc = o - center;
			float b = Vec3.Dot(oc, d);
			float c = Vec3.Dot(oc, oc) - radius * radius;
			float disc = b * b - c;
			if (disc < 0f) return false;
			float sq = (float)Math.Sqrt(disc);
			float t0 = -b - sq;
			float t1 = -b + sq;
			if (t0 > 0f) { t = t0; return true; }
			if (t1 > 0f) { t = t1; return true; }
			return false;
		}

		public static bool RayBox(Vec3 o, Vec3 d, Vec3 center, Vec3 half, out float t) {
			t = 0f;
			Vec3 rel = o - center;
			float tmin = float.NegativeInfinity;
			float tmax = float.PositiveInfinity;
			float[] oo = { rel.X, rel.Y, rel.Z };
			float[] dd = { d.X, d.Y, d.Z };
			float[] hh = { half.X, half.Y, half.Z };
			for (int a = 0; a < 3; a++) {
				if (Math.Abs(dd[a]) < 1e-8f) {
					if (oo[a] < -hh[a] || oo[a] > hh[a]) return false;
				}
				else {
					float inv = 1f / dd[a];
					float t1 = (-hh[a] - oo[a]) * inv;
					float t2 = (hh[a] - oo[a]) * inv;
					if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
					if (t1 > tmin) tmin = t1;
					if (t2 < tmax) tmax = t2;
					if (tmin > tmax) return false;
				}
			}
			if (tmax < 0f) return false;
			t = tmin > 0f ? tmin : tmax;
			return t > 0f;
		}

		/// <summary>Random direction inside the weapon's spread cone (half-angle in degrees).</summary>
		public static Vec3 ApplySpread(Vec3 dir, float spreadDeg, NetRng rng) {
			Vec3 d = dir.Normalized();
			if (spreadDeg <= 0.0001f || d.LengthSquared() < 0.5f) return d;
			float u1 = rng.NextFloat();
			float u2 = rng.NextFloat();
			float radius = (float)Math.Tan(spreadDeg * Math.PI / 180.0) * (float)Math.Sqrt(u1);
			float ang = u2 * 2f * (float)Math.PI;
			Vec3 up = Math.Abs(d.Y) > 0.98f ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
			Vec3 right = Vec3.Cross(up, d).Normalized();
			Vec3 localUp = Vec3.Cross(d, right).Normalized();
			Vec3 outDir = d + right * ((float)Math.Cos(ang) * radius) + localUp * ((float)Math.Sin(ang) * radius);
			return outDir.Normalized();
		}

		/// <summary>Where a missed ray visually lands: arena floor/wall or max range.</summary>
		public static Vec3 ArenaHitPoint(Vec3 origin, Vec3 dir, float maxDist) {
			float bestT = maxDist;
			// Floor (y = 0)
			if (dir.Y < -1e-5f) {
				float tf = -origin.Y / dir.Y;
				if (tf > 0f && tf < bestT) bestT = tf;
			}
			// Cylinder wall |xz| = ArenaRadius
			float a = dir.X * dir.X + dir.Z * dir.Z;
			float b = 2f * (origin.X * dir.X + origin.Z * dir.Z);
			float c = origin.X * origin.X + origin.Z * origin.Z - ArenaRadius * ArenaRadius;
			if (a > 1e-6f && c > 0f) {
				float disc = b * b - 4f * a * c;
				if (disc >= 0f) {
					float tw = (-b + (float)Math.Sqrt(disc)) / (2f * a);
					if (tw > 0f && tw < bestT) bestT = tw;
				}
			}
			else if (a > 1e-6f) {
				float disc = b * b - 4f * a * c;
				if (disc >= 0f) {
					float tw = (-b + (float)Math.Sqrt(disc)) / (2f * a);
					if (tw > 0f && tw < bestT) bestT = tw;
				}
			}
			return origin + dir * bestT;
		}

		public static int SlotCount { get { return 8; } }

		/// <summary>Fixed virtual-arena spawn point for a slot (ring facing the centre).</summary>
		public static Vec3 SpawnPosition(int slot, out float yawDeg) {
			double theta = (slot % SlotCount) * (Math.PI * 2.0 / SlotCount);
			float x = (float)Math.Sin(theta) * 9.0f;
			float z = (float)Math.Cos(theta) * 9.0f;
			yawDeg = YawToward(new Vec3(x, 0f, z), Vec3.Zero);
			return new Vec3(x, 0f, z);
		}

		public static float YawToward(Vec3 from, Vec3 to) {
			Vec3 d = to - from;
			return (float)(Math.Atan2(d.X, d.Z) * 180.0 / Math.PI);
		}

		/// <summary>Open-world map: keep the feet on the floor plane with no boundary clamp.</summary>
		public static Vec3 ClampToArena(Vec3 pos) {
			return new Vec3(pos.X, 0f, pos.Z);
		}

		public static float ClampPitch(float pitchDeg) {
			if (pitchDeg < -MaxPitch) return -MaxPitch;
			if (pitchDeg > MaxPitch) return MaxPitch;
			return pitchDeg;
		}

		/// <summary>Normalize an angle to (-180, 180].</summary>
		public static float NormalizeAngle(float deg) {
			while (deg > 180f) deg -= 360f;
			while (deg <= -180f) deg += 360f;
			return deg;
		}

		/// <summary>Shortest signed difference target - current in degrees.</summary>
		public static float AngleDelta(float current, float target) {
			return NormalizeAngle(target - current);
		}
	}
}
