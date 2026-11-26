using System.Runtime.CompilerServices;
using UnityEngine;
using LitMotion.Adapters;

namespace LitMotion
{
    public static partial class LMotion
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<float, NoOptions, FloatMotionAdapter> Create(MotionSettings<float, NoOptions> settings) => Create<float, NoOptions, FloatMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<double, NoOptions, DoubleMotionAdapter> Create(MotionSettings<double, NoOptions> settings) => Create<double, NoOptions, DoubleMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<int, IntegerOptions, IntMotionAdapter> Create(MotionSettings<int, IntegerOptions> settings) => Create<int, IntegerOptions, IntMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<long, IntegerOptions, LongMotionAdapter> Create(MotionSettings<long, IntegerOptions> settings) => Create<long, IntegerOptions, LongMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector2, NoOptions, Vector2MotionAdapter> Create(MotionSettings<Vector2, NoOptions> settings) => Create<Vector2, NoOptions, Vector2MotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector3, NoOptions, Vector3MotionAdapter> Create(MotionSettings<Vector3, NoOptions> settings) => Create<Vector3, NoOptions, Vector3MotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Vector4, NoOptions, Vector4MotionAdapter> Create(MotionSettings<Vector4, NoOptions> settings) => Create<Vector4, NoOptions, Vector4MotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Quaternion, NoOptions, QuaternionMotionAdapter> Create(MotionSettings<Quaternion, NoOptions> settings) => Create<Quaternion, NoOptions, QuaternionMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Color, NoOptions, ColorMotionAdapter> Create(MotionSettings<Color, NoOptions> settings) => Create<Color, NoOptions, ColorMotionAdapter>(settings);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilder<Rect, NoOptions, RectMotionAdapter> Create(MotionSettings<Rect, NoOptions> settings) => Create<Rect, NoOptions, RectMotionAdapter>(settings);

        public static MotionBuilder<TValue, TOptions, TAdapter> Create<TValue, TOptions, TAdapter>(MotionSettings<TValue, TOptions> settings)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var b = new MotionBuilder<TValue, TOptions, TAdapter>
            {
                startValue = settings.StartValue,
                endValue = settings.EndValue,
                duration = settings.Duration,
                options = settings.Options,
                ease = settings.Ease,
                delay = settings.Delay,
                delayType = settings.DelayType,
                loops = settings.Loops,
                loopType = settings.LoopType,
                scheduler = settings.Scheduler,
            };
            byte f = MotionBuilderFlags.Initialized | MotionBuilderFlags.NonDefaultCore;
            if (settings.ImmediateBind) f |= MotionBuilderFlags.ImmediateBind;
            if (settings.CancelOnError) f |= MotionBuilderFlags.CancelOnError;
            if (settings.SkipValuesDuringDelay) f |= MotionBuilderFlags.SkipValuesDuringDelay;
            b.flags = f;
            if (settings.CustomEaseCurve != null)
            {
                b.cold = new MotionBuilderCold { AnimationCurve = settings.CustomEaseCurve };
            }
            return b;
        }
    }
}
