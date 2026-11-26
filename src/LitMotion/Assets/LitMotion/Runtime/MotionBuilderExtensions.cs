using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.IL2CPP.CompilerServices;

namespace LitMotion
{
    /// <summary>
    /// Provides additional Bind methods for MotionBuilder.
    /// </summary>
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    public static class MotionBuilderExtensions
    {
        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe static MotionHandle Bind<TValue, TOptions, TAdapter, TState>(this MotionBuilder<TValue, TOptions, TAdapter> builder, TState state, Action<TValue, TState> action)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
            where TState : struct
        {
            return builder.Bind(Box.Create(state), action, static (value, state, action) => action(value, state.Value));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, IntegerOptions, TAdapter> WithRoundingMode<TValue, TAdapter>(this MotionBuilder<TValue, IntegerOptions, TAdapter> builder, RoundingMode roundingMode)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, IntegerOptions>
        {
            builder.CheckInitialized();
            builder.options.RoundingMode = roundingMode;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, PunchOptions, TAdapter> WithFrequency<TValue, TAdapter>(this MotionBuilder<TValue, PunchOptions, TAdapter> builder, int frequency)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, PunchOptions>
        {
            builder.CheckInitialized();
            builder.options.Frequency = frequency;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, PunchOptions, TAdapter> WithDampingRatio<TValue, TAdapter>(this MotionBuilder<TValue, PunchOptions, TAdapter> builder, float dampingRatio)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, PunchOptions>
        {
            builder.CheckInitialized();
            builder.options.DampingRatio = dampingRatio;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, ShakeOptions, TAdapter> WithShakeMode<TValue, TAdapter>(this MotionBuilder<TValue, ShakeOptions, TAdapter> builder, ShakeMode shakeMode)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, ShakeOptions>
        {
            builder.CheckInitialized();
            builder.options.ShakeMode = shakeMode;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, ShakeOptions, TAdapter> WithFrequency<TValue, TAdapter>(this MotionBuilder<TValue, ShakeOptions, TAdapter> builder, int frequency)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, ShakeOptions>
        {
            builder.CheckInitialized();
            builder.options.Frequency = frequency;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, ShakeOptions, TAdapter> WithDampingRatio<TValue, TAdapter>(this MotionBuilder<TValue, ShakeOptions, TAdapter> builder, float dampingRatio)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, ShakeOptions>
        {
            builder.CheckInitialized();
            builder.options.DampingRatio = dampingRatio;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, ShakeOptions, TAdapter> WithRandomSeed<TValue, TAdapter>(this MotionBuilder<TValue, ShakeOptions, TAdapter> builder, uint seed)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, ShakeOptions>
        {
            builder.CheckInitialized();
            builder.options.RandomSeed = seed;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, StringOptions, TAdapter> WithRichText<TValue, TAdapter>(this MotionBuilder<TValue, StringOptions, TAdapter> builder, bool richTextEnabled = true)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, StringOptions>
        {
            builder.CheckInitialized();
            builder.options.RichTextEnabled = richTextEnabled;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, StringOptions, TAdapter> WithRandomSeed<TValue, TAdapter>(this MotionBuilder<TValue, StringOptions, TAdapter> builder, uint seed)
           where TValue : unmanaged
           where TAdapter : unmanaged, IMotionAdapter<TValue, StringOptions>
        {
            builder.CheckInitialized();
            builder.options.RandomSeed = seed;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, StringOptions, TAdapter> WithScrambleChars<TValue, TAdapter>(this MotionBuilder<TValue, StringOptions, TAdapter> builder, ScrambleMode scrambleMode)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, StringOptions>
        {
            if (scrambleMode == ScrambleMode.Custom) Error.InvalidScrambleMode();
            builder.CheckInitialized();
            builder.options.ScrambleMode = scrambleMode;
            return builder;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<TValue, StringOptions, TAdapter> WithScrambleChars<TValue, TAdapter>(this MotionBuilder<TValue, StringOptions, TAdapter> builder, FixedString64Bytes customScrambleChars)
            where TValue : unmanaged
            where TAdapter : unmanaged, IMotionAdapter<TValue, StringOptions>
        {
            builder.CheckInitialized();
            ref var options = ref builder.options;
            options.ScrambleMode = ScrambleMode.Custom;
            options.CustomScrambleChars = customScrambleChars;
            return builder;
        }
    }
}
