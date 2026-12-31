<div align="center">

<h1>MoarPlumes</h1>

<p>KSPBurst LLVM-12 AVX2 CPU optimization companion for Waterfall v0.11+ in Kerbal Space Program 1.12.5 with single-call global curve and randomness evaluation, True Sleep for shut-down engines, dirty-checked Unity writes, cached render-queue sorting, and adaptive distance and frustum LOD.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-0.1.0-0284c7?style=flat-square" alt="Version 0.1.0">
  <img src="https://img.shields.io/badge/.NET-4.8%20%2F%204.7.2-1e293b?style=flat-square" alt=".NET 4.8 and 4.7.2">
  <img src="https://img.shields.io/badge/Waterfall-0.11%2B-334155?style=flat-square" alt="Waterfall 0.11+">
  <img src="https://img.shields.io/badge/KSPBurst-3%20AVX2%20Kernels-0284c7?style=flat-square" alt="3 KSPBurst AVX2 kernels">
  <img src="https://img.shields.io/badge/tests-10%2F10%20pass-15803d?style=flat-square" alt="10 tests passing">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

<p>
  <a href="#overview">Overview</a> |
  <a href="#four-optimization-pillars">Four pillars</a> |
  <a href="#architecture-and-koe-safety">Architecture and KOE</a> |
  <a href="#diagnostics-overlay-and-configuration">Overlay and config</a> |
  <a href="#offline-verification-suite">Tests</a> |
  <a href="#installation">Installation</a> |
  <a href="#building-from-source">Build</a>
</p>

</div>

## Overview

Waterfall evaluates every effect controller, cubic `FastFloatCurve`, `RandomnessController`, material integrator, light integrator, UV scroll modifier, and camera render-queue sort individually in managed C# inside `ModuleWaterfallFX.LateUpdate`. On single-engine craft that cost is modest, but on multi-engine RSS boosters carrying `9` to `33` engines plus RCS clusters, per-frame Waterfall CPU time climbs fast even when upper stages are shut down.

MoarPlumes compiles active `ModuleWaterfallFX` instances into flat unmanaged `NativeArray` arenas and executes one coalesced `KSPBurst` LLVM-12 AVX2 batch pass per frame while keeping 100% visual parity and full compatibility with `KerbalOverEngineering` `KOE`, `WaterfallTaaFix`, `RcsFxLimiter`, and the in-game Waterfall Editor.

| Property | Value |
|---|---|
| Target game | Kerbal Space Program 1.12.5 |
| Runtime frameworks | `MoarPlumes.dll` on `.NET 4.8` matching Waterfall `0.11`, `MoarPlumes.Burst.dll` on `.NET 4.7.2` |
| Required dependencies | `Waterfall` `0.11.0+`, `000_KSPBurst` `1.7.4+`, `000_Harmony` |
| Harmony ID | `rafonium.MoarPlumes` |
| Burst kernel assembly | `MoarPlumes.Burst.dll` registered via `GameData/MoarPlumes/KSPBurst.cfg` |
| Diagnostics hotkey | `Alt+Shift+W` toggles live A/B benchmark overlay |
| Steady-state GC | `0 B/frame` in steady flight, `0` `Stopwatch` syscalls when overlay is closed |

## Four optimization pillars

```mermaid
flowchart LR
    Mods[All Flight ModuleWaterfallFX] --> Sleep[1. True Sleep\nSkip idle modules when non-random controllers are zero]
    Sleep --> LOD[2. Adaptive Distance and Frustum LOD\n250 m / 800 m / 2500 m + 40 m frustum sphere]
    LOD --> Burst[3. Single-Call KSPBurst AVX2 Batch\nCurves, Xorshift32, Perlin cnoise, Integrators, UV Scroll]
    Burst --> Dirty[4. Epsilon 1e-4 Dirty Writes and Cached RenderQueues\nSkip unchanged Unity material, transform, and light calls]
```

### 1. Single-call global KSPBurst AVX2 batch

`PlumeBatchCompiler` flattens every `FastFloatCurve` Hermite cubic polynomial, `RandomnessController`, modifier, integrator, and `EffectUVScrollModifier` into persistent `NativeArray` buffers recompiled only on vessel spawn, vessel modification, staging, part death, or Waterfall Editor close.

