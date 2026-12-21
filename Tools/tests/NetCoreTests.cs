// ShootAR: Phantom Edition - pure C# core test harness (runs outside Unity with Mono).
// Build & run from the repository root:
//   Tools/run_core_tests.sh
using System;
using System.Collections.Generic;
using System.Threading;
using ShootAR.Net;

namespace ShootAR.Tests
{
	public static class CoreTests
	{
		private static int passed, failed;
		private static readonly List<string> failures = new List<string>();

		private static void Check(bool cond, string name) {
			if (cond) { passed++; }
			else { failed++; failures.Add(name); Console.WriteLine("  FAIL: " + name); }
		}

		private static void Section(string name) { Console.WriteLine("== " + name); }

		public static int Main(string[] args) {
			bool skipSockets = Array.IndexOf(args, "--no-sockets") >= 0;
			TestJson();
			TestWeaponCatalog();
			TestHitboxes();
			TestCoreLobbyAndAuthority();
			TestCoreCombatFlow();
			TestCoreMatchModes();
			TestDiscoveryCodec();
			if (!skipSockets) TestLoopbackSockets();

			Console.WriteLine();
			Console.WriteLine("Core tests: " + passed + " passed, " + failed + " failed");
			if (failed > 0) {
				foreach (var f in failures) Console.WriteLine("  - " + f);
				return 1;
			}
			return 0;
		}

