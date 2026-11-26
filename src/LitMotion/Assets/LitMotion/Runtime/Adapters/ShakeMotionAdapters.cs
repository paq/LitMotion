using System.Runtime.CompilerServices;
using Unity.Jobs;
using UnityEngine;
using LitMotion;
using LitMotion.Adapters;
using Unity.Mathematics;

[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<float, ShakeOptions, FloatShakeMotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Vector2, ShakeOptions, Vector2ShakeMotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Vector3, ShakeOptions, Vector3ShakeMotionAdapter>))]

namespace LitMotion.Adapters
{
    // Note: Shake motion uses startValue as offset and endValue as vibration strength.

    /// <summary>
    /// Internal helper for generating shake noise.
    /// </summary>
    internal static class ShakeNoise
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float SampleAxis(float4 px, float4 fx, float fadeX, float offset)
        {
            float iy0 = math.floor(offset);
            float fy0 = offset - iy0;
            float2 piy = new float2(iy0, iy0 + 1.0f);
            piy -= math.floor(piy * (1.0f / 289.0f)) * 289.0f;
            float4 iy = piy.xxyy;
            float4 fy = new float4(fy0, fy0, fy0 - 1.0f, fy0 - 1.0f);

            float4 i = px + iy;
            i = (34.0f * i + 1.0f) * i;
            i -= math.floor(i * (1.0f / 289.0f)) * 289.0f;

            float4 gx = math.frac(i * (1.0f / 41.0f)) * 2.0f - 1.0f;
            float4 gy = math.abs(gx) - 0.5f;
            gx -= math.floor(gx + 0.5f);

            float4 norm = 1.79284291400159f - 0.85373472095314f * (gx * gx + gy * gy);
            gx *= norm;
            gy *= norm;

            float4 n = gx * fx + gy * fy;
            float2 nx = math.lerp(n.xz, n.yw, fadeX);
            float fadeY = fy0 * fy0 * fy0 * (fy0 * (fy0 * 6.0f - 15.0f) + 10.0f);
            return 2.3f * math.lerp(nx.x, nx.y, fadeY);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float2 SampleAxes2(float4 px, float4 fx, float fadeX, float offset0, float offset1)
        {
            float iy0A = math.floor(offset0);
            float iy0B = math.floor(offset1);
            float fy0A = offset0 - iy0A;
            float fy0B = offset1 - iy0B;

            float4 piyAB = new float4(iy0A, iy0A + 1.0f, iy0B, iy0B + 1.0f);
            piyAB -= math.floor(piyAB * (1.0f / 289.0f)) * 289.0f;

            float4 iA = px + piyAB.xxyy;
            float4 iB = px + piyAB.zzww;
            iA = (34.0f * iA + 1.0f) * iA;
            iB = (34.0f * iB + 1.0f) * iB;
            iA -= math.floor(iA * (1.0f / 289.0f)) * 289.0f;
            iB -= math.floor(iB * (1.0f / 289.0f)) * 289.0f;

            float4 gxA = math.frac(iA * (1.0f / 41.0f)) * 2.0f - 1.0f;
            float4 gxB = math.frac(iB * (1.0f / 41.0f)) * 2.0f - 1.0f;
            float4 gyA = math.abs(gxA) - 0.5f;
            float4 gyB = math.abs(gxB) - 0.5f;
            gxA -= math.floor(gxA + 0.5f);
            gxB -= math.floor(gxB + 0.5f);

            float4 normA = 1.79284291400159f - 0.85373472095314f * (gxA * gxA + gyA * gyA);
            float4 normB = 1.79284291400159f - 0.85373472095314f * (gxB * gxB + gyB * gyB);
            gxA *= normA; gyA *= normA;
            gxB *= normB; gyB *= normB;

            float4 fyA = new float4(fy0A, fy0A, fy0A - 1.0f, fy0A - 1.0f);
            float4 fyB = new float4(fy0B, fy0B, fy0B - 1.0f, fy0B - 1.0f);
            float4 nA = gxA * fx + gyA * fyA;
            float4 nB = gxB * fx + gyB * fyB;

            float4 nxAB = math.lerp(new float4(nA.xz, nB.xz), new float4(nA.yw, nB.yw), fadeX);
            float2 fy0 = new float2(fy0A, fy0B);
            float2 fadeY = fy0 * fy0 * fy0 * (fy0 * (fy0 * 6.0f - 15.0f) + 10.0f);
            return 2.3f * math.lerp(nxAB.xz, nxAB.yw, fadeY);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void PrepareX(float pf, out float4 px, out float4 fx, out float fadeX)
        {
            float ix0 = math.floor(pf);
            float fx0 = pf - ix0;
            float2 pix = new float2(ix0, ix0 + 1.0f);
            pix -= math.floor(pix * (1.0f / 289.0f)) * 289.0f;
            pix = (34.0f * pix + 1.0f) * pix;
            pix -= math.floor(pix * (1.0f / 289.0f)) * 289.0f;
            px = pix.xyxy;
            fx = new float4(fx0, fx0 - 1.0f, fx0, fx0 - 1.0f);
            fadeX = fx0 * fx0 * fx0 * (fx0 * (fx0 * 6.0f - 15.0f) + 10.0f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float PerlinNoise(uint seed, uint axis, float pf)
        {
            PrepareX(pf, out var px, out var fx, out var fadeX);
            var offset = (math.hash(new uint2(seed, axis)) & 65535u) * (1f / 256f);
            return SampleAxis(px, fx, fadeX, offset);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float2 PerlinNoise2(uint seed, float pf)
        {
            PrepareX(pf, out var px, out var fx, out var fadeX);
            uint baseH = seed * 0x6E624EB7u + 0xDD49C23Bu;
            float o0 = (baseH & 65535u) * (1f / 256f);
            float o1 = ((baseH + 0x7383ED49u) & 65535u) * (1f / 256f);
            return SampleAxes2(px, fx, fadeX, o0, o1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 PerlinNoise3(uint seed, float pf)
        {
            PrepareX(pf, out var px, out var fx, out var fadeX);
            uint baseH = seed * 0x6E624EB7u + 0xDD49C23Bu;
            float o0 = (baseH & 65535u) * (1f / 256f);
            float o1 = ((baseH + 0x7383ED49u) & 65535u) * (1f / 256f);
            float o2 = ((baseH + (2u * 0x7383ED49u)) & 65535u) * (1f / 256f);
            float2 xy = SampleAxes2(px, fx, fadeX, o0, o1);
            float z = SampleAxis(px, fx, fadeX, o2);
            return new float3(xy.x, xy.y, z);
        }
    }

    public readonly struct FloatShakeMotionAdapter : IMotionAdapter<float, ShakeOptions>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Evaluate(ref float startValue, ref float endValue, ref ShakeOptions options, in MotionEvaluationContext context)
        {
            if (context.Progress is 0f or 1f) return startValue;
            VibrationHelper.EvaluateStrength(endValue, options.Frequency, options.DampingRatio, context.Progress, out var s);
            var multipliar = options.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat(options.RandomSeed, context.Time, -1f, 1f)
                : ShakeNoise.PerlinNoise(options.RandomSeed, 0, context.Progress * options.Frequency);
            return startValue + s * multipliar;
        }
    }

    public readonly struct Vector2ShakeMotionAdapter : IMotionAdapter<Vector2, ShakeOptions>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector2 Evaluate(ref Vector2 startValue, ref Vector2 endValue, ref ShakeOptions options, in MotionEvaluationContext context)
        {
            if (context.Progress is 0f or 1f) return startValue;
            VibrationHelper.EvaluateStrength(endValue, options.Frequency, options.DampingRatio, context.Progress, out var s);
            float2 multipliar = options.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat2(options.RandomSeed, context.Time, new float2(-1f), new float2(1f))
                : ShakeNoise.PerlinNoise2(options.RandomSeed, context.Progress * options.Frequency);
            return new Vector2(startValue.x + s.x * multipliar.x, startValue.y + s.y * multipliar.y);
        }
    }

    public readonly struct Vector3ShakeMotionAdapter : IMotionAdapter<Vector3, ShakeOptions>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Evaluate(ref Vector3 startValue, ref Vector3 endValue, ref ShakeOptions options, in MotionEvaluationContext context)
        {
            if (context.Progress is 0f or 1f) return startValue;
            VibrationHelper.EvaluateStrength(endValue, options.Frequency, options.DampingRatio, context.Progress, out var s);
            float3 multipliar = options.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat3(options.RandomSeed, context.Time, new float3(-1f), new float3(1f))
                : ShakeNoise.PerlinNoise3(options.RandomSeed, context.Progress * options.Frequency);
            return new Vector3(startValue.x + s.x * multipliar.x, startValue.y + s.y * multipliar.y, startValue.z + s.z * multipliar.z);
        }
    }
}