`MoarPlumes.Burst.dll` runs `3` `[BurstCompile]` Cdecl kernels named `EvaluateModulesBatchImpl`, `EvaluateCurvesBatchImpl`, and `ComputeRenderQueuesBatchImpl`:
- **Hermite polynomial curves.** Evaluates double-precision `d + t * (c + t * (b + t * a))` matching `FastFloatCurve.ComputeRangePolynomial` including `Infinity` step tangents, with zero loop iterations for constant 0-key and 1-key curves.
- **Native randomness.** Computes Xorshift32 PRNG and `Unity.Mathematics.noise.cnoise` Perlin noise directly inside Burst with zero Unity P/Invoke.
- **Compiled integrators and UV scroll.** Evaluates `EffectFloatIntegrator`, `EffectColorIntegrator`, `EffectScaleIntegrator`, `EffectPositionIntegrator`, `EffectRotationIntegrator`, `EffectLightFloatIntegrator` for `Intensity`, `Range`, and `SpotAngle`, `EffectLightColorIntegrator`, and `EffectUVScrollModifier` using pre-resolved `Shader.PropertyToID` integers. Unsupported integrators such as `ParticleSystem` or third-party subclasses and non-UV-scroll direct modifiers fall back to the main thread with Burst random values synced back.

### 2. True Sleep for shut-down engines

Stock `RandomnessController` ticks every frame even on shut-down stages and keeps effects awake. MoarPlumes samples non-random controllers first to preserve `RcsFxLimiter` and custom controllers. When `!AnyVisible && !AlwaysVisible && !NeedsFirstEval` and no non-random controller moved, the module skips randomness, Burst math, Unity writes, and render-queue sorting at roughly `0.00 ms/frame`. Modules without intensity-test integrators or driven purely by randomness are flagged `AlwaysVisible` so they never sleep falsely. The instant any controller changes or `SetControllerValue` fires, the 0-to-1 ignition rule sets `awakeMask = ulong.MaxValue` so every integrator refreshes on frame zero.

### 3. Dirty-checked Unity writes and cached render-queue sorting

An epsilon threshold of `0.0001f` gates every `SetFloat`, `SetColor`, `localScale`, `localPosition`, `localEulerAngles`, `Light` property, and `SetTextureOffset` write. `UpdateRenderQueuesCached` caches `Material`, `Transform`, `HasProperty(ShaderPropertyID._Intensity)`, and `LastQueue` per renderer. That removes `renderer.material` allocations, skips sleeping modules, and writes `material.renderQueue` only when the computed queue changes.

### 4. Adaptive distance and frustum LOD

Staggered evaluation cadences (`(frameCount + m) % cadence == 0`) reduce distant and off-screen work while compensating UV scroll `dt` and bypassing LOD immediately on ignition wake, HDR changes, or first evaluation:

| Vessel scope | Distance band | Frustum check | Update cadence |
|---|---|---|---|
| Active vessel | `<= 250 m` | Not required | `1x` every frame |
| Active vessel | `> 250 m` to `800 m` | Not required | `1/2` every 2nd frame |
| Active vessel | `> 800 m` | Not required | `1/4` every 4th frame |
| Non-active vessel | `<= 120 m`, or in frustum `<= 250 m` | `40 m` bounding sphere past `120 m` | `1x` every frame |
| Non-active vessel | In frustum `> 250 m` to `800 m` | Inside camera frustum | `1/2` every 2nd frame |
| Non-active vessel | In frustum `> 800 m` to `2500 m` | Inside camera frustum | `1/4` every 4th frame |
| Non-active vessel | Outside frustum `> 120 m`, or `> 2500 m` | Culled or far | `1/8` every 8th frame |

## Architecture and KOE safety

`WaterfallPatches` hooks only `ModuleWaterfallFX.LateUpdate`, `SetControllerValue`, and cold lifecycle methods `Initialize`, `AddEffect`, `RemoveEffect`, `AddModifier`, `RemoveModifier`, and `OnDestroy`. It never transpiles KOE's `WaterfallEffect.UpdateIntegratorArray*`, `EffectFloatIntegrator.Apply`, `EffectIntegrator_Float.Update`, `EffectIntegrator_Vector3.Update`, or `InitializeEffect` material creation, so it runs without conflict alongside `KerbalOverEngineering`.