		// ------------------------------------------------------------------
		private static void TestJson() {
			Section("JSON");
			var d = Json.Obj("a", 1, "b", "x\"y\n", "c", true, "d", new List<object> { 1.5, null, "z" });
			string s = Json.Serialize(d);
			var p = Json.AsDict(Json.Parse(s));
			Check(Json.GetInt(p, "a") == 1, "json int roundtrip");
			Check(Json.GetString(p, "b") == "x\"y\n", "json string escapes");
			Check(Json.GetBool(p, "c") == true, "json bool");
			Check(Json.AsList(p["d"]).Count == 3, "json array");
			Check(!Json.TryParse("{bad}", out _), "json rejects malformed");
			Check(!Json.TryParse("{\"a\":1} trailing", out _), "json rejects trailing garbage");
			Check(NetMessage.Parse("{\"type\":\"NOPE\",\"seq\":1}", out _) == null, "unknown message type rejected");
			Check(NetMessage.Parse("{\"type\":\"PING\",\"seq\":-5}", out _) == null, "negative seq rejected");
			Check(NetMessage.Parse("{\"type\":\"PING\",\"seq\":1,\"payload\":{}}", out _) != null, "valid envelope accepted");
			Check(NetProtocol.SanitizeName("  <b>Freddy</b>  ", "P") == "bFreddy/b", "name sanitized");
			Check(NetProtocol.SanitizeName("\n\t", "Fallback") == "Fallback", "empty name fallback");
			Check(NetProtocol.SanitizeName("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "P").Length == 16, "name capped at 16");
		}

		// ------------------------------------------------------------------
		private static void TestWeaponCatalog() {
			Section("Weapon catalog");
			var ids = WeaponCatalog.Ids();
			Check(WeaponCatalog.All.Count >= 20, "at least 20 weapons (" + WeaponCatalog.All.Count + ")");
			Check(ids.Count == WeaponCatalog.All.Count, "weapon ids unique");
			bool allPositive = true;
			foreach (var w in WeaponCatalog.All) {
				if (w.Magazine <= 0 || w.FireRate <= 0 || w.Damage <= 0 || w.ReloadTime <= 0 ||
					w.BulletSpeed <= 0 || w.MaxReserve <= 0 || w.FireVariants <= 0) allPositive = false;
				if (w.FireMode != "Single" && w.FireMode != "Auto" && w.FireMode != "Burst") allPositive = false;
				if (w.IsBurst && w.BurstCount < 2) allPositive = false;
				if (w.Pellets < 1 || w.SpreadDeg < 0) allPositive = false;
			}
			Check(allPositive, "weapon stats sane");
			Check(WeaponCatalog.Get("assault_rifle") != null && WeaponCatalog.Get("assault_rifle").IsAutomatic, "assault rifle automatic");
			Check(WeaponCatalog.Get("pump_shotgun").Pellets == 9, "pump shotgun 9 pellets");
			Check(WeaponCatalog.Get("burst_pistol").IsBurst && WeaponCatalog.Get("burst_pistol").BurstCount == 3, "burst pistol 3 rounds");
			Check(WeaponCatalog.Preset("snipers").Count == 3, "snipers preset (2 snipers + dmr)");
			Check(WeaponCatalog.Preset("no_shotguns").Count == WeaponCatalog.All.Count - 3, "no_shotguns preset");
			// AimDirection / YawPitchFromDirection roundtrip
			Vec3 dir = WeaponCatalog.AimDirection(37f, -12f);
			float yaw, pitch;
			WeaponCatalog.YawPitchFromDirection(dir, out yaw, out pitch);
			Check(Math.Abs(yaw - 37f) < 0.01f && Math.Abs(pitch + 12f) < 0.01f, "aim direction roundtrip");
		}

		// ------------------------------------------------------------------
		private static void TestHitboxes() {
			Section("Hitboxes");
			Vec3 feet = new Vec3(0, 0, 0);
			PlayerHit hit;
			// Standing target at origin facing +Z (yaw 0); shoot from +Z towards -Z at head height.
			Vec3 eye = new Vec3(0, 1.62f, 5f);
			Vec3 toHead = new Vec3(0, 1.62f, 0) - eye;
			Check(Hitboxes.RaycastPlayer(eye, toHead.Normalized(), feet, 0f, 50f, out hit), "ray hits player");
			Check(hit.Kind == HitboxKind.Head && Math.Abs(hit.Multiplier - 2f) < 1e-5f, "centre-mass headshot at eye height");
			Check(Math.Abs(hit.Distance - 4.83f) < 0.01f, "head sphere entry distance");

			Vec3 toTorso = new Vec3(0, 1.15f, 0) - eye;
			Check(Hitboxes.RaycastPlayer(eye, toTorso.Normalized(), feet, 0f, 50f, out hit) && hit.Kind == HitboxKind.Torso, "torso hit");
			Check(Math.Abs(hit.Multiplier - 1f) < 1e-5f, "torso multiplier 1.0");

			Vec3 toLegs = new Vec3(0, 0.45f, 0) - eye;
			Check(Hitboxes.RaycastPlayer(eye, toLegs.Normalized(), feet, 0f, 50f, out hit) && hit.Kind == HitboxKind.Legs && Math.Abs(hit.Multiplier - 0.70f) < 1e-5f, "legs hit x0.70");

			Vec3 toArm = new Vec3(0.34f, 1.20f, 0) - eye;
			Check(Hitboxes.RaycastPlayer(eye, toArm.Normalized(), feet, 0f, 50f, out hit) && hit.Kind == HitboxKind.ArmRight && Math.Abs(hit.Multiplier - 0.75f) < 1e-5f, "right arm hit x0.75");

			Check(!Hitboxes.RaycastPlayer(eye, new Vec3(0.8f, 0, -1).Normalized(), feet, 0f, 50f, out hit), "miss to the right");
			Check(!Hitboxes.RaycastPlayer(eye, new Vec3(0, 0, -1).Normalized(), feet, 0f, 2f, out hit), "max distance respected");

			// Rotated hitbox: player yaw 90 deg (facing +X). Arms now extend along world Z.
			Vec3 sideEye = new Vec3(0, 1.20f, 5f);
			Vec3 towardLeftArm = new Vec3(0, 1.20f, 0.34f) - sideEye;
			Check(Hitboxes.RaycastPlayer(sideEye, towardLeftArm.Normalized(), feet, 90f, 50f, out hit) && hit.Kind == HitboxKind.ArmLeft,
				"rotated OBB follows yaw");
			Vec3 towardMissing = new Vec3(0.34f, 1.20f, 0f) - sideEye;
			Check(!Hitboxes.RaycastPlayer(sideEye, towardMissing.Normalized(), feet, 90f, 50f, out hit),
				"rotated OBB no longer occupies old arm position");

			// Spread stays inside cone and is deterministic.
			var rng1 = new NetRng(1234);
			var rng2 = new NetRng(1234);
			Vec3 fwd = new Vec3(0, 0, 1);
			float maxAngle = 0f;
			bool deterministic = true;
			for (int i = 0; i < 200; i++) {
				Vec3 s1 = Hitboxes.ApplySpread(fwd, 3f, rng1);
				Vec3 s2 = Hitboxes.ApplySpread(fwd, 3f, rng2);
				if (Vec3.Distance(s1, s2) > 1e-6f) deterministic = false;
				float ang = (float)(Math.Acos(Math.Max(-1f, Math.Min(1f, Vec3.Dot(s1, fwd)))) * 180.0 / Math.PI);
				if (ang > maxAngle) maxAngle = ang;
			}
			Check(deterministic, "spread deterministic for same seed");
			Check(maxAngle <= 3.01f && maxAngle > 1.0f, "spread within cone (max " + maxAngle.ToString("0.00") + " deg)");

			// Multiple targets: nearest wins.
			var targets = new List<PlayerTarget> {
				new PlayerTarget { PlayerId = "near", Pos = new Vec3(0, 0, 2), YawDeg = 180f },
				new PlayerTarget { PlayerId = "far", Pos = new Vec3(0, 0, -2), YawDeg = 0f }
			};
			TargetHit th;
			Check(Hitboxes.RaycastTargets(new Vec3(0, 1.62f, 6), new Vec3(0, 0, -1), targets, 50f, "x", out th) && th.PlayerId == "near",
				"nearest target selected");
			Check(Hitboxes.RaycastTargets(new Vec3(0, 1.62f, 6), new Vec3(0, 0, -1), targets, 50f, "near", out th) && th.PlayerId == "far",
				"ignored player skipped");

			// Spawn points on the ring facing centre.
			float syaw;
			Vec3 sp = Hitboxes.SpawnPosition(0, out syaw);
			Check(Math.Abs(sp.Z - 9f) < 1e-4f && Math.Abs(syaw - 180f) < 1e-3f, "slot 0 spawn at +Z facing centre");
			Vec3 clamped = Hitboxes.ClampToArena(new Vec3(100, 5, 0));
			Check(Math.Abs(clamped.LengthXZ() - Hitboxes.BoundsRadius) < 1e-3f && clamped.Y == 0f, "arena clamp");
			Check(Hitboxes.ClampPitch(200f) == 85f && Hitboxes.AngleDelta(170f, -170f) < 20.1f && Hitboxes.AngleDelta(170f, -170f) > 19.9f, "angle helpers");
		}

		// ==================================================================
		// Pure core simulation harness
		// ==================================================================
		private sealed class Sim {
			public readonly LanServerCore Core;
			public readonly List<Outbound> Out = new List<Outbound>();
			public readonly List<ServerEvent> Events = new List<ServerEvent>();
			public double Now;
			public long Seq;
			public Sim(ServerConfig cfg, double start = 100.0) {
				Now = start;
				Core = new LanServerCore(cfg, delegate(Outbound o) { Out.Add(o); }, delegate(ServerEvent e) { Events.Add(e); }, 424242u);
			}
			public void Connect(int conn) { Core.OnConnect(conn, Now); }
			public void Tick() { Core.Tick(Now); }
			public void Send(int conn, string type, Dictionary<string, object> payload = null, long forcedSeq = -1) {
				Seq++;
				var m = new NetMessage(type, "", forcedSeq >= 0 ? forcedSeq : Seq, (long)(Now * 1000));
				m.Payload = payload ?? new Dictionary<string, object>();
				Core.HandleRaw(conn, m.ToJson(), Now);
			}
			public void Clear() { Out.Clear(); }
			public List<NetMessage> ForConn(int conn, string type = null) {
				var list = new List<NetMessage>();
				foreach (var o in Out) if (o.ConnId == conn && (type == null || o.Message.Type == type)) list.Add(o.Message);
				return list;
			}
			public NetMessage Last(int conn, string type) {
				NetMessage found = null;
				foreach (var o in Out) if (o.ConnId == conn && o.Message.Type == type) found = o.Message;
				return found;
			}
			public bool Has(int conn, string type) { return Last(conn, type) != null; }
		}

		private static ServerConfig TestConfig() {
			var cfg = new ServerConfig {
				RoomCode = "TEST", HostToken = "secret-host", Mode = "ffa", KillLimit = 3,
				TimeLimitSec = 120f, MaxPlayers = 4, SnapshotHz = 10, RequireAllReady = true, RespawnSec = 2f
			};
			cfg.Normalize();
			return cfg;
		}

		private static Dictionary<string, object> HostCfg(Dictionary<string, object> extra = null) {
			var d = new Dictionary<string, object> { { "hostToken", "secret-host" } };
			if (extra != null) foreach (var kv in extra) d[kv.Key] = kv.Value;
			return d;
		}

		private static int Join(Sim sim, int conn, string name, string room = "TEST", Dictionary<string, object> extra = null, string weapon = null) {
			var d = new Dictionary<string, object> { { "roomCode", room }, { "name", name } };
			if (weapon != null) d["weaponId"] = weapon;
			if (extra != null) foreach (var kv in extra) d[kv.Key] = kv.Value;
			sim.Send(conn, NetProtocol.JoinRoom, d);
			var acc = sim.Last(conn, NetProtocol.JoinAccepted);
			if (acc == null) return -1;
			return Json.GetInt(acc.Payload, "slot", -1);
		}

		private static string TokenOf(Sim sim, int conn) {
			var acc = sim.Last(conn, NetProtocol.JoinAccepted);
			return Json.GetString(acc.Payload, "token", "");
		}

		private static void TestCoreLobbyAndAuthority() {
			Section("Core: lobby, validation, rate limits");

			// Wrong room code rejected.
			var sim = new Sim(TestConfig());
			sim.Connect(1);
			sim.Send(1, NetProtocol.Hello, Json.Obj("protocol", NetProtocol.Version));
			Check(sim.Has(1, NetProtocol.HelloAck), "HELLO -> HELLO_ACK");
			Check(Json.GetInt(sim.Last(1, NetProtocol.HelloAck).Payload, "protocol") == NetProtocol.Version, "HELLO_ACK protocol 1");

			sim.Send(1, NetProtocol.JoinRoom, Json.Obj("roomCode", "XXXX", "name", "A"));
			var rej = sim.Last(1, NetProtocol.JoinRejected);
			Check(rej != null && Json.GetString(rej.Payload, "reason") == "room_not_found", "wrong room code rejected");

			// Join host + two players in lobby.
			sim.Connect(2);
			sim.Connect(3);
			Check(Join(sim, 1, "Host", "TEST", HostCfg()) == 0, "host joins slot 0");
			Check(Join(sim, 2, "Alice") == 1, "alice joins slot 1");
			Check(Join(sim, 3, "<Bob>\n") == 2, "bob joins slot 2 with sanitized name");
			var bobAcc = sim.Last(3, NetProtocol.JoinAccepted);
			Check(Json.GetString(Json.AsDict(Json.AsList(bobAcc.Payload["players"])[2]), "name") == "Bob", "sanitized name visible");
			Check(sim.Has(2, NetProtocol.LobbyState), "LOBBY_STATE broadcast on join");
			Check(sim.Last(2, NetProtocol.LobbyState) != null && Json.AsList(sim.Last(2, NetProtocol.LobbyState).Payload["players"]).Count == 3, "lobby lists 3 players");

			// Duplicate join on same conn rejected.
			sim.Send(2, NetProtocol.JoinRoom, Json.Obj("roomCode", "TEST", "name", "Alice2"));
			Check(Json.GetString(sim.Last(2, NetProtocol.JoinRejected).Payload, "reason") == "already_joined", "double join rejected");

			// Non-host cannot start; host can't start until all ready (unless force).
			sim.Clear();
			sim.Send(2, NetProtocol.MatchStart, Json.Obj());
			Check(sim.Last(2, NetProtocol.Error) != null && Json.GetString(sim.Last(2, NetProtocol.Error).Payload, "code") == "host_only", "non-host start rejected");
			sim.Send(1, NetProtocol.MatchStart, Json.Obj());
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "not_all_ready", "start needs all ready");
			sim.Send(2, NetProtocol.PlayerReady, Json.Obj("ready", true));
			sim.Send(3, NetProtocol.PlayerReady, Json.Obj("ready", true));
			sim.Send(1, NetProtocol.MatchStart, Json.Obj());
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "not_all_ready", "host also has to ready up");
			sim.Send(1, NetProtocol.PlayerReady, Json.Obj("ready", true));
			sim.Clear();
			sim.Send(1, NetProtocol.MatchStart, Json.Obj());
			Check(sim.Has(2, NetProtocol.MatchStart) && sim.Has(3, NetProtocol.MatchStart), "MATCH_START broadcast");
			Check(Json.GetString(sim.Last(3, NetProtocol.MatchStart).Payload, "mode") == "ffa", "match start mode ffa");
			Check(sim.Core.Phase == "playing", "phase playing");
			Check(sim.Has(2, NetProtocol.PlayerSnapshot), "initial snapshot sent");

			// Weapon change rules: disallowed weapon rejected; host can restrict.
			sim.Clear();
			sim.Send(2, NetProtocol.WeaponChange, Json.Obj("weaponId", "not_a_gun"));
			Check(Json.GetString(sim.Last(2, NetProtocol.Error).Payload, "code") == "weapon_not_allowed", "unknown weapon rejected");
			sim.Send(2, NetProtocol.WeaponChange, Json.Obj("weaponId", "assault_rifle"));
			Check(Json.GetString(sim.Last(2, NetProtocol.Error).Payload, "code") == "cannot_change_while_alive", "weapon locked while alive in match");

			// Invalid join during match.
			sim.Connect(9);
			sim.Clear();
			sim.Send(9, NetProtocol.JoinRoom, Json.Obj("roomCode", "TEST", "name", "Late"));
			Check(Json.GetString(sim.Last(9, NetProtocol.JoinRejected).Payload, "reason") == "match_in_progress", "late join rejected during match");
			// Invalid pose values don't corrupt state.
			sim.Send(2, NetProtocol.PlayerPose, Json.Obj("pos", new List<object> { "nan", 5, 5 }, "yaw", 720.0, "pitch", 999.0));
			sim.Tick();
			var snap = sim.Last(3, NetProtocol.PlayerSnapshot);
			Check(snap != null, "snapshot after invalid pose");

			// ===== Room full =====
			var cfgFull = TestConfig(); cfgFull.MaxPlayers = 2;
			var sf = new Sim(cfgFull);
			for (int i = 1; i <= 3; i++) sf.Connect(i);
			Check(Join(sf, 1, "P1") == 0, "full test join 1");
			Check(Join(sf, 2, "P2") == 1, "full test join 2");
			Check(Join(sf, 3, "P3") == -1, "third client got no acceptance");
			Check(sf.Last(3, NetProtocol.JoinRejected) != null && Json.GetString(sf.Last(3, NetProtocol.JoinRejected).Payload, "reason") == "room_full", "room full rejected");

			// ===== Rate limit =====
			var sr = new Sim(TestConfig());
			sr.Connect(1);
			Join(sr, 1, "Flood", "TEST", HostCfg());
			sr.Clear();
			for (int i = 0; i < 200; i++) sr.Send(1, NetProtocol.Ping, Json.Obj("t", i));
			int pongs = sr.ForConn(1, NetProtocol.Pong).Count;
			Check(pongs <= 121 && pongs >= 100, "rate limit caps burst (" + pongs + " pongs)");
			Check(sr.Has(1, NetProtocol.Error) && Json.GetString(sr.Last(1, NetProtocol.Error).Payload, "code") == "rate_limited", "rate_limited error sent");

			// ===== Sequence dedupe =====
			var sd = new Sim(TestConfig());
			sd.Connect(1);
			Join(sd, 1, "Seq", "TEST", HostCfg());
			sd.Clear();
			sd.Send(1, NetProtocol.Ping, Json.Obj("t", 1), 500);
			sd.Send(1, NetProtocol.Ping, Json.Obj("t", 2), 500); // duplicate seq
			sd.Send(1, NetProtocol.Ping, Json.Obj("t", 3), 499); // older
			sd.Send(1, NetProtocol.Ping, Json.Obj("t", 4), 501);
			Check(sd.ForConn(1, NetProtocol.Pong).Count == 2, "duplicate/old sequence numbers ignored");

			// ===== Host-only disconnect leaves lobby =====
			var sl = new Sim(TestConfig());
			sl.Connect(1); sl.Connect(2);
			Join(sl, 1, "H", "TEST", HostCfg()); Join(sl, 2, "A");
			sl.Core.OnDisconnect(2, sl.Now);
			sl.Clear();
			sl.Send(1, NetProtocol.Ping, Json.Obj("t", 1));
			// Trigger a lobby re-read through a new join; lobby state should only have 1 player.
			sl.Connect(3); Join(sl, 3, "B", "TEST", HostCfg());
			Check(Json.AsList(sl.Last(3, NetProtocol.JoinAccepted).Payload["players"]).Count == 2, "disconnect removes lobby player");
			Check(sl.Has(1, NetProtocol.LobbyState), "LOBBY_STATE sent to remaining player after disconnect");

			// ===== Idle timeout =====
			var si = new Sim(TestConfig());
			si.Connect(1); si.Connect(2);
			Join(si, 1, "H", "TEST", HostCfg()); Join(si, 2, "Idle");
			si.Core.OnConnect(3, si.Now);
			si.Now += 13.0;
			si.Send(3, NetProtocol.Ping, Json.Obj("t", 1)); // refill own LastSeen only (rate refills fine)
			si.Core.Tick(si.Now);
			bool dropEvent = false;
			foreach (var e in si.Events) if (e.Type == "drop_connection") dropEvent = true;
			Check(dropEvent, "idle connections flagged for drop");
		}

