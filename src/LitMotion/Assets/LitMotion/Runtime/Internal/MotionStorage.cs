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
using LitMotion.Adapters;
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

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static unsafe class MotionStorageHelper
    {
        public const byte FlagNonStandardCore = 1;
        public const byte FlagNonRestartLoop = 2;
        public const byte FlagNonFastAscii = 4;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static short ResolveAdapterKind(Type t)
        {
            if (t == typeof(FloatMotionAdapter)) return 1;
            if (t == typeof(DoubleMotionAdapter)) return 2;
            if (t == typeof(IntMotionAdapter)) return 3;
            if (t == typeof(LongMotionAdapter)) return 4;
            if (t == typeof(Vector2MotionAdapter)) return 5;
            if (t == typeof(Vector3MotionAdapter)) return 6;
            if (t == typeof(Vector4MotionAdapter)) return 7;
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool HasColdManagedFromBuilder(byte builderFlags, byte stateCount, MotionBuilderCold cold)
        {
            if (stateCount > 1 || (builderFlags & (MotionBuilderFlags.CancelOnError | MotionBuilderFlags.SkipValuesDuringDelay)) != 0)
            {
                return true;
            }
            if (cold == null) return false;
            return cold.OnCompleteAction != null
                || cold.OnCancelAction != null
                || cold.OnLoopCompleteAction != null
#if LITMOTION_DEBUG
                || cold.DebugName != null
#endif
                ;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte InitializeColdCoreGeneral(
            float duration,
            float delay,
            int loops,
            Ease ease,
            MotionTimeKind timeKind,
            DelayType delayType,
            LoopType loopType,
            byte extraFlags,
            MotionColdCore* core,
            byte* statusPtr,
            byte* easePtr,
            double* timePtr,
            double* loopStartPtr,
            float* durationPtr,
            float* invDurationPtr)
        {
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
            *invDurationPtr = duration > 0f ? 1f / duration : 0f;

            byte eb = (byte)ease;
            *statusPtr = (byte)MotionStatus.Scheduled;
            *easePtr = eb;

            core->PlaybackSpeed = 1f;
            core->Delay = delay;
            core->Loops = loops;
            core->CompletedLoops = 0;
            core->PrevCompletedLoops = 0;
            core->Status = MotionStatus.Scheduled;
            core->PrevStatus = MotionStatus.None;
            core->IsPreserved = false;
            core->IsInSequence = false;
            core->CoreFlags = flags;
            core->EaseByte = eb;
            core->PackedTimeAndDelay = (byte)(((int)timeKind & 0x0F) | (((int)delayType & 0x0F) << 4));
            core->LoopType = loopType;

            return flags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InitializeColdManagedFromBuilder(
            byte builderFlags,
            byte stateCount,
            object state0,
            MotionBuilderCold cold,
            ref ManagedMotionData managedDataRef)
        {
            managedDataRef.CancelOnError = (builderFlags & MotionBuilderFlags.CancelOnError) != 0;
            managedDataRef.SkipValuesDuringDelay = (builderFlags & MotionBuilderFlags.SkipValuesDuringDelay) != 0;
            managedDataRef.StateCount = stateCount;
            if (stateCount > 1 && cold != null)
            {
                managedDataRef.State0 = state0;
                managedDataRef.State1 = cold.State1;
                if (cold.State2 != null) managedDataRef.State2 = cold.State2;
            }
            if (cold != null)
            {
                if (cold.OnLoopCompleteAction != null) managedDataRef.OnLoopCompleteAction = cold.OnLoopCompleteAction;
                if (cold.OnCancelAction != null) managedDataRef.OnCancelAction = cold.OnCancelAction;
                if (cold.OnCompleteAction != null) managedDataRef.OnCompleteAction = cold.OnCompleteAction;
#if LITMOTION_DEBUG
                if (cold.DebugName != null) managedDataRef.DebugName = cold.DebugName;
#endif
            }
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

    internal struct CallbackStateSlot
    {
        public object State;
    }

    internal struct CallbackActionSlot
    {
        public object Action;
    }

    internal struct PageRef<T> where T : class
    {
        public T Page;
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class MotionStorageBase : IMotionStorage, IDisposable
    {
        protected const int InitialCapacity = 256;
        internal const int PageShift = 10;
        internal const int PageSize = 1 << PageShift;
        internal const int PageMask = PageSize - 1;

        public int Id { get; }
        public int Count => tail;

        internal int tail;
        internal int updateActionCount;
        internal int transformBindCount;
        internal int sequenceMotionCount;
        internal bool hasPendingRemovals;
        internal bool hasColdManaged;
        internal int stateVersion;
        internal int nonStandardCoreCount;
        internal int nonRestartCount;
        internal int nonUnitSpeedCount;
        internal int nonSingleStateCount;
        internal int zeroStateCount;
        internal int nonFastAsciiCount;

        internal int slabCapacity;
        internal byte* slabPtr;
        internal MotionSlabHeader* slabHeaderPtr;
        internal BurstKernelData* kernelDataPtr;
        internal double* timesPtr;
        internal double* loopStartsPtr;
        internal float* durationsPtr;
        internal float* invDurationsPtr;
        internal MotionColdCore* coldCorePtr;
        internal byte* statusPtr;
        internal byte* easesPtr;
        internal byte* bindTargetsPtr;
        internal SparseIndex* sparseIndexLookupPtr;
        internal byte* startValuesBytePtr;
        internal byte* endValuesBytePtr;
        internal byte* optionsBytePtr;

        internal readonly bool hasOptions;
        internal readonly bool isStringOptions;
        internal readonly byte valueKind;
        internal readonly short adapterKind;

        internal bool isRunnerScheduled;
        internal double initTime;
        internal double initUnscaledTime;
        internal double initRealtime;

        internal UpdateRunnerBase activePipelineRunner;
        internal SparseSetCore sparseSetCore = new(InitialCapacity);
        internal PageRef<CallbackStateSlot[]>[] statePages = new PageRef<CallbackStateSlot[]>[64];
        internal PageRef<CallbackActionSlot[]>[] actionPages;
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
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static CallbackStateSlot[] AllocateStatePage(PageRef<CallbackStateSlot[]>[] pages, int pageIndex)
        {
            var page = new CallbackStateSlot[PageSize];
            pages[pageIndex].Page = page;
            return page;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static CallbackActionSlot[] AllocateActionPage(PageRef<CallbackActionSlot[]>[] pages, int pageIndex)
        {
            var page = new CallbackActionSlot[PageSize];
            pages[pageIndex].Page = page;
            return page;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static PageRef<CallbackStateSlot[]>[] GrowStateSpine(ref PageRef<CallbackStateSlot[]>[] spine, int minPageIndex)
        {
            int newLen = spine.Length;
            while (newLen <= minPageIndex) newLen *= 2;
            Array.Resize(ref spine, newLen);
            return spine;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static PageRef<CallbackActionSlot[]>[] GrowActionSpine(ref PageRef<CallbackActionSlot[]>[] spine, int minPageIndex)
        {
            int newLen = spine.Length;
            while (newLen <= minPageIndex) newLen *= 2;
            Array.Resize(ref spine, newLen);
            return spine;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal PageRef<CallbackActionSlot[]>[] InitActionSpine()
        {
            var spine = new PageRef<CallbackActionSlot[]>[statePages.Length];
            actionPages = spine;
            return spine;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetStateOnly(int denseIndex, object state)
        {
            int p = denseIndex >> PageShift;
            var sPages = statePages;
            if ((uint)p >= (uint)sPages.Length) sPages = GrowStateSpine(ref statePages, p);
            var sPage = sPages[p].Page ?? AllocateStatePage(sPages, p);
            sPage[denseIndex & PageMask].State = state;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetStateAndAction(int denseIndex, object state, object action)
        {
            int p = denseIndex >> PageShift;
            int off = denseIndex & PageMask;
            var sPages = statePages;
            if ((uint)p >= (uint)sPages.Length) sPages = GrowStateSpine(ref statePages, p);
            var sPage = sPages[p].Page ?? AllocateStatePage(sPages, p);
            sPage[off].State = state;

            var aPages = actionPages ?? InitActionSpine();
            if ((uint)p >= (uint)aPages.Length) aPages = GrowActionSpine(ref actionPages, p);
            var aPage = aPages[p].Page ?? AllocateActionPage(aPages, p);
            aPage[off].Action = action;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal object GetState(int denseIndex)
        {
            var sPage = statePages[denseIndex >> PageShift].Page;
            return sPage != null ? sPage[denseIndex & PageMask].State : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal object GetAction(int denseIndex)
        {
            var aPages = actionPages;
            if (aPages == null) return null;
            int p = denseIndex >> PageShift;
            if ((uint)p >= (uint)aPages.Length) return null;
            var aPage = aPages[p].Page;
            return aPage != null ? aPage[denseIndex & PageMask].Action : null;
        }

        internal void PreallocateCallbackPages(int count, bool includeActions)
        {
            int numPages = (count + PageSize - 1) >> PageShift;
            if (numPages <= 0) return;

            if (statePages.Length < numPages) GrowStateSpine(ref statePages, numPages - 1);
            for (int p = 0; p < numPages; p++)
            {
                statePages[p].Page ??= new CallbackStateSlot[PageSize];
            }

            if (includeActions)
            {
                var aPages = actionPages ?? InitActionSpine();
                if (aPages.Length < numPages) aPages = GrowActionSpine(ref actionPages, numPages - 1);
                for (int p = 0; p < numPages; p++)
                {
                    aPages[p].Page ??= new CallbackActionSlot[PageSize];
                }
            }
        }

        internal void ClearCallbackPages(int count)
        {
            if (count <= 0) return;
            int lastPage = (count - 1) >> PageShift;
            int lastCount = ((count - 1) & PageMask) + 1;

            var sPages = statePages;
            int sMax = lastPage < sPages.Length ? lastPage : sPages.Length - 1;
            for (int p = 0; p <= sMax; p++)
            {
                var page = sPages[p].Page;
                if (page != null)
                {
                    int len = p == lastPage ? lastCount : PageSize;
                    page.AsSpan(0, len).Clear();
                }
            }

            var aPages = actionPages;
            if (aPages != null)
            {
                int aMax = lastPage < aPages.Length ? lastPage : aPages.Length - 1;
                for (int p = 0; p <= aMax; p++)
                {
                    var page = aPages[p].Page;
                    if (page != null)
                    {
                        int len = p == lastPage ? lastCount : PageSize;
                        page.AsSpan(0, len).Clear();
                    }
                }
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
            return nonRestartCount == 0 ? (byte)2 : (byte)1;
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
            if (!sparseSetCore.IsIndexInRange(handle.Index)) return false;
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            return (uint)denseIndex < (uint)tail && slot.Version > 0 && slot.Version == handle.Version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsActive(MotionHandle handle)
        {
            if (!sparseSetCore.IsIndexInRange(handle.Index)) return false;
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version) return false;

            var status = (MotionStatus)statusPtr[denseIndex];
            return status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing ||
                (status is MotionStatus.Completed && coldCorePtr[denseIndex].IsPreserved);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsPlaying(MotionHandle handle)
        {
            if (!sparseSetCore.IsIndexInRange(handle.Index)) return false;
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version) return false;

            var status = (MotionStatus)statusPtr[denseIndex];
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
            if (!sparseSetCore.IsIndexInRange(handle.Index)) return 1;
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version)
            {
                return 1;
            }

            var c = coldCorePtr + denseIndex;
            var status = (MotionStatus)statusPtr[denseIndex];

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
            statusPtr[denseIndex] = (byte)MotionStatus.Canceled;
            hasPendingRemovals = true;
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
            if (!sparseSetCore.IsIndexInRange(handle.Index)) Error.MotionNotExists();
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if ((uint)denseIndex >= (uint)tail) Error.MotionNotExists();

            var c = coldCorePtr + denseIndex;
            if (slot.Version <= 0 || slot.Version != handle.Version || statusPtr[denseIndex] == (byte)MotionStatus.None)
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

            if ((MotionStatus)statusPtr[denseIndex] is not MotionStatus.Scheduled)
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
            var action = GetAction(denseIndex);
            var state = GetState(denseIndex);
            managedRef.UpdateAction = action;
            if (action != null && state != FastCallbackSentinels.NoState && state != FastCallbackSentinels.MultiState)
            {
                managedRef.StateCount = 1;
                managedRef.State0 = state;
            }
            return ref managedRef;
        }

        internal abstract UpdateRunnerBase CreateUpdateRunner();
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
            : base(id, typeof(TOptions) != typeof(NoOptions), typeof(TOptions) == typeof(StringOptions), ResolveValueKind(), MotionStorageHelper.ResolveAdapterKind(typeof(TAdapter)))
        {
            ReallocateSlab(InitialCapacity);
            UpdateRunnerNativeMemory.Register(this);
        }

        internal override UpdateRunnerBase CreateUpdateRunner()
        {
            return new UpdateRunner<TValue, TOptions, TAdapter>(this, initTime, initUnscaledTime, initRealtime);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static long Align64(long x) => (x + 63L) & ~63L;

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ReallocateSlab(int newCap)
        {
            bool hasOpts = hasOptions;
            bool hasBindTargets = valueKind != 0;
            long offset = 0;
            long offHeader = offset; offset = Align64(offset + sizeof(MotionSlabHeader));
            long offKernelData = offset; offset = Align64(offset + sizeof(BurstKernelData));
            long offTimes = offset; offset = Align64(offset + (long)newCap * sizeof(double));
            long offLoopStarts = offset; offset = Align64(offset + (long)newCap * sizeof(double));
            long offDurations = offset; offset = Align64(offset + (long)newCap * sizeof(float));
            long offInvDurations = offset; offset = Align64(offset + (long)newCap * sizeof(float));
            long offColdCore = offset; offset = Align64(offset + (long)newCap * sizeof(MotionColdCore));
            long offStatus = offset; offset = Align64(offset + newCap);
            long offEases = offset; offset = Align64(offset + newCap);
            long offBindTargets = offset;
            if (hasBindTargets)
            {
                offset = Align64(offset + newCap);
            }
            long offSparseLookup = offset; offset = Align64(offset + (long)newCap * sizeof(SparseIndex));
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
                UnsafeUtility.MemCpy(newSlab + offStatus, statusPtr, copyCount);
                UnsafeUtility.MemCpy(newSlab + offEases, easesPtr, copyCount);
                if (hasBindTargets)
                {
                    UnsafeUtility.MemCpy(newSlab + offBindTargets, bindTargetsPtr, copyCount);
                }
                UnsafeUtility.MemCpy(newSlab + offSparseLookup, sparseIndexLookupPtr, (long)copyCount * sizeof(SparseIndex));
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
            statusPtr = newSlab + offStatus;
            easesPtr = newSlab + offEases;
            bindTargetsPtr = hasBindTargets ? (newSlab + offBindTargets) : null;
            sparseIndexLookupPtr = (SparseIndex*)(newSlab + offSparseLookup);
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
            slabHeaderPtr->StatusPtr = statusPtr;
            slabHeaderPtr->EasesPtr = easesPtr;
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
        internal ManagedMotionData[] GetManagedDataArray() => managedDataArray;

        [MethodImpl(MethodImplOptions.NoInlining)]
        void GrowColdArrays(int newCap)
        {
            if (curvesArray != null) ArrayHelper.EnsureCapacity(ref curvesArray, newCap);
            if (managedDataArray != null) ArrayHelper.EnsureCapacity(ref managedDataArray, newCap);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            EnsurePipelineCompleted();
            sparseSetCore.EnsureCapacity(minimumCapacity);
            PreallocateCallbackPages(minimumCapacity, valueKind == 0);
            if (minimumCapacity <= slabCapacity) return;

            int newCap = slabCapacity > 0 ? slabCapacity : InitialCapacity;
            while (newCap < minimumCapacity)
            {
                newCap = newCap < 65536 ? newCap * 4 : newCap * 2;
            }

            if (curvesArray != null || managedDataArray != null) GrowColdArrays(newCap);
            ReallocateSlab(newCap);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            int newCap = slabCapacity < 65536 ? slabCapacity * 4 : slabCapacity * 2;
            sparseSetCore.EnsureCapacity(newCap);
            if (curvesArray != null || managedDataArray != null) GrowColdArrays(newCap);
            ReallocateSlab(newCap);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitCustomCurve(UnityEngine.AnimationCurve animationCurve, int denseIndex)
        {
            MotionStorageHelper.SetCustomAnimationCurve(ref curvesArray, denseIndex, slabCapacity, animationCurve, ref allocator, ref isAllocatorCreated);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitColdManagedOnCreate(byte builderFlags, byte stateCount, object state0, MotionBuilderCold cold, int denseIndex)
        {
            hasColdManaged = true;
            if (managedDataArray == null || managedDataArray.Length < slabCapacity)
            {
                EnsureManagedDataCapacity(slabCapacity);
            }
            MotionStorageHelper.InitializeColdManagedFromBuilder(builderFlags, stateCount, state0, cold, ref managedDataArray[denseIndex]);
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void WriteCoreFromBuilder(ref MotionBuilder<TValue, TOptions, TAdapter> builder, int currentTail)
        {
            byte extraFlags = 0;
            if (isStringOptions && !CheckFastAsciiString(ref builder.startValue, ref builder.endValue, ref builder.options))
            {
                extraFlags = MotionStorageHelper.FlagNonFastAscii;
                nonFastAsciiCount++;
            }

            float dur = builder.duration;
            if ((builder.flags & MotionBuilderFlags.NonDefaultCore) == 0 && extraFlags == 0 && dur > 0f)
            {
                timesPtr[currentTail] = 0.0;
                loopStartsPtr[currentTail] = 0.0;
                durationsPtr[currentTail] = dur;
                invDurationsPtr[currentTail] = 1f / dur;
                statusPtr[currentTail] = (byte)MotionStatus.Scheduled;
                easesPtr[currentTail] = 0;
                coldCorePtr[currentTail] = new MotionColdCore
                {
                    PlaybackSpeed = 1f,
                    Loops = 1,
                    Status = MotionStatus.Scheduled,
                };
                return;
            }

            byte coreFlags = MotionStorageHelper.InitializeColdCoreGeneral(
                dur,
                builder.delay,
                builder.loops,
                builder.ease,
                builder.timeKind,
                builder.delayType,
                builder.loopType,
                extraFlags,
                coldCorePtr + currentTail,
                statusPtr + currentTail,
                easesPtr + currentTail,
                timesPtr + currentTail,
                loopStartsPtr + currentTail,
                durationsPtr + currentTail,
                invDurationsPtr + currentTail);

            if ((coreFlags & (MotionStorageHelper.FlagNonStandardCore | MotionStorageHelper.FlagNonRestartLoop)) != 0)
            {
                if ((coreFlags & MotionStorageHelper.FlagNonStandardCore) != 0) nonStandardCoreCount++;
                if ((coreFlags & MotionStorageHelper.FlagNonRestartLoop) != 0) nonRestartCount++;
            }

            if (builder.ease == Ease.CustomAnimationCurve)
            {
                InitCustomCurve(builder.cold.AnimationCurve, currentTail);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InvokeImmediateCustomCurveBind1(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
        {
            var progress = MotionStorageHelper.EvaluateCustomCurveZero(builder.cold.AnimationCurve);
            var evalResult = default(TAdapter).Evaluate(
                ref builder.startValue,
                ref builder.endValue,
                ref builder.options,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = 0.0,
                });
            UnsafeUtility.As<object, Action<TValue, object>>(ref action)(evalResult, state);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void InvokeImmediateCustomCurveTransform(ref MotionBuilder<TValue, TOptions, TAdapter> builder, Transform transform, byte targetKind)
        {
            var progress = MotionStorageHelper.EvaluateCustomCurveZero(builder.cold.AnimationCurve);
            var evalResult = default(TAdapter).Evaluate(
                ref builder.startValue,
                ref builder.endValue,
                ref builder.options,
                new MotionEvaluationContext
                {
                    Progress = progress,
                    Time = 0.0,
                });
            MotionCallbackInvoke.InvokeTransform(transform, targetKind, in evalResult);
        }

        public MotionHandle CreateBind1(ref MotionBuilder<TValue, TOptions, TAdapter> builder, object state, object action)
        {
            if (activePipelineRunner != null) activePipelineRunner.CompleteActivePipeline();

            var currentTail = tail;
            if ((uint)currentTail >= (uint)slabCapacity)
            {
                Grow();
            }

            startValuesPtr[currentTail] = builder.startValue;
            endValuesPtr[currentTail] = builder.endValue;
            if (hasOptions)
            {
                optionsPtr[currentTail] = builder.options;
            }

            WriteCoreFromBuilder(ref builder, currentTail);
            MotionManager.MarkBatchDirty();

            if (bindTargetsPtr != null) bindTargetsPtr[currentTail] = 0;
            if (action != null)
            {
                SetStateAndAction(currentTail, state, action);
            }

            byte bFlags = builder.flags;
            var bCold = builder.cold;
            if (bCold != null || (bFlags & (MotionBuilderFlags.CancelOnError | MotionBuilderFlags.SkipValuesDuringDelay)) != 0)
            {
                if (MotionStorageHelper.HasColdManagedFromBuilder(bFlags, 1, bCold))
                {
                    InitColdManagedOnCreate(bFlags, 1, state, bCold, currentTail);
                }
            }

            if ((bFlags & MotionBuilderFlags.ImmediateBind) != 0 && action != null)
            {
                if (builder.ease != Ease.CustomAnimationCurve)
                {
                    short ak = adapterKind;
                    if (ak == 1)
                    {
                        float s0 = *(float*)UnsafeUtility.AddressOf(ref builder.startValue);
                        float e0 = *(float*)UnsafeUtility.AddressOf(ref builder.endValue);
                        float v0 = s0 + 0f * (e0 - s0);
                        UnsafeUtility.As<object, Action<float, object>>(ref action)(v0, state);
                    }
                    else
                    {
                        var evalResult = default(TAdapter).Evaluate(
                            ref builder.startValue,
                            ref builder.endValue,
                            ref builder.options,
                            default);
                        UnsafeUtility.As<object, Action<TValue, object>>(ref action)(evalResult, state);
                    }
                }
                else
                {
                    InvokeImmediateCustomCurveBind1(ref builder, state, action);
                }
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookupPtr[allocTail] = sparseIndex;
            tail = allocTail + 1;
            if (action != null) updateActionCount++;

            return new MotionHandle()
            {
                Index = sparseIndex.Index,
                Version = sparseIndex.Version,
                StorageId = Id
            };
        }

        public MotionHandle CreateTransform(ref MotionBuilder<TValue, TOptions, TAdapter> builder, Transform transform, byte targetKind)
        {
            if (activePipelineRunner != null) activePipelineRunner.CompleteActivePipeline();

            var currentTail = tail;
            if ((uint)currentTail >= (uint)slabCapacity)
            {
                Grow();
            }

            startValuesPtr[currentTail] = builder.startValue;
            endValuesPtr[currentTail] = builder.endValue;
            if (hasOptions)
            {
                optionsPtr[currentTail] = builder.options;
            }

            WriteCoreFromBuilder(ref builder, currentTail);
            MotionManager.MarkBatchDirty();

            bindTargetsPtr[currentTail] = targetKind;
            SetStateOnly(currentTail, transform);

            byte bFlags = builder.flags;
            var bCold = builder.cold;
            if (bCold != null || (bFlags & (MotionBuilderFlags.CancelOnError | MotionBuilderFlags.SkipValuesDuringDelay)) != 0)
            {
                if (MotionStorageHelper.HasColdManagedFromBuilder(bFlags, 1, bCold))
                {
                    InitColdManagedOnCreate(bFlags, 1, transform, bCold, currentTail);
                }
            }

            if ((bFlags & MotionBuilderFlags.ImmediateBind) != 0)
            {
                if (builder.ease != Ease.CustomAnimationCurve)
                {
                    short ak = adapterKind;
                    if (ak == 6)
                    {
                        Vector3 s0 = *(Vector3*)UnsafeUtility.AddressOf(ref builder.startValue);
                        Vector3 e0 = *(Vector3*)UnsafeUtility.AddressOf(ref builder.endValue);
                        Vector3 v0 = new Vector3(
                            s0.x + 0f * (e0.x - s0.x),
                            s0.y + 0f * (e0.y - s0.y),
                            s0.z + 0f * (e0.z - s0.z));
                        if (targetKind == TransformBindTarget.Position) transform.position = v0;
                        else if (targetKind == TransformBindTarget.LocalPosition) transform.localPosition = v0;
                        else transform.localScale = v0;
                    }
                    else
                    {
                        var evalResult = default(TAdapter).Evaluate(
                            ref builder.startValue,
                            ref builder.endValue,
                            ref builder.options,
                            default);
                        MotionCallbackInvoke.InvokeTransform(transform, targetKind, in evalResult);
                    }
                }
                else
                {
                    InvokeImmediateCustomCurveTransform(ref builder, transform, targetKind);
                }
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookupPtr[allocTail] = sparseIndex;
            tail = allocTail + 1;
            updateActionCount++;
            transformBindCount++;

            return new MotionHandle()
            {
                Index = sparseIndex.Index,
                Version = sparseIndex.Version,
                StorageId = Id
            };
        }

        public MotionHandle Create(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
        {
            if (builder.transformTarget != 0)
            {
                return CreateTransform(ref builder, (Transform)builder.tempState0, builder.transformTarget);
            }

            if (activePipelineRunner != null) activePipelineRunner.CompleteActivePipeline();

            var currentTail = tail;
            if ((uint)currentTail >= (uint)slabCapacity)
            {
                Grow();
            }

            startValuesPtr[currentTail] = builder.startValue;
            endValuesPtr[currentTail] = builder.endValue;
            if (hasOptions)
            {
                optionsPtr[currentTail] = builder.options;
            }

            WriteCoreFromBuilder(ref builder, currentTail);
            MotionManager.MarkBatchDirty();

            if (bindTargetsPtr != null) bindTargetsPtr[currentTail] = 0;
            var updateAction = builder.tempAction;
            byte sc = builder.stateCount;
            object storedState = null;
            if (updateAction != null)
            {
                if (sc == 1)
                {
                    storedState = builder.tempState0;
                }
                else if (sc == 0)
                {
                    storedState = FastCallbackSentinels.NoState;
                    nonSingleStateCount++;
                    zeroStateCount++;
                }
                else
                {
                    storedState = FastCallbackSentinels.MultiState;
                    nonSingleStateCount++;
                }
                SetStateAndAction(currentTail, storedState, updateAction);
            }

            byte bFlags = builder.flags;
            var bCold = builder.cold;
            if (MotionStorageHelper.HasColdManagedFromBuilder(bFlags, sc, bCold))
            {
                InitColdManagedOnCreate(bFlags, sc, builder.tempState0, bCold, currentTail);
            }

            if ((bFlags & MotionBuilderFlags.ImmediateBind) != 0 && updateAction != null)
            {
                var progress = builder.ease == Ease.CustomAnimationCurve
                    ? MotionStorageHelper.EvaluateCustomCurveZero(bCold.AnimationCurve)
                    : 0f;
                var evalResult = default(TAdapter).Evaluate(
                    ref builder.startValue,
                    ref builder.endValue,
                    ref builder.options,
                    new MotionEvaluationContext
                    {
                        Progress = progress,
                        Time = 0.0,
                    });
                MotionCallbackInvoke.InvokeGeneral(updateAction, storedState, 0, in evalResult, managedDataArray, currentTail);
            }

            var allocTail = tail;
            var sparseIndex = sparseSetCore.Alloc(allocTail);
            sparseIndexLookupPtr[allocTail] = sparseIndex;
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

            byte removedTarget = bindTargetsPtr != null ? bindTargetsPtr[denseIndex] : (byte)0;
            if (removedTarget != 0)
            {
                updateActionCount--;
                transformBindCount--;
            }
            else
            {
                var removedAction = GetAction(denseIndex);
                if (removedAction != null)
                {
                    updateActionCount--;
                    var st = GetState(denseIndex);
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

            var prevSparseIndex = sparseIndexLookupPtr[denseIndex];

            if (denseIndex != newTail)
            {
                timesPtr[denseIndex] = timesPtr[newTail];
                loopStartsPtr[denseIndex] = loopStartsPtr[newTail];
                durationsPtr[denseIndex] = durationsPtr[newTail];
                invDurationsPtr[denseIndex] = invDurationsPtr[newTail];
                coldCorePtr[denseIndex] = coldCorePtr[newTail];
                statusPtr[denseIndex] = statusPtr[newTail];
                easesPtr[denseIndex] = easesPtr[newTail];
                if (bindTargetsPtr != null) bindTargetsPtr[denseIndex] = bindTargetsPtr[newTail];
                startValuesPtr[denseIndex] = startValuesPtr[newTail];
                endValuesPtr[denseIndex] = endValuesPtr[newTail];
                if (hasOptions) optionsPtr[denseIndex] = optionsPtr[newTail];

                if (curvesArray != null)
                {
                    (curvesArray[denseIndex], curvesArray[newTail]) = (curvesArray[newTail], curvesArray[denseIndex]);
                }

                int tailP = newTail >> PageShift;
                int tailOff = newTail & PageMask;
                var tailSPage = statePages[tailP].Page;
                object movedState = tailSPage != null ? tailSPage[tailOff].State : null;
                if (movedState != null || statePages[denseIndex >> PageShift].Page != null)
                {
                    SetStateOnly(denseIndex, movedState);
                }
                if (actionPages != null)
                {
                    var tailAPage = tailP < actionPages.Length ? actionPages[tailP].Page : null;
                    object movedAction = tailAPage != null ? tailAPage[tailOff].Action : null;
                    int dstP = denseIndex >> PageShift;
                    if (movedAction != null || (dstP < actionPages.Length && actionPages[dstP].Page != null))
                    {
                        if (dstP >= actionPages.Length) GrowActionSpine(ref actionPages, dstP);
                        (actionPages[dstP].Page ?? AllocateActionPage(actionPages, dstP))[denseIndex & PageMask].Action = movedAction;
                    }
                }

                if (hasColdManaged && managedDataArray != null)
                {
                    managedDataArray[denseIndex] = managedDataArray[newTail];
                }

                var currentSparseIndex = sparseIndexLookupPtr[newTail];
                sparseIndexLookupPtr[denseIndex] = currentSparseIndex;

                if (currentSparseIndex.Version != 0)
                {
                    ref var slot = ref sparseSetCore.GetSlotRefUnchecked(currentSparseIndex.Index);
                    slot.DenseIndex = denseIndex;
                }
            }

            int clearP = newTail >> PageShift;
            int clearOff = newTail & PageMask;
            if (clearP < statePages.Length && statePages[clearP].Page != null)
            {
                statePages[clearP].Page[clearOff].State = null;
            }
            if (actionPages != null && clearP < actionPages.Length && actionPages[clearP].Page != null)
            {
                actionPages[clearP].Page[clearOff].Action = null;
            }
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
                ptr[i] = sparseIndexLookupPtr[ptr[i]].Index;
            }

            for (int i = length - 1; i >= 0; i--)
            {
                RemoveAt(sparseSetCore.GetSlotRefUnchecked(ptr[i]).DenseIndex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void RemoveAllFull(int count)
        {
            sparseSetCore.FreeBatch(sparseIndexLookupPtr, count);

            if (updateActionCount > 0)
            {
                ClearCallbackPages(count);
            }
            if (hasColdManaged)
            {
                managedDataArray?.AsSpan(0, count).Clear();
                hasColdManaged = false;
            }
            tail = 0;
            updateActionCount = 0;
            transformBindCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonUnitSpeedCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            nonFastAsciiCount = 0;
            hasPendingRemovals = false;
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
            if (!sparseSetCore.IsIndexInRange(handle.Index)) return 1;
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;

            if ((uint)denseIndex >= (uint)tail || slot.Version <= 0 || slot.Version != handle.Version)
            {
                return 1;
            }

            var c = coldCorePtr + denseIndex;

            if ((MotionStatus)statusPtr[denseIndex] is MotionStatus.None or MotionStatus.Canceled or MotionStatus.Completed)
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
            statusPtr[denseIndex] = (byte)MotionStatus.Completed;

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

            byte bt = bindTargetsPtr != null ? bindTargetsPtr[denseIndex] : (byte)0;
            var action = bt == 0 ? GetAction(denseIndex) : null;
            if (bt != 0 || action != null)
            {
                InvokeCompleteUpdate(action, GetState(denseIndex), bt, in result, denseIndex);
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

        void InvokeCompleteUpdate(object action, object state, byte bindTarget, in TValue result, int denseIndex)
        {
            try
            {
                MotionCallbackInvoke.InvokeGeneral(action, state, bindTarget, in result, managedDataArray, denseIndex);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        public override void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            EnsurePipelineCompleted();
            if (!sparseSetCore.IsIndexInRange(handle.Index)) Error.MotionNotExists();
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
            statusPtr[denseIndex] = (byte)status;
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
                byte bt = bindTargetsPtr != null ? bindTargetsPtr[denseIndex] : (byte)0;
                var action = bt == 0 ? GetAction(denseIndex) : null;
                if (bt != 0 || action != null)
                {
                    try
                    {
                        MotionCallbackInvoke.InvokeGeneral(action, GetState(denseIndex), bt, in result, managedDataArray, denseIndex);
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
                    statusPtr[denseIndex] = (byte)MotionStatus.Canceled;
                    hasPendingRemovals = true;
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
                Status = (MotionStatus)statusPtr[denseIndex],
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
                    ClearCallbackPages(currentTail);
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
            transformBindCount = 0;
            sequenceMotionCount = 0;
            nonStandardCoreCount = 0;
            nonRestartCount = 0;
            nonUnitSpeedCount = 0;
            nonSingleStateCount = 0;
            zeroStateCount = 0;
            nonFastAsciiCount = 0;
            hasPendingRemovals = false;
            stateVersion++;
            MotionManager.MarkBatchDirty();
        }

        public override void Dispose()
        {
            EnsurePipelineCompleted();
            sparseSetCore.Dispose();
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
                statusPtr = null;
                easesPtr = null;
                bindTargetsPtr = null;
                sparseIndexLookupPtr = null;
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
