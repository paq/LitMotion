using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LitMotion.Adapters;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
using AnimationCurveData = LitMotion.Collections.NativeAnimationCurve;
#else
using AnimationCurveData = LitMotion.Collections.UnsafeAnimationCurve;
#endif

namespace LitMotion
{
    internal interface IUpdateRunner
    {
        IMotionStorage Storage { get; }
        public void Update(double time, double unscaledTime, double realtime);
        public void Reset(double time, double unscaledTime, double realtime);
    }

    internal abstract class UpdateRunnerBase : IUpdateRunner
    {
        protected double prevTime;
        protected double prevUnscaledTime;
        protected double prevRealtime;

        public abstract IMotionStorage UntypedStorage { get; }
        IMotionStorage IUpdateRunner.Storage => UntypedStorage;
        public abstract void Update(double time, double unscaledTime, double realtime);
        public abstract void Reset(double time, double unscaledTime, double realtime);
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static partial class UpdateRunnerNativeMemory
    {
        static bool isInitialized;
        static readonly Stack<IDisposable> disposables = new();

        public static void Register(IDisposable disposable)
        {
            if (!isInitialized)
            {
#if UNITY_7000_0_OR_NEWER
#if !UNITY_EDITOR
                UnityEngine.Application.quitting += DisposeAll;
#endif
#elif UNITY_EDITOR
                UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += DisposeAll;
#else
                UnityEngine.Application.quitting += DisposeAll;
#endif
                isInitialized = true;
            }
            disposables.Push(disposable);
        }

#if UNITY_7000_0_OR_NEWER
        [UnityEngine.OnExitingPlayMode]
#endif
        static void DisposeAll()
        {
            while (disposables.TryPop(out var d))
            {
                d.Dispose();
            }
        }
    }

    internal sealed unsafe class UpdateRunner<TValue, TOptions, TAdapter> : UpdateRunnerBase, IDisposable
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int StackAllocCompletedLimit = 512;

        static int ResolveAdapterKind()
        {
            var t = typeof(TAdapter);
            if (t == typeof(FloatMotionAdapter)) return 1;
            if (t == typeof(DoubleMotionAdapter)) return 2;
            if (t == typeof(IntMotionAdapter)) return 3;
            if (t == typeof(LongMotionAdapter)) return 4;
            if (t == typeof(Vector2MotionAdapter)) return 5;
            if (t == typeof(Vector3MotionAdapter)) return 6;
            if (t == typeof(Vector4MotionAdapter) || t == typeof(ColorMotionAdapter) || t == typeof(RectMotionAdapter)) return 7;
            if (t == typeof(QuaternionMotionAdapter)) return 8;
            if (t == typeof(FloatPunchMotionAdapter)) return 9;
            if (t == typeof(Vector2PunchMotionAdapter)) return 10;
            if (t == typeof(Vector3PunchMotionAdapter)) return 11;
            if (t == typeof(FloatShakeMotionAdapter)) return 12;
            if (t == typeof(Vector2ShakeMotionAdapter)) return 13;
            if (t == typeof(Vector3ShakeMotionAdapter)) return 14;
            if (t == typeof(FixedString32BytesMotionAdapter)) return 15;
            if (t == typeof(FixedString64BytesMotionAdapter)) return 16;
            if (t == typeof(FixedString128BytesMotionAdapter)) return 17;
            if (t == typeof(FixedString512BytesMotionAdapter)) return 18;
            if (t == typeof(FixedString4096BytesMotionAdapter)) return 19;
            return 0;
        }

        public UpdateRunner(MotionStorage<TValue, TOptions, TAdapter> storage, double time, double unscaledTime, double realtime)
        {
            this.storage = storage;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;

            int kind = ResolveAdapterKind();
            adapterKind = kind;
            parallelThreshold = kind is >= 1 and <= 11 ? 16384 : 2048;
            launcher = BurstMotionKernels.GetLauncher(kind);
        }

        readonly MotionStorage<TValue, TOptions, TAdapter> storage;
        readonly int adapterKind;
        readonly int parallelThreshold;
        readonly ManagedKernelLauncher launcher;

