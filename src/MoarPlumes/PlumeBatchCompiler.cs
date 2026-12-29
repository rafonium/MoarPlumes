using System;
using System.Collections.Generic;
using MoarPlumes.Burst;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using Waterfall;

namespace MoarPlumes
{
    internal struct TargetHandle
    {
        public Material Material;
        public Renderer Renderer;
        public Transform Transform;
        public Light Light;
        public int PropertyId;
    }

    internal struct CachedQueueRenderer
    {
        public Renderer Renderer;
        public Material Material;
        public Transform Transform;
        public int LastQueue;
        public bool HasIntensity;
    }

    internal struct NonRandomCtrlBinding
    {
        public WaterfallController Controller;
        public int ValueOffset;
        public int ValueCount;
    }

    internal struct RandomCtrlBinding
    {
        public RandomnessController Controller;
        public int BurstRandomIndex;
        public int ValueOffset;
    }

    internal sealed class CompiledModuleRuntime
    {
        public ModuleWaterfallFX Module;
        public int ModuleIndex;
        public Transform AnchorTransform;
        public NonRandomCtrlBinding[] NonRandomControllers;
        public RandomCtrlBinding[] RandomControllers;
        public WaterfallEffect[] Effects;
        public int EffectBaseIndex;
        public EffectIntegrator[] FallbackIntegrators;
        public DirectModifier[] FallbackDirectModifiers;
        public CachedQueueRenderer[] QueueRenderers;
        public bool DynamicSortActive;
        public bool AnyVisible;
        public bool AlwaysVisible;
        public bool NeedsFirstEval;
        public ulong PendingAwakeMask;
        public float LastEvalTime;
        public int PotentialWritesPerFrame;
    }

    /// <summary>
    /// Flat unmanaged NativeArray arena + compact managed dispatch tables compiled from all active
    /// <see cref="ModuleWaterfallFX"/> instances in the Flight scene. Rebuilt ONLY on vessel spawn,
    /// staging, destroy, or Waterfall Editor edits (0 bytes GC during steady flight).
    /// </summary>
    internal sealed class PlumeArena : IDisposable
    {
        public NativeArray<BurstModuleDesc> Modules;
        public NativeArray<BurstCurveHeader> CurveHeaders;
        public NativeArray<BurstCurveRange> CurveRanges;
        public NativeArray<BurstRandomController> RandomControllers;
        public NativeArray<BurstModifierDesc> Modifiers;
        public NativeArray<BurstIntegratorDesc> Integrators;
        public NativeArray<BurstUVScrollDesc> UvScrolls;

        public NativeArray<float> ControllerValues;
        public NativeArray<float4> ModCachedOutputs;
        public NativeArray<float4> InitialValues;
        public NativeArray<float4> LastValues;
        public NativeArray<byte> EnabledStates;
        public NativeArray<float2> UvStates;
        public NativeArray<byte> EffectVisibleFlags;
        public NativeArray<byte> DisabledGroupFlags;

        public NativeArray<BurstModuleFrameInput> FrameInputs;
        public NativeArray<BurstModuleFrameOutput> FrameOutputs;
        public NativeArray<BurstDirtyWrite> DirtyWrites;

        public CompiledModuleRuntime[] RuntimeModules = Array.Empty<CompiledModuleRuntime>();
        public TargetHandle[] TargetHandles = Array.Empty<TargetHandle>();

        public int ModuleCount => RuntimeModules.Length;
        public int CurveCount { get; private set; }
        public int IntegratorCount { get; private set; }
        public int FallbackIntegratorCount { get; private set; }
        public bool IsCompiled { get; private set; }

