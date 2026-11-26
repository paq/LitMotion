// Unity 7 also diagnoses directives in inactive branches. Suppress only this
// legacy guard so older Unity keeps its original development-build behavior.
#pragma warning disable UAC0009
#if UNITY_7000_0_OR_NEWER
#if UNITY_ENABLE_CHECKS || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#elif DEVELOPMENT_BUILD || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#pragma warning restore UAC0009

using System;
using System.Runtime.CompilerServices;
using Unity.IL2CPP.CompilerServices;
using UnityEngine;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal abstract class MotionBuilderBufferBase
    {
        public uint Version;
        public float Duration;
        public Ease Ease;
        public MotionTimeKind TimeKind;
        public float Delay;
        public int Loops = 1;
        public DelayType DelayType;
        public LoopType LoopType;
        public readonly bool HasOptions;
        public readonly bool IsPrimary;
        public bool InUse;
        public bool CancelOnError;
        public bool SkipValuesDuringDelay;
        public bool ImmediateBind = true;
        public bool HasDirtyValues;
        public bool HasDirtyRefs;
        public byte StateCount;

        public object State0;
        public object State1;
        public object State2;
        public object UpdateAction;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;
        public AnimationCurve AnimationCurve;
        public IMotionScheduler Scheduler;

#if LITMOTION_DEBUG
        public string DebugName;
#endif

        protected MotionBuilderBufferBase(bool hasOptions, bool isPrimary)
        {
            HasOptions = hasOptions;
            IsPrimary = isPrimary;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool ResetBase()
        {
            Version++;
            if (Scheduler != null) Scheduler = null;

            if (HasDirtyValues)
            {
                HasDirtyValues = false;
                ImmediateBind = true;
                Ease = default;
                TimeKind = default;
                Delay = default;
                Loops = 1;
                DelayType = default;
                LoopType = default;
                CancelOnError = default;
                SkipValuesDuringDelay = default;
            }

            if (HasDirtyRefs)
            {
                ResetDirtyRefs();
            }

            return Version != uint.MaxValue;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ResetDirtyRefs()
        {
            HasDirtyRefs = false;
            if (State0 != null) State0 = null;
            if (StateCount > 1)
            {
                if (State1 != null) State1 = null;
                if (State2 != null) State2 = null;
            }
            StateCount = 0;

            if (UpdateAction != null) UpdateAction = null;
            if (OnLoopCompleteAction != null) OnLoopCompleteAction = null;
            if (OnCompleteAction != null) OnCompleteAction = null;
            if (OnCancelAction != null) OnCancelAction = null;
            if (AnimationCurve != null) AnimationCurve = null;

#if LITMOTION_DEBUG
            if (DebugName != null) DebugName = null;
#endif
        }
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup] // Managed object pool; safe to reuse between Play mode sessions.
#endif
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal unsafe sealed class MotionBuilderBuffer<TValue, TOptions> : MotionBuilderBufferBase
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
    {
        internal static MotionBuilderBuffer<TValue, TOptions> PrimarySlot;
        static MotionBuilderBuffer<TValue, TOptions> PoolRoot;

        public MotionBuilderBuffer(bool isPrimary)
            : base(typeof(TOptions) != typeof(NoOptions), isPrimary)
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<TValue, TOptions> Rent()
        {
            var primary = PrimarySlot;
            if (primary != null && !primary.InUse)
            {
                primary.InUse = true;
                return primary;
            }
            return RentSlow();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static MotionBuilderBuffer<TValue, TOptions> RentSlow()
        {
            var primary = PrimarySlot;
            if (primary == null)
            {
                primary = new MotionBuilderBuffer<TValue, TOptions>(true) { InUse = true };
                PrimarySlot = primary;
                return primary;
            }
            if (!primary.InUse)
            {
                primary.InUse = true;
                return primary;
            }

            var result = PoolRoot;
            if (result != null)
            {
                var next = result.NextNode;
                PoolRoot = next;
                if (next != null) result.NextNode = null;
                return result;
            }
            return new MotionBuilderBuffer<TValue, TOptions>(false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Return(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            if (buffer.HasOptions)
            {
                buffer.Options = default;
            }
            if (buffer.ResetBase() && buffer.IsPrimary)
            {
                buffer.InUse = false;
                return;
            }
            ReturnSlow(buffer);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ReturnSlow(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            if (buffer.Version != uint.MaxValue)
            {
                if (buffer.IsPrimary)
                {
                    buffer.InUse = false;
                    return;
                }
                var root = PoolRoot;
                if (root != null) buffer.NextNode = root;
                PoolRoot = buffer;
            }
            else if (buffer.IsPrimary)
            {
                PrimarySlot = new MotionBuilderBuffer<TValue, TOptions>(true);
            }
        }

        public MotionBuilderBuffer<TValue, TOptions> NextNode;
        public TValue StartValue;
        public TValue EndValue;
        public TOptions Options;
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static class BuiltInBuilderPools
    {
        static MotionBuilderBuffer<float, NoOptions> pFloat;
        static MotionBuilderBuffer<double, NoOptions> pDouble;
        static MotionBuilderBuffer<int, IntegerOptions> pInt;
        static MotionBuilderBuffer<long, IntegerOptions> pLong;
        static MotionBuilderBuffer<Vector2, NoOptions> pVec2;
        static MotionBuilderBuffer<Vector3, NoOptions> pVec3;
        static MotionBuilderBuffer<Vector4, NoOptions> pVec4;
        static MotionBuilderBuffer<Quaternion, NoOptions> pQuat;
        static MotionBuilderBuffer<Color, NoOptions> pColor;
        static MotionBuilderBuffer<Rect, NoOptions> pRect;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<float, NoOptions> RentFloat()
        {
            var p = pFloat;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pFloat);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<double, NoOptions> RentDouble()
        {
            var p = pDouble;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pDouble);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<int, IntegerOptions> RentInt()
        {
            var p = pInt;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pInt);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<long, IntegerOptions> RentLong()
        {
            var p = pLong;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pLong);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Vector2, NoOptions> RentVector2()
        {
            var p = pVec2;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pVec2);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Vector3, NoOptions> RentVector3()
        {
            var p = pVec3;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pVec3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Vector4, NoOptions> RentVector4()
        {
            var p = pVec4;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pVec4);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Quaternion, NoOptions> RentQuaternion()
        {
            var p = pQuat;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pQuat);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Color, NoOptions> RentColor()
        {
            var p = pColor;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pColor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<Rect, NoOptions> RentRect()
        {
            var p = pRect;
            if (p != null && !p.InUse && p.Version < uint.MaxValue - 1)
            {
                p.InUse = true;
                return p;
            }
            return RentSlowSync(ref pRect);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static MotionBuilderBuffer<TValue, TOptions> RentSlowSync<TValue, TOptions>(ref MotionBuilderBuffer<TValue, TOptions> localPrimary)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
        {
            var res = MotionBuilderBuffer<TValue, TOptions>.RentSlow();
            localPrimary = MotionBuilderBuffer<TValue, TOptions>.PrimarySlot;
            return res;
        }
    }

    /// <summary>
    /// Supports construction, scheduling, and binding of motion entities.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    /// <typeparam name="TAdapter">The type of adapter that support value animation</typeparam>
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    public struct MotionBuilder<TValue, TOptions, TAdapter> : IDisposable
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionBuilder(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            this.buffer = buffer;
            this.version = buffer.Version;
        }

        internal uint version;
        internal MotionBuilderBuffer<TValue, TOptions> buffer;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void ReturnBufferFast(MotionBuilderBuffer<TValue, TOptions> buf)
        {
            if (buf.HasOptions)
            {
                buf.Options = default;
            }
            if (buf.ResetBase() && buf.IsPrimary)
            {
                buf.InUse = false;
                return;
            }
            MotionBuilderBuffer<TValue, TOptions>.ReturnSlow(buf);
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="ease">The type of easing</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithEase(Ease ease)
        {
            CheckEaseType(ease);
            CheckBuffer();
            buffer.Ease = ease;
            buffer.HasDirtyValues = true;
            return this;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="animationCurve">Animation curve</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithEase(AnimationCurve animationCurve)
        {
            CheckBuffer();
            buffer.AnimationCurve = animationCurve;
            buffer.Ease = Ease.CustomAnimationCurve;
            buffer.HasDirtyValues = true;
            buffer.HasDirtyRefs = true;
            return this;
        }

        /// <summary>
        /// Specify the delay time when the motion starts.
        /// </summary>
        /// <param name="delay">Delay time (seconds)</param>
        /// <param name="delayType">Delay type</param>
        /// <param name="skipValuesDuringDelay">Whether to skip updating values during the delay time</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithDelay(float delay, DelayType delayType = DelayType.FirstLoop, bool skipValuesDuringDelay = true)
        {
            CheckBuffer();
            buffer.Delay = delay;
            buffer.DelayType = delayType;
            buffer.SkipValuesDuringDelay = skipValuesDuringDelay;
            buffer.HasDirtyValues = true;
            return this;
        }

        /// <summary>
        /// Specify the number of times the motion is repeated. If specified as less than 0, the motion will continue to play until manually completed or canceled.
        /// </summary>
        /// <param name="loops">Number of loops</param>
        /// <param name="loopType">Behavior at the end of each loop</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithLoops(int loops, LoopType loopType = LoopType.Restart)
        {
            CheckBuffer();
            buffer.Loops = loops;
            buffer.LoopType = loopType;
            buffer.HasDirtyValues = true;
            return this;
        }

        /// <summary>
        /// Specify special parameters for each motion data.
        /// </summary>
        /// <param name="options">Option value to specify</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOptions(TOptions options)
        {
            CheckBuffer();
            buffer.Options = options;
            return this;
        }

        /// <summary>
        /// Specify the callback when canceled.
        /// </summary>
        /// <param name="callback">Callback when canceled</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnCancel(Action callback)
        {
            CheckBuffer();
            buffer.OnCancelAction += callback;
            buffer.HasDirtyRefs = true;
            return this;
        }

        /// <summary>
        /// Specify the callback when playback ends.
        /// </summary>
        /// <param name="callback">Callback when playback ends</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnComplete(Action callback)
        {
            CheckBuffer();
            buffer.OnCompleteAction += callback;
            buffer.HasDirtyRefs = true;
            return this;
        }

        /// <summary>
        /// Specify a callback to be performed when each loop finishes.
        /// </summary>
        /// <param name="callback">Callback to be performed when each loop finishes.</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnLoopComplete(Action<int> callback)
        {
            CheckBuffer();
            buffer.OnLoopCompleteAction += callback;
            buffer.HasDirtyRefs = true;
            return this;
        }

        /// <summary>
        /// Cancel Motion when an exception occurs during Bind processing.
        /// </summary>
        /// <param name="cancelOnError">Whether to cancel on error</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithCancelOnError(bool cancelOnError = true)
        {
            CheckBuffer();
            buffer.CancelOnError = cancelOnError;
            buffer.HasDirtyValues = true;
            return this;
        }

        /// <summary>
        /// Bind values immediately when scheduling the motion.
        /// </summary>
        /// <param name="immediateBind">Whether to bind on sheduling</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithImmediateBind(bool immediateBind = true)
        {
            CheckBuffer();
            buffer.ImmediateBind = immediateBind;
            buffer.HasDirtyValues = true;
            return this;
        }

        /// <summary>
        /// Specifies the scheduler that schedule the motion.
        /// </summary>
        /// <param name="scheduler">Scheduler</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithScheduler(IMotionScheduler scheduler)
        {
            CheckBuffer();
            buffer.Scheduler = scheduler;
            return this;
        }

        /// <summary>
        /// Specifies the name that will be displayed in the debugger.
        /// </summary>
        /// <param name="debugName">Debug name</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithDebugName(string debugName)
        {
#if LITMOTION_DEBUG
            CheckBuffer();
            buffer.DebugName = debugName;
            buffer.HasDirtyRefs = true;
#endif
            return this;
        }

        /// <summary>
        /// Create motion and play it without binding it to a specific object.
        /// </summary>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle RunWithoutBinding()
        {
            CheckBuffer();
            return ScheduleMotion();
        }

        /// <summary>
        /// Create motion and bind it to a specific object, property, etc.
        /// </summary>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind(Action<TValue> action)
        {
            CheckBuffer();
            SetCallbackData(action);
            return ScheduleMotion();
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState">Type of state</typeparam>
        /// <param name="state">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState>(TState state, Action<TValue, TState> action)
            where TState : class
        {
            CheckBuffer();
            return ScheduleBind1(state, action);
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState0">Type of state</typeparam>
        /// <typeparam name="TState1">Type of state</typeparam>
        /// <param name="state0">Motion state</param>
        /// <param name="state1">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            CheckBuffer();
            SetCallbackData(state0, state1, action);
            return ScheduleMotion();
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState0">Type of state</typeparam>
        /// <typeparam name="TState1">Type of state</typeparam>
        /// <typeparam name="TState2">Type of state</typeparam>
        /// <param name="state0">Motion state</param>
        /// <param name="state1">Motion state</param>
        /// <param name="state2">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            CheckBuffer();
            SetCallbackData(state0, state1, state2, action);
            return ScheduleMotion();
        }

        /// <summary>
        /// Creates a MotionSettings from the values set in the builder.
        /// </summary>
        /// <returns>Configured MotionSettings</returns>
        public readonly MotionSettings<TValue, TOptions> ToMotionSettings()
        {
            CheckBuffer();
            var buf = buffer;
            return new MotionSettings<TValue, TOptions>()
            {
                StartValue = buf.StartValue,
                EndValue = buf.EndValue,
                Duration = buf.Duration,
                Options = buf.Options,
                Ease = buf.Ease,
                CustomEaseCurve = buf.AnimationCurve,
                Delay = buf.Delay,
                DelayType = buf.DelayType,
                Loops = buf.Loops,
                LoopType = buf.LoopType,
                CancelOnError = buf.CancelOnError,
                SkipValuesDuringDelay = buf.SkipValuesDuringDelay,
                ImmediateBind = buf.ImmediateBind,
                Scheduler = buf.Scheduler,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle ScheduleBind1(object state, object action)
        {
            var buf = buffer;
            var sched = buf.Scheduler;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPlaying && !MotionDebugger.Enabled)
#else
            if (!MotionDebugger.Enabled)
#endif
            {
                if (sched == null && !MotionSchedulerFastState.HasCustomDefault)
                {
                    var handle = MotionDispatcher.ScheduleUpdateBind1(ref this, state, action);
                    ReturnBufferFast(buf);
                    return handle;
                }
                if (sched is ManualMotionDispatcherScheduler manualSched)
                {
                    var handle = manualSched.ScheduleBind1(ref this, state, action);
                    ReturnBufferFast(buf);
                    return handle;
                }
            }

            buf.StateCount = 1;
            buf.State0 = state;
            buf.UpdateAction = action;
            buf.HasDirtyRefs = true;
            return ScheduleMotionSlow();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleMotion()
        {
            var buf = buffer;
            var sched = buf.Scheduler;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPlaying && !MotionDebugger.Enabled)
#else
            if (!MotionDebugger.Enabled)
#endif
            {
                if (sched == null && !MotionSchedulerFastState.HasCustomDefault)
                {
                    var handle = MotionDispatcher.ScheduleUpdate(ref this);
                    ReturnBufferFast(buf);
                    return handle;
                }
                if (sched is ManualMotionDispatcherScheduler manualSched)
                {
                    var handle = manualSched.Schedule(ref this);
                    ReturnBufferFast(buf);
                    return handle;
                }
            }

            return ScheduleMotionSlow();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        MotionHandle ScheduleMotionSlow()
        {
            var buf = buffer;
            var sched = buf.Scheduler;
            MotionHandle handle;

            if (sched == null)
            {
#if UNITY_EDITOR
                if (!UnityEditor.EditorApplication.isPlaying)
                {
                    handle = EditorMotionDispatcher.Schedule(ref this);
                }
                else if (!MotionSchedulerFastState.HasCustomDefault)
                {
                    handle = MotionDispatcher.ScheduleUpdate(ref this);
                }
                else
                {
                    handle = MotionScheduler.DefaultScheduler.Schedule(ref this);
                }
#else
                if (!MotionSchedulerFastState.HasCustomDefault)
                {
                    handle = MotionDispatcher.ScheduleUpdate(ref this);
                }
                else
                {
                    handle = MotionScheduler.DefaultScheduler.Schedule(ref this);
                }
#endif
            }
            else
            {
                handle = sched.Schedule(ref this);
            }

            if (MotionDebugger.Enabled)
            {
                MotionDebugger.AddTracking(handle, sched);
            }

            ReturnBufferFast(buf);
            return handle;
        }

        /// <summary>
        /// Dispose this builder. You need to call this manually after calling Preserve or if you have never created a motion data.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            var buf = buffer;
            if (buf == null || buf.Version != version) return;
            ReturnBufferFast(buf);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData(Action<TValue> action)
        {
            var buf = buffer;
            buf.StateCount = 0;
            buf.UpdateAction = action;
            buf.HasDirtyRefs = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState>(TState state, Action<TValue, TState> action)
            where TState : class
        {
            var buf = buffer;
            buf.StateCount = 1;
            buf.State0 = state;
            buf.UpdateAction = action;
            buf.HasDirtyRefs = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            var buf = buffer;
            buf.StateCount = 2;
            buf.State0 = state0;
            buf.State1 = state1;
            buf.UpdateAction = action;
            buf.HasDirtyRefs = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            var buf = buffer;
            buf.StateCount = 3;
            buf.State0 = state0;
            buf.State1 = state1;
            buf.State2 = state2;
            buf.UpdateAction = action;
            buf.HasDirtyRefs = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void CheckBuffer()
        {
            var buf = buffer;
            if (buf == null || buf.Version != version) Error.MotionBuilderNotInitialized();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CheckEaseType(Ease ease)
        {
            if (ease is Ease.CustomAnimationCurve) Error.InvalidEaseType();
        }
    }
}
