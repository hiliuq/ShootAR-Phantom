using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ShootAR.EditorTools
{
	/// <summary>
	/// Headless Android APK builder used by .github/workflows/android-apk.yml.
	/// Signing: if the game-ci action (or a local run) provides ANDROID_KEYSTORE_NAME /
	/// ANDROID_KEYSTORE_PASS / ANDROID_KEYALIAS_NAME / ANDROID_KEYALIAS_PASS and the
	/// keystore file exists in the project root, the APK is signed with that release key.
	/// Otherwise Unity falls back to the standard debug keystore so the build still succeeds.
	/// </summary>
	public static class BuildAndroid
	{
		private const string VersionFallback = "0.6.0.0";
		private static readonly string[] ScenePaths = {
			"Assets/Scenes/MainMenu.unity",
			"Assets/Scenes/Game.unity",
			"Assets/Scenes/Multiplayer.unity"
		};

		[MenuItem("ShootAR/Build Android APK (Phantom)")]
		public static void BuildMenu() {
			try {
				BuildInternal();
			}
			catch (Exception ex) {
				Debug.LogError("[BuildAndroid] " + ex);
				throw;
			}
		}

		/// <summary>Batch-mode entry point (-executeMethod ShootAR.EditorTools.BuildAndroid.BuildFromCommandLine).</summary>
		public static void BuildFromCommandLine() {
			try {
				BuildInternal();
				EditorApplication.Exit(0);
			}
			catch (Exception ex) {
				Debug.LogError("[BuildAndroid] BUILD FAILED: " + ex);
				EditorApplication.Exit(1);
			}
		}

		private static string Env(string name) {
			string v = Environment.GetEnvironmentVariable(name);
			return v == null ? "" : v.Trim();
		}

		private static string ProjectRoot {
			get { return Path.GetFullPath(Path.Combine(Application.dataPath, "..")); }
		}

		private static void BuildInternal() {
			string outDir = Path.Combine(ProjectRoot, "Builds", "Android");
			Directory.CreateDirectory(outDir);
			string apkPath = Path.Combine(outDir, "ShootAR-Phantom-Android.apk");
			string infoPath = Path.Combine(outDir, "build-info.txt");
			string versionPath = Path.Combine(outDir, "version.txt");
			string logPath = Path.Combine(outDir, "build-log.txt");
			string shaPath = apkPath + ".sha256";
			var log = new StringBuilder();
			Action<string> line = delegate(string s) {
				string entry = "[" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + "Z] " + s;
				log.AppendLine(entry);
				Debug.Log("[BuildAndroid] " + s);
			};

			try {
				line("ShootAR Phantom Edition build starting");
				line("Unity " + Application.unityVersion + " | target Android | project " + ProjectRoot);

				// ---- Version ----
				string version = Env("VERSION");
				if (version.Length == 0) version = VersionFallback;
				string[] parts = version.Split('.');
				if (parts.Length == 3) version += ".0";
				PlayerSettings.bundleVersion = version;
				int code = 60;
				string codeRaw = Env("ANDROID_VERSION_CODE");
				int parsed;
				if (codeRaw.Length > 0 && int.TryParse(codeRaw, out parsed) && parsed > 0) code = parsed;
				PlayerSettings.Android.bundleVersionCode = code;
				line("Version " + version + " (versionCode " + code + ")");

				// ---- Build scenes (always the full Phantom sequence, index 0/1/2) ----
				var scenes = new List<EditorBuildSettingsScene>();
				foreach (string sp in ScenePaths) {
					string full = Path.Combine(ProjectRoot, sp.Replace('/', Path.DirectorySeparatorChar));
					if (!File.Exists(full)) throw new Exception("Required scene missing: " + sp);
					scenes.Add(new EditorBuildSettingsScene(sp, true));
				}
				EditorBuildSettings.scenes = scenes.ToArray();
				line("Scenes: " + string.Join(", ", ScenePaths));

				// ---- Mono scripting backend (reliable sockets + threads, no NDK/IL2CPP dependency) ----
				PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.Mono2x);
				line("Scripting backend: Mono2x");

				// ---- Signing ----
				string ksName = Env("ANDROID_KEYSTORE_NAME");
				string ksPath = Env("ANDROID_KEYSTORE_PATH");
				if (ksPath.Length > 0 && !Path.IsPathRooted(ksPath)) ksPath = Path.Combine(ProjectRoot, ksPath);
				if (ksPath.Length == 0 && ksName.Length > 0) ksPath = Path.Combine(ProjectRoot, ksName);
				string ksPass = Env("ANDROID_KEYSTORE_PASS");
				string alias = Env("ANDROID_KEYALIAS_NAME");
				string aliasPass = Env("ANDROID_KEYALIAS_PASS");
				string signingMode = "debug-fallback (no keystore provided)";
				if (ksPath.Length > 0 && File.Exists(ksPath) && ksPass.Length > 0 && alias.Length > 0) {
					PlayerSettings.Android.keystoreName = ksPath;
					PlayerSettings.Android.keystorePass = ksPass;
					PlayerSettings.Android.keyaliasName = alias;
					PlayerSettings.Android.keyaliasPass = aliasPass;
					signingMode = "release-keystore";
					line("Signing: release keystore provided (alias " + alias + ")");
				}
				else {
					// Clear anything left in project settings so Unity uses its debug keystore.
					PlayerSettings.Android.keystoreName = "";
					PlayerSettings.Android.keystorePass = "";
					PlayerSettings.Android.keyaliasName = "";
					PlayerSettings.Android.keyaliasPass = "";
					signingMode = "debug-fallback";
					line("Signing: debug fallback (no usable keystore/password/alias in environment)");
				}

				// ---- Build ----
				PlayerSettings.Android.bundleVersionCode = code;
				if (File.Exists(apkPath)) File.Delete(apkPath);
				var opts = new BuildPlayerOptions {
					scenes = ScenePaths,
					locationPathName = apkPath,
					target = BuildTarget.Android,
					options = BuildOptions.None
				};
				line("Building APK to " + apkPath);
				BuildReport report = BuildPipeline.BuildPlayer(opts);
				BuildSummary sum = report.summary;
				line("Build result: " + sum.result + " | errors " + sum.totalErrors + " | warnings " + sum.totalWarnings + " | time " + sum.totalTime);
				if (sum.result != BuildResult.Succeeded) throw new Exception("BuildPipeline reported " + sum.result + " (" + sum.totalErrors + " errors)");
				if (!File.Exists(apkPath) || new FileInfo(apkPath).Length == 0) throw new Exception("APK not produced at " + apkPath);

				// ---- Hashes + info files ----
				string sha;
				using (var sha256 = SHA256.Create())
				using (FileStream fs = File.OpenRead(apkPath)) {
					byte[] hash = sha256.ComputeHash(fs);
					var sb = new StringBuilder(hash.Length * 2);
					for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
					sha = sb.ToString();
				}
				File.WriteAllText(shaPath, sha + "  ShootAR-Phantom-Android.apk\n");
				File.WriteAllText(versionPath, version + Environment.NewLine);
				long size = new FileInfo(apkPath).Length;
				var info = new StringBuilder();
				info.AppendLine("product=ShootAR Phantom");
				info.AppendLine("edition=Phantom Edition");
				info.AppendLine("version=" + version);
				info.AppendLine("androidVersionCode=" + code);
				info.AppendLine("applicationId=" + PlayerSettings.applicationIdentifier);
				info.AppendLine("unityVersion=" + Application.unityVersion);
				info.AppendLine("scriptingBackend=Mono2x");
				info.AppendLine("signing=" + signingMode);
				info.AppendLine("apk=ShootAR-Phantom-Android.apk");
				info.AppendLine("apkBytes=" + size);
				info.AppendLine("sha256=" + sha);
				info.AppendLine("scenes=" + string.Join(";", ScenePaths));
				info.AppendLine("builtUtc=" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"));
				info.AppendLine("commit=" + Env("GITHUB_SHA"));
				info.AppendLine("runId=" + Env("GITHUB_RUN_ID"));
				File.WriteAllText(infoPath, info.ToString());
				File.WriteAllText(logPath, log.ToString() + "APK OK: " + size + " bytes, sha256 " + sha + Environment.NewLine);
				Debug.Log("[BuildAndroid] BUILD OK -> " + apkPath + " (" + size + " bytes) sha256=" + sha);
			}
			catch (Exception ex) {
				line("BUILD FAILED: " + ex.Message);
				try { File.WriteAllText(logPath, log.ToString() + ex + Environment.NewLine); } catch (Exception) { }
				throw;
			}
		}
	}
}
