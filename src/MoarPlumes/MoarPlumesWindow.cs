using System;
using MoarPlumes.Burst;
using UnityEngine;

namespace MoarPlumes
{
    /// <summary>
    /// Compact zero-idle-cost IMGUI diagnostics &amp; live A/B benchmark overlay (Alt+Shift+W).
    /// Zero Stopwatch syscalls and zero GUI work when hidden. Never locks CAMERACONTROLS.
    /// </summary>
    internal sealed class MoarPlumesWindow
    {
        private const int WindowId = 904821;

        private readonly MoarPlumesSettings _settings;
        private readonly MoarPlumesStats _stats;
        private readonly PlumeBatchManager _manager;

        private Rect _windowRect;
        private GUISkin _matteSkin;
        private Texture2D _texPopupBg;
        private Texture2D _texWellBg;
        private Texture2D _texSurface1;
        private Texture2D _texSurface2;
        private Texture2D _texAccentFill;
        private GUIStyle _headerStyle;
        private GUIStyle _monoStyle;
        private GUIStyle _badgeGreenStyle;
        private GUIStyle _badgeAmberStyle;
        private bool _stylesReady;

        public MoarPlumesWindow(MoarPlumesSettings settings, MoarPlumesStats stats, PlumeBatchManager manager)
        {
            _settings = settings;
            _stats = stats;
            _manager = manager;
            _windowRect = new Rect(settings.WindowX, settings.WindowY, 332f, 326f);
        }

        public void Toggle()
        {
            _settings.ShowWindow = !_settings.ShowWindow;
            _stats.MeasureTimings = _settings.ShowWindow;
            _settings.Save();
        }

        public void SyncTimingGate()
        {
            _stats.MeasureTimings = _settings.ShowWindow && HighLogic.LoadedSceneIsFlight;
        }

        public void OnGUI()
        {
            if (!_settings.ShowWindow || !HighLogic.LoadedSceneIsFlight)
                return;

            EnsureStyles();
            GUISkin prevSkin = GUI.skin;
            GUI.skin = _matteSkin;
            _windowRect = GUILayout.Window(
                WindowId,
                _windowRect,
                DrawWindow,
                "MoarPlumes v0.1 — Burst AVX2 Waterfall",
                _matteSkin.window,
                GUILayout.Width(332f));
            GUI.skin = prevSkin;

            float clampedX = Mathf.Clamp(_windowRect.x, 0f, Mathf.Max(0f, Screen.width - _windowRect.width));
            float clampedY = Mathf.Clamp(_windowRect.y, 0f, Mathf.Max(0f, Screen.height - 60f));
            _windowRect.x = clampedX;
            _windowRect.y = clampedY;

            if (Mathf.Abs(clampedX - _settings.WindowX) > 2f || Mathf.Abs(clampedY - _settings.WindowY) > 2f)
            {
                _settings.WindowX = clampedX;
                _settings.WindowY = clampedY;
            }
        }

