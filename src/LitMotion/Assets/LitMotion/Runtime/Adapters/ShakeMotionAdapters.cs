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
        static float SampleAxis(float4 px, float4 fx, float fadeX, float offset)
        {
            float iy0 = math.floor(offset);
            float fy0 = math.frac(offset);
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
        static void PrepareX(float pf, out float4 px, out float4 fx, out float fadeX)
        {
            float ix0 = math.floor(pf);
            float fx0 = math.frac(pf);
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
            float o0 = (math.hash(new uint2(seed, 0u)) & 65535u) * (1f / 256f);
            float o1 = (math.hash(new uint2(seed, 1u)) & 65535u) * (1f / 256f);
            return new float2(
                SampleAxis(px, fx, fadeX, o0),
                SampleAxis(px, fx, fadeX, o1));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 PerlinNoise3(uint seed, float pf)
        {
            PrepareX(pf, out var px, out var fx, out var fadeX);
            float o0 = (math.hash(new uint2(seed, 0u)) & 65535u) * (1f / 256f);
            float o1 = (math.hash(new uint2(seed, 1u)) & 65535u) * (1f / 256f);
            float o2 = (math.hash(new uint2(seed, 2u)) & 65535u) * (1f / 256f);
            return new float3(
                SampleAxis(px, fx, fadeX, o0),
                SampleAxis(px, fx, fadeX, o1),
                SampleAxis(px, fx, fadeX, o2));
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
