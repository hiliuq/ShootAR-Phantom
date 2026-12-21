using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ShootAR.Phantom
{
	/// <summary>
	/// Boots the Phantom Edition at runtime. Lives on a DontDestroyOnLoad root together with
	/// the audio hub and LAN controller, wires the persistent audio listener / event system and
	/// builds the right screen layer for each scene without touching the original scene files:
	///   MainMenu    -> PhantomMainMenu (Home / LAN / Lobby / Codex / Settings / Credits)
	///   Game        -> PhantomSingle   (single-player HUD + WeaponController over legacy Player)
	///   Multiplayer -> PhantomArena    (LAN 3D arena + HUD + authoritative input)
	/// </summary>
	public class PhantomBootstrap : MonoBehaviour
	{
		private static PhantomBootstrap inst;

		private GameObject screenObject;   // PhantomMainMenu / PhantomSingle / PhantomArena host
		private AudioListener ownListener;
		private EventSystem ownEventSystem;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
		private static void Boot() {
			if (inst != null) return;
			var go = new GameObject("PhantomRoot");
			DontDestroyOnLoad(go);
			inst = go.AddComponent<PhantomBootstrap>();
			inst.ownListener = go.AddComponent<AudioListener>();
			inst.ownListener.enabled = true;

			// One persistent EventSystem that survives every scene change.
			var esGo = new GameObject("PhantomEventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
			DontDestroyOnLoad(esGo);
			inst.ownEventSystem = esGo.GetComponent<EventSystem>();

			RequestAndroidPermissions();
			PhantomAudio.Ensure();
			LanController.Ensure();
			SceneManager.sceneLoaded += inst.OnSceneLoaded;
			inst.BuildForScene(SceneManager.GetActiveScene());
		}

		/// <summary>Android 6+ needs the CAMERA runtime permission for the single-player pass-through.</summary>
		private static void RequestAndroidPermissions() {
#if UNITY_2018_3_OR_NEWER && UNITY_ANDROID && !UNITY_EDITOR
			try {
				if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission("android.permission.CAMERA"))
					UnityEngine.Android.Permission.RequestUserPermission("android.permission.CAMERA");
			} catch (System.Exception) { }
#elif UNITY_ANDROID && !UNITY_EDITOR
			try {
				if (!Application.HasUserAuthorization(UserAuthorization.WebCam))
					Application.RequestUserAuthorization(UserAuthorization.WebCam);
			} catch (System.Exception) { }
#endif
		}

		private void OnDestroy() {
			SceneManager.sceneLoaded -= OnSceneLoaded;
			if (inst == this) inst = null;
		}

		private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
			BuildForScene(scene);
		}

		private void BuildForScene(Scene scene) {
			// Drop the previous screen layer (canvases live under this DontDestroyOnLoad root).
			if (screenObject != null) {
				Destroy(screenObject);
				screenObject = null;
			}
			TurnOffForeignSystems();

			string n = scene.name ?? "";
			int idx = scene.buildIndex;
			if (n == "MainMenu" || (n.Length == 0 && idx == 0)) {
				var m = PhantomMainMenu.Create(transform);
				screenObject = m.gameObject;
			}
			else if (n == "Game" || (n.Length == 0 && idx == 1)) {
				string err;
				var s = PhantomSingle.Create(transform, out err);
				if (s != null) screenObject = s.gameObject;
				else Debug.LogError("[Phantom] Single-player setup failed: " + err);
			}
			else if (n == "Multiplayer" || (n.Length == 0 && idx == 2)) {
				var a = PhantomArena.Create(transform);
				screenObject = a.gameObject;
			}
		}

		/// <summary>
		/// Every scene ships its own AudioListener / EventSystem. Disable the foreign ones so the
		/// single persistent listener (us) and event system are the only active instances.
		/// </summary>
		private void TurnOffForeignSystems() {
			AudioListener[] listeners = FindObjectsOfType<AudioListener>();
			foreach (var l in listeners) {
				if (l == null) continue;
				if (l == ownListener) { l.enabled = true; continue; }
				l.enabled = false;
			}
			EventSystem[] systems = FindObjectsOfType<EventSystem>();
			foreach (var es in systems) {
				if (es == null || es == ownEventSystem) continue;
				es.gameObject.SetActive(false);
			}
			if (ownEventSystem != null) {
				ownEventSystem.gameObject.SetActive(true);
				EventSystem.current = ownEventSystem;
			}
		}
	}
}
