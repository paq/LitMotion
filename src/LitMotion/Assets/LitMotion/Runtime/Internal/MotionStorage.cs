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

#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
using AnimationCurveData = LitMotion.Collections.NativeAnimationCurve;
#else
using AnimationCurveData = LitMotion.Collections.UnsafeAnimationCurve;
#endif

namespace LitMotion
{
    internal record MotionDebugInfo
    {
        public object StartValue;
        public object EndValue;
        public object Options;
        public object AnimationCurve;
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
        public const byte FlagNonStandardCore = 1;
        public const byte FlagNonRestartLoop = 2;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasColdManagedData(MotionBuilderBufferBase buffer)
        {
            return buffer.StateCount > 1
                || buffer.SkipValuesDuringDelay
                || buffer.CancelOnError
                || buffer.OnCompleteAction != null
                || buffer.OnCancelAction != null
                || buffer.OnLoopCompleteAction != null
#if LITMOTION_DEBUG
                || buffer.DebugName != null
#endif
                ;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte InitializeCore(MotionBuilderBufferBase buffer, ref MotionData core)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;

            var duration = buffer.Duration;
            var ease = buffer.Ease;
            var timeKind = buffer.TimeKind;
            var delayType = buffer.DelayType;
            var loopType = buffer.LoopType;

            byte flags = 0;
            if (timeKind != MotionTimeKind.Time || delayType != DelayType.FirstLoop || duration <= 0f || buffer.Delay < 0f || ease == Ease.CustomAnimationCurve)
            {
                flags |= FlagNonStandardCore;
            }
            if (loopType != LoopType.Restart)
            {
                flags |= FlagNonRestartLoop;
            }

            state.Time = 0.0;
            state.PlaybackSpeed = 1f;
            state.CompletedLoops = 0;
            state.PrevCompletedLoops = 0;
            state.Status = MotionStatus.Scheduled;
            state.PrevStatus = MotionStatus.None;
            state.IsPreserved = false;
            state.IsInSequence = false;
            state.CoreFlags = flags;

            parameters.InvDuration = duration > 0f ? 1.0 / (double)duration : 0.0;
            parameters.Duration = duration;
            parameters.Delay = buffer.Delay;
            parameters.Loops = buffer.Loops;
            parameters.EaseByte = (byte)ease;
            parameters.TimeKind = timeKind;
            parameters.DelayType = delayType;
            parameters.LoopType = loopType;

            return flags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InitializeColdManaged(MotionBuilderBufferBase buffer, ref ManagedMotionData managedDataRef)
        {
            managedDataRef.CancelOnError = buffer.CancelOnError;
            managedDataRef.SkipValuesDuringDelay = buffer.SkipValuesDuringDelay;
            managedDataRef.StateCount = buffer.StateCount;
            if (buffer.StateCount > 1)
            {
                managedDataRef.State0 = buffer.State0;
                managedDataRef.State1 = buffer.State1;
                if (buffer.State2 != null) managedDataRef.State2 = buffer.State2;
            }
            if (buffer.OnLoopCompleteAction != null) managedDataRef.OnLoopCompleteAction = buffer.OnLoopCompleteAction;
            if (buffer.OnCancelAction != null) managedDataRef.OnCancelAction = buffer.OnCancelAction;
            if (buffer.OnCompleteAction != null) managedDataRef.OnCompleteAction = buffer.OnCompleteAction;
#if LITMOTION_DEBUG
            if (buffer.DebugName != null) managedDataRef.DebugName = buffer.DebugName;
#endif
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SetCustomAnimationCurve(
            ref AnimationCurveData[] curvesArray,
            int denseIndex,
            int capacity,
            UnityEngine.AnimationCurve animationCurve,
            ref AllocatorHelper<RewindableAllocator> allocator)
        {
            curvesArray ??= new AnimationCurveData[capacity];
            ref var curve = ref curvesArray[denseIndex];
            if (curve.IsCreated)
            {
                curve.CopyFrom(animationCurve);
            }
            else
            {
                curve = new AnimationCurveData(animationCurve, allocator.Allocator.Handle);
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
        internal int UpdateActionCount => updateActionCount;
        internal int SequenceMotionCount => sequenceMotionCount;
        internal bool HasPendingRemovals => hasPendingRemovals;
        internal int stateVersion;
        internal bool hasColdManaged;
        internal int nonStandardCoreCount;
        internal int nonRestartCount;
        internal int nonSingleStateCount;
        internal int zeroStateCount;
        internal byte uniformEase;

        SparseSetCore sparseSetCore = new(InitialCapacity);
        SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        MotionData[] coreArray = new MotionData[InitialCapacity];
        MotionValuePair<TValue>[] valuesArray = new MotionValuePair<TValue>[InitialCapacity];
        TOptions[] optionsArray = typeof(TOptions) != typeof(NoOptions) ? new TOptions[InitialCapacity] : null;
        AnimationCurveData[] curvesArray;
        TValue[] outputArray;
        FastCallbackData[] fastCallbacks = new FastCallbackData[InitialCapacity];
        ManagedMotionData[] managedDataArray = new ManagedMotionData[InitialCapacity];
        int[] completedIndexArray;
        AllocatorHelper<RewindableAllocator> allocator;
        int tail;
        int updateActionCount;
        int sequenceMotionCount;
        bool hasPendingRemovals;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte GetFastMode()
        {
            if (hasPendingRemovals || sequenceMotionCount != 0 || nonStandardCoreCount != 0) return 0;
            return (nonRestartCount == 0 && uniformEase != 0xFF) ? (byte)2 : (byte)1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ClearPendingRemovals()
        {
            hasPendingRemovals = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void MarkPendingRemovals()
        {
            hasPendingRemovals = true;
        }

        public MotionStorage(int id)
        {
            Id = id;
            allocator = RewindableAllocatorFactory.CreateAllocator();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<ManagedMotionData> GetManagedDataSpan()
        {
            return managedDataArray.AsSpan();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionData[] GetCoreArray() => coreArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionValuePair<TValue>[] GetValuesArray() => valuesArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TOptions[] GetOptionsArray() => optionsArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal AnimationCurveData[] GetCurvesArray() => curvesArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastCallbackData[] GetFastCallbacksArray() => fastCallbacks;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ManagedMotionData[] GetManagedDataArray() => managedDataArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TValue[] GetOutputArray(int minimumCapacity)
        {
            ArrayHelper.EnsureCapacity(ref outputArray, minimumCapacity);
            return outputArray;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int[] GetCompletedIndexArray(int minimumCapacity)
        {
            ArrayHelper.EnsureCapacity(ref completedIndexArray, minimumCapacity);
            return completedIndexArray;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            sparseSetCore.EnsureCapacity(minimumCapacity);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref coreArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref valuesArray, minimumCapacity);
            if (optionsArray != null) ArrayHelper.EnsureCapacity(ref optionsArray, minimumCapacity);
            if (curvesArray != null) ArrayHelper.EnsureCapacity(ref curvesArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref fastCallbacks, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref managedDataArray, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            EnsureCapacity(tail + 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitCustomCurve(UnityEngine.AnimationCurve animationCurve, int denseIndex)
        {
            MotionStorageHelper.SetCustomAnimationCurve(ref curvesArray, denseIndex, coreArray.Length, animationCurve, ref allocator);
        }

        public MotionHandle Create(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
        {
            var currentTail = tail;
            var cores = coreArray;
            if ((uint)currentTail >= (uint)cores.Length)
            {
                Grow();
                cores = coreArray;
            }

            var buffer = builder.buffer;

            ref var valRef = ref valuesArray[currentTail];
            valRef.StartValue = buffer.StartValue;
            valRef.EndValue = buffer.EndValue;

            var opts = optionsArray;
            if (opts != null)
            {
                opts[currentTail] = buffer.Options;
            }

            byte coreFlags = MotionStorageHelper.InitializeCore(buffer, ref cores[currentTail]);
            if (coreFlags != 0)
            {
                if ((coreFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount++;
                if ((coreFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount++;
            }

            byte easeByte = (byte)buffer.Ease;
            if (currentTail == 0)
            {
                uniformEase = easeByte;
            }
            else if (uniformEase != easeByte)
            {
                uniformEase = 0xFF;
            }

            if (easeByte == (byte)Ease.CustomAnimationCurve)
            {
                InitCustomCurve(buffer.AnimationCurve, currentTail);
            }

            var updateAction = buffer.UpdateAction;
            ref var fastCb = ref fastCallbacks[currentTail];
            if (updateAction != null)
            {
                fastCb.Action = updateAction;
                var stateCount = buffer.StateCount;
                if (stateCount == 1)
                {
                    fastCb.State = buffer.State0;
                }
                else if (stateCount == 0)
                {
                    fastCb.State = FastCallbackSentinels.NoState;
                    nonSingleStateCount++;
                    zeroStateCount++;
                }
                else
                {
                    fastCb.State = FastCallbackSentinels.MultiState;
                    nonSingleStateCount++;
                }
            }

            if (MotionStorageHelper.HasColdManagedData(buffer))
            {
                hasColdManaged = true;
                MotionStorageHelper.InitializeColdManaged(buffer, ref managedDataArray[currentTail]);
            }

            if (buffer.ImmediateBind && updateAction != null)
            {
                var progress = easeByte == (byte)Ease.CustomAnimationCurve
                    ? MotionStorageHelper.EvaluateCustomCurveZero(buffer.AnimationCurve)
                    : 0f;
                var evalResult = default(TAdapter).Evaluate(
                    ref buffer.StartValue,
                    ref buffer.EndValue,
                    ref buffer.Options,
                    new MotionEvaluationContext
                    {
                        Progress = progress,
                        Time = 0.0,
                    });
                fastCb.Invoke(updateAction, in evalResult, managedDataArray, currentTail);
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookup[allocTail] = sparseIndex;
            tail = allocTail + 1;
            if (updateAction != null) updateActionCount++;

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

            ref var removedCb = ref fastCallbacks[denseIndex];
            if (removedCb.Action != null)
            {
                updateActionCount--;
                var st = removedCb.State;
                if (st == FastCallbackSentinels.NoState)
                {
                    nonSingleStateCount--;
                    zeroStateCount--;
                }
                else if (st == FastCallbackSentinels.MultiState)
                {
                    nonSingleStateCount--;
                }
            }

            ref var removedState = ref coreArray[denseIndex].State;
            if (removedState.IsInSequence)
            {
                sequenceMotionCount--;
            }
            if (removedState.CoreFlags != 0)
            {
                if ((removedState.CoreFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount--;
                if ((removedState.CoreFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount--;
            }

            var prevSparseIndex = sparseIndexLookup[denseIndex];

            if (denseIndex != newTail)
            {
                coreArray[denseIndex] = coreArray[newTail];
                valuesArray[denseIndex] = valuesArray[newTail];
                if (optionsArray != null) optionsArray[denseIndex] = optionsArray[newTail];
                if (curvesArray != null)
                {
                    (curvesArray[denseIndex], curvesArray[newTail]) = (curvesArray[newTail], curvesArray[denseIndex]);
                }
                fastCallbacks[denseIndex] = fastCallbacks[newTail];
                if (hasColdManaged)
                {
                    managedDataArray[denseIndex] = managedDataArray[newTail];
                }

                var currentSparseIndex = sparseIndexLookup[newTail];
                sparseIndexLookup[denseIndex] = currentSparseIndex;

                if (currentSparseIndex.Version != 0)
                {
                    ref var slot = ref sparseSetCore.GetSlotRefUnchecked(currentSparseIndex.Index);
                    slot.DenseIndex = denseIndex;
                }
            }

            fastCallbacks[newTail] = default;
            if (hasColdManaged)
            {
                managedDataArray[newTail] = default;
            }

            if (prevSparseIndex.Version != 0)
            {
                sparseSetCore.Free(prevSparseIndex);
            }
        }

        public unsafe void RemoveAll(NativeList<int> denseIndexList)
        {
            RemoveAll(denseIndexList.GetUnsafePtr(), denseIndexList.Length);
        }

        internal unsafe void RemoveAll(int* ptr, int length)
        {
            var currentTail = tail;
            if (currentTail == 0 || length <= 0) return;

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

            if (updateActionCount > 0)
            {
                fastCallbacks.AsSpan(0, count).Clear();
            }
            if (hasColdManaged)
            {
                managedDataArray.AsSpan(0, count).Clear();
                hasColdManaged = false;
            }
            tail = 0;
            updateActionCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            uniformEase = 0;
            hasPendingRemovals = false;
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

            ref var state = ref coreArray[denseIndex].State;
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

            var status = coreArray[denseIndex].State.Status;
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

            ref var state = ref coreArray[denseIndex].State;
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
            hasPendingRemovals = true;
            stateVersion++;

            if (hasColdManaged)
            {
                managedDataArray[denseIndex].InvokeOnCancel();
            }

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

        [MethodImpl(MethodImplOptions.NoInlining)]
        unsafe float CompleteWithCustomCurve(ref MotionData coreRef, int denseIndex)
        {
            fixed (AnimationCurveData* cPtr = curvesArray)
            {
                coreRef.Complete(cPtr, denseIndex, out var progress);
                return progress;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        unsafe float UpdateWithCustomCurve(ref MotionData coreRef, double time, int denseIndex)
        {
            fixed (AnimationCurveData* cPtr = curvesArray)
            {
                coreRef.Update(time, cPtr, denseIndex, out var progress);
                return progress;
            }
        }

        unsafe int TryCompleteCore(MotionHandle handle, bool checkIsInSequence)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;

            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var coreRef = ref coreArray[denseIndex];
            ref var state = ref coreRef.State;

            if (state.Status is MotionStatus.None or MotionStatus.Canceled or MotionStatus.Completed)
            {
                return 2;
            }

            if (checkIsInSequence && state.IsInSequence)
            {
                return 3;
            }

            if (coreRef.Parameters.Loops < 0)
            {
                return 4;
            }

            stateVersion++;
            if (!state.IsPreserved) hasPendingRemovals = true;

            float progress;
            if (curvesArray == null)
            {
                coreRef.Complete(null, denseIndex, out progress);
            }
            else
            {
                progress = CompleteWithCustomCurve(ref coreRef, denseIndex);
            }

            ref var valRef = ref valuesArray[denseIndex];
            var opts = optionsArray;
            TOptions defaultOpts = default;
            ref var optRef = ref (opts != null ? ref opts[denseIndex] : ref defaultOpts);
            var result = default(TAdapter).Evaluate(
                ref valRef.StartValue,
                ref valRef.EndValue,
                ref optRef,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = state.Time,
                });

            ref var fastCb = ref fastCallbacks[denseIndex];
            var action = fastCb.Action;
            if (action != null)
            {
                InvokeCompleteUpdate(ref fastCb, action, in result, denseIndex);
            }

            if (hasColdManaged)
            {
                ref var managedData = ref managedDataArray[denseIndex];
                if (state.WasLoopCompleted)
                {
                    managedData.InvokeOnLoopComplete(state.CompletedLoops);
                }
                managedData.InvokeOnComplete();
            }

            return 0;
        }

        void InvokeCompleteUpdate(ref FastCallbackData fastCb, object action, in TValue result, int denseIndex)
        {
            try
            {
                fastCb.Invoke(action, in result, managedDataArray, denseIndex);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        public unsafe void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                Error.MotionNotExists();
            }

            ref var coreRef = ref coreArray[denseIndex];
            ref var state = ref coreRef.State;

            if (checkIsInSequence && state.IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            stateVersion++;

            float progress;
            if (curvesArray == null)
            {
                coreRef.Update(time, null, denseIndex, out progress);
            }
            else
            {
                progress = UpdateWithCustomCurve(ref coreRef, time, denseIndex);
            }

            var status = state.Status;
            if (status == MotionStatus.Completed && !state.IsPreserved)
            {
                hasPendingRemovals = true;
            }

            ref var valRef = ref valuesArray[denseIndex];
            var opts = optionsArray;
            TOptions defaultOpts = default;
            ref var optRef = ref (opts != null ? ref opts[denseIndex] : ref defaultOpts);
            var result = default(TAdapter).Evaluate(
                ref valRef.StartValue,
                ref valRef.EndValue,
                ref optRef,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = time,
                });

            bool hasCold = hasColdManaged;

            if (status is MotionStatus.Playing or MotionStatus.Completed ||
                (status == MotionStatus.Delayed && (!hasCold || !managedDataArray[denseIndex].SkipValuesDuringDelay)))
            {
                ref var fastCb = ref fastCallbacks[denseIndex];
                var action = fastCb.Action;
                if (action != null)
                {
                    try
                    {
                        fastCb.Invoke(action, in result, managedDataArray, denseIndex);
                    }
                    catch (Exception ex)
                    {
                        if (!HandleSetTimeException(ex, denseIndex, ref state)) return;
                    }
                }

                if (hasCold)
                {
                    ref var managedData = ref managedDataArray[denseIndex];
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
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        bool HandleSetTimeException(Exception ex, int denseIndex, ref MotionData.MotionState state)
        {
            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (hasColdManaged)
            {
                ref var managedData = ref managedDataArray[denseIndex];
                if (managedData.CancelOnError)
                {
                    state.Status = MotionStatus.Canceled;
                    hasPendingRemovals = true;
                    managedData.OnCancelAction?.Invoke();
                    return false;
                }
            }
            return true;
        }

        public void AddToSequence(MotionHandle handle, out double motionDuration)
        {
            ref var slot = ref GetSlotWithVarify(handle, true);
            ref var coreRef = ref coreArray[slot.DenseIndex];

            if (coreRef.State.Status is not MotionStatus.Scheduled)
            {
                Error.SequenceMotionNotScheduled();
            }

            motionDuration = coreRef.Parameters.TotalDuration;
            if (double.IsInfinity(motionDuration))
            {
                Error.SequenceMotionInfiniteDuration();
            }

            stateVersion++;
            if (!coreRef.State.IsInSequence)
            {
                sequenceMotionCount++;
                coreRef.State.IsInSequence = true;
            }
            coreRef.State.IsPreserved = true;
        }

        public ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            int denseIndex = slot.DenseIndex;
            hasColdManaged = true;
            ref var managedRef = ref managedDataArray[denseIndex];
            ref var fastCb = ref fastCallbacks[denseIndex];
            managedRef.UpdateAction = fastCb.Action;
            if (fastCb.Action != null && fastCb.State != FastCallbackSentinels.NoState && fastCb.State != FastCallbackSentinels.MultiState)
            {
                managedRef.StateCount = 1;
                managedRef.State0 = fastCb.State;
            }
            return ref managedRef;
        }

        public ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            stateVersion++;
            hasPendingRemovals = true;
            return ref coreArray[slot.DenseIndex];
        }

        public MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            ref var slot = ref GetSlotWithVarify(handle, false);
            var denseIndex = slot.DenseIndex;
            ref var coreRef = ref coreArray[denseIndex];
            ref var valRef = ref valuesArray[denseIndex];

            object animCurve = null;
            if (coreRef.Parameters.Ease == Ease.CustomAnimationCurve && curvesArray != null)
            {
                animCurve = curvesArray[denseIndex];
            }

            return new()
            {
                StartValue = valRef.StartValue,
                EndValue = valRef.EndValue,
                Options = optionsArray != null ? optionsArray[denseIndex] : default(TOptions),
                AnimationCurve = animCurve,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ref SparseSetCore.Slot GetSlotWithVarify(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex)) Error.MotionNotExists();

            ref var coreRef = ref coreArray[denseIndex];

            if (IsInvalidVersion(slot.Version, handle) || coreRef.State.Status == MotionStatus.None)
            {
                Error.MotionNotExists();
            }

            if (checkIsInSequence && coreRef.State.IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            return ref slot;
        }

        public void Reset()
        {
            sparseSetCore.Reset();
            var currentTail = tail;
            if (currentTail > 0)
            {
                if (updateActionCount > 0)
                {
                    fastCallbacks.AsSpan(0, currentTail).Clear();
                }
                if (hasColdManaged)
                {
                    managedDataArray.AsSpan(0, currentTail).Clear();
                }
                tail = 0;
            }
            if (curvesArray != null)
            {
                curvesArray.AsSpan().Clear();
                allocator.Allocator.Rewind();
            }
            hasColdManaged = false;
            updateActionCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            uniformEase = 0;
            hasPendingRemovals = false;
            stateVersion++;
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
