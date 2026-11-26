using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using LitMotion;
using LitMotion.Adapters;

[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Vector2, NoOptions, Vector2MotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Vector3, NoOptions, Vector3MotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Vector4, NoOptions, Vector4MotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Quaternion, NoOptions, QuaternionMotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Color, NoOptions, ColorMotionAdapter>))]
[assembly: RegisterGenericJobType(typeof(MotionUpdateJob<Rect, NoOptions, RectMotionAdapter>))]

namespace LitMotion.Adapters
{
    public readonly struct Vector2MotionAdapter : IMotionAdapter<Vector2, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector2 Evaluate(ref Vector2 startValue, ref Vector2 endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            return new Vector2(
                startValue.x + (endValue.x - startValue.x) * context.Progress,
                startValue.y + (endValue.y - startValue.y) * context.Progress);
        }
    }

    public readonly struct Vector3MotionAdapter : IMotionAdapter<Vector3, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector3 Evaluate(ref Vector3 startValue, ref Vector3 endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            return new Vector3(
                startValue.x + (endValue.x - startValue.x) * context.Progress,
                startValue.y + (endValue.y - startValue.y) * context.Progress,
                startValue.z + (endValue.z - startValue.z) * context.Progress);
        }
    }

    public readonly struct Vector4MotionAdapter : IMotionAdapter<Vector4, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector4 Evaluate(ref Vector4 startValue, ref Vector4 endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            return new Vector4(
                startValue.x + (endValue.x - startValue.x) * context.Progress,
                startValue.y + (endValue.y - startValue.y) * context.Progress,
                startValue.z + (endValue.z - startValue.z) * context.Progress,
                startValue.w + (endValue.w - startValue.w) * context.Progress);
        }
    }

    public readonly struct QuaternionMotionAdapter : IMotionAdapter<Quaternion, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Quaternion Evaluate(ref Quaternion startValue, ref Quaternion endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            float4 a = new float4(startValue.x, startValue.y, startValue.z, startValue.w);
            float4 b = new float4(endValue.x, endValue.y, endValue.z, endValue.w);
            if (math.dot(a, b) < 0f) b = -b;
            float4 r = a + context.Progress * (b - a);
            float lenSq = math.dot(r, r);
            r = lenSq > 1.17549435E-38f ? r * math.rsqrt(lenSq) : new float4(0f, 0f, 0f, 1f);
            return new Quaternion(r.x, r.y, r.z, r.w);
        }
    }

    public readonly struct ColorMotionAdapter : IMotionAdapter<Color, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Color Evaluate(ref Color startValue, ref Color endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            return new Color(
                startValue.r + (endValue.r - startValue.r) * context.Progress,
                startValue.g + (endValue.g - startValue.g) * context.Progress,
                startValue.b + (endValue.b - startValue.b) * context.Progress,
                startValue.a + (endValue.a - startValue.a) * context.Progress);
        }
    }

    public readonly struct RectMotionAdapter : IMotionAdapter<Rect, NoOptions>
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Rect Evaluate(ref Rect startValue, ref Rect endValue, ref NoOptions options, in MotionEvaluationContext context)
        {
            var x = math.lerp(startValue.x, endValue.x, context.Progress);
            var y = math.lerp(startValue.y, endValue.y, context.Progress);
            var width = math.lerp(startValue.width, endValue.width, context.Progress);
            var height = math.lerp(startValue.height, endValue.height, context.Progress);

            return new Rect(x, y, width, height);
        }
    }
}