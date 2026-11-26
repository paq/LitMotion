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
using LitMotion.Collections;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace LitMotion
{
    internal record MotionDebugInfo
    {
        public object StartValue;
        public object EndValue;
        public object Options;
    }

    internal interface IMotionStorage
    {
        bool IsValid(MotionHandle handle);
        bool IsActive(MotionHandle handle);
        bool IsPlaying(MotionHandle handle);
        bool TryCancel(MotionHandle handle, bool checkIsInSequence = true);
        bool TryComplete(MotionHandle handle, bool checkIsInSequence = true);
        void Cancel(MotionHandle handle, bool checkIsInSequence = true);
        void Complete(MotionHandle handle, bool checkIsInSequence = true);
        void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true);
        ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true);
        ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true);
        void AddToSequence(MotionHandle handle, out double motionDuration);
        MotionDebugInfo GetDebugInfo(MotionHandle handle);
        void Reset();
    }

    internal static unsafe class MotionStorageHelper
    {
        public static object InitializeData(
            MotionBuilderBufferBase buffer,
            ref MotionData core,
            ref ManagedMotionData managedDataRef,
            ref AllocatorHelper<RewindableAllocator> allocator)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;

            state.Status = MotionStatus.Scheduled;
            state.Time = 0;
            state.PlaybackSpeed = 1f;
            state.IsPreserved = false;

            parameters.TimeKind = buffer.TimeKind;
            parameters.Duration = buffer.Duration;
            parameters.Delay = buffer.Delay;
            parameters.DelayType = buffer.DelayType;
            var ease = buffer.Ease;
            parameters.Ease = ease;
            parameters.Loops = buffer.Loops;
            parameters.LoopType = buffer.LoopType;

            if (ease == Ease.CustomAnimationCurve)
            {
                SetCustomAnimationCurve(ref parameters, buffer.AnimationCurve, ref allocator);
            }

            managedDataRef.CancelOnError = buffer.CancelOnError;
            managedDataRef.SkipValuesDuringDelay = buffer.SkipValuesDuringDelay;
            var updateAction = buffer.UpdateAction;
            managedDataRef.UpdateAction = updateAction;
            managedDataRef.OnLoopCompleteAction = buffer.OnLoopCompleteAction;
            managedDataRef.OnCancelAction = buffer.OnCancelAction;
            managedDataRef.OnCompleteAction = buffer.OnCompleteAction;
            managedDataRef.StateCount = buffer.StateCount;
            managedDataRef.State0 = buffer.State0;
            managedDataRef.State1 = buffer.State1;
            managedDataRef.State2 = buffer.State2;

#if LITMOTION_DEBUG
            managedDataRef.DebugName = buffer.DebugName;
#endif
            return updateAction;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void SetCustomAnimationCurve(
            ref MotionData.MotionParameters parameters,
            UnityEngine.AnimationCurve animationCurve,
            ref AllocatorHelper<RewindableAllocator> allocator)
        {
            if (parameters.AnimationCurve.IsCreated)
            {
                parameters.AnimationCurve.CopyFrom(animationCurve);
            }
            else
            {
#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
                parameters.AnimationCurve = new NativeAnimationCurve(animationCurve, allocator.Allocator.Handle);
#else
                parameters.AnimationCurve = new UnsafeAnimationCurve(animationCurve, allocator.Allocator.Handle);
#endif
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static float EvaluateCustomCurveZero(UnityEngine.AnimationCurve animationCurve)
        {
            return animationCurve.Evaluate(0f);
        }
    }

    internal sealed class MotionStorage<TValue, TOptions, TAdapter> : IMotionStorage
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int InitialCapacity = 32;

        public int Id { get; }
        public int Count => tail;

        SparseSetCore sparseSetCore = new(InitialCapacity);
        SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        MotionData<TValue, TOptions>[] unmanagedDataArray = new MotionData<TValue, TOptions>[InitialCapacity];
        ManagedMotionData[] managedDataArray = new ManagedMotionData[InitialCapacity];
        AllocatorHelper<RewindableAllocator> allocator;
        int tail;

        public MotionStorage(int id)
        {
            Id = id;
            allocator = RewindableAllocatorFactory.CreateAllocator();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<MotionData<TValue, TOptions>> GetDataSpan()
        {
            return unmanagedDataArray.AsSpan();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<ManagedMotionData> GetManagedDataSpan()
        {
            return managedDataArray.AsSpan();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ManagedMotionData[] GetManagedDataArray()
        {
            return managedDataArray;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            sparseSetCore.EnsureCapacity(minimumCapacity);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref unmanagedDataArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref managedDataArray, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            EnsureCapacity(tail + 1);
        }

        public MotionHandle Create(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
        {
            var currentTail = tail;
            var dataArray = unmanagedDataArray;
            if (currentTail == dataArray.Length)
            {
                Grow();
                dataArray = unmanagedDataArray;
            }

            var buffer = builder.buffer;

            ref var dataRef = ref dataArray[currentTail];
            ref var managedDataRef = ref managedDataArray[currentTail];

            dataRef.StartValue = buffer.StartValue;
            dataRef.EndValue = buffer.EndValue;
            dataRef.Options = buffer.Options;

            var updateAction = MotionStorageHelper.InitializeData(buffer, ref dataRef.Core, ref managedDataRef, ref allocator);

            if (buffer.ImmediateBind && updateAction != null)
            {
                var progress = buffer.Ease == Ease.CustomAnimationCurve
                    ? MotionStorageHelper.EvaluateCustomCurveZero(buffer.AnimationCurve)
                    : 0f;
                var evalResult = default(TAdapter).Evaluate(
                    ref dataRef.StartValue,
                    ref dataRef.EndValue,
                    ref dataRef.Options,
                    new MotionEvaluationContext
                    {
                        Progress = progress,
                        Time = 0.0,
                    });
                managedDataRef.InvokeUpdateAction(updateAction, in evalResult);
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookup[allocTail] = sparseIndex;
            tail = allocTail + 1;

            return new MotionHandle()
            {
                Index = sparseIndex.Index,
                Version = sparseIndex.Version,
                StorageId = Id
            };
        }

        void RemoveAt(int denseIndex)
        {
            var newTail = tail - 1;
            tail = newTail;

            var prevSparseIndex = sparseIndexLookup[denseIndex];

            if (denseIndex != newTail)
            {
                unmanagedDataArray[denseIndex] = unmanagedDataArray[newTail];
                managedDataArray[denseIndex] = managedDataArray[newTail];

                var currentSparseIndex = sparseIndexLookup[newTail];
                sparseIndexLookup[denseIndex] = currentSparseIndex;

                if (currentSparseIndex.Version != 0)
                {
                    ref var slot = ref sparseSetCore.GetSlotRefUnchecked(currentSparseIndex.Index);
                    slot.DenseIndex = denseIndex;
                }
            }

            unmanagedDataArray[newTail] = default;
            managedDataArray[newTail] = default;
            sparseIndexLookup[newTail] = default;

            if (prevSparseIndex.Version != 0)
            {
                sparseSetCore.Free(prevSparseIndex);
            }
        }

        public unsafe void RemoveAll(NativeList<int> denseIndexList)
        {
            var currentTail = tail;
            if (currentTail == 0) return;

            var length = denseIndexList.Length;
            var ptr = denseIndexList.GetUnsafePtr();
            if (length == 1)
            {
                RemoveAt(*ptr);
                return;
            }

            if (length == currentTail)
            {
                RemoveAllFull(currentTail);
                return;
            }

            for (int i = 0; i < length; i++)
            {
                ptr[i] = sparseIndexLookup[ptr[i]].Index;
            }

            for (int i = length - 1; i >= 0; i--)
            {
                RemoveAt(sparseSetCore.GetSlotRefUnchecked(ptr[i]).DenseIndex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void RemoveAllFull(int count)
        {
            var lookup = sparseIndexLookup;
            var core = sparseSetCore;
            for (int i = 0; i < count; i++)
            {
                var sparseIndex = lookup[i];
                if (sparseIndex.Version != 0)
                {
                    core.Free(sparseIndex);
                }
            }

            unmanagedDataArray.AsSpan(0, count).Clear();
            managedDataArray.AsSpan(0, count).Clear();
            lookup.AsSpan(0, count).Clear();
            tail = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsValid(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex)) return false;
            if (IsInvalidVersion(slot.Version, handle)) return false;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsActive(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle)) return false;

            ref var state = ref unmanagedDataArray[denseIndex].Core.State;
            var status = state.Status;
            return status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing ||
                (status is MotionStatus.Completed && state.IsPreserved);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsPlaying(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle)) return false;

            var status = unmanagedDataArray[denseIndex].Core.State.Status;
            return status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing;
        }

        public bool TryCancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCancelCore(handle, checkIsInSequence) == 0;
        }

        public void Cancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            var error = TryCancelCore(handle, checkIsInSequence);
            if (error != 0) ThrowCancelError(error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowCancelError(int error)
        {
            switch (error)
            {
                case 1:
                    Error.MotionNotExists();
                    return;
                case 2:
                    Error.MotionHasBeenCanceledOrCompleted();
                    return;
                case 3:
                    Error.MotionIsInSequence();
                    return;
            }
        }

        int TryCancelCore(MotionHandle handle, bool checkIsInSequence)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var state = ref unmanagedDataArray[denseIndex].Core.State;
            var status = state.Status;

            if (status is MotionStatus.None or MotionStatus.Canceled ||
                (status is MotionStatus.Completed && !state.IsPreserved))
            {
                return 2;
            }

            if (checkIsInSequence && state.IsInSequence)
            {
                return 3;
            }

            state.Status = MotionStatus.Canceled;

            managedDataArray[denseIndex].InvokeOnCancel();

            return 0;
        }

        public bool TryComplete(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCompleteCore(handle, checkIsInSequence) == 0;
        }

        public void Complete(MotionHandle handle, bool checkIsInSequence = true)
        {
            var error = TryCompleteCore(handle, checkIsInSequence);
            if (error != 0) ThrowCompleteError(error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowCompleteError(int error)
        {
            switch (error)
            {
                case 1:
                    Error.MotionNotExists();
                    return;
                case 2:
                    Error.MotionHasBeenCanceledOrCompleted();
                    return;
                case 3:
                    Error.MotionIsInSequence();
                    return;
                case 4:
                    Error.InfiniteLoopComplete();
                    return;
            }
        }

        int TryCompleteCore(MotionHandle handle, bool checkIsInSequence)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;

            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var dataRef = ref unmanagedDataArray[denseIndex];
            ref var state = ref dataRef.Core.State;

            if (state.Status is MotionStatus.None or MotionStatus.Canceled or MotionStatus.Completed)
            {
                return 2;
            }

            if (checkIsInSequence && state.IsInSequence)
            {
                return 3;
            }

            if (dataRef.Core.Parameters.Loops < 0)
            {
                return 4;
            }

            dataRef.Complete<TAdapter>(out var result);

            ref var managedData = ref managedDataArray[denseIndex];
            var action = managedData.UpdateAction;
            if (action != null)
            {
                InvokeCompleteUpdate(ref managedData, action, in result);
            }

            if (state.WasLoopCompleted)
            {
                managedData.InvokeOnLoopComplete(state.CompletedLoops);
            }

            managedData.InvokeOnComplete();

            return 0;
        }

        static void InvokeCompleteUpdate(ref ManagedMotionData managedData, object action, in TValue result)
        {
            try
            {
                managedData.InvokeUpdateAction(action, in result);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        public void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                Error.MotionNotExists();
            }

            ref var dataRef = ref unmanagedDataArray[denseIndex];
            ref var state = ref dataRef.Core.State;

            if (checkIsInSequence && state.IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            dataRef.Update<TAdapter>(time, out var result);

            var status = state.Status;
            ref var managedData = ref managedDataArray[denseIndex];

            if (status is MotionStatus.Playing or MotionStatus.Completed || (status == MotionStatus.Delayed && !managedData.SkipValuesDuringDelay))
            {
                var action = managedData.UpdateAction;
                if (action != null)
                {
                    try
                    {
                        managedData.InvokeUpdateAction(action, in result);
                    }
                    catch (Exception ex)
                    {
                        if (!HandleSetTimeException(ex, ref managedData, ref state)) return;
                    }
                }

                if (state.WasLoopCompleted)
                {
                    managedData.InvokeOnLoopComplete(state.CompletedLoops);
                }

                if (status is MotionStatus.Completed && state.WasStatusChanged)
                {
                    managedData.InvokeOnComplete();
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool HandleSetTimeException(Exception ex, ref ManagedMotionData managedData, ref MotionData.MotionState state)
        {
            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (managedData.CancelOnError)
            {
                state.Status = MotionStatus.Canceled;
                managedData.OnCancelAction?.Invoke();
                return false;
            }
            return true;
        }

        public void AddToSequence(MotionHandle handle, out double motionDuration)
        {
            ref var slot = ref GetSlotWithVarify(handle, true);
            ref var dataRef = ref unmanagedDataArray[slot.DenseIndex];

            if (dataRef.Core.State.Status is not MotionStatus.Scheduled)
            {
                Error.SequenceMotionNotScheduled();
            }

            motionDuration = dataRef.Core.Parameters.TotalDuration;
            if (double.IsInfinity(motionDuration))
            {
                Error.SequenceMotionInfiniteDuration();
            }

            dataRef.Core.State.IsPreserved = true;
            dataRef.Core.State.IsInSequence = true;
        }

        public ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref managedDataArray[slot.DenseIndex];
        }

        public ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref UnsafeUtility.As<MotionData<TValue, TOptions>, MotionData>(ref unmanagedDataArray[slot.DenseIndex]);
        }

        public MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            ref var slot = ref GetSlotWithVarify(handle, false);
            ref var dataRef = ref unmanagedDataArray[slot.DenseIndex];

            return new()
            {
                StartValue = dataRef.StartValue,
                EndValue = dataRef.EndValue,
                Options = dataRef.Options,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ref SparseSetCore.Slot GetSlotWithVarify(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex)) Error.MotionNotExists();

            ref var dataRef = ref unmanagedDataArray[denseIndex];

            if (IsInvalidVersion(slot.Version, handle) || dataRef.Core.State.Status == MotionStatus.None)
            {
                Error.MotionNotExists();
            }

            if (checkIsInSequence && dataRef.Core.State.IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            return ref slot;
        }

        public void Reset()
        {
            sparseSetCore.Reset();
            sparseIndexLookup.AsSpan().Clear();
            unmanagedDataArray.AsSpan().Clear();
            managedDataArray.AsSpan().Clear();
            tail = 0;
            allocator.Allocator.Rewind();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool IsDenseIndexOutOfRange(int denseIndex)
        {
            return (uint)denseIndex >= (uint)tail;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsInvalidVersion(int version, MotionHandle handle)
        {
            return version <= 0 || version != handle.Version;
        }
    }
}