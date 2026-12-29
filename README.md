# MoarPlumes

**KSPBurst LLVM-12 AVX2 CPU optimization companion for `Waterfall v0.11+` in Kerbal Space Program 1.12.5.**

`MoarPlumes` reduces `Waterfall`'s per-frame CPU overhead across both everyday craft and massive multi-engine rockets (9–33+ engines + RCS clusters) without altering visual fidelity, breaking the in-game Waterfall Editor, or colliding with `KerbalOverEngineering` (KOE), `WaterfallTaaFix`, or `RcsFxLimiter`.

## Four Optimization Pillars

1. **Single-Call Global KSPBurst AVX2 Batch Kernel (`MoarPlumes.Burst.dll`)**
   - Flattens every `FastFloatCurve` cubic polynomial, `RandomnessController` (`random` & `perlin`), `EffectModifier` (`Float`, `Color`, `Vector3`), `EffectIntegrator` (`MaterialFloat`, `MaterialColor`, `Scale`, `Position`, `Rotation`, `LightFloat`, `LightColor`), and `EffectUVScrollModifier` into persistent `NativeArray` arenas.
   - Evaluates **all active engines in the Flight scene in a single native LLVM-12 AVX2 call** with **0 bytes GC** per frame and automatic managed C# fallback.
2. **True Sleep (Zero Idle Orbit Cost)**
   - Fixes `Waterfall`'s `RandomnessController` keeping shut-down engines awake every frame in orbit.
   - When an engine's renderers/lights are off and no real controller (`Throttle`, `RCS`, `AtmosphereDepth`, etc.) moved, `MoarPlumes` skips all randomness, curve evaluation, UV scroll, and camera sorting (~0.00 ms/frame) while waking instantaneously on frame 0 when thrust/RCS changes.
3. **Dirty-Checked Unity Writes & Cached RenderQueue Sorting**
   - Applies epsilon dirty-checking (`1e-4f`) to `SetFloat`, `SetColor`, `localScale`, `localPosition`, `localEulerAngles`, `Light.*`, and `SetTextureOffset(int propertyId, ...)` (eliminating string lookups in `EffectUVScrollModifier`).
   - Replaces per-frame `renderer.material`, `HasProperty(_Intensity)`, and redundant `material.renderQueue` writes in `SetupRenderersForCamera()` with pre-cached tables while keeping exact queue values for `WaterfallTaaFix`.
4. **Adaptive Distance & Frustum LOD**
   - Keeps near-camera and active-vessel plumes at full frame rate while smoothly reducing update cadence for distant separated stages (e.g., RSS boosters) and off-screen vessels, with time-compensated UV scrolling.

## Compatibility

- **KSP 1.12.5**, **Waterfall 0.11.0+**, **000_KSPBurst 1.7.4+**, **000_Harmony 2.2.1+**.
- **KerbalOverEngineering (KOE):** 100% conflict-free — never transpiles KOE-patched `WaterfallEffect.UpdateIntegratorArray*`, `EffectFloatIntegrator.Apply`, `EffectIntegrator_Float/Vector3.Update`, or `InitializeEffect` material ownership hooks.
- **WaterfallTaaFix:** Preserves `ModuleWaterfallFX.allRenderers` enabled states and exact `material.renderQueue` ordering.
- **RcsFxLimiter:** Preserves `RCSController.UpdateInternal()` execution path.
- **In-Game Waterfall Editor:** Automatically detects `UIBaseWindow.showWindow`, pauses Burst cleanly during live edits, and recompiles the arena when closed.

## Controls & Telemetry

- Press **`Alt + Shift + W`** (or click the Flight toolbar icon) to open the diagnostics & live A/B benchmark overlay.
- Toggle **MoarPlumes ON / Stock Waterfall** live to measure real `µs/frame` speedup on your exact craft. When closed, `Stopwatch` sampling is completely disabled (**0.00 ms** telemetry overhead).