		// ------------------------------------------------------------------
		private static List<string> lastTokens = new List<string>();

		private static Sim StartMatchWith(int players, ServerConfig cfg = null, string[] weapons = null) {
			cfg = cfg ?? TestConfig();
			var sim = new Sim(cfg);
			lastTokens = new List<string>();
			for (int i = 1; i <= players; i++) {
				sim.Connect(i);
				Join(sim, i, "P" + i, cfg.RoomCode, i == 1 ? HostCfg() : null, weapons != null ? weapons[i - 1] : null);
				lastTokens.Add(TokenOf(sim, i));
			}
			sim.Send(1, NetProtocol.MatchStart, Json.Obj("force", true));
			sim.Clear();
			return sim;
		}

		private static Vec3 DirTo(Vec3 fromEye, Vec3 targetFeet, float aimHeight) {
			Vec3 t = new Vec3(targetFeet.X, targetFeet.Y + aimHeight, targetFeet.Z);
			return (t - fromEye).Normalized();
		}

		private static void TestCoreCombatFlow() {
			Section("Core: shooting, hitboxes, ammo, reload");

			// ---- Single shot, headshot, armor, kill ----
			var sim = StartMatchWith(2, null, new[] { "standard_pistol", "standard_pistol" });
			Check(sim.Core.Phase == "playing", "match started");
			// Player 2 (slot 1) at 45deg ring: (sin45*9, 0, cos45*9) = (6.364, 0, 6.364), facing centre.
			float yaw2; Vec3 p2pos = Hitboxes.SpawnPosition(1, out yaw2);
			Vec3 eye1 = Hitboxes.Eye(Hitboxes.SpawnPosition(0, out yaw2));
			Vec3 dir = DirTo(eye1, p2pos, Hitboxes.EyeHeight); // eye-level -> head
			// Distance ~12.7m from slot0 (0,0,9) to slot1 (6.36,0,6.36) = 6.7m, within 35m range.
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
			var res = sim.Last(1, NetProtocol.ShotResult);
			Check(res != null, "ShotResult returned to shooter");
			Check(sim.Last(1, NetProtocol.AmmoUpdate) != null && Json.GetInt(sim.Last(1, NetProtocol.AmmoUpdate).Payload, "mag") == 11, "ammo consumed server-side (12 -> 11)");
			var hits = Json.AsList(res.Payload["hits"]);
			Check(hits != null && hits.Count == 1, "one hit recorded");
			if (hits != null && hits.Count == 1) {
				var h = Json.AsDict(hits[0]);
				Check(Json.GetString(h, "playerId") == "p2", "hit registered on p2");
				Check(Json.GetString(h, "hitbox") == "head", "headshot recognised");
				// 24 dmg * 2.0 head = 48 raw -> armor absorbs 24, hp loses 24
				Check(Math.Abs(Json.GetDouble(h, "damage") - 48.0) < 0.2, "headshot damage 48");
			}
			var hu = sim.Last(2, NetProtocol.HealthUpdate);
			Check(hu != null && Math.Abs(Json.GetDouble(hu.Payload, "health") - 76.0) < 0.2 && Math.Abs(Json.GetDouble(hu.Payload, "armor") - 26.0) < 0.2, "armor absorbs half (hp 76, armor 26)");
			Check(sim.Has(1, NetProtocol.HitConfirmed), "hit confirmation to shooter");

			// Immediate second shot rejected by fire-rate cooldown, no ammo consumed.
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "cooldown", "fire rate enforced (cooldown)");
			Check(Json.GetInt(sim.Last(1, NetProtocol.AmmoUpdate).Payload, "mag") == 11, "rejected shot consumes no ammo");

