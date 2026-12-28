using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ShootAR.Net;
using UnityEngine;

namespace ShootAR.Phantom
{
	public sealed class LanPlayer {
		public string Id = "";
		public string Name = "";
		public int Slot;
		public int Team;
		public bool Ready;
		public bool Connected = true;
		public bool IsHostClient;
		public bool IsBot;
		public bool Alive = true;
		public float Height = Hitboxes.DefaultPlayerHeight;
		public string WeaponId = "standard_pistol";
		public float Health = 100f;
		public float Armor = 50f;
		public int Kills, Deaths, Score;
		public int Mag, Reserve;
		public Vector3 Pos;
		public float Yaw, Pitch;
		public float RespawnIn;
		public bool Reloading;
	}

	public sealed class LanFlag {
		public int Team;
		public Vector3 Pos;
		public string CarrierId = "";
		public bool AtHome = true;
	}

	/// <summary>
	/// Main-thread networking facade for both "Mở phòng trên máy này" và "Vào phòng với tư cách máy khách".
	/// Host mode runs a <see cref="LanServerHost"/> plus a loopback <see cref="LanClientSession"/>
	/// so the hosting phone uses the exact same client protocol as everyone else.
	/// All callbacks are pumped in Update(); UI and arena code never touch sockets directly.
	/// </summary>
	public class LanController : MonoBehaviour
	{
		public static LanController Instance { get; private set; }

		// Session facts
		public string Role = "idle";            // idle | host | client
		public string Phase = "idle";           // idle | connecting | lobby | playing | ended | error | closed
		public string SelfId = "";
		public string Token = "";
		public string RoomCode = "";
		public string RoomName = "";
		public string HostName = "";
		public string Mode = "ffa";
		public int KillLimit = 15;
		public float TimeLimitSec = 300f;
		public int MaxPlayers = 8;
		public int BotCount;
		public int SnapshotHz = 12;
		public bool LowEnd;
		public bool DedicatedHost;
		public bool FriendlyFire = true;
		public bool CoverCheck = false;
		public float RespawnSec = 3f;
		public string HostToken = "";
		public int HostPort;
		public bool IsHost { get { return Role == "host"; } }
		public string LastError = "";
		public string LastErrorCode = "";
		public string StatusLine = "";
		public bool FullSession { get { return Role == "host" || Role == "client"; } }
		public float MatchEndsIn;
		public float MatchDuration;
		public long RttMs;
		public string WinnerId = "";
		public int WinnerTeam = -1;
		public string EndReason = "";
		public List<int> TeamScores = new List<int> { 0, 0 };
		public List<LanPlayer> Standings = new List<LanPlayer>();
		public readonly Dictionary<string, Vector3> AmmoBoxes = new Dictionary<string, Vector3>();
		public readonly Dictionary<string, string> AmmoBoxKinds = new Dictionary<string, string>();
		public float UavEndTime;
		public string LastPickupToast = "";
		public Vector3 FlashBangPos;
		public int FlashBangSeq;
		public float LastPickupToastAt;
		public string LastElimSummary = "";
		public float LastElimAt;
		public bool ServerShutdownSeen;
		public int[] CtfScores = new int[] { 0, 0 };
		public int CaptureLimit = 3;
		public string InfectionZeroId = "";
		public readonly LanFlag[] Flags = new LanFlag[] {
			new LanFlag { Team = 0, Pos = new Vector3(0f, 0f, 11f), AtHome = true },
			new LanFlag { Team = 1, Pos = new Vector3(0f, 0f, -11f), AtHome = true }
		};

		private string pendingName = "Phantom", pendingWeapon = "standard_pistol";
		private LanServerHost host;
		private LanClientSession session;
		private LanDiscoveryListener discovery;
		private bool wantDiscovery;
		private readonly List<string> allowedWeapons = new List<string>();
		private readonly Dictionary<string, LanPlayer> players = new Dictionary<string, LanPlayer>();
		private readonly List<NetMessage> drained = new List<NetMessage>();
		private readonly List<ServerEvent> hostEvents = new List<ServerEvent>();
		private float lastPingAt;
		private bool pendingJoin;

		public event Action<string, NetMessage> OnNet;
		public event Action OnChanged;

		private void Awake() {
			if (Instance != null && Instance != this) { Destroy(gameObject); return; }
			Instance = this;
			DontDestroyOnLoad(gameObject);
		}

		private void OnDestroy() {
			if (Instance == this) Instance = null;
		}

		public static LanController Ensure() {
			if (Instance != null) return Instance;
			var go = new GameObject("LanController");
			return go.AddComponent<LanController>();
		}