        public void Compile(List<ModuleWaterfallFX> sourceModules)
        {
            DisposeNative();

            var runtimeList = new List<CompiledModuleRuntime>(sourceModules.Count);
            var moduleDescs = new List<BurstModuleDesc>(sourceModules.Count);
            var curveHeaders = new List<BurstCurveHeader>(256);
            var curveRanges = new List<BurstCurveRange>(1024);
            var randomCtrls = new List<BurstRandomController>(64);
            var modifierDescs = new List<BurstModifierDesc>(512);
            var integratorDescs = new List<BurstIntegratorDesc>(256);
            var uvDescs = new List<BurstUVScrollDesc>(64);
            var targetHandles = new List<TargetHandle>(512);

            var controllerVals = new List<float>(256);
            var modCachedOutputs = new List<float4>(512);
            var initialVals = new List<float4>(512);
            var lastVals = new List<float4>(512);
            var enabledStates = new List<byte>(256);
            var uvStates = new List<float2>(64);
            var effectVisList = new List<byte>(128);

            int totalTransformGroups = 0;
            int totalFallbacks = 0;

            // Temporary per-module lookup tables reused across modules
            var ctrlOffsetMap = new Dictionary<WaterfallController, int>(16);
            var ctrlCountMap = new Dictionary<WaterfallController, int>(16);
            var rendererMatMap = new Dictionary<Renderer, Material>(32);
            var transformGroupMap = new Dictionary<string, int>(16, StringComparer.Ordinal);
            var nonRandomList = new List<NonRandomCtrlBinding>(8);
            var randomBindList = new List<RandomCtrlBinding>(4);
            var fallbackIntegList = new List<EffectIntegrator>(4);
            var fallbackDirectList = new List<DirectModifier>(4);
            var queueList = new List<CachedQueueRenderer>(16);

            for (int mIdx = 0; mIdx < sourceModules.Count; mIdx++)
            {
                ModuleWaterfallFX module = sourceModules[mIdx];
                if (module == null || !module.isActiveAndEnabled || !WaterfallFieldAccess.ModuleStarted(module))
                    continue;

                if (WaterfallFieldAccess.ModuleRefreshRenderers(module))
                    WaterfallFieldAccess.InvokeGatherRenderers(module);

                List<WaterfallController> allControllers = WaterfallFieldAccess.ModuleAllControllers(module);
                List<WaterfallEffect> activeFx = WaterfallFieldAccess.ModuleActiveFX(module);
                if (allControllers == null || activeFx == null)
                    continue;

                int compiledModIdx = runtimeList.Count;
                ctrlOffsetMap.Clear();
                ctrlCountMap.Clear();
                nonRandomList.Clear();
                randomBindList.Clear();
                fallbackIntegList.Clear();
                fallbackDirectList.Clear();
                rendererMatMap.Clear();
                queueList.Clear();

                int randomStart = randomCtrls.Count;

                // 1) Map all controllers into flat ControllerValues arena
                for (int c = 0; c < allControllers.Count; c++)
                {
                    WaterfallController ctrl = allControllers[c];
                    if (ctrl == null)
                        continue;

                    float[] vals = ctrl.Get();
                    int valCount = (vals != null && vals.Length > 0) ? vals.Length : 1;
                    int valOffset = controllerVals.Count;
                    for (int v = 0; v < valCount; v++)
                        controllerVals.Add(vals != null && v < vals.Length ? vals[v] : 0f);

                    ctrlOffsetMap[ctrl] = valOffset;
                    ctrlCountMap[ctrl] = valCount;

                    if (ctrl is RandomnessController rc)
                    {
                        int burstRandIdx = randomCtrls.Count;
                        uint seedHash = (uint)((module.GetInstanceID() * 73856093) ^ ((c + 1) * 19349663) ^ 0x9E3779B9);
                        if (seedHash == 0u) seedHash = 0xA511E9B3u;

                        byte noiseType = string.Equals(rc.noiseType, RandomnessController.PerlinNoiseName, StringComparison.Ordinal)
                            ? (byte)BurstNoiseType.Perlin
                            : (byte)BurstNoiseType.Random;

                        randomCtrls.Add(new BurstRandomController
                        {
                            ControllerValueOffset = valOffset,
                            ControllerMask = rc.mask,
                            RangeMin = rc.range.x,
                            RangeMax = rc.range.y,
                            Seed = rc.seed,
                            SpeedX = WaterfallFieldAccess.RandomSpeedX(rc),
                            SpeedY = WaterfallFieldAccess.RandomSpeedY(rc),
                            Scale = rc.scale,
                            Minimum = rc.minimum,
                            RngState = seedHash,
                            NoiseType = noiseType,
                            Overridden = rc.overridden ? (byte)1 : (byte)0
                        });

                        randomBindList.Add(new RandomCtrlBinding
                        {
                            Controller = rc,
                            BurstRandomIndex = burstRandIdx,
                            ValueOffset = valOffset
                        });
                    }
                    else
                    {
                        nonRandomList.Add(new NonRandomCtrlBinding
                        {
                            Controller = ctrl,
                            ValueOffset = valOffset,
                            ValueCount = valCount
                        });
                    }
                }

                int randomCount = randomCtrls.Count - randomStart;
                int effectBaseIndex = effectVisList.Count;
                int transformGroupBase = totalTransformGroups;

                int intensityStart = integratorDescs.Count;
                bool alwaysVisible = false;
                int potentialWrites = 0;

                // Collect effects & renderer->material lookup (NEVER calls renderer.material!)
                WaterfallEffect[] effectsArr = new WaterfallEffect[activeFx.Count];
                for (int e = 0; e < activeFx.Count; e++)
                {
                    WaterfallEffect fx = activeFx[e];
                    effectsArr[e] = fx;
                    bool fxVis = fx != null && WaterfallFieldAccess.EffectVisible(fx);
                    effectVisList.Add(fxVis ? (byte)1 : (byte)0);

                    if (fx == null)
                        continue;

                    List<Renderer> fxRends = WaterfallFieldAccess.EffectRenderers(fx);
                    List<Material> fxMats = WaterfallFieldAccess.EffectRendererMaterials(fx);
                    if (fxRends != null && fxMats != null)
                    {
                        int pairCount = Math.Min(fxRends.Count, fxMats.Count);
                        for (int r = 0; r < pairCount; r++)
                        {
                            Renderer rr = fxRends[r];
                            Material mm = fxMats[r];
                            if (rr != null && mm != null && !rendererMatMap.ContainsKey(rr))
                                rendererMatMap[rr] = mm;
                        }
                    }

                    // If an effect has no intensity-test integrators at all, its mesh/light is always visible
                    if (fx.intensityTestIntegrators.Count == 0 && (fx.otherIntegrators.Count > 0 || (WaterfallFieldAccess.EffectDirectModifiers(fx)?.Count ?? 0) > 0))
                        alwaysVisible = true;
                }

                // 2) First pass across effects: compile all intensityTestIntegrators (contiguous slice!)
                //    Waterfall iterates intensityTestIntegrators in reverse order (count-1 down to 0);
                //    preserve reverse order inside our contiguous slice for exact parity.
                var effectGroupMaps = new Dictionary<string, int>[activeFx.Count];
                for (int e = 0; e < activeFx.Count; e++)
                {
                    WaterfallEffect fx = activeFx[e];
                    transformGroupMap = new Dictionary<string, int>(8, StringComparer.Ordinal);
                    effectGroupMaps[e] = transformGroupMap;
                    if (fx == null)
                        continue;

                    int fxIndex = effectBaseIndex + e;
                    List<EffectIntegrator> intList = fx.intensityTestIntegrators;
                    for (int i = intList.Count - 1; i >= 0; i--)
                    {
                        EffectIntegrator integ = intList[i];
                        if (integ == null || !integ.Valid)
                            continue;

                        int groupId = GetOrAddTransformGroup(transformGroupMap, integ.transformName, ref totalTransformGroups);

                        // Check if any intensity-test integrator has ONLY a RandomnessController driving it
                        // (rare flickering beacon with no throttle); if so, do not True-Sleep this module.
                        bool hasNonRandom = false;
                        for (int hm = 0; hm < integ.handledModifiers.Count; hm++)
                        {
                            WaterfallController c = integ.handledModifiers[hm]?.Controller;
                            if (c != null && !(c is RandomnessController))
                            {
                                hasNonRandom = true;
                                break;
                            }
                        }
                        if (!hasNonRandom)
                            alwaysVisible = true;

                        if (!TryCompileIntegrator(
                            integ, fx, fxIndex, groupId,
                            ctrlOffsetMap, ctrlCountMap,
                            curveHeaders, curveRanges,
                            modifierDescs, modCachedOutputs,
                            integratorDescs, targetHandles,
                            initialVals, lastVals, enabledStates,
                            ref potentialWrites))
                        {
                            fallbackIntegList.Add(integ);
                            alwaysVisible = true;
                        }
                    }
                }
                int intensityCount = integratorDescs.Count - intensityStart;

                // 3) Second pass across effects: compile all otherIntegrators (contiguous slice!)
                int otherStart = integratorDescs.Count;
                for (int e = 0; e < activeFx.Count; e++)
                {
                    WaterfallEffect fx = activeFx[e];
                    if (fx == null)
                        continue;

                    int fxIndex = effectBaseIndex + e;
                    Dictionary<string, int> groupMap = effectGroupMaps[e];
                    List<EffectIntegrator> othList = fx.otherIntegrators;
                    for (int i = othList.Count - 1; i >= 0; i--)
                    {
                        EffectIntegrator integ = othList[i];
                        if (integ == null || !integ.Valid)
                            continue;

                        int groupId = GetOrAddTransformGroup(groupMap, integ.transformName, ref totalTransformGroups);
                        if (!TryCompileIntegrator(
                            integ, fx, fxIndex, groupId,
                            ctrlOffsetMap, ctrlCountMap,
                            curveHeaders, curveRanges,
                            modifierDescs, modCachedOutputs,
                            integratorDescs, targetHandles,
                            initialVals, lastVals, enabledStates,
                            ref potentialWrites))
                        {
                            fallbackIntegList.Add(integ);
                        }
                    }
                }
                int otherCount = integratorDescs.Count - otherStart;

                // 4) Third pass across effects: compile DirectModifiers (EffectUVScrollModifier -> Burst; others -> Fallback)
                int uvStart = uvDescs.Count;
                for (int e = 0; e < activeFx.Count; e++)
                {
                    WaterfallEffect fx = activeFx[e];
                    if (fx == null)
                        continue;

                    List<DirectModifier> directMods = WaterfallFieldAccess.EffectDirectModifiers(fx);
                    if (directMods == null || directMods.Count == 0)
                        continue;

                    int fxIndex = effectBaseIndex + e;
                    Dictionary<string, int> groupMap = effectGroupMaps[e];

                    for (int d = 0; d < directMods.Count; d++)
                    {
                        DirectModifier dm = directMods[d];
                        if (dm == null)
                            continue;

                        if (dm is EffectUVScrollModifier uvMod && !string.IsNullOrEmpty(uvMod.textureName))
                        {
                            Material[] mats = WaterfallFieldAccess.UvScrollMaterials(uvMod);
                            if (mats != null && mats.Length > 0)
                            {
                                int texPropId = Shader.PropertyToID(uvMod.textureName);
                                int curveX = AddCurve(uvMod.scrollCurveX, curveHeaders, curveRanges);
                                int curveY = AddCurve(uvMod.scrollCurveY, curveHeaders, curveRanges);

                                int ctrlOff = 0;
                                byte hasCtrl = 0;
                                if (uvMod.Controller != null && ctrlOffsetMap.TryGetValue(uvMod.Controller, out int foundOff))
                                {
                                    ctrlOff = foundOff;
                                    hasCtrl = 1;
                                }

                                int grpId = -1;
                                if (!string.IsNullOrEmpty(uvMod.transformName) && groupMap.TryGetValue(uvMod.transformName, out int existingGrp))
                                    grpId = existingGrp;

                                int targetStart = targetHandles.Count;
                                int stateStart = uvStates.Count;
                                int validInst = 0;

                                for (int k = 0; k < mats.Length; k++)
                                {
                                    Material mat = mats[k];
                                    if (mat == null)
                                        continue;

                                    Vector2 curOff = mat.HasProperty(texPropId) ? mat.GetTextureOffset(texPropId) : Vector2.zero;
                                    targetHandles.Add(new TargetHandle
                                    {
                                        Material = mat,
                                        PropertyId = texPropId
                                    });
                                    uvStates.Add(new float2(curOff.x, curOff.y));
                                    validInst++;
                                }

                                if (validInst > 0)
                                {
                                    uvDescs.Add(new BurstUVScrollDesc
                                    {
                                        EffectIndex = fxIndex,
                                        TransformGroupId = grpId,
                                        CurveX = curveX,
                                        CurveY = curveY,
                                        ControllerValueOffset = ctrlOff,
                                        InstanceCount = validInst,
                                        TargetHandleOffset = targetStart,
                                        StateOffset = stateStart,
                                        HasController = hasCtrl
                                    });
                                    potentialWrites += validInst;
                                    continue;
                                }
                            }
                        }

                        // Unsupported DirectModifier (e.g. EffectColorFromLightModifier) -> keep on main-thread fallback
                        fallbackDirectList.Add(dm);
                    }
                }
                int uvCount = uvDescs.Count - uvStart;

                // 5) Build cached render-queue table from module.allRenderers (zero renderer.material calls!)
                Renderer[] allRends = WaterfallFieldAccess.ModuleAllRenderers(module);
                if (allRends != null)
                {
                    for (int r = 0; r < allRends.Length; r++)
                    {
                        Renderer rend = allRends[r];
                        if (rend == null)
                            continue;

                        Material mat;
                        if (!rendererMatMap.TryGetValue(rend, out mat) || mat == null)
                            mat = rend.sharedMaterial;
                        if (mat == null)
                            continue;

                        queueList.Add(new CachedQueueRenderer
                        {
                            Renderer = rend,
                            Material = mat,
                            Transform = rend.transform,
                            LastQueue = mat.renderQueue,
                            HasIntensity = mat.HasProperty(ShaderPropertyID._Intensity)
                        });
                    }
                }

                int groupCount = totalTransformGroups - transformGroupBase;
                bool hasFallback = fallbackIntegList.Count > 0 || fallbackDirectList.Count > 0;
                totalFallbacks += fallbackIntegList.Count;

                moduleDescs.Add(new BurstModuleDesc
                {
                    RandomStart = randomStart,
                    RandomCount = randomCount,
                    IntensityStart = intensityStart,
                    IntensityCount = intensityCount,
                    OtherStart = otherStart,
                    OtherCount = otherCount,
                    UvStart = uvStart,
                    UvCount = uvCount,
                    TransformGroupBase = transformGroupBase,
                    TransformGroupCount = groupCount,
                    AlwaysVisible = alwaysVisible ? (byte)1 : (byte)0,
                    HasFallback = hasFallback ? (byte)1 : (byte)0
                });

                runtimeList.Add(new CompiledModuleRuntime
                {
                    Module = module,
                    ModuleIndex = compiledModIdx,
                    AnchorTransform = module.part != null ? module.part.transform : module.transform,
                    NonRandomControllers = nonRandomList.ToArray(),
                    RandomControllers = randomBindList.ToArray(),
                    Effects = effectsArr,
                    EffectBaseIndex = effectBaseIndex,
                    FallbackIntegrators = fallbackIntegList.Count > 0 ? fallbackIntegList.ToArray() : Array.Empty<EffectIntegrator>(),
                    FallbackDirectModifiers = fallbackDirectList.Count > 0 ? fallbackDirectList.ToArray() : Array.Empty<DirectModifier>(),
                    QueueRenderers = queueList.ToArray(),
                    DynamicSortActive = WaterfallFieldAccess.ModuleDynamicSortRenderers(module),
                    AnyVisible = true,
                    AlwaysVisible = alwaysVisible,
                    NeedsFirstEval = true,
                    PendingAwakeMask = ulong.MaxValue,
                    LastEvalTime = Time.time,
                    PotentialWritesPerFrame = potentialWrites
                });
            }

            // Allocate persistent NativeArrays (size >= 1 so GetUnsafePtr() is always valid)
            Modules = CreateNative(moduleDescs);
            CurveHeaders = CreateNative(curveHeaders);
            CurveRanges = CreateNative(curveRanges);
            RandomControllers = CreateNative(randomCtrls);
            Modifiers = CreateNative(modifierDescs);
            Integrators = CreateNative(integratorDescs);
            UvScrolls = CreateNative(uvDescs);

            ControllerValues = CreateNative(controllerVals);
            ModCachedOutputs = CreateNative(modCachedOutputs);
            InitialValues = CreateNative(initialVals);
            LastValues = CreateNative(lastVals);
            EnabledStates = CreateNative(enabledStates);
            UvStates = CreateNative(uvStates);
            EffectVisibleFlags = CreateNative(effectVisList);
            DisabledGroupFlags = new NativeArray<byte>(Math.Max(1, totalTransformGroups), Allocator.Persistent);

            int modCap = Math.Max(1, runtimeList.Count);
            FrameInputs = new NativeArray<BurstModuleFrameInput>(modCap, Allocator.Persistent);
            FrameOutputs = new NativeArray<BurstModuleFrameOutput>(modCap, Allocator.Persistent);
            int dirtyCap = Math.Max(256, targetHandles.Count * 2 + 64);
            DirtyWrites = new NativeArray<BurstDirtyWrite>(dirtyCap, Allocator.Persistent);

            RuntimeModules = runtimeList.ToArray();
            TargetHandles = targetHandles.ToArray();
            CurveCount = curveHeaders.Count;
            IntegratorCount = integratorDescs.Count;
            FallbackIntegratorCount = totalFallbacks;
            IsCompiled = true;
        }

