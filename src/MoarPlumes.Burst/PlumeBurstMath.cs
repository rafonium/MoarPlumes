using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Mathematics;

namespace MoarPlumes.Burst
{
    /// <summary>
    /// Burst LLVM-12 AVX2 inline math primitives matching Waterfall's FastFloatCurve,
    /// RandomnessController, and EffectIntegrator combination semantics.
    /// </summary>
    [BurstCompile]
    public static unsafe class PlumeBurstMath
    {
        /// <summary>
        /// Evaluates a compiled cubic polynomial curve identically to Waterfall's FastFloatCurve.Evaluate.
        /// Constant (0-key or 1-key) curves return immediately with zero loop iterations.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateCurve(
            BurstCurveHeader* headers,
            BurstCurveRange* ranges,
            int curveIndex,
            float time)
        {
            if (curveIndex < 0)
                return 0f;

            BurstCurveHeader hdr = headers[curveIndex];
            if (hdr.RangeCount <= 0 || time <= hdr.FirstTime)
                return hdr.FirstValue;
            if (time >= hdr.LastTime)
                return hdr.LastValue;

            double t = time;
            int idx = hdr.RangeOffset + hdr.RangeCount - 1;
            int remaining = hdr.RangeCount;
            while (remaining > 0)
            {
                BurstCurveRange seg = ranges[idx];
                if (time > seg.MinTime)
                {
                    return (float)(seg.D + t * (seg.C + t * (seg.B + t * seg.A)));
                }
                idx--;
                remaining--;
            }

            return hdr.FirstValue;
        }

        /// <summary>
        /// Builds a BurstCurveRange from two sorted keyframes with identical double-precision
        /// cubic Hermite polynomial coefficients to Waterfall's FastFloatCurve.ComputeRangePolynomial.
        /// Safe to call from both Burst and managed code (e.g. compiler &amp; offline tests).
        /// </summary>
        public static BurstCurveRange ComputeRangePolynomial(
            float t1, float v1, float outTangent1,
            float t2, float v2, float inTangent2)
        {
            double x1 = t1;
            double y1 = v1;
            double m1 = outTangent1;
            double x2 = t2;
            double y2 = v2;
            double m2 = inTangent2;

            double a, b, c, d;
            if (math.isinf(outTangent1) || math.isinf(inTangent2) || x2 == x1)
            {
                a = 0.0;
                b = 0.0;
                c = 0.0;
                d = y1;
            }
            else
            {
                double x1sq = x1 * x1;
                double x2sq = x2 * x2;
                double denom = x1sq * x1 - x2sq * x2 + 3.0 * x1 * x2 * (x2 - x1);
                double invDenom = 1.0 / denom;

                a = ((m1 + m2) * (x1 - x2) + (y2 - y1) * 2.0) * invDenom;
                b = (2.0 * (x2sq * m1 - x1sq * m2) - x1sq * m1 + x2sq * m2
                    + x1 * x2 * (m2 - m1) + 3.0 * (x1 + x2) * (y1 - y2)) * invDenom;
                c = (x1sq * x1 * m2 - x2sq * x2 * m1
                    + x1 * x2 * (x1 * (2.0 * m1 + m2) - x2 * (m1 + 2.0 * m2))
                    + 6.0 * x1 * x2 * (y2 - y1)) * invDenom;
                d = ((x1 * x2sq - x1sq * x2) * (x2 * m1 + x1 * m2)
                    - y1 * x2sq * x2 + x1sq * x1 * y2
                    + 3.0 * x1 * x2 * (x2 * y1 - x1 * y2)) * invDenom;
            }

            return new BurstCurveRange
            {
                A = a,
                B = b,
                C = c,
                D = d,
                MinTime = t1
            };
        }

        /// <summary>
        /// Ultra-fast Xorshift32 PRNG returning uniform float in [min, max].
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float NextRandomRange(ref uint state, float min, float max)
        {
            uint x = state;
            if (x == 0u) x = 2463534242u;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x;
            // 24-bit mantissa uniform in [0, 1]
            float u = (x >> 8) * (1.0f / 16777215.0f);
            return min + (max - min) * u;
        }

        /// <summary>
        /// Continuous 2D Perlin noise mapped to [minimum, scale], matching Waterfall's RandomnessController.PerlinNoise.
        /// Uses Unity.Mathematics.noise.cnoise for pure AVX2 evaluation with zero Unity P/Invoke.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvalPerlinNoise(float seed, float simTime, float speedX, float speedY, float scale, float minimum)
        {
            float2 coord = new float2(seed + simTime * speedX, seed + simTime * speedY);
            float n = math.saturate(noise.cnoise(coord) * 0.5f + 0.5f);
            return n * (scale - minimum) + minimum;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float4 IntegrateFloat4(byte mode, float4 current, float4 modifier)
        {
            switch ((BurstModifierMode)mode)
            {
                case BurstModifierMode.Replace:
                    return modifier;
                case BurstModifierMode.Multiply:
                    return current * modifier;
                case BurstModifierMode.Add:
                    return current + modifier;
                case BurstModifierMode.Subtract:
                    return current - modifier;
                default:
                    return current;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float IntegrateScalar(byte mode, float current, float modifier)
        {
            switch ((BurstModifierMode)mode)
            {
                case BurstModifierMode.Replace:
                    return modifier;
                case BurstModifierMode.Multiply:
                    return current * modifier;
                case BurstModifierMode.Add:
                    return current + modifier;
                case BurstModifierMode.Subtract:
                    return current - modifier;
                default:
                    return current;
            }
        }
    }
}
