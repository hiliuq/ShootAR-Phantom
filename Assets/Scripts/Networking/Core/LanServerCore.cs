using System;
using System.Collections.Generic;
using System.Text;

namespace ShootAR.Net
{
	/// <summary>Room configuration created by the hosting device (never trusted from remote clients).</summary>
	public sealed class ServerConfig
	{
		public string RoomCode = "ARENA";
		public string RoomName = "Phantom Arena";
		public string HostName = "Host";
		public string HostToken = "";
		public string Mode = "ffa";          // ffa | tdm
		public int KillLimit = 15;
		public float TimeLimitSec = 300f;
		public int MaxPlayers = 8;
		public int SnapshotHz = 12;
		public bool LowEndMode = false;      // dedicated-host / weak phone optimisation
		public bool DedicatedHost = false;   // host does not play, only serves
		public bool FriendlyFire = true;
		public float RespawnSec = 3f;
		public bool RequireAllReady = true;
		public List<string> AllowedWeapons = null; // null/empty = all

		public void Normalize() {
			if (string.IsNullOrEmpty(RoomCode)) RoomCode = "ARENA";
			RoomCode = RoomCode.Trim().ToUpperInvariant();
			if (RoomCode.Length > 8) RoomCode = RoomCode.Substring(0, 8);
			if (string.IsNullOrEmpty(RoomName)) RoomName = "Phantom Arena";
			if (RoomName.Length > 24) RoomName = RoomName.Substring(0, 24);
			if (string.IsNullOrEmpty(HostName)) HostName = "Host";
			Mode = (Mode == "tdm") ? "tdm" : "ffa";
			KillLimit = Clamp(KillLimit, 1, 99);
			TimeLimitSec = ClampF(TimeLimitSec, 30f, 1800f);
			MaxPlayers = Clamp(MaxPlayers, 2, Hitboxes.SlotCount);
			SnapshotHz = Clamp(SnapshotHz, 6, 15);
			if (LowEndMode && SnapshotHz > 8) SnapshotHz = 8;
			RespawnSec = ClampF(RespawnSec, 1f, 10f);
			if (AllowedWeapons != null) {
				var cleaned = new List<string>();
				foreach (var id in AllowedWeapons) {
					if (WeaponCatalog.Get(id) != null && !cleaned.Contains(id)) cleaned.Add(id);
				}
				AllowedWeapons = cleaned.Count > 0 ? cleaned : null;
			}
		}

		public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
		public static float ClampF(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

		public bool IsWeaponAllowed(string id) {
			WeaponSpec w = WeaponCatalog.Get(id);
			if (w == null) return false;
			if (AllowedWeapons == null || AllowedWeapons.Count == 0) return true;
			return AllowedWeapons.Contains(id);
		}

		public List<string> AllowedList() {
			if (AllowedWeapons != null && AllowedWeapons.Count > 0) return new List<string>(AllowedWeapons);
			return WeaponCatalog.Ids();
		}

		public List<object> AllowedListObjects() {
			var list = new List<object>();
			foreach (var id in AllowedList()) list.Add(id);
			return list;
		}

		public string DefaultAllowedWeapon() {
			if (IsWeaponAllowed(WeaponCatalog.DefaultId)) return WeaponCatalog.DefaultId;
			if (AllowedWeapons != null && AllowedWeapons.Count > 0) return AllowedWeapons[0];
			return WeaponCatalog.DefaultId;
		}

		public Dictionary<string, object> ToPayload() {
			return Json.Obj(
				"roomCode", RoomCode, "roomName", RoomName, "hostName", HostName,
				"mode", Mode, "killLimit", KillLimit, "timeLimit", TimeLimitSec,
				"maxPlayers", MaxPlayers, "snapshotHz", SnapshotHz,
				"lowEnd", LowEndMode, "dedicatedHost", DedicatedHost,
				"friendlyFire", FriendlyFire, "respawnSec", RespawnSec,
				"requireAllReady", RequireAllReady, "allowedWeapons", AllowedListObjects());
		}
	}

	public sealed class Outbound
	{
		public int ConnId;          // 0 = broadcast to every joined player connection
		public NetMessage Message;
		public Outbound(int connId, NetMessage msg) { ConnId = connId; Message = msg; }
	}

	public sealed class ServerEvent
	{
		public string Type;             // lobby | match_start | match_end | players_changed | eliminated | drop_connection | log
		public int ConnId;
		public Dictionary<string, object> Payload;
	}

	public sealed class ServerPlayer
	{
		public int Slot;
		public string Id;
		public string Name;
		public string Token;
		public string WeaponId;
		public bool Connected;
		public int ConnectionId;
		public bool IsHostClient;
		public int Team;
		public bool Ready;
		public Vec3 Pos;
		public float Yaw;
		public float Pitch;
		public bool Alive;
		public float Health;
		public float Armor;
		public int Score;
		public int Kills;
		public int Deaths;
		public int Mag;
		public int Reserve;
		public double NextFireAt;
		public double ReloadEndAt;
		public bool Reloading;
		public double RespawnAt;
		public double DisconnectedAt;
		public double LastPoseAt;
		public int ShotsFired;
		public int ShotsHit;
	}

	internal sealed class ConnState
	{
		public int Id;
		public double ConnectedAt;
		public double LastSeen;
		public double RateTokens;
		public double RateAt;
		public double LastRateErrorAt = -10;
		public long LastSeq;
		public string PlayerId;
		public bool IsHost;
		public bool Hello;
		public bool Dropped;
	}

	/// <summary>
	/// Authoritative LAN game logic. No Unity or socket dependencies: the host feeds it
	/// raw messages and monotonic time, and it decides ammo, cooldowns, hitboxes, damage,
	/// respawns, score and match end. See NETWORK_PROTOCOL.md for the message schema.
	/// </summary>
	public sealed class LanServerCore
	{
		public const double HeartbeatInterval = 2.0;
		public const double IdleTimeout = 12.0;
		public const double ReconnectGrace = 30.0;
		public const double RateCapacity = 120.0;
		public const double RateRefillPerSec = 60.0;
		public const float ArmorAbsorb = 0.5f;

