using System;
using System.Collections.Generic;

namespace ShootAR.Net
{
	/// <summary>Wire protocol primitives for ShootAR LAN multiplayer.</summary>
	public static class NetProtocol
	{
		public const int Version = 1;
		public const int DefaultTcpPort = 47800;
		public const int DiscoveryPort = 47777;
		public const int MaxMessageBytes = 8192;
		public const string DiscoveryMagic = "SHOOTAR_DISCOVER_V1";
		public const string BeaconMagic = "SHOOTAR_ROOM_V1";
		public const string GameTag = "SHOOTAR-PHANTOM";

		// Message types (see NETWORK_PROTOCOL.md)
		public const string Hello = "HELLO";
		public const string HelloAck = "HELLO_ACK";
		public const string JoinRoom = "JOIN_ROOM";
		public const string JoinAccepted = "JOIN_ACCEPTED";
		public const string JoinRejected = "JOIN_REJECTED";
		public const string LeaveRoom = "LEAVE_ROOM";
		public const string PlayerJoined = "PLAYER_JOINED";
		public const string PlayerLeft = "PLAYER_LEFT";
		public const string PlayerSnapshot = "PLAYER_SNAPSHOT";
		public const string PlayerPose = "PLAYER_POSE";
		public const string PlayerReady = "PLAYER_READY";
		public const string ShootRequest = "SHOOT_REQUEST";
		public const string ShotResult = "SHOT_RESULT";
		public const string HitConfirmed = "HIT_CONFIRMED";
		public const string HealthUpdate = "HEALTH_UPDATE";
		public const string AmmoUpdate = "AMMO_UPDATE";
		public const string FlashBang = "FLASHBANG";
		public const string ReloadRequest = "RELOAD_REQUEST";
		public const string ReloadConfirmed = "RELOAD_CONFIRMED";
		public const string WeaponChange = "WEAPON_CHANGE";
		public const string WeaponChanged = "WEAPON_CHANGED";
		public const string PlayerEliminated = "PLAYER_ELIMINATED";
		public const string PlayerRespawned = "PLAYER_RESPAWNED";
		public const string MatchStart = "MATCH_START";
		public const string MatchEnd = "MATCH_END";
		public const string LobbyState = "LOBBY_STATE";
		public const string Heartbeat = "HEARTBEAT";
		public const string Ping = "PING";
		public const string Pong = "PONG";
		public const string ServerShutdown = "SERVER_SHUTDOWN";
		public const string AmmoBoxSpawn = "AMMO_BOX_SPAWN";
		public const string AmmoBoxCollected = "AMMO_BOX_COLLECTED";
		public const string PickupRequest = "PICKUP_REQUEST";
		public const string FlagEvent = "FLAG_EVENT";
		public const string Error = "ERROR";

		private static readonly HashSet<string> ValidTypes = new HashSet<string>(new string[] {
			Hello, HelloAck, JoinRoom, JoinAccepted, JoinRejected, LeaveRoom, PlayerJoined, PlayerLeft,
			PlayerSnapshot, PlayerPose, PlayerReady, ShootRequest, ShotResult, HitConfirmed, HealthUpdate,
			AmmoUpdate, ReloadRequest, ReloadConfirmed, WeaponChange, WeaponChanged, PlayerEliminated,
			PlayerRespawned, MatchStart, MatchEnd, LobbyState, Heartbeat, Ping, Pong, ServerShutdown,
			AmmoBoxSpawn, AmmoBoxCollected, PickupRequest, FlagEvent, Error
		});

		public static bool IsKnownType(string type) {
			return type != null && ValidTypes.Contains(type);
		}

		public static string SanitizeName(string raw, string fallback = "Player") {
			if (raw == null) return fallback;
			var sb = new System.Text.StringBuilder();
			foreach (char c in raw.Trim()) {
				if (char.IsControl(c)) continue;
				if (c == '<' || c == '>') continue;
				sb.Append(c);
				if (sb.Length >= 16) break;
			}
			string s = sb.ToString().Trim();
			return s.Length == 0 ? fallback : s;
		}
	}

	public sealed class NetMessage
	{
		public string Type;
		public string PlayerId;
		public long Seq;
		public long Timestamp;
		public Dictionary<string, object> Payload = new Dictionary<string, object>();

		public NetMessage() { }

		public NetMessage(string type, string playerId, long seq, long timestamp) {
			Type = type;
			PlayerId = playerId ?? "";
			Seq = seq;
			Timestamp = timestamp;
		}

		public Dictionary<string, object> ToDict() {
			var d = new Dictionary<string, object>();
			d["type"] = Type;
			d["playerId"] = PlayerId ?? "";
			d["seq"] = Seq;
			d["timestamp"] = Timestamp;
			d["payload"] = Payload ?? new Dictionary<string, object>();
			return d;
		}

		public string ToJson() {
			return Json.Serialize(ToDict());
		}

		/// <summary>Parse and validate an incoming envelope. Returns null when invalid.</summary>
		public static NetMessage Parse(string raw, out string error) {
			error = null;
			if (raw == null) { error = "empty message"; return null; }
			if (raw.Length > NetProtocol.MaxMessageBytes) { error = "message too large"; return null; }
			object parsed;
			if (!Json.TryParse(raw, out parsed)) { error = "invalid json"; return null; }
			var d = Json.AsDict(parsed);
			if (d == null) { error = "envelope must be object"; return null; }
			string type = Json.GetString(d, "type", "");
			if (!NetProtocol.IsKnownType(type)) { error = "unknown message type"; return null; }
			string pid = Json.GetString(d, "playerId", "");
			if (pid.Length > 48) { error = "playerId too long"; return null; }
			double seqD = Json.GetDouble(d, "seq", -1);
			double tsD = Json.GetDouble(d, "timestamp", 0);
			if (seqD < 0 || double.IsNaN(seqD) || double.IsInfinity(seqD)) { error = "invalid seq"; return null; }
			if (tsD < 0 || double.IsNaN(tsD) || double.IsInfinity(tsD)) { error = "invalid timestamp"; return null; }
			var payload = Json.GetDict(d, "payload");
			if (payload == null) payload = new Dictionary<string, object>();
			var msg = new NetMessage(type, pid, (long)Math.Min(seqD, 9e15), (long)Math.Min(tsD, 9e15));
			msg.Payload = payload;
			return msg;
		}
	}
}
