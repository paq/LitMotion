using System;
using System.Runtime.CompilerServices;
using System.Threading;
using LitMotion.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.IL2CPP.CompilerServices;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class ManualRunnerTypeCounter
    {
        internal static int NextIdPlusOne;
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static class ManualRunnerTypeIndex<TValue, TOptions, TAdapter>
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        static int idPlusOne;

        public static int Index
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => idPlusOne != 0 ? idPlusOne - 1 : Init();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Init()
        {
            int assigned = Interlocked.Increment(ref ManualRunnerTypeCounter.NextIdPlusOne);
            int prev = Interlocked.CompareExchange(ref idPlusOne, assigned, 0);
            return (prev != 0 ? prev : assigned) - 1;
        }
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal sealed class ManualMotionDispatcherScheduler : IMotionScheduler
    {
        readonly ManualMotionDispatcher dispatcher;

        public ManualMotionDispatcherScheduler(ManualMotionDispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            return dispatcher.GetOrCreateRunner<TValue, TOptions, TAdapter>().Storage.Create(ref builder);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleBind1<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            return dispatcher.GetOrCreateRunner<TValue, TOptions, TAdapter>().Storage.CreateBind1(ref builder, state, action);
        }
    }

    /// <summary>
    /// Manually updatable MotionDispatcher
    /// </summary>
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    public sealed partial class ManualMotionDispatcher
    {
        /// <summary>
        /// Default ManualMotionDispatcher
        /// </summary>
#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup] // Singleton; its per-play state is reset by the lifecycle callbacks below.
#endif
        public static readonly ManualMotionDispatcher Default = new();

        /// <summary>
        /// MotionScheduler for scheduling to the dispatcher.
        /// </summary>
        public IMotionScheduler Scheduler => scheduler;

        readonly ManualMotionDispatcherScheduler scheduler;
        UpdateRunnerBase[] runnersById = new UpdateRunnerBase[8];
        FastListCore<UpdateRunnerBase> runnerList;

        public ManualMotionDispatcher()
        {
            scheduler = new(this);
        }

#if UNITY_7000_0_OR_NEWER
        [UnityEngine.OnEnteringPlayMode]
        static void ResetOnEnteringPlayMode() => ResetDefault();

        [UnityEngine.OnExitingPlayMode]
        static void ResetOnExitingPlayMode() => ResetDefault();

        static void ResetDefault()
        {
            // MotionManager is auto-cleaned with the other static state, so the runners
            // held by the persistent singleton must be rebuilt for the new session.
            Default.runnersById.AsSpan().Clear();
            Default.runnerList.Clear();
            Default.time = 0;
        }
#endif

        /// <summary>
        /// ManualMotionDispatcher time. It increases every time Update is called.
        /// </summary>
        public double Time
        {
            get => time;
            set
            {
                Update(value - time);
            }
        }

        double time;

        /// <summary>
        /// Ensures the storage capacity until it reaches at least capacity.
        /// </summary>
        /// <param name="capacity">The minimum capacity to ensure</param>
        public void EnsureStorageCapacity<TValue, TOptions, TAdapter>(int capacity)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            GetOrCreateRunner<TValue, TOptions, TAdapter>().Storage.EnsureCapacity(capacity);
        }

        /// <summary>
        /// Update all scheduled motions.
        /// </summary>
        /// <param name="deltaTime">Delta time</param>
        public void Update(double deltaTime)
        {
            var newTime = time + deltaTime;
            time = newTime;

            var count = runnerList.Length;
            if (count == 0) return;

            var arr = runnerList.AsArray();
            UpdateRunnerBatcher.UpdateRunners(arr, count, newTime, newTime, newTime);
        }

        /// <summary>
        /// Cancel all motions and reset data.
        /// </summary>
        public void Reset()
        {
            var span = runnerList.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                span[i].Reset(0, 0, 0);
            }

            time = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal UpdateRunner<TValue, TOptions, TAdapter> GetOrCreateRunner<TValue, TOptions, TAdapter>()
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            int id = ManualRunnerTypeIndex<TValue, TOptions, TAdapter>.Index;
            var arr = runnersById;
            if ((uint)id < (uint)arr.Length)
            {
                var r = arr[id];
                if (r != null)
                {
                    return UnsafeUtility.As<UpdateRunnerBase, UpdateRunner<TValue, TOptions, TAdapter>>(ref r);
                }
            }
            return CreateRunner<TValue, TOptions, TAdapter>(id);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        UpdateRunner<TValue, TOptions, TAdapter> CreateRunner<TValue, TOptions, TAdapter>(int id)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            if (id >= runnersById.Length)
            {
                int newLen = runnersById.Length;
                while (newLen <= id) newLen *= 2;
                Array.Resize(ref runnersById, newLen);
            }

            var storage = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
            MotionManager.Register(storage);

            var runner = new UpdateRunner<TValue, TOptions, TAdapter>(storage, 0, 0, 0);
            runnersById[id] = runner;
            runnerList.Add(runner);
            return runner;
        }
    }
}