        private void DrawWindow(int id)
        {
            bool burstOn = PlumeBurstKernels.IsBurstActive;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Backend:", GUILayout.Width(64f));
            GUILayout.Label(
                burstOn ? "KSPBurst LLVM-12 AVX2" : "Managed C# Fallback",
                burstOn ? _badgeGreenStyle : _badgeAmberStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", GUILayout.Width(22f)))
            {
                Toggle();
            }
            GUILayout.EndHorizontal();

            if (_stats.EditorBypassActive)
            {
                GUILayout.Label("Waterfall Editor open — Burst paused cleanly", _badgeAmberStyle);
            }

            GUILayout.Space(4f);

            // Master A/B switch
            bool prevEnabled = _settings.Enabled;
            GUILayout.BeginHorizontal();
            string masterLabel = _settings.Enabled
                ? "MODE: MOARPLUMES ON (Click for Stock A/B)"
                : "MODE: STOCK WATERFALL (Click for Burst)";
            if (GUILayout.Button(masterLabel, GUILayout.Height(24f)))
            {
                _settings.Enabled = !_settings.Enabled;
                _settings.Save();
            }
            GUILayout.EndHorizontal();

            if (prevEnabled != _settings.Enabled)
            {
                _manager.ForceRecompile();
            }

            GUILayout.Space(4f);
            GUILayout.Label("Optimization Pillars", _headerStyle);

            bool changed = false;
            changed |= DrawToggle("1. Burst AVX2 Batch Kernel", ref _settings.UseBurstBatch);
            changed |= DrawToggle("2. True Sleep (Zero Idle Orbit Cost)", ref _settings.TrueSleep);
            changed |= DrawToggle("3. Cached RenderQueue & Dirty Writes", ref _settings.QueueCache);
            changed |= DrawToggle("4. Adaptive Distance & Frustum LOD", ref _settings.DistanceLod);
            if (changed)
            {
                _settings.Save();
            }

            GUILayout.Space(4f);
            GUILayout.Label("Live Frame Breakdown", _headerStyle);
            GUILayout.Label(
                $"Modules  : {_stats.CompiledModules} compiled  ({_stats.ActiveModulesThisFrame} active | {_stats.SleepingModulesThisFrame} sleep | {_stats.LodSkippedModulesThisFrame} LOD)",
                _monoStyle);
            GUILayout.Label(
                $"Compiled : {_stats.TotalIntegratorsCompiled} integrators, {_stats.TotalCurvesCompiled} curves, {_stats.FallbackIntegratorsCount} fallback",
                _monoStyle);
            GUILayout.Label(
                $"Writes   : {_stats.DirtyWritesThisFrame}/{_stats.PotentialWritesThisFrame} ({_stats.SavedWritePercent:F1}% skipped)",
                _monoStyle);
            GUILayout.Label(
                $"Queues   : {_stats.QueueWritesThisFrame}/{_stats.QueueChecksThisFrame} ({_stats.SavedQueuePercent:F1}% skipped)",
                _monoStyle);

            GUILayout.Space(4f);
            GUILayout.Label("A/B Frame Timing (EMA µs/frame)", _headerStyle);
            string burstStr = _stats.BurstSampleCount > 0
                ? $"{_stats.BurstFrameUs:F1} µs  (kernel {_stats.BurstKernelOnlyUs:F1} µs)"
                : "n/a (enable MoarPlumes)";
            string stockStr = _stats.StockSampleCount > 0
                ? $"{_stats.StockFrameUs:F1} µs"
                : "n/a (click Stock A/B)";
            GUILayout.Label($"MoarPlumes : {burstStr}", _monoStyle);
            GUILayout.Label($"Stock WF   : {stockStr}", _monoStyle);

            if (_stats.BurstSampleCount > 0 && _stats.StockSampleCount > 0 && _stats.BurstFrameUs > 0.01)
            {
                double speedup = _stats.StockFrameUs / _stats.BurstFrameUs;
                GUILayout.Label($"Speedup    : {speedup:F2}x faster vs Stock", _badgeGreenStyle);
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset A/B", GUILayout.Height(21f)))
                _stats.ResetBenchmarks();
            if (GUILayout.Button("Recompile Arena", GUILayout.Height(21f)))
                _manager.ForceRecompile();
            GUILayout.EndHorizontal();

            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        private static bool DrawToggle(string label, ref bool value)
        {
            bool next = GUILayout.Toggle(value, " " + label);
            if (next != value)
            {
                value = next;
                return true;
            }
            return false;
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
                return;

            _stylesReady = true;
            _texPopupBg = MakeSolidTex(new Color(0.055f, 0.071f, 0.094f, 0.97f));
            _texWellBg = MakeSolidTex(new Color(0.020f, 0.027f, 0.039f, 1.00f));
            _texSurface1 = MakeSolidTex(new Color(0.075f, 0.094f, 0.133f, 1.00f));
            _texSurface2 = MakeSolidTex(new Color(0.110f, 0.141f, 0.196f, 1.00f));
            _texAccentFill = MakeSolidTex(new Color(0.088f, 0.215f, 0.295f, 1.00f));

            Color fg = new Color(0.957f, 0.969f, 0.980f, 1f);
            Color fg2 = new Color(0.780f, 0.820f, 0.875f, 1f);

            _matteSkin = UnityEngine.Object.Instantiate(GUI.skin);
            _matteSkin.hideFlags = HideFlags.HideAndDontSave;

            _matteSkin.window = new GUIStyle(GUI.skin.window) { border = new RectOffset(0, 0, 0, 0) };
            _matteSkin.window.normal.background = _texPopupBg;
            _matteSkin.window.onNormal.background = _texPopupBg;
            _matteSkin.window.normal.textColor = fg;
            _matteSkin.window.onNormal.textColor = fg;

            _matteSkin.box = new GUIStyle(GUI.skin.box) { border = new RectOffset(0, 0, 0, 0) };
            _matteSkin.box.normal.background = _texWellBg;
            _matteSkin.box.normal.textColor = fg2;

            _matteSkin.button = new GUIStyle(GUI.skin.button) { border = new RectOffset(0, 0, 0, 0) };
            _matteSkin.button.normal.background = _texSurface1;
            _matteSkin.button.hover.background = _texSurface2;
            _matteSkin.button.active.background = _texAccentFill;
            _matteSkin.button.onNormal.background = _texAccentFill;
            _matteSkin.button.onHover.background = _texAccentFill;
            _matteSkin.button.normal.textColor = fg2;
            _matteSkin.button.hover.textColor = fg;
            _matteSkin.button.active.textColor = fg;

            _matteSkin.label = new GUIStyle(GUI.skin.label);
            _matteSkin.label.normal.textColor = fg2;

            _headerStyle = new GUIStyle(_matteSkin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 12
            };
            _headerStyle.normal.textColor = fg;
            _monoStyle = new GUIStyle(_matteSkin.label)
            {
                fontSize = 11,
                wordWrap = false
            };
            _badgeGreenStyle = new GUIStyle(_matteSkin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _badgeGreenStyle.normal.textColor = new Color(0.133f, 0.773f, 0.369f);

            _badgeAmberStyle = new GUIStyle(_matteSkin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _badgeAmberStyle.normal.textColor = new Color(0.961f, 0.620f, 0.043f);
        }
    }
}
