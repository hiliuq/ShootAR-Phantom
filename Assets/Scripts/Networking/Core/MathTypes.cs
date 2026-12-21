using System;

namespace ShootAR.Net
{
	/// <summary>Minimal 3D vector for the Unity-independent LAN core.</summary>
	public struct Vec3
	{
		public float X, Y, Z;

		public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }

		public static Vec3 Zero { get { return new Vec3(0, 0, 0); } }
		public static Vec3 Up { get { return new Vec3(0, 1, 0); } }

		public static Vec3 operator +(Vec3 a, Vec3 b) { return new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
		public static Vec3 operator -(Vec3 a, Vec3 b) { return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
		public static Vec3 operator -(Vec3 a) { return new Vec3(-a.X, -a.Y, -a.Z); }
		public static Vec3 operator *(Vec3 a, float s) { return new Vec3(a.X * s, a.Y * s, a.Z * s); }
		public static Vec3 operator *(float s, Vec3 a) { return new Vec3(a.X * s, a.Y * s, a.Z * s); }
		public static Vec3 operator /(Vec3 a, float s) { return new Vec3(a.X / s, a.Y / s, a.Z / s); }

		public static float Dot(Vec3 a, Vec3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
		public static Vec3 Cross(Vec3 a, Vec3 b) {
			return new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
		}
		public static Vec3 Lerp(Vec3 a, Vec3 b, float t) { return a + (b - a) * t; }
		public float Length() { return (float)Math.Sqrt(X * X + Y * Y + Z * Z); }
		public float LengthSquared() { return X * X + Y * Y + Z * Z; }
		public float LengthXZ() { return (float)Math.Sqrt(X * X + Z * Z); }

		public Vec3 Normalized() {
			float l = Length();
			if (l < 1e-6f) return Zero;
			return this / l;
		}

		public static float Distance(Vec3 a, Vec3 b) { return (a - b).Length(); }

		public bool IsFinite() {
			return !(float.IsNaN(X) || float.IsNaN(Y) || float.IsNaN(Z) ||
				float.IsInfinity(X) || float.IsInfinity(Y) || float.IsInfinity(Z));
		}

		public override string ToString() {
			return "(" + X.ToString("0.00") + ", " + Y.ToString("0.00") + ", " + Z.ToString("0.00") + ")";
		}
	}

	/// <summary>Deterministic xorshift RNG (server spread, tokens, ids).</summary>
	public sealed class NetRng
	{
		private uint state;
		public NetRng(uint seed) { state = seed == 0 ? 0x9E3779B9u : seed; }

		public uint NextUInt() {
			uint x = state;
			x ^= x << 13; x ^= x >> 17; x ^= x << 5;
			state = x;
			return x;
		}
		public float NextFloat() { return (NextUInt() & 0x00FFFFFFu) / 16777216.0f; }
		public float Range(float a, float b) { return a + (b - a) * NextFloat(); }
		public int Range(int a, int bExclusive) { return a + (int)(NextUInt() % (uint)Math.Max(1, bExclusive - a)); }
	}
}
