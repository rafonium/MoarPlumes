using System;
using System.Diagnostics;
using MoarPlumes.Burst;
using Unity.Mathematics;

namespace MoarPlumes.Tests
{
    internal static unsafe class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Console.WriteLine("=== MoarPlumes.Burst Offline Verification Suite ===");

            RunTest("01_CurvePolynomialParity_ConstantLinearHermiteStep", TestCurvePolynomialParity);
            RunTest("02_ModifierModes_FloatColorVector3", TestModifierModes);
            RunTest("03_RandomAndPerlinBounds", TestRandomAndPerlinBounds);
            RunTest("04_IntensityLifecycle_Culling_IgnitionWake_EpsilonSkip", TestIntensityLifecycleAndCulling);
            RunTest("05_MultiNozzleRcs_IndependentPerInstance", TestMultiNozzleRcs);
            RunTest("06_CachedModifierPlusRandomnessOffset", TestCachedModifierPlusRandomness);
            RunTest("07_UvScrollWrapAndZeroSkip", TestUvScrollWrapAndZeroSkip);
            RunTest("08_LightIntegratorScaleAndThreshold", TestLightIntegratorScaleAndThreshold);
            RunTest("09_RenderQueueBatchParityAndDirtySkip", TestRenderQueueBatch);
            RunTest("10_SuperHeavy33EngineStressBenchmark", TestSuperHeavy33EngineStress);

