using System;
using KSP.UI.Screens;
using MoarPlumes.Burst;
using UnityEngine;

namespace MoarPlumes
{
    /// <summary>
    /// Entry-point addon initialized at <see cref="KSPAddon.Startup.MainMenu"/> (once),
    /// strictly after KSPBurst compiles <c>lib_burst_generated.dll</c> and after KOE registers
    /// its Waterfall hooks.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class MoarPlumesAddon : MonoBehaviour
    {
        public static MoarPlumesAddon Instance { get; private set; }

        private MoarPlumesSettings _settings;
        private MoarPlumesStats _stats;
        private PlumeBatchManager _manager;
        private MoarPlumesWindow _window;
        private ApplicationLauncherButton _toolbarButton;
        private Texture2D _toolbarIcon;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            try
            {
                _settings = MoarPlumesSettings.Load();
                _stats = new MoarPlumesStats();

                // Compile KSPBurst LLVM-12 AVX2 function pointers after KSPBurst finishes bootstrap
                PlumeBurstKernels.ForceReinitialize();

                if (!WaterfallFieldAccess.Initialize())
                {
                    Debug.LogError("[MoarPlumes] Aborting patch installation because WaterfallFieldAccess failed.");
                    return;
                }

                _manager = gameObject.AddComponent<PlumeBatchManager>();
                _manager.Initialize(_settings, _stats);

                _window = new MoarPlumesWindow(_settings, _stats, _manager);
                _window.SyncTimingGate();

                if (!WaterfallPatches.Install(_manager, _stats))
                    return;

                GameEvents.onGameSceneLoadRequested.Add(OnSceneLoadRequested);
                GameEvents.onVesselDestroy.Add(OnVesselLifecycleChanged);
                GameEvents.onVesselWasModified.Add(OnVesselLifecycleChanged);
                GameEvents.onStageSeparation.Add(OnEventReportTriggered);
                GameEvents.onPartDie.Add(OnPartDie);
                GameEvents.onGUIApplicationLauncherReady.Add(RegisterToolbarButton);
                GameEvents.onGUIApplicationLauncherDestroyed.Add(UnregisterToolbarButton);

                Debug.Log($"[MoarPlumes] Ready v0.1.0 | BurstAVX2={PlumeBurstKernels.IsBurstActive} | Enabled={_settings.Enabled} | TrueSleep={_settings.TrueSleep} | QueueCache={_settings.QueueCache} | DistanceLOD={_settings.DistanceLod} | Hotkey=Alt+Shift+W");
            }
            catch (Exception ex)
            {
                Debug.LogError("[MoarPlumes] Initialization exception: " + ex);
            }
        }

        private void Update()
        {
            if (_window == null || !HighLogic.LoadedSceneIsFlight)
                return;

            // Alt + Shift + W toggles the diagnostics & A/B benchmark overlay
            if ((Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                && Input.GetKeyDown(KeyCode.W))
            {
                _window.Toggle();
            }
        }

        private void OnGUI()
        {
            _window?.OnGUI();
        }

        private void OnSceneLoadRequested(GameScenes scene)
        {
            _manager?.ClearAllForSceneChange();
            if (_stats != null)
                _stats.MeasureTimings = false;
        }

        private void OnVesselLifecycleChanged(Vessel vessel)
        {
            _manager?.ForceRecompile();
        }

        private void OnEventReportTriggered(EventReport report)
        {
            _manager?.ForceRecompile();
        }

        private void OnPartDie(Part part)
        {
            _manager?.ForceRecompile();
        }

        private void RegisterToolbarButton()
        {
            if (_toolbarButton != null || !ApplicationLauncher.Ready)
                return;

            _toolbarIcon = CreateToolbarIcon();
            _toolbarButton = ApplicationLauncher.Instance.AddModApplication(
                OnToolbarToggle,
                OnToolbarToggle,
                null, null, null, null,
                ApplicationLauncher.AppScenes.FLIGHT,
                _toolbarIcon);
        }

        private void UnregisterToolbarButton()
        {
            if (_toolbarButton != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(_toolbarButton);
                _toolbarButton = null;
            }
        }

        private void OnToolbarToggle()
        {
            _window?.Toggle();
        }

        private static Texture2D CreateToolbarIcon()
        {
            const int size = 38;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var bg = new Color32(22, 26, 33, 255);
            var border = new Color32(66, 82, 104, 255);
            var flameOuter = new Color32(255, 138, 42, 255);
            var flameCore = new Color32(140, 225, 255, 255);

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool isBorder = x == 0 || y == 0 || x == size - 1 || y == size - 1;
                    if (isBorder)
                    {
                        pixels[y * size + x] = border;
                        continue;
                    }

                    // Stylized inverted rocket plume silhouette (nozzle at top, mach diamond core)
                    float nx = (x - 18.5f) / 14f;
                    float ny = (y - 4f) / 28f; // 0 bottom, 1 top
                    float halfWidth = 0.16f + 0.58f * Mathf.Sin(Mathf.Clamp01(ny) * Mathf.PI * 0.85f);
                    float ax = Mathf.Abs(nx);

                    if (ny >= 0.04f && ny <= 0.92f && ax <= halfWidth)
                    {
                        float coreWidth = halfWidth * 0.45f;
                        pixels[y * size + x] = ax <= coreWidth && ny >= 0.22f ? flameCore : flameOuter;
                    }
                    else
                    {
                        pixels[y * size + x] = bg;
                    }
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private void OnDestroy()
        {
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
            GameEvents.onVesselDestroy.Remove(OnVesselLifecycleChanged);
            GameEvents.onVesselWasModified.Remove(OnVesselLifecycleChanged);
            GameEvents.onStageSeparation.Remove(OnEventReportTriggered);
            GameEvents.onPartDie.Remove(OnPartDie);
            GameEvents.onGUIApplicationLauncherReady.Remove(RegisterToolbarButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(UnregisterToolbarButton);

            UnregisterToolbarButton();
            WaterfallPatches.Uninstall();

            if (_settings != null)
                _settings.Save();

            if (_toolbarIcon != null)
            {
                Destroy(_toolbarIcon);
                _toolbarIcon = null;
            }

            if (Instance == this)
                Instance = null;
        }
    }
}