        private static bool TryCompileIntegrator(
            EffectIntegrator integ,
            WaterfallEffect fx,
            int fxIndex,
            int transformGroupId,
            Dictionary<WaterfallController, int> ctrlOffsetMap,
            Dictionary<WaterfallController, int> ctrlCountMap,
            List<BurstCurveHeader> curveHeaders,
            List<BurstCurveRange> curveRanges,
            List<BurstModifierDesc> modifierDescs,
            List<float4> modCachedOutputs,
            List<BurstIntegratorDesc> integratorDescs,
            List<TargetHandle> targetHandles,
            List<float4> initialVals,
            List<float4> lastVals,
            List<byte> enabledStates,
            ref int potentialWrites)
        {
            BurstIntegratorKind kind;
            BurstValueKind valKind;
            int instanceCount;
            float lightScaleX = 1f;

            // Validate concrete integrator type (strict exact type match so custom third-party subclasses go to fallback!)
            Type t = integ.GetType();
            if (t == typeof(EffectFloatIntegrator))
            {
                kind = BurstIntegratorKind.MaterialFloat;
                valKind = BurstValueKind.Float;
                var fi = (EffectFloatIntegrator)integ;
                Renderer[] rends = WaterfallFieldAccess.FloatRenderers(fi);
                Material[] mats = WaterfallFieldAccess.FloatMaterials(fi);
                float[] inits = WaterfallFieldAccess.FloatInitValues(fi);
                if (rends == null || mats == null || inits == null) return false;
                instanceCount = Math.Min(rends.Length, Math.Min(mats.Length, inits.Length));
            }
            else if (t == typeof(EffectColorIntegrator))
            {
                kind = BurstIntegratorKind.MaterialColor;
                valKind = BurstValueKind.Color;
                var ci = (EffectColorIntegrator)integ;
                Material[] mats = WaterfallFieldAccess.ColorMaterials(ci);
                Color[] inits = WaterfallFieldAccess.ColorInitValues(ci);
                if (mats == null || inits == null) return false;
                instanceCount = Math.Min(mats.Length, inits.Length);
            }
            else if (t == typeof(EffectScaleIntegrator))
            {
                kind = BurstIntegratorKind.TransformScale;
                valKind = BurstValueKind.Vector3;
                List<Transform> xforms = WaterfallFieldAccess.IntegratorXforms(integ);
                Vector3[] inits = WaterfallFieldAccess.Vector3InitValues((EffectIntegratorTyped<Vector3>)integ);
                if (xforms == null || inits == null) return false;
                instanceCount = Math.Min(xforms.Count, inits.Length);
            }
            else if (t == typeof(EffectPositionIntegrator))
            {
                kind = BurstIntegratorKind.TransformPosition;
                valKind = BurstValueKind.Vector3;
                List<Transform> xforms = WaterfallFieldAccess.IntegratorXforms(integ);
                Vector3[] inits = WaterfallFieldAccess.Vector3InitValues((EffectIntegratorTyped<Vector3>)integ);
                if (xforms == null || inits == null) return false;
                instanceCount = Math.Min(xforms.Count, inits.Length);
            }
            else if (t == typeof(EffectRotationIntegrator))
            {
                kind = BurstIntegratorKind.TransformRotation;
                valKind = BurstValueKind.Vector3;
                List<Transform> xforms = WaterfallFieldAccess.IntegratorXforms(integ);
                Vector3[] inits = WaterfallFieldAccess.Vector3InitValues((EffectIntegratorTyped<Vector3>)integ);
                if (xforms == null || inits == null) return false;
                instanceCount = Math.Min(xforms.Count, inits.Length);
            }
            else if (t == typeof(EffectLightFloatIntegrator))
            {
                var lfi = (EffectLightFloatIntegrator)integ;
                if (string.Equals(lfi.floatName, "Intensity", StringComparison.Ordinal))
                    kind = BurstIntegratorKind.LightIntensity;
                else if (string.Equals(lfi.floatName, "Range", StringComparison.Ordinal))
                    kind = BurstIntegratorKind.LightRange;
                else if (string.Equals(lfi.floatName, "SpotAngle", StringComparison.Ordinal))
                    kind = BurstIntegratorKind.LightSpotAngle;
                else
                    return false;

                valKind = BurstValueKind.Float;
                lightScaleX = fx.TemplateScaleOffset.x;
                Light[] lights = WaterfallFieldAccess.LightFloatLights(lfi);
                float[] inits = WaterfallFieldAccess.FloatInitValues(lfi);
                if (lights == null || inits == null) return false;
                instanceCount = Math.Min(lights.Length, inits.Length);
            }
            else if (t == typeof(EffectLightColorIntegrator))
            {
                kind = BurstIntegratorKind.LightColor;
                valKind = BurstValueKind.Color;
                var lci = (EffectLightColorIntegrator)integ;
                Light[] lights = WaterfallFieldAccess.LightColorLights(lci);
                Color[] inits = WaterfallFieldAccess.ColorInitValues(lci);
                if (lights == null || inits == null) return false;
                instanceCount = Math.Min(lights.Length, inits.Length);
            }
            else
            {
                // ParticleSystem integrators or third-party custom subclasses -> fallback
                return false;
            }

            if (instanceCount <= 0)
                return true;

            // Validate all handledModifiers match expected typed modifier classes
            List<EffectModifier> mods = integ.handledModifiers;
            for (int m = 0; m < mods.Count; m++)
            {
                EffectModifier mod = mods[m];
                if (mod == null || mod.Controller == null)
                    return false;
                if (!ctrlOffsetMap.ContainsKey(mod.Controller))
                    return false;

                if (valKind == BurstValueKind.Float && !(mod is EffectModifier_Float))
                    return false;
                if (valKind == BurstValueKind.Color && !(mod is EffectModifier_Color))
                    return false;
                if (valKind == BurstValueKind.Vector3 && !(mod is EffectModifier_Vector3))
                    return false;
            }

            // Pre-validate all managed target references before mutating flat arena lists
            if (kind == BurstIntegratorKind.MaterialFloat)
            {
                var fi = (EffectFloatIntegrator)integ;
                Renderer[] rends = WaterfallFieldAccess.FloatRenderers(fi);
                Material[] mats = WaterfallFieldAccess.FloatMaterials(fi);
                for (int k = 0; k < instanceCount; k++)
                    if (rends[k] == null || mats[k] == null) return false;
            }
            else if (kind == BurstIntegratorKind.MaterialColor)
            {
                Material[] mats = WaterfallFieldAccess.ColorMaterials((EffectColorIntegrator)integ);
                for (int k = 0; k < instanceCount; k++)
                    if (mats[k] == null) return false;
            }
            else if (kind == BurstIntegratorKind.TransformScale
                || kind == BurstIntegratorKind.TransformPosition
                || kind == BurstIntegratorKind.TransformRotation)
            {
                List<Transform> xforms = WaterfallFieldAccess.IntegratorXforms(integ);
                for (int k = 0; k < instanceCount; k++)
                    if (xforms[k] == null) return false;
            }
            else if (kind == BurstIntegratorKind.LightIntensity
                || kind == BurstIntegratorKind.LightRange
                || kind == BurstIntegratorKind.LightSpotAngle)
            {
                Light[] lights = WaterfallFieldAccess.LightFloatLights((EffectLightFloatIntegrator)integ);
                for (int k = 0; k < instanceCount; k++)
                    if (lights[k] == null) return false;
            }
            else
            {
                Light[] lights = WaterfallFieldAccess.LightColorLights((EffectLightColorIntegrator)integ);
                for (int k = 0; k < instanceCount; k++)
                    if (lights[k] == null) return false;
            }

            // Commit target handles, initial values, last values, and enabled states
            int targetOffset = targetHandles.Count;
            int initOffset = initialVals.Count;
            int lastOffset = lastVals.Count;
            int enabledOffset = enabledStates.Count;

            if (kind == BurstIntegratorKind.MaterialFloat)
            {
                var fi = (EffectFloatIntegrator)integ;
                int propId = WaterfallFieldAccess.FloatPropId(fi);
                Renderer[] rends = WaterfallFieldAccess.FloatRenderers(fi);
                Material[] mats = WaterfallFieldAccess.FloatMaterials(fi);
                float[] inits = WaterfallFieldAccess.FloatInitValues(fi);
                float[] lasts = WaterfallFieldAccess.FloatLastValues(fi);

                for (int k = 0; k < instanceCount; k++)
                {
                    Renderer rend = rends[k];
                    Material mat = mats[k];
                    if (rend == null || mat == null) return false;
                    targetHandles.Add(new TargetHandle { Material = mat, Renderer = rend, PropertyId = propId });
                    initialVals.Add(new float4(inits[k], 0f, 0f, 0f));
                    float lastV = (lasts != null && k < lasts.Length) ? lasts[k] : inits[k];
                    lastVals.Add(new float4(lastV, 0f, 0f, 0f));
                    enabledStates.Add(rend.enabled ? (byte)1 : (byte)0);
                }
            }
            else if (kind == BurstIntegratorKind.MaterialColor)
            {
                var ci = (EffectColorIntegrator)integ;
                int propId = WaterfallFieldAccess.ColorPropId(ci);
                Material[] mats = WaterfallFieldAccess.ColorMaterials(ci);
                Color[] inits = WaterfallFieldAccess.ColorInitValues(ci);

                for (int k = 0; k < instanceCount; k++)
                {
                    Material mat = mats[k];
                    if (mat == null) return false;
                    targetHandles.Add(new TargetHandle { Material = mat, PropertyId = propId });
                    Color c = inits[k];
                    initialVals.Add(new float4(c.r, c.g, c.b, c.a));
                    lastVals.Add(new float4(c.r, c.g, c.b, c.a));
                }
            }
            else if (kind == BurstIntegratorKind.TransformScale
                || kind == BurstIntegratorKind.TransformPosition
                || kind == BurstIntegratorKind.TransformRotation)
            {
                List<Transform> xforms = WaterfallFieldAccess.IntegratorXforms(integ);
                Vector3[] inits = WaterfallFieldAccess.Vector3InitValues((EffectIntegratorTyped<Vector3>)integ);

                for (int k = 0; k < instanceCount; k++)
                {
                    Transform tf = xforms[k];
                    if (tf == null) return false;
                    targetHandles.Add(new TargetHandle { Transform = tf });
                    Vector3 v = inits[k];
                    initialVals.Add(new float4(v.x, v.y, v.z, 0f));
                    lastVals.Add(new float4(v.x, v.y, v.z, 0f));
                }
            }
            else if (kind == BurstIntegratorKind.LightIntensity
                || kind == BurstIntegratorKind.LightRange
                || kind == BurstIntegratorKind.LightSpotAngle)
            {
                var lfi = (EffectLightFloatIntegrator)integ;
                Light[] lights = WaterfallFieldAccess.LightFloatLights(lfi);
                float[] inits = WaterfallFieldAccess.FloatInitValues(lfi);

                for (int k = 0; k < instanceCount; k++)
                {
                    Light light = lights[k];
                    if (light == null) return false;
                    targetHandles.Add(new TargetHandle { Light = light });
                    initialVals.Add(new float4(inits[k], 0f, 0f, 0f));
                    lastVals.Add(new float4(inits[k], 0f, 0f, 0f));
                    if (integ.testIntensity)
                        enabledStates.Add(light.enabled ? (byte)1 : (byte)0);
                }
            }
            else
            {
                // LightColor
                var lci = (EffectLightColorIntegrator)integ;
                Light[] lights = WaterfallFieldAccess.LightColorLights(lci);
                Color[] inits = WaterfallFieldAccess.ColorInitValues(lci);

                for (int k = 0; k < instanceCount; k++)
                {
                    Light light = lights[k];
                    if (light == null) return false;
                    targetHandles.Add(new TargetHandle { Light = light });
                    Color c = inits[k];
                    initialVals.Add(new float4(c.r, c.g, c.b, c.a));
                    lastVals.Add(new float4(c.r, c.g, c.b, c.a));
                }
            }

            // Compile modifiers for this integrator
            int modStart = modifierDescs.Count;
            for (int m = 0; m < mods.Count; m++)
            {
                EffectModifier mod = mods[m];
                int ctrlOff = ctrlOffsetMap[mod.Controller];
                int ctrlCnt = ctrlCountMap[mod.Controller];
                byte perInstance = (ctrlCnt > 1 && instanceCount > 1) ? (byte)1 : (byte)0;

                int rndOff = 0;
                byte useRnd = 0;
                if (mod.useRandomness)
                {
                    WaterfallController rc = WaterfallFieldAccess.ModifierRandomController(mod);
                    if (rc != null && ctrlOffsetMap.TryGetValue(rc, out int foundRndOff))
                    {
                        rndOff = foundRndOff;
                        useRnd = 1;
                    }
                }

                int c0 = -1, c1 = -1, c2 = -1, c3 = -1;
                if (mod is EffectModifier_Float mf)
                {
                    c0 = AddCurve(mf.curve, curveHeaders, curveRanges);
                }
                else if (mod is EffectModifier_Color mc)
                {
                    c0 = AddCurve(mc.rCurve, curveHeaders, curveRanges);
                    c1 = AddCurve(mc.gCurve, curveHeaders, curveRanges);
                    c2 = AddCurve(mc.bCurve, curveHeaders, curveRanges);
                    c3 = AddCurve(mc.aCurve, curveHeaders, curveRanges);
                }
                else if (mod is EffectModifier_Vector3 mv)
                {
                    c0 = AddCurve(mv.xCurve, curveHeaders, curveRanges);
                    c1 = AddCurve(mv.yCurve, curveHeaders, curveRanges);
                    c2 = AddCurve(mv.zCurve, curveHeaders, curveRanges);
                }

                int cacheOff = modCachedOutputs.Count;
                int cacheSlots = perInstance != 0 ? instanceCount : 1;
                for (int s = 0; s < cacheSlots; s++)
                    modCachedOutputs.Add(float4.zero);

                modifierDescs.Add(new BurstModifierDesc
                {
                    Curve0 = c0,
                    Curve1 = c1,
                    Curve2 = c2,
                    Curve3 = c3,
                    ControllerValueOffset = ctrlOff,
                    ControllerValueCount = ctrlCnt,
                    RandomValueOffset = rndOff,
                    RandomnessScale = mod.randomnessScale,
                    PrimaryControllerMask = mod.Controller.mask,
                    CachedOutputOffset = cacheOff,
                    Mode = MapMode(mod.effectMode),
                    ValueKind = (byte)valKind,
                    UseRandomness = useRnd,
                    PerInstanceCache = perInstance
                });
            }

            integratorDescs.Add(new BurstIntegratorDesc
            {
                EffectIndex = fxIndex,
                TransformGroupId = transformGroupId,
                ModStart = modStart,
                ModCount = modifierDescs.Count - modStart,
                InstanceCount = instanceCount,
                TargetHandleOffset = targetOffset,
                InitialValueOffset = initOffset,
                LastValueOffset = lastOffset,
                EnabledStateOffset = enabledOffset,
                UsedControllerMask = WaterfallFieldAccess.IntegratorUsedControllerMask(integ),
                LightScaleX = lightScaleX,
                Kind = (byte)kind,
                TestIntensity = integ.testIntensity ? (byte)1 : (byte)0,
                HasRandoms = WaterfallFieldAccess.IntegratorHasRandoms(integ) ? (byte)1 : (byte)0,
                HasAppliedOnce = 0,
                Active = integ.active ? (byte)1 : (byte)0
            });

            potentialWrites += instanceCount;
            return true;
        }