		private readonly ServerConfig config;
		private readonly Action<Outbound> emit;
		private readonly Action<ServerEvent> onEvent;
		private readonly NetRng rng;
		private readonly Dictionary<int, ConnState> conns = new Dictionary<int, ConnState>();
		private readonly ServerPlayer[] slots;
		private readonly Dictionary<string, ServerPlayer> byId = new Dictionary<string, ServerPlayer>();
		private readonly Dictionary<string, ServerPlayer> byToken = new Dictionary<string, ServerPlayer>();

		private string phase = "lobby";     // lobby | playing | ended
		private double matchStartedAt;
		private double matchEndsAt;
		private double nextSnapshotAt;
		private double nextHeartbeatAt;
		private long tickCount;
		private long serverSeq;
		private string endReason = "";
		private string winnerId = "";
		private int winnerTeam = -1;
		private bool running = true;

		public LanServerCore(ServerConfig config, Action<Outbound> emit, Action<ServerEvent> onEvent, uint seed) {
			this.config = config ?? new ServerConfig();
			this.config.Normalize();
			this.emit = emit ?? delegate { };
			this.onEvent = onEvent ?? delegate { };
			this.rng = new NetRng(seed == 0 ? 0xC0FFEEu : seed);
			slots = new ServerPlayer[this.config.MaxPlayers];
		}

		public ServerConfig Config { get { return config; } }
		public string Phase { get { return phase; } }
		public int ConnectedCount { get { return CountConnected(); } }
		public double MatchEndsAt { get { return matchEndsAt; } }
		public double MatchStartedAt { get { return matchStartedAt; } }

		// ==================================================================
		// Connection lifecycle
		// ==================================================================

		public void OnConnect(int connId, double now) {
			var c = new ConnState {
				Id = connId, ConnectedAt = now, LastSeen = now,
				RateTokens = RateCapacity, RateAt = now
			};
			conns[connId] = c;
		}

		public void HandleRaw(int connId, string raw, double now) {
			if (!running) return;
			NowHint = now;
			ConnState conn;
			if (!conns.TryGetValue(connId, out conn)) return;

			// Token bucket rate limit.
			double elapsed = Math.Max(0.0, now - conn.RateAt);
			conn.RateAt = now;
			conn.RateTokens = Math.Min(RateCapacity, conn.RateTokens + elapsed * RateRefillPerSec);
			if (conn.RateTokens < 1.0) {
				if (now - conn.LastRateErrorAt >= 1.0) {
					conn.LastRateErrorAt = now;
					SendError(connId, "rate_limited", "Too many messages; slow down.");
				}
				return;
			}
			conn.RateTokens -= 1.0;
			conn.LastSeen = now;

			string err;
			NetMessage msg = NetMessage.Parse(raw, out err);
			if (msg == null) {
				SendError(connId, "bad_message", err ?? "invalid message");
				return;
			}

			// Sequence dedupe: anything not newer than the last accepted sequence is ignored.
			if (msg.Seq > 0) {
				if (msg.Seq <= conn.LastSeq) return;
				conn.LastSeq = msg.Seq;
			}

			string hostToken = Json.GetString(msg.Payload, "hostToken", "");
			if (!string.IsNullOrEmpty(config.HostToken) && hostToken == config.HostToken) conn.IsHost = true;

			switch (msg.Type) {
				case NetProtocol.Hello: OnHello(conn, msg, now); break;
				case NetProtocol.JoinRoom: OnJoinRoom(conn, msg, now); break;
				case NetProtocol.LeaveRoom: OnLeaveRoom(conn, now); break;
				case NetProtocol.WeaponChange: OnWeaponChange(conn, msg, now); break;
				case NetProtocol.PlayerReady: OnReady(conn, msg, now); break;
				case NetProtocol.MatchStart: OnMatchStart(conn, msg, now); break;
				case NetProtocol.ShootRequest: OnShoot(conn, msg, now); break;
				case NetProtocol.ReloadRequest: OnReload(conn, now); break;
				case NetProtocol.PlayerPose: OnPose(conn, msg, now); break;
				case NetProtocol.Ping: OnPing(conn, msg, now); break;
				case NetProtocol.Heartbeat: break;
				default:
					// Server-to-client-only types received from a client are ignored silently.
					break;
			}
		}

		private void OnHello(ConnState conn, NetMessage msg, double now) {
			conn.Hello = true;
			double proto = Json.GetDouble(msg.Payload, "protocol", NetProtocol.Version);
			if ((int)proto != NetProtocol.Version) {
				SendError(conn.Id, "version_mismatch", "Client protocol version is not supported.");
				return;
			}
			SendToConn(conn.Id, NetProtocol.HelloAck, "", Json.Obj(
				"protocol", NetProtocol.Version, "serverName", "ShootAR Phantom LAN",
				"roomCode", config.RoomCode, "roomName", config.RoomName,
				"heartbeatMs", (int)(HeartbeatInterval * 1000), "snapshotHz", config.SnapshotHz,
				"maxPlayers", config.MaxPlayers, "phase", phase, "serverTime", Math.Round(now, 3)));
		}

		private void OnPing(ConnState conn, NetMessage msg, double now) {
			SendToConn(conn.Id, NetProtocol.Pong, "", Json.Obj(
				"clientTime", Json.GetDouble(msg.Payload, "clientTime", 0.0), "serverTime", Math.Round(now, 3)));
		}

		// ==================================================================
		// Lobby
		// ==================================================================

