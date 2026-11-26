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
using Unity.IL2CPP.CompilerServices;
using UnityEngine;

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
        public float Duration;
        public float Delay;
        public DelayType DelayType;
        public int Loops;
        public LoopType LoopType;
        public Ease Ease;
        public MotionStatus Status;
        public double Time;
        public int CompletedLoops;
        public float PlaybackSpeed;
        public bool IsPreserved;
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
        ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true);
        void AddToSequence(MotionHandle handle, out double motionDuration);
        MotionDebugInfo GetDebugInfo(MotionHandle handle);
        void Reset();
    }

    internal static unsafe class MotionStorageHelper
    {
        public const byte FlagNonStandardCore = 1;
        public const byte FlagNonRestartLoop = 2;
        public const byte FlagNonFastAscii = 4;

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
        public static byte InitializeColdCore(
            MotionBuilderBufferBase buffer,
            byte extraFlags,
            MotionColdCore* core,
            double* timePtr,
            double* loopStartPtr,
            float* durationPtr,
            float* invDurationPtr)
        {
            var duration = buffer.Duration;
            var delay = buffer.Delay;
            var ease = buffer.Ease;
            var timeKind = buffer.TimeKind;
            var delayType = buffer.DelayType;
            var loopType = buffer.LoopType;

            byte flags = extraFlags;
            if (timeKind != MotionTimeKind.Time || delayType != DelayType.FirstLoop || duration <= 0f || delay < 0f || ease == Ease.CustomAnimationCurve)
            {
                flags |= FlagNonStandardCore;
            }
            if (loopType != LoopType.Restart)
            {
                flags |= FlagNonRestartLoop;
            }

            *timePtr = 0.0;
            *loopStartPtr = (double)delay;
            *durationPtr = duration;
            *invDurationPtr = duration > 0f ? (float)(1.0 / (double)duration) : 0f;

            core->PlaybackSpeed = 1f;
            core->Delay = delay;
            core->Loops = buffer.Loops;
            core->CompletedLoops = 0;
            core->PrevCompletedLoops = 0;
            core->Status = MotionStatus.Scheduled;
            core->PrevStatus = MotionStatus.None;
            core->IsPreserved = false;
            core->IsInSequence = false;
            core->CoreFlags = flags;
            core->EaseByte = (byte)ease;
            core->PackedTimeAndDelay = (byte)(((int)timeKind & 0x0F) | (((int)delayType & 0x0F) << 4));
            core->LoopType = loopType;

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
            ref AllocatorHelper<RewindableAllocator> allocator,
            ref bool isAllocatorCreated)
        {
            if (!isAllocatorCreated)
            {
                allocator = RewindableAllocatorFactory.CreateAllocator();
                isAllocatorCreated = true;
            }
            curvesArray ??= new AnimationCurveData[capacity];
            if (curvesArray.Length < capacity)
            {
                ArrayHelper.EnsureCapacity(ref curvesArray, capacity);
            }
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowCancelError(int error)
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowCompleteError(int error)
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
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class MotionStorageBase : IMotionStorage, IDisposable
    {
        protected const int InitialCapacity = 32;

        public int Id { get; }
        public int Count => tail;

        internal int tail;
        internal int updateActionCount;
        internal int sequenceMotionCount;
        internal bool hasPendingRemovals;
        internal bool hasColdManaged;
        internal bool isSteadyPlaying;
        internal int stateVersion;
        internal int nonStandardCoreCount;
        internal int nonRestartCount;
        internal int nonUnitSpeedCount;
        internal int nonSingleStateCount;
        internal int zeroStateCount;
        internal int nonFastAsciiCount;
        internal byte uniformEase;

        internal int slabCapacity;
        internal byte* slabPtr;
        internal MotionSlabHeader* slabHeaderPtr;
        internal BurstKernelData* kernelDataPtr;
        internal double* timesPtr;
        internal double* loopStartsPtr;
        internal float* durationsPtr;
        internal float* invDurationsPtr;
        internal MotionColdCore* coldCorePtr;
        internal byte* startValuesBytePtr;
        internal byte* endValuesBytePtr;
        internal byte* optionsBytePtr;

        internal readonly bool hasOptions;
        internal readonly bool isStringOptions;
        internal readonly byte valueKind;
        internal readonly short adapterKind;
        internal readonly object knownDel0;
        internal readonly object knownDel1;
        internal readonly object knownDel2;

        internal UpdateRunnerBase activePipelineRunner;
        internal SparseSetCore sparseSetCore = new(InitialCapacity);
        internal SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        internal FastCallbackData[] fastCallbacks = new FastCallbackData[InitialCapacity];
        internal ManagedMotionData[] managedDataArray;
        internal AnimationCurveData[] curvesArray;
        internal int[] completedIndexArray;

        protected MotionStorageBase(int id, bool hasOptions, bool isStringOptions, byte valueKind, short adapterKind)
        {
            Id = id;
            this.hasOptions = hasOptions;
            this.isStringOptions = isStringOptions;
            this.valueKind = valueKind;
            this.adapterKind = adapterKind;
            if (valueKind == 1)
            {
                knownDel0 = KnownTransformDelegates.Position;
                knownDel1 = KnownTransformDelegates.LocalPosition;
                knownDel2 = KnownTransformDelegates.LocalScale;
            }
            else if (valueKind == 2)
            {
                knownDel0 = KnownTransformDelegates.Rotation;
                knownDel1 = KnownTransformDelegates.LocalRotation;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void EnsurePipelineCompleted()
        {
            activePipelineRunner?.CompleteActivePipeline();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void EnsureManagedDataCapacity(int minimumCapacity)
        {
            ArrayHelper.EnsureCapacity(ref managedDataArray, minimumCapacity);
        }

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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int[] GetCompletedIndexArray(int minimumCapacity)
        {
            ArrayHelper.EnsureCapacity(ref completedIndexArray, minimumCapacity);
            return completedIndexArray;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsValid(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            return (uint)denseIndex < (uint)tail && slot.Version > 0 && slot.Version == handle.Version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsActive(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version) return false;

            var c = coldCorePtr + denseIndex;
            var status = c->Status;
            return status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing ||
                (status is MotionStatus.Completed && c->IsPreserved);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsPlaying(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version) return false;

            var status = coldCorePtr[denseIndex].Status;
            return status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing;
        }

        public bool TryCancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCancelCore(handle, checkIsInSequence) == 0;
        }

        public void Cancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            var error = TryCancelCore(handle, checkIsInSequence);
            if (error != 0) MotionStorageHelper.ThrowCancelError(error);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int TryCancelCore(MotionHandle handle, bool checkIsInSequence)
        {
            EnsurePipelineCompleted();
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version)
            {
                return 1;
            }

            var c = coldCorePtr + denseIndex;
            var status = c->Status;

            if (status is MotionStatus.None or MotionStatus.Canceled ||
                (status is MotionStatus.Completed && !c->IsPreserved))
            {
                return 2;
            }

            if (checkIsInSequence && c->IsInSequence)
            {
                return 3;
            }

            c->Status = MotionStatus.Canceled;
            hasPendingRemovals = true;
            isSteadyPlaying = false;
            stateVersion++;
            MotionManager.MarkBatchDirty();

            if (hasColdManaged && managedDataArray != null)
            {
                managedDataArray[denseIndex].InvokeOnCancel();
            }

            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int GetDenseIndexVerified(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail) Error.MotionNotExists();

            var c = coldCorePtr + denseIndex;
            if (slot.Version <= 0 || slot.Version != handle.Version || c->Status == MotionStatus.None)
            {
                Error.MotionNotExists();
            }

            if (checkIsInSequence && c->IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            return denseIndex;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal double GetTime(MotionHandle handle)
        {
            return timesPtr[GetDenseIndexVerified(handle, false)];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal float GetDelay(MotionHandle handle)
        {
            return coldCorePtr[GetDenseIndexVerified(handle, false)].Delay;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal float GetDuration(MotionHandle handle)
        {
            return durationsPtr[GetDenseIndexVerified(handle, false)];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal double GetTotalDuration(MotionHandle handle)
        {
            int idx = GetDenseIndexVerified(handle, false);
            return coldCorePtr[idx].GetTotalDuration(durationsPtr[idx]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int GetLoops(MotionHandle handle)
        {
            return coldCorePtr[GetDenseIndexVerified(handle, false)].Loops;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int GetCompletedLoops(MotionHandle handle)
        {
            return coldCorePtr[GetDenseIndexVerified(handle, true)].CompletedLoops;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal float GetPlaybackSpeed(MotionHandle handle)
        {
            return coldCorePtr[GetDenseIndexVerified(handle, true)].PlaybackSpeed;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetPlaybackSpeed(MotionHandle handle, float value)
        {
            EnsurePipelineCompleted();
            int idx = GetDenseIndexVerified(handle, true);
            var c = coldCorePtr + idx;
            bool wasUnit = c->PlaybackSpeed == 1f;
            bool isUnit = value == 1f;
            if (wasUnit != isUnit)
            {
                if (isUnit) nonUnitSpeedCount--;
                else nonUnitSpeedCount++;
            }
            c->PlaybackSpeed = value;
            stateVersion++;
            MotionManager.MarkBatchDirty();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Preserve(MotionHandle handle)
        {
            EnsurePipelineCompleted();
            int idx = GetDenseIndexVerified(handle, true);
            coldCorePtr[idx].IsPreserved = true;
            stateVersion++;
            MotionManager.MarkBatchDirty();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsPreserved(MotionHandle handle)
        {
            int idx = GetDenseIndexVerified(handle, false);
            return coldCorePtr[idx].IsPreserved;
        }

        public void AddToSequence(MotionHandle handle, out double motionDuration)
        {
            EnsurePipelineCompleted();
            int denseIndex = GetDenseIndexVerified(handle, true);
            var c = coldCorePtr + denseIndex;

            if (c->Status is not MotionStatus.Scheduled)
            {
                Error.SequenceMotionNotScheduled();
            }

            motionDuration = c->GetTotalDuration(durationsPtr[denseIndex]);
            if (double.IsInfinity(motionDuration))
            {
                Error.SequenceMotionInfiniteDuration();
            }

            stateVersion++;
            MotionManager.MarkBatchDirty();
            isSteadyPlaying = false;
            if (!c->IsInSequence)
            {
                sequenceMotionCount++;
                c->IsInSequence = true;
            }
            c->IsPreserved = true;
        }

        public ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            EnsurePipelineCompleted();
            int denseIndex = GetDenseIndexVerified(handle, checkIsInSequence);
            hasColdManaged = true;
            if (managedDataArray == null || managedDataArray.Length < slabCapacity)
            {
                EnsureManagedDataCapacity(slabCapacity);
            }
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

        public abstract bool TryComplete(MotionHandle handle, bool checkIsInSequence = true);
        public abstract void Complete(MotionHandle handle, bool checkIsInSequence = true);
        public abstract void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true);
        public abstract MotionDebugInfo GetDebugInfo(MotionHandle handle);
        public abstract void Reset();
        public abstract void Dispose();
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class MotionStorage<TValue, TOptions, TAdapter> : MotionStorageBase
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        TValue* startValuesPtr;
        TValue* endValuesPtr;
        TOptions* optionsPtr;

        AllocatorHelper<RewindableAllocator> allocator;
        bool isAllocatorCreated;

        static byte ResolveValueKind()
        {
            if (typeof(TValue) == typeof(Vector3)) return 1;
            if (typeof(TValue) == typeof(Quaternion)) return 2;
            return 0;
        }

        public MotionStorage(int id)
            : base(id, typeof(TOptions) != typeof(NoOptions), typeof(TOptions) == typeof(StringOptions), ResolveValueKind(), UpdateRunner<TValue, TOptions, TAdapter>.ResolveAdapterKind())
        {
            ReallocateSlab(InitialCapacity);
            UpdateRunnerNativeMemory.Register(this);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static long Align64(long x) => (x + 63L) & ~63L;

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ReallocateSlab(int newCap)
        {
            bool hasOpts = hasOptions;
            long offset = 0;
            long offHeader = offset; offset = Align64(offset + sizeof(MotionSlabHeader));
            long offKernelData = offset; offset = Align64(offset + sizeof(BurstKernelData));
            long offTimes = offset; offset = Align64(offset + (long)newCap * sizeof(double));
            long offLoopStarts = offset; offset = Align64(offset + (long)newCap * sizeof(double));
            long offDurations = offset; offset = Align64(offset + (long)newCap * sizeof(float));
            long offInvDurations = offset; offset = Align64(offset + (long)newCap * sizeof(float));
            long offColdCore = offset; offset = Align64(offset + (long)newCap * sizeof(MotionColdCore));
            long offStartValues = offset; offset = Align64(offset + (long)newCap * sizeof(TValue));
            long offEndValues = offset; offset = Align64(offset + (long)newCap * sizeof(TValue));
            long offOptions = offset;
            if (hasOpts)
            {
                offset = Align64(offset + (long)newCap * sizeof(TOptions));
            }

            byte* newSlab = (byte*)UnsafeUtility.Malloc(offset, 64, Allocator.Persistent);
            int copyCount = tail;
            if (copyCount > 0 && slabPtr != null)
            {
                UnsafeUtility.MemCpy(newSlab + offTimes, timesPtr, (long)copyCount * sizeof(double));
                UnsafeUtility.MemCpy(newSlab + offLoopStarts, loopStartsPtr, (long)copyCount * sizeof(double));
                UnsafeUtility.MemCpy(newSlab + offDurations, durationsPtr, (long)copyCount * sizeof(float));
                UnsafeUtility.MemCpy(newSlab + offInvDurations, invDurationsPtr, (long)copyCount * sizeof(float));
                UnsafeUtility.MemCpy(newSlab + offColdCore, coldCorePtr, (long)copyCount * sizeof(MotionColdCore));
                UnsafeUtility.MemCpy(newSlab + offStartValues, startValuesPtr, (long)copyCount * sizeof(TValue));
                UnsafeUtility.MemCpy(newSlab + offEndValues, endValuesPtr, (long)copyCount * sizeof(TValue));
                if (hasOpts)
                {
                    UnsafeUtility.MemCpy(newSlab + offOptions, optionsPtr, (long)copyCount * sizeof(TOptions));
                }
            }

            if (slabPtr != null)
            {
                UnsafeUtility.Free(slabPtr, Allocator.Persistent);
            }

            slabPtr = newSlab;
            slabCapacity = newCap;
            slabHeaderPtr = (MotionSlabHeader*)(newSlab + offHeader);
            kernelDataPtr = (BurstKernelData*)(newSlab + offKernelData);
            timesPtr = (double*)(newSlab + offTimes);
            loopStartsPtr = (double*)(newSlab + offLoopStarts);
            durationsPtr = (float*)(newSlab + offDurations);
            invDurationsPtr = (float*)(newSlab + offInvDurations);
            coldCorePtr = (MotionColdCore*)(newSlab + offColdCore);
            startValuesBytePtr = newSlab + offStartValues;
            endValuesBytePtr = newSlab + offEndValues;
            startValuesPtr = (TValue*)(newSlab + offStartValues);
            endValuesPtr = (TValue*)(newSlab + offEndValues);
            if (hasOpts)
            {
                optionsBytePtr = newSlab + offOptions;
                optionsPtr = (TOptions*)(newSlab + offOptions);
            }
            else
            {
                optionsBytePtr = null;
                optionsPtr = null;
            }

            slabHeaderPtr->TimesPtr = timesPtr;
            slabHeaderPtr->LoopStartsPtr = loopStartsPtr;
            slabHeaderPtr->DurationsPtr = durationsPtr;
            slabHeaderPtr->InvDurationsPtr = invDurationsPtr;
            slabHeaderPtr->ColdCorePtr = coldCorePtr;
            slabHeaderPtr->StartValuesPtr = startValuesBytePtr;
            slabHeaderPtr->EndValuesPtr = endValuesBytePtr;
            slabHeaderPtr->OptionsPtr = optionsBytePtr;

            *kernelDataPtr = default;
            kernelDataPtr->Slab = slabHeaderPtr;
            kernelDataPtr->DestTimesPtr = timesPtr;
            kernelDataPtr->AdapterKind = adapterKind;
            kernelDataPtr->SpeculativeClean = 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<ManagedMotionData> GetManagedDataSpan()
        {
            if (managedDataArray == null || managedDataArray.Length < slabCapacity)
            {
                EnsureManagedDataCapacity(slabCapacity);
            }
            return managedDataArray.AsSpan();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TValue* GetStartValuesPtr() => startValuesPtr;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TValue* GetEndValuesPtr() => endValuesPtr;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TOptions* GetOptionsPtr() => optionsPtr;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal AnimationCurveData[] GetCurvesArray() => curvesArray;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastCallbackData[] GetFastCallbacksArray() => fastCallbacks;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ManagedMotionData[] GetManagedDataArray() => managedDataArray;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            EnsurePipelineCompleted();
            if (minimumCapacity <= slabCapacity) return;

            int newCap = slabCapacity > 0 ? slabCapacity : InitialCapacity;
            while (newCap < minimumCapacity)
            {
                newCap *= 2;
            }

            sparseSetCore.EnsureCapacity(newCap);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, newCap);
            if (curvesArray != null) ArrayHelper.EnsureCapacity(ref curvesArray, newCap);
            ArrayHelper.EnsureCapacity(ref fastCallbacks, newCap);
            if (managedDataArray != null) ArrayHelper.EnsureCapacity(ref managedDataArray, newCap);
            ReallocateSlab(newCap);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            EnsureCapacity(tail + 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitCustomCurve(UnityEngine.AnimationCurve animationCurve, int denseIndex)
        {
            MotionStorageHelper.SetCustomAnimationCurve(ref curvesArray, denseIndex, slabCapacity, animationCurve, ref allocator, ref isAllocatorCreated);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitColdManagedOnCreate(MotionBuilderBufferBase buffer, int denseIndex)
        {
            hasColdManaged = true;
            if (managedDataArray == null || managedDataArray.Length < slabCapacity)
            {
                EnsureManagedDataCapacity(slabCapacity);
            }
            MotionStorageHelper.InitializeColdManaged(buffer, ref managedDataArray[denseIndex]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool CheckFastAsciiString(ref TValue startVal, ref TValue endVal, ref TOptions opts)
        {
            ref var strOpts = ref UnsafeUtility.As<TOptions, StringOptions>(ref opts);
            if (strOpts.RichTextEnabled) return false;

            if (typeof(TValue) == typeof(FixedString32Bytes))
                return FixedStringHelper.IsFastAscii(ref UnsafeUtility.As<TValue, FixedString32Bytes>(ref startVal), ref UnsafeUtility.As<TValue, FixedString32Bytes>(ref endVal), ref strOpts);
            if (typeof(TValue) == typeof(FixedString64Bytes))
                return FixedStringHelper.IsFastAscii(ref UnsafeUtility.As<TValue, FixedString64Bytes>(ref startVal), ref UnsafeUtility.As<TValue, FixedString64Bytes>(ref endVal), ref strOpts);
            if (typeof(TValue) == typeof(FixedString128Bytes))
                return FixedStringHelper.IsFastAscii(ref UnsafeUtility.As<TValue, FixedString128Bytes>(ref startVal), ref UnsafeUtility.As<TValue, FixedString128Bytes>(ref endVal), ref strOpts);
            if (typeof(TValue) == typeof(FixedString512Bytes))
                return FixedStringHelper.IsFastAscii(ref UnsafeUtility.As<TValue, FixedString512Bytes>(ref startVal), ref UnsafeUtility.As<TValue, FixedString512Bytes>(ref endVal), ref strOpts);
            if (typeof(TValue) == typeof(FixedString4096Bytes))
                return FixedStringHelper.IsFastAscii(ref UnsafeUtility.As<TValue, FixedString4096Bytes>(ref startVal), ref UnsafeUtility.As<TValue, FixedString4096Bytes>(ref endVal), ref strOpts);
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InvokeImmediateCustomCurveBind1(MotionBuilderBuffer<TValue, TOptions> buffer, object state, object action)
        {
            var progress = MotionStorageHelper.EvaluateCustomCurveZero(buffer.AnimationCurve);
            var evalResult = default(TAdapter).Evaluate(
                ref buffer.StartValue,
                ref buffer.EndValue,
                ref buffer.Options,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = 0.0,
                });
            FastCallbackData.InvokeSingleState(action, state, in evalResult, this);
        }

        public MotionHandle CreateBind1(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
        {
            if (activePipelineRunner != null) activePipelineRunner.CompleteActivePipeline();

            var currentTail = tail;
            if ((uint)currentTail >= (uint)slabCapacity)
            {
                Grow();
            }

            var buffer = builder.buffer;

            startValuesPtr[currentTail] = buffer.StartValue;
            endValuesPtr[currentTail] = buffer.EndValue;

            if (hasOptions)
            {
                optionsPtr[currentTail] = buffer.Options;
            }

            byte extraFlags = 0;
            if (isStringOptions && !CheckFastAsciiString(ref buffer.StartValue, ref buffer.EndValue, ref buffer.Options))
            {
                extraFlags = MotionStorageHelper.FlagNonFastAscii;
                nonFastAsciiCount++;
            }

            byte coreFlags = MotionStorageHelper.InitializeColdCore(
                buffer,
                extraFlags,
                coldCorePtr + currentTail,
                timesPtr + currentTail,
                loopStartsPtr + currentTail,
                durationsPtr + currentTail,
                invDurationsPtr + currentTail);

            if ((coreFlags & (MotionStorageHelper.FlagNonStandardCore | MotionStorageHelper.FlagNonRestartLoop)) != 0)
            {
                if ((coreFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount++;
                if ((coreFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount++;
            }

            isSteadyPlaying = false;
            MotionManager.MarkBatchDirty();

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

            ref var fastCb = ref fastCallbacks[currentTail];
            if (action != null)
            {
                fastCb.Action = action;
                fastCb.State = state;
            }

            if (buffer.HasDirtyRefs || buffer.HasDirtyValues)
            {
                if (MotionStorageHelper.HasColdManagedData(buffer))
                {
                    InitColdManagedOnCreate(buffer, currentTail);
                }
            }

            if (buffer.ImmediateBind && action != null)
            {
                if (easeByte != (byte)Ease.CustomAnimationCurve)
                {
                    short ak = adapterKind;
                    if (ak == 1)
                    {
                        float s0 = *(float*)UnsafeUtility.AddressOf(ref buffer.StartValue);
                        float e0 = *(float*)UnsafeUtility.AddressOf(ref buffer.EndValue);
                        float v0 = s0 + 0f * (e0 - s0);
                        UnsafeUtility.As<object, Action<float, object>>(ref action)(v0, state);
                    }
                    else if (ak == 6)
                    {
                        Vector3 s0 = *(Vector3*)UnsafeUtility.AddressOf(ref buffer.StartValue);
                        Vector3 e0 = *(Vector3*)UnsafeUtility.AddressOf(ref buffer.EndValue);
                        Vector3 v0 = new Vector3(
                            s0.x + 0f * (e0.x - s0.x),
                            s0.y + 0f * (e0.y - s0.y),
                            s0.z + 0f * (e0.z - s0.z));
                        if (action == knownDel0) UnsafeUtility.As<object, Transform>(ref state).position = v0;
                        else if (action == knownDel1) UnsafeUtility.As<object, Transform>(ref state).localPosition = v0;
                        else if (action == knownDel2) UnsafeUtility.As<object, Transform>(ref state).localScale = v0;
                        else UnsafeUtility.As<object, Action<Vector3, object>>(ref action)(v0, state);
                    }
                    else
                    {
                        var evalResult = default(TAdapter).Evaluate(
                            ref buffer.StartValue,
                            ref buffer.EndValue,
                            ref buffer.Options,
                            default);
                        FastCallbackData.InvokeSingleState(action, state, in evalResult, this);
                    }
                }
                else
                {
                    InvokeImmediateCustomCurveBind1(buffer, state, action);
                }
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookup[allocTail] = sparseIndex;
            tail = allocTail + 1;
            if (action != null) updateActionCount++;

            return new MotionHandle()
            {
                Index = sparseIndex.Index,
                Version = sparseIndex.Version,
                StorageId = Id
            };
        }

        public MotionHandle Create(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
        {
            if (activePipelineRunner != null) activePipelineRunner.CompleteActivePipeline();

            var currentTail = tail;
            if ((uint)currentTail >= (uint)slabCapacity)
            {
                Grow();
            }

            var buffer = builder.buffer;

            startValuesPtr[currentTail] = buffer.StartValue;
            endValuesPtr[currentTail] = buffer.EndValue;

            if (hasOptions)
            {
                optionsPtr[currentTail] = buffer.Options;
            }

            byte extraFlags = 0;
            if (isStringOptions && !CheckFastAsciiString(ref buffer.StartValue, ref buffer.EndValue, ref buffer.Options))
            {
                extraFlags = MotionStorageHelper.FlagNonFastAscii;
                nonFastAsciiCount++;
            }

            byte coreFlags = MotionStorageHelper.InitializeColdCore(
                buffer,
                extraFlags,
                coldCorePtr + currentTail,
                timesPtr + currentTail,
                loopStartsPtr + currentTail,
                durationsPtr + currentTail,
                invDurationsPtr + currentTail);

            if ((coreFlags & (MotionStorageHelper.FlagNonStandardCore | MotionStorageHelper.FlagNonRestartLoop)) != 0)
            {
                if ((coreFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount++;
                if ((coreFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount++;
            }

            isSteadyPlaying = false;
            MotionManager.MarkBatchDirty();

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
                InitColdManagedOnCreate(buffer, currentTail);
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
                fastCb.Invoke(updateAction, in evalResult, managedDataArray, currentTail, this);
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
            if (newTail == 0) isSteadyPlaying = false;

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

            var removedCore = coldCorePtr + denseIndex;
            if (removedCore->IsInSequence)
            {
                sequenceMotionCount--;
            }
            if (!(removedCore->PlaybackSpeed == 1f))
            {
                nonUnitSpeedCount--;
            }
            byte cFlags = removedCore->CoreFlags;
            if (cFlags != 0)
            {
                if ((cFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount--;
                if ((cFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount--;
                if ((cFlags & MotionStorageHelper.FlagNonFastAscii) != 0) nonFastAsciiCount--;
            }

            var prevSparseIndex = sparseIndexLookup[denseIndex];

            if (denseIndex != newTail)
            {
                timesPtr[denseIndex] = timesPtr[newTail];
                loopStartsPtr[denseIndex] = loopStartsPtr[newTail];
                durationsPtr[denseIndex] = durationsPtr[newTail];
                invDurationsPtr[denseIndex] = invDurationsPtr[newTail];
                coldCorePtr[denseIndex] = coldCorePtr[newTail];
                startValuesPtr[denseIndex] = startValuesPtr[newTail];
                endValuesPtr[denseIndex] = endValuesPtr[newTail];
                if (hasOptions) optionsPtr[denseIndex] = optionsPtr[newTail];

                if (curvesArray != null)
                {
                    (curvesArray[denseIndex], curvesArray[newTail]) = (curvesArray[newTail], curvesArray[denseIndex]);
                }
                fastCallbacks[denseIndex] = fastCallbacks[newTail];
                if (hasColdManaged && managedDataArray != null)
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
            if (hasColdManaged && managedDataArray != null)
            {
                managedDataArray[newTail] = default;
            }

            if (prevSparseIndex.Version != 0)
            {
                sparseSetCore.Free(prevSparseIndex);
            }
        }

        public void RemoveAll(NativeList<int> denseIndexList)
        {
            RemoveAll(denseIndexList.GetUnsafePtr(), denseIndexList.Length);
        }

        internal void RemoveAll(int* ptr, int length)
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
            sparseSetCore.FreeBatch(sparseIndexLookup, count);

            if (updateActionCount > 0)
            {
                fastCallbacks.AsSpan(0, count).Clear();
            }
            if (hasColdManaged)
            {
                managedDataArray?.AsSpan(0, count).Clear();
                hasColdManaged = false;
            }
            tail = 0;
            updateActionCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonUnitSpeedCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            nonFastAsciiCount = 0;
            uniformEase = 0;
            hasPendingRemovals = false;
            isSteadyPlaying = false;
        }

        public override bool TryComplete(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCompleteCore(handle, checkIsInSequence) == 0;
        }

        public override void Complete(MotionHandle handle, bool checkIsInSequence = true)
        {
            var error = TryCompleteCore(handle, checkIsInSequence);
            if (error != 0) MotionStorageHelper.ThrowCompleteError(error);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        float CompleteWithCustomCurve(MotionColdCore* corePtr, int denseIndex)
        {
            fixed (AnimationCurveData* cPtr = curvesArray)
            {
                corePtr->Complete(ref timesPtr[denseIndex], durationsPtr[denseIndex], cPtr, denseIndex, out var progress);
                return progress;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        float UpdateWithCustomCurve(MotionColdCore* corePtr, double time, int denseIndex)
        {
            fixed (AnimationCurveData* cPtr = curvesArray)
            {
                corePtr->Update(time, ref timesPtr[denseIndex], ref loopStartsPtr[denseIndex], durationsPtr[denseIndex], invDurationsPtr[denseIndex], cPtr, denseIndex, out var progress);
                return progress;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int TryCompleteCore(MotionHandle handle, bool checkIsInSequence)
        {
            EnsurePipelineCompleted();
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;

            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version)
            {
                return 1;
            }

            var c = coldCorePtr + denseIndex;

            if (c->Status is MotionStatus.None or MotionStatus.Canceled or MotionStatus.Completed)
            {
                return 2;
            }

            if (checkIsInSequence && c->IsInSequence)
            {
                return 3;
            }

            if (c->Loops < 0)
            {
                return 4;
            }

            stateVersion++;
            MotionManager.MarkBatchDirty();
            isSteadyPlaying = false;
            if (!c->IsPreserved) hasPendingRemovals = true;

            float progress;
            if (curvesArray == null)
            {
                c->Complete(ref timesPtr[denseIndex], durationsPtr[denseIndex], null, denseIndex, out progress);
            }
            else
            {
                progress = CompleteWithCustomCurve(c, denseIndex);
            }

            TOptions defaultOpts = default;
            ref var optRef = ref (hasOptions ? ref optionsPtr[denseIndex] : ref defaultOpts);
            var result = default(TAdapter).Evaluate(
                ref startValuesPtr[denseIndex],
                ref endValuesPtr[denseIndex],
                ref optRef,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = timesPtr[denseIndex],
                });

            ref var fastCb = ref fastCallbacks[denseIndex];
            var action = fastCb.Action;
            if (action != null)
            {
                InvokeCompleteUpdate(ref fastCb, action, in result, denseIndex);
            }

            if (hasColdManaged)
            {
                InvokeCompleteColdManaged(denseIndex);
            }

            return 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InvokeCompleteColdManaged(int denseIndex)
        {
            var cAfter = coldCorePtr + denseIndex;
            ref var managedData = ref managedDataArray[denseIndex];
            if (cAfter->WasLoopCompleted)
            {
                managedData.InvokeOnLoopComplete(cAfter->CompletedLoops);
            }
            managedData.InvokeOnComplete();
        }

        void InvokeCompleteUpdate(ref FastCallbackData fastCb, object action, in TValue result, int denseIndex)
        {
            try
            {
                fastCb.Invoke(action, in result, managedDataArray, denseIndex, this);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        public override void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            EnsurePipelineCompleted();
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version)
            {
                Error.MotionNotExists();
            }

            var c = coldCorePtr + denseIndex;

            if (checkIsInSequence && c->IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            stateVersion++;
            MotionManager.MarkBatchDirty();
            isSteadyPlaying = false;

            float progress;
            if (curvesArray == null)
            {
                c->Update(time, ref timesPtr[denseIndex], ref loopStartsPtr[denseIndex], durationsPtr[denseIndex], invDurationsPtr[denseIndex], null, denseIndex, out progress);
            }
            else
            {
                progress = UpdateWithCustomCurve(c, time, denseIndex);
            }

            var status = c->Status;
            if (status == MotionStatus.Completed && !c->IsPreserved)
            {
                hasPendingRemovals = true;
            }

            TOptions defaultOpts = default;
            ref var optRef = ref (hasOptions ? ref optionsPtr[denseIndex] : ref defaultOpts);
            var result = default(TAdapter).Evaluate(
                ref startValuesPtr[denseIndex],
                ref endValuesPtr[denseIndex],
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
                        fastCb.Invoke(action, in result, managedDataArray, denseIndex, this);
                    }
                    catch (Exception ex)
                    {
                        if (!HandleSetTimeException(ex, denseIndex)) return;
                    }
                }

                if (hasCold)
                {
                    var cAfter = coldCorePtr + denseIndex;
                    ref var managedData = ref managedDataArray[denseIndex];
                    if (cAfter->WasLoopCompleted)
                    {
                        managedData.InvokeOnLoopComplete(cAfter->CompletedLoops);
                    }

                    if (status is MotionStatus.Completed && cAfter->WasStatusChanged)
                    {
                        managedData.InvokeOnComplete();
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        bool HandleSetTimeException(Exception ex, int denseIndex)
        {
            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (hasColdManaged)
            {
                ref var managedData = ref managedDataArray[denseIndex];
                if (managedData.CancelOnError)
                {
                    coldCorePtr[denseIndex].Status = MotionStatus.Canceled;
                    hasPendingRemovals = true;
                    isSteadyPlaying = false;
                    MotionManager.MarkBatchDirty();
                    managedData.OnCancelAction?.Invoke();
                    return false;
                }
            }
            return true;
        }

        public override MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            int denseIndex = GetDenseIndexVerified(handle, false);
            var c = coldCorePtr + denseIndex;

            object animCurve = null;
            if (c->Ease == Ease.CustomAnimationCurve && curvesArray != null)
            {
                animCurve = curvesArray[denseIndex];
            }

            return new()
            {
                StartValue = startValuesPtr[denseIndex],
                EndValue = endValuesPtr[denseIndex],
                Options = hasOptions ? optionsPtr[denseIndex] : default(TOptions),
                AnimationCurve = animCurve,
                Duration = durationsPtr[denseIndex],
                Delay = c->Delay,
                DelayType = c->DelayType,
                Loops = c->Loops,
                LoopType = c->LoopType,
                Ease = c->Ease,
                Status = c->Status,
                Time = timesPtr[denseIndex],
                CompletedLoops = c->CompletedLoops,
                PlaybackSpeed = c->PlaybackSpeed,
                IsPreserved = c->IsPreserved,
            };
        }

        public override void Reset()
        {
            EnsurePipelineCompleted();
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
                    managedDataArray?.AsSpan(0, currentTail).Clear();
                }
                tail = 0;
            }
            if (curvesArray != null)
            {
                curvesArray.AsSpan().Clear();
                if (isAllocatorCreated) allocator.Allocator.Rewind();
            }
            hasColdManaged = false;
            updateActionCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonUnitSpeedCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            nonFastAsciiCount = 0;
            uniformEase = 0;
            hasPendingRemovals = false;
            isSteadyPlaying = false;
            stateVersion++;
            MotionManager.MarkBatchDirty();
        }

        public override void Dispose()
        {
            EnsurePipelineCompleted();
            if (slabPtr != null)
            {
                UnsafeUtility.Free(slabPtr, Allocator.Persistent);
                slabPtr = null;
                slabCapacity = 0;
                slabHeaderPtr = null;
                kernelDataPtr = null;
                timesPtr = null;
                loopStartsPtr = null;
                durationsPtr = null;
                invDurationsPtr = null;
                coldCorePtr = null;
                startValuesBytePtr = null;
                endValuesBytePtr = null;
                optionsBytePtr = null;
                startValuesPtr = null;
                endValuesPtr = null;
                optionsPtr = null;
            }
        }
    }
}
