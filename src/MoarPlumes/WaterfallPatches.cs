using System;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Waterfall;
using Debug = UnityEngine.Debug;

namespace MoarPlumes
{
    /// <summary>
    /// Surgical, 100% KOE-compatible Harmony hooks for Waterfall v0.11+.
    /// NEVER transpiles or collides with KOE's WaterfallMaterialBatchRuntime hooks
    /// (UpdateIntegratorArray*, EffectFloatIntegrator.Apply, EffectIntegrator_Float/Vector3.Update,
    /// or InitializeEffect material lifetime hooks).
    /// </summary>
    internal static class WaterfallPatches
    {
        public const string HarmonyId = "rafonium.MoarPlumes";

        private static Harmony _harmony;
        private static PlumeBatchManager _manager;
        private static MoarPlumesStats _stats;
        private static bool _patched;

        public static bool IsPatched => _patched;

        public static bool Install(PlumeBatchManager manager, MoarPlumesStats stats)
        {
            if (_patched)
                return true;

            _manager = manager;
            _stats = stats;

            try
            {
                _harmony = new Harmony(HarmonyId);

                // Hot path: ModuleWaterfallFX.LateUpdate (KOE does NOT patch this method)
                MethodInfo lateUpdate = AccessTools.DeclaredMethod(typeof(ModuleWaterfallFX), "LateUpdate", Type.EmptyTypes);
                if (lateUpdate == null)
                    throw new MissingMethodException(nameof(ModuleWaterfallFX), "LateUpdate");

                _harmony.Patch(
                    lateUpdate,
                    prefix: new HarmonyMethod(typeof(WaterfallPatches), nameof(LateUpdate_Prefix)),
                    postfix: new HarmonyMethod(typeof(WaterfallPatches), nameof(LateUpdate_Postfix)));

                // External wakeup hook: SetControllerValue
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "SetControllerValue", new[] { typeof(string), typeof(float) }, nameof(SetControllerValue_Postfix));

                // Cold structural lifecycle hooks (0 hot-path cost)
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "OnDestroy", Type.EmptyTypes, nameof(ModuleOnDestroy_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "Initialize", Type.EmptyTypes, nameof(ModuleStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "InitializeEffects", Type.EmptyTypes, nameof(ModuleStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "AddEffect", new[] { typeof(WaterfallEffect) }, nameof(ModuleStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "RemoveEffect", new[] { typeof(WaterfallEffect) }, nameof(ModuleStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "AddController", new[] { typeof(WaterfallController) }, nameof(ModuleStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(ModuleWaterfallFX), "RemoveController", new[] { typeof(WaterfallController) }, nameof(ModuleStructureChanged_Postfix));

                PatchPostfixIfPresent(typeof(WaterfallEffect), "AddModifier", new[] { typeof(EffectModifier) }, nameof(EffectStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(WaterfallEffect), "RemoveModifier", new[] { typeof(EffectModifier) }, nameof(EffectStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(WaterfallEffect), "ModifierParameterChange", new[] { typeof(EffectModifier) }, nameof(EffectStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(WaterfallEffect), "MoveModifierFromTo", new[] { typeof(int), typeof(int) }, nameof(EffectStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(WaterfallEffect), "ApplyTemplateOffsets", new[] { typeof(Vector3), typeof(Vector3), typeof(Vector3) }, nameof(EffectStructureChanged_Postfix));
                PatchPostfixIfPresent(typeof(WaterfallEffect), "SetEnabled", new[] { typeof(bool) }, nameof(EffectSetEnabled_Postfix));

                _patched = true;
                Debug.Log("[MoarPlumes] Installed KOE-safe Harmony hooks on Waterfall.ModuleWaterfallFX and WaterfallEffect.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[MoarPlumes] Failed to install Harmony hooks, rolling back cleanly: " + ex);
                Uninstall();
                return false;
            }
        }

        public static void Uninstall()
        {
            if (_harmony != null)
            {
                try
                {
                    _harmony.UnpatchAll(HarmonyId);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[MoarPlumes] Error unpatching Harmony: " + ex.Message);
                }
                _harmony = null;
            }
            _patched = false;
        }

        private static void PatchPostfixIfPresent(Type type, string methodName, Type[] parameters, string postfixName)
        {
            MethodInfo target = AccessTools.DeclaredMethod(type, methodName, parameters);
            if (target == null)
            {
                Debug.LogWarning($"[MoarPlumes] Optional hook target {type.Name}.{methodName} not found; skipping.");
                return;
            }

            _harmony.Patch(target, postfix: new HarmonyMethod(typeof(WaterfallPatches), postfixName));
        }

        private static bool LateUpdate_Prefix(ModuleWaterfallFX __instance, out long __state)
        {
            __state = 0L;
            PlumeBatchManager mgr = _manager;
            if (mgr == null)
                return true;

            if (mgr.TryClaimModuleForFrame(__instance))
                return false;

            // Stock fallback / A-B benchmark path: only sample Stopwatch when overlay is open (0 idle syscalls)
            MoarPlumesStats st = _stats;
            if (st != null && st.MeasureTimings)
                __state = Stopwatch.GetTimestamp();

            return true;
        }

        private static void LateUpdate_Postfix(long __state)
        {
            if (__state != 0L && _stats != null)
            {
                long elapsed = Stopwatch.GetTimestamp() - __state;
                _stats.AccumulateStockModuleTicks(Time.frameCount, elapsed);
            }
        }

        private static void SetControllerValue_Postfix(ModuleWaterfallFX __instance, string controllerID)
        {
            _manager?.NotifyExternalControllerSet(__instance, controllerID);
        }

        private static void ModuleOnDestroy_Postfix(ModuleWaterfallFX __instance)
        {
            _manager?.UnregisterModule(__instance);
        }

        private static void ModuleStructureChanged_Postfix(ModuleWaterfallFX __instance)
        {
            _manager?.MarkModuleStructureDirty(__instance);
        }

        private static void EffectStructureChanged_Postfix(WaterfallEffect __instance)
        {
            if (__instance?.parentModule != null)
                _manager?.MarkModuleStructureDirty(__instance.parentModule);
        }

        private static void EffectSetEnabled_Postfix(WaterfallEffect __instance)
        {
            _manager?.NotifyEffectVisibilityChanged(__instance);
        }
    }
}
