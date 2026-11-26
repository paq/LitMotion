using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace LitMotion
{
    internal interface IUpdateRunner
    {
        IMotionStorage Storage { get; }
        public void Update(double time, double unscaledTime, double realtime, ref NativeList<int> completedIndexList);
        public void Reset(double time, double unscaledTime, double realtime);
    }

    internal static class UpdateRunnerHelper
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void PrepareCompletedIndexList(ref NativeList<int> completedIndexList, int count)
        {
            if (completedIndexList.IsCreated && completedIndexList.Capacity >= count)
            {
                completedIndexList.Clear();
                return;
            }

            PrepareCompletedIndexListSlow(ref completedIndexList, count);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void PrepareCompletedIndexListSlow(ref NativeList<int> completedIndexList, int count)
        {
            if (!completedIndexList.IsCreated)
            {
                completedIndexList = new NativeList<int>(count, Allocator.TempJob);
            }
            else
            {
                completedIndexList.Clear();
                if (completedIndexList.Capacity < count) completedIndexList.Capacity = count;
            }
        }
    }

    internal sealed class UpdateRunner<TValue, TOptions, TAdapter> : IUpdateRunner
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int JobBatchSize = 16;

        public UpdateRunner(MotionStorage<TValue, TOptions, TAdapter> storage, double time, double unscaledTime, double realtime)
        {
            this.storage = storage;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
        }

        readonly MotionStorage<TValue, TOptions, TAdapter> storage;

        double prevTime;
        double prevUnscaledTime;
        double prevRealtime;

        public MotionStorage<TValue, TOptions, TAdapter> Storage => storage;
        IMotionStorage IUpdateRunner.Storage => storage;

        public unsafe void Update(double time, double unscaledTime, double realtime, ref NativeList<int> completedIndexList)
        {
            var count = storage.Count;
            if (count == 0)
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

            UpdateRunnerHelper.PrepareCompletedIndexList(ref completedIndexList, count);

            var output = new NativeArray<TValue>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                fixed (MotionData<TValue, TOptions>* dataPtr = storage.GetDataSpan())
                {
                    var job = new MotionUpdateJob<TValue, TOptions, TAdapter>()
                    {
                        DataPtr = dataPtr,
                        DeltaTime = deltaTime,
                        UnscaledDeltaTime = unscaledDeltaTime,
                        RealDeltaTime = realDeltaTime,
                        Output = output,
                        CompletedIndexList = completedIndexList.AsParallelWriter()
                    };
                    if (count <= JobBatchSize)
                    {
                        job.Run(count);
                    }
                    else
                    {
                        job.Schedule(count, JobBatchSize).Complete();
                    }

                    InvokeCallbacks(dataPtr, storage.GetManagedDataArray(), (TValue*)output.GetUnsafePtr(), count);
                }

                if (completedIndexList.Length > 0) storage.RemoveAll(completedIndexList);
            }
            finally
            {
                output.Dispose();
            }
        }

        static unsafe void InvokeCallbacks(MotionData<TValue, TOptions>* dataPtr, ManagedMotionData[] managedDataArray, TValue* outputPtr, int count)
        {
            int lastIndex = 0;
            while (lastIndex < count)
            {
                try
                {
                    InvokeCallbacksLoop(dataPtr, managedDataArray, outputPtr, lastIndex, ref lastIndex, count);
                    break;
                }
                catch (Exception ex)
                {
                    HandleUpdateException(ex, dataPtr, managedDataArray, ref lastIndex);
                }
            }
        }

        static unsafe void InvokeCallbacksLoop(
            MotionData<TValue, TOptions>* dataPtr,
            ManagedMotionData[] managedDataArray,
            TValue* outputPtr,
            int startIndex,
            ref int lastIndex,
            int count)
        {
            for (int i = startIndex; i < count; i++)
            {
                ref var state = ref (dataPtr + i)->Core.State;
                if (state.IsInSequence) continue;

                var status = state.Status;
                if (status == MotionStatus.Playing)
                {
                    ref var managedData = ref managedDataArray[i];
                    var action = managedData.UpdateAction;
                    if (action != null)
                    {
                        lastIndex = i;
                        managedData.InvokeUpdateAction(action, in outputPtr[i]);
                    }

                    if (state.CompletedLoops > state.PrevCompletedLoops)
                    {
                        var loopAction = managedData.OnLoopCompleteAction;
                        if (loopAction != null)
                        {
                            ManagedMotionData.InvokeLoopActionSafe(loopAction, state.CompletedLoops);
                        }
                    }
                }
                else if (status == MotionStatus.Completed || status == MotionStatus.Delayed)
                {
                    InvokeDelayedOrCompleted(ref state, ref managedDataArray[i], in outputPtr[i], status, ref lastIndex, i);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InvokeDelayedOrCompleted(
            ref MotionData.MotionState state,
            ref ManagedMotionData managedData,
            in TValue value,
            MotionStatus status,
            ref int lastIndex,
            int index)
        {
            if (status == MotionStatus.Completed || !managedData.SkipValuesDuringDelay)
            {
                var action = managedData.UpdateAction;
                if (action != null)
                {
                    lastIndex = index;
                    managedData.InvokeUpdateAction(action, in value);
                }
            }

            if (state.CompletedLoops > state.PrevCompletedLoops)
            {
                managedData.InvokeOnLoopComplete(state.CompletedLoops);
            }

            if (status == MotionStatus.Completed && state.Status != state.PrevStatus)
            {
                managedData.InvokeOnComplete();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static unsafe void HandleUpdateException(
            Exception ex,
            MotionData<TValue, TOptions>* dataPtr,
            ManagedMotionData[] managedDataArray,
            ref int lastIndex)
        {
            int i = lastIndex;
            ref var state = ref (dataPtr + i)->Core.State;
            ref var managedData = ref managedDataArray[i];
            var status = state.Status;

            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (managedData.CancelOnError)
            {
                state.Status = MotionStatus.Canceled;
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

            lastIndex = i + 1;
        }

        public void Reset(double time, double unscaledTime, double realtime)
        {
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            storage.Reset();
        }
    }
}
