using System.Runtime.CompilerServices;
using Unity.IL2CPP.CompilerServices;
using UnityEngine;
using LitMotion.Adapters;

namespace LitMotion
{
    /// <summary>
    /// The main class of the LitMotion library that creates and configures motion.
    /// </summary>
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    public static partial class LMotion
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<float, NoOptions, FloatMotionAdapter> Create(float from, float to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<double, NoOptions, DoubleMotionAdapter> Create(double from, double to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<int, IntegerOptions, IntMotionAdapter> Create(int from, int to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<long, IntegerOptions, LongMotionAdapter> Create(long from, long to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector2, NoOptions, Vector2MotionAdapter> Create(Vector2 from, Vector2 to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector3, NoOptions, Vector3MotionAdapter> Create(Vector3 from, Vector3 to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector4, NoOptions, Vector4MotionAdapter> Create(Vector4 from, Vector4 to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Quaternion, NoOptions, QuaternionMotionAdapter> Create(Quaternion from, Quaternion to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Color, NoOptions, ColorMotionAdapter> Create(Color from, Color to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Rect, NoOptions, RectMotionAdapter> Create(Rect from, Rect to, float duration)
            => new(in from, in to, duration);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, TOptions, TAdapter> Create<TValue, TOptions, TAdapter>(in TValue from, in TValue to, float duration)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            return new MotionBuilder<TValue, TOptions, TAdapter>(in from, in to, duration);
        }
    }
}