            Console.WriteLine();
            Console.WriteLine($"RESULT: {_passed} PASSED, {_failed} FAILED");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
                throw new Exception(message);
        }

        private static void AssertNear(float actual, float expected, float tol, string label)
        {
            float err = Math.Abs(actual - expected);
            if (float.IsNaN(actual) || err > tol)
                throw new Exception($"{label}: expected {expected:G9}, got {actual:G9} (err={err:E3} > tol={tol:E3})");
        }

        private static float ReferenceHermite(float t, float t0, float v0, float out0, float t1, float v1, float in1)
        {
            if (float.IsInfinity(out0) || float.IsInfinity(in1))
                return v0;
            double dt = (double)t1 - (double)t0;
            double u = (double)(t - t0) / dt;
            double u2 = u * u;
            double u3 = u2 * u;
            double h00 = 2.0 * u3 - 3.0 * u2 + 1.0;
            double h10 = u3 - 2.0 * u2 + u;
            double h01 = -2.0 * u3 + 3.0 * u2;
            double h11 = u3 - u2;
            return (float)(h00 * v0 + h10 * dt * out0 + h01 * v1 + h11 * dt * in1);
        }

        private static void TestCurvePolynomialParity()
        {
            var headers = new BurstCurveHeader[4];
            var ranges = new BurstCurveRange[8];

            // Curve 0: 0-key constant (0)
            headers[0] = new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 0f, LastValue = 0f };
            // Curve 1: 1-key constant (2.75)
            headers[1] = new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 2.75f, LastValue = 2.75f };

            // Curve 2: 5-key smooth asymmetric Hermite curve (realistic Waterfall throttle/atm curve)
            float[] kt = { 0.0f, 0.15f, 0.45f, 0.80f, 1.0f };
            float[] kv = { 0.01f, 0.35f, 0.82f, 0.96f, 1.0f };
            float[] kin = { 0.0f, 1.8f, 0.6f, 0.25f, 0.05f };
            float[] kout = { 2.5f, 1.4f, 0.5f, 0.15f, 0.0f };
            for (int i = 0; i < 4; i++)
                ranges[i] = PlumeBurstMath.ComputeRangePolynomial(kt[i], kv[i], kout[i], kt[i + 1], kv[i + 1], kin[i + 1]);
            headers[2] = new BurstCurveHeader { RangeOffset = 0, RangeCount = 4, FirstTime = kt[0], LastTime = kt[4], FirstValue = kv[0], LastValue = kv[4] };

            // Curve 3: Step tangent (Infinity)
            ranges[4] = PlumeBurstMath.ComputeRangePolynomial(0f, 0.2f, float.PositiveInfinity, 1f, 0.9f, 0f);
            headers[3] = new BurstCurveHeader { RangeOffset = 4, RangeCount = 1, FirstTime = 0f, LastTime = 1f, FirstValue = 0.2f, LastValue = 0.9f };

            fixed (BurstCurveHeader* hPtr = headers)
            fixed (BurstCurveRange* rPtr = ranges)
            {
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 0, 0.5f), 0f, 1e-7f, "0-key");
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 1, 0.5f), 2.75f, 1e-7f, "1-key");
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 2, -0.5f), kv[0], 1e-7f, "clamp low");
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 2, 1.5f), kv[4], 1e-7f, "clamp high");

                // Batch check 200 interior points
                const int N = 200;
                var idxArr = new int[N];
                var tArr = new float[N];
                var outArr = new float[N];
                for (int i = 0; i < N; i++)
                {
                    idxArr[i] = 2;
                    tArr[i] = (float)i / (N - 1);
                }

                fixed (int* iPtr = idxArr)
                fixed (float* tPtr = tArr)
                fixed (float* oPtr = outArr)
                {
                    PlumeBurstKernels.EvaluateCurvesBatch(hPtr, rPtr, iPtr, tPtr, oPtr, N);
                }

                float maxErr = 0f;
                for (int i = 0; i < N; i++)
                {
                    float t = tArr[i];
                    float expected;
                    if (t <= kt[0]) expected = kv[0];
                    else if (t >= kt[4]) expected = kv[4];
                    else
                    {
                        int seg = 0;
                        for (int s = 0; s < 4; s++)
                            if (t >= kt[s] && t <= kt[s + 1]) { seg = s; break; }
                        expected = ReferenceHermite(t, kt[seg], kv[seg], kout[seg], kt[seg + 1], kv[seg + 1], kin[seg + 1]);
                    }
                    float err = Math.Abs(outArr[i] - expected);
                    if (err > maxErr) maxErr = err;
                    AssertNear(outArr[i], expected, 1e-6f, $"Hermite sample {i} (t={t})");
                }

                // Step curve
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 3, 0.5f), 0.2f, 1e-7f, "step mid");
                AssertNear(PlumeBurstMath.EvaluateCurve(hPtr, rPtr, 3, 1.0f), 0.9f, 1e-7f, "step end");
                Console.WriteLine($"       max Hermite error over 200 samples = {maxErr:E3}");
            }
        }

        private static void TestModifierModes()
        {
            float v = 2.0f;
            v = PlumeBurstMath.IntegrateScalar((byte)BurstModifierMode.Replace, v, 5.0f);
            AssertNear(v, 5.0f, 1e-7f, "scalar replace");
            v = PlumeBurstMath.IntegrateScalar((byte)BurstModifierMode.Add, v, 3.0f);
            AssertNear(v, 8.0f, 1e-7f, "scalar add");
            v = PlumeBurstMath.IntegrateScalar((byte)BurstModifierMode.Subtract, v, 1.5f);
            AssertNear(v, 6.5f, 1e-7f, "scalar sub");
            v = PlumeBurstMath.IntegrateScalar((byte)BurstModifierMode.Multiply, v, 2.0f);
            AssertNear(v, 13.0f, 1e-7f, "scalar mul");

            float4 c = new float4(1f, 2f, 3f, 4f);
            c = PlumeBurstMath.IntegrateFloat4((byte)BurstModifierMode.Replace, c, new float4(0.5f, 0.4f, 0.3f, 0.2f));
            c = PlumeBurstMath.IntegrateFloat4((byte)BurstModifierMode.Add, c, new float4(0.1f, 0.2f, 0.3f, 0.4f));
            c = PlumeBurstMath.IntegrateFloat4((byte)BurstModifierMode.Multiply, c, new float4(2f, 2f, 2f, 2f));
            c = PlumeBurstMath.IntegrateFloat4((byte)BurstModifierMode.Subtract, c, new float4(0.2f, 0.2f, 0.2f, 0.2f));
            AssertNear(c.x, 1.0f, 1e-6f, "float4.x");
            AssertNear(c.y, 1.0f, 1e-6f, "float4.y");
            AssertNear(c.z, 1.0f, 1e-6f, "float4.z");
            AssertNear(c.w, 1.0f, 1e-6f, "float4.w");
        }

        private static void TestRandomAndPerlinBounds()
        {
            uint state = 123456789u;
            float minSeen = float.MaxValue;
            float maxSeen = float.MinValue;
            for (int i = 0; i < 10000; i++)
            {
                float r = PlumeBurstMath.NextRandomRange(ref state, -0.25f, 0.75f);
                Assert(r >= -0.25f && r <= 0.75f, $"Random out of range: {r}");
                if (r < minSeen) minSeen = r;
                if (r > maxSeen) maxSeen = r;
            }
            Assert(maxSeen - minSeen > 0.9f, $"Random spread too narrow: [{minSeen}, {maxSeen}]");

            float prev = PlumeBurstMath.EvalPerlinNoise(42.5f, 0f, 1.2f, -0.8f, 1.5f, 0.2f);
            for (int i = 1; i <= 1000; i++)
            {
                float t = i * 0.01f;
                float p = PlumeBurstMath.EvalPerlinNoise(42.5f, t, 1.2f, -0.8f, 1.5f, 0.2f);
                Assert(p >= 0.2f - 1e-5f && p <= 1.5f + 1e-5f, $"Perlin out of range: {p}");
                Assert(Math.Abs(p - prev) < 0.25f, $"Perlin discontinuity: {prev} -> {p}");
                prev = p;
            }
        }

        private static void TestIntensityLifecycleAndCulling()
        {
            // 1 module, 1 effect, 1 transform group, 1 throttle controller (mask=1)
            // Intensity integrator (handle 0), Color integrator (handle 1), Scale integrator (handle 2), UVScroll (handle 3)
            var curves = new BurstCurveHeader[4];
            var ranges = new BurstCurveRange[4];

            // Curve 0: linear 0..1 -> 0..1
            ranges[0] = PlumeBurstMath.ComputeRangePolynomial(0f, 0f, 1f, 1f, 1f, 1f);
            curves[0] = new BurstCurveHeader { RangeOffset = 0, RangeCount = 1, FirstTime = 0f, LastTime = 1f, FirstValue = 0f, LastValue = 1f };
            // Curve 1: constant 0.5
            curves[1] = new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 0.5f, LastValue = 0.5f };
            // Curve 2: constant 2.0 (scale)
            curves[2] = new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 2.0f, LastValue = 2.0f };
            // Curve 3: constant 0.5 (UV scroll speed)
            curves[3] = new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 0.5f, LastValue = 0.5f };

            var modules = new[]
            {
                new BurstModuleDesc
                {
                    IntensityStart = 0, IntensityCount = 1,
                    OtherStart = 1, OtherCount = 2,
                    UvStart = 0, UvCount = 1,
                    TransformGroupBase = 0, TransformGroupCount = 1
                }
            };

            var modifiers = new[]
            {
                // Intensity float mod
                new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = 0, ControllerValueCount = 1, PrimaryControllerMask = 1ul, CachedOutputOffset = 0, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Float },
                // Color mod
                new BurstModifierDesc { Curve0 = 0, Curve1 = 1, Curve2 = 1, Curve3 = 0, ControllerValueOffset = 0, ControllerValueCount = 1, PrimaryControllerMask = 1ul, CachedOutputOffset = 1, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Color },
                // Scale mod
                new BurstModifierDesc { Curve0 = 2, Curve1 = 0, Curve2 = 2, ControllerValueOffset = 0, ControllerValueCount = 1, PrimaryControllerMask = 1ul, CachedOutputOffset = 2, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Vector3 }
            };

            var integrators = new[]
            {
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 0, ModCount = 1, InstanceCount = 1, TargetHandleOffset = 0, InitialValueOffset = 0, LastValueOffset = 0, EnabledStateOffset = 0, UsedControllerMask = 1ul, Kind = (byte)BurstIntegratorKind.MaterialFloat, TestIntensity = 1, Active = 1 },
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 1, ModCount = 1, InstanceCount = 1, TargetHandleOffset = 1, InitialValueOffset = 1, LastValueOffset = 1, UsedControllerMask = 1ul, Kind = (byte)BurstIntegratorKind.MaterialColor },
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 2, ModCount = 1, InstanceCount = 1, TargetHandleOffset = 2, InitialValueOffset = 2, LastValueOffset = 2, UsedControllerMask = 1ul, Kind = (byte)BurstIntegratorKind.TransformScale }
            };

            var uvs = new[]
            {
                new BurstUVScrollDesc { EffectIndex = 0, TransformGroupId = 0, CurveX = 3, CurveY = -1, ControllerValueOffset = 0, InstanceCount = 1, TargetHandleOffset = 3, StateOffset = 0, HasController = 1 }
            };

            var randoms = new BurstRandomController[1];
            var ctrlVals = new float[1];
            var modCache = new float4[3];
            var initVals = new[] { new float4(1f, 0f, 0f, 0f), new float4(1f), new float4(1f, 1f, 1f, 0f) };
            var lastVals = new[] { new float4(1f, 0f, 0f, 0f), new float4(1f), new float4(1f, 1f, 1f, 0f) };
            var enabledStates = new byte[] { 1 };
            var uvStates = new float2[1];
            var fxVis = new byte[] { 1 };
            var disabledGroups = new byte[1];
            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.01f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new BurstModuleFrameInput[1];
            var outputs = new BurstModuleFrameOutput[1];
            var writes = new BurstDirtyWrite[32];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;

                // Frame 1: throttle=0 -> renderer turns OFF, otherIntegrators & UVScroll culled!
                ctrlVals[0] = 0f;
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, DeltaTime = 0.02f, SimTime = 1f, ForceAllAwake = 1, EvaluateRandomness = 0 };
                int w1 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(overflow == 0, "Frame 1 overflow");
                Assert(w1 == 1, $"Frame 1 expected 1 write (SetRendererEnabled=0), got {w1}");
                Assert(writes[0].OpKind == (byte)BurstDirtyOpKind.SetRendererEnabled && writes[0].BoolVal == 0, "Frame 1 should disable renderer");
                Assert(outputs[0].AnyVisible == 0, "Frame 1 AnyVisible should be 0 (ready for True Sleep!)");

                // Frame 2: throttle=0 steady -> 0 writes!
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 0ul, DeltaTime = 0.02f, SimTime = 1.02f, ForceAllAwake = 0, EvaluateRandomness = 0 };
                int w2 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w2 == 0, $"Frame 2 steady-off expected 0 writes, got {w2}");
                Assert(outputs[0].AnyVisible == 0, "Frame 2 AnyVisible should stay 0");

                // Frame 3: ignition throttle=0.8 -> renderer ON, float=0.8, WokeAllControllers=1, Color+Scale+UVScroll all fire!
                ctrlVals[0] = 0.8f;
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, DeltaTime = 0.02f, SimTime = 1.04f, ForceAllAwake = 0, EvaluateRandomness = 1 };
                int w3 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w3 == 5, $"Frame 3 ignition expected 5 writes (enable+float+color+scale+uv), got {w3}");
                Assert(outputs[0].AnyVisible == 1, "Frame 3 AnyVisible should be 1");
                Assert(outputs[0].WokeAllControllers == 1, "Frame 3 WokeAllControllers should be 1 on 0->1 transition");
                Assert(outputs[0].FinalAwakeMask == ulong.MaxValue, "Frame 3 FinalAwakeMask should be ulong.MaxValue");
                AssertNear(writes[1].X, 0.8f, 1e-6f, "Frame 3 intensity value");
                AssertNear(writes[2].X, 0.8f, 1e-6f, "Frame 3 color R");
                AssertNear(writes[3].Y, 0.8f, 1e-6f, "Frame 3 scale Y");
                AssertNear(writes[4].X, 0.01f, 1e-6f, "Frame 3 UV X");

                // Frame 4: steady throttle=0.8 (awakeMask=0) -> Float/Color/Scale emit 0 writes, ONLY UVScroll emits 1 write!
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 0ul, DeltaTime = 0.02f, SimTime = 1.06f, ForceAllAwake = 0, EvaluateRandomness = 0 };
                int w4 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w4 == 1, $"Frame 4 steady-on expected 1 write (UV only), got {w4}");
                Assert(writes[0].OpKind == (byte)BurstDirtyOpKind.SetTextureOffset, "Frame 4 only write should be UVScroll");
                AssertNear(writes[0].X, 0.02f, 1e-6f, "Frame 4 UV X");
            }
        }

        private static void TestMultiNozzleRcs()
        {
            var curves = new[] { new BurstCurveHeader { RangeOffset = 0, RangeCount = 1, FirstTime = 0f, LastTime = 1f, FirstValue = 0f, LastValue = 1f } };
            var ranges = new[] { PlumeBurstMath.ComputeRangePolynomial(0f, 0f, 1f, 1f, 1f, 1f) };
            var modules = new[] { new BurstModuleDesc { IntensityStart = 0, IntensityCount = 1, TransformGroupBase = 0, TransformGroupCount = 1 } };
            var modifiers = new[]
            {
                new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = 0, ControllerValueCount = 4, PrimaryControllerMask = 1ul, CachedOutputOffset = 0, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Float, PerInstanceCache = 1 }
            };
            var integrators = new[]
            {
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 0, ModCount = 1, InstanceCount = 4, TargetHandleOffset = 0, InitialValueOffset = 0, LastValueOffset = 0, EnabledStateOffset = 0, UsedControllerMask = 1ul, Kind = (byte)BurstIntegratorKind.MaterialFloat, TestIntensity = 1, Active = 1 }
            };
            var randoms = new BurstRandomController[1];
            var uvs = new BurstUVScrollDesc[1];
            var ctrlVals = new float[] { 0.9f, 0.0f, 0.5f, 0.0f };
            var modCache = new float4[4];
            var initVals = new float4[4];
            var lastVals = new float4[4];
            var enabledStates = new byte[] { 1, 1, 1, 1 };
            var uvStates = new float2[1];
            var fxVis = new byte[] { 1 };
            var disabledGroups = new byte[1];
            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.01f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new BurstModuleFrameInput[1];
            var outputs = new BurstModuleFrameOutput[1];
            var writes = new BurstDirtyWrite[32];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, DeltaTime = 0.02f, SimTime = 1f, ForceAllAwake = 1 };
                PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(enabledStates[0] == 1 && enabledStates[1] == 0 && enabledStates[2] == 1 && enabledStates[3] == 0, "RCS initial nozzle enable pattern wrong");
                Assert(outputs[0].AnyVisible == 1, "RCS should be visible");

                // Nozzle 0 turns OFF while Nozzle 2 stays ON (unchanged at 0.5) -> AnyVisible MUST stay 1!
                ctrlVals[0] = 0.0f;
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, DeltaTime = 0.02f, SimTime = 1.02f, ForceAllAwake = 0 };
                int w2 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w2 == 1 && writes[0].TargetHandle == 0 && writes[0].BoolVal == 0, "Only nozzle 0 should disable");
                Assert(outputs[0].AnyVisible == 1, "AnyVisible MUST remain 1 while nozzle 2 is still firing!");
            }
        }

        private static void TestCachedModifierPlusRandomness()
        {
            var curves = new[] { new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 0.5f, LastValue = 0.5f } };
            var ranges = new BurstCurveRange[1];
            var modules = new[] { new BurstModuleDesc { RandomStart = 0, RandomCount = 1, OtherStart = 0, OtherCount = 1, TransformGroupBase = 0, TransformGroupCount = 1, AlwaysVisible = 1 } };
            var randoms = new[]
            {
                new BurstRandomController { ControllerValueOffset = 1, ControllerMask = 2ul, RangeMin = 0.1f, RangeMax = 0.3f, RngState = 999u, NoiseType = (byte)BurstNoiseType.Random }
            };
            var modifiers = new[]
            {
                new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = 0, ControllerValueCount = 1, RandomValueOffset = 1, RandomnessScale = 2.0f, PrimaryControllerMask = 1ul, CachedOutputOffset = 0, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Float, UseRandomness = 1 }
            };
            var integrators = new[]
            {
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 0, ModCount = 1, InstanceCount = 1, TargetHandleOffset = 0, InitialValueOffset = 0, LastValueOffset = 0, UsedControllerMask = 3ul, Kind = (byte)BurstIntegratorKind.MaterialFloat, HasRandoms = 1 }
            };
            var uvs = new BurstUVScrollDesc[1];
            var ctrlVals = new float[] { 0.5f, 0f };
            var modCache = new float4[1];
            var initVals = new float4[1];
            var lastVals = new float4[1];
            var enabledStates = new byte[1];
            var uvStates = new float2[1];
            var fxVis = new byte[] { 1 };
            var disabledGroups = new byte[1];
            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.01f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new BurstModuleFrameInput[1];
            var outputs = new BurstModuleFrameOutput[1];
            var writes = new BurstDirtyWrite[16];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, DeltaTime = 0.02f, SimTime = 1f, ForceAllAwake = 1, EvaluateRandomness = 1 };
                int w1 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w1 == 1, "Expected 1 write");
                float expected1 = 0.5f + ctrlVals[1] * 2.0f;
                AssertNear(writes[0].X, expected1, 1e-6f, "Frame 1 cached + rnd*scale");

                // Frame 2: primary controller asleep (mask=0), randomness updates -> uses cached 0.5 + new rnd*2
                inputs[0] = new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 0ul, DeltaTime = 0.02f, SimTime = 1.02f, ForceAllAwake = 0, EvaluateRandomness = 1 };
                int w2 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w2 == 1, "Expected 1 write on frame 2");
                float expected2 = 0.5f + ctrlVals[1] * 2.0f;
                AssertNear(writes[0].X, expected2, 1e-6f, "Frame 2 cached + new rnd*scale");
                Assert(Math.Abs(expected2 - expected1) > 1e-4f, "Random should advance between frames");
            }
        }

        private static void TestUvScrollWrapAndZeroSkip()
        {
            var curves = new[]
            {
                new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 0f, LastValue = 0f },
                new BurstCurveHeader { RangeCount = 0, FirstTime = float.PositiveInfinity, LastTime = float.NegativeInfinity, FirstValue = 6f, LastValue = 6f }
            };
            var ranges = new BurstCurveRange[1];
            var modules = new[] { new BurstModuleDesc { UvStart = 0, UvCount = 2, AlwaysVisible = 1 } };
            var uvs = new[]
            {
                // UV 0: zero speed -> must emit 0 writes!
                new BurstUVScrollDesc { EffectIndex = 0, TransformGroupId = -1, CurveX = 0, CurveY = 0, InstanceCount = 1, TargetHandleOffset = 0, StateOffset = 0 },
                // UV 1: speedX=6, dt=0.2 -> +1.2 wraps to 0!
                new BurstUVScrollDesc { EffectIndex = 0, TransformGroupId = -1, CurveX = 1, CurveY = 0, InstanceCount = 1, TargetHandleOffset = 1, StateOffset = 1 }
            };
            var randoms = new BurstRandomController[1];
            var modifiers = new BurstModifierDesc[1];
            var integrators = new BurstIntegratorDesc[1];
            var ctrlVals = new float[1];
            var modCache = new float4[1];
            var initVals = new float4[1];
            var lastVals = new float4[1];
            var enabledStates = new byte[1];
            var uvStates = new[] { float2.zero, new float2(0.5f, 0f) };
            var fxVis = new byte[] { 1 };
            var disabledGroups = new byte[1];
            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.01f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new[] { new BurstModuleFrameInput { ModuleIndex = 0, DeltaTime = 0.2f, SimTime = 1f } };
            var outputs = new BurstModuleFrameOutput[1];
            var writes = new BurstDirtyWrite[8];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;
                int w = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w == 1, $"Expected 1 UV write (zero-speed skipped), got {w}");
                Assert(writes[0].TargetHandle == 1, "Wrong UV handle");
                AssertNear(writes[0].X, 0f, 1e-7f, "UV wrap >= 1 should reset to 0");
            }
        }

        private static void TestLightIntegratorScaleAndThreshold()
        {
            var curves = new[] { new BurstCurveHeader { RangeOffset = 0, RangeCount = 1, FirstTime = 0f, LastTime = 1f, FirstValue = 0f, LastValue = 1f } };
            var ranges = new[] { PlumeBurstMath.ComputeRangePolynomial(0f, 0f, 1f, 1f, 1f, 1f) };
            var modules = new[] { new BurstModuleDesc { IntensityStart = 0, IntensityCount = 1, TransformGroupBase = 0, TransformGroupCount = 1 } };
            var modifiers = new[]
            {
                new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = 0, ControllerValueCount = 1, PrimaryControllerMask = 1ul, CachedOutputOffset = 0, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Float }
            };
            var integrators = new[]
            {
                new BurstIntegratorDesc { EffectIndex = 0, TransformGroupId = 0, ModStart = 0, ModCount = 1, InstanceCount = 1, TargetHandleOffset = 0, InitialValueOffset = 0, LastValueOffset = 0, EnabledStateOffset = 0, UsedControllerMask = 1ul, LightScaleX = 2.5f, Kind = (byte)BurstIntegratorKind.LightIntensity, TestIntensity = 1, Active = 0 }
            };
            var randoms = new BurstRandomController[1];
            var uvs = new BurstUVScrollDesc[1];
            var ctrlVals = new[] { 0.4f };
            var modCache = new float4[1];
            var initVals = new float4[1];
            var lastVals = new float4[1];
            var enabledStates = new byte[1];
            var uvStates = new float2[1];
            var fxVis = new byte[] { 1 };
            var disabledGroups = new byte[1];
            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.05f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new[] { new BurstModuleFrameInput { ModuleIndex = 0, AwakeControllerMask = 1ul, ForceAllAwake = 1 } };
            var outputs = new BurstModuleFrameOutput[1];
            var writes = new BurstDirtyWrite[8];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;
                int w = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, 1, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(w == 2, $"Expected 2 light writes (enable + intensity), got {w}");
                Assert(writes[0].OpKind == (byte)BurstDirtyOpKind.SetLightEnabled && writes[0].BoolVal == 1, "Light should enable");
                Assert(writes[1].OpKind == (byte)BurstDirtyOpKind.SetLightIntensity, "Light intensity op");
                AssertNear(writes[1].X, 1.0f, 1e-6f, "0.4 * LightScaleX(2.5) == 1.0");
            }
        }

        private static void TestRenderQueueBatch()
        {
            var items = new[]
            {
                new BurstQueueItem { BoundsCenter = new float3(0f, 0f, 50f), TransformPos = new float3(0f, 0f, 40f), LastQueue = -1, Enabled = 1, AddIntensityOffset = 0 },
                new BurstQueueItem { BoundsCenter = new float3(0f, 0f, 20f), TransformPos = new float3(0f, 0f, 25f), LastQueue = -1, Enabled = 1, AddIntensityOffset = 1 },
                new BurstQueueItem { BoundsCenter = new float3(0f, 0f, 10f), TransformPos = new float3(0f, 0f, 10f), LastQueue = -1, Enabled = 0, AddIntensityOffset = 1 }
            };
            var writes = new BurstQueueWrite[8];
            float3 camPos = float3.zero;
            float3 camFwd = new float3(0f, 0f, 1f);

            fixed (BurstQueueItem* ip = items)
            fixed (BurstQueueWrite* wp = writes)
            {
                // depthScale = 100 / 1000 = 0.1, queueDepth = 100, base = 3000
                // Item 1 (reverse): min(20, 25)*0.1 = 2 -> offset = 98 + 1 (intensity) = 99 -> queue 3099
                // Item 0 (reverse): min(50, 40)*0.1 = 4 -> offset = 96 -> queue 3096
                int w1 = PlumeBurstKernels.ComputeRenderQueuesBatch(ip, items.Length, &camPos, &camFwd, 0.1f, 100, 3000, 0, wp, writes.Length);
                Assert(w1 == 2, $"Expected 2 queue writes (item 2 disabled), got {w1}");
                Assert(writes[0].ItemIndex == 1 && writes[0].NewQueue == 3099, $"Item 1 queue mismatch: {writes[0].NewQueue}");
                Assert(writes[1].ItemIndex == 0 && writes[1].NewQueue == 3096, $"Item 0 queue mismatch: {writes[1].NewQueue}");

                // Stationary camera on frame 2 -> 0 dirty writes!
                int w2 = PlumeBurstKernels.ComputeRenderQueuesBatch(ip, items.Length, &camPos, &camFwd, 0.1f, 100, 3000, 0, wp, writes.Length);
                Assert(w2 == 0, $"Stationary camera expected 0 queue writes, got {w2}");
            }
        }

        private static void TestSuperHeavy33EngineStress()
        {
            // 33 engines x 4 effects x 18 integrators = 2,376 integrators (~4,752 curves)
            const int engineCount = 33;
            const int effectsPerEngine = 4;
            const int intensityPerEffect = 2;
            const int otherPerEffect = 16;
            const int totalEffects = engineCount * effectsPerEngine;
            const int totalIntegrators = totalEffects * (intensityPerEffect + otherPerEffect);

            var ranges = new BurstCurveRange[2];
            ranges[0] = PlumeBurstMath.ComputeRangePolynomial(0f, 0f, 1.5f, 0.5f, 0.7f, 0.8f);
            ranges[1] = PlumeBurstMath.ComputeRangePolynomial(0.5f, 0.7f, 0.8f, 1f, 1f, 0.2f);
            var curves = new[]
            {
                new BurstCurveHeader { RangeOffset = 0, RangeCount = 2, FirstTime = 0f, LastTime = 1f, FirstValue = 0f, LastValue = 1f }
            };

            var modules = new BurstModuleDesc[engineCount];
            var randoms = new BurstRandomController[engineCount];
            var integrators = new BurstIntegratorDesc[totalIntegrators];
            var modifiers = new BurstModifierDesc[totalIntegrators * 2];
            var uvs = new BurstUVScrollDesc[1];
            var ctrlVals = new float[engineCount * 3]; // [throttle, atm, random]
            var modCache = new float4[modifiers.Length];
            var initVals = new float4[totalIntegrators];
            var lastVals = new float4[totalIntegrators];
            var enabledStates = new byte[totalIntegrators];
            var uvStates = new float2[1];
            var fxVis = new byte[totalEffects];
            var disabledGroups = new byte[totalEffects];

            int igCursor = 0;
            int mdCursor = 0;
            for (int e = 0; e < engineCount; e++)
            {
                int cBase = e * 3;
                ctrlVals[cBase] = 1.0f;
                ctrlVals[cBase + 1] = 0.35f;
                randoms[e] = new BurstRandomController
                {
                    ControllerValueOffset = cBase + 2,
                    ControllerMask = 4ul,
                    Seed = e * 13.7f,
                    SpeedX = 1.5f,
                    SpeedY = 0.9f,
                    Scale = 1.0f,
                    Minimum = 0.85f,
                    RngState = (uint)(e + 1) * 747796405u,
                    NoiseType = (byte)BurstNoiseType.Perlin
                };

                int intStart = igCursor;
                for (int fx = 0; fx < effectsPerEngine; fx++)
                {
                    int fxIdx = e * effectsPerEngine + fx;
                    fxVis[fxIdx] = 1;
                    for (int k = 0; k < intensityPerEffect; k++)
                    {
                        int mStart = mdCursor;
                        modifiers[mdCursor++] = new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = cBase, ControllerValueCount = 1, PrimaryControllerMask = 1ul, CachedOutputOffset = mStart, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)BurstValueKind.Float };
                        modifiers[mdCursor++] = new BurstModifierDesc { Curve0 = 0, ControllerValueOffset = cBase + 1, ControllerValueCount = 1, PrimaryControllerMask = 2ul, CachedOutputOffset = mStart + 1, Mode = (byte)BurstModifierMode.Multiply, ValueKind = (byte)BurstValueKind.Float };

                        initVals[igCursor] = new float4(1f, 0f, 0f, 0f);
                        integrators[igCursor] = new BurstIntegratorDesc
                        {
                            EffectIndex = fxIdx, TransformGroupId = fxIdx,
                            ModStart = mStart, ModCount = 2, InstanceCount = 1,
                            TargetHandleOffset = igCursor, InitialValueOffset = igCursor, LastValueOffset = igCursor, EnabledStateOffset = igCursor,
                            UsedControllerMask = 3ul, Kind = (byte)BurstIntegratorKind.MaterialFloat, TestIntensity = 1, Active = 1
                        };
                        igCursor++;
                    }
                }
                int intCount = igCursor - intStart;

                int othStart = igCursor;
                for (int fx = 0; fx < effectsPerEngine; fx++)
                {
                    int fxIdx = e * effectsPerEngine + fx;
                    for (int k = 0; k < otherPerEffect; k++)
                    {
                        bool hasRnd = (k % 4) == 0;
                        int mStart = mdCursor;
                        BurstIntegratorKind kind = (k % 3 == 0) ? BurstIntegratorKind.MaterialColor : ((k % 3 == 1) ? BurstIntegratorKind.TransformScale : BurstIntegratorKind.MaterialFloat);
                        BurstValueKind vk = kind == BurstIntegratorKind.MaterialColor ? BurstValueKind.Color : (kind == BurstIntegratorKind.TransformScale ? BurstValueKind.Vector3 : BurstValueKind.Float);

                        modifiers[mdCursor++] = new BurstModifierDesc { Curve0 = 0, Curve1 = 0, Curve2 = 0, Curve3 = 0, ControllerValueOffset = cBase, ControllerValueCount = 1, RandomValueOffset = cBase + 2, RandomnessScale = 0.05f, PrimaryControllerMask = 1ul, CachedOutputOffset = mStart, Mode = (byte)BurstModifierMode.Replace, ValueKind = (byte)vk, UseRandomness = hasRnd ? (byte)1 : (byte)0 };
                        modifiers[mdCursor++] = new BurstModifierDesc { Curve0 = 0, Curve1 = 0, Curve2 = 0, Curve3 = 0, ControllerValueOffset = cBase + 1, ControllerValueCount = 1, PrimaryControllerMask = 2ul, CachedOutputOffset = mStart + 1, Mode = (byte)BurstModifierMode.Multiply, ValueKind = (byte)vk };

                        initVals[igCursor] = new float4(1f);
                        integrators[igCursor] = new BurstIntegratorDesc
                        {
                            EffectIndex = fxIdx, TransformGroupId = fxIdx,
                            ModStart = mStart, ModCount = 2, InstanceCount = 1,
                            TargetHandleOffset = igCursor, InitialValueOffset = igCursor, LastValueOffset = igCursor,
                            UsedControllerMask = hasRnd ? 7ul : 3ul, Kind = (byte)kind, HasRandoms = hasRnd ? (byte)1 : (byte)0
                        };
                        igCursor++;
                    }
                }
                int othCount = igCursor - othStart;

                modules[e] = new BurstModuleDesc
                {
                    RandomStart = e, RandomCount = 1,
                    IntensityStart = intStart, IntensityCount = intCount,
                    OtherStart = othStart, OtherCount = othCount,
                    TransformGroupBase = e * effectsPerEngine, TransformGroupCount = effectsPerEngine
                };
            }

            var batchParams = new BurstBatchParams { MinimumEffectIntensity = 0.01f, MinimumLightIntensity = 0.01f, Epsilon = 0.0001f, RandomControllersAwake = 1 };
            var inputs = new BurstModuleFrameInput[engineCount];
            var outputs = new BurstModuleFrameOutput[engineCount];
            var writes = new BurstDirtyWrite[totalIntegrators * 2 + 64];

            fixed (BurstModuleDesc* modP = modules)
            fixed (BurstModuleFrameInput* inP = inputs)
            fixed (BurstModuleFrameOutput* outP = outputs)
            fixed (BurstCurveHeader* chP = curves)
            fixed (BurstCurveRange* crP = ranges)
            fixed (BurstRandomController* rcP = randoms)
            fixed (BurstModifierDesc* mdP = modifiers)
            fixed (BurstIntegratorDesc* igP = integrators)
            fixed (BurstUVScrollDesc* uvP = uvs)
            fixed (float* cvP = ctrlVals)
            fixed (float4* mcP = modCache)
            fixed (float4* ivP = initVals)
            fixed (float4* lvP = lastVals)
            fixed (byte* enP = enabledStates)
            fixed (float2* usP = uvStates)
            fixed (byte* fvP = fxVis)
            fixed (byte* dgP = disabledGroups)
            fixed (BurstDirtyWrite* dwP = writes)
            {
                int overflow = 0;

                // Warmup frame 0 (first eval)
                for (int e = 0; e < engineCount; e++)
                    inputs[e] = new BurstModuleFrameInput { ModuleIndex = e, AwakeControllerMask = 7ul, DeltaTime = 0.016f, SimTime = 0.016f, ForceAllAwake = 1, EvaluateRandomness = 1 };
                int w0 = PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, engineCount, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                Assert(overflow == 0, $"Warmup overflow: {overflow}");
                Assert(w0 > totalIntegrators, $"Expected initial writes > {totalIntegrators}, got {w0}");

                // 100 steady-throttle frames (randomness Perlin still ticking, non-random integrators emit 0 dirty writes!)
                var sw = Stopwatch.StartNew();
                long steadyWritesTotal = 0;
                for (int f = 1; f <= 100; f++)
                {
                    float simT = f * 0.016f;
                    for (int e = 0; e < engineCount; e++)
                        inputs[e] = new BurstModuleFrameInput { ModuleIndex = e, AwakeControllerMask = 0ul, DeltaTime = 0.016f, SimTime = simT, ForceAllAwake = 0, EvaluateRandomness = 1 };
                    steadyWritesTotal += PlumeBurstKernels.EvaluateModulesBatch(modP, inP, outP, engineCount, chP, crP, rcP, mdP, igP, uvP, cvP, mcP, ivP, lvP, enP, usP, fvP, dgP, &batchParams, dwP, writes.Length, &overflow);
                    Assert(overflow == 0, $"Steady frame {f} overflow");
                }
                sw.Stop();

                double avgWrites = steadyWritesTotal / 100.0;
                double skippedPct = (1.0 - avgWrites / totalIntegrators) * 100.0;
                double usPerFrame = sw.Elapsed.TotalMilliseconds * 10.0; // ms/100 * 1000
                Assert(skippedPct > 70.0, $"Expected >70% skipped writes in steady throttle, got {skippedPct:F1}%");
                Console.WriteLine($"       33 engines ({totalIntegrators} integrators): {usPerFrame:F1} us/frame (managed C#), {avgWrites:F0}/{totalIntegrators} writes ({skippedPct:F1}% skipped)");
            }
        }
    }
}
