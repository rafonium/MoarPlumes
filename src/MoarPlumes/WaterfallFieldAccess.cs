using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Waterfall;
using Waterfall.UI;

namespace MoarPlumes
{
    /// <summary>
    /// Cached zero-GC IL FieldRef &amp; method delegate accessors for Waterfall v0.11+ private/protected members.
    /// Verified once at startup; fails safe if Waterfall's internal layout ever changes.
    /// </summary>
    internal static class WaterfallFieldAccess
    {
        public static bool IsReady { get; private set; }
        public static string FailureReason { get; private set; }

        // ModuleWaterfallFX fields & methods
        public static AccessTools.FieldRef<ModuleWaterfallFX, List<WaterfallController>> ModuleAllControllers;
        public static AccessTools.FieldRef<ModuleWaterfallFX, List<WaterfallEffect>> ModuleActiveFX;
        public static AccessTools.FieldRef<ModuleWaterfallFX, Renderer[]> ModuleAllRenderers;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleRefreshRenderers;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleDynamicSortRenderers;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleHasAdditiveShaders;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleHasAlphaBlendedShaders;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleIsHDR;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleIsAwake;
        public static AccessTools.FieldRef<ModuleWaterfallFX, ulong> ModuleAwakeControllerMask;
        public static AccessTools.FieldRef<ModuleWaterfallFX, bool> ModuleStarted;
        private static AccessTools.FieldRef<int> _modulesWithAlphaBlendedShaders;
        private static Action<ModuleWaterfallFX> _gatherRenderers;
        private static Action<ModuleWaterfallFX, Camera> _setupRenderersForCamera;

        // WaterfallEffect fields
        public static AccessTools.FieldRef<WaterfallEffect, bool> EffectVisible;
        public static AccessTools.FieldRef<WaterfallEffect, List<Renderer>> EffectRenderers;
        public static AccessTools.FieldRef<WaterfallEffect, List<Material>> EffectRendererMaterials;
        public static AccessTools.FieldRef<WaterfallEffect, List<DirectModifier>> EffectDirectModifiers;

        // EffectIntegrator & concrete subclass fields
        public static AccessTools.FieldRef<EffectIntegrator, List<Transform>> IntegratorXforms;
        public static AccessTools.FieldRef<EffectIntegrator, ulong> IntegratorUsedControllerMask;
        public static AccessTools.FieldRef<EffectIntegrator, bool> IntegratorHasRandoms;

        public static AccessTools.FieldRef<EffectIntegratorTyped<float>, float[]> FloatInitValues;
        public static AccessTools.FieldRef<EffectIntegratorTyped<Color>, Color[]> ColorInitValues;
        public static AccessTools.FieldRef<EffectIntegratorTyped<Vector3>, Vector3[]> Vector3InitValues;

        public static AccessTools.FieldRef<EffectFloatIntegrator, int> FloatPropId;
        public static AccessTools.FieldRef<EffectFloatIntegrator, Renderer[]> FloatRenderers;
        public static AccessTools.FieldRef<EffectFloatIntegrator, Material[]> FloatMaterials;
        public static AccessTools.FieldRef<EffectFloatIntegrator, float[]> FloatLastValues;

        public static AccessTools.FieldRef<EffectColorIntegrator, int> ColorPropId;
        public static AccessTools.FieldRef<EffectColorIntegrator, Material[]> ColorMaterials;

        public static AccessTools.FieldRef<EffectLightFloatIntegrator, Light[]> LightFloatLights;
        public static AccessTools.FieldRef<EffectLightColorIntegrator, Light[]> LightColorLights;

        // EffectModifier & UVScroll fields
        public static AccessTools.FieldRef<EffectModifier, WaterfallController> ModifierRandomController;
        public static AccessTools.FieldRef<EffectUVScrollModifier, Material[]> UvScrollMaterials;

        // RandomnessController fields
        public static AccessTools.FieldRef<RandomnessController, float> RandomSpeedX;
        public static AccessTools.FieldRef<RandomnessController, float> RandomSpeedY;