        private static byte MapMode(EffectModifierMode mode)
        {
            switch (mode)
            {
                case EffectModifierMode.REPLACE: return (byte)BurstModifierMode.Replace;
                case EffectModifierMode.ADD: return (byte)BurstModifierMode.Add;
                case EffectModifierMode.SUBTRACT: return (byte)BurstModifierMode.Subtract;
                case EffectModifierMode.MULTIPLY: return (byte)BurstModifierMode.Multiply;
                default: return (byte)BurstModifierMode.Replace;
            }
        }

        private static int GetOrAddTransformGroup(Dictionary<string, int> map, string transformName, ref int nextId)
        {
            string key = transformName ?? string.Empty;
            if (!map.TryGetValue(key, out int id))
            {
                id = nextId++;
                map[key] = id;
            }
            return id;
        }

        private static int AddCurve(
            FastFloatCurve curve,
            List<BurstCurveHeader> headers,
            List<BurstCurveRange> ranges)
        {
            int idx = headers.Count;
            if (curve == null || curve.KeyCount == 0)
            {
                headers.Add(new BurstCurveHeader
                {
                    RangeOffset = 0,
                    RangeCount = 0,
                    FirstTime = float.PositiveInfinity,
                    LastTime = float.NegativeInfinity,
                    FirstValue = 0f,
                    LastValue = 0f
                });
                return idx;
            }

            // Force FastFloatCurve.Compile() + AdjustTangents() so keys are sorted with final tangents
            float firstTime = curve.FirstTime;
            float lastTime = curve.LastTime;
            float firstVal = curve.FirstValue;
            float lastVal = curve.LastValue;
            int keyCount = curve.KeyCount;

            if (keyCount < 2)
            {
                headers.Add(new BurstCurveHeader
                {
                    RangeOffset = 0,
                    RangeCount = 0,
                    FirstTime = float.PositiveInfinity,
                    LastTime = float.NegativeInfinity,
                    FirstValue = firstVal,
                    LastValue = firstVal
                });
                return idx;
            }

            int rangeOffset = ranges.Count;
            int segCount = keyCount - 1;
            for (int i = 0; i < segCount; i++)
            {
                FastFloatCurve.Key k0 = curve[i];
                FastFloatCurve.Key k1 = curve[i + 1];
                ranges.Add(PlumeBurstMath.ComputeRangePolynomial(
                    k0.time, k0.value, k0.outTangent,
                    k1.time, k1.value, k1.inTangent));
            }

            headers.Add(new BurstCurveHeader
            {
                RangeOffset = rangeOffset,
                RangeCount = segCount,
                FirstTime = firstTime,
                LastTime = lastTime,
                FirstValue = firstVal,
                LastValue = lastVal
            });
            return idx;
        }