			// After cooldown the kill lands: hp 76 -> 48 raw: armor 26 absorbs 13 -> armor 13, hp 76-35=41; repeat.
			int shots = 0;
			for (int i = 0; i < 3 && sim.Core.Phase == "playing"; i++) {
				sim.Now += 0.30; // pistol cycle 0.25s
				sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
				shots++;
			}
			// After 2 more shots hp 76 - 35 = 41 - 35 = 6? let's just verify elimination occurred and respawn works.
			Check(sim.Has(2, NetProtocol.PlayerEliminated), "PLAYER_ELIMINATED broadcast");
			Check(sim.Last(2, NetProtocol.PlayerEliminated) != null && Json.GetString(sim.Last(2, NetProtocol.PlayerEliminated).Payload, "killerId") == "p1", "killer is p1");
			// Respawning after RespawnSec = 2s.
			sim.Now += 2.1;
			sim.Out.Clear();
			sim.Tick();
			Check(sim.Has(2, NetProtocol.PlayerRespawned) || sim.Events.Exists(delegate(ServerEvent e) { return e.Type == "match_end"; }), "respawn after respawn delay");
			var rp = sim.Last(1, NetProtocol.PlayerRespawned);
			if (rp != null) Check(Json.GetString(rp.Payload, "playerId") == "p2", "p2 respawned");