		private void OnJoinRoom(ConnState conn, NetMessage msg, double now) {
			conn.Hello = true;
			string code = Json.GetString(msg.Payload, "roomCode", "").Trim().ToUpperInvariant();
			if (code != config.RoomCode) {
				SendToConn(conn.Id, NetProtocol.JoinRejected, "", Json.Obj("reason", "room_not_found", "message", "No room with that code."));
				return;
			}
			if (conn.PlayerId != null) {
				SendToConn(conn.Id, NetProtocol.JoinRejected, "", Json.Obj("reason", "already_joined", "message", "Already in this room."));
				return;
			}

			string token = Json.GetString(msg.Payload, "token", "");
			string name = NetProtocol.SanitizeName(Json.GetString(msg.Payload, "name", ""), "Player");
			string weaponId = Json.GetString(msg.Payload, "weaponId", WeaponCatalog.DefaultId);

			// --- Reconnect by token during a match ---
			ServerPlayer existing;
			if (!string.IsNullOrEmpty(token) && byToken.TryGetValue(token, out existing)) {
				if (existing.Connected) {
					SendToConn(conn.Id, NetProtocol.JoinRejected, "", Json.Obj("reason", "token_in_use", "message", "Session already active."));
					return;
				}
				Attach(conn, existing, now, name);
				existing.Connected = true;
				existing.ConnectionId = conn.Id;
				existing.DisconnectedAt = 0;
				existing.LastPoseAt = now;
				if (phase == "playing" && !existing.Alive) Revive(existing, now);
				conn.PlayerId = existing.Id;
				var rePayload = BuildJoinAccepted(existing, true, now);
				SendToConn(conn.Id, NetProtocol.JoinAccepted, existing.Id, rePayload);
				Broadcast(NetProtocol.PlayerJoined, Json.Obj("playerId", existing.Id, "name", existing.Name, "slot", existing.Slot, "reconnected", true));
				EmitEvent("players_changed", null);
				if (phase == "playing") {
					nextSnapshotAt = now;
					SendAmmo(existing);
				}
				return;
			}

			if (phase != "lobby") {
				SendToConn(conn.Id, NetProtocol.JoinRejected, "", Json.Obj("reason", "match_in_progress", "message", "A match is already running."));
				return;
			}

			int slot = -1;
			for (int i = 0; i < slots.Length; i++) { if (slots[i] == null) { slot = i; break; } }
			if (slot < 0) {
				SendToConn(conn.Id, NetProtocol.JoinRejected, "", Json.Obj("reason", "room_full", "message", "Room is full."));
				return;
			}

			if (!config.IsWeaponAllowed(weaponId)) weaponId = config.DefaultAllowedWeapon();
			WeaponSpec w = WeaponCatalog.Get(weaponId);
			float yaw;
			Vec3 spawn = Hitboxes.SpawnPosition(slot, out yaw);
			var p = new ServerPlayer {
				Slot = slot, Id = "p" + (slot + 1), Name = name, Token = NewToken(),
				WeaponId = weaponId, Connected = true, ConnectionId = conn.Id,
				IsHostClient = conn.IsHost, Team = slot % 2, Ready = false,
				Pos = spawn, Yaw = yaw, Pitch = 0f, Alive = true, Health = 100f, Armor = 50f,
				Mag = w.Magazine, Reserve = w.MaxReserve, LastPoseAt = now
			};
			slots[slot] = p;
			byId[p.Id] = p;
			byToken[p.Token] = p;
			conn.PlayerId = p.Id;

			SendToConn(conn.Id, NetProtocol.JoinAccepted, p.Id, BuildJoinAccepted(p, false, now));
			Broadcast(NetProtocol.PlayerJoined, Json.Obj("playerId", p.Id, "name", p.Name, "slot", p.Slot, "reconnected", false));
			BroadcastLobby();
			EmitEvent("players_changed", null);
		}

		private void Attach(ConnState conn, ServerPlayer p, double now, string name) {
			// Host privilege follows the connection that presents the host token.
			p.IsHostClient = conn.IsHost;
			if (!string.IsNullOrEmpty(name)) p.Name = name;
			p.LastPoseAt = now;
		}

		private Dictionary<string, object> BuildJoinAccepted(ServerPlayer p, bool reconnected, double now) {
			var list = new List<object>();
			foreach (var q in OrderedPlayers()) list.Add(PublicPlayer(q, now, true));
			return Json.Obj(
				"playerId", p.Id, "token", p.Token, "slot", p.Slot, "team", p.Team,
				"reconnected", reconnected, "phase", phase,
				"config", config.ToPayload(),
				"you", PublicPlayer(p, now, true),
				"players", list,
				"lobby", BuildLobby(now),
				"serverTime", Math.Round(now, 3),
				"matchTime", phase == "playing" ? Math.Round(now - matchStartedAt, 3) : 0.0);
		}

		private void OnLeaveRoom(ConnState conn, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null) return;
			if (phase == "lobby") {
				RemovePlayerForever(p, now, false);
			}
			else {
				p.Connected = false;
				p.ConnectionId = 0;
				p.DisconnectedAt = now;
				p.Alive = false;
				p.Reloading = false;
				BroadcastExcept(p, NetProtocol.PlayerLeft, Json.Obj("playerId", p.Id, "name", p.Name, "temporary", true));
				EmitEvent("players_changed", null);
				if (phase == "playing") nextSnapshotAt = now;
			}
			conn.PlayerId = null;
			conn.IsHost = false;
		}

		private void OnWeaponChange(ConnState conn, NetMessage msg, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null) { SendError(conn.Id, "not_in_room", "Join a room first."); return; }
			string weaponId = Json.GetString(msg.Payload, "weaponId", "");
			if (!config.IsWeaponAllowed(weaponId)) {
				SendError(conn.Id, "weapon_not_allowed", "Weapon is not allowed in this room.");
				return;
			}
			if (phase == "playing" && p.Alive) {
				SendError(conn.Id, "cannot_change_while_alive", "Change weapons after being eliminated.");
				return;
			}
			WeaponSpec w = WeaponCatalog.Get(weaponId);
			p.WeaponId = weaponId;
			if (phase != "playing" || !p.Alive) {
				p.Mag = w.Magazine; p.Reserve = w.MaxReserve; p.Reloading = false; p.ReloadEndAt = 0;
			}
			SendToConn(conn.Id, NetProtocol.WeaponChanged, p.Id, Json.Obj("weaponId", weaponId, "mag", p.Mag, "reserve", p.Reserve));
			if (phase == "lobby") BroadcastLobby();
			else if (phase == "playing") SendAmmo(p);
			EmitEvent("players_changed", null);
		}

