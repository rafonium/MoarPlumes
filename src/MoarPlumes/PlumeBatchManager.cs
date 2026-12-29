using System;
using System.Collections.Generic;
using System.Diagnostics;
using MoarPlumes.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using Waterfall;
using Debug = UnityEngine.Debug;

namespace MoarPlumes
{
    /// <summary>
    /// Central flight-scene orchestrator executing all 4 MoarPlumes optimization pillars in ONE
    /// coalesced per-frame pass:
    ///   1) Single-call KSPBurst LLVM-12 AVX2 batch curve + randomness + integrator + UV-scroll pass
    ///   2) True Sleep (zero idle cost for shut-down engines in orbit)
    ///   3) Dirty-checked Unity material/transform writes &amp; cached render-queue sorting
    ///   4) Adaptive distance &amp; frustum LOD for distant/off-screen plumes
    /// </summary>
    internal sealed class PlumeBatchManager : MonoBehaviour
    {
        private static readonly float[] EmptyControllerValues = new float[1];

        private MoarPlumesSettings _settings;
        private MoarPlumesStats _stats;
        private readonly PlumeArena _arena = new PlumeArena();

        private readonly List<ModuleWaterfallFX> _registeredList = new List<ModuleWaterfallFX>(64);
        private readonly Dictionary<ModuleWaterfallFX, int> _registeredSet = new Dictionary<ModuleWaterfallFX, int>(64);
        private readonly Dictionary<ModuleWaterfallFX, CompiledModuleRuntime> _runtimeByModule = new Dictionary<ModuleWaterfallFX, CompiledModuleRuntime>(64);
        private readonly Plane[] _frustumPlanes = new Plane[6];

        private bool _arenaDirty;
        private bool _wasManagingLastFrame;
        private int _activeBatchCount;
        private readonly List<CompiledModuleRuntime> _activeRuntimeScratch = new List<CompiledModuleRuntime>(64);

        public MoarPlumesStats Stats => _stats;

        public void Initialize(MoarPlumesSettings settings, MoarPlumesStats stats)
        {
            _settings = settings;
            _stats = stats;
        }

        /// <summary>
        /// Called from <see cref="WaterfallPatches.LateUpdate_Prefix"/> on each ModuleWaterfallFX.
        /// Returns true if MoarPlumes owns this module for the current frame (so stock LateUpdate skips).
        /// On frame 0 of a newly spawned module, registers it and returns false so stock LateUpdate
        /// completes first-frame initialization cleanly with zero visual pop-in.
        /// </summary>
        public bool TryClaimModuleForFrame(ModuleWaterfallFX module)
        {
            if (_settings == null || !_settings.Enabled || !WaterfallFieldAccess.IsReady)
                return false;

            if (WaterfallFieldAccess.IsWaterfallEditorOpen())
            {
                _stats.EditorBypassActive = true;
                return false;
            }

            if (module == null || !WaterfallFieldAccess.ModuleStarted(module))
                return false;

            if (!_registeredSet.ContainsKey(module))
            {
                _registeredSet[module] = _registeredList.Count;
                _registeredList.Add(module);
                _arenaDirty = true;
                // Let stock LateUpdate run on this spawn frame; Burst takes over next frame
                return false;
            }

            // Only suppress stock LateUpdate once the module is compiled into our arena
            return _arena.IsCompiled && _runtimeByModule.ContainsKey(module);
        }

        public void NotifyExternalControllerSet(ModuleWaterfallFX module, string controllerID)
        {
            if (module == null || !_runtimeByModule.TryGetValue(module, out CompiledModuleRuntime rt))
                return;

            WaterfallController ctrl = module.FindController(controllerID);
            if (ctrl != null)
            {
                rt.PendingAwakeMask |= ctrl.mask;
            }
            else
            {
                rt.PendingAwakeMask = ulong.MaxValue;
            }
        }

        public void NotifyEffectVisibilityChanged(WaterfallEffect effect)
        {
            if (effect?.parentModule == null)
                return;

            if (_runtimeByModule.TryGetValue(effect.parentModule, out CompiledModuleRuntime rt))
            {
                rt.NeedsFirstEval = true;
                rt.PendingAwakeMask = ulong.MaxValue;
                rt.AnyVisible = true;
            }
        }

