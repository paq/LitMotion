using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.IL2CPP.CompilerServices;
using UnityEngine;
using LitMotion.Collections;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LitMotion
{
    /// <summary>
    /// Motion dispatcher.
    /// </summary>
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    public static partial class MotionDispatcher
    {
#if UNITY_7000_0_OR_NEWER
        [AutoStaticsCleanup]
#endif
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
        static partial class StorageCache<TValue, TOptions, TAdapter>
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            public static MotionStorage<TValue, TOptions, TAdapter> initialization;
            public static MotionStorage<TValue, TOptions, TAdapter> earlyUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> fixedUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> preUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> update;
            public static MotionStorage<TValue, TOptions, TAdapter> preLateUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> postLateUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> timeUpdate;

            public static MotionStorage<TValue, TOptions, TAdapter> GetOrCreate(PlayerLoopTiming playerLoopTiming)
            {
                return playerLoopTiming switch
                {
                    PlayerLoopTiming.Initialization => initialization ?? CreateStorage(ref initialization),
                    PlayerLoopTiming.EarlyUpdate => earlyUpdate ?? CreateStorage(ref earlyUpdate),
                    PlayerLoopTiming.FixedUpdate => fixedUpdate ?? CreateStorage(ref fixedUpdate),
                    PlayerLoopTiming.PreUpdate => preUpdate ?? CreateStorage(ref preUpdate),
                    PlayerLoopTiming.Update => update ?? CreateStorage(ref update),
                    PlayerLoopTiming.PreLateUpdate => preLateUpdate ?? CreateStorage(ref preLateUpdate),
                    PlayerLoopTiming.PostLateUpdate => postLateUpdate ?? CreateStorage(ref postLateUpdate),
                    PlayerLoopTiming.TimeUpdate => timeUpdate ?? CreateStorage(ref timeUpdate),
                    _ => null,
                };
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static MotionStorage<TValue, TOptions, TAdapter> CreateStorage(ref MotionStorage<TValue, TOptions, TAdapter> storage)
            {
                var created = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
                MotionManager.Register(created);
                storage = created;
                return created;
            }
        }

        static FastListCore<MotionStorageBase> initializationPending;
        static FastListCore<MotionStorageBase> earlyUpdatePending;
        static FastListCore<MotionStorageBase> fixedUpdatePending;
        static FastListCore<MotionStorageBase> preUpdatePending;
        static FastListCore<MotionStorageBase> updatePending;
        static FastListCore<MotionStorageBase> preLateUpdatePending;
        static FastListCore<MotionStorageBase> postLateUpdatePending;
        static FastListCore<MotionStorageBase> timeUpdatePending;
        static FastListCore<MotionStorageBase> emptyPending;

        static FastListCore<UpdateRunnerBase> initializationRunners;
        static FastListCore<UpdateRunnerBase> earlyUpdateRunners;
        static FastListCore<UpdateRunnerBase> fixedUpdateRunners;
        static FastListCore<UpdateRunnerBase> preUpdateRunners;
        static FastListCore<UpdateRunnerBase> updateRunners;
        static FastListCore<UpdateRunnerBase> preLateUpdateRunners;
        static FastListCore<UpdateRunnerBase> postLateUpdateRunners;
        static FastListCore<UpdateRunnerBase> timeUpdateRunners;

        internal static FastListCore<UpdateRunnerBase> EmptyList;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ref FastListCore<MotionStorageBase> GetPendingStorageList(PlayerLoopTiming playerLoopTiming)
        {
            switch (playerLoopTiming)
            {
                default:
                    return ref emptyPending;
                case PlayerLoopTiming.Initialization:
                    return ref initializationPending;
                case PlayerLoopTiming.EarlyUpdate:
                    return ref earlyUpdatePending;
                case PlayerLoopTiming.FixedUpdate:
                    return ref fixedUpdatePending;
                case PlayerLoopTiming.PreUpdate:
                    return ref preUpdatePending;
                case PlayerLoopTiming.Update:
                    return ref updatePending;
                case PlayerLoopTiming.PreLateUpdate:
                    return ref preLateUpdatePending;
                case PlayerLoopTiming.PostLateUpdate:
                    return ref postLateUpdatePending;
                case PlayerLoopTiming.TimeUpdate:
                    return ref timeUpdatePending;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void QueuePendingRunner(PlayerLoopTiming playerLoopTiming, MotionStorageBase storage)
        {
            if (storage.isRunnerScheduled) return;
            storage.isRunnerScheduled = true;
            if (playerLoopTiming == PlayerLoopTiming.FixedUpdate)
            {
                storage.initTime = Time.fixedTimeAsDouble;
                storage.initUnscaledTime = Time.fixedUnscaledTimeAsDouble;
            }
            else
            {
                storage.initTime = Time.timeAsDouble;
                storage.initUnscaledTime = Time.unscaledTimeAsDouble;
            }
            storage.initRealtime = Time.realtimeSinceStartupAsDouble;
            GetPendingStorageList(playerLoopTiming).Add(storage);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void MaterializePendingRunners(ref FastListCore<MotionStorageBase> pendingList, ref FastListCore<UpdateRunnerBase> runnerList)
        {
            var span = pendingList.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                runnerList.Add(span[i].CreateUpdateRunner());
            }
            pendingList.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ref FastListCore<UpdateRunnerBase> GetRunnerList(PlayerLoopTiming playerLoopTiming)
        {
            // FastListCore<T> must be passed as ref
            switch (playerLoopTiming)
            {
                default:
                    return ref EmptyList;
                case PlayerLoopTiming.Initialization:
                    return ref initializationRunners;
                case PlayerLoopTiming.EarlyUpdate:
                    return ref earlyUpdateRunners;
                case PlayerLoopTiming.FixedUpdate:
                    return ref fixedUpdateRunners;
                case PlayerLoopTiming.PreUpdate:
                    return ref preUpdateRunners;
                case PlayerLoopTiming.Update:
                    return ref updateRunners;
                case PlayerLoopTiming.PreLateUpdate:
                    return ref preLateUpdateRunners;
                case PlayerLoopTiming.PostLateUpdate:
                    return ref postLateUpdateRunners;
                case PlayerLoopTiming.TimeUpdate:
                    return ref timeUpdateRunners;
            };
        }

#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup] // Keeps a user-registered handler across Play mode transitions.
#endif
        static Action<Exception> unhandledException;
#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup]
#endif
        static bool unhandledExceptionSet;
#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup] // Immutable lookup table.
#endif
        static PlayerLoopTiming[] playerLoopTimings;

        static PlayerLoopTiming[] GetPlayerLoopTimings()
        {
            return playerLoopTimings ??= (PlayerLoopTiming[])Enum.GetValues(typeof(PlayerLoopTiming));
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
            Clear();
        }

        /// <summary>
        /// Set handling of unhandled exceptions.
        /// </summary>
        public static void RegisterUnhandledExceptionHandler(Action<Exception> unhandledExceptionHandler)
        {
            unhandledException = unhandledExceptionHandler;
            unhandledExceptionSet = true;
        }

        /// <summary>
        /// Get handling of unhandled exceptions.
        /// </summary>
        public static Action<Exception> GetUnhandledExceptionHandler()
        {
            return unhandledExceptionSet ? unhandledException : DefaultUnhandledExceptionHandler;
        }

        static void DefaultUnhandledExceptionHandler(Exception exception)
        {
            Debug.LogException(exception);
        }

        /// <summary>
        /// Cancel all motions.
        /// </summary>
        public static void Clear()
        {
            foreach (var playerLoopTiming in GetPlayerLoopTimings())
            {
                // Sync with the current time so the next Update does not see the whole elapsed time as one delta.
                var isFixed = playerLoopTiming == PlayerLoopTiming.FixedUpdate;
                var time = isFixed ? Time.fixedTimeAsDouble : Time.timeAsDouble;
                var unscaledTime = isFixed ? Time.fixedUnscaledTimeAsDouble : Time.unscaledTimeAsDouble;
                var realtime = Time.realtimeSinceStartupAsDouble;

                var pSpan = GetPendingStorageList(playerLoopTiming).AsSpan();
                for (int i = 0; i < pSpan.Length; i++)
                {
                    var s = pSpan[i];
                    s.Reset();
                    s.initTime = time;
                    s.initUnscaledTime = unscaledTime;
                    s.initRealtime = realtime;
                }

                var span = GetRunnerList(playerLoopTiming).AsSpan();
                for (int i = 0; i < span.Length; i++)
                {
                    span[i].Reset(time, unscaledTime, realtime);
                }
            }
        }

        /// <summary>
        /// Ensures the storage capacity until it reaches at least `capacity`.
        /// </summary>
        /// <param name="capacity">The minimum capacity to ensure.</param>
        public static void EnsureStorageCapacity<TValue, TOptions, TAdapter>(int capacity)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            foreach (var playerLoopTiming in GetPlayerLoopTimings())
            {
                StorageCache<TValue, TOptions, TAdapter>.GetOrCreate(playerLoopTiming).EnsureCapacity(capacity);
            }
#if UNITY_EDITOR
            EditorMotionDispatcher.EnsureStorageCapacity<TValue, TOptions, TAdapter>(capacity);
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static MotionHandle ScheduleUpdate<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = StorageCache<TValue, TOptions, TAdapter>.update;
            if (storage == null || !storage.isRunnerScheduled)
            {
                storage = EnsureUpdateStorageAndRunner<TValue, TOptions, TAdapter>();
            }
            return storage.Create(ref builder);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static MotionHandle ScheduleUpdateBind1<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = StorageCache<TValue, TOptions, TAdapter>.update;
            if (storage == null || !storage.isRunnerScheduled)
            {
                storage = EnsureUpdateStorageAndRunner<TValue, TOptions, TAdapter>();
            }
            return storage.CreateBind1(ref builder, state, action);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static MotionHandle ScheduleUpdateTransform<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, Transform transform, byte targetKind)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = StorageCache<TValue, TOptions, TAdapter>.update;
            if (storage == null || !storage.isRunnerScheduled)
            {
                storage = EnsureUpdateStorageAndRunner<TValue, TOptions, TAdapter>();
            }
            return storage.CreateTransform(ref builder, transform, targetKind);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static MotionStorage<TValue, TOptions, TAdapter> EnsureUpdateStorageAndRunner<TValue, TOptions, TAdapter>()
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = StorageCache<TValue, TOptions, TAdapter>.update ?? StorageCache<TValue, TOptions, TAdapter>.CreateStorage(ref StorageCache<TValue, TOptions, TAdapter>.update);
            if (!storage.isRunnerScheduled)
            {
                QueuePendingRunner(PlayerLoopTiming.Update, storage);
            }
            return storage;
        }

        internal static MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder, PlayerLoopTiming playerLoopTiming)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            if (playerLoopTiming == PlayerLoopTiming.Update)
            {
                return ScheduleUpdate(ref builder);
            }

            var storage = StorageCache<TValue, TOptions, TAdapter>.GetOrCreate(playerLoopTiming);
            if (!storage.isRunnerScheduled)
            {
                QueuePendingRunner(playerLoopTiming, storage);
            }
            return storage.Create(ref builder);
        }

        internal static void Update(PlayerLoopTiming playerLoopTiming)
        {
#if UNITY_EDITOR
            if (!EditorApplication.isPlaying) return;
#endif
            ref var pendingList = ref GetPendingStorageList(playerLoopTiming);
            ref var runnerList = ref GetRunnerList(playerLoopTiming);
            if (pendingList.Length > 0)
            {
                MaterializePendingRunners(ref pendingList, ref runnerList);
            }

            var count = runnerList.Length;
            if (count == 0) return;

            var runners = runnerList.AsArray();
            var realtime = Time.realtimeSinceStartupAsDouble;
            if (playerLoopTiming == PlayerLoopTiming.FixedUpdate)
            {
                UpdateRunnerBatcher.UpdateRunners(runners, count, Time.fixedTimeAsDouble, Time.fixedUnscaledTimeAsDouble, realtime);
            }
            else
            {
                UpdateRunnerBatcher.UpdateRunners(runners, count, Time.timeAsDouble, Time.unscaledTimeAsDouble, realtime);
            }
        }
    }

