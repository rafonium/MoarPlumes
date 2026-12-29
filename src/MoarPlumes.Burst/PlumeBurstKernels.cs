using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AOT;
using Unity.Burst;
using Unity.Mathematics;

namespace MoarPlumes.Burst
{
    /// <summary>
    /// Burst LLVM-12 AVX2 native kernels for Waterfall plume evaluation:
    /// 1) Global single-call multi-module batch evaluation (randomness + curves + integration + intensity culling + UV scroll + dirty-write emission).
    /// 2) Standalone batch curve evaluation.
    /// 3) Batch camera-depth render-queue calculation with dirty-only emission.
    /// Includes transparent managed C# fallbacks when Burst is unavailable (e.g. offline unit tests).
    /// </summary>
    [BurstCompile]
    public static unsafe class PlumeBurstKernels
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int EvaluateModulesBatchDelegate(
            BurstModuleDesc* modules,
            BurstModuleFrameInput* frameInputs,
            BurstModuleFrameOutput* frameOutputs,
            int activeModuleCount,
            BurstCurveHeader* curveHeaders,
            BurstCurveRange* curveRanges,
            BurstRandomController* randomControllers,
            BurstModifierDesc* modifiers,
            BurstIntegratorDesc* integrators,
            BurstUVScrollDesc* uvScrolls,
            float* controllerValues,
            float4* modCachedOutputs,
            float4* initialValues,
            float4* lastValues,
            byte* enabledStates,
            float2* uvStates,
            byte* effectVisibleFlags,
            byte* disabledGroupFlags,
            BurstBatchParams* batchParams,
            BurstDirtyWrite* dirtyWrites,
            int maxDirtyWrites,
            int* overflowCount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void EvaluateCurvesBatchDelegate(
            BurstCurveHeader* headers,
            BurstCurveRange* ranges,
            int* curveIndices,
            float* times,
            float* results,
            int count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ComputeRenderQueuesBatchDelegate(
            BurstQueueItem* items,
            int itemCount,
            float3* camPos,
            float3* camFwd,
            float depthScale,
            int queueDepth,
            int transparentQueueBase,
            byte shareFirstDepth,
            BurstQueueWrite* outWrites,
            int maxWrites);

        private static FunctionPointer<EvaluateModulesBatchDelegate> _evalModulesFp;
        private static FunctionPointer<EvaluateCurvesBatchDelegate> _evalCurvesFp;
        private static FunctionPointer<ComputeRenderQueuesBatchDelegate> _computeQueuesFp;
        private static bool _initialized;

        public static bool IsBurstActive => _initialized && _evalModulesFp.IsCreated && BurstCompiler.IsEnabled;

        public static void ForceReinitialize()
        {
            _initialized = false;
            _evalModulesFp = default;
            _evalCurvesFp = default;
            _computeQueuesFp = default;
            EnsureInitialized();
        }

        private static void EnsureInitialized()
        {
            if (_initialized)
                return;

            _initialized = true;
            try
            {
                if (BurstCompiler.IsEnabled)
                {
                    _evalModulesFp = BurstCompiler.CompileFunctionPointer<EvaluateModulesBatchDelegate>(EvaluateModulesBatchImpl);
                    _evalCurvesFp = BurstCompiler.CompileFunctionPointer<EvaluateCurvesBatchDelegate>(EvaluateCurvesBatchImpl);
                    _computeQueuesFp = BurstCompiler.CompileFunctionPointer<ComputeRenderQueuesBatchDelegate>(ComputeRenderQueuesBatchImpl);
                }
            }
            catch
            {
                _evalModulesFp = default;
                _evalCurvesFp = default;
                _computeQueuesFp = default;
            }
        }

        public static int EvaluateModulesBatch(
            BurstModuleDesc* modules,
            BurstModuleFrameInput* frameInputs,
            BurstModuleFrameOutput* frameOutputs,
            int activeModuleCount,
            BurstCurveHeader* curveHeaders,
            BurstCurveRange* curveRanges,
            BurstRandomController* randomControllers,
            BurstModifierDesc* modifiers,
            BurstIntegratorDesc* integrators,
            BurstUVScrollDesc* uvScrolls,
            float* controllerValues,
            float4* modCachedOutputs,
            float4* initialValues,
            float4* lastValues,
            byte* enabledStates,
            float2* uvStates,
            byte* effectVisibleFlags,
            byte* disabledGroupFlags,
            BurstBatchParams* batchParams,
            BurstDirtyWrite* dirtyWrites,
            int maxDirtyWrites,
            int* overflowCount)
        {
            if (!_initialized)
                EnsureInitialized();

            if (_evalModulesFp.IsCreated)
            {
                return _evalModulesFp.Invoke(
                    modules, frameInputs, frameOutputs, activeModuleCount,
                    curveHeaders, curveRanges, randomControllers,
                    modifiers, integrators, uvScrolls,
                    controllerValues, modCachedOutputs, initialValues, lastValues,
                    enabledStates, uvStates, effectVisibleFlags, disabledGroupFlags,
                    batchParams, dirtyWrites, maxDirtyWrites, overflowCount);
            }

            return EvaluateModulesBatchImpl(
                modules, frameInputs, frameOutputs, activeModuleCount,
                curveHeaders, curveRanges, randomControllers,
                modifiers, integrators, uvScrolls,
                controllerValues, modCachedOutputs, initialValues, lastValues,
                enabledStates, uvStates, effectVisibleFlags, disabledGroupFlags,
                batchParams, dirtyWrites, maxDirtyWrites, overflowCount);
        }

        public static void EvaluateCurvesBatch(
            BurstCurveHeader* headers,
            BurstCurveRange* ranges,
            int* curveIndices,
            float* times,
            float* results,
            int count)
        {
            if (!_initialized)
                EnsureInitialized();

            if (_evalCurvesFp.IsCreated)
            {
                _evalCurvesFp.Invoke(headers, ranges, curveIndices, times, results, count);
                return;
            }

            EvaluateCurvesBatchImpl(headers, ranges, curveIndices, times, results, count);
        }

        public static int ComputeRenderQueuesBatch(
            BurstQueueItem* items,
            int itemCount,
            float3* camPos,
            float3* camFwd,
            float depthScale,
            int queueDepth,
            int transparentQueueBase,
            byte shareFirstDepth,
            BurstQueueWrite* outWrites,
            int maxWrites)
        {
            if (!_initialized)
                EnsureInitialized();

            if (_computeQueuesFp.IsCreated)
            {
                return _computeQueuesFp.Invoke(
                    items, itemCount, camPos, camFwd,
                    depthScale, queueDepth, transparentQueueBase,
                    shareFirstDepth, outWrites, maxWrites);
            }

            return ComputeRenderQueuesBatchImpl(
                items, itemCount, camPos, camFwd,
                depthScale, queueDepth, transparentQueueBase,
                shareFirstDepth, outWrites, maxWrites);
        }

        [BurstCompile]
        [MonoPInvokeCallback(typeof(EvaluateModulesBatchDelegate))]
        public static int EvaluateModulesBatchImpl(
            BurstModuleDesc* modules,
            BurstModuleFrameInput* frameInputs,
            BurstModuleFrameOutput* frameOutputs,
            int activeModuleCount,
            BurstCurveHeader* curveHeaders,
            BurstCurveRange* curveRanges,
            BurstRandomController* randomControllers,
            BurstModifierDesc* modifiers,
            BurstIntegratorDesc* integrators,
            BurstUVScrollDesc* uvScrolls,
            float* controllerValues,
            float4* modCachedOutputs,
            float4* initialValues,
            float4* lastValues,
            byte* enabledStates,
            float2* uvStates,
            byte* effectVisibleFlags,
            byte* disabledGroupFlags,
            BurstBatchParams* batchParams,
            BurstDirtyWrite* dirtyWrites,
            int maxDirtyWrites,
            int* overflowCount)
        {
            int totalWrites = 0;
            int overflows = 0;
            float minEffectInt = batchParams->MinimumEffectIntensity;
            float minLightInt = batchParams->MinimumLightIntensity;
            float eps = batchParams->Epsilon;
            byte rndAwakeSetting = batchParams->RandomControllersAwake;

            for (int a = 0; a < activeModuleCount; a++)
            {
                BurstModuleFrameInput input = frameInputs[a];
                int modIdx = input.ModuleIndex;
                BurstModuleDesc module = modules[modIdx];

                ulong awakeMask = input.AwakeControllerMask;
                byte forceAll = input.ForceAllAwake;
                if (forceAll != 0)
                    awakeMask = ulong.MaxValue;

                // 1) Evaluate RandomnessControllers natively inside Burst (zero Unity P/Invoke)
                if (input.EvaluateRandomness != 0 && module.RandomCount > 0)
                {
                    int rEnd = module.RandomStart + module.RandomCount;
                    for (int r = module.RandomStart; r < rEnd; r++)
                    {
                        BurstRandomController rc = randomControllers[r];
                        if (rc.Overridden != 0)
                        {
                            awakeMask |= rc.ControllerMask;
                            continue;
                        }

                        float val;
                        if (rc.NoiseType == (byte)BurstNoiseType.Perlin)
                        {
                            val = PlumeBurstMath.EvalPerlinNoise(
                                rc.Seed, input.SimTime, rc.SpeedX, rc.SpeedY, rc.Scale, rc.Minimum);
                        }
                        else
                        {
                            val = PlumeBurstMath.NextRandomRange(ref rc.RngState, rc.RangeMin, rc.RangeMax);
                            randomControllers[r].RngState = rc.RngState;
                        }

                        controllerValues[rc.ControllerValueOffset] = val;
                        if (rndAwakeSetting != 0)
                            awakeMask |= rc.ControllerMask;
                    }
                }

                // Clear transform-group disabled flags for this module
                int gEnd = module.TransformGroupBase + module.TransformGroupCount;
                for (int g = module.TransformGroupBase; g < gEnd; g++)
                    disabledGroupFlags[g] = 0;

                int writesBeforeModule = totalWrites;
                byte anyVisible = module.AlwaysVisible;
                byte wokeAll = 0;

                // 2) Intensity-test integrators pass (enables/disables renderers & lights, populates disabledGroupFlags)
                int intEnd = module.IntensityStart + module.IntensityCount;
                for (int i = module.IntensityStart; i < intEnd; i++)
                {
                    BurstIntegratorDesc integ = integrators[i];
                    if (effectVisibleFlags[integ.EffectIndex] == 0)
                        continue;

                    byte wasActive = integ.Active;
                    byte firstEval = integ.HasAppliedOnce == 0 ? (byte)1 : (byte)0;
                    bool needsUpdate = forceAll != 0
                        || firstEval != 0
                        || integ.HasRandoms != 0
                        || (integ.UsedControllerMask & awakeMask) != 0ul;

                    if (needsUpdate)
                    {
                        EvaluateModifiersCache(
                            modifiers, integ.ModStart, integ.ModCount, integ.InstanceCount,
                            curveHeaders, curveRanges, controllerValues, modCachedOutputs,
                            awakeMask, forceAll != 0 || firstEval != 0);

                        bool isLight = integ.Kind == (byte)BurstIntegratorKind.LightIntensity;
                        float threshold = isLight ? minLightInt : minEffectInt;
                        float scaleX = isLight ? integ.LightScaleX : 1f;
                        byte enableOp = isLight ? (byte)BurstDirtyOpKind.SetLightEnabled : (byte)BurstDirtyOpKind.SetRendererEnabled;
                        byte valueOp = isLight ? (byte)BurstDirtyOpKind.SetLightIntensity : (byte)BurstDirtyOpKind.SetMaterialFloat;

                        byte anyEnabled = 0;
                        int count = integ.InstanceCount;
                        for (int k = 0; k < count; k++)
                        {
                            float acc = initialValues[integ.InitialValueOffset + k].x;
                            int mEnd = integ.ModStart + integ.ModCount;
                            for (int m = integ.ModStart; m < mEnd; m++)
                            {
                                BurstModifierDesc mod = modifiers[m];
                                int cacheSlot = mod.CachedOutputOffset + (mod.PerInstanceCache != 0 ? k : 0);
                                float mv = modCachedOutputs[cacheSlot].x;
                                if (mod.UseRandomness != 0)
                                    mv += controllerValues[mod.RandomValueOffset] * mod.RandomnessScale;
                                acc = PlumeBurstMath.IntegrateScalar(mod.Mode, acc, mv);
                            }

                            if (isLight)
                                acc *= scaleX;

                            float last = lastValues[integ.LastValueOffset + k].x;
                            byte prevEnabled = enabledStates[integ.EnabledStateOffset + k];
                            bool changed = firstEval != 0 || math.abs(acc - last) >= eps;

                            if (changed)
                            {
                                byte nowEnabled = acc >= threshold ? (byte)1 : (byte)0;
                                if (firstEval != 0 || nowEnabled != prevEnabled)
                                {
                                    EmitBoolWrite(
                                        dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                        integ.TargetHandleOffset + k, enableOp, nowEnabled);
                                    enabledStates[integ.EnabledStateOffset + k] = nowEnabled;
                                    prevEnabled = nowEnabled;
                                }

                                if (nowEnabled != 0)
                                {
                                    EmitFloatWrite(
                                        dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                        integ.TargetHandleOffset + k, valueOp, acc);
                                }

                                lastValues[integ.LastValueOffset + k].x = acc;
                            }

                            if (prevEnabled != 0)
                                anyEnabled = 1;
                        }

                        integ.HasAppliedOnce = 1;
                        integ.Active = anyEnabled;
                        integrators[i] = integ;
                    }

                    if (integ.Active != 0)
                    {
                        anyVisible = 1;
                        if (wasActive == 0)
                        {
                            // Exact stock Waterfall ignition rule: wake all controllers so otherIntegrators refresh immediately
                            awakeMask = ulong.MaxValue;
                            forceAll = 1;
                            wokeAll = 1;
                        }
                    }
                    else
                    {
                        disabledGroupFlags[integ.TransformGroupId] = 1;
                    }
                }

                // 3) Other integrators pass (Float, Color, Scale, Position, Rotation, Light*)
                int othEnd = module.OtherStart + module.OtherCount;
                for (int i = module.OtherStart; i < othEnd; i++)
                {
                    BurstIntegratorDesc integ = integrators[i];
                    if (effectVisibleFlags[integ.EffectIndex] == 0)
                        continue;

                    if (disabledGroupFlags[integ.TransformGroupId] != 0)
                        continue;

                    byte firstEval = integ.HasAppliedOnce == 0 ? (byte)1 : (byte)0;
                    bool needsUpdate = forceAll != 0
                        || firstEval != 0
                        || integ.HasRandoms != 0
                        || (integ.UsedControllerMask & awakeMask) != 0ul;

                    if (!needsUpdate)
                        continue;

                    EvaluateModifiersCache(
                        modifiers, integ.ModStart, integ.ModCount, integ.InstanceCount,
                        curveHeaders, curveRanges, controllerValues, modCachedOutputs,
                        awakeMask, forceAll != 0 || firstEval != 0);

                    BurstIntegratorKind kind = (BurstIntegratorKind)integ.Kind;
                    int count = integ.InstanceCount;

                    if (kind == BurstIntegratorKind.MaterialFloat
                        || kind == BurstIntegratorKind.LightIntensity
                        || kind == BurstIntegratorKind.LightRange
                        || kind == BurstIntegratorKind.LightSpotAngle)
                    {
                        bool isLight = kind != BurstIntegratorKind.MaterialFloat;
                        float scaleX = isLight ? integ.LightScaleX : 1f;
                        byte opKind = kind == BurstIntegratorKind.MaterialFloat
                            ? (byte)BurstDirtyOpKind.SetMaterialFloat
                            : (kind == BurstIntegratorKind.LightIntensity
                                ? (byte)BurstDirtyOpKind.SetLightIntensity
                                : (kind == BurstIntegratorKind.LightRange
                                    ? (byte)BurstDirtyOpKind.SetLightRange
                                    : (byte)BurstDirtyOpKind.SetLightSpotAngle));

                        for (int k = 0; k < count; k++)
                        {
                            float acc = initialValues[integ.InitialValueOffset + k].x;
                            int mEnd = integ.ModStart + integ.ModCount;
                            for (int m = integ.ModStart; m < mEnd; m++)
                            {
                                BurstModifierDesc mod = modifiers[m];
                                int cacheSlot = mod.CachedOutputOffset + (mod.PerInstanceCache != 0 ? k : 0);
                                float mv = modCachedOutputs[cacheSlot].x;
                                if (mod.UseRandomness != 0)
                                    mv += controllerValues[mod.RandomValueOffset] * mod.RandomnessScale;
                                acc = PlumeBurstMath.IntegrateScalar(mod.Mode, acc, mv);
                            }

                            if (isLight)
                                acc *= scaleX;

                            float last = lastValues[integ.LastValueOffset + k].x;
                            if (firstEval != 0 || math.abs(acc - last) >= eps)
                            {
                                EmitFloatWrite(
                                    dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                    integ.TargetHandleOffset + k, opKind, acc);
                                lastValues[integ.LastValueOffset + k].x = acc;
                            }
                        }
                    }
                    else if (kind == BurstIntegratorKind.MaterialColor || kind == BurstIntegratorKind.LightColor)
                    {
                        byte opKind = kind == BurstIntegratorKind.MaterialColor
                            ? (byte)BurstDirtyOpKind.SetMaterialColor
                            : (byte)BurstDirtyOpKind.SetLightColor;

                        for (int k = 0; k < count; k++)
                        {
                            float4 acc = initialValues[integ.InitialValueOffset + k];
                            int mEnd = integ.ModStart + integ.ModCount;
                            for (int m = integ.ModStart; m < mEnd; m++)
                            {
                                BurstModifierDesc mod = modifiers[m];
                                int cacheSlot = mod.CachedOutputOffset + (mod.PerInstanceCache != 0 ? k : 0);
                                float4 mv = modCachedOutputs[cacheSlot];
                                if (mod.UseRandomness != 0)
                                {
                                    float rnd = controllerValues[mod.RandomValueOffset] * mod.RandomnessScale;
                                    mv += new float4(rnd, rnd, rnd, rnd);
                                }
                                acc = PlumeBurstMath.IntegrateFloat4(mod.Mode, acc, mv);
                            }

                            float4 last = lastValues[integ.LastValueOffset + k];
                            float4 diff = math.abs(acc - last);
                            if (firstEval != 0 || diff.x >= eps || diff.y >= eps || diff.z >= eps || diff.w >= eps)
                            {
                                EmitFloat4Write(
                                    dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                    integ.TargetHandleOffset + k, opKind, acc);
                                lastValues[integ.LastValueOffset + k] = acc;
                            }
                        }
                    }
                    else
                    {
                        // TransformScale / TransformPosition / TransformRotation
                        byte opKind = kind == BurstIntegratorKind.TransformScale
                            ? (byte)BurstDirtyOpKind.SetLocalScale
                            : (kind == BurstIntegratorKind.TransformPosition
                                ? (byte)BurstDirtyOpKind.SetLocalPosition
                                : (byte)BurstDirtyOpKind.SetLocalEulerAngles);

                        for (int k = 0; k < count; k++)
                        {
                            float4 acc = initialValues[integ.InitialValueOffset + k];
                            int mEnd = integ.ModStart + integ.ModCount;
                            for (int m = integ.ModStart; m < mEnd; m++)
                            {
                                BurstModifierDesc mod = modifiers[m];
                                int cacheSlot = mod.CachedOutputOffset + (mod.PerInstanceCache != 0 ? k : 0);
                                float4 mv = modCachedOutputs[cacheSlot];
                                if (mod.UseRandomness != 0)
                                {
                                    float rnd = controllerValues[mod.RandomValueOffset] * mod.RandomnessScale;
                                    mv += new float4(rnd, rnd, rnd, 0f);
                                }
                                acc = PlumeBurstMath.IntegrateFloat4(mod.Mode, acc, mv);
                            }

                            float4 last = lastValues[integ.LastValueOffset + k];
                            float3 diff = math.abs(acc.xyz - last.xyz);
                            if (firstEval != 0 || diff.x >= eps || diff.y >= eps || diff.z >= eps)
                            {
                                EmitFloat4Write(
                                    dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                    integ.TargetHandleOffset + k, opKind, acc);
                                lastValues[integ.LastValueOffset + k] = acc;
                            }
                        }
                    }

                    integ.HasAppliedOnce = 1;
                    integrators[i] = integ;
                }

                // 4) UV-Scroll direct modifiers (skip invisible / disabled transforms cleanly)
                float dt = input.DeltaTime;
                if (dt > 0f && module.UvCount > 0)
                {
                    int uvEnd = module.UvStart + module.UvCount;
                    for (int u = module.UvStart; u < uvEnd; u++)
                    {
                        BurstUVScrollDesc uv = uvScrolls[u];
                        if (effectVisibleFlags[uv.EffectIndex] == 0)
                            continue;
                        if (uv.TransformGroupId >= 0 && disabledGroupFlags[uv.TransformGroupId] != 0)
                            continue;

                        float t = uv.HasController != 0 ? controllerValues[uv.ControllerValueOffset] : 0f;
                        float dx = PlumeBurstMath.EvaluateCurve(curveHeaders, curveRanges, uv.CurveX, t) * dt;
                        float dy = PlumeBurstMath.EvaluateCurve(curveHeaders, curveRanges, uv.CurveY, t) * dt;

                        if (math.abs(dx) < 1e-7f && math.abs(dy) < 1e-7f)
                            continue;

                        int count = uv.InstanceCount;
                        for (int k = 0; k < count; k++)
                        {
                            float2 st = uvStates[uv.StateOffset + k];
                            float nx = st.x + dx;
                            if (nx >= 1f || nx <= -1f)
                                nx = 0f;
                            float ny = st.y + dy;
                            if (ny >= 1f || ny <= -1f)
                                ny = 0f;

                            float2 next = new float2(nx, ny);
                            uvStates[uv.StateOffset + k] = next;

                            EmitFloat4Write(
                                dirtyWrites, maxDirtyWrites, ref totalWrites, ref overflows,
                                uv.TargetHandleOffset + k, (byte)BurstDirtyOpKind.SetTextureOffset,
                                new float4(nx, ny, 0f, 0f));
                        }
                    }
                }

                frameOutputs[a] = new BurstModuleFrameOutput
                {
                    FinalAwakeMask = awakeMask,
                    DirtyWritesEmitted = totalWrites - writesBeforeModule,
                    AnyVisible = anyVisible,
                    WokeAllControllers = wokeAll
                };
            }

            if (overflowCount != null)
                *overflowCount = overflows;

            return totalWrites;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EvaluateModifiersCache(
            BurstModifierDesc* modifiers,
            int modStart,
            int modCount,
            int instanceCount,
            BurstCurveHeader* curveHeaders,
            BurstCurveRange* curveRanges,
            float* controllerValues,
            float4* modCachedOutputs,
            ulong awakeMask,
            bool forceReeval)
        {
            int mEnd = modStart + modCount;
            for (int m = modStart; m < mEnd; m++)
            {
                BurstModifierDesc mod = modifiers[m];
                if (!forceReeval && (mod.PrimaryControllerMask & awakeMask) == 0ul)
                    continue;

                BurstValueKind kind = (BurstValueKind)mod.ValueKind;
                if (mod.PerInstanceCache != 0 && mod.ControllerValueCount > 1)
                {
                    int ctrlCount = mod.ControllerValueCount;
                    for (int k = 0; k < instanceCount; k++)
                    {
                        int cIdx = k < ctrlCount ? k : 0;
                        float t = controllerValues[mod.ControllerValueOffset + cIdx];
                        modCachedOutputs[mod.CachedOutputOffset + k] = EvalModifierValue(
                            kind, curveHeaders, curveRanges, mod.Curve0, mod.Curve1, mod.Curve2, mod.Curve3, t);
                    }
                }
                else
                {
                    float t = mod.ControllerValueCount > 0 ? controllerValues[mod.ControllerValueOffset] : 0f;
                    modCachedOutputs[mod.CachedOutputOffset] = EvalModifierValue(
                        kind, curveHeaders, curveRanges, mod.Curve0, mod.Curve1, mod.Curve2, mod.Curve3, t);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4 EvalModifierValue(
            BurstValueKind kind,
            BurstCurveHeader* headers,
            BurstCurveRange* ranges,
            int c0, int c1, int c2, int c3,
            float t)
        {
            if (kind == BurstValueKind.Float)
            {
                return new float4(
                    PlumeBurstMath.EvaluateCurve(headers, ranges, c0, t),
                    0f, 0f, 0f);
            }
            if (kind == BurstValueKind.Vector3)
            {
                return new float4(
                    PlumeBurstMath.EvaluateCurve(headers, ranges, c0, t),
                    PlumeBurstMath.EvaluateCurve(headers, ranges, c1, t),
                    PlumeBurstMath.EvaluateCurve(headers, ranges, c2, t),
                    0f);
            }
            return new float4(
                PlumeBurstMath.EvaluateCurve(headers, ranges, c0, t),
                PlumeBurstMath.EvaluateCurve(headers, ranges, c1, t),
                PlumeBurstMath.EvaluateCurve(headers, ranges, c2, t),
                PlumeBurstMath.EvaluateCurve(headers, ranges, c3, t));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EmitFloatWrite(
            BurstDirtyWrite* writes,
            int maxWrites,
            ref int writeCount,
            ref int overflowCount,
            int targetHandle,
            byte opKind,
            float x)
        {
            if (writeCount < maxWrites)
            {
                writes[writeCount++] = new BurstDirtyWrite
                {
                    TargetHandle = targetHandle,
                    X = x,
                    OpKind = opKind
                };
            }
            else
            {
                overflowCount++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EmitFloat4Write(
            BurstDirtyWrite* writes,
            int maxWrites,
            ref int writeCount,
            ref int overflowCount,
            int targetHandle,
            byte opKind,
            float4 v)
        {
            if (writeCount < maxWrites)
            {
                writes[writeCount++] = new BurstDirtyWrite
                {
                    TargetHandle = targetHandle,
                    X = v.x,
                    Y = v.y,
                    Z = v.z,
                    W = v.w,
                    OpKind = opKind
                };
            }
            else
            {
                overflowCount++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EmitBoolWrite(
            BurstDirtyWrite* writes,
            int maxWrites,
            ref int writeCount,
            ref int overflowCount,
            int targetHandle,
            byte opKind,
            byte boolVal)
        {
            if (writeCount < maxWrites)
            {
                writes[writeCount++] = new BurstDirtyWrite
                {
                    TargetHandle = targetHandle,
                    OpKind = opKind,
                    BoolVal = boolVal
                };
            }
            else
            {
                overflowCount++;
            }
        }

        [BurstCompile]
        [MonoPInvokeCallback(typeof(EvaluateCurvesBatchDelegate))]
        public static void EvaluateCurvesBatchImpl(
            BurstCurveHeader* headers,
            BurstCurveRange* ranges,
            int* curveIndices,
            float* times,
            float* results,
            int count)
        {
            for (int i = 0; i < count; i++)
            {
                results[i] = PlumeBurstMath.EvaluateCurve(headers, ranges, curveIndices[i], times[i]);
            }
        }

        /// <summary>
        /// Exact Burst equivalent of Waterfall's SetupRenderersForCamera reverse-order depth sort,
        /// emitting dirty writes ONLY when NewQueue != LastQueue.
        /// </summary>
        [BurstCompile]
        [MonoPInvokeCallback(typeof(ComputeRenderQueuesBatchDelegate))]
        public static int ComputeRenderQueuesBatchImpl(
            BurstQueueItem* items,
            int itemCount,
            float3* camPos,
            float3* camFwd,
            float depthScale,
            int queueDepth,
            int transparentQueueBase,
            byte shareFirstDepth,
            BurstQueueWrite* outWrites,
            int maxWrites)
        {
            float3 pos = *camPos;
            float3 fwd = *camFwd;
            float maxDepthF = (float)queueDepth;
            int sharedOffset = -1;
            int writeCount = 0;

            for (int i = itemCount - 1; i >= 0; i--)
            {
                BurstQueueItem item = items[i];
                if (item.Enabled == 0)
                    continue;

                int offset;
                if (shareFirstDepth != 0 && sharedOffset >= 0)
                {
                    offset = sharedOffset;
                }
                else
                {
                    float a = math.dot(item.BoundsCenter - pos, fwd);
                    float b = math.dot(item.TransformPos - pos, fwd);
                    float minD = math.min(a, b);
                    int clamped = (int)math.clamp(minD * depthScale, 0f, maxDepthF);
                    offset = queueDepth - clamped;
                    sharedOffset = offset;
                    if (item.AddIntensityOffset != 0)
                        offset++;
                }

                int newQueue = transparentQueueBase + offset;
                if (newQueue != item.LastQueue)
                {
                    items[i].LastQueue = newQueue;
                    if (writeCount < maxWrites)
                    {
                        outWrites[writeCount++] = new BurstQueueWrite
                        {
                            ItemIndex = i,
                            NewQueue = newQueue
                        };
                    }
                }
            }

            return writeCount;
        }
    }
}
