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

namespace LitMotion
{
    internal static class MotionBuilderFlags
    {
        public const byte Initialized = 1;
        public const byte ImmediateBind = 2;
        public const byte CancelOnError = 4;
        public const byte SkipValuesDuringDelay = 8;
        public const byte NonDefaultCore = 16;
        public const byte Shared = 32;
        public const byte Default = Initialized | ImmediateBind;
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal sealed class MotionBuilderCold
    {
        public object State1;
        public object State2;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;
        public AnimationCurve AnimationCurve;
#if LITMOTION_DEBUG
        public string DebugName;
#endif
        public float SharedDelay;
        public int SharedLoops;
        public Ease SharedEase;
        public LoopType SharedLoopType;
        public DelayType SharedDelayType;
        public byte SharedFlags;
        public IMotionScheduler SharedScheduler;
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
        internal TValue startValue;
        internal TValue endValue;
        internal TOptions options;
        internal float duration;
        internal float delay;
        internal int loops;
        internal Ease ease;
        internal LoopType loopType;
        internal DelayType delayType;
        internal MotionTimeKind timeKind;
        internal byte flags;
        internal byte stateCount;
        internal byte transformTarget;
        internal object tempState0;
        internal object tempAction;
        internal IMotionScheduler scheduler;
        internal MotionBuilderCold cold;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionBuilder(in TValue start, in TValue end, float duration)
        {
            this = default;
            startValue = start;
            endValue = end;
            this.duration = duration;
            loops = 1;
            flags = MotionBuilderFlags.Default;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        MotionBuilderCold GetOrCreateCold()
        {
            return cold ??= new MotionBuilderCold();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void BeginSharedConfig()
        {
            flags |= MotionBuilderFlags.Shared;
            SyncToShared();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void EndSharedConfig()
        {
            var c = cold;
            delay = c.SharedDelay;
            loops = c.SharedLoops;
            ease = c.SharedEase;
            loopType = c.SharedLoopType;
            delayType = c.SharedDelayType;
            flags = (byte)(c.SharedFlags & ~MotionBuilderFlags.Shared);
            scheduler = c.SharedScheduler;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly void SyncToShared()
        {
            var c = cold;
            c.SharedDelay = delay;
            c.SharedLoops = loops;
            c.SharedEase = ease;
            c.SharedLoopType = loopType;
            c.SharedDelayType = delayType;
            c.SharedFlags = flags;
            c.SharedScheduler = scheduler;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="ease">The type of easing</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithEase(Ease ease)
        {
            CheckEaseType(ease);
            CheckInitialized();
            this.ease = ease;
            byte f = (byte)(flags | MotionBuilderFlags.NonDefaultCore);
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="animationCurve">Animation curve</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithEase(AnimationCurve animationCurve)
        {
            CheckInitialized();
            GetOrCreateCold().AnimationCurve = animationCurve;
            ease = Ease.CustomAnimationCurve;
            byte f = (byte)(flags | MotionBuilderFlags.NonDefaultCore);
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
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
        public MotionBuilder<TValue, TOptions, TAdapter> WithDelay(float delay, DelayType delayType = DelayType.FirstLoop, bool skipValuesDuringDelay = true)
        {
            CheckInitialized();
            this.delay = delay;
            this.delayType = delayType;
            byte f = (byte)((flags & ~MotionBuilderFlags.SkipValuesDuringDelay) | MotionBuilderFlags.NonDefaultCore);
            if (skipValuesDuringDelay) f |= MotionBuilderFlags.SkipValuesDuringDelay;
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Specify the number of times the motion is repeated. If specified as less than 0, the motion will continue to play until manually completed or canceled.
        /// </summary>
        /// <param name="loops">Number of loops</param>
        /// <param name="loopType">Behavior at the end of each loop</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithLoops(int loops, LoopType loopType = LoopType.Restart)
        {
            CheckInitialized();
            this.loops = loops;
            this.loopType = loopType;
            byte f = (byte)(flags | MotionBuilderFlags.NonDefaultCore);
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Specify special parameters for each motion data.
        /// </summary>
        /// <param name="options">Option value to specify</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOptions(TOptions options)
        {
            CheckInitialized();
            this.options = options;
            return this;
        }

        /// <summary>
        /// Specify the callback when canceled.
        /// </summary>
        /// <param name="callback">Callback when canceled</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnCancel(Action callback)
        {
            CheckInitialized();
            GetOrCreateCold().OnCancelAction += callback;
            return this;
        }

        /// <summary>
        /// Specify the callback when playback ends.
        /// </summary>
        /// <param name="callback">Callback when playback ends</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnComplete(Action callback)
        {
            CheckInitialized();
            GetOrCreateCold().OnCompleteAction += callback;
            return this;
        }

        /// <summary>
        /// Specify a callback to be performed when each loop finishes.
        /// </summary>
        /// <param name="callback">Callback to be performed when each loop finishes.</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnLoopComplete(Action<int> callback)
        {
            CheckInitialized();
            GetOrCreateCold().OnLoopCompleteAction += callback;
            return this;
        }

        /// <summary>
        /// Cancel Motion when an exception occurs during Bind processing.
        /// </summary>
        /// <param name="cancelOnError">Whether to cancel on error</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithCancelOnError(bool cancelOnError = true)
        {
            CheckInitialized();
            byte f = (byte)(flags & ~MotionBuilderFlags.CancelOnError);
            if (cancelOnError) f |= MotionBuilderFlags.CancelOnError;
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Bind values immediately when scheduling the motion.
        /// </summary>
        /// <param name="immediateBind">Whether to bind on sheduling</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithImmediateBind(bool immediateBind = true)
        {
            CheckInitialized();
            byte f = (byte)(flags & ~MotionBuilderFlags.ImmediateBind);
            if (immediateBind) f |= MotionBuilderFlags.ImmediateBind;
            flags = f;
            if ((f & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Specifies the scheduler that schedule the motion.
        /// </summary>
        /// <param name="scheduler">Scheduler</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithScheduler(IMotionScheduler scheduler)
        {
            CheckInitialized();
            this.scheduler = scheduler;
            if ((flags & MotionBuilderFlags.Shared) != 0) SyncToShared();
            return this;
        }

        /// <summary>
        /// Specifies the name that will be displayed in the debugger.
        /// </summary>
        /// <param name="debugName">Debug name</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithDebugName(string debugName)
        {
#if LITMOTION_DEBUG
            CheckInitialized();
            GetOrCreateCold().DebugName = debugName;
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
            CheckInitialized();
            var handle = ScheduleMotion();
            flags = 0;
            return handle;
        }

        /// <summary>
        /// Create motion and bind it to a specific object, property, etc.
        /// </summary>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind(Action<TValue> action)
        {
            CheckInitialized();
            stateCount = 0;
            tempAction = action;
            var handle = ScheduleMotion();
            flags = 0;
            return handle;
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
            CheckInitialized();
            var handle = ScheduleBind1(state, action);
            flags = 0;
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle BindTransform(Transform transform, byte targetKind)
        {
            CheckInitialized();
            var handle = ScheduleTransform(transform, targetKind);
            flags = 0;
            return handle;
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            CheckInitialized();
            stateCount = 2;
            tempState0 = state0;
            tempAction = action;
            var c = GetOrCreateCold();
            c.State1 = state1;
            var handle = ScheduleMotion();
            flags = 0;
            return handle;
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            CheckInitialized();
            stateCount = 3;
            tempState0 = state0;
            tempAction = action;
            var c = GetOrCreateCold();
            c.State1 = state1;
            c.State2 = state2;
            var handle = ScheduleMotion();
            flags = 0;
            return handle;
        }

        /// <summary>
        /// Creates a MotionSettings from the values set in the builder.
        /// </summary>
        /// <returns>Configured MotionSettings</returns>
        public readonly MotionSettings<TValue, TOptions> ToMotionSettings()
        {
            CheckInitialized();
            return new MotionSettings<TValue, TOptions>()
            {
                StartValue = startValue,
                EndValue = endValue,
                Duration = duration,
                Options = options,
                Ease = ease,
                CustomEaseCurve = cold?.AnimationCurve,
                Delay = delay,
                DelayType = delayType,
                Loops = loops,
                LoopType = loopType,
                CancelOnError = (flags & MotionBuilderFlags.CancelOnError) != 0,
                SkipValuesDuringDelay = (flags & MotionBuilderFlags.SkipValuesDuringDelay) != 0,
                ImmediateBind = (flags & MotionBuilderFlags.ImmediateBind) != 0,
                Scheduler = scheduler,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle ScheduleBind1(object state, object action)
        {
            var sched = scheduler;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPlaying && !MotionDebugger.Enabled)
#else
            if (!MotionDebugger.Enabled)
#endif
            {
                if (sched == null && !MotionSchedulerFastState.HasCustomDefault)
                {
                    return MotionDispatcher.ScheduleUpdateBind1(ref this, state, action);
                }
                if (sched is ManualMotionDispatcherScheduler manualSched)
                {
                    return manualSched.ScheduleBind1(ref this, state, action);
                }
            }

            stateCount = 1;
            tempState0 = state;
            tempAction = action;
            return ScheduleMotionSlow();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle ScheduleTransform(Transform transform, byte targetKind)
        {
            var sched = scheduler;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPlaying && !MotionDebugger.Enabled)
#else
            if (!MotionDebugger.Enabled)
#endif
            {
                if (sched == null && !MotionSchedulerFastState.HasCustomDefault)
                {
                    return MotionDispatcher.ScheduleUpdateTransform(ref this, transform, targetKind);
                }
                if (sched is ManualMotionDispatcherScheduler manualSched)
                {
                    return manualSched.ScheduleTransform(ref this, transform, targetKind);
                }
            }

            transformTarget = targetKind;
            tempState0 = transform;
            return ScheduleMotionSlow();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleMotion()
        {
            var sched = scheduler;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPlaying && !MotionDebugger.Enabled)
#else
            if (!MotionDebugger.Enabled)
#endif
            {
                if (sched == null && !MotionSchedulerFastState.HasCustomDefault)
                {
                    return MotionDispatcher.ScheduleUpdate(ref this);
                }
                if (sched is ManualMotionDispatcherScheduler manualSched)
                {
                    return manualSched.Schedule(ref this);
                }
            }

            return ScheduleMotionSlow();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        MotionHandle ScheduleMotionSlow()
        {
            var sched = scheduler;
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

            return handle;
        }

        /// <summary>
        /// Dispose this builder.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            flags = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void CheckInitialized()
        {
            if ((flags & MotionBuilderFlags.Initialized) == 0) Error.MotionBuilderNotInitialized();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CheckEaseType(Ease ease)
        {
            if (ease is Ease.CustomAnimationCurve) Error.InvalidEaseType();
        }
    }
}
