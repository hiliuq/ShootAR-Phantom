using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Headless Android APK entry point used by the build command:
///   Unity -batchmode -nographics -quit -projectPath &lt;project&gt; -buildTarget Android
///         -executeMethod AutoBuild.BuildAPK -logFile build.log
/// Output: Builds/Android/ShootAR-Phantom-Android.apk (+ sha256 / build-info).
/// </summary>
public static class AutoBuild
{
	private static readonly string[] ScenePaths = {
		"Assets/Scenes/MainMenu.unity",
		"Assets/Scenes/Game.unity",
		"Assets/Scenes/Multiplayer.unity"
	};

	public static void BuildAPK() {
		int exitCode = 0;
		try {
			BuildInternal();
		}
		catch (Exception ex) {
			Debug.LogError("[AutoBuild] BUILD FAILED: " + ex);
			exitCode = 1;
		}
		// -quit would exit 0 regardless of failure, so fail explicitly when needed.
		if (exitCode != 0) EditorApplication.Exit(exitCode);
	}

	private static string Env(string name) {
		string v = Environment.GetEnvironmentVariable(name);
		return v == null ? "" : v.Trim();
	}

	private static string ProjectRoot {
		get { return Path.GetFullPath(Path.Combine(Application.dataPath, "..")); }
	}

	private static void BuildInternal() {
		string outDir = Path.Combine(ProjectRoot, Path.Combine("Builds", "Android"));
		Directory.CreateDirectory(outDir);
		string apkPath = Path.Combine(outDir, "ShootAR-Phantom-Android.apk");
		string infoPath = Path.Combine(outDir, "build-info.txt");
		string shaPath = apkPath + ".sha256";

		Debug.Log("[AutoBuild] Unity " + Application.unityVersion + " | target Android | project " + ProjectRoot);

		// ---- Version ----
		string version = Env("VERSION");
		if (version.Length == 0) version = "0.6.0.0";
		string[] parts = version.Split('.');
		if (parts.Length == 3) version += ".0";
		PlayerSettings.bundleVersion = version;
		int code = 60;
		string codeRaw = Env("ANDROID_VERSION_CODE");
		int parsed;
		if (codeRaw.Length > 0 && int.TryParse(codeRaw, out parsed) && parsed > 0) code = parsed;
		PlayerSettings.Android.bundleVersionCode = code;
		Debug.Log("[AutoBuild] Version " + version + " (versionCode " + code + ")");

		// ---- Scenes ----
		var scenes = new List<EditorBuildSettingsScene>();
		foreach (string sp in ScenePaths) {
			string full = Path.Combine(ProjectRoot, sp.Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(full)) throw new Exception("Required scene missing: " + sp);
			scenes.Add(new EditorBuildSettingsScene(sp, true));
		}
		EditorBuildSettings.scenes = scenes.ToArray();
		Debug.Log("[AutoBuild] Scenes: " + string.Join(", ", ScenePaths));

		// ---- Scripting backend (default Mono2x; set SCRIPTING_BACKEND=IL2CPP for ARM64) ----
#if UNITY_2021_2_OR_NEWER
		bool useIl2cpp = Env("SCRIPTING_BACKEND") == "IL2CPP";
		PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android,
			useIl2cpp ? ScriptingImplementation.IL2CPP : ScriptingImplementation.Mono2x);
#else
		PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.Mono2x);
#endif
		Debug.Log("[AutoBuild] Scripting backend: " + PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android));

		// Ship both 32-bit (armeabi-v7a) and 64-bit (arm64-v8a) native libraries in one universal APK.
#if UNITY_2021_2_OR_NEWER
		PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARMv7 | AndroidArchitecture.ARM64;
#endif
		Debug.Log("[AutoBuild] Architectures: " + PlayerSettings.Android.targetArchitectures.ToString());

		// Android 7.0+ (API 24). Cast keeps this compiling on older enum definitions.
		PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)24;
#if UNITY_2023_1_OR_NEWER
		PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)35;
#else
		PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)28;
#endif

		// ---- Signing: release keystore from env if present, else Unity debug keystore ----
		string ksName = Env("ANDROID_KEYSTORE_NAME");
		string ksPath = Env("ANDROID_KEYSTORE_PATH");
		if (ksPath.Length > 0 && !Path.IsPathRooted(ksPath)) ksPath = Path.Combine(ProjectRoot, ksPath);
		if (ksPath.Length == 0 && ksName.Length > 0) ksPath = Path.Combine(ProjectRoot, ksName);
		string ksPass = Env("ANDROID_KEYSTORE_PASS");
		string alias = Env("ANDROID_KEYALIAS_NAME");
		string aliasPass = Env("ANDROID_KEYALIAS_PASS");
		string signingMode = "debug-fallback";
		if (ksPath.Length > 0 && File.Exists(ksPath) && ksPass.Length > 0 && alias.Length > 0) {
			PlayerSettings.Android.useCustomKeystore = true;
			PlayerSettings.Android.keystoreName = ksPath;
			PlayerSettings.Android.keystorePass = ksPass;
			PlayerSettings.Android.keyaliasName = alias;
			PlayerSettings.Android.keyaliasPass = aliasPass;
			signingMode = "release-keystore";
		}
		else {
			PlayerSettings.Android.useCustomKeystore = false;
			PlayerSettings.Android.keystoreName = "";
			PlayerSettings.Android.keystorePass = "";
			PlayerSettings.Android.keyaliasName = "";
			PlayerSettings.Android.keyaliasPass = "";
		}
		Debug.Log("[AutoBuild] Signing: " + signingMode);

		if (File.Exists(apkPath)) File.Delete(apkPath);
		var opts = new BuildPlayerOptions {
			scenes = ScenePaths,
			locationPathName = apkPath,
			target = BuildTarget.Android,
			options = BuildOptions.None
		};
		Debug.Log("[AutoBuild] Building APK to " + apkPath);
		BuildReport report = BuildPipeline.BuildPlayer(opts);
		BuildSummary sum = report.summary;
		Debug.Log("[AutoBuild] Build result: " + sum.result + " | errors " + sum.totalErrors + " | warnings " + sum.totalWarnings + " | time " + sum.totalTime);
		if (sum.result != BuildResult.Succeeded) throw new Exception("BuildPipeline reported " + sum.result + " (" + sum.totalErrors + " errors)");
		if (!File.Exists(apkPath) || new FileInfo(apkPath).Length == 0) throw new Exception("APK not produced at " + apkPath);

		string sha;
		using (var sha256 = SHA256.Create())
		using (FileStream fs = File.OpenRead(apkPath)) {
			byte[] hash = sha256.ComputeHash(fs);
			var sb = new StringBuilder(hash.Length * 2);
			for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
			sha = sb.ToString();
		}
		File.WriteAllText(shaPath, sha + "  ShootAR-Phantom-Android.apk\n");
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
		File.WriteAllText(infoPath, info.ToString());
		Debug.Log("[AutoBuild] BUILD OK -> " + apkPath + " (" + size + " bytes) sha256=" + sha);
	}
}