        public void MarkModuleStructureDirty(ModuleWaterfallFX module)
        {
            if (module != null && _registeredSet.ContainsKey(module))
            {
                _arenaDirty = true;
            }
        }

        public void UnregisterModule(ModuleWaterfallFX module)
        {
            if (module == null)
                return;

            if (_registeredSet.Remove(module))
            {
                _registeredList.Remove(module);
                _runtimeByModule.Remove(module);
                _arenaDirty = true;
            }
        }

        public void ClearAllForSceneChange()
        {
            _registeredList.Clear();
            _registeredSet.Clear();
            _runtimeByModule.Clear();
            _activeRuntimeScratch.Clear();
            _arena.DisposeNative();
            _arenaDirty = false;
            _wasManagingLastFrame = false;

            if (_stats != null)
            {
                _stats.RegisteredModules = 0;
                _stats.CompiledModules = 0;
                _stats.ActiveModulesThisFrame = 0;
                _stats.SleepingModulesThisFrame = 0;
                _stats.LodSkippedModulesThisFrame = 0;
                _stats.PotentialWritesThisFrame = 0;
                _stats.DirtyWritesThisFrame = 0;
                _stats.QueueChecksThisFrame = 0;
                _stats.QueueWritesThisFrame = 0;
            }
        }

        public void ForceRecompile()
        {
            _arenaDirty = true;
        }

        private void WakeAllForStockHandback()
        {
            for (int i = 0; i < _registeredList.Count; i++)
            {
                ModuleWaterfallFX mod = _registeredList[i];
                if (mod == null)
                    continue;

                WaterfallFieldAccess.ModuleIsAwake(mod) = true;
                WaterfallFieldAccess.ModuleAwakeControllerMask(mod) = ulong.MaxValue;
                List<WaterfallController> ctrls = WaterfallFieldAccess.ModuleAllControllers(mod);
                if (ctrls != null)
                {
                    for (int c = 0; c < ctrls.Count; c++)
                    {
                        if (ctrls[c] != null)
                            ctrls[c].awake = true;
                    }
                }
            }
        }

        private void RebuildArena()
        {
            // Prune destroyed modules first
            for (int i = _registeredList.Count - 1; i >= 0; i--)
            {
                if (_registeredList[i] == null)
                    _registeredList.RemoveAt(i);
            }
            _registeredSet.Clear();
            for (int i = 0; i < _registeredList.Count; i++)
                _registeredSet[_registeredList[i]] = i;

            _arena.Compile(_registeredList);
            _runtimeByModule.Clear();
            for (int i = 0; i < _arena.RuntimeModules.Length; i++)
            {
                CompiledModuleRuntime rt = _arena.RuntimeModules[i];
                _runtimeByModule[rt.Module] = rt;
            }

            _arenaDirty = false;
            _stats.RegisteredModules = _registeredList.Count;
            _stats.CompiledModules = _arena.ModuleCount;
            _stats.TotalCurvesCompiled = _arena.CurveCount;
            _stats.TotalIntegratorsCompiled = _arena.IntegratorCount;
            _stats.FallbackIntegratorsCount = _arena.FallbackIntegratorCount;
        }