- **Startup layout guard.** `WaterfallFieldAccess` verifies every Harmony `FieldRefAccess` and `Delegate.CreateDelegate` binding at startup and aborts patching safely to stock Waterfall if Waterfall's private layout changes.
- **Waterfall Editor auto-pause.** Opening Waterfall's in-game editor (`UIBaseWindow.showWindow`) calls `WakeAllForStockHandback()`, pauses MoarPlumes automatically, and triggers an arena recompile when the editor closes.

## Diagnostics overlay and configuration

Press `Alt+Shift+W` or click the Flight toolbar button to open the `332 x 326` Diagnostics and Live A/B Benchmark window. It displays the active backend `KSPBurst LLVM-12 AVX2` or `Managed C# Fallback`, a master A/B toggle between `MOARPLUMES ON` and `STOCK WATERFALL`, individual toggles for all four pillars, compiled/active/sleeping/LOD module counts, dirty-write and render-queue skip percentages, EMA `us/frame` comparison with live speedup multiplier, `Reset A/B`, and `Recompile Arena`.

Settings persist to `GameData/MoarPlumes/PluginData/MoarPlumes.cfg` under `MOAR_PLUMES_SETTINGS`:

| Key | Default | Range or values | Purpose |
|---|---:|---|---|
| `Enabled` | `true` | `true`, `false` | Master A/B switch. |
| `UseBurstBatch` | `true` | `true`, `false` | Enables KSPBurst AVX2 kernel batching. |
| `TrueSleep` | `true` | `true`, `false` | Enables True Sleep for shut-down modules. |
| `QueueCache` | `true` | `true`, `false` | Enables dirty-checked cached render-queue updates. |
| `DistanceLod` | `true` | `true`, `false` | Enables adaptive distance and frustum LOD. |
| `LodMidDistance` | `250 m` | `50` to `1,500 m` | Threshold for `1/2` cadence. |
| `LodFarDistance` | `800 m` | `Mid+100` to `4,000 m` | Threshold for `1/4` cadence. |
| `LodCullDistance` | `2500 m` | `Far+200` to `10,000 m` | Non-active vessel `1/8` cadence threshold. |

## Offline verification suite

`Tests/MoarPlumes.Tests/Program.cs` executes `10` tests covering:
- Hermite curve parity below `1e-6` across constant, linear, 5-key, and `Infinity` step tangents.
- Modifier modes `Replace`, `Add`, `Subtract`, and `Multiply` on scalar and `float4`.
- `10,000` Xorshift32 and `1,000` Perlin samples for bounds and continuity.
- Intensity culling, 0-to-0.8 ignition wake (`WokeAllControllers = 1`), multi-nozzle independent RCS persistence, cached modifier plus ticking randomness, UV wrap and zero-skip, light integrator scaling, and render-queue parity.
- A 33-engine SuperHeavy stress benchmark running `33` engines by `4` effects by `18` integrators for `2,376` total integrators over `100` steady frames, confirming over `70%` skipped writes and zero buffer overflow.

## Installation

1. Install [Waterfall](https://github.com/post-kerbin-mining-corporation/Waterfall) `0.11.0` or newer, [KSPBurst](https://github.com/KSPModdingLibs/KSPBurst) `1.7.4` or newer, and [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP).
2. Download the latest release archive from [GitHub Releases](https://github.com/rafonium/MoarPlumes/releases).
3. Extract `MoarPlumes` into `GameData/`.

```text
GameData/
└── MoarPlumes/
    ├── PluginData/
    │   └── MoarPlumes.cfg
    ├── Plugins/
    │   ├── MoarPlumes.Burst.dll
    │   └── MoarPlumes.dll
    ├── KSPBurst.cfg
    └── MoarPlumes.version
```

## Building from source

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build MoarPlumes -Configuration Release
.\ksp-dev.cmd dotnet run --project projects\MoarPlumes\Tests\MoarPlumes.Tests\MoarPlumes.Tests.csproj -c Release
```

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