		// ------------------------------------------------------------------
		// Introspection used by UI
		// ------------------------------------------------------------------
		public LanPlayer Self { get { LanPlayer p; return players.TryGetValue(SelfId, out p) ? p : null; } }
		public bool AllowedWeapon(string id) { return allowedWeapons.Count == 0 || allowedWeapons.Contains(id); }
		public List<string> AllowedWeapons { get { return allowedWeapons.Count == 0 ? WeaponCatalog.Ids() : new List<string>(allowedWeapons); } }
		public List<LanPlayer> Players {
			get {
				var list = new List<LanPlayer>(players.Values);
				list.Sort(delegate(LanPlayer a, LanPlayer b) { return a.Slot.CompareTo(b.Slot); });
				return list;
			}
		}
		public int PlayerCount { get { return players.Count; } }
		public bool HasOtherHumans {
			get {
				foreach (var kv in players) if (kv.Value != null && !kv.Value.IsBot && kv.Value.Id != SelfId && kv.Value.Connected) return true;
				return false;
			}
		}
		public LanPlayer GetPlayer(string id) { LanPlayer p; return id != null && players.TryGetValue(id, out p) ? p : null; }

		public static string LocalIPv4() {
			try {
				foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
					if (ni.OperationalStatus != OperationalStatus.Up) continue;
					if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
					foreach (var ua in ni.GetIPProperties().UnicastAddresses) {
						if (ua.Address.AddressFamily == AddressFamily.InterNetwork) {
							string s = ua.Address.ToString();
							if (!s.StartsWith("127.")) return s;
						}
					}
				}
				foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName())) {
					if (ip.AddressFamily == AddressFamily.InterNetwork && !ip.ToString().StartsWith("127.")) return ip.ToString();
				}
			}
			catch (Exception) { }
			return "127.0.0.1";
		}

		public List<DiscoveredRoom> ScanRooms() {
			EnsureDiscovery();
			return discovery != null ? discovery.Snapshot() : new List<DiscoveredRoom>();
		}

		private void EnsureDiscovery() {
			wantDiscovery = true;
			if (discovery != null) return;
			discovery = new LanDiscoveryListener();
			string err;
			if (!discovery.Start(out err)) {
				discovery = null;
			}
		}

		public void StopDiscovery() {
			wantDiscovery = false;
			if (discovery != null) { try { discovery.Stop(); } catch (Exception) { } discovery = null; }
		}

		// ------------------------------------------------------------------
		// Host / join
		// ------------------------------------------------------------------
		public ServerConfig BuildHostConfig(string roomName, string mode, int maxPlayers, int killLimit, float timeLimitSec, bool lowEnd, bool dedicated, int botCount = 0, bool coverCheck = false) {
			var cfg = new ServerConfig {
				RoomCode = NetRandom.RoomCode(),
				RoomName = string.IsNullOrEmpty(roomName) ? "Đấu Trường Phantom" : roomName,
				HostName = PhantomSettings.PlayerName,
				Mode = mode, MaxPlayers = maxPlayers, BotCount = botCount, KillLimit = killLimit, TimeLimitSec = timeLimitSec,
				LowEndMode = lowEnd, DedicatedHost = dedicated, CoverCheck = coverCheck,
				SnapshotHz = lowEnd ? 8 : 12, RespawnSec = 3f, FriendlyFire = mode == "ffa" || mode == "gungame",
				RequireAllReady = true
			};
			cfg.Normalize();
			return cfg;
		}

		public bool StartHostSession(ServerConfig cfg, string playerName, string weaponId, out string error, float heightMeters = 0f) {
			error = null;
			LeaveInternal(true);
			if (!Hitboxes.IsValidHeight(heightMeters)) {
				error = "Chiều cao phải lớn hơn 1.40m và nhỏ hơn 2.00m.";
				LastError = error;
				Phase = "error";
				return false;
			}
			if (cfg == null) cfg = BuildHostConfig("Đấu Trường Phantom", "ffa", 8, 15, 300f, false, false);
			host = new LanServerHost(cfg);
			HostToken = host.HostToken;
			HostPort = 0;
			if (!host.Start(out error)) { host = null; Role = "idle"; Phase = "error"; LastError = error; return false; }
			HostPort = host.Port;
			Role = "host";
			pendingName = string.IsNullOrEmpty(playerName) ? PhantomSettings.PlayerName : playerName;
			pendingWeapon = string.IsNullOrEmpty(weaponId) ? PhantomSettings.LastWeapon : weaponId;
			StopDiscovery();
			if (!OpenSession("127.0.0.1", HostPort, HostToken, out error)) { host.Stop(); host = null; Role = "idle"; Phase = "error"; LastError = error; return false; }
			Phase = "connecting";
			pendingJoin = true;
			Send(NetProtocol.JoinRoom, Json.Obj("roomCode", cfg.RoomCode, "name", pendingName, "weaponId", pendingWeapon, "height", Math.Round(heightMeters, 2), "hostToken", HostToken));
			return true;
		}

		public bool JoinSession(string address, int port, string roomCode, string playerName, string weaponId, string reconnectToken, out string error, float heightMeters = 0f) {
			error = null;
			LeaveInternal(true);
			if (!Hitboxes.IsValidHeight(heightMeters)) {
				error = "Chiều cao phải lớn hơn 1.40m và nhỏ hơn 2.00m.";
				LastError = error;
				Phase = "error";
				return false;
			}
			Role = "client";
			pendingName = string.IsNullOrEmpty(playerName) ? PhantomSettings.PlayerName : playerName;
			pendingWeapon = string.IsNullOrEmpty(weaponId) ? PhantomSettings.LastWeapon : weaponId;
			StopDiscovery();
			if (!OpenSession(address, port, "", out error)) { Role = "idle"; Phase = "error"; LastError = error; return false; }
			Phase = "connecting";
			pendingJoin = true;
			var payload = Json.Obj("roomCode", (roomCode ?? "").Trim().ToUpperInvariant(), "name", pendingName, "weaponId", pendingWeapon, "height", Math.Round(heightMeters, 2));
			if (!string.IsNullOrEmpty(reconnectToken)) payload["token"] = reconnectToken;
			Send(NetProtocol.JoinRoom, payload);
			return true;
		}

		private bool OpenSession(string address, int port, string hostToken, out string error) {
			error = null;
			session = new LanClientSession();
			if (!session.Connect(address, port, 3000, hostToken, out error)) {
				session = null;
				return false;
			}
			return true;
		}

		public void Send(string type, Dictionary<string, object> payload) {
			if (session == null) return;
			try { session.Send(type, payload); }
			catch (Exception ex) { LastError = ex.Message; }
		}

		public void SetReady(bool ready) { Send(NetProtocol.PlayerReady, Json.Obj("ready", ready)); }
		public void ChangeWeapon(string weaponId) { Send(NetProtocol.WeaponChange, Json.Obj("weaponId", weaponId)); }
		public void StartMatch() { Send(NetProtocol.MatchStart, Json.Obj("force", true)); }
		public void Rematch() { Send(NetProtocol.MatchStart, Json.Obj("force", true)); }
		public void BackToLobby() { Send(NetProtocol.MatchStart, Json.Obj("reset", true)); }
		public void SendPose(Vector3 pos, float yawDeg, float pitchDeg, float crouch01 = 0f, string gait = "idle") {
			Send(NetProtocol.PlayerPose, Json.Obj("pos", Arr3(pos), "yaw", Math.Round(yawDeg, 1), "pitch", Math.Round(pitchDeg, 1),
				"crouch", Math.Round(Mathf.Clamp01(crouch01), 2), "gait", gait ?? "idle"));
		}
		public void SendShoot(Vector3 dir) {
			if (CoverCheck && PhantomVision.Available) {
				VisionOcclusion occ;
				PhantomVision.GetOcclusion(out occ);
				if (occ.Kind != VisionObstacleKind.Open && occ.Kind != VisionObstacleKind.Person && occ.Confidence > 0f) {
					Send(NetProtocol.ShootRequest, Json.Obj(
						"dir", Arr3(dir),
						"occKind", (int)occ.Kind,
						"occDist", Math.Round(occ.EstimatedDistM, 2),
						"occConf", Math.Round(occ.Confidence, 2),
						"occAgeMs", Math.Round(occ.FrameAgeMs, 1)));
					return;
				}
			}
			Send(NetProtocol.ShootRequest, Json.Obj("dir", Arr3(dir)));
		}
		public void SendReload() { Send(NetProtocol.ReloadRequest, Json.Obj()); }
		public void SendPickup(string boxId) { Send(NetProtocol.PickupRequest, Json.Obj("id", boxId ?? "")); }
		public void SendFlashBang(Vector3 pos) { Send(NetProtocol.FlashBang, Json.Obj("pos", Arr3(pos))); }

		/// <summary>Leave the current room (stops server if hosting) and go back to idle.</summary>
		public void Leave() {
			LeaveInternal(false);
			OnChanged?.Invoke();
		}

		private void LeaveInternal(bool silent) {
			pendingJoin = false;
			try { if (session != null && (Phase == "lobby" || Phase == "playing" || Phase == "ended") && !ServerShutdownSeen) session.Send(NetProtocol.LeaveRoom, Json.Obj()); } catch (Exception) { }
			try { if (session != null) session.Close(); } catch (Exception) { }
			session = null;
			try { if (host != null) host.Stop(); } catch (Exception) { }
			host = null;
			players.Clear(); allowedWeapons.Clear(); drained.Clear(); hostEvents.Clear(); AmmoBoxes.Clear();
			standingsClear();
			SelfId = ""; Token = ""; RoomCode = ""; RoomName = ""; HostName = ""; HostToken = ""; HostPort = 0;
			Phase = "idle"; Role = "idle"; ServerShutdownSeen = false;
			MatchEndsIn = 0f; WinnerId = ""; WinnerTeam = -1; EndReason = ""; LastElimSummary = "";
			if (!silent) { LastError = ""; LastErrorCode = ""; }
		}

		private void standingsClear() { Standings = new List<LanPlayer>(); TeamScores = new List<int> { 0, 0 }; }

		// ------------------------------------------------------------------
		// Pump
		// ------------------------------------------------------------------
		private void Update() {
			if (wantDiscovery && discovery == null) EnsureDiscovery();
			if (host != null) {
				hostEvents.Clear();
				if (host.DrainEvents(hostEvents)) {
					foreach (var e in hostEvents) {
						if (e != null && e.Type == "log") Debug.Log("[LanHost] " + Json.GetString(e.Payload, "message", ""));
					}
				}
			}
			if (session != null) {
				// Drain in a bounded loop and stop if the session gets replaced while dispatching.
				LanClientSession s = session;
				drained.Clear();
				s.Drain(drained);
				for (int i = 0; i < drained.Count && session == s; i++) {
					NetMessage m = drained[i];
					if (m.Type == "__CLOSED") { OnClosed(); break; }
					Dispatch(m);
				}
				if (session != null && session.IsConnected && Time.unscaledTime - lastPingAt > 3f && FullSession) {
					lastPingAt = Time.unscaledTime;
					if (Phase != "connecting") Send(NetProtocol.Ping, Json.Obj("t", NetClock.NowMs()));
				}
			}
		}

		private void OnClosed() {
			if (session == null) return;
			bool abnormal = Phase != "idle";
			if (host != null) {
				// Host's own loopback dropped: tear down the listener too.
				try { host.Stop(); } catch (Exception) { }
				host = null;
				Role = "idle";
				Phase = "closed";
				StatusLine = "Máy chủ đã dừng.";
			}
			else if (Role == "client") {
				Role = "idle";
				Phase = "closed";
				if (!ServerShutdownSeen) StatusLine = "Mất kết nối với chủ phòng.";
			}
			if (abnormal) OnChanged?.Invoke();
		}

		private void Dispatch(NetMessage m) {
			Dictionary<string, object> p = m.Payload ?? new Dictionary<string, object>();
			try {
				switch (m.Type) {
					case NetProtocol.JoinAccepted: {
						pendingJoin = false;
						SelfId = Json.GetString(p, "playerId", "");
						Token = Json.GetString(p, "token", "");
						ServerShutdownSeen = false;
						ApplyConfig(p);
						Dictionary<string, object> lobby = Json.AsDict(p.ContainsKey("lobby") ? p["lobby"] : null);
						if (lobby != null) ApplyLobby(lobby);
						else {
							ApplyLobbyPlayers(Json.AsList(p["players"]));
							Phase = Json.GetString(p, "phase", "lobby");
						}
						StatusLine = "";
						PhantomAudio.PlayAux("mp_connect", 0.8f);
					} break;
					case NetProtocol.JoinRejected: {
						pendingJoin = false;
						LastErrorCode = Json.GetString(p, "reason", "rejected");
						LastError = Json.GetString(p, "message", "Bị từ chối vào phòng (" + LastErrorCode + ").");
						Phase = "error";
						PhantomAudio.PlayAux("ui_error", 0.8f);
					} break;
					case NetProtocol.LobbyState: {
						ApplyConfig(p);
						ApplyLobby(p);
					} break;
					case NetProtocol.PlayerJoined: {
						string pid = Json.GetString(p, "playerId", "");
						string pname = Json.GetString(p, "name", "Người chơi");
						if (!string.IsNullOrEmpty(pid) && pid != SelfId) PhantomAudio.PlayAux("mp_notify", 0.7f);
						StatusLine = pname + (Json.GetBool(p, "reconnected", false) ? " đã kết nối lại" : " đã vào phòng");
					} break;
					case NetProtocol.PlayerLeft: {
						string pid = Json.GetString(p, "playerId", "");
						string pname = Json.GetString(p, "name", "Người chơi");
						if (Json.GetBool(p, "temporary", false)) {
							LanPlayer lp = GetPlayer(pid);
							if (lp != null) lp.Connected = false;
						} else {
							players.Remove(pid);
						}
						PhantomAudio.PlayAux("mp_disconnect", 0.6f);
						StatusLine = pname + (Json.GetBool(p, "temporary", false) ? " mất kết nối (còn thời gian kết nối lại)" : " đã rời phòng");
					} break;
					case NetProtocol.WeaponChanged: {
						string wid = Json.GetString(p, "weaponId", "");
						LanPlayer self = Self;
						if (self != null) { self.WeaponId = wid; self.Mag = Json.GetInt(p, "mag", self.Mag); self.Reserve = Json.GetInt(p, "reserve", self.Reserve); }
					} break;
					case NetProtocol.MatchStart: {
						Phase = "playing";
						Mode = Json.GetString(p, "mode", Mode);
						KillLimit = Json.GetInt(p, "killLimit", KillLimit);
						TimeLimitSec = Json.GetFloat(p, "timeLimit", TimeLimitSec);
						RespawnSec = Json.GetFloat(p, "respawnSec", RespawnSec);
						FriendlyFire = Json.GetBool(p, "friendlyFire", FriendlyFire);
						CoverCheck = Json.GetBool(p, "coverCheck", CoverCheck);
						MatchEndsIn = Math.Max(0f, Json.GetFloat(p, "timeLimit", TimeLimitSec));
						WinnerId = ""; WinnerTeam = -1; EndReason = ""; ServerShutdownSeen = false;
						CaptureLimit = Json.GetInt(p, "ctfCaptureLimit", 3);
						InfectionZeroId = Json.GetString(p, "infectionZeroId", "");
						ApplyCtfScores(p.ContainsKey("ctfScores") ? p["ctfScores"] : null);
						if (p.ContainsKey("flags")) ApplyFlags(Json.AsList(p["flags"]));
						// AMMO_UPDATE is sent just before MATCH_START; carry the fresh local magazine across the player-list rebuild.
						LanPlayer prevSelf = Self;
						int keepMag = prevSelf != null ? prevSelf.Mag : 0, keepReserve = prevSelf != null ? prevSelf.Reserve : 0;
						players.Clear();
						ApplySnapshotPlayers(Json.AsList(p["players"]), false);
						if (p.ContainsKey("ammoBoxes")) ApplyAmmoBoxes(Json.AsList(p["ammoBoxes"]));
						LanPlayer newSelf = Self;
						if (newSelf != null && prevSelf != null) { newSelf.Mag = keepMag; newSelf.Reserve = keepReserve; }
						LastElimSummary = "";
						PhantomAudio.PlayAux("match_start", 0.9f);
					} break;
					case NetProtocol.PlayerSnapshot: {
						MatchEndsIn = Json.GetFloat(p, "endsIn", MatchEndsIn);
						MatchDuration = Json.GetFloat(p, "matchTime", MatchDuration);
						ApplySnapshotPlayers(Json.AsList(p["players"]), true);
						if (p.ContainsKey("ammoBoxes")) ApplyAmmoBoxes(Json.AsList(p["ammoBoxes"]));
						if (p.ContainsKey("ctfScores")) ApplyCtfScores(p["ctfScores"]);
						if (p.ContainsKey("flags")) ApplyFlags(Json.AsList(p["flags"]));
					} break;
					case NetProtocol.FlagEvent: {
						string kind = Json.GetString(p, "kind", "");
						int team = Json.GetInt(p, "team", 0);
						Vector3 fpos;
						if (team >= 0 && team < 2 && TryVec3(p.ContainsKey("pos") ? p["pos"] : null, out fpos)) {
							Flags[team].Pos = fpos;
							Flags[team].CarrierId = "";
							Flags[team].AtHome = kind == "returned" || kind == "captured";
						}
						if (kind == "picked" && team >= 0 && team < 2) {
							Flags[team].CarrierId = Json.GetString(p, "playerId", "");
							Flags[team].AtHome = false;
							string who = Json.GetString(p, "playerName", "");
							LastPickupToast = (team == (Self != null ? Self.Team : 0) ? "CỜ PHE TA ĐÃ BỊ LẤY!" : "ĐÃ LẤY CỜ ĐỊCH: " + who);
							LastPickupToastAt = Time.unscaledTime;
							PhantomAudio.PlayAux("ammo_pickup", 0.8f);
						}
						else if (kind == "captured") {
							int st = Json.GetInt(p, "scorerTeam", 0);
							int sc = Json.GetInt(p, "score", 0);
							if (st >= 0 && st < 2) CtfScores[st] = sc;
							string who = Json.GetString(p, "playerName", "");
							LastPickupToast = (st == (Self != null ? Self.Team : 0) ? "PHE TA GHI ĐIỂM!" : "PHE ĐỊCH GHI ĐIỂM!") + "  " + sc + "/" + CaptureLimit;
							LastPickupToastAt = Time.unscaledTime;
							PhantomAudio.PlayAux(st == (Self != null ? Self.Team : 0) ? "victory" : "ui_error", 0.65f);
						}
						else if (kind == "returned") {
							LastPickupToast = "CỜ ĐÃ TRỞ VỀ CĂN CỨ";
							LastPickupToastAt = Time.unscaledTime;
						}
					} break;
					case NetProtocol.AmmoBoxSpawn: {
						string bid = Json.GetString(p, "id", "");
						string bkind = Json.GetString(p, "kind", "ammo");
						Vector3 bpos;
						if (bid.Length > 0 && TryVec3(p.ContainsKey("pos") ? p["pos"] : null, out bpos)) {
							AmmoBoxes[bid] = bpos;
							AmmoBoxKinds[bid] = bkind;
						}
					} break;
					case NetProtocol.AmmoBoxCollected: {
						string bid = Json.GetString(p, "id", "");
						string bkind = Json.GetString(p, "kind", "ammo");
						int added = Json.GetInt(p, "added", 0);
						if (bid.Length > 0) { AmmoBoxes.Remove(bid); AmmoBoxKinds.Remove(bid); }
						if (Json.GetString(p, "playerId", "") == SelfId) {
							PhantomAudio.PlayAux("ammo_pickup", 0.9f);
							if (bkind == "uav") {
								UavEndTime = Time.unscaledTime + 5f;
								LastPickupToast = "ĐÃ KÍCH HOẠT UAV QUÉT ĐỊCH (5s)";
							}
							else if (bkind == "shield") LastPickupToast = "ĐÃ NHẶT KHIÊN +" + added;
							else if (bkind == "medkit") LastPickupToast = "ĐÃ HỒI MÁU +" + added;
							else if (bkind == "flash") LastPickupToast = "NHẶT ĐẠN CHOÁNG +" + added + " — DÙNG NÚT CHOÁNG";
							else LastPickupToast = "ĐÃ NHẶT ĐẠN +" + added;
							LastPickupToastAt = Time.unscaledTime;
						}
					} break;
					case NetProtocol.FlashBang: {
						Vector3 fp;
						if (TryVec3(p.ContainsKey("pos") ? p["pos"] : null, out fp)) {
							FlashBangPos = fp;
							FlashBangSeq++;
						}
					} break;
					case NetProtocol.ShotResult: OnNet?.Invoke(m.Type, m); return; // high-frequency: skip OnChanged
					case NetProtocol.HealthUpdate: {
						string pid = m.PlayerId;
						LanPlayer lp = !string.IsNullOrEmpty(pid) ? GetPlayer(pid) : null;
						if (lp != null) {
							lp.Health = Json.GetFloat(p, "health", lp.Health);
							lp.Armor = Json.GetFloat(p, "armor", lp.Armor);
							if (Json.GetBool(p, "killed", false)) lp.Alive = false;
						}
						PhantomAudio.PlayAux("player_hurt", 0.8f);
					} break;
					case NetProtocol.AmmoUpdate: {
						LanPlayer self = Self;
						if (self != null) { self.Mag = Json.GetInt(p, "mag", self.Mag); self.Reserve = Json.GetInt(p, "reserve", self.Reserve); }
					} break;
					case NetProtocol.ReloadConfirmed: break;
					case NetProtocol.PlayerEliminated: {
						string victim = Json.GetString(p, "victimId", "");
						string vname = Json.GetString(p, "victimName", "?");
						string kname = Json.GetString(p, "killerName", "?");
						LanPlayer v = GetPlayer(victim);
						if (v != null) { v.Alive = false; v.RespawnIn = Json.GetFloat(p, "respawnIn", RespawnSec); }
						LastElimSummary = kname + "  ⟶  " + vname + (Json.GetBool(p, "headshot", false) ? "  [BẮN ĐẦU]" : "");
						LastElimAt = Time.unscaledTime;
						if (Json.GetString(p, "killerId", "") == SelfId) PhantomAudio.PlayAux("kill_confirm", 0.85f);
						else if (victim == SelfId) PhantomAudio.PlayAux("player_down", 0.85f);
					} break;
					case NetProtocol.PlayerRespawned: {
						string pid = Json.GetString(p, "playerId", "");
						LanPlayer lp = GetPlayer(pid);
						if (lp != null) {
							lp.Alive = true; lp.Health = Json.GetFloat(p, "health", 100f); lp.Armor = Json.GetFloat(p, "armor", 50f);
							lp.RespawnIn = 0f;
							Vector3 pos; float yaw;
							if (TryVec3(p.ContainsKey("pos") ? p["pos"] : null, out pos)) lp.Pos = pos;
							if (p.ContainsKey("yaw")) lp.Yaw = Json.GetFloat(p, "yaw", lp.Yaw);
							if (pid == SelfId) PhantomAudio.PlayAux("respawn", 0.8f);
						}
					} break;
					case NetProtocol.MatchEnd: {
						Phase = "ended";
						EndReason = Json.GetString(p, "reason", "");
						WinnerId = Json.GetString(p, "winnerId", "");
						WinnerTeam = Json.GetInt(p, "winnerTeam", -1);
						MatchDuration = Json.GetFloat(p, "matchDuration", MatchDuration);
						MatchEndsIn = 0f;
						var ts = Json.AsList(p.ContainsKey("teamScores") ? p["teamScores"] : null);
						TeamScores = new List<int>();
						if (ts != null) foreach (var o in ts) TeamScores.Add((int)Json.GetDouble(Json.Obj("v", o), "v", 0));
						if (TeamScores.Count < 2) { TeamScores.Add(0); TeamScores.Add(0); }
						Standings = new List<LanPlayer>();
						var st = Json.AsList(p.ContainsKey("standings") ? p["standings"] : null);
						if (st != null) foreach (var o in st) { var sp = ReadSnapshotPlayer(Json.AsDict(o)); if (sp != null) Standings.Add(sp); }
						PhantomAudio.PlayAux(WinnerId == SelfId || (Mode == "tdm" && WinnerTeam >= 0 && Self != null && WinnerTeam == Self.Team) ? "victory" : "defeat", 0.9f);
					} break;
					case NetProtocol.Pong: {
						long t = (long)Json.GetDouble(p, "t", 0);
						if (t > 0) RttMs = Math.Max(0, NetClock.NowMs() - t);
					} break;
					case NetProtocol.Error: {
						LastErrorCode = Json.GetString(p, "code", "error");
						LastError = Json.GetString(p, "message", LastErrorCode);
						if (LastErrorCode == "room_not_found" || LastErrorCode == "room_full" || LastErrorCode == "match_in_progress") {
							Phase = "error";
							PhantomAudio.PlayAux("ui_error", 0.8f);
						}
					} break;
					case NetProtocol.ServerShutdown: {
						ServerShutdownSeen = true;
						StatusLine = "Host closed the room.";
						Phase = "closed";
						PhantomAudio.PlayAux("mp_disconnect", 0.8f);
					} break;
					case NetProtocol.HelloAck: break;
					case NetProtocol.Heartbeat: break;
				}
			}
			catch (Exception ex) {
				Debug.LogWarning("[Lan] Dispatch error for " + m.Type + ": " + ex);
			}
			OnChanged?.Invoke();
			OnNet?.Invoke(m.Type, m);
		}

		private void ApplyConfig(Dictionary<string, object> p) {
			Dictionary<string, object> c = p;
			if (p.ContainsKey("config")) { var nested = Json.AsDict(p["config"]); if (nested != null) c = nested; }
			RoomCode = Json.GetString(c, "roomCode", RoomCode);
			RoomName = Json.GetString(c, "roomName", RoomName);
			HostName = Json.GetString(c, "hostName", HostName);
			Mode = Json.GetString(c, "mode", Mode);
			KillLimit = Json.GetInt(c, "killLimit", KillLimit);
			TimeLimitSec = Json.GetFloat(c, "timeLimit", TimeLimitSec);
			MaxPlayers = Json.GetInt(c, "maxPlayers", MaxPlayers);
			BotCount = Json.GetInt(c, "botCount", BotCount);
			SnapshotHz = Json.GetInt(c, "snapshotHz", SnapshotHz);
			LowEnd = Json.GetBool(c, "lowEnd", LowEnd);
			DedicatedHost = Json.GetBool(c, "dedicatedHost", DedicatedHost);
			FriendlyFire = Json.GetBool(c, "friendlyFire", FriendlyFire);
			RespawnSec = Json.GetFloat(c, "respawnSec", RespawnSec);
			allowedWeapons.Clear();
			var aw = Json.AsList(c.ContainsKey("allowedWeapons") ? c["allowedWeapons"] : null);
			if (aw != null) foreach (var o in aw) { string id = o as string; if (id != null) allowedWeapons.Add(id); }
		}

		private void ApplyLobby(Dictionary<string, object> lobby) {
			ApplyConfig(lobby);
			Phase = Json.GetString(lobby, "phase", Phase == "idle" ? "lobby" : Phase);
			ApplyLobbyPlayers(Json.AsList(lobby.ContainsKey("players") ? lobby["players"] : null));
		}

		private void ApplyLobbyPlayers(List<object> list) {
			if (list == null) return;
			var seen = new List<string>();
			foreach (var o in list) {
				var d = Json.AsDict(o);
				if (d == null) continue;
				string id = Json.GetString(d, "id", "");
				if (id.Length == 0) continue;
				LanPlayer lp = GetPlayer(id);
				if (lp == null) { lp = new LanPlayer { Id = id }; players[id] = lp; }
				lp.Name = Json.GetString(d, "name", lp.Name);
				lp.Slot = Json.GetInt(d, "slot", lp.Slot);
				lp.Team = Json.GetInt(d, "team", lp.Team);
				lp.WeaponId = Json.GetString(d, "weaponId", lp.WeaponId);
				lp.Ready = Json.GetBool(d, "ready", lp.Ready);
				lp.Connected = Json.GetBool(d, "connected", true);
				lp.IsBot = Json.GetBool(d, "isBot", lp.IsBot);
				lp.IsHostClient = Json.GetBool(d, "isHostClient", lp.IsHostClient);
				if (d.ContainsKey("score")) lp.Score = Json.GetInt(d, "score", lp.Score);
				if (d.ContainsKey("kills")) lp.Kills = Json.GetInt(d, "kills", lp.Kills);
				if (d.ContainsKey("deaths")) lp.Deaths = Json.GetInt(d, "deaths", lp.Deaths);
				if (d.ContainsKey("health")) lp.Health = Json.GetFloat(d, "health", lp.Health);
				if (d.ContainsKey("armor")) lp.Armor = Json.GetFloat(d, "armor", lp.Armor);
				if (d.ContainsKey("alive")) lp.Alive = Json.GetBool(d, "alive", lp.Alive);
				if (d.ContainsKey("height")) lp.Height = Json.GetFloat(d, "height", lp.Height);
				Vector3 pos; if (TryVec3(d.ContainsKey("pos") ? d["pos"] : null, out pos)) lp.Pos = pos;
				lp.Yaw = Json.GetFloat(d, "yaw", lp.Yaw);
				lp.Pitch = Json.GetFloat(d, "pitch", lp.Pitch);
				if (d.ContainsKey("mag")) lp.Mag = Json.GetInt(d, "mag", lp.Mag);
				if (d.ContainsKey("reserve")) lp.Reserve = Json.GetInt(d, "reserve", lp.Reserve);
				seen.Add(id);
			}
			// Lobby state is authoritative: drop stale entries.
			var stale = new List<string>();
			foreach (var kv in players) if (!seen.Contains(kv.Key)) stale.Add(kv.Key);
			foreach (var id in stale) players.Remove(id);
		}

		private void ApplySnapshotPlayers(List<object> list, bool replace) {
			if (list == null) return;
			if (replace) {
				var seen = new List<string>();
				foreach (var o in list) {
					var sp = ReadSnapshotPlayer(Json.AsDict(o));
					if (sp == null) continue;
					Seen_Raw(sp);
					seen.Add(sp.Id);
				}
				var stale = new List<string>();
				foreach (var kv in players) if (!seen.Contains(kv.Key)) stale.Add(kv.Key);
				foreach (var id in stale) players.Remove(id);
			}
			else {
				foreach (var o in list) {
					var sp = ReadSnapshotPlayer(Json.AsDict(o));
					if (sp != null) Seen_Raw(sp);
				}
			}
		}

		private void Seen_Raw(LanPlayer sp) {
			LanPlayer lp = GetPlayer(sp.Id);
			if (lp == null) { lp = sp; players[sp.Id] = lp; return; }
			lp.Name = sp.Name; lp.Slot = sp.Slot; lp.Team = sp.Team; lp.WeaponId = sp.WeaponId;
			lp.Alive = sp.Alive; lp.Height = sp.Height; lp.Pos = sp.Pos; lp.Yaw = sp.Yaw; lp.Pitch = sp.Pitch;
			lp.Health = sp.Health; lp.Armor = sp.Armor; lp.Score = sp.Score; lp.Kills = sp.Kills; lp.Deaths = sp.Deaths;
			lp.RespawnIn = sp.RespawnIn; lp.Reloading = sp.Reloading; lp.Connected = true;
			lp.IsBot = sp.IsBot; lp.IsHostClient = sp.IsHostClient;
		}

		private static LanPlayer ReadSnapshotPlayer(Dictionary<string, object> d) {
			if (d == null) return null;
			var sp = new LanPlayer {
				Id = Json.GetString(d, "id", Json.GetString(d, "playerId", "")), Name = Json.GetString(d, "name", "Player"),
				Slot = Json.GetInt(d, "slot", 0), Team = Json.GetInt(d, "team", 0),
				WeaponId = Json.GetString(d, "weaponId", WeaponCatalog.DefaultId),
				Alive = Json.GetBool(d, "alive", true),
				Height = Json.GetFloat(d, "height", Hitboxes.DefaultPlayerHeight),
				Yaw = Json.GetFloat(d, "yaw", 0f), Pitch = Json.GetFloat(d, "pitch", 0f),
				Health = Json.GetFloat(d, "hp", Json.GetFloat(d, "health", 100f)),
				Armor = Json.GetFloat(d, "armor", 0f),
				Score = Json.GetInt(d, "score", 0), Kills = Json.GetInt(d, "kills", 0), Deaths = Json.GetInt(d, "deaths", 0),
				RespawnIn = Json.GetFloat(d, "respawnIn", 0f), Reloading = Json.GetBool(d, "reloading", false),
				Connected = Json.GetBool(d, "connected", true),
				Mag = Json.GetInt(d, "mag", 0), Reserve = Json.GetInt(d, "reserve", 0),
				Ready = Json.GetBool(d, "ready", false), IsHostClient = Json.GetBool(d, "isHostClient", false),
				IsBot = Json.GetBool(d, "isBot", false)
			};
			if (sp.Id.Length == 0) return null;
			Vector3 pos; if (TryVec3(d.ContainsKey("pos") ? d["pos"] : null, out pos)) sp.Pos = pos;
			return sp;
		}

		private void ApplyCtfScores(object o) {
			var list = Json.AsList(o);
			if (list == null) return;
			for (int i = 0; i < 2 && i < list.Count; i++) CtfScores[i] = (int)Json.GetDouble(Json.Obj("v", list[i]), "v", 0);
		}

		private void ApplyFlags(List<object> list) {
			if (list == null) return;
			foreach (var o in list) {
				var d = Json.AsDict(o);
				if (d == null) continue;
				int team = Json.GetInt(d, "team", -1);
				if (team < 0 || team > 1) continue;
				Vector3 p;
				if (TryVec3(d.ContainsKey("pos") ? d["pos"] : null, out p)) Flags[team].Pos = p;
				Flags[team].CarrierId = Json.GetString(d, "carrierId", "");
				Flags[team].AtHome = Json.GetBool(d, "atHome", Flags[team].AtHome);
			}
		}

		private void ApplyAmmoBoxes(List<object> list) {
			if (list == null) return;
			AmmoBoxes.Clear();
			AmmoBoxKinds.Clear();
			foreach (var o in list) {
				var d = Json.AsDict(o);
				if (d == null) continue;
				string id = Json.GetString(d, "id", "");
				string kind = Json.GetString(d, "kind", "ammo");
				Vector3 pos;
				if (id.Length > 0 && TryVec3(d.ContainsKey("pos") ? d["pos"] : null, out pos)) {
					AmmoBoxes[id] = pos;
					AmmoBoxKinds[id] = kind;
				}
			}
		}

		private static List<object> Arr3(Vector3 v) {
			return new List<object> { Math.Round(v.x, 3), Math.Round(v.y, 3), Math.Round(v.z, 3) };
		}

		private static bool TryVec3(object o, out Vector3 v) {
			v = Vector3.zero;
			var list = Json.AsList(o);
			if (list == null || list.Count < 3) return false;
			double x = Json.GetDouble(Json.Obj("v", list[0]), "v", double.NaN);
			double y = Json.GetDouble(Json.Obj("v", list[1]), "v", double.NaN);
			double z = Json.GetDouble(Json.Obj("v", list[2]), "v", double.NaN);
			if (double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z) || double.IsInfinity(x) || double.IsInfinity(y) || double.IsInfinity(z)) return false;
			v = new Vector3((float)x, (float)y, (float)z);
			return true;
		}
	}
}