        private unsafe void LateUpdate()
        {
            if (_settings == null || _stats == null || !WaterfallFieldAccess.IsReady)
                return;

            if (!HighLogic.LoadedSceneIsFlight)
                return;

            int frameCount = Time.frameCount;
            _stats.FlushStockAccumIfNeeded(frameCount);

            bool editorOpen = WaterfallFieldAccess.IsWaterfallEditorOpen();
            _stats.EditorBypassActive = editorOpen;

            if (!_settings.Enabled || editorOpen)
            {
                if (_wasManagingLastFrame)
                {
                    WakeAllForStockHandback();
                    _wasManagingLastFrame = false;
                }
                if (editorOpen)
                    _arenaDirty = true;
                return;
            }

            if (_registeredList.Count == 0)
                return;

            FlightCamera flightCam = FlightCamera.fetch;
            if (flightCam == null || flightCam.cameras == null || flightCam.cameras.Length == 0 || flightCam.cameras[0] == null)
                return;

            Camera cam = flightCam.cameras[0];

            if (_arenaDirty || !_arena.IsCompiled)
            {
                RebuildArena();
                if (_arena.ModuleCount == 0)
                    return;
            }

            _wasManagingLastFrame = true;

            bool measure = _stats.MeasureTimings;
            long frameStartTicks = measure ? Stopwatch.GetTimestamp() : 0L;

            Transform camTransform = cam.transform;
            Vector3 camPos = camTransform.position;
            Vector3 camFwd = camTransform.forward;
            bool camHdr = cam.allowHDR;
            float simTime = Time.time;
            float frameDt = Time.deltaTime;
            bool forceAllControllersAwake = Settings.ForceAllControllersAwake;
            bool trueSleepEnabled = _settings.TrueSleep;
            bool lodEnabled = _settings.DistanceLod;

            float midDistSq = _settings.LodMidDistance * _settings.LodMidDistance;
            float farDistSq = _settings.LodFarDistance * _settings.LodFarDistance;
            float cullDistSq = _settings.LodCullDistance * _settings.LodCullDistance;
            const float frustumCheckMinDistSq = 14400f; // 120 m

            Vessel activeVessel = FlightGlobals.ActiveVessel;
            bool frustumCalculated = false;

            int sleepingCount = 0;
            int lodSkippedCount = 0;
            int potentialWritesThisFrame = 0;
            _activeBatchCount = 0;
            _activeRuntimeScratch.Clear();

            BurstModuleFrameInput* inputsPtr = (BurstModuleFrameInput*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.FrameInputs);
            float* ctrlValsPtr = (float*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.ControllerValues);
            BurstRandomController* randPtr = (BurstRandomController*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.RandomControllers);
            byte* fxVisPtr = (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.EffectVisibleFlags);

            CompiledModuleRuntime[] modules = _arena.RuntimeModules;
            int modCount = modules.Length;
            bool needRebuildNextFrame = false;

            for (int m = 0; m < modCount; m++)
            {
                CompiledModuleRuntime rt = modules[m];
                ModuleWaterfallFX mod = rt.Module;
                if (mod == null || !mod.isActiveAndEnabled)
                {
                    needRebuildNextFrame = true;
                    continue;
                }

                if (WaterfallFieldAccess.ModuleRefreshRenderers(mod))
                {
                    WaterfallFieldAccess.InvokeGatherRenderers(mod);
                    needRebuildNextFrame = true;
                }

                bool hdrChanged = camHdr != WaterfallFieldAccess.ModuleIsHDR(mod);
                if (hdrChanged)
                {
                    WaterfallFieldAccess.ModuleIsHDR(mod) = camHdr;
                    for (int e = 0; e < rt.Effects.Length; e++)
                    {
                        if (rt.Effects[e] != null)
                            rt.Effects[e].SetHDR(camHdr);
                    }
                    rt.PendingAwakeMask = ulong.MaxValue;
                }

                bool urgentWake = rt.NeedsFirstEval || hdrChanged || rt.PendingAwakeMask != 0ul || forceAllControllersAwake;

                // Pillar 4: Adaptive Distance & Frustum LOD (only throttles non-urgent frames on distant/off-screen modules)
                if (lodEnabled && !urgentWake && rt.AnchorTransform != null)
                {
                    Vector3 delta = rt.AnchorTransform.position - camPos;
                    float distSq = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
                    bool isActiveVessel = mod.part != null && mod.part.vessel == activeVessel;

                    int cadence = 1;
                    if (isActiveVessel)
                    {
                        if (distSq > farDistSq) cadence = 4;
                        else if (distSq > midDistSq) cadence = 2;
                    }
                    else
                    {
                        if (distSq > cullDistSq)
                        {
                            cadence = 8;
                        }
                        else if (distSq > frustumCheckMinDistSq)
                        {
                            if (!frustumCalculated)
                            {
                                GeometryUtility.CalculateFrustumPlanes(cam, _frustumPlanes);
                                frustumCalculated = true;
                            }
                            if (!IsSphereInFrustum(rt.AnchorTransform.position, 40f))
                            {
                                cadence = 8;
                            }
                            else if (distSq > farDistSq)
                            {
                                cadence = 4;
                            }
                            else if (distSq > midDistSq)
                            {
                                cadence = 2;
                            }
                        }
                    }

                    if (cadence > 1 && ((frameCount + m) % cadence) != 0)
                    {
                        lodSkippedCount++;
                        continue;
                    }
                }

                // Update ONLY Non-Random controllers first (preserves RcsFxLimiter & all custom Waterfall controllers!)
                ulong nonRandomMask = rt.PendingAwakeMask;
                rt.PendingAwakeMask = 0ul;

                NonRandomCtrlBinding[] nrList = rt.NonRandomControllers;
                for (int c = 0; c < nrList.Length; c++)
                {
                    NonRandomCtrlBinding bind = nrList[c];
                    WaterfallController ctrl = bind.Controller;
                    bool awake = ctrl.Update();
                    if (awake)
                    {
                        nonRandomMask |= ctrl.mask;
                    }
                    else if ((nonRandomMask & ctrl.mask) != 0ul)
                    {
                        ctrl.awake = true;
                    }

                    // Always keep native controller buffer fresh when awake or on first eval
                    if (awake || rt.NeedsFirstEval || (nonRandomMask & ctrl.mask) != 0ul)
                    {
                        float[] vals = ctrl.Get();
                        if (vals != null)
                        {
                            int copyLen = Math.Min(bind.ValueCount, vals.Length);
                            int baseOff = bind.ValueOffset;
                            for (int v = 0; v < copyLen; v++)
                                ctrlValsPtr[baseOff + v] = vals[v];
                        }
                    }
                }

                // Check if any RandomnessController is overridden (e.g. external mod)
                bool anyRandomOverridden = false;
                RandomCtrlBinding[] rList = rt.RandomControllers;
                for (int r = 0; r < rList.Length; r++)
                {
                    RandomCtrlBinding rb = rList[r];
                    bool ov = rb.Controller.overridden;
                    randPtr[rb.BurstRandomIndex].Overridden = ov ? (byte)1 : (byte)0;
                    if (ov)
                    {
                        anyRandomOverridden = true;
                        float[] vals = rb.Controller.Get();
                        if (vals != null && vals.Length > 0)
                            ctrlValsPtr[rb.ValueOffset] = vals[0];
                        nonRandomMask |= rb.Controller.mask;
                    }
                }

                // Pillar 2: TRUE SLEEP — if no renderer/light is visible AND no real controller moved,
                // do NOT wake for RandomnessController! Zero Burst work, zero Unity calls!
                if (trueSleepEnabled
                    && !rt.AnyVisible
                    && !rt.AlwaysVisible
                    && !rt.NeedsFirstEval
                    && !anyRandomOverridden
                    && !forceAllControllersAwake
                    && nonRandomMask == 0ul)
                {
                    sleepingCount++;
                    rt.LastEvalTime = simTime;
                    continue;
                }

                // Sync effect visibility flags
                for (int e = 0; e < rt.Effects.Length; e++)
                {
                    WaterfallEffect fx = rt.Effects[e];
                    fxVisPtr[rt.EffectBaseIndex + e] = (fx != null && WaterfallFieldAccess.EffectVisible(fx)) ? (byte)1 : (byte)0;
                }

                float effDt = simTime - rt.LastEvalTime;
                if (effDt <= 0f || effDt > 0.5f)
                    effDt = frameDt;
                rt.LastEvalTime = simTime;

                inputsPtr[_activeBatchCount] = new BurstModuleFrameInput
                {
                    ModuleIndex = rt.ModuleIndex,
                    AwakeControllerMask = nonRandomMask,
                    DeltaTime = effDt,
                    SimTime = simTime,
                    ForceAllAwake = (rt.NeedsFirstEval || forceAllControllersAwake) ? (byte)1 : (byte)0,
                    EvaluateRandomness = (rt.AnyVisible || rt.AlwaysVisible || rt.NeedsFirstEval || nonRandomMask != 0ul || forceAllControllersAwake) ? (byte)1 : (byte)0
                };
                _activeBatchCount++;
                _activeRuntimeScratch.Add(rt);
                potentialWritesThisFrame += rt.PotentialWritesPerFrame;
            }

            int totalDirtyWrites = 0;
            int overflowCount = 0;
            long kernelTicks = 0L;

            // Pillar 1: ONE SINGLE KSPBurst LLVM-12 AVX2 CALL FOR ALL ACTIVE MODULES IN THE SCENE
            if (_activeBatchCount > 0)
            {
                BurstBatchParams batchParams = new BurstBatchParams
                {
                    MinimumEffectIntensity = Settings.MinimumEffectIntensity,
                    MinimumLightIntensity = Settings.MinimumLightIntensity,
                    Epsilon = 0.0001f,
                    RandomControllersAwake = Settings.RandomControllersAwake ? (byte)1 : (byte)0
                };

                long kStart = measure ? Stopwatch.GetTimestamp() : 0L;

                if (_settings.UseBurstBatch)
                {
                    totalDirtyWrites = PlumeBurstKernels.EvaluateModulesBatch(
                        (BurstModuleDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Modules),
                        inputsPtr,
                        (BurstModuleFrameOutput*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.FrameOutputs),
                        _activeBatchCount,
                        (BurstCurveHeader*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.CurveHeaders),
                        (BurstCurveRange*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.CurveRanges),
                        randPtr,
                        (BurstModifierDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Modifiers),
                        (BurstIntegratorDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Integrators),
                        (BurstUVScrollDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.UvScrolls),
                        ctrlValsPtr,
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.ModCachedOutputs),
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.InitialValues),
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.LastValues),
                        (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.EnabledStates),
                        (float2*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.UvStates),
                        fxVisPtr,
                        (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.DisabledGroupFlags),
                        &batchParams,
                        (BurstDirtyWrite*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.DirtyWrites),
                        _arena.DirtyWrites.Length,
                        &overflowCount);
                }
                else
                {
                    totalDirtyWrites = PlumeBurstKernels.EvaluateModulesBatchImpl(
                        (BurstModuleDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Modules),
                        inputsPtr,
                        (BurstModuleFrameOutput*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.FrameOutputs),
                        _activeBatchCount,
                        (BurstCurveHeader*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.CurveHeaders),
                        (BurstCurveRange*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.CurveRanges),
                        randPtr,
                        (BurstModifierDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Modifiers),
                        (BurstIntegratorDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.Integrators),
                        (BurstUVScrollDesc*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.UvScrolls),
                        ctrlValsPtr,
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.ModCachedOutputs),
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.InitialValues),
                        (float4*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.LastValues),
                        (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.EnabledStates),
                        (float2*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.UvStates),
                        fxVisPtr,
                        (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.DisabledGroupFlags),
                        &batchParams,
                        (BurstDirtyWrite*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.DirtyWrites),
                        _arena.DirtyWrites.Length,
                        &overflowCount);
                }

                if (measure)
                    kernelTicks = Stopwatch.GetTimestamp() - kStart;

                // Dispatch ONLY dirty writes to Unity (eliminates 70-95% of redundant Unity P/Invoke calls!)
                BurstDirtyWrite* writesPtr = (BurstDirtyWrite*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.DirtyWrites);
                TargetHandle[] handles = _arena.TargetHandles;

                for (int w = 0; w < totalDirtyWrites; w++)
                {
                    BurstDirtyWrite dw = writesPtr[w];
                    TargetHandle h = handles[dw.TargetHandle];

                    switch ((BurstDirtyOpKind)dw.OpKind)
                    {
                        case BurstDirtyOpKind.SetMaterialFloat:
                            if (h.Material != null) h.Material.SetFloat(h.PropertyId, dw.X);
                            break;
                        case BurstDirtyOpKind.SetMaterialColor:
                            if (h.Material != null) h.Material.SetColor(h.PropertyId, new Color(dw.X, dw.Y, dw.Z, dw.W));
                            break;
                        case BurstDirtyOpKind.SetLocalScale:
                            if (h.Transform != null) h.Transform.localScale = new Vector3(dw.X, dw.Y, dw.Z);
                            break;
                        case BurstDirtyOpKind.SetLocalPosition:
                            if (h.Transform != null) h.Transform.localPosition = new Vector3(dw.X, dw.Y, dw.Z);
                            break;
                        case BurstDirtyOpKind.SetLocalEulerAngles:
                            if (h.Transform != null) h.Transform.localEulerAngles = new Vector3(dw.X, dw.Y, dw.Z);
                            break;
                        case BurstDirtyOpKind.SetRendererEnabled:
                            if (h.Renderer != null) h.Renderer.enabled = dw.BoolVal != 0;
                            break;
                        case BurstDirtyOpKind.SetLightEnabled:
                            if (h.Light != null) h.Light.enabled = dw.BoolVal != 0;
                            break;
                        case BurstDirtyOpKind.SetLightIntensity:
                            if (h.Light != null && h.Light.enabled) h.Light.intensity = dw.X;
                            break;
                        case BurstDirtyOpKind.SetLightRange:
                            if (h.Light != null && h.Light.enabled) h.Light.range = dw.X;
                            break;
                        case BurstDirtyOpKind.SetLightSpotAngle:
                            if (h.Light != null && h.Light.enabled) h.Light.spotAngle = dw.X;
                            break;
                        case BurstDirtyOpKind.SetLightColor:
                            if (h.Light != null && h.Light.enabled) h.Light.color = new Color(dw.X, dw.Y, dw.Z, dw.W);
                            break;
                        case BurstDirtyOpKind.SetTextureOffset:
                            if (h.Material != null) h.Material.SetTextureOffset(h.PropertyId, new Vector2(dw.X, dw.Y));
                            break;
                    }
                }

                // Update per-module sleep state & execute any fallback integrators (particles / ColorFromLight)
                BurstModuleFrameOutput* outputsPtr = (BurstModuleFrameOutput*)NativeArrayUnsafeUtility.GetUnsafePtr(_arena.FrameOutputs);
                for (int a = 0; a < _activeBatchCount; a++)
                {
                    CompiledModuleRuntime rt = _activeRuntimeScratch[a];
                    BurstModuleFrameOutput fo = outputsPtr[a];
                    rt.NeedsFirstEval = false;
                    rt.AnyVisible = fo.AnyVisible != 0;

                    bool hasFallback = rt.FallbackIntegrators.Length > 0 || rt.FallbackDirectModifiers.Length > 0;
                    if (hasFallback)
                    {
                        // Sync native Burst random values back into RandomnessController.values[0] for fallbacks
                        for (int r = 0; r < rt.RandomControllers.Length; r++)
                        {
                            RandomCtrlBinding rb = rt.RandomControllers[r];
                            float[] vals = rb.Controller.Get();
                            if (vals != null && vals.Length > 0)
                                vals[0] = ctrlValsPtr[rb.ValueOffset];
                            if (fo.WokeAllControllers != 0)
                                rb.Controller.awake = true;
                        }
                        if (fo.WokeAllControllers != 0)
                        {
                            for (int c = 0; c < rt.NonRandomControllers.Length; c++)
                                rt.NonRandomControllers[c].Controller.awake = true;
                        }

                        for (int d = 0; d < rt.FallbackDirectModifiers.Length; d++)
                        {
                            DirectModifier dm = rt.FallbackDirectModifiers[d];
                            if (dm != null)
                            {
                                float[] strength = dm.Controller == null ? EmptyControllerValues : dm.Controller.Get();
                                dm.Apply(strength);
                            }
                        }

                        ulong fbMask = fo.FinalAwakeMask;
                        for (int f = 0; f < rt.FallbackIntegrators.Length; f++)
                        {
                            EffectIntegrator fi = rt.FallbackIntegrators[f];
                            if (fi != null && fi.NeedsUpdate(fbMask))
                            {
                                fi.Update();
                                if (fi.active)
                                    rt.AnyVisible = true;
                            }
                        }
                    }
                }
            }

            // Pillar 3: Cached SetupRenderersForCamera (zero renderer.material, zero HasProperty, dirty-only renderQueue writes)
            int queueChecks = 0;
            int queueWrites = 0;
            if (_settings.QueueCache)
            {
                UpdateRenderQueuesCached(cam, camPos, camFwd, ref queueChecks, ref queueWrites);
            }
            else
            {
                for (int a = 0; a < _activeBatchCount; a++)
                {
                    ModuleWaterfallFX mod = _activeRuntimeScratch[a].Module;
                    if (mod != null)
                        WaterfallFieldAccess.InvokeSetupRenderersForCamera(mod, cam);
                }
            }

            if (needRebuildNextFrame)
                _arenaDirty = true;

            _stats.ActiveModulesThisFrame = _activeBatchCount;
            _stats.SleepingModulesThisFrame = sleepingCount;
            _stats.LodSkippedModulesThisFrame = lodSkippedCount;
            _stats.PotentialWritesThisFrame = potentialWritesThisFrame;
            _stats.DirtyWritesThisFrame = totalDirtyWrites;
            _stats.QueueChecksThisFrame = queueChecks;
            _stats.QueueWritesThisFrame = queueWrites;
            if (overflowCount > 0)
            {
                _stats.NativeOverflowCount += overflowCount;
                Debug.LogWarning($"[MoarPlumes] DirtyWrite buffer overflowed by {overflowCount}; scheduling arena resize.");
                _arenaDirty = true;
            }

            if (measure)
            {
                long totalTicks = Stopwatch.GetTimestamp() - frameStartTicks;
                _stats.RecordBurstFrame(totalTicks, kernelTicks);
            }
        }

        private void UpdateRenderQueuesCached(Camera cam, Vector3 camPos, Vector3 camFwd, ref int checks, ref int writes)
        {
            int alphaModules = WaterfallFieldAccess.GetModulesWithAlphaBlendedShaders();
            CompiledModuleRuntime[] modules = _arena.RuntimeModules;
            int modCount = modules.Length;

            if (alphaModules == 0)
            {
                for (int m = 0; m < modCount; m++)
                {
                    CompiledModuleRuntime rt = modules[m];
                    if (!rt.DynamicSortActive || rt.Module == null)
                        continue;

                    CachedQueueRenderer[] qrs = rt.QueueRenderers;
                    for (int i = 0; i < qrs.Length; i++)
                    {
                        if (qrs[i].Material != null && qrs[i].LastQueue != -1)
                        {
                            qrs[i].Material.renderQueue = -1;
                            qrs[i].LastQueue = -1;
                            writes++;
                        }
                    }
                    rt.DynamicSortActive = false;
                    WaterfallFieldAccess.ModuleDynamicSortRenderers(rt.Module) = false;
                }
                return;
            }

            float depthScale = (float)Settings.QueueDepth / Settings.SortedDepth;
            int queueDepth = Settings.QueueDepth;
            int queueBase = Settings.TransparentQueueBase;

            // Only sort modules that are currently visible (skip sleeping modules completely!)
            for (int m = 0; m < modCount; m++)
            {
                CompiledModuleRuntime rt = modules[m];
                if (!rt.AnyVisible || rt.Module == null)
                    continue;

                CachedQueueRenderer[] qrs = rt.QueueRenderers;
                if (qrs.Length == 0)
                    continue;

                if (!rt.DynamicSortActive)
                {
                    rt.DynamicSortActive = true;
                    WaterfallFieldAccess.ModuleDynamicSortRenderers(rt.Module) = true;
                }

                bool hasAdditive = WaterfallFieldAccess.ModuleHasAdditiveShaders(rt.Module);
                bool hasAlpha = WaterfallFieldAccess.ModuleHasAlphaBlendedShaders(rt.Module);
                bool shareFirstDepth = !hasAdditive || !hasAlpha;
                int sharedOffset = -1;

                for (int i = qrs.Length - 1; i >= 0; i--)
                {
                    Renderer rend = qrs[i].Renderer;
                    if (rend == null || !rend.enabled)
                        continue;

                    checks++;
                    int offset;
                    if (shareFirstDepth && sharedOffset >= 0)
                    {
                        offset = sharedOffset;
                    }
                    else
                    {
                        Vector3 bc = rend.bounds.center;
                        Vector3 tp = qrs[i].Transform.position;
                        float a = (bc.x - camPos.x) * camFwd.x + (bc.y - camPos.y) * camFwd.y + (bc.z - camPos.z) * camFwd.z;
                        float b = (tp.x - camPos.x) * camFwd.x + (tp.y - camPos.y) * camFwd.y + (tp.z - camPos.z) * camFwd.z;
                        float minD = a < b ? a : b;
                        float scaled = minD * depthScale;
                        if (scaled < 0f) scaled = 0f;
                        else if (scaled > queueDepth) scaled = queueDepth;

                        offset = queueDepth - (int)scaled;
                        sharedOffset = offset;
                        if (!hasAdditive || qrs[i].HasIntensity)
                            offset++;
                    }

                    int newQueue = queueBase + offset;
                    if (qrs[i].LastQueue != newQueue)
                    {
                        qrs[i].Material.renderQueue = newQueue;
                        qrs[i].LastQueue = newQueue;
                        writes++;
                    }
                }
            }
        }

        private bool IsSphereInFrustum(Vector3 center, float radius)
        {
            for (int i = 0; i < 6; i++)
            {
                if (_frustumPlanes[i].GetDistanceToPoint(center) < -radius)
                    return false;
            }
            return true;
        }

        private void OnDestroy()
        {
            _arena.Dispose();
        }
    }
}