#if UNITY_EDITOR
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    internal static partial class EditorMotionDispatcher
    {
#if UNITY_7000_0_OR_NEWER
        [AutoStaticsCleanup]
#endif
        static partial class Cache<TValue, TOptions, TAdapter>
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            static MotionStorage<TValue, TOptions, TAdapter> storage;
            static UpdateRunner<TValue, TOptions, TAdapter> updateRunner;

            public static MotionStorage<TValue, TOptions, TAdapter> GetOrCreateStorage()
            {
                if (storage == null)
                {
                    storage = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
                    MotionManager.Register(storage);
                }
                return storage;
            }

            public static void InitUpdateRunner()
            {
                if (updateRunner == null)
                {
                    var time = EditorApplication.timeSinceStartup;
                    updateRunner = new UpdateRunner<TValue, TOptions, TAdapter>(storage, time, time, time);
                    updateRunners.Add(updateRunner);
                }
            }
        }

        static FastListCore<UpdateRunnerBase> updateRunners;

        public static MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = Cache<TValue, TOptions, TAdapter>.GetOrCreateStorage();
            Cache<TValue, TOptions, TAdapter>.InitUpdateRunner();
            return storage.Create(ref builder);
        }

        public static void EnsureStorageCapacity<TValue, TOptions, TAdapter>(int capacity)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            Cache<TValue, TOptions, TAdapter>.GetOrCreateStorage().EnsureCapacity(capacity);
        }

        [InitializeOnLoadMethod]
        static void Init()
        {
            EditorApplication.update += Update;
        }

        static void Update()
        {
            var count = updateRunners.Length;
            if (count == 0) return;

            var runners = updateRunners.AsArray();
            var editorTime = EditorApplication.timeSinceStartup;
            UpdateRunnerBatcher.UpdateRunners(runners, count, editorTime, editorTime, Time.realtimeSinceStartupAsDouble);
        }
    }
#endif
}
