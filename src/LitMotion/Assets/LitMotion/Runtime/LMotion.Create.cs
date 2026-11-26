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
        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<float, NoOptions, FloatMotionAdapter> Create(float from, float to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentFloat();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<float, NoOptions, FloatMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<double, NoOptions, DoubleMotionAdapter> Create(double from, double to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentDouble();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<double, NoOptions, DoubleMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<int, IntegerOptions, IntMotionAdapter> Create(int from, int to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentInt();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<int, IntegerOptions, IntMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<long, IntegerOptions, LongMotionAdapter> Create(long from, long to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentLong();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<long, IntegerOptions, LongMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector2, NoOptions, Vector2MotionAdapter> Create(Vector2 from, Vector2 to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentVector2();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Vector2, NoOptions, Vector2MotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector3, NoOptions, Vector3MotionAdapter> Create(Vector3 from, Vector3 to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentVector3();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Vector3, NoOptions, Vector3MotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector4, NoOptions, Vector4MotionAdapter> Create(Vector4 from, Vector4 to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentVector4();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Vector4, NoOptions, Vector4MotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Quaternion, NoOptions, QuaternionMotionAdapter> Create(Quaternion from, Quaternion to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentQuaternion();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Quaternion, NoOptions, QuaternionMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Color, NoOptions, ColorMotionAdapter> Create(Color from, Color to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentColor();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Color, NoOptions, ColorMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Rect, NoOptions, RectMotionAdapter> Create(Rect from, Rect to, float duration)
        {
            var buffer = BuiltInBuilderPools.RentRect();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<Rect, NoOptions, RectMotionAdapter>(buffer);
        }

        /// <summary>
        /// Create a builder for building motion.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, TOptions, TAdapter> Create<TValue, TOptions, TAdapter>(in TValue from, in TValue to, float duration)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var buffer = MotionBuilderBuffer<TValue, TOptions>.Rent();
            buffer.StartValue = from;
            buffer.EndValue = to;
            buffer.Duration = duration;
            return new MotionBuilder<TValue, TOptions, TAdapter>(buffer);
        }
    }
}
