using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ShootAR.Net
{
	/// <summary>RFC 6455 framing helpers (text frames only, with ping/pong/close control frames).</summary>
	public static class WsProtocol
	{
		public const string MagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
		public const int MaxInboundPayload = 32768;
		public const int OpContinuation = 0x0;
		public const int OpText = 0x1;
		public const int OpBinary = 0x2;
		public const int OpClose = 0x8;
		public const int OpPing = 0x9;
		public const int OpPong = 0xA;

		public static string AcceptKey(string secWebSocketKey) {
			return NetRandom.Sha1Base64(secWebSocketKey.Trim() + MagicGuid);
		}

		public static string NewKey() { return Convert.ToBase64String(NetRandom.Bytes(16)); }

		public static byte[] EncodeFrame(int opcode, byte[] payload, bool mask) {
			if (payload == null) payload = new byte[0];
			int len = payload.Length;
			int headerLen = 2 + (len < 126 ? 0 : (len < 65536 ? 2 : 8)) + (mask ? 4 : 0);
			var frame = new byte[headerLen + len];
			frame[0] = (byte)(0x80 | (opcode & 0x0F));
			int pos = 2;
			if (len < 126) {
				frame[1] = (byte)((mask ? 0x80 : 0) | len);
			}
			else if (len < 65536) {
				frame[1] = (byte)((mask ? 0x80 : 0) | 126);
				frame[2] = (byte)(len >> 8);
				frame[3] = (byte)(len & 0xFF);
				pos = 4;
			}
			else {
				frame[1] = (byte)((mask ? 0x80 : 0) | 127);
				long l = len;
				for (int i = 0; i < 8; i++) frame[2 + i] = (byte)(l >> (56 - 8 * i));
				pos = 10;
			}
			if (mask) {
				byte[] key = NetRandom.Bytes(4);
				frame[pos] = key[0]; frame[pos + 1] = key[1]; frame[pos + 2] = key[2]; frame[pos + 3] = key[3];
				pos += 4;
				for (int i = 0; i < len; i++) frame[pos + i] = (byte)(payload[i] ^ key[i & 3]);
			}
			else {
				Buffer.BlockCopy(payload, 0, frame, pos, len);
			}
			return frame;
		}

		private static bool ReadExact(Stream s, byte[] buffer, int offset, int count) {
			int read = 0;
			while (read < count) {
				int n;
				try { n = s.Read(buffer, offset + read, count - read); }
				catch (Exception) { return false; }
				if (n <= 0) return false;
				read += n;
			}
			return true;
		}

		/// <summary>Read one WebSocket frame. Returns false on EOF, IO error or protocol violation.</summary>
		public static bool TryReadFrame(Stream s, out int opcode, out bool fin, out byte[] payload) {
			opcode = 0; fin = false; payload = null;
			var head = new byte[2];
			if (!ReadExact(s, head, 0, 2)) return false;
			fin = (head[0] & 0x80) != 0;
			opcode = head[0] & 0x0F;
			bool masked = (head[1] & 0x80) != 0;
			long len = head[1] & 0x7F;
			if (len == 126) {
				var ext = new byte[2];
				if (!ReadExact(s, ext, 0, 2)) return false;
				len = ((long)ext[0] << 8) | ext[1];
			}
			else if (len == 127) {
				var ext = new byte[8];
				if (!ReadExact(s, ext, 0, 8)) return false;
				len = 0;
				for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
				if (len < 0) return false;
			}
			bool control = (opcode & 0x08) != 0;
			if (len > MaxInboundPayload) return false;
			if (control && (len > 125 || !fin)) return false;
			byte[] maskKey = null;
			if (masked) {
				maskKey = new byte[4];
				if (!ReadExact(s, maskKey, 0, 4)) return false;
			}
			byte[] data = new byte[(int)len];
			if (len > 0 && !ReadExact(s, data, 0, (int)len)) return false;
			if (masked) {
				for (int i = 0; i < data.Length; i++) data[i] ^= maskKey[i & 3];
			}
			payload = data;
			return true;
		}

		/// <summary>Read HTTP headers until CRLFCRLF (bounded). Returns the raw header text or null.</summary>
		public static string ReadHttpHeaders(Stream s, int maxBytes) {
			var ms = new MemoryStream();
			var one = new byte[1];
			while (ms.Length < maxBytes) {
				int n;
				try { n = s.Read(one, 0, 1); }
				catch (Exception) { return null; }
				if (n <= 0) return null;
				ms.WriteByte(one[0]);
				int l = (int)ms.Length;
				if (l >= 4) {
					byte[] b = ms.GetBuffer();
					if (b[l - 4] == '\r' && b[l - 3] == '\n' && b[l - 2] == '\r' && b[l - 1] == '\n')
						return Encoding.UTF8.GetString(b, 0, l);
				}
			}
			return null;
		}

		public static string HeaderValue(string headers, string name) {
			if (headers == null) return null;
			string[] lines = headers.Split(new string[] { "\r\n" }, StringSplitOptions.None);
			for (int i = 1; i < lines.Length; i++) {
				int c = lines[i].IndexOf(':');
				if (c <= 0) continue;
				if (string.Equals(lines[i].Substring(0, c).Trim(), name, StringComparison.OrdinalIgnoreCase))
					return lines[i].Substring(c + 1).Trim();
			}
			return null;
		}
	}

	/// <summary>One accepted WebSocket connection on the server side.</summary>
	internal sealed class WsServerConnection
	{
		public readonly int Id;
		private readonly TcpClient client;
		private readonly NetworkStream stream;
		private readonly WebSocketServer owner;
		private readonly Queue<byte[]> sendQueue = new Queue<byte[]>();
		private readonly object sendLock = new object();
		private readonly object writeGate = new object();
		private Thread readerThread;
		private Thread writerThread;
		private volatile bool closing;
		private int closedRaised;

		public WsServerConnection(int id, TcpClient client, WebSocketServer owner) {
			Id = id; this.client = client; this.owner = owner;
			client.NoDelay = true;
			stream = client.GetStream();
			stream.WriteTimeout = 5000;
		}

		public void Start() {
			readerThread = new Thread(ReadLoop); readerThread.IsBackground = true; readerThread.Name = "ws-srv-read-" + Id;
			writerThread = new Thread(WriteLoop); writerThread.IsBackground = true; writerThread.Name = "ws-srv-write-" + Id;
			writerThread.Start();
			readerThread.Start();
		}

		public void EnqueueText(string text) {
			if (closing) return;
			byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
			EnqueueFrame(WsProtocol.EncodeFrame(WsProtocol.OpText, payload, false));
		}

		private void EnqueueFrame(byte[] frame) {
			lock (sendLock) {
				if (closing) return;
				sendQueue.Enqueue(frame);
				Monitor.PulseAll(sendLock);
			}
		}

		public void Close() {
			if (closing) return;
			closing = true;
			lock (sendLock) { Monitor.PulseAll(sendLock); }
			try { client.Close(); } catch (Exception) { }
		}

		private void WriteLoop() {
			try {
				while (true) {
					byte[] frame = null;
					lock (sendLock) {
						while (sendQueue.Count == 0 && !closing) Monitor.Wait(sendLock, 250);
						if (sendQueue.Count > 0) frame = sendQueue.Dequeue();
						else if (closing) break;
					}
					if (frame == null) continue;
					lock (writeGate) { stream.Write(frame, 0, frame.Length); stream.Flush(); }
				}
			}
			catch (Exception) { }
			Close();
		}

		private void RaiseClosedOnce() {
			if (Interlocked.Exchange(ref closedRaised, 1) == 0) owner.RaiseClosed(Id, this);
		}

		private void ReadLoop() {
			try {
				string headers = WsProtocol.ReadHttpHeaders(stream, 8192);
				if (headers == null) return;
				string key = WsProtocol.HeaderValue(headers, "Sec-WebSocket-Key");
				bool isGet = headers.StartsWith("GET ", StringComparison.Ordinal);
				if (!isGet || string.IsNullOrEmpty(key)) {
					byte[] bad = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
					try { stream.Write(bad, 0, bad.Length); } catch (Exception) { }
					return;
				}
				string accept = WsProtocol.AcceptKey(key);
				string response = "HTTP/1.1 101 Switching Protocols\r\n" +
					"Upgrade: websocket\r\nConnection: Upgrade\r\n" +
					"Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
				byte[] resp = Encoding.ASCII.GetBytes(response);
				stream.Write(resp, 0, resp.Length);
				stream.Flush();

				owner.RaiseConnected(Id);

				var fragments = new MemoryStream();
				bool fragmenting = false;

				while (!closing) {
					int opcode; bool fin; byte[] payload;
					if (!WsProtocol.TryReadFrame(stream, out opcode, out fin, out payload)) break;

					if (opcode == WsProtocol.OpPing) {
						EnqueueFrame(WsProtocol.EncodeFrame(WsProtocol.OpPong, payload, false));
						continue;
					}
					if (opcode == WsProtocol.OpPong) continue;
					if (opcode == WsProtocol.OpClose) {
						EnqueueFrame(WsProtocol.EncodeFrame(WsProtocol.OpClose, new byte[0], false));
						break;
					}
					if (opcode == WsProtocol.OpText) {
						if (!fin) {
							fragments.SetLength(0);
							fragments.Write(payload, 0, payload.Length);
							fragmenting = true;
						}
						else owner.RaiseMessage(Id, Encoding.UTF8.GetString(payload));
					}
					else if (opcode == WsProtocol.OpContinuation) {
						if (!fragmenting) break;
						if (fragments.Length + payload.Length > WsProtocol.MaxInboundPayload) break;
						fragments.Write(payload, 0, payload.Length);
						if (fin) {
							fragmenting = false;
							owner.RaiseMessage(Id, Encoding.UTF8.GetString(fragments.ToArray()));
							fragments.SetLength(0);
						}
					}
					// binary frames are not part of the protocol: ignore them.
				}
			}
			catch (Exception) { }
			finally {
				Close();
				RaiseClosedOnce();
			}
		}
	}

	/// <summary>Minimal multi-client WebSocket server built on TcpListener.</summary>
	public sealed class WebSocketServer
	{
		private TcpListener listener;
		private Thread acceptThread;
		private volatile bool running;
		private readonly Dictionary<int, WsServerConnection> conns = new Dictionary<int, WsServerConnection>();
		private readonly object connLock = new object();
		private int nextId = 1;

		public Action<int> OnConnect;
		public Action<int, string> OnMessage;
		public Action<int> OnDisconnect;
		public int Port { get; private set; }

		/// <summary>Bind to the first free port in [preferred, preferred + attempts).</summary>
		public bool Start(int preferredPort, int attempts, out string error) {
			error = null;
			for (int i = 0; i < attempts; i++) {
				int port = preferredPort + i;
				TcpListener candidate = null;
				try {
					candidate = new TcpListener(IPAddress.Any, port);
					candidate.Start();
				}
				catch (Exception ex) {
					error = ex.Message;
					try { if (candidate != null) candidate.Stop(); } catch (Exception) { }
					continue;
				}
				listener = candidate;
				Port = ((IPEndPoint)listener.LocalEndpoint).Port;
				running = true;
				acceptThread = new Thread(AcceptLoop);
				acceptThread.IsBackground = true;
				acceptThread.Name = "ws-accept";
				acceptThread.Start();
				return true;
			}
			return false;
		}

		public int ConnectionCount { get { lock (connLock) { return conns.Count; } } }

		private void AcceptLoop() {
			while (running) {
				TcpClient client;
				try { client = listener.AcceptTcpClient(); }
				catch (Exception) { break; }
				WsServerConnection conn;
				lock (connLock) {
					int id = nextId++;
					conn = new WsServerConnection(id, client, this);
					conns[id] = conn;
				}
				conn.Start();
			}
		}

		internal void RaiseConnected(int id) { var h = OnConnect; if (h != null) h(id); }
		internal void RaiseMessage(int id, string text) { var h = OnMessage; if (h != null) h(id, text); }
		internal void RaiseClosed(int id, WsServerConnection conn) {
			lock (connLock) {
				WsServerConnection cur;
				if (conns.TryGetValue(id, out cur) && cur == conn) conns.Remove(id);
			}
			var h = OnDisconnect; if (h != null) h(id);
		}

		public void Send(int connId, string text) {
			WsServerConnection c;
			lock (connLock) { if (!conns.TryGetValue(connId, out c)) return; }
			c.EnqueueText(text);
		}

		public void Broadcast(string text) {
			List<WsServerConnection> list = new List<WsServerConnection>();
			lock (connLock) { foreach (var kv in conns) list.Add(kv.Value); }
			for (int i = 0; i < list.Count; i++) list[i].EnqueueText(text);
		}

		public void CloseConnection(int connId) {
			WsServerConnection c;
			lock (connLock) { if (!conns.TryGetValue(connId, out c)) return; }
			c.Close();
		}

		public void Stop() {
			running = false;
			try { if (listener != null) listener.Stop(); } catch (Exception) { }
			List<WsServerConnection> list = new List<WsServerConnection>();
			lock (connLock) { foreach (var kv in conns) list.Add(kv.Value); conns.Clear(); }
			for (int i = 0; i < list.Count; i++) list[i].Close();
			try { if (acceptThread != null && acceptThread.IsAlive) acceptThread.Join(600); } catch (Exception) { }
			OnConnect = null; OnMessage = null; OnDisconnect = null;
		}
	}

	/// <summary>WebSocket client used by joining phones and by the host's loopback player.</summary>
	public sealed class WebSocketClient
	{
		private TcpClient client;
		private NetworkStream stream;
		private Thread readerThread;
		private Thread writerThread;
		private readonly Queue<byte[]> sendQueue = new Queue<byte[]>();
		private readonly object sendLock = new object();
		private readonly object writeGate = new object();
		private volatile bool running;
		private volatile bool closing;
		private int closedRaised;

		public Action<string> OnMessage;
		public Action OnClosed;
		public bool IsConnected { get { return running && !closing; } }

		public bool Connect(string host, int port, int timeoutMs, out string error) {
			error = null;
			try {
				client = new TcpClient();
				IAsyncResult ar = client.BeginConnect(host, port, null, null);
				if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) {
					error = "Connection timed out";
					SafeCloseSocket();
					return false;
				}
				try { client.EndConnect(ar); }
				catch (Exception ex) { error = "Connection refused: " + ex.Message; SafeCloseSocket(); return false; }
				client.NoDelay = true;
				stream = client.GetStream();
				stream.ReadTimeout = timeoutMs;
				stream.WriteTimeout = timeoutMs;

				string key = WsProtocol.NewKey();
				string request = "GET / HTTP/1.1\r\n" +
					"Host: " + host + ":" + port + "\r\n" +
					"Upgrade: websocket\r\nConnection: Upgrade\r\n" +
					"Sec-WebSocket-Key: " + key + "\r\n" +
					"Sec-WebSocket-Version: 13\r\n\r\n";
				byte[] req = Encoding.ASCII.GetBytes(request);
				stream.Write(req, 0, req.Length);
				stream.Flush();

				string headers = WsProtocol.ReadHttpHeaders(stream, 8192);
				if (headers == null) { error = "No handshake response"; SafeCloseSocket(); return false; }
				if (!headers.StartsWith("HTTP/1.1 101", StringComparison.Ordinal)) {
					int eol = headers.IndexOf("\r\n", StringComparison.Ordinal);
					error = "Handshake rejected: " + (eol > 0 ? headers.Substring(0, eol) : "bad response");
					SafeCloseSocket();
					return false;
				}
				string accept = WsProtocol.HeaderValue(headers, "Sec-WebSocket-Accept");
				if (accept != WsProtocol.AcceptKey(key)) { error = "Invalid Sec-WebSocket-Accept"; SafeCloseSocket(); return false; }

				stream.ReadTimeout = Timeout.Infinite;
				stream.WriteTimeout = 5000;
				running = true; closing = false;
				writerThread = new Thread(WriteLoop); writerThread.IsBackground = true; writerThread.Name = "ws-cli-write";
				readerThread = new Thread(ReadLoop); readerThread.IsBackground = true; readerThread.Name = "ws-cli-read";
				writerThread.Start();
				readerThread.Start();
				return true;
			}
			catch (Exception ex) {
				error = ex.Message;
				SafeCloseSocket();
				return false;
			}
		}

		public void Send(string text) {
			if (!running || closing) return;
			byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
			EnqueueFrame(WsProtocol.EncodeFrame(WsProtocol.OpText, payload, true));
		}

		private void EnqueueFrame(byte[] frame) {
			lock (sendLock) {
				if (closing) return;
				sendQueue.Enqueue(frame);
				Monitor.PulseAll(sendLock);
			}
		}

		private void SafeCloseSocket() {
			try { if (client != null) client.Close(); } catch (Exception) { }
		}

		public void Close() {
			if (closing) return;
			closing = true;
			running = false;
			lock (sendLock) { Monitor.PulseAll(sendLock); }
			SafeCloseSocket();
			RaiseClosedOnce();
		}

		private void RaiseClosedOnce() {
			if (Interlocked.Exchange(ref closedRaised, 1) == 0) {
				var h = OnClosed; if (h != null) h();
			}
		}

		private void WriteLoop() {
			try {
				while (true) {
					byte[] frame = null;
					lock (sendLock) {
						while (sendQueue.Count == 0 && !closing) Monitor.Wait(sendLock, 250);
						if (sendQueue.Count > 0) frame = sendQueue.Dequeue();
						else if (closing) break;
					}
					if (frame == null) continue;
					lock (writeGate) { stream.Write(frame, 0, frame.Length); stream.Flush(); }
				}
			}
			catch (Exception) { }
			closing = true; running = false;
			SafeCloseSocket();
		}

		private void ReadLoop() {
			try {
				var fragments = new MemoryStream();
				bool fragmenting = false;
				while (!closing) {
					int opcode; bool fin; byte[] payload;
					if (!WsProtocol.TryReadFrame(stream, out opcode, out fin, out payload)) break;
					if (opcode == WsProtocol.OpPing) {
						EnqueueFrame(WsProtocol.EncodeFrame(WsProtocol.OpPong, payload, true));
						continue;
					}
					if (opcode == WsProtocol.OpPong) continue;
					if (opcode == WsProtocol.OpClose) break;
					if (opcode == WsProtocol.OpText) {
						if (!fin) { fragments.SetLength(0); fragments.Write(payload, 0, payload.Length); fragmenting = true; }
						else { var h = OnMessage; if (h != null) h(Encoding.UTF8.GetString(payload)); }
					}
					else if (opcode == WsProtocol.OpContinuation) {
						if (!fragmenting) break;
						if (fragments.Length + payload.Length > WsProtocol.MaxInboundPayload) break;
						fragments.Write(payload, 0, payload.Length);
						if (fin) {
							fragmenting = false;
							var h = OnMessage; if (h != null) h(Encoding.UTF8.GetString(fragments.ToArray()));
							fragments.SetLength(0);
						}
					}
				}
			}
			catch (Exception) { }
			closing = true; running = false;
			SafeCloseSocket();
			RaiseClosedOnce();
		}
	}
}