        NativeArray<TValue> parallelOutput;
        NativeList<int> parallelCompletedList;
        int* parallelSpecialFlagPtr;
        bool registeredCleanup;

        public MotionStorage<TValue, TOptions, TAdapter> Storage => storage;
        public override IMotionStorage UntypedStorage => storage;

        public override void Update(double time, double unscaledTime, double realtime)
        {
            var s = storage;
            var count = s.Count;
            if (count == 0 || (s.SequenceMotionCount == count && !s.HasPendingRemovals))
            {
                prevTime = time;
                prevUnscaledTime = unscaledTime;
                prevRealtime = realtime;
                return;
            }

            var deltaTime = time - prevTime;
            var unscaledDeltaTime = unscaledTime - prevUnscaledTime;
            var realDeltaTime = realtime - prevRealtime;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;

            byte fastMode = s.GetFastMode();
            s.ClearPendingRemovals();

            if (count < parallelThreshold)
            {
                if (fastMode != 0)
                {
                    ExecuteSingleThreadCore(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, null, fastMode);
                }
                else if (count <= StackAllocCompletedLimit)
                {
                    int* completedPtr = stackalloc int[count];
                    ExecuteSingleThreadCore(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, completedPtr, 0);
                }
                else
                {
                    ExecuteSingleThreadLargeCompleted(s, count, deltaTime, unscaledDeltaTime, realDeltaTime);
                }
            }
            else
            {
                UpdateParallel(count, deltaTime, unscaledDeltaTime, realDeltaTime, fastMode);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ExecuteSingleThreadLargeCompleted(MotionStorage<TValue, TOptions, TAdapter> s, int count, double deltaTime, double unscaledDeltaTime, double realDeltaTime)
        {
            fixed (int* completedPtr = s.GetCompletedIndexArray(count))
            {
                ExecuteSingleThreadCore(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, completedPtr, 0);
            }
        }

        void ExecuteSingleThreadCore(
            MotionStorage<TValue, TOptions, TAdapter> s,
            int count,
            double deltaTime,
            double unscaledDeltaTime,
            double realDeltaTime,
            int* completedPtr,
            byte fastMode)
        {
            var kernel = launcher;
            bool hasBoundCallbacks = s.UpdateActionCount > 0;

            BurstStepContext ctx;
            ctx.DeltaTime = deltaTime;
            ctx.UnscaledDeltaTime = unscaledDeltaTime;
            ctx.RealDeltaTime = realDeltaTime;
            ctx.OptionsPtr = null;
            ctx.CurvesPtr = null;
            ctx.CompletedPtr = completedPtr;
            ctx.Count = count;
            ctx.CompletedCount = 0;
            ctx.Flags = 0u;
            ctx.FastMode = fastMode;
            ctx.UniformEase = s.uniformEase;

            fixed (MotionData* corePtr = s.GetCoreArray())
            {
                if (!hasBoundCallbacks && kernel != null)
                {
                    BurstMotionKernels.UpdateNoOutput(corePtr, &ctx);

                    if (ctx.Flags != 0)
                    {
                        if ((ctx.Flags & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                        if ((ctx.Flags & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                        {
                            InvokeCallbacksNoOutput(corePtr, s.GetManagedDataArray(), count);
                        }
                    }
                }
                else
                {
                    fixed (MotionValuePair<TValue>* valuesPtr = s.GetValuesArray())
                    {
                        if (s.GetOptionsArray() == null && s.GetCurvesArray() == null && count * sizeof(TValue) <= 2048 && kernel != null)
                        {
                            byte* stackOut = stackalloc byte[count * sizeof(TValue)];
                            kernel(corePtr, (byte*)valuesPtr, stackOut, &ctx);
                            DispatchManagedCallbacks(s, corePtr, (TValue*)stackOut, count, ctx.Flags, hasBoundCallbacks);
                        }
                        else
                        {
                            ExecuteSingleThreadWithOptionsOrHeap(s, kernel, corePtr, valuesPtr, &ctx, count, hasBoundCallbacks);
                        }
                    }
                }
            }

            if (ctx.CompletedCount > 0)
            {
                s.RemoveAll(completedPtr, ctx.CompletedCount);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ExecuteSingleThreadWithOptionsOrHeap(
            MotionStorage<TValue, TOptions, TAdapter> s,
            ManagedKernelLauncher kernel,
            MotionData* corePtr,
            MotionValuePair<TValue>* valuesPtr,
            BurstStepContext* ctx,
            int count,
            bool hasBoundCallbacks)
        {
            fixed (TOptions* optionsPtr = s.GetOptionsArray())
            fixed (AnimationCurveData* curvesPtr = s.GetCurvesArray())
            {
                ctx->OptionsPtr = optionsPtr;
                ctx->CurvesPtr = curvesPtr;

                if (count * sizeof(TValue) <= 2048)
                {
                    byte* stackOut = stackalloc byte[count * sizeof(TValue)];
                    if (kernel != null)
                    {
                        kernel(corePtr, (byte*)valuesPtr, stackOut, ctx);
                    }
                    else
                    {
                        DispatchGenericAdapter(corePtr, valuesPtr, optionsPtr, (TValue*)stackOut, ctx);
                    }
                    DispatchManagedCallbacks(s, corePtr, (TValue*)stackOut, count, ctx->Flags, hasBoundCallbacks);
                }
                else
                {
                    fixed (TValue* outputPtr = s.GetOutputArray(count))
                    {
                        if (kernel != null)
                        {
                            kernel(corePtr, (byte*)valuesPtr, (byte*)outputPtr, ctx);
                        }
                        else
                        {
                            DispatchGenericAdapter(corePtr, valuesPtr, optionsPtr, outputPtr, ctx);
                        }
                        DispatchManagedCallbacks(s, corePtr, outputPtr, count, ctx->Flags, hasBoundCallbacks);
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void DispatchManagedCallbacks(
            MotionStorage<TValue, TOptions, TAdapter> s,
            MotionData* corePtr,
            TValue* outputPtr,
            int count,
            uint flags,
            bool hasBoundCallbacks)
        {
            if ((flags & BurstMotionKernels.FlagHasCompleted) != 0)
            {
                s.MarkPendingRemovals();
            }

            if ((flags & BurstMotionKernels.FlagHasSpecial) == 0)
            {
                if (hasBoundCallbacks)
                {
                    InvokeCallbacksPlaying(s, outputPtr, count);
                }
            }
            else if (hasBoundCallbacks || ((flags & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged))
            {
                InvokeCallbacks(s, corePtr, outputPtr, 0, count);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void DispatchGenericAdapter(
            MotionData* corePtr,
            MotionValuePair<TValue>* valuesPtr,
            TOptions* optionsPtr,
            TValue* outputPtr,
            BurstStepContext* ctx)
        {
            int count = ctx->Count;
            var progresses = new NativeArray<float>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var times = new NativeArray<double>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var activeMask = new NativeArray<byte>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            try
            {
                var pPtr = (float*)progresses.GetUnsafePtr();
                var tPtr = (double*)times.GetUnsafePtr();
                var mPtr = (byte*)activeMask.GetUnsafePtr();

                BurstMotionKernels.UpdateCoreGeneric(corePtr, pPtr, tPtr, mPtr, ctx);

                TOptions defaultOpts = default;
                for (int i = 0; i < count; i++)
                {
                    if (mPtr[i] != 0)
                    {
                        var vPtr = valuesPtr + i;
                        ref var optRef = ref (optionsPtr != null ? ref optionsPtr[i] : ref defaultOpts);
                        outputPtr[i] = default(TAdapter).Evaluate(
                            ref vPtr->StartValue,
                            ref vPtr->EndValue,
                            ref optRef,
                            new MotionEvaluationContext { Progress = pPtr[i], Time = tPtr[i] });
                    }
                }
            }
            finally
            {
                progresses.Dispose();
                times.Dispose();
                activeMask.Dispose();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void EnsureParallelBuffers(int count)
        {
            if (!registeredCleanup)
            {
                registeredCleanup = true;
                UpdateRunnerNativeMemory.Register(this);
            }

            int targetCap = math.ceilpow2(count);
            if (!parallelOutput.IsCreated || parallelOutput.Length < count)
            {
                if (parallelOutput.IsCreated) parallelOutput.Dispose();
                parallelOutput = new NativeArray<TValue>(targetCap, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }

            if (!parallelCompletedList.IsCreated)
            {
                parallelCompletedList = new NativeList<int>(targetCap, Allocator.Persistent);
            }
            else if (parallelCompletedList.Capacity < count)
            {
                parallelCompletedList.Capacity = targetCap;
            }

            if (parallelSpecialFlagPtr == null)
            {
                parallelSpecialFlagPtr = (int*)UnsafeUtility.Malloc(sizeof(int), 4, Allocator.Persistent);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void UpdateParallel(int count, double deltaTime, double unscaledDeltaTime, double realDeltaTime, byte fastMode)
        {
            if (!parallelOutput.IsCreated || parallelOutput.Length < count || !parallelCompletedList.IsCreated || parallelCompletedList.Capacity < count || parallelSpecialFlagPtr == null)
            {
                EnsureParallelBuffers(count);
            }

            parallelCompletedList.Clear();
            *parallelSpecialFlagPtr = 0;

            var s = storage;
            bool hasBoundCallbacks = s.UpdateActionCount > 0;
            byte skipOutput = (!hasBoundCallbacks && adapterKind != 0) ? (byte)1 : (byte)0;

            fixed (MotionData* corePtr = s.GetCoreArray())
            {
                if (skipOutput != 0 && fastMode != 0)
                {
                    const int chunkSize = 4096;
                    int chunkCount = (count + chunkSize - 1) / chunkSize;
                    var chunkJob = new BurstNoOutputChunkJob
                    {
                        CorePtr = corePtr,
                        HasSpecialPtr = parallelSpecialFlagPtr,
                        DeltaTime = deltaTime,
                        Count = count,
                        ChunkSize = chunkSize
                    };
                    chunkJob.Schedule(chunkCount, 1).Complete();

                    int special = *parallelSpecialFlagPtr;
                    if (special != 0)
                    {
                        s.MarkPendingRemovals();
                        if (s.hasColdManaged)
                        {
                            InvokeCallbacksNoOutput(corePtr, s.GetManagedDataArray(), count);
                        }
                    }
                    return;
                }

                fixed (MotionValuePair<TValue>* valuesPtr = s.GetValuesArray())
                fixed (TOptions* optionsPtr = s.GetOptionsArray())
                fixed (AnimationCurveData* curvesPtr = s.GetCurvesArray())
                {
                    var job = new MotionUpdateJob<TValue, TOptions, TAdapter>
                    {
                        CorePtr = corePtr,
                        ValuesPtr = valuesPtr,
                        OptionsPtr = optionsPtr,
                        CurvesPtr = curvesPtr,
                        HasSpecialPtr = parallelSpecialFlagPtr,
                        DeltaTime = deltaTime,
                        UnscaledDeltaTime = unscaledDeltaTime,
                        RealDeltaTime = realDeltaTime,
                        SkipOutput = skipOutput,
                        FastMode = fastMode,
                        Output = parallelOutput,
                        CompletedIndexList = parallelCompletedList.AsParallelWriter()
                    };

                    int batchSize = skipOutput != 0 ? 4096 : (count >= 16384 ? 1024 : 256);
                    job.Schedule(count, batchSize).Complete();

                    int hasSpecial = *parallelSpecialFlagPtr;
                    if (hasSpecial != 0)
                    {
                        s.MarkPendingRemovals();
                    }

                    if (skipOutput != 0)
                    {
                        if (hasSpecial != 0 && s.hasColdManaged)
                        {
                            InvokeCallbacksNoOutput(corePtr, s.GetManagedDataArray(), count);
                        }
                    }
                    else
                    {
                        var outputPtr = (TValue*)parallelOutput.GetUnsafePtr();
                        if (hasSpecial == 0)
                        {
                            if (hasBoundCallbacks)
                            {
                                InvokeCallbacksPlaying(s, outputPtr, count);
                            }
                        }
                        else
                        {
                            InvokeCallbacks(s, corePtr, outputPtr, 0, count);
                        }
                    }
                }
            }

            var compLen = parallelCompletedList.Length;
            if (compLen > 0)
            {
                s.RemoveAll(parallelCompletedList.GetUnsafePtr(), compLen);
            }
        }

        void InvokeCallbacksPlaying(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int count)
        {
            int i = 0;
            var fastCallbacks = s.GetFastCallbacksArray();
            int expectedVersion = s.stateVersion;

            try
            {
                if (s.nonSingleStateCount == 0)
                {
                    for (; i < count; i++)
                    {
                        ref var cb = ref fastCallbacks[i];
                        var action = cb.Action;
                        if (action != null)
                        {
                            UnsafeUtility.As<object, Action<TValue, object>>(ref action)(outputPtr[i], cb.State);
                            if (s.stateVersion != expectedVersion)
                            {
                                FallbackMidCallbackLoop(s, outputPtr, i + 1, count);
                                return;
                            }
                        }
                    }
                    return;
                }

                if (s.zeroStateCount == s.UpdateActionCount)
                {
                    for (; i < count; i++)
                    {
                        var action = fastCallbacks[i].Action;
                        if (action != null)
                        {
                            UnsafeUtility.As<object, Action<TValue>>(ref action)(outputPtr[i]);
                            if (s.stateVersion != expectedVersion)
                            {
                                FallbackMidCallbackLoop(s, outputPtr, i + 1, count);
                                return;
                            }
                        }
                    }
                    return;
                }

                var managedDataArray = s.GetManagedDataArray();
                var noState = FastCallbackSentinels.NoState;
                var multiState = FastCallbackSentinels.MultiState;

                for (; i < count; i++)
                {
                    ref var cb = ref fastCallbacks[i];
                    var action = cb.Action;
                    if (action != null)
                    {
                        var state = cb.State;
                        if (state != noState)
                        {
                            if (state != multiState)
                            {
                                UnsafeUtility.As<object, Action<TValue, object>>(ref action)(outputPtr[i], state);
                            }
                            else
                            {
                                managedDataArray[i].InvokeMultiState(action, in outputPtr[i]);
                            }
                        }
                        else
                        {
                            UnsafeUtility.As<object, Action<TValue>>(ref action)(outputPtr[i]);
                        }

                        if (s.stateVersion != expectedVersion)
                        {
                            FallbackMidCallbackLoop(s, outputPtr, i + 1, count);
                            return;
                        }
                    }
                }
                return;
            }
            catch (Exception ex)
            {
                fixed (MotionData* corePtr = s.GetCoreArray())
                {
                    HandleUpdateException(ex, s, corePtr, ref i);
                    if (i < count)
                    {
                        InvokeCallbacks(s, corePtr, outputPtr, i, count);
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void FallbackMidCallbackLoop(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int startIndex, int count)
        {
            fixed (MotionData* corePtr = s.GetCoreArray())
            {
                InvokeCallbacks(s, corePtr, outputPtr, startIndex, count);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InvokeCallbacksNoOutput(MotionData* corePtr, ManagedMotionData[] managedDataArray, int count)
        {
            for (int i = 0; i < count; i++)
            {
                ref var state = ref (corePtr + i)->State;
                if (state.IsInSequence) continue;

                var status = state.Status;
                if (status is MotionStatus.Playing or MotionStatus.Completed or MotionStatus.Delayed)
                {
                    ref var managedData = ref managedDataArray[i];
                    if (state.CompletedLoops > state.PrevCompletedLoops)
                    {
                        managedData.InvokeOnLoopComplete(state.CompletedLoops);
                    }

                    if (status == MotionStatus.Completed && state.Status != state.PrevStatus)
                    {
                        managedData.InvokeOnComplete();
                    }
                }
            }
        }

        static void InvokeCallbacks(MotionStorage<TValue, TOptions, TAdapter> s, MotionData* corePtr, TValue* outputPtr, int startIndex, int count)
        {
            int lastIndex = startIndex;
            while (lastIndex < count)
            {
                try
                {
                    InvokeCallbacksLoop(s, corePtr, outputPtr, lastIndex, ref lastIndex, count);
                    break;
                }
                catch (Exception ex)
                {
                    HandleUpdateException(ex, s, corePtr, ref lastIndex);
                }
            }
        }

        static void InvokeCallbacksLoop(
            MotionStorage<TValue, TOptions, TAdapter> s,
            MotionData* corePtr,
            TValue* outputPtr,
            int startIndex,
            ref int lastIndex,
            int count)
        {
            var fastCallbacks = s.GetFastCallbacksArray();
            var managedDataArray = s.GetManagedDataArray();
            bool hasCold = s.hasColdManaged;

            for (int i = startIndex; i < count; i++)
            {
                ref var state = ref (corePtr + i)->State;
                if (state.IsInSequence) continue;

                var status = state.Status;
                if (status == MotionStatus.Playing)
                {
                    ref var cb = ref fastCallbacks[i];
                    var action = cb.Action;
                    if (action != null)
                    {
                        lastIndex = i;
                        cb.Invoke(action, in outputPtr[i], managedDataArray, i);
                    }

                    if (hasCold && state.CompletedLoops > state.PrevCompletedLoops)
                    {
                        var loopAction = managedDataArray[i].OnLoopCompleteAction;
                        if (loopAction != null)
                        {
                            ManagedMotionData.InvokeLoopActionSafe(loopAction, state.CompletedLoops);
                        }
                    }
                }
                else if (status == MotionStatus.Completed || status == MotionStatus.Delayed)
                {
                    InvokeDelayedOrCompleted(s, ref state, in outputPtr[i], status, ref lastIndex, i);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InvokeDelayedOrCompleted(
            MotionStorage<TValue, TOptions, TAdapter> s,
            ref MotionData.MotionState state,
            in TValue value,
            MotionStatus status,
            ref int lastIndex,
            int index)
        {
            bool hasCold = s.hasColdManaged;
            var managedDataArray = s.GetManagedDataArray();

            if (status == MotionStatus.Completed || !hasCold || !managedDataArray[index].SkipValuesDuringDelay)
            {
                ref var cb = ref s.GetFastCallbacksArray()[index];
                var action = cb.Action;
                if (action != null)
                {
                    lastIndex = index;
                    cb.Invoke(action, in value, managedDataArray, index);
                }
            }

            if (hasCold)
            {
                ref var managedData = ref managedDataArray[index];
                if (state.CompletedLoops > state.PrevCompletedLoops)
                {
                    managedData.InvokeOnLoopComplete(state.CompletedLoops);
                }

                if (status == MotionStatus.Completed && state.Status != state.PrevStatus)
                {
                    managedData.InvokeOnComplete();
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void HandleUpdateException(
            Exception ex,
            MotionStorage<TValue, TOptions, TAdapter> s,
            MotionData* corePtr,
            ref int lastIndex)
        {
            int i = lastIndex;
            ref var state = ref (corePtr + i)->State;
            var status = state.Status;

            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (s.hasColdManaged)
            {
                ref var managedData = ref s.GetManagedDataArray()[i];
                if (managedData.CancelOnError)
                {
                    state.Status = MotionStatus.Canceled;
                    s.MarkPendingRemovals();
                    managedData.OnCancelAction?.Invoke();
                }
                else
                {
                    if (state.CompletedLoops > state.PrevCompletedLoops)
                    {
                        managedData.InvokeOnLoopComplete(state.CompletedLoops);
                    }

                    if (status == MotionStatus.Completed && state.Status != state.PrevStatus)
                    {
                        managedData.InvokeOnComplete();
                    }
                }
            }

            lastIndex = i + 1;
        }

        public override void Reset(double time, double unscaledTime, double realtime)
        {
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            storage.Reset();
        }

        public void Dispose()
        {
            if (parallelOutput.IsCreated)
            {
                parallelOutput.Dispose();
                parallelOutput = default;
            }
            if (parallelCompletedList.IsCreated)
            {
                parallelCompletedList.Dispose();
                parallelCompletedList = default;
            }
            if (parallelSpecialFlagPtr != null)
            {
                UnsafeUtility.Free(parallelSpecialFlagPtr, Allocator.Persistent);
                parallelSpecialFlagPtr = null;
            }
        }
    }
}
