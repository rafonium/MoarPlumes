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
            _windowRect = GUILayout.Window(
                WindowId,
                _windowRect,
                DrawWindow,
                "MoarPlumes v0.1 — Burst AVX2 Waterfall",
                GUILayout.Width(332f));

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

        private void EnsureStyles()
        {
            if (_stylesReady)
                return;

            _stylesReady = true;
            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 12
            };
            _monoStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                wordWrap = false
            };
            _badgeGreenStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _badgeGreenStyle.normal.textColor = new Color(0.45f, 0.95f, 0.55f);

            _badgeAmberStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 11
            };
            _badgeAmberStyle.normal.textColor = new Color(1.0f, 0.78f, 0.30f);
        }
    }
}
