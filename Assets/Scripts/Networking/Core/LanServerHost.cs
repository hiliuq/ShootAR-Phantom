using System;
using System.Collections.Generic;
using System.Threading;

namespace ShootAR.Net
{
	/// <summary>
	/// Background wrapper around <see cref="LanServerCore"/>: owns the WebSocket server,
	/// UDP beacon and a 20 Hz tick thread. All callbacks are marshalled to the caller
	/// through polling (DrainEvents), which is safe for Unity's main thread.
	/// </summary>
	public sealed class LanServerHost
	{
		private readonly ServerConfig config;
		private readonly LanServerCore core;
		private readonly QueueLite<ServerEvent> hostEvents = new QueueLite<ServerEvent>();
		private WebSocketServer ws;
		private UdpBeacon beacon;
		private Thread tickThread;
		private volatile bool running;
		private readonly object coreLock = new object();

		public LanServerHost(ServerConfig config) {
			this.config = config ?? new ServerConfig();
			if (string.IsNullOrEmpty(this.config.HostToken)) this.config.HostToken = NetRandom.Hex(16);
			this.config.Normalize();
			core = new LanServerCore(this.config, Emit, OnCoreEvent, (uint)(NetClock.NowMs() ^ 0x51A7u));
		}

		public ServerConfig Config { get { return config; } }
		public string HostToken { get { return config.HostToken; } }
		public int Port { get; private set; }
		public string RoomCode { get { return config.RoomCode; } }
		public bool IsRunning { get { return running; } }

		public bool Start(out string error) {
			error = null;
			ws = new WebSocketServer();
			ws.OnConnect = delegate(int id) { lock (coreLock) { core.OnConnect(id, NetClock.NowSeconds()); } };
			ws.OnMessage = delegate(int id, string raw) {
				lock (coreLock) {
					try { core.HandleRaw(id, raw, NetClock.NowSeconds()); }
					catch (Exception ex) { hostEvents.Enqueue(new ServerEvent { Type = "log", Payload = Json.Obj("message", "HandleRaw: " + ex.Message) }); }
				}
			};
			ws.OnDisconnect = delegate(int id) {
				lock (coreLock) {
					try { core.OnDisconnect(id, NetClock.NowSeconds()); }
					catch (Exception ex) { hostEvents.Enqueue(new ServerEvent { Type = "log", Payload = Json.Obj("message", "OnDisconnect: " + ex.Message) }); }
				}
			};
			if (!ws.Start(NetProtocol.DefaultTcpPort, 12, out error)) {
				hostEvents.Enqueue(new ServerEvent { Type = "log", Payload = Json.Obj("message", "Cannot bind TCP port: " + error) });
				return false;
			}
			Port = ws.Port;
			beacon = new UdpBeacon(BuildBeacon, 1000);
			string beaconErr;
			beacon.Start(out beaconErr);
			running = true;
			tickThread = new Thread(TickLoop);
			tickThread.IsBackground = true;
			tickThread.Name = "shootar-host-tick";
			tickThread.Start();
			return true;
		}

		private void Emit(Outbound o) {
			WebSocketServer server = ws;
			if (server == null) return;
			string json = o.Message.ToJson();
			if (o.ConnId <= 0) server.Broadcast(json);
			else server.Send(o.ConnId, json);
		}

		private void OnCoreEvent(ServerEvent ev) {
			if (ev.Type == "drop_connection") {
				try { if (ws != null) ws.CloseConnection(ev.ConnId); } catch (Exception) { }
			}
			hostEvents.Enqueue(ev);
		}

		private void TickLoop() {
			while (running) {
				try {
					lock (coreLock) { core.Tick(NetClock.NowSeconds()); }
				}
				catch (Exception ex) {
					hostEvents.Enqueue(new ServerEvent { Type = "log", Payload = Json.Obj("message", "Tick: " + ex.Message) });
				}
				Thread.Sleep(50);
			}
		}

		public bool DrainEvents(List<ServerEvent> into) {
			return hostEvents.Drain(into) > 0;
		}

		public Dictionary<string, object> GetLobbyState() {
			lock (coreLock) { return core.BuildLobby(NetClock.NowSeconds()); }
		}

		public string Phase { get { lock (coreLock) { return core.Phase; } } }

		private RoomBeacon BuildBeacon() {
			try {
				lock (coreLock) {
					return new RoomBeacon {
						RoomCode = config.RoomCode, RoomName = config.RoomName, HostName = config.HostName,
						Mode = config.Mode, Phase = core.Phase, Port = Port,
						Players = core.ConnectedCount, MaxPlayers = config.MaxPlayers,
						KillLimit = config.KillLimit, TimeLimitSec = config.TimeLimitSec,
						SnapshotHz = config.SnapshotHz, Dedicated = config.DedicatedHost
					};
				}
			}
			catch (Exception) { return null; }
		}

		public void Stop() {
			if (!running && ws == null) return;
			running = false;
			try { lock (coreLock) { core.Shutdown(NetClock.NowSeconds()); } } catch (Exception) { }
			// Let queued SERVER_SHUTDOWN frames flush briefly before sockets close.
			Thread.Sleep(120);
			try { if (beacon != null) beacon.Stop(); } catch (Exception) { }
			try { if (tickThread != null && tickThread.IsAlive) tickThread.Join(500); } catch (Exception) { }
			try { if (ws != null) ws.Stop(); } catch (Exception) { }
			ws = null;
			beacon = null;
			tickThread = null;
		}
	}

	/// <summary>
	/// Client-side session helper: WebSocket transport + envelope sequencing + automatic
	/// heartbeat. Messages are buffered in a queue polled by the caller (Unity main thread).
	/// </summary>
	public sealed class LanClientSession
	{
		private WebSocketClient ws;
		private readonly QueueLite<NetMessage> inbox = new QueueLite<NetMessage>();
		private readonly object sendGate = new object();
		private long seq;
		private volatile bool heartbeatRunning;
		private Thread heartbeatThread;
		private string hostToken = "";
		private volatile bool connected;

		public string PlayerId { get; set; }
		public bool IsConnected { get { return connected && ws != null && ws.IsConnected; } }
		public string LastTransportError;

		public bool Connect(string host, int port, int timeoutMs, string hostToken, out string error) {
			error = null;
			Close();
			inbox.Clear();
			this.hostToken = hostToken ?? "";
			PlayerId = "";
			lock (sendGate) { seq = 0; }
			ws = new WebSocketClient();
			ws.OnMessage = delegate(string raw) {
				string err;
				NetMessage m = NetMessage.Parse(raw, out err);
				if (m != null) inbox.Enqueue(m);
				else LastTransportError = err;
			};
			ws.OnClosed = delegate {
				connected = false;
				heartbeatRunning = false;
				var closed = new NetMessage("__CLOSED", PlayerId ?? "", 0, 0);
				inbox.Enqueue(closed);
			};
			if (!ws.Connect(host, port, timeoutMs, out error)) {
				ws = null;
				return false;
			}
			connected = true;
			heartbeatRunning = true;
			heartbeatThread = new Thread(HeartbeatLoop);
			heartbeatThread.IsBackground = true;
			heartbeatThread.Name = "shootar-client-heartbeat";
			heartbeatThread.Start();
			return true;
		}

		private void HeartbeatLoop() {
			int elapsed = 0;
			while (heartbeatRunning && connected) {
				Thread.Sleep(250);
				if (!heartbeatRunning || !connected) break;
				elapsed += 250;
				if (elapsed >= 2000) {
					elapsed = 0;
					try { Send(NetProtocol.Heartbeat, Json.Obj("t", NetClock.NowMs())); }
					catch (Exception) { }
				}
			}
		}

		/// <summary>Queue an envelope; thread-safe. Returns the sequence number used.</summary>
		public long Send(string type, Dictionary<string, object> payload) {
			String json;
			long usedSeq;
			lock (sendGate) {
				seq++;
				usedSeq = seq;
				var msg = new NetMessage(type, PlayerId ?? "", usedSeq, NetClock.NowMs());
				msg.Payload = payload ?? new Dictionary<string, object>();
				if (!string.IsNullOrEmpty(hostToken) && !msg.Payload.ContainsKey("hostToken"))
					msg.Payload["hostToken"] = hostToken;
				json = msg.ToJson();
			}
			WebSocketClient client = ws;
			if (client != null) client.Send(json);
			return usedSeq;
		}

		/// <summary>Move buffered server messages into `into`. A synthetic "__CLOSED" message signals disconnect.</summary>
		public int Drain(List<NetMessage> into) { return inbox.Drain(into); }

		public void Close() {
			heartbeatRunning = false;
			connected = false;
			WebSocketClient client = ws;
			ws = null;
			if (client != null) {
				try { client.OnMessage = null; client.OnClosed = null; client.Close(); } catch (Exception) { }
			}
		}
	}
}
