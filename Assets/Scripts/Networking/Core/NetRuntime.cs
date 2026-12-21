using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;

namespace ShootAR.Net
{
	/// <summary>Monotonic clock shared by the LAN host and client sessions.</summary>
	public static class NetClock
	{
		private static readonly Stopwatch Watch = Stopwatch.StartNew();
		public static double NowSeconds() { return Watch.Elapsed.TotalSeconds; }
		public static long NowMs() { return Watch.ElapsedMilliseconds; }
	}

	/// <summary>Small lock-based FIFO queue used to hand data between network threads and the Unity main thread.</summary>
	public sealed class QueueLite<T>
	{
		private readonly Queue<T> queue = new Queue<T>();
		private readonly object gate = new object();

		public void Enqueue(T item) { lock (gate) { queue.Enqueue(item); } }

		public int Drain(List<T> into) {
			lock (gate) {
				int n = queue.Count;
				while (queue.Count > 0) into.Add(queue.Dequeue());
				return n;
			}
		}

		public int Count { get { lock (gate) { return queue.Count; } } }
		public void Clear() { lock (gate) { queue.Clear(); } }
	}

	/// <summary>Cryptographic randomness helpers for tokens, WS keys and room codes.</summary>
	public static class NetRandom
	{
		public static byte[] Bytes(int count) {
			var b = new byte[count];
			using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
			return b;
		}

		public static string Hex(int bytes) {
			byte[] b = Bytes(bytes);
			var sb = new System.Text.StringBuilder(bytes * 2);
			for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
			return sb.ToString();
		}

		/// <summary>Human-friendly room code (4 characters, no ambiguous 0/O/1/I).</summary>
		public static string RoomCode() {
			const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
			byte[] b = Bytes(4);
			var chars = new char[4];
			for (int i = 0; i < 4; i++) chars[i] = alphabet[b[i] % alphabet.Length];
			return new string(chars);
		}

		public static string Base64(byte[] data) { return Convert.ToBase64String(data); }

		public static string Sha1Base64(string text) {
			using (var sha = SHA1.Create()) {
				byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
				return Convert.ToBase64String(hash);
			}
		}
	}
}
