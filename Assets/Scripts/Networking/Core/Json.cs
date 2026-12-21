using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShootAR.Net
{
	/// <summary>
	/// Small dependency-free JSON reader/writer used by the LAN protocol so the
	/// authoritative server and its tests run outside Unity as well.
	/// </summary>
	public static class Json
	{
		public const int MaxDepth = 32;

		public static object Parse(string json) {
			if (json == null) throw new FormatException("JSON is null");
			int i = 0;
			object value = ParseValue(json, ref i, 0);
			SkipWs(json, ref i);
			if (i != json.Length) throw new FormatException("Trailing characters in JSON");
			return value;
		}

		public static bool TryParse(string json, out object value) {
			try {
				value = Parse(json);
				return true;
			}
			catch (Exception) {
				value = null;
				return false;
			}
		}

		public static string Serialize(object value) {
			var sb = new StringBuilder(256);
			WriteValue(sb, value, 0);
			return sb.ToString();
		}

		// ---- typed helpers ---------------------------------------------------

		public static Dictionary<string, object> AsDict(object o) {
			return o as Dictionary<string, object>;
		}

		public static List<object> AsList(object o) {
			return o as List<object>;
		}

		public static string GetString(Dictionary<string, object> d, string key, string fallback = "") {
			if (d == null) return fallback;
			object v;
			if (!d.TryGetValue(key, out v) || v == null) return fallback;
			if (v is string) return (string)v;
			return Convert.ToString(v, CultureInfo.InvariantCulture);
		}

		public static double GetDouble(Dictionary<string, object> d, string key, double fallback = 0.0) {
			if (d == null) return fallback;
			object v;
			if (!d.TryGetValue(key, out v) || v == null) return fallback;
			if (v is double) return (double)v;
			if (v is bool) return ((bool)v) ? 1.0 : 0.0;
			double r;
			if (v is string && double.TryParse((string)v, NumberStyles.Float, CultureInfo.InvariantCulture, out r))
				return r;
			try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
			catch (Exception) { return fallback; }
		}

		public static float GetFloat(Dictionary<string, object> d, string key, float fallback = 0f) {
			double r = GetDouble(d, key, fallback);
			if (double.IsNaN(r) || double.IsInfinity(r)) return fallback;
			return (float)r;
		}

		public static int GetInt(Dictionary<string, object> d, string key, int fallback = 0) {
			return (int)Math.Round(GetDouble(d, key, fallback));
		}

		public static long GetLong(Dictionary<string, object> d, string key, long fallback = 0L) {
			return (long)Math.Round(GetDouble(d, key, fallback));
		}

		public static bool GetBool(Dictionary<string, object> d, string key, bool fallback = false) {
			if (d == null) return fallback;
			object v;
			if (!d.TryGetValue(key, out v) || v == null) return fallback;
			if (v is bool) return (bool)v;
			if (v is double) return (double)v != 0.0;
			if (v is string) {
				string s = ((string)v).Trim().ToLowerInvariant();
				if (s == "true" || s == "1") return true;
				if (s == "false" || s == "0") return false;
			}
			return fallback;
		}

		public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key) {
			if (d == null) return null;
			object v;
			if (!d.TryGetValue(key, out v)) return null;
			return v as Dictionary<string, object>;
		}

		public static List<object> GetList(Dictionary<string, object> d, string key) {
			if (d == null) return null;
			object v;
			if (!d.TryGetValue(key, out v)) return null;
			return v as List<object>;
		}

		public static Dictionary<string, object> Obj(params object[] kv) {
			var d = new Dictionary<string, object>();
			for (int i = 0; i + 1 < kv.Length; i += 2)
				d[(string)kv[i]] = kv[i + 1];
			return d;
		}

		// ---- writer ----------------------------------------------------------

		private static void WriteValue(StringBuilder sb, object v, int depth) {
			if (depth > MaxDepth) throw new FormatException("JSON nesting too deep");
			if (v == null) { sb.Append("null"); return; }
			if (v is string) { WriteString(sb, (string)v); return; }
			if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
			if (v is int || v is long || v is short || v is byte || v is sbyte || v is uint || v is ulong || v is ushort) {
				sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
				return;
			}
			if (v is float || v is double) {
				double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
				if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
				sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
				return;
			}
			var dict = v as Dictionary<string, object>;
			if (dict != null) {
				sb.Append('{');
				bool first = true;
				foreach (var kv in dict) {
					if (!first) sb.Append(',');
					first = false;
					WriteString(sb, kv.Key);
					sb.Append(':');
					WriteValue(sb, kv.Value, depth + 1);
				}
				sb.Append('}');
				return;
			}
			var list = v as System.Collections.IEnumerable;
			if (list != null) {
				sb.Append('[');
				bool first = true;
				foreach (var item in list) {
					if (!first) sb.Append(',');
					first = false;
					WriteValue(sb, item, depth + 1);
				}
				sb.Append(']');
				return;
			}
			WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
		}

		private static void WriteString(StringBuilder sb, string s) {
			sb.Append('"');
			foreach (char c in s) {
				switch (c) {
					case '"': sb.Append("\\\""); break;
					case '\\': sb.Append("\\\\"); break;
					case '\b': sb.Append("\\b"); break;
					case '\f': sb.Append("\\f"); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					default:
						if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
						else sb.Append(c);
						break;
				}
			}
			sb.Append('"');
		}

		// ---- parser ----------------------------------------------------------

		private static void SkipWs(string s, ref int i) {
			while (i < s.Length) {
				char c = s[i];
				if (c == ' ' || c == '\t' || c == '\n' || c == '\r') i++;
				else break;
			}
		}

		private static object ParseValue(string s, ref int i, int depth) {
			if (depth > MaxDepth) throw new FormatException("JSON nesting too deep");
			SkipWs(s, ref i);
			if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
			char c = s[i];
			switch (c) {
				case '{': return ParseObject(s, ref i, depth + 1);
				case '[': return ParseArray(s, ref i, depth + 1);
				case '"': return ParseString(s, ref i);
				case 't':
					Expect(s, ref i, "true"); return true;
				case 'f':
					Expect(s, ref i, "false"); return false;
				case 'n':
					Expect(s, ref i, "null"); return null;
				default:
					if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);
					throw new FormatException("Unexpected JSON character '" + c + "'");
			}
		}

		private static void Expect(string s, ref int i, string token) {
			if (i + token.Length > s.Length || string.CompareOrdinal(s, i, token, 0, token.Length) != 0)
				throw new FormatException("Unexpected token");
			i += token.Length;
		}

		private static Dictionary<string, object> ParseObject(string s, ref int i, int depth) {
			var d = new Dictionary<string, object>();
			i++; // {
			SkipWs(s, ref i);
			if (i < s.Length && s[i] == '}') { i++; return d; }
			while (true) {
				SkipWs(s, ref i);
				if (i >= s.Length || s[i] != '"') throw new FormatException("Expected object key");
				string key = ParseString(s, ref i);
				SkipWs(s, ref i);
				if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':'");
				i++;
				object val = ParseValue(s, ref i, depth);
				d[key] = val;
				SkipWs(s, ref i);
				if (i >= s.Length) throw new FormatException("Unterminated object");
				char c = s[i++];
				if (c == ',') continue;
				if (c == '}') return d;
				throw new FormatException("Expected ',' or '}'");
			}
		}

		private static List<object> ParseArray(string s, ref int i, int depth) {
			var list = new List<object>();
			i++; // [
			SkipWs(s, ref i);
			if (i < s.Length && s[i] == ']') { i++; return list; }
			while (true) {
				list.Add(ParseValue(s, ref i, depth));
				SkipWs(s, ref i);
				if (i >= s.Length) throw new FormatException("Unterminated array");
				char c = s[i++];
				if (c == ',') continue;
				if (c == ']') return list;
				throw new FormatException("Expected ',' or ']'");
			}
		}

		private static string ParseString(string s, ref int i) {
			var sb = new StringBuilder();
			i++; // opening quote
			while (i < s.Length) {
				char c = s[i++];
				if (c == '"') return sb.ToString();
				if (c == '\\') {
					if (i >= s.Length) throw new FormatException("Unterminated escape");
					char e = s[i++];
					switch (e) {
						case '"': sb.Append('"'); break;
						case '\\': sb.Append('\\'); break;
						case '/': sb.Append('/'); break;
						case 'b': sb.Append('\b'); break;
						case 'f': sb.Append('\f'); break;
						case 'n': sb.Append('\n'); break;
						case 'r': sb.Append('\r'); break;
						case 't': sb.Append('\t'); break;
						case 'u':
							if (i + 4 > s.Length) throw new FormatException("Bad unicode escape");
							int code;
							if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
								throw new FormatException("Bad unicode escape");
							sb.Append((char)code);
							i += 4;
							break;
						default: throw new FormatException("Bad escape");
					}
				}
				else if (c < 0x20) {
					throw new FormatException("Control character in string");
				}
				else sb.Append(c);
			}
			throw new FormatException("Unterminated string");
		}

		private static object ParseNumber(string s, ref int i) {
			int start = i;
			if (i < s.Length && s[i] == '-') i++;
			while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
			if (i < s.Length && s[i] == '.') {
				i++;
				while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
			}
			if (i < s.Length && (s[i] == 'e' || s[i] == 'E')) {
				i++;
				if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
				while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
			}
			string token = s.Substring(start, i - start);
			double d;
			if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
				throw new FormatException("Bad number");
			return d;
		}
	}
}