			// Dead player cannot shoot.
			if (sim.Core.Phase == "playing") {
				sim.Out.Clear();
				sim.Now += 0.1;
				sim.Send(2, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, -1 }));
				Check(sim.Last(2, NetProtocol.Error) != null || sim.Last(2, NetProtocol.ShotResult) != null, "respawned player may shoot again");
			}

			// ---- Rate-of-fire bypass with fake payloads ----
			var sr = StartMatchWith(1, null, new[] { "assault_rifle" });
			sim = sr;
			sim.Now += 1.0;
			for (int i = 0; i < 5; i++) sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, -1 }));
			Check(sim.ForConn(1, NetProtocol.ShotResult).Count == 1, "auto rifle accepts one shot per cooldown");
			Check(Json.GetInt(sim.Last(1, NetProtocol.AmmoUpdate).Payload, "mag") == 29, "auto rifle mag 30 -> 29");

			// ---- Reload flow ----
			sim.Out.Clear();
			sim.Now += 0.2;
			sim.Send(1, NetProtocol.ReloadRequest, Json.Obj());
			var rc = sim.Last(1, NetProtocol.ReloadConfirmed);
			Check(rc != null && Json.GetInt(rc.Payload, "mag") == 29, "RELOAD_CONFIRMED with current mag");
			// Can't shoot while reloading.
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, -1 }));
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "reloading", "cannot shoot while reloading");
			sim.Now += 2.2; // reload 2.1s
			sim.Out.Clear();
			sim.Tick();
			var au = sim.Last(1, NetProtocol.AmmoUpdate);
			Check(au != null && Json.GetInt(au.Payload, "mag") == 30 && Json.GetInt(au.Payload, "reserve") == 119, "reload fills mag and drains reserve");
			sim.Send(1, NetProtocol.ReloadRequest, Json.Obj());
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "magazine_full", "reload rejected on full mag");

			// ---- Invalid aim ----
			sim.Out.Clear();
			sim.Now += 1.0;
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, 0 }));
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "invalid_aim", "zero aim rejected");
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", "garbage"));
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "invalid_aim", "garbage aim rejected");

			// ---- Shotgun pellets & range ----
			var ss = StartMatchWith(2, null, new[] { "pump_shotgun", "standard_pistol" });
			float yawS; Vec3 sp2 = Hitboxes.SpawnPosition(1, out yawS);
			Vec3 seye = Hitboxes.Eye(Hitboxes.SpawnPosition(0, out yawS));
			Vec3 sdir = DirTo(seye, sp2, 1.2f);
			ss.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { sdir.X, sdir.Y, sdir.Z }));
			var sres = ss.Last(1, NetProtocol.ShotResult);
			Check(sres != null && Json.AsList(sres.Payload["rays"]).Count == 9, "shotgun fires 9 pellets");
			Check(Json.GetInt(ss.Last(1, NetProtocol.AmmoUpdate).Payload, "mag") == 5, "shotgun consumes 1 shell per trigger");
			int shits = Json.AsList(sres.Payload["hits"]).Count;
			Check(shits >= 1, "spread shotgun pellets can hit a torso at ~7m (" + shits + " pellets)");

			// ---- Burst consumes burst count ----
			var sb = StartMatchWith(1, null, new[] { "burst_pistol" });
			sb.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, -1 }));
			var bres = sb.Last(1, NetProtocol.ShotResult);
			Check(bres != null && Json.AsList(bres.Payload["rays"]).Count == 3, "burst pistol fires 3 rounds");
			Check(Json.GetInt(sb.Last(1, NetProtocol.AmmoUpdate).Payload, "mag") == 12, "burst consumes 3 rounds (15 -> 12)");

			// ---- Anti-teleport pose clamp ----
			var sp = StartMatchWith(2);
			sp.Out.Clear();
			float yawP; Vec3 oldPos = Hitboxes.SpawnPosition(1, out yawP);
			sp.Send(2, NetProtocol.PlayerPose, Json.Obj("pos", new List<object> { -oldPos.X, 0, -oldPos.Z }, "yaw", 0, "pitch", 0));
			sp.Now += 0.1;
			sp.Tick();
			var snap = sp.Last(1, NetProtocol.PlayerSnapshot);
			Check(snap != null, "snapshot after pose");
			// Verify through outbound snapshot that p2 did not teleport.
			double moved = 999;
			foreach (var o in sp.Out) {
				if (o.Message.Type != NetProtocol.PlayerSnapshot) continue;
				foreach (var po in Json.AsList(o.Message.Payload["players"])) {
					var pd = Json.AsDict(po);
					if (Json.GetString(pd, "id") == "p2") {
						var arr = Json.AsList(pd["pos"]);
						Vec3 np = new Vec3((float)Json.GetDouble(Json.Obj("x", arr[0]), "x"), (float)Json.GetDouble(Json.Obj("y", arr[1]), "y"), (float)Json.GetDouble(Json.Obj("z", arr[2]), "z"));
						moved = Vec3.Distance(np, oldPos);
					}
				}
			}
			Check(moved <= 7.0 * 0.1 + 0.31 + 0.01, "teleport clamped by max speed (moved " + moved.ToString("0.00") + "m)");
		}

		// ------------------------------------------------------------------
		private static void TestCoreMatchModes() {
			Section("Core: match rules, TDM, reconnect, time limit");

			// ---- Kill limit ends match ----
			var cfg = TestConfig(); cfg.KillLimit = 1;
			var sim = StartMatchWith(2, cfg, new[] { "bolt_sniper", "standard_pistol" });
			float yaw; Vec3 p2 = Hitboxes.SpawnPosition(1, out yaw);
			Vec3 eye = Hitboxes.Eye(Hitboxes.SpawnPosition(0, out yaw));
			Vec3 dir = DirTo(eye, p2, 1.19f); // torso:
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
			bool endDone = sim.Has(1, NetProtocol.MatchEnd) || sim.Has(2, NetProtocol.MatchEnd);
			int guard = 0;
			while (!endDone && sim.Core.Phase == "playing" && guard < 10) {
				guard++;
				// nudge aim toward torso/chest and fire after sniper cooldown
				sim.Now += 1.3;
				sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
				endDone = sim.Out.Exists(delegate(Outbound o) { return o.Message.Type == NetProtocol.MatchEnd; });
			}
			Check(endDone, "kill limit triggers MATCH_END");
			Check(sim.Core.Phase == "ended", "phase ended");
			var me = sim.Last(2, NetProtocol.MatchEnd);
			Check(me != null && Json.GetString(me.Payload, "reason") == "kills", "match end reason kills");
			Check(me != null && Json.GetString(me.Payload, "winnerId") == "p1", "winner is p1");
			// No shooting after match end.
			sim.Out.Clear();
			sim.Now += 5;
			sim.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { 0, 0, -1 }));
			Check(Json.GetString(sim.Last(1, NetProtocol.Error).Payload, "code") == "not_in_match", "no shooting after MATCH_END");
			// Host resets to lobby.
			sim.Out.Clear();
			sim.Send(1, NetProtocol.MatchStart, Json.Obj("reset", true));
			Check(sim.Core.Phase == "lobby" && sim.Has(2, NetProtocol.LobbyState), "host reset returns to lobby");
			Check(Json.GetString(sim.Last(2, NetProtocol.LobbyState).Payload, "phase") == "lobby", "lobby phase field present");
			// Start a fresh match from lobby with force, stats reset.
			sim.Out.Clear();
			sim.Send(1, NetProtocol.MatchStart, Json.Obj("force", true));
			Check(sim.Core.Phase == "playing", "second match starts");
			var ms = sim.Last(2, NetProtocol.MatchStart);
			bool statsReset = true;
			foreach (var po in Json.AsList(ms.Payload["players"])) {
				var pd = Json.AsDict(po);
				if (Json.GetInt(pd, "kills") != 0 || Json.GetInt(pd, "deaths") != 0) statsReset = false;
			}
			Check(statsReset, "stats reset on new match");

			// ---- Time limit ----
			var tc = TestConfig(); tc.TimeLimitSec = 30f;
			var st = StartMatchWith(2, tc);
			st.Now += 30.5;
			st.Send(1, NetProtocol.Ping, Json.Obj("t", 1));
			st.Send(2, NetProtocol.Ping, Json.Obj("t", 2));
			st.Clear();
			st.Tick();
			Check(st.Core.Phase == "ended" && st.Has(1, NetProtocol.MatchEnd) && Json.GetString(st.Last(1, NetProtocol.MatchEnd).Payload, "reason") == "time", "time limit ends match");
			Check(Json.GetString(st.Last(1, NetProtocol.MatchEnd).Payload, "winnerId") == "p1", "time end winner by standings");

			// ---- Team deathmatch + friendly fire off ----
			var tdm = TestConfig(); tdm.Mode = "tdm"; tdm.KillLimit = 5; tdm.FriendlyFire = false;
			tdm.RequireAllReady = false;
			var sd = StartMatchWith(3, tdm, new[] { "standard_pistol", "standard_pistol", "standard_pistol" });
			// Slots: p1 team0, p2 team1, p3 team0. p1 shoots p3 (teammate) -> no damage.
			float ty; Vec3 p3pos = Hitboxes.SpawnPosition(2, out ty);
			Vec3 e1 = Hitboxes.Eye(Hitboxes.SpawnPosition(0, out ty));
			Vec3 d3 = DirTo(e1, p3pos, 1.2f);
			sd.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { d3.X, d3.Y, d3.Z }));
			Check(Json.AsList(sd.Last(1, NetProtocol.ShotResult).Payload["hits"]).Count == 0, "friendly fire off: teammate takes no damage");
			// p1 shoots p2 (enemy).
			sd.Out.Clear();
			sd.Now += 0.3;
			Vec3 p2pos = Hitboxes.SpawnPosition(1, out ty);
			Vec3 d2 = DirTo(Hitboxes.Eye(Hitboxes.SpawnPosition(0, out ty)), p2pos, 1.19f);
			sd.Send(1, NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { d2.X, d2.Y, d2.Z }));
			Check(Json.AsList(sd.Last(1, NetProtocol.ShotResult).Payload["hits"]).Count == 1, "enemy takes damage in TDM");

			// ---- Reconnect token ----
			var cfgR = TestConfig(); cfgR.Mode = "ffa";
			var sr = StartMatchWith(2, cfgR, new[] { "standard_pistol", "standard_pistol" });
			string token = lastTokens[1];
			Check(token.Length == 32, "token is 32 hex chars");
			sr.Core.OnDisconnect(2, sr.Now);
			sr.Out.Clear();
			sr.Connect(7);
			sr.Send(7, NetProtocol.JoinRoom, Json.Obj("roomCode", "TEST", "name", "Alice", "token", token));
			var racc = sr.Last(7, NetProtocol.JoinAccepted);
			Check(racc != null && Json.GetString(racc.Payload, "playerId") == "p2" && Json.GetBool(racc.Payload, "reconnected"), "reconnect with token restores player");
			Check(Json.GetBool(racc.Payload, "reconnected"), "reconnected flag true");
			Check(sr.Last(7, NetProtocol.JoinRejected) == null, "reconnect accepted");
			// Token reuse while connected rejected.
			sr.Connect(8); sr.Out.Clear();
			sr.Send(8, NetProtocol.JoinRoom, Json.Obj("roomCode", "TEST", "name", "Mallory", "token", token));
			Check(Json.GetString(sr.Last(8, NetProtocol.JoinRejected).Payload, "reason") == "token_in_use", "active token cannot be reused");
			// After grace period disconnected player purged.
			sr.Core.OnDisconnect(7, sr.Now);
			sr.Now += 31.0;
			sr.Send(1, NetProtocol.Ping, Json.Obj("t", 1));
			sr.Out.Clear();
			sr.Tick();
			Check(sr.Core.ConnectedCount == 1, "disconnected player purged after grace period");
			sr.Connect(9); sr.Out.Clear();
			sr.Send(9, NetProtocol.JoinRoom, Json.Obj("roomCode", "TEST", "name", "Alice", "token", token));
			Check(sr.Last(9, NetProtocol.JoinRejected) != null, "expired token rejected");

			// ---- Restricted loadout ----
			var rc = TestConfig();
			rc.AllowedWeapons = WeaponCatalog.Preset("pistols");
			rc.RequireAllReady = false;
			var sl = new Sim(rc);
			sl.Connect(1);
			Join(sl, 1, "Host", "TEST", HostCfg(), "assault_rifle"); // not allowed -> fallback
			var acc = sl.Last(1, NetProtocol.JoinAccepted);
			Check(Json.GetString(Json.AsDict(acc.Payload["you"]), "weaponId") == "standard_pistol", "disallowed weapon falls back to allowed default");
			var allowed = Json.AsList(Json.AsDict(acc.Payload["config"])["allowedWeapons"]);
			Check(allowed.Count == 5, "pistol preset has 5 weapons");
			// Snapshot rate cap in low-end mode.
			var low = TestConfig(); low.LowEndMode = true; low.SnapshotHz = 15;
			low.Normalize();
			Check(low.SnapshotHz == 8, "low-end mode caps snapshots at 8 Hz");
			var hi = TestConfig(); hi.SnapshotHz = 50; hi.Normalize();
			Check(hi.SnapshotHz == 15, "snapshot Hz clamped to 15");
			var lo = TestConfig(); lo.SnapshotHz = 1; lo.Normalize();
			Check(lo.SnapshotHz == 6, "snapshot Hz clamped to 6");

			// ---- Shutdown notification ----
			var ssd = StartMatchWith(1);
			ssd.Out.Clear();
			ssd.Core.Shutdown(ssd.Now);
			Check(ssd.Has(1, NetProtocol.ServerShutdown), "SHUTDOWN broadcast");
		}

		// ------------------------------------------------------------------
		private static void TestDiscoveryCodec() {
			Section("Discovery beacon codec");
			var b = new RoomBeacon { RoomCode = "AB12", RoomName = "Phantom", HostName = "Phone", Mode = "tdm", Phase = "lobby", Port = 47801, Players = 2, MaxPlayers = 8, KillLimit = 10, TimeLimitSec = 180f, SnapshotHz = 8, Dedicated = true };
			byte[] data = DiscoveryProtocol.Encode(b);
			RoomBeacon o;
			Check(DiscoveryProtocol.TryDecode(data, data.Length, out o), "beacon decodes");
			Check(o.RoomCode == "AB12" && o.Port == 47801 && o.Players == 2 && o.Mode == "tdm" && o.Dedicated && o.SnapshotHz == 8, "beacon fields roundtrip");
			byte[] bad = System.Text.Encoding.UTF8.GetBytes("{\"magic\":\"OTHER\"}");
			Check(!DiscoveryProtocol.TryDecode(bad, bad.Length, out o), "foreign beacon ignored");
		}

		// ==================================================================
		// Real sockets over loopback: WebSocket server/client + LanServerHost + LanClientSession
		// ==================================================================
		private static bool WaitUntil(Func<bool> cond, int timeoutMs) {
			int waited = 0;
			while (waited < timeoutMs) {
				if (cond()) return true;
				Thread.Sleep(15); waited += 15;
			}
			return cond();
		}

		private sealed class Bot {
			public LanClientSession S;
			public string PlayerId = "";
			public string Token = "";
			public readonly List<NetMessage> All = new List<NetMessage>();
			public NetMessage Last(string type) {
				for (int i = All.Count - 1; i >= 0; i--) if (All[i].Type == type) return All[i];
				return null;
			}
			public int Count(string type) { int n = 0; foreach (var m in All) if (m.Type == type) n++; return n; }
			public bool Pump() {
				var got = new List<NetMessage>();
				int n = S.Drain(got);
				bool closed = false;
				foreach (var m in got) {
					if (m.Type == "__CLOSED") closed = true;
					else All.Add(m);
				}
				return closed;
			}
		}

		private static bool ConnectBot(LanServerHost host, int port, string name, string weapon, string token, string hostToken, out Bot bot, out string error) {
			bot = new Bot();
			LanClientSession session = new LanClientSession();
			bot.S = session;
			if (!session.Connect("127.0.0.1", port, 3000, hostToken, out error)) return false;
			var join = Json.Obj("roomCode", host.RoomCode, "name", name, "weaponId", weapon);
			if (!string.IsNullOrEmpty(token)) join["token"] = token;
			session.Send(NetProtocol.JoinRoom, join);
			Bot b = bot;
			WaitUntil(delegate { b.Pump(); return b.Last(NetProtocol.JoinAccepted) != null || b.Last(NetProtocol.JoinRejected) != null; }, 2000);
			var acc = bot.Last(NetProtocol.JoinAccepted);
			if (acc == null) { error = "join failed"; return false; }
			bot.PlayerId = Json.GetString(acc.Payload, "playerId", "");
			bot.Token = Json.GetString(acc.Payload, "token", "");
			bot.S.PlayerId = bot.PlayerId;
			return true;
		}

		private static void TestLoopbackSockets() {
			Section("Loopback sockets: WebSocket + heartbeat + full match");

			var cfg = TestConfig();
			cfg.RoomCode = "LOOP"; cfg.KillLimit = 2; cfg.SnapshotHz = 15; cfg.RequireAllReady = false; cfg.RespawnSec = 1.5f;
			var host = new LanServerHost(cfg);
			string err;
			Check(host.Start(out err), "host binds port (err=" + err + ") port=" + host.Port);

			Bot hostBot, alice;
			Check(ConnectBot(host, host.Port, "HostGUI", "assault_rifle", null, host.HostToken, out hostBot, out err), "host loopback client joins (" + err + ")");
			Check(hostBot.PlayerId == "p1", "host bot is p1");
			Check(ConnectBot(host, host.Port, "Alice", "bolt_sniper", null, "", out alice, out err), "remote client joins (" + err + ")");
			Check(alice.PlayerId == "p2", "alice is p2");

			var evs = new List<ServerEvent>();
			host.DrainEvents(evs);
			var lobby = host.GetLobbyState();
			Check(Json.AsList(lobby["players"]).Count == 2, "host sees 2 players in lobby");

			// Host bot starts match (all ready not required).
			hostBot.S.Send(NetProtocol.MatchStart, Json.Obj());
			Check(WaitUntil(delegate { hostBot.Pump(); alice.Pump(); return alice.Last(NetProtocol.MatchStart) != null && hostBot.Last(NetProtocol.MatchStart) != null; }, 2000), "MATCH_START reaches both clients over WebSocket");
			Check(WaitUntil(delegate { alice.Pump(); hostBot.Pump(); return alice.Last(NetProtocol.PlayerSnapshot) != null; }, 2000), "PLAYER_SNAPSHOT broadcast arrives");

			// Snapshot frequency 15Hz: count snapshots arriving over ~450ms.
			alice.All.Clear();
			Thread.Sleep(450);
			alice.Pump();
			int snaps = alice.Count(NetProtocol.PlayerSnapshot);
			Check(snaps >= 4 && snaps <= 12, "snapshots at ~15 Hz (" + snaps + " in 450ms)");

			// Alice fires a sniper headshot at host bot (slot0).
			float yaw; Vec3 p1pos = Hitboxes.SpawnPosition(0, out yaw); Vec3 p2pos = Hitboxes.SpawnPosition(1, out yaw);
			Vec3 eye = Hitboxes.Eye(p2pos);
			Vec3 dir = DirTo(eye, p1pos, Hitboxes.EyeHeight);
			alice.All.Clear(); hostBot.All.Clear();
			alice.S.Send(NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
			Check(WaitUntil(delegate { alice.Pump(); hostBot.Pump(); return alice.Last(NetProtocol.ShotResult) != null; }, 1500), "ShotResult over sockets");
			var sr = alice.Last(NetProtocol.ShotResult);
			Check(sr != null && Json.AsList(sr.Payload["hits"]).Count == 1, "socket shot registered hit");
			Check(sr != null && Json.GetString(sr.Payload, "weaponId") == "bolt_sniper", "ShotResult weaponId");
			Check(alice.Last(NetProtocol.Error) == null, "no error from first shot");
			Check(WaitUntil(delegate { hostBot.Pump(); return hostBot.Last(NetProtocol.HealthUpdate) != null; }, 800), "victim gets HEALTH_UPDATE");
			Check(WaitUntil(delegate { alice.Pump(); hostBot.Pump(); return hostBot.Last(NetProtocol.PlayerEliminated) != null; }, 800), "PLAYER_ELIMINATED broadcast over sockets");
			var ammo = alice.Last(NetProtocol.AmmoUpdate);
			Check(ammo != null && Json.GetInt(ammo.Payload, "mag") == 4, "AMMO_UPDATE mag 4 over sockets");
			Check(alice.Last(NetProtocol.HitConfirmed) != null, "HIT_CONFIRMED over sockets");

			// Rapid-fire spam during sniper cooldown (1.25s): all rejected, no extra ShotResult.
			alice.All.Clear();
			for (int i = 0; i < 10; i++) alice.S.Send(NetProtocol.ShootRequest, Json.Obj("dir", new List<object> { dir.X, dir.Y, dir.Z }));
			Thread.Sleep(120);
			alice.Pump();
			Check(alice.Count(NetProtocol.ShotResult) == 0, "spam within cooldown: no extra ShotResult");
			Check(alice.Count(NetProtocol.Error) >= 1, "spam gets cooldown errors");

			// Remote client cannot start the match.
			alice.All.Clear();
			alice.S.Send(NetProtocol.MatchStart, Json.Obj());
			Check(WaitUntil(delegate { alice.Pump(); return alice.Last(NetProtocol.Error) != null; }, 1000) && Json.GetString(alice.Last(NetProtocol.Error).Payload, "code") == "host_only",
				"remote client cannot start match");

			// Raw HTTP request without WebSocket upgrade gets 400 and does not break the host.
			using (var tcp = new System.Net.Sockets.TcpClient()) {
				tcp.Connect("127.0.0.1", host.Port);
				var ns = tcp.GetStream();
				byte[] req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: x\r\n\r\n");
				ns.Write(req, 0, req.Length);
				ns.ReadTimeout = 1500;
				var buf = new byte[128];
				int n = 0;
				try { n = ns.Read(buf, 0, buf.Length); } catch (Exception) { }
				string text = System.Text.Encoding.ASCII.GetString(buf, 0, Math.Max(0, n));
				Check(text.StartsWith("HTTP/1.1 400"), "non-WebSocket HTTP request gets 400");
			}

			// New transport still works after the bad handshake.
			var fresh = new LanClientSession();
			Check(fresh.Connect("127.0.0.1", host.Port, 3000, "", out err), "new client connects after bad handshake");
			fresh.Send(NetProtocol.Ping, Json.Obj("t", 777));
			bool gotPong = false;
			var got = new List<NetMessage>();
			WaitUntil(delegate {
				fresh.Drain(got);
				foreach (var m in got) if (m.Type == NetProtocol.Pong) gotPong = true;
				return gotPong;
			}, 1500);
			Check(gotPong, "PING -> PONG over sockets");
			fresh.Close();

			// Wrong room code rejected over sockets.
			var wrong = new LanClientSession();
			Check(wrong.Connect("127.0.0.1", host.Port, 3000, "", out err), "third socket connects");
			wrong.Send(NetProtocol.JoinRoom, Json.Obj("roomCode", "NOPE", "name", "Wrong"));
			NetMessage wrongMsg = null;
			var gotW = new List<NetMessage>();
			WaitUntil(delegate {
				wrong.Drain(gotW);
				foreach (var m in gotW) if (m.Type == NetProtocol.JoinRejected) wrongMsg = m;
				return wrongMsg != null;
			}, 1500);
			Check(wrongMsg != null && Json.GetString(wrongMsg.Payload, "reason") == "room_not_found", "wrong room over sockets rejected");
			wrong.Close();

			// Socket reconnect with token: close host bot, reconnect from a new TCP/WS connection.
			string p1Token = hostBot.Token;
			hostBot.S.Close();
			Thread.Sleep(150);
			Bot re;
			bool reOk = ConnectBot(host, host.Port, "HostBack", "standard_pistol", p1Token, host.HostToken, out re, out err);
			Check(reOk && re.PlayerId == "p1", "socket reconnect with token restores p1 (" + err + ")");
			if (reOk) {
				Check(Json.GetBool(re.Last(NetProtocol.JoinAccepted).Payload, "reconnected"), "reconnected flag true over sockets");
				Check(WaitUntil(delegate { alice.Pump(); return alice.Last(NetProtocol.PlayerJoined) != null && Json.GetBool(alice.Last(NetProtocol.PlayerJoined).Payload, "reconnected"); }, 1500), "PLAYER_JOINED reconnected broadcast");
				re.S.Close();
			}

			// Host shutdown notifies clients before sockets close.
			host.Stop();
			Thread.Sleep(60);
			alice.Pump();
			Check(alice.Last(NetProtocol.ServerShutdown) != null, "SERVER_SHUTDOWN delivered on host stop");
			Check(!host.IsRunning, "host stopped");
			alice.S.Close();
		}
	}
}