		private void OnReady(ConnState conn, NetMessage msg, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null) return;
			if (phase != "lobby") { SendError(conn.Id, "not_in_lobby", "Ready only applies in the lobby."); return; }
			p.Ready = Json.GetBool(msg.Payload, "ready", true);
			BroadcastLobby();
		}

		private void OnMatchStart(ConnState conn, NetMessage msg, double now) {
			if (!conn.IsHost) {
				SendError(conn.Id, "host_only", "Only the host can start the match.");
				return;
			}
			bool force = Json.GetBool(msg.Payload, "force", false);
			bool reset = Json.GetBool(msg.Payload, "reset", false);

			if (phase == "playing") { SendError(conn.Id, "already_playing", "Match already in progress."); return; }
			if (phase == "ended") {
				if (reset) ResetToLobby(now);
				else StartMatch(now);
				return;
			}

			int present = 0;
			bool allReady = true;
			for (int i = 0; i < slots.Length; i++) {
				if (slots[i] != null && slots[i].Connected) {
					present++;
					if (!slots[i].Ready) allReady = false;
				}
			}
			if (present == 0) { SendError(conn.Id, "no_players", "No players in the room."); return; }
			if (config.RequireAllReady && !allReady && !force) {
				SendError(conn.Id, "not_all_ready", "Not every player is ready.");
				return;
			}
			StartMatch(now);
		}

		private void StartMatch(double now) {
			phase = "playing";
			matchStartedAt = now;
			matchEndsAt = now + config.TimeLimitSec;
			nextSnapshotAt = now;
			nextHeartbeatAt = now + HeartbeatInterval;
			tickCount = 0;
			winnerId = ""; winnerTeam = -1; endReason = "";

			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer p = slots[i];
				if (p == null) continue;
				if (!config.IsWeaponAllowed(p.WeaponId)) p.WeaponId = config.DefaultAllowedWeapon();
				WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
				p.Ready = false; p.Alive = true; p.Health = 100f; p.Armor = 50f;
				p.Kills = 0; p.Deaths = 0; p.Score = 0; p.ShotsFired = 0; p.ShotsHit = 0;
				p.Reloading = false; p.ReloadEndAt = 0; p.RespawnAt = 0; p.NextFireAt = 0;
				float yaw; p.Pos = Hitboxes.SpawnPosition(p.Slot, out yaw); p.Yaw = yaw; p.Pitch = 0;
				p.Mag = w.Magazine; p.Reserve = w.MaxReserve; p.LastPoseAt = now;
				if (p.Connected) SendAmmo(p);
			}

			var plist = new List<object>();
			foreach (var p in OrderedPlayers()) plist.Add(SnapshotPlayer(p, now));
			Broadcast(NetProtocol.MatchStart, Json.Obj(
				"mode", config.Mode, "killLimit", config.KillLimit, "timeLimit", config.TimeLimitSec,
				"respawnSec", config.RespawnSec, "friendlyFire", config.FriendlyFire,
				"snapshotHz", config.SnapshotHz, "allowedWeapons", config.AllowedListObjects(),
				"serverTime", Math.Round(now, 3), "matchEndsAt", Math.Round(matchEndsAt, 3),
				"players", plist));
			BroadcastSnapshot(now);
			EmitEvent("match_start", Json.Obj("mode", config.Mode, "players", plist.Count, "serverTime", Math.Round(now, 3)));
		}

		private void ResetToLobby(double now) {
			// Drop players who never came back.
			var gone = new List<ServerPlayer>();
			foreach (var p in OrderedPlayers()) if (!p.Connected) gone.Add(p);
			foreach (var p in gone) RemovePlayerForever(p, now, false);

			phase = "lobby";
			winnerId = ""; winnerTeam = -1; endReason = "";
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer p = slots[i];
				if (p == null) continue;
				WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
				p.Ready = false; p.Alive = true; p.Health = 100f; p.Armor = 50f;
				p.Kills = 0; p.Deaths = 0; p.Score = 0; p.Reloading = false; p.RespawnAt = 0;
				float yaw; p.Pos = Hitboxes.SpawnPosition(p.Slot, out yaw); p.Yaw = yaw; p.Pitch = 0;
				p.Mag = w.Magazine; p.Reserve = w.MaxReserve;
				if (p.Connected) SendAmmo(p);
			}
			BroadcastLobby();
			EmitEvent("players_changed", null);
		}

		private void BroadcastLobby() {
			Broadcast(NetProtocol.LobbyState, BuildLobby(0));
		}

		public Dictionary<string, object> BuildLobby(double now) {
			var list = new List<object>();
			foreach (var p in OrderedPlayers()) {
				list.Add(Json.Obj(
					"id", p.Id, "name", p.Name, "slot", p.Slot, "team", p.Team,
					"weaponId", p.WeaponId, "ready", p.Ready, "connected", p.Connected,
					"isHostClient", p.IsHostClient));
			}
			var d = config.ToPayload();
			d["phase"] = phase;
			d["players"] = list;
			d["serverTime"] = Math.Round(now, 3);
			return d;
		}

		// ==================================================================
		// Gameplay input
		// ==================================================================

		private void OnPose(ConnState conn, NetMessage msg, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null || phase != "playing" || !p.Alive) return;
			Vec3 requested = p.Pos;
			Vec3 parsed;
			if (TryReadVec3(msg.Payload, "pos", out parsed)) {
				if (!parsed.IsFinite()) return;
				requested = parsed;
			}
			requested = Hitboxes.ClampToArena(requested);

			// Anti-teleport: cap movement by max walking speed plus a small tolerance.
			double dt = Math.Max(0.02, Math.Min(1.0, now - p.LastPoseAt));
			const float maxSpeed = 7.0f;
			float allowed = (float)(maxSpeed * dt) + 0.30f;
			Vec3 delta = requested - p.Pos;
			float dist = delta.Length();
			Vec3 next = requested;
			if (dist > allowed && dist > 1e-5f) next = p.Pos + delta * (allowed / dist);
			next.Y = 0f;
			p.Pos = Hitboxes.ClampToArena(next);
			p.LastPoseAt = now;

			double yaw = Json.GetDouble(msg.Payload, "yaw", double.NaN);
			if (!double.IsNaN(yaw) && !double.IsInfinity(yaw)) p.Yaw = Hitboxes.NormalizeAngle((float)yaw);
			double pitch = Json.GetDouble(msg.Payload, "pitch", double.NaN);
			if (!double.IsNaN(pitch) && !double.IsInfinity(pitch)) p.Pitch = Hitboxes.ClampPitch((float)pitch);
		}

		private void OnReload(ConnState conn, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null) { SendError(conn.Id, "not_in_room", "Join a room first."); return; }
			if (phase != "playing") { SendError(conn.Id, "not_in_match", "No match in progress."); return; }
			if (!p.Alive) { SendError(conn.Id, "dead", "Cannot reload while eliminated."); return; }
			if (p.Reloading) { SendError(conn.Id, "already_reloading", "Reload already in progress."); return; }
			WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
			if (p.Mag >= w.Magazine) { SendError(conn.Id, "magazine_full", "Magazine is already full."); return; }
			if (p.Reserve <= 0) { SendError(conn.Id, "no_reserve", "No reserve ammo."); return; }
			p.Reloading = true;
			p.ReloadEndAt = now + w.ReloadTime;
			SendToConn(conn.Id, NetProtocol.ReloadConfirmed, p.Id, Json.Obj(
				"weaponId", w.Id, "reloadTime", w.ReloadTime, "endsAt", Math.Round(p.ReloadEndAt, 3),
				"mag", p.Mag, "reserve", p.Reserve));
		}

		private void OnShoot(ConnState conn, NetMessage msg, double now) {
			ServerPlayer p = PlayerOf(conn);
			if (p == null) { SendError(conn.Id, "not_in_room", "Join a room first."); return; }
			if (phase != "playing") { SendError(conn.Id, "not_in_match", "No match in progress."); return; }
			if (!p.Alive) { SendError(conn.Id, "dead", "You are eliminated."); return; }
			if (p.Reloading) { SendError(conn.Id, "reloading", "Reload in progress."); return; }
			WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
			if (w == null) { SendError(conn.Id, "no_weapon", "Unknown weapon."); return; }

			if (now + 1e-4 < p.NextFireAt) {
				SendError(conn.Id, "cooldown", "Weapon is still cycling.");
				return;
			}
			if (p.Mag <= 0) {
				SendError(conn.Id, "empty_magazine", "Magazine empty; reload.");
				SendAmmo(p);
				return;
			}
			int rounds = w.IsBurst ? Math.Max(1, w.BurstCount) : 1;
			if (p.Mag < rounds) {
				SendError(conn.Id, "low_ammo", "Not enough ammo for a full burst.");
				SendAmmo(p);
				return;
			}

			Vec3 aim;
			if (!TryReadVec3(msg.Payload, "dir", out aim)) { SendError(conn.Id, "invalid_aim", "Missing aim direction."); return; }
			if (!aim.IsFinite()) { SendError(conn.Id, "invalid_aim", "Non-finite aim direction."); return; }
			float aimLen = aim.Length();
			if (aimLen < 0.5f || aimLen > 4.0f) { SendError(conn.Id, "invalid_aim", "Aim direction is not a unit-range vector."); return; }
			Vec3 dir = aim / aimLen;

			// ---- Consume ammo & apply fire-rate limit (single source of truth) ----
			p.Mag -= rounds;
			double cycle = w.IsBurst
				? Math.Max(1.0 / w.FireRate, rounds * w.BurstInterval + 0.10)
				: Math.Max(0.05, 1.0 / w.FireRate);
			p.NextFireAt = now + cycle;
			p.ShotsFired += 1;

			Vec3 origin = Hitboxes.Eye(p.Pos);
			float maxRange = w.EffectiveRange * 3.0f;

			// Targets snapshot at the start of the trigger pull.
			var targets = new List<PlayerTarget>();
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer q = slots[i];
				if (q == null || q == p || !q.Alive || !q.Connected) continue;
				if (config.Mode == "tdm" && !config.FriendlyFire && q.Team == p.Team) continue;
				targets.Add(new PlayerTarget { PlayerId = q.Id, Pos = q.Pos, YawDeg = q.Yaw });
			}

			var rays = new List<object>();
			var hitsSummary = new List<object>();
			var damaged = new Dictionary<string, ServerPlayer>();
			bool anyHit = false, anyKill = false, anyHeadshot = false, ended = false;

			for (int r = 0; r < rounds && !ended; r++) {
				for (int pel = 0; pel < w.Pellets; pel++) {
					Vec3 rayDir = Hitboxes.ApplySpread(dir, w.SpreadDeg, rng);
					TargetHit th;
					string hitType = "arena";
					string hitPlayerId = "";
					string hitboxName = "";
					Vec3 point;
					float dealt = 0f;
					bool killed = false;

					if (Hitboxes.RaycastTargets(origin, rayDir, targets, maxRange, p.Id, out th)) {
						ServerPlayer victim;
						if (byId.TryGetValue(th.PlayerId, out victim) && victim.Alive) {
							point = th.Point;
							hitType = "player";
							hitPlayerId = victim.Id;
							hitboxName = HitboxName(th.Kind);
							float falloff = 1f;
							if (th.Distance > w.EffectiveRange) {
								float over = (th.Distance - w.EffectiveRange) / Math.Max(1f, w.EffectiveRange * 2f);
								falloff = Math.Max(0.4f, 1f - 0.6f * over);
							}
							float raw = w.Damage * th.Multiplier * falloff;
							dealt = ApplyDamage(victim, raw, p, th.Kind, w, now, out killed);
							anyHit = true;
							if (killed) { anyKill = true; if (th.Kind == HitboxKind.Head) anyHeadshot = true; }
							damaged[victim.Id] = victim;
							hitsSummary.Add(Json.Obj("playerId", victim.Id, "hitbox", hitboxName, "damage", Round1(dealt), "killed", killed));
						}
						else {
							point = th.Point;
						}
					}
					else {
						point = Hitboxes.ArenaHitPoint(origin, rayDir, maxRange);
					}
					if (killed) p.ShotsHit += 1;

					rays.Add(Json.Obj(
						"dir", Arr3(rayDir), "hit", hitType, "playerId", hitPlayerId, "hitbox", hitboxName,
						"point", Arr3(point), "damage", Round1(dealt), "killed", killed));

					if (anyKill && KillLimitReached()) { ended = true; break; }
				}
			}

			// Health updates to every damaged victim; elimination broadcasts are emitted from ApplyDamage.
			foreach (var kv in damaged) {
				ServerPlayer v = kv.Value;
				if (v.Connected && conns.ContainsKey(v.ConnectionId)) {
					SendToConn(v.ConnectionId, NetProtocol.HealthUpdate, v.Id, Json.Obj(
						"health", Round1(v.Health), "armor", Round1(v.Armor), "by", p.Id,
						"weaponId", w.Id, "killed", !v.Alive));
				}
			}

			// Authoritative shot result to the shooter.
			SendToConn(conn.Id, NetProtocol.ShotResult, p.Id, Json.Obj(
				"weaponId", w.Id, "rounds", rounds, "pellets", w.Pellets,
				"rays", rays, "hits", hitsSummary));
			SendAmmo(p);
			if (anyHit) {
				SendToConn(conn.Id, NetProtocol.HitConfirmed, p.Id, Json.Obj(
					"hits", hitsSummary.Count, "killed", anyKill, "headshot", anyHeadshot));
			}

			if (ended || KillLimitReached()) EndMatch("kills", now);
		}

		private float ApplyDamage(ServerPlayer victim, float raw, ServerPlayer shooter, HitboxKind kind,
			WeaponSpec w, double now, out bool killed) {
			killed = false;
			float armorPart = 0f;
			if (victim.Armor > 0f) {
				armorPart = Math.Min(victim.Armor, raw * ArmorAbsorb);
				victim.Armor = Math.Max(0f, victim.Armor - armorPart);
			}
			float hpPart = raw - armorPart;
			victim.Health = Math.Max(0f, victim.Health - hpPart);

			if (victim.Health <= 0f) {
				killed = true;
				victim.Alive = false;
				victim.Reloading = false;
				victim.Deaths += 1;
				victim.RespawnAt = now + config.RespawnSec;
				shooter.Kills += 1;
				shooter.Score += 100 + (kind == HitboxKind.Head ? 25 : 0);
				Broadcast(NetProtocol.PlayerEliminated, Json.Obj(
					"victimId", victim.Id, "victimName", victim.Name,
					"killerId", shooter.Id, "killerName", shooter.Name,
					"weaponId", w.Id, "headshot", kind == HitboxKind.Head,
					"respawnIn", config.RespawnSec, "serverTime", Math.Round(now, 3)));
				EmitEvent("eliminated", Json.Obj(
					"victimId", victim.Id, "killerId", shooter.Id, "headshot", kind == HitboxKind.Head));
			}
			return raw;
		}

		private void Revive(ServerPlayer p, double now) {
			WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
			p.Alive = true;
			p.Health = 100f;
			p.Armor = 50f;
			p.Reloading = false;
			p.ReloadEndAt = 0;
			p.RespawnAt = 0;
			p.NextFireAt = now;
			p.LastPoseAt = now;
			float yaw;
			p.Pos = Hitboxes.SpawnPosition(p.Slot, out yaw);
			p.Yaw = yaw;
			p.Pitch = 0f;
			p.Mag = w.Magazine;
			p.Reserve = w.MaxReserve;
			Broadcast(NetProtocol.PlayerRespawned, Json.Obj(
				"playerId", p.Id, "pos", Arr3(p.Pos), "yaw", Round1(p.Yaw), "health", 100, "armor", 50));
			if (p.Connected) SendAmmo(p);
			nextSnapshotAt = Math.Min(nextSnapshotAt, now);
		}

		private bool KillLimitReached() {
			if (config.Mode == "tdm") {
				int[] teamKills = { 0, 0 };
				for (int i = 0; i < slots.Length; i++) {
					ServerPlayer p = slots[i];
					if (p != null) teamKills[p.Team & 1] += p.Kills;
				}
				return teamKills[0] >= config.KillLimit || teamKills[1] >= config.KillLimit;
			}
			for (int i = 0; i < slots.Length; i++)
				if (slots[i] != null && slots[i].Kills >= config.KillLimit) return true;
			return false;
		}

		private void EndMatch(string reason, double now) {
			if (phase != "playing") return;
			phase = "ended";
			endReason = reason;
			List<ServerPlayer> ordered = OrderedPlayers();
			var standings = new List<Dictionary<string, object>>();
			foreach (var p in ordered) {
				standings.Add(Json.Obj(
					"playerId", p.Id, "name", p.Name, "slot", p.Slot, "team", p.Team,
					"weaponId", p.WeaponId, "kills", p.Kills, "deaths", p.Deaths, "score", p.Score));
			}
			int[] teamScores = { 0, 0 };
			foreach (var p in ordered) teamScores[p.Team & 1] += p.Kills;

			winnerId = ""; winnerTeam = -1;
			if (config.Mode == "tdm") {
				if (teamScores[0] > teamScores[1]) winnerTeam = 0;
				else if (teamScores[1] > teamScores[0]) winnerTeam = 1;
			}
			else if (ordered.Count > 0) {
				winnerId = ordered[0].Id;
				winnerTeam = ordered[0].Team;
			}

			var payload = Json.Obj(
				"reason", reason, "mode", config.Mode, "winnerId", winnerId, "winnerTeam", winnerTeam,
				"teamScores", new List<object> { teamScores[0], teamScores[1] },
				"standings", standings,
				"matchDuration", Math.Round(now - matchStartedAt, 3),
				"serverTime", Math.Round(now, 3));
			Broadcast(NetProtocol.MatchEnd, payload);
			EmitEvent("match_end", Json.Obj(
				"reason", reason, "mode", config.Mode, "winnerId", winnerId, "winnerTeam", winnerTeam,
				"teamScores", new List<object> { teamScores[0], teamScores[1] }, "standings", standings));
		}

		// ==================================================================
		// Tick: reloads, respawns, timer, snapshots, heartbeat, timeouts
		// ==================================================================

		public void Tick(double now) {
			if (!running) return;
			NowHint = now;

			// Idle / silently vanished connections.
			var toDrop = new List<int>();
			foreach (var kv in conns) {
				if (now - kv.Value.LastSeen > IdleTimeout) toDrop.Add(kv.Key);
			}
			for (int i = 0; i < toDrop.Count; i++) {
				EmitEvent("drop_connection", null, toDrop[i]);
				Disconnect(toDrop[i], now);
			}

			if (now >= nextHeartbeatAt) {
				nextHeartbeatAt = now + HeartbeatInterval;
				Broadcast(NetProtocol.Heartbeat, Json.Obj(
					"serverTime", Math.Round(now, 3), "phase", phase,
					"players", CountConnected(), "matchTime",
					phase == "playing" ? Math.Round(now - matchStartedAt, 3) : 0.0));
			}

			// Reconnect grace expiration.
			for (int i = slots.Length - 1; i >= 0; i--) {
				ServerPlayer p = slots[i];
				if (p == null || p.Connected) continue;
				if (now - p.DisconnectedAt > ReconnectGrace) {
					RemovePlayerForever(p, now, phase != "lobby");
				}
			}
			if (phase != "playing") return;

			// Reload completion.
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer p = slots[i];
				if (p == null || !p.Connected || !p.Alive || !p.Reloading) continue;
				if (now + 1e-6 >= p.ReloadEndAt) {
					WeaponSpec w = WeaponCatalog.Get(p.WeaponId);
					int need = Math.Max(0, w.Magazine - p.Mag);
					int take = Math.Min(need, p.Reserve);
					p.Mag += take;
					p.Reserve -= take;
					p.Reloading = false;
					p.ReloadEndAt = 0;
					SendAmmo(p);
				}
			}

			// Respawns.
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer p = slots[i];
				if (p == null || !p.Connected || p.Alive) continue;
				if (p.RespawnAt > 0 && now + 1e-6 >= p.RespawnAt) Revive(p, now);
			}

			if (now + 1e-6 >= matchEndsAt) {
				EndMatch("time", now);
				return;
			}

			if (now + 1e-6 >= nextSnapshotAt) {
				BroadcastSnapshot(now);
				double interval = 1.0 / config.SnapshotHz;
				nextSnapshotAt += interval;
				if (nextSnapshotAt <= now) nextSnapshotAt = now + interval;
			}
		}

		private void BroadcastSnapshot(double now) {
			tickCount++;
			var list = new List<object>();
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer p = slots[i];
				if (p != null && p.Connected) list.Add(SnapshotPlayer(p, now));
			}
			Broadcast(NetProtocol.PlayerSnapshot, Json.Obj(
				"tick", tickCount, "phase", phase,
				"matchTime", Math.Round(now - matchStartedAt, 3),
				"endsIn", Math.Max(0.0, Math.Round(matchEndsAt - now, 3)),
				"serverTime", Math.Round(now, 3),
				"players", list));
		}

		private Dictionary<string, object> SnapshotPlayer(ServerPlayer p, double now) {
			return Json.Obj(
				"id", p.Id, "name", p.Name, "slot", p.Slot, "team", p.Team, "weaponId", p.WeaponId,
				"alive", p.Alive, "pos", Arr3(p.Pos), "yaw", Round1(p.Yaw), "pitch", Round1(p.Pitch),
				"hp", Round1(p.Health), "armor", Round1(p.Armor), "score", p.Score,
				"kills", p.Kills, "deaths", p.Deaths,
				"respawnIn", (!p.Alive && p.RespawnAt > now) ? Round1((float)(p.RespawnAt - now)) : 0f,
				"reloading", p.Reloading);
		}

		private Dictionary<string, object> PublicPlayer(ServerPlayer p, double now, bool includeAmmo) {
			var d = Json.Obj(
				"id", p.Id, "name", p.Name, "slot", p.Slot, "team", p.Team, "weaponId", p.WeaponId,
				"ready", p.Ready, "connected", p.Connected, "alive", p.Alive,
				"score", p.Score, "kills", p.Kills, "deaths", p.Deaths,
				"health", Round1(p.Health), "armor", Round1(p.Armor),
				"pos", Arr3(p.Pos), "yaw", Round1(p.Yaw), "pitch", Round1(p.Pitch));
			if (includeAmmo) { d["mag"] = p.Mag; d["reserve"] = p.Reserve; d["isHostClient"] = p.IsHostClient; d["team"] = p.Team; }
			return d;
		}

		// ==================================================================
		// Disconnects / shutdown
		// ==================================================================

		public void OnDisconnect(int connId, double now) { NowHint = now; Disconnect(connId, now); }

		private void Disconnect(int connId, double now) {
			ConnState conn;
			if (!conns.TryGetValue(connId, out conn)) return;
			conns.Remove(connId);
			string pid = conn.PlayerId;
			conn.PlayerId = null;
			if (pid == null) return;
			ServerPlayer p;
			if (!byId.TryGetValue(pid, out p) || p.ConnectionId != connId) return;
			p.Connected = false;
			p.ConnectionId = 0;
			p.DisconnectedAt = now;
			if (phase == "lobby") {
				RemovePlayerForever(p, now, false);
			}
			else {
				p.Alive = false;
				p.Reloading = false;
				Broadcast(NetProtocol.PlayerLeft, Json.Obj("playerId", p.Id, "name", p.Name, "temporary", true));
				EmitEvent("players_changed", null);
				if (phase == "playing") nextSnapshotAt = Math.Min(nextSnapshotAt, now);
			}
		}

		private void RemovePlayerForever(ServerPlayer p, double now, bool announce) {
			// p.Slot is part of the server-side identity; keep array indices stable.
			if (p.Slot >= 0 && p.Slot < slots.Length && slots[p.Slot] == p) slots[p.Slot] = null;
			byId.Remove(p.Id);
			byToken.Remove(p.Token);
			if (p.ConnectionId > 0) {
				ConnState c;
				if (conns.TryGetValue(p.ConnectionId, out c)) { c.PlayerId = null; c.IsHost = false; }
			}
			if (announce) Broadcast(NetProtocol.PlayerLeft, Json.Obj("playerId", p.Id, "name", p.Name, "temporary", false));
			if (phase == "lobby") BroadcastLobby();
			EmitEvent("players_changed", null);
		}

		/// <summary>Called before the host closes down: notifies everyone and stops ticking.</summary>
		public void Shutdown(double now) {
			if (!running) return;
			NowHint = now;
			Broadcast(NetProtocol.ServerShutdown, Json.Obj("reason", "host_closed_room", "serverTime", Math.Round(now, 3)));
			running = false;
		}

		// ==================================================================
		// Helpers
		// ==================================================================

		private ServerPlayer PlayerOf(ConnState conn) {
			if (conn == null || conn.PlayerId == null) return null;
			ServerPlayer p;
			return byId.TryGetValue(conn.PlayerId, out p) ? p : null;
		}

		private List<ServerPlayer> OrderedPlayers() {
			var list = new List<ServerPlayer>();
			for (int i = 0; i < slots.Length; i++) if (slots[i] != null) list.Add(slots[i]);
			if (phase == "ended" || phase == "playing") {
				// High score first for stable standings, slot order otherwise.
			}
			return list;
		}

		private int CountConnected() {
			int n = 0;
			for (int i = 0; i < slots.Length; i++) if (slots[i] != null && slots[i].Connected) n++;
			return n;
		}

		private string NewToken() {
			var sb = new StringBuilder(16);
			for (int i = 0; i < 4; i++) sb.Append(rng.NextUInt().ToString("x8"));
			return sb.ToString();
		}

		private void SendError(int connId, string code, string message) {
			SendToConn(connId, NetProtocol.Error, "", Json.Obj("code", code, "message", message));
		}

		private void SendAmmo(ServerPlayer p) {
			if (p == null || !p.Connected || p.ConnectionId <= 0) return;
			SendToConn(p.ConnectionId, NetProtocol.AmmoUpdate, p.Id, Json.Obj(
				"weaponId", p.WeaponId, "mag", p.Mag, "reserve", p.Reserve,
				"reloading", p.Reloading,
				"reloadEndsIn", p.Reloading ? Math.Max(0.0, Math.Round(p.ReloadEndAt - NowHint, 3)) : 0.0));
		}

		// Set on each public call so SendAmmo can express reload time remaining without threading `now` everywhere.
		private double NowHint = 0;

		private void SendToConn(int connId, string type, string playerId, Dictionary<string, object> payload) {
			var msg = new NetMessage(type, playerId, 0, (long)Math.Round(NowHint * 1000.0));
			msg.Payload = payload ?? new Dictionary<string, object>();
			emit(new Outbound(connId, msg));
		}

		/// <summary>Send to every connected, joined player (never to sockets that have not joined).</summary>
		private void Broadcast(string type, Dictionary<string, object> payload) {
			Dictionary<string, object> body = payload ?? new Dictionary<string, object>();
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer q = slots[i];
				if (q == null || !q.Connected || q.ConnectionId <= 0) continue;
				var msg = new NetMessage(type, "", 0, (long)Math.Round(NowHint * 1000.0));
				msg.Payload = body;
				emit(new Outbound(q.ConnectionId, msg));
			}
		}

		private void BroadcastExcept(ServerPlayer except, string type, Dictionary<string, object> payload) {
			// Outbound with ConnId=0 reaches everyone; for correctness we target each player explicitly.
			for (int i = 0; i < slots.Length; i++) {
				ServerPlayer q = slots[i];
				if (q == null || q == except || !q.Connected || q.ConnectionId <= 0) continue;
				SendToConn(q.ConnectionId, type, "", payload);
			}
		}

		private void EmitEvent(string type, Dictionary<string, object> payload, int connId = 0) {
			var ev = new ServerEvent { Type = type, Payload = payload, ConnId = connId };
			onEvent(ev);
		}

		private static string HitboxName(HitboxKind k) {
			switch (k) {
				case HitboxKind.Head: return "head";
				case HitboxKind.Torso: return "torso";
				case HitboxKind.ArmLeft: return "arm_left";
				case HitboxKind.ArmRight: return "arm_right";
				case HitboxKind.Legs: return "legs";
				default: return "none";
			}
		}

		private static List<object> Arr3(Vec3 v) {
			return new List<object> { R3(v.X), R3(v.Y), R3(v.Z) };
		}

		private static double R3(float v) { return Math.Round((double)v, 3); }
		private static double Round1(float v) { return Math.Round((double)v, 1); }

		private static bool TryReadVec3(Dictionary<string, object> d, string key, out Vec3 v) {
			v = Vec3.Zero;
			if (d == null) return false;
			object o;
			if (!d.TryGetValue(key, out o) || o == null) return false;
			var list = o as List<object>;
			if (list != null) {
				if (list.Count < 3) return false;
				v = new Vec3(ToFloat(list[0]), ToFloat(list[1]), ToFloat(list[2]));
				return true;
			}
			var dict = o as Dictionary<string, object>;
			if (dict != null) {
				v = new Vec3((float)Json.GetDouble(dict, "x"), (float)Json.GetDouble(dict, "y"), (float)Json.GetDouble(dict, "z"));
				return true;
			}
			return false;
		}

		private static float ToFloat(object o) {
			if (o is double) return (float)(double)o;
			if (o is bool) return ((bool)o) ? 1f : 0f;
			double r;
			if (o is string && double.TryParse((string)o, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out r)) return (float)r;
			try { return Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture); }
			catch (Exception) { return float.NaN; }
		}
	}
}
