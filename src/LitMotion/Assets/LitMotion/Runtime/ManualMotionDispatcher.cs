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
            return dispatcher.GetOrCreateStorage<TValue, TOptions, TAdapter>().Create(ref builder);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleBind1<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            return dispatcher.GetOrCreateStorage<TValue, TOptions, TAdapter>().CreateBind1(ref builder, state, action);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleTransform<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, UnityEngine.Transform transform, byte targetKind)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            return dispatcher.GetOrCreateStorage<TValue, TOptions, TAdapter>().CreateTransform(ref builder, transform, targetKind);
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
        MotionStorageBase[] storagesById = new MotionStorageBase[8];
        FastListCore<MotionStorageBase> pendingStorages;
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
            Default.storagesById.AsSpan().Clear();
            Default.pendingStorages.Clear();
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
            GetOrCreateStorage<TValue, TOptions, TAdapter>().EnsureCapacity(capacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void MaterializePendingRunners()
        {
            var span = pendingStorages.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                runnerList.Add(span[i].CreateUpdateRunner());
            }
            pendingStorages.Clear();
        }

        /// <summary>
        /// Update all scheduled motions.
        /// </summary>
        /// <param name="deltaTime">Delta time</param>
        public void Update(double deltaTime)
        {
            var newTime = time + deltaTime;
            time = newTime;

            if (pendingStorages.Length > 0)
            {
                MaterializePendingRunners();
            }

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
            var pSpan = pendingStorages.AsSpan();
            for (int i = 0; i < pSpan.Length; i++)
            {
                pSpan[i].Reset();
            }

            var span = runnerList.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                span[i].Reset(0, 0, 0);
            }

            time = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionStorage<TValue, TOptions, TAdapter> GetOrCreateStorage<TValue, TOptions, TAdapter>()
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            int id = ManualRunnerTypeIndex<TValue, TOptions, TAdapter>.Index;
            var arr = storagesById;
            if ((uint)id < (uint)arr.Length)
            {
                var s = arr[id];
                if (s != null)
                {
                    return UnsafeUtility.As<MotionStorageBase, MotionStorage<TValue, TOptions, TAdapter>>(ref s);
                }
            }
            return CreateStorage<TValue, TOptions, TAdapter>(id);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        MotionStorage<TValue, TOptions, TAdapter> CreateStorage<TValue, TOptions, TAdapter>(int id)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            if (id >= storagesById.Length)
            {
                int newLen = storagesById.Length;
                while (newLen <= id) newLen *= 2;
                Array.Resize(ref storagesById, newLen);
            }

            var storage = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
            MotionManager.Register(storage);
            storagesById[id] = storage;
            pendingStorages.Add(storage);
            return storage;
        }
    }
}