        public static bool Initialize()
        {
            if (IsReady)
                return true;

            try
            {
                ModuleAllControllers = AccessTools.FieldRefAccess<ModuleWaterfallFX, List<WaterfallController>>("allControllers");
                ModuleActiveFX = AccessTools.FieldRefAccess<ModuleWaterfallFX, List<WaterfallEffect>>("activeFX");
                ModuleAllRenderers = AccessTools.FieldRefAccess<ModuleWaterfallFX, Renderer[]>("allRenderers");
                ModuleRefreshRenderers = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("refreshRenderers");
                ModuleDynamicSortRenderers = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("dynamicSortRenderers");
                ModuleHasAdditiveShaders = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("hasAdditiveShaders");
                ModuleHasAlphaBlendedShaders = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("_hasAlphaBlendedShaders");
                ModuleIsHDR = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("isHDR");
                ModuleIsAwake = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("isAwake");
                ModuleAwakeControllerMask = AccessTools.FieldRefAccess<ModuleWaterfallFX, ulong>("awakeControllerMask");
                ModuleStarted = AccessTools.FieldRefAccess<ModuleWaterfallFX, bool>("started");

                FieldInfo alphaStaticField = AccessTools.Field(typeof(ModuleWaterfallFX), "x_modulesWithAlphaBlendedShaders");
                if (alphaStaticField == null)
                    throw new MissingFieldException(nameof(ModuleWaterfallFX), "x_modulesWithAlphaBlendedShaders");
                _modulesWithAlphaBlendedShaders = AccessTools.StaticFieldRefAccess<int>(alphaStaticField);

                MethodInfo gatherMethod = AccessTools.Method(typeof(ModuleWaterfallFX), "GatherRenderers", Type.EmptyTypes);
                if (gatherMethod == null)
                    throw new MissingMethodException(nameof(ModuleWaterfallFX), "GatherRenderers");
                _gatherRenderers = (Action<ModuleWaterfallFX>)Delegate.CreateDelegate(typeof(Action<ModuleWaterfallFX>), gatherMethod);

                MethodInfo setupCamMethod = AccessTools.Method(typeof(ModuleWaterfallFX), "SetupRenderersForCamera", new[] { typeof(Camera) });
                if (setupCamMethod == null)
                    throw new MissingMethodException(nameof(ModuleWaterfallFX), "SetupRenderersForCamera");
                _setupRenderersForCamera = (Action<ModuleWaterfallFX, Camera>)Delegate.CreateDelegate(typeof(Action<ModuleWaterfallFX, Camera>), setupCamMethod);

                EffectVisible = AccessTools.FieldRefAccess<WaterfallEffect, bool>("effectVisible");
                EffectRenderers = AccessTools.FieldRefAccess<WaterfallEffect, List<Renderer>>("effectRenderers");
                EffectRendererMaterials = AccessTools.FieldRefAccess<WaterfallEffect, List<Material>>("effectRendererMaterials");
                EffectDirectModifiers = AccessTools.FieldRefAccess<WaterfallEffect, List<DirectModifier>>("directModifiers");

                IntegratorXforms = AccessTools.FieldRefAccess<EffectIntegrator, List<Transform>>("xforms");
                IntegratorUsedControllerMask = AccessTools.FieldRefAccess<EffectIntegrator, ulong>("usedControllerMask");
                IntegratorHasRandoms = AccessTools.FieldRefAccess<EffectIntegrator, bool>("hasRandoms");

                FloatInitValues = AccessTools.FieldRefAccess<EffectIntegratorTyped<float>, float[]>("initialValues");
                ColorInitValues = AccessTools.FieldRefAccess<EffectIntegratorTyped<Color>, Color[]>("initialValues");
                Vector3InitValues = AccessTools.FieldRefAccess<EffectIntegratorTyped<Vector3>, Vector3[]>("initialValues");

                FloatPropId = AccessTools.FieldRefAccess<EffectFloatIntegrator, int>("floatPropertyID");
                FloatRenderers = AccessTools.FieldRefAccess<EffectFloatIntegrator, Renderer[]>("renderers");
                FloatMaterials = AccessTools.FieldRefAccess<EffectFloatIntegrator, Material[]>("materials");
                FloatLastValues = AccessTools.FieldRefAccess<EffectFloatIntegrator, float[]>("lastValues");

                ColorPropId = AccessTools.FieldRefAccess<EffectColorIntegrator, int>("colorPropertyID");
                ColorMaterials = AccessTools.FieldRefAccess<EffectColorIntegrator, Material[]>("m");

                LightFloatLights = AccessTools.FieldRefAccess<EffectLightFloatIntegrator, Light[]>("l");
                LightColorLights = AccessTools.FieldRefAccess<EffectLightColorIntegrator, Light[]>("l");

                ModifierRandomController = AccessTools.FieldRefAccess<EffectModifier, WaterfallController>("randomController");
                UvScrollMaterials = AccessTools.FieldRefAccess<EffectUVScrollModifier, Material[]>("m");

                RandomSpeedX = AccessTools.FieldRefAccess<RandomnessController, float>("speedX");
                RandomSpeedY = AccessTools.FieldRefAccess<RandomnessController, float>("speedY");

                IsReady = true;
                FailureReason = null;
                return true;
            }
            catch (Exception ex)
            {
                IsReady = false;
                FailureReason = ex.ToString();
                Debug.LogError("[MoarPlumes] WaterfallFieldAccess initialization failed (failing safe to stock Waterfall): " + ex);
                return false;
            }
        }

        public static int GetModulesWithAlphaBlendedShaders() => _modulesWithAlphaBlendedShaders();

        public static void InvokeGatherRenderers(ModuleWaterfallFX module) => _gatherRenderers(module);

        public static void InvokeSetupRenderersForCamera(ModuleWaterfallFX module, Camera camera) => _setupRenderersForCamera(module, camera);

        public static bool IsWaterfallEditorOpen() => UIBaseWindow.showWindow;
    }
}