        private static NativeArray<T> CreateNative<T>(List<T> list) where T : struct
        {
            int count = list.Count;
            var arr = new NativeArray<T>(Math.Max(1, count), Allocator.Persistent);
            for (int i = 0; i < count; i++)
                arr[i] = list[i];
            return arr;
        }

        public void DisposeNative()
        {
            DisposeIfCreated(ref Modules);
            DisposeIfCreated(ref CurveHeaders);
            DisposeIfCreated(ref CurveRanges);
            DisposeIfCreated(ref RandomControllers);
            DisposeIfCreated(ref Modifiers);
            DisposeIfCreated(ref Integrators);
            DisposeIfCreated(ref UvScrolls);
            DisposeIfCreated(ref ControllerValues);
            DisposeIfCreated(ref ModCachedOutputs);
            DisposeIfCreated(ref InitialValues);
            DisposeIfCreated(ref LastValues);
            DisposeIfCreated(ref EnabledStates);
            DisposeIfCreated(ref UvStates);
            DisposeIfCreated(ref EffectVisibleFlags);
            DisposeIfCreated(ref DisabledGroupFlags);
            DisposeIfCreated(ref FrameInputs);
            DisposeIfCreated(ref FrameOutputs);
            DisposeIfCreated(ref DirtyWrites);

            RuntimeModules = Array.Empty<CompiledModuleRuntime>();
            TargetHandles = Array.Empty<TargetHandle>();
            CurveCount = 0;
            IntegratorCount = 0;
            FallbackIntegratorCount = 0;
            IsCompiled = false;
        }

        private static void DisposeIfCreated<T>(ref NativeArray<T> array) where T : struct
        {
            if (array.IsCreated)
                array.Dispose();
            array = default;
        }

        public void Dispose()
        {
            DisposeNative();
        }
    }
}
