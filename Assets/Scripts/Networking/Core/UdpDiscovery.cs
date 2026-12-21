using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ShootAR.Net
{
	/// <summary>Data carried in a LAN discovery beacon.</summary>
	public sealed class RoomBeacon
	{
		public string RoomCode = "";
		public string RoomName = "";
		public string HostName = "";
		public string Mode = "ffa";
		public string Phase = "lobby";
		public int Port = NetProtocol.DefaultTcpPort;
		public int Players = 0;
		public int MaxPlayers = 8;
		public int KillLimit = 15;
		public float TimeLimitSec = 300f;
		public int SnapshotHz = 12;
		public bool Dedicated = false;
	}

	/// <summary>A room seen through UDP discovery or entered manually.</summary>
	public sealed class DiscoveredRoom
	{
		public RoomBeacon Info;
		public string Address;
		public long LastSeenMs;
		public string Key { get { return (Info.RoomCode ?? "") + "@" + Address + ":" + Info.Port; } }
		public DiscoveredRoom Clone() {
			var b = new RoomBeacon {
				RoomCode = Info.RoomCode, RoomName = Info.RoomName, HostName = Info.HostName, Mode = Info.Mode,
				Phase = Info.Phase, Port = Info.Port, Players = Info.Players, MaxPlayers = Info.MaxPlayers,
				KillLimit = Info.KillLimit, TimeLimitSec = Info.TimeLimitSec, SnapshotHz = Info.SnapshotHz,
				Dedicated = Info.Dedicated
			};
			return new DiscoveredRoom { Info = b, Address = Address, LastSeenMs = LastSeenMs };
		}
	}

	public static class DiscoveryProtocol
	{
		public static byte[] Encode(RoomBeacon b) {
			var d = Json.Obj(
				"magic", NetProtocol.BeaconMagic, "protocol", NetProtocol.Version,
				"roomCode", b.RoomCode, "roomName", b.RoomName, "hostName", b.HostName,
				"mode", b.Mode, "phase", b.Phase, "port", b.Port, "players", b.Players,
				"maxPlayers", b.MaxPlayers, "killLimit", b.KillLimit, "timeLimit", b.TimeLimitSec,
				"snapshotHz", b.SnapshotHz, "dedicated", b.Dedicated);
			return Encoding.UTF8.GetBytes(Json.Serialize(d));
		}

		public static bool TryDecode(byte[] data, int length, out RoomBeacon info) {
			info = null;
			if (data == null || length <= 0 || length > 2048) return false;
			string text;
			try { text = Encoding.UTF8.GetString(data, 0, length); }
			catch (Exception) { return false; }
			object parsed;
			if (!Json.TryParse(text, out parsed)) return false;
			var d = Json.AsDict(parsed);
			if (d == null) return false;
			if (Json.GetString(d, "magic", "") != NetProtocol.BeaconMagic) return false;
			if (Json.GetInt(d, "protocol", 0) != NetProtocol.Version) return false;
			info = new RoomBeacon {
				RoomCode = Json.GetString(d, "roomCode", ""),
				RoomName = Json.GetString(d, "roomName", "Room"),
				HostName = Json.GetString(d, "hostName", "Host"),
				Mode = Json.GetString(d, "mode", "ffa"),
				Phase = Json.GetString(d, "phase", "lobby"),
				Port = Json.GetInt(d, "port", NetProtocol.DefaultTcpPort),
				Players = Json.GetInt(d, "players", 0),
				MaxPlayers = Json.GetInt(d, "maxPlayers", 8),
				KillLimit = Json.GetInt(d, "killLimit", 15),
				TimeLimitSec = Json.GetFloat(d, "timeLimit", 300f),
				SnapshotHz = Json.GetInt(d, "snapshotHz", 12),
				Dedicated = Json.GetBool(d, "dedicated", false)
			};
			return info.Port > 0 && info.Port < 65536 && info.RoomCode.Length > 0;
		}
	}

	/// <summary>Broadcasts this device's room on the LAN every second.</summary>
	public sealed class UdpBeacon
	{
		private UdpClient udp;
		private Thread thread;
		private volatile bool running;
		private readonly Func<RoomBeacon> infoProvider;
		private readonly int intervalMs;

		public UdpBeacon(Func<RoomBeacon> infoProvider, int intervalMs) {
			this.infoProvider = infoProvider;
			this.intervalMs = Math.Max(250, intervalMs);
		}

		public bool Start(out string error) {
			error = null;
			try {
				udp = new UdpClient();
				udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				udp.EnableBroadcast = true;
				udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
			}
			catch (Exception ex) {
				error = ex.Message;
				return false;
			}
			running = true;
			thread = new Thread(Loop);
			thread.IsBackground = true;
			thread.Name = "udp-beacon";
			thread.Start();
			return true;
		}

		private void Loop() {
			var target = new IPEndPoint(IPAddress.Broadcast, NetProtocol.DiscoveryPort);
			var last = DateTime.UtcNow;
			while (running) {
				try {
					if ((DateTime.UtcNow - last).TotalMilliseconds >= intervalMs) {
						last = DateTime.UtcNow;
						RoomBeacon info = infoProvider != null ? infoProvider() : null;
						if (info != null) {
							byte[] data = DiscoveryProtocol.Encode(info);
							udp.Send(data, data.Length, target);
						}
					}
				}
				catch (Exception) { }
				Thread.Sleep(50);
			}
		}

		public void Stop() {
			running = false;
			try { if (udp != null) udp.Close(); } catch (Exception) { }
			try { if (thread != null && thread.IsAlive) thread.Join(400); } catch (Exception) { }
		}
	}

	/// <summary>Listens for room beacons; UI polls Snapshot() to refresh the room list.</summary>
	public sealed class LanDiscoveryListener
	{
		private UdpClient udp;
		private Thread thread;
		private volatile bool running;
		private readonly Dictionary<string, DiscoveredRoom> rooms = new Dictionary<string, DiscoveredRoom>();
		private readonly object gate = new object();
		public const long ExpireMs = 4500;

		public bool Start(out string error) {
			error = null;
			try {
				udp = new UdpClient();
				udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				udp.ExclusiveAddressUse = false;
				udp.Client.Bind(new IPEndPoint(IPAddress.Any, NetProtocol.DiscoveryPort));
				udp.EnableBroadcast = true;
			}
			catch (Exception ex) {
				error = ex.Message;
				try { if (udp != null) udp.Close(); } catch (Exception) { }
				udp = null;
				return false;
			}
			running = true;
			thread = new Thread(Loop);
			thread.IsBackground = true;
			thread.Name = "udp-discovery";
			thread.Start();
			return true;
		}

		private void Loop() {
			while (running) {
				try {
					var remote = new IPEndPoint(IPAddress.Any, 0);
					byte[] data = udp.Receive(ref remote);
					RoomBeacon info;
					if (!DiscoveryProtocol.TryDecode(data, data.Length, out info)) continue;
					string addr = remote.Address.ToString();
					var room = new DiscoveredRoom { Info = info, Address = addr, LastSeenMs = NetClock.NowMs() };
					lock (gate) {
						// Replace stale entries for the same room code from the same host if the port changed.
						var stale = new List<string>();
						foreach (var kv in rooms)
							if (kv.Value.Info.RoomCode == info.RoomCode && kv.Value.Address == addr && kv.Value.Info.Port != info.Port) stale.Add(kv.Key);
						for (int i = 0; i < stale.Count; i++) rooms.Remove(stale[i]);
						rooms[room.Key] = room;
					}
				}
				catch (Exception) {
					if (!running) break;
				}
			}
		}

		/// <summary>Fresh rooms sorted by room code.</summary>
		public List<DiscoveredRoom> Snapshot() {
			long now = NetClock.NowMs();
			var list = new List<DiscoveredRoom>();
			lock (gate) {
				var expired = new List<string>();
				foreach (var kv in rooms) {
					if (now - kv.Value.LastSeenMs > ExpireMs) expired.Add(kv.Key);
					else list.Add(kv.Value.Clone());
				}
				for (int i = 0; i < expired.Count; i++) rooms.Remove(expired[i]);
			}
			list.Sort(delegate(DiscoveredRoom a, DiscoveredRoom b) {
				int c = string.CompareOrdinal(a.Info.RoomCode, b.Info.RoomCode);
				return c != 0 ? c : string.CompareOrdinal(a.Address, b.Address);
			});
			return list;
		}

		public void Stop() {
			running = false;
			try { if (udp != null) udp.Close(); } catch (Exception) { }
			try { if (thread != null && thread.IsAlive) thread.Join(400); } catch (Exception) { }
			lock (gate) { rooms.Clear(); }
		}
	}
}
