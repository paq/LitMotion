using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LitMotion.Adapters;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.IL2CPP.CompilerServices;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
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

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class UpdateRunnerBase : IUpdateRunner
    {
        internal readonly MotionStorageBase baseStorage;
        internal readonly short adapterKind;
        internal readonly int valueSize;
        internal readonly int parallelThreshold;
        internal double prevTime;
        internal double prevUnscaledTime;
        internal double prevRealtime;

        protected UpdateRunnerBase(MotionStorageBase baseStorage, short adapterKind, int valueSize, int parallelThreshold, double time, double unscaledTime, double realtime)
        {
            this.baseStorage = baseStorage;
            this.adapterKind = adapterKind;
            this.valueSize = valueSize;
            this.parallelThreshold = parallelThreshold;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            if (baseStorage.kernelDataPtr != null)
            {
                baseStorage.kernelDataPtr->AdapterKind = adapterKind;
            }
        }

        public IMotionStorage UntypedStorage => baseStorage;
        IMotionStorage IUpdateRunner.Storage => baseStorage;
        public abstract void Update(double time, double unscaledTime, double realtime);
        public abstract void Reset(double time, double unscaledTime, double realtime);
        internal abstract void FinishBatchedInPlace(ref BurstKernelData data);
        internal abstract void InvokeBatchedPlaying(byte* outputPtr, int count);
        internal abstract void CompleteActivePipeline();
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static unsafe class UpdateRunnerBatcher
    {
        sealed class ScratchCleanup : IDisposable
        {
            public void Dispose()
            {
                if (batchItemsPtr != null)
                {
                    UnsafeUtility.Free(batchItemsPtr, Allocator.Persistent);
                    batchItemsPtr = null;
                    batchItemsCap = 0;
                }
                if (scratchPtr != null)
                {
                    UnsafeUtility.Free(scratchPtr, Allocator.Persistent);
                    scratchPtr = null;
                    scratchCapBytes = 0;
                }
            }
        }

        static bool batchScratchInUse;
        static bool cleanupRegistered;
        static BurstKernelData* batchItemsPtr;
        static int batchItemsCap;
        static byte* scratchPtr;
        static long scratchCapBytes;
        static UpdateRunnerBase[] activeRunners;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static long Align64(long x) => (x + 63L) & ~63L;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void UpdateRunners(UpdateRunnerBase[] runners, int runnerCount, double time, double unscaledTime, double realtime)
        {
            if (runnerCount == 1)
            {
                runners[0].Update(time, unscaledTime, realtime);
                return;
            }

            UpdateRunnerBase firstActive = null;
            int firstActiveIdx = -1;

            for (int i = 0; i < runnerCount; i++)
            {
                var r = runners[i];
                var s = r.baseStorage;
                int c = s.tail;
                if (c == 0 || (s.sequenceMotionCount == c && !s.hasPendingRemovals))
                {
                    r.prevTime = time;
                    r.prevUnscaledTime = unscaledTime;
                    r.prevRealtime = realtime;
                    continue;
                }

                if (firstActive == null)
                {
                    firstActive = r;
                    firstActiveIdx = i;
                }
                else
                {
                    if (!batchScratchInUse)
                    {
                        ExecuteMultiRunnerBatchGuarded(runners, firstActiveIdx, runnerCount, time, unscaledTime, realtime);
                    }
                    else
                    {
                        firstActive.Update(time, unscaledTime, realtime);
                        for (int j = i; j < runnerCount; j++)
                        {
                            runners[j].Update(time, unscaledTime, realtime);
                        }
                    }
                    return;
                }
            }

            firstActive?.Update(time, unscaledTime, realtime);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecuteMultiRunnerBatchGuarded(UpdateRunnerBase[] runners, int startIdx, int runnerCount, double time, double unscaledTime, double realtime)
        {
            batchScratchInUse = true;
            try
            {
                ExecuteMultiRunnerBatchCore(runners, startIdx, runnerCount, time, unscaledTime, realtime);
            }
            finally
            {
                MotionManager.BatchChecking = 0;
                batchScratchInUse = false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void EnsureBatchBuffers(int maxRunners, long minScratchBytes)
        {
            if (!cleanupRegistered)
            {
                cleanupRegistered = true;
                UpdateRunnerNativeMemory.Register(new ScratchCleanup());
            }

            if (activeRunners == null || activeRunners.Length < maxRunners)
            {
                int cap = math.max(32, math.ceilpow2(maxRunners));
                activeRunners = new UpdateRunnerBase[cap];
            }

            if (batchItemsCap < maxRunners)
            {
                if (batchItemsPtr != null) UnsafeUtility.Free(batchItemsPtr, Allocator.Persistent);
                int cap = math.max(32, math.ceilpow2(maxRunners));
                batchItemsPtr = (BurstKernelData*)UnsafeUtility.Malloc((long)cap * sizeof(BurstKernelData), 64, Allocator.Persistent);
                UnsafeUtility.MemClear(batchItemsPtr, (long)cap * sizeof(BurstKernelData));
                batchItemsCap = cap;
            }

            if (scratchCapBytes < minScratchBytes)
            {
                long cap = scratchCapBytes > 0 ? scratchCapBytes : 65536L;
                while (cap < minScratchBytes) cap *= 2L;
                byte* newScratch = (byte*)UnsafeUtility.Malloc(cap, 64, Allocator.Persistent);
                if (scratchPtr != null)
                {
                    UnsafeUtility.MemCpy(newScratch, scratchPtr, scratchCapBytes);
                    UnsafeUtility.Free(scratchPtr, Allocator.Persistent);
                }
                scratchPtr = newScratch;
                scratchCapBytes = cap;
            }
        }

        static void ExecuteMultiRunnerBatchCore(UpdateRunnerBase[] runners, int startIdx, int runnerCount, double time, double unscaledTime, double realtime)
        {
            int maxActive = runnerCount - startIdx;
            if (batchItemsCap < maxActive || scratchCapBytes == 0)
            {
                EnsureBatchBuffers(maxActive, 65536L);
            }

            var runnerRefs = activeRunners;
            var items = batchItemsPtr;
            long cursorOffset = 0;
            int batchLen = 0;
            int burstEligibleCount = 0;

            for (int i = startIdx; i < runnerCount; i++)
            {
                var r = runners[i];
                var s = r.baseStorage;
                int c = s.tail;
                if (c == 0 || (s.sequenceMotionCount == c && !s.hasPendingRemovals))
                {
                    r.prevTime = time;
                    r.prevUnscaledTime = unscaledTime;
                    r.prevRealtime = realtime;
                    continue;
                }

                int b = batchLen++;
                runnerRefs[b] = r;
                var d = items + b;

                byte fastMode = s.GetFastMode();
                short kind = r.adapterKind;
                bool hasCb = s.updateActionCount > 0;
                int effThreshold = hasCb ? r.parallelThreshold : 131072;

                if (b == 0)
                {
                    if (kind != 0 && c < effThreshold && fastMode != 0 && s.curvesArray == null)
                    {
                        double dt = time - r.prevTime;
                        r.prevTime = time;
                        r.prevUnscaledTime = unscaledTime;
                        r.prevRealtime = realtime;
                        s.ClearPendingRemovals();

                        long outOffset = -1;
                        if (hasCb)
                        {
                            long outLen = Align64((long)c * r.valueSize);
                            if (cursorOffset + outLen > scratchCapBytes)
                            {
                                EnsureBatchBuffers(maxActive, cursorOffset + outLen);
                            }
                            outOffset = cursorOffset;
                            cursorOffset += outLen;
                        }

                        d->DeltaTime = dt;
                        d->Slab = s.slabHeaderPtr;
                        d->DestTimesPtr = s.timesPtr;
                        d->OutputPtr = (byte*)outOffset;
                        d->StartIndex = 0;
                        d->EndIndex = c;
                        d->AdapterKind = kind;
                        d->FastMode = fastMode;
                        d->NonUnitSpeed = s.nonUnitSpeedCount != 0 ? (byte)1 : (byte)0;
                        d->HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0;
                        d->FastAscii = s.nonFastAsciiCount == 0 ? (byte)1 : (byte)0;
                        d->SkipOutput = hasCb ? (byte)0 : (byte)1;
                        d->Speculative = 0;
                        d->SpeculativeClean = 1;
                        burstEligibleCount++;
                    }
                    else
                    {
                        d->AdapterKind = -1;
                    }
                }
                else
                {
                    double dt = time - r.prevTime;
                    if (kind != 0 && c < effThreshold && fastMode != 0 && s.statusPtr[0] == (byte)MotionStatus.Playing && s.nonUnitSpeedCount == 0 && dt >= 0.0)
                    {
                        long timesLen = Align64((long)c * sizeof(double));
                        long outLen = hasCb ? Align64((long)c * r.valueSize) : 0;
                        if (cursorOffset + timesLen + outLen > scratchCapBytes)
                        {
                            EnsureBatchBuffers(maxActive, cursorOffset + timesLen + outLen);
                        }

                        long timesOff = cursorOffset;
                        cursorOffset += timesLen;
                        long outOff = -1;
                        if (hasCb)
                        {
                            outOff = cursorOffset;
                            cursorOffset += outLen;
                        }

                        d->DeltaTime = dt;
                        d->Slab = s.slabHeaderPtr;
                        d->DestTimesPtr = (double*)timesOff;
                        d->OutputPtr = (byte*)outOff;
                        d->StartIndex = 0;
                        d->EndIndex = c;
                        d->AdapterKind = kind;
                        d->FastMode = fastMode;
                        d->NonUnitSpeed = 0;
                        d->HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0;
                        d->FastAscii = s.nonFastAsciiCount == 0 ? (byte)1 : (byte)0;
                        d->SkipOutput = hasCb ? (byte)0 : (byte)1;
                        d->Speculative = 1;
                        d->SpeculativeClean = 0;
                        burstEligibleCount++;
                    }
                    else
                    {
                        d->AdapterKind = -1;
                    }
                }
            }

            if (burstEligibleCount > 0)
            {
                byte* baseScratch = scratchPtr;
                if (items[0].AdapterKind > 0)
                {
                    long outOff0 = (long)items[0].OutputPtr;
                    items[0].OutputPtr = outOff0 >= 0 ? (baseScratch + outOff0) : null;
                }
                for (int b = 1; b < batchLen; b++)
                {
                    var d = items + b;
                    if (d->AdapterKind > 0)
                    {
                        d->DestTimesPtr = (double*)(baseScratch + (long)d->DestTimesPtr);
                        long outOff = (long)d->OutputPtr;
                        d->OutputPtr = outOff >= 0 ? (baseScratch + outOff) : null;
                    }
                }

                BurstMotionKernels.EvaluateBatch(items, batchLen);
            }

            MotionManager.BatchDirty = 0;
            MotionManager.BatchChecking = 1;

            for (int b = 0; b < batchLen; b++)
            {
                var r = runnerRefs[b];
                runnerRefs[b] = null;
                ref var d = ref items[b];

                if (b == 0 && d.AdapterKind > 0)
                {
                    r.FinishBatchedInPlace(ref d);
                }
                else if (d.AdapterKind > 0 && d.SpeculativeClean != 0 && MotionManager.BatchDirty == 0)
                {
                    var s = r.baseStorage;
                    r.prevTime = time;
                    r.prevUnscaledTime = unscaledTime;
                    r.prevRealtime = realtime;
                    s.ClearPendingRemovals();

                    double* dstT = s.timesPtr;
                    double* srcT = d.DestTimesPtr;
                    int n = d.EndIndex;
                    if (n <= 128)
                    {
                        int k = 0;
                        for (; k + 4 <= n; k += 4)
                        {
                            dstT[k] = srcT[k];
                            dstT[k + 1] = srcT[k + 1];
                            dstT[k + 2] = srcT[k + 2];
                            dstT[k + 3] = srcT[k + 3];
                        }
                        for (; k < n; k++)
                        {
                            dstT[k] = srcT[k];
                        }
                    }
                    else
                    {
                        UnsafeUtility.MemCpy(dstT, srcT, (long)n * sizeof(double));
                    }

                    if (s.updateActionCount > 0)
                    {
                        r.InvokeBatchedPlaying(d.OutputPtr, n);
                    }
                }
                else
                {
                    r.Update(time, unscaledTime, realtime);
                }
            }
        }
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static partial class UpdateRunnerNativeMemory
    {
        static bool isInitialized;
        static Stack<IDisposable> disposables;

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
            (disposables ??= new()).Push(disposable);
        }

#if UNITY_7000_0_OR_NEWER
        [UnityEngine.OnExitingPlayMode]
#endif
        static void DisposeAll()
        {
            if (disposables == null) return;
            while (disposables.TryPop(out var d))
            {
                d.Dispose();
            }
        }
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class UpdateRunner<TValue, TOptions, TAdapter> : UpdateRunnerBase, IDisposable
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int StackAllocCompletedLimit = 512;
        const int MaxPipelineSlices = 8;

        static int ResolveParallelThreshold(short kind)
        {
            return kind is >= 1 and <= 11 ? 16384 : 2048;
        }

        public UpdateRunner(MotionStorage<TValue, TOptions, TAdapter> storage, double time, double unscaledTime, double realtime)
            : base(storage, storage.adapterKind, sizeof(TValue), ResolveParallelThreshold(storage.adapterKind), time, unscaledTime, realtime)
        {
            this.storage = storage;
        }

        readonly MotionStorage<TValue, TOptions, TAdapter> storage;

        TValue* persistentOutputPtr;
        int persistentOutputCap;
        NativeArray<TValue> parallelOutput;
        NativeList<int> parallelCompletedList;
        int* parallelFlagsPtr;
        JobHandle[] pipelineHandles;
        int pipelineNextSlice;
        int pipelineSliceCount;
        bool registeredCleanup;

        public MotionStorage<TValue, TOptions, TAdapter> Storage => storage;

        internal override void CompleteActivePipeline()
        {
            var handles = pipelineHandles;
            int total = pipelineSliceCount;
            for (int p = pipelineNextSlice; p < total; p++)
            {
                handles[p].Complete();
            }
            pipelineNextSlice = total;
            pipelineSliceCount = 0;
            storage.activePipelineRunner = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TValue* GetOutputBuffer(int count)
        {
            return count <= persistentOutputCap ? persistentOutputPtr : GrowPersistentOutput(count);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        TValue* GrowPersistentOutput(int count)
        {
            if (!registeredCleanup)
            {
                registeredCleanup = true;
                UpdateRunnerNativeMemory.Register(this);
            }
            if (persistentOutputPtr != null)
            {
                UnsafeUtility.Free(persistentOutputPtr, Allocator.Persistent);
            }
            int cap = math.max(64, math.ceilpow2(count));
            persistentOutputPtr = (TValue*)UnsafeUtility.Malloc((long)cap * sizeof(TValue), 64, Allocator.Persistent);
            persistentOutputCap = cap;
            return persistentOutputPtr;
        }

        public override void Update(double time, double unscaledTime, double realtime)
        {
            var s = storage;
            var count = s.tail;
            if (count == 0 || (s.sequenceMotionCount == count && !s.hasPendingRemovals))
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

            int effThreshold = (s.updateActionCount > 0 || adapterKind == 0) ? parallelThreshold : 131072;

            if (count < effThreshold)
            {
                if (fastMode != 0 && adapterKind != 0)
                {
                    ExecuteSingleThreadFast(s, count, deltaTime, fastMode);
                }
                else if (count <= StackAllocCompletedLimit)
                {
                    int* completedPtr = stackalloc int[count];
                    ExecuteSingleThreadGeneral(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, completedPtr, fastMode);
                }
                else
                {
                    ExecuteSingleThreadLargeCompleted(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, fastMode);
                }
            }
            else
            {
                UpdateParallel(count, deltaTime, unscaledDeltaTime, realDeltaTime, fastMode);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void ExecuteSingleThreadFast(
            MotionStorage<TValue, TOptions, TAdapter> s,
            int count,
            double deltaTime,
            byte fastMode)
        {
            var d = s.kernelDataPtr;
            d->DeltaTime = deltaTime;
            d->EndIndex = count;
            d->FastMode = fastMode;
            d->NonUnitSpeed = s.nonUnitSpeedCount != 0 ? (byte)1 : (byte)0;
            d->HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0;
            d->FastAscii = s.nonFastAsciiCount == 0 ? (byte)1 : (byte)0;

            bool hasBoundCallbacks = s.updateActionCount > 0;
            if (!hasBoundCallbacks)
            {
                d->SkipOutput = 1;
                BurstMotionKernels.Execute(d);
                uint fl = d->Flags;

                if (fl != 0)
                {
                    if ((fl & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                    if ((fl & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                    {
                        InvokeCallbacksNoOutput(s, count);
                    }
                }
            }
            else
            {
                TValue* outPtr = GetOutputBuffer(count);
                d->OutputPtr = (byte*)outPtr;
                d->SkipOutput = 0;
                BurstMotionKernels.Execute(d);
                uint fl = d->Flags;
                DispatchManagedCallbacks(s, outPtr, count, fl, true);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ExecuteSingleThreadLargeCompleted(MotionStorage<TValue, TOptions, TAdapter> s, int count, double deltaTime, double unscaledDeltaTime, double realDeltaTime, byte fastMode)
        {
            fixed (int* completedPtr = s.GetCompletedIndexArray(count))
            {
                ExecuteSingleThreadGeneral(s, count, deltaTime, unscaledDeltaTime, realDeltaTime, completedPtr, fastMode);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ExecuteSingleThreadGeneral(
            MotionStorage<TValue, TOptions, TAdapter> s,
            int count,
            double deltaTime,
            double unscaledDeltaTime,
            double realDeltaTime,
            int* completedPtr,
            byte fastMode)
        {
            bool hasBoundCallbacks = s.updateActionCount > 0;
            short kind = adapterKind;

            var d = s.kernelDataPtr;
            d->DeltaTime = deltaTime;
            d->UnscaledDeltaTime = unscaledDeltaTime;
            d->RealDeltaTime = realDeltaTime;
            d->CompletedPtr = completedPtr;
            d->EndIndex = count;
            d->CompletedCount = 0;
            d->Flags = 0u;
            d->FastMode = fastMode;
            d->NonUnitSpeed = s.nonUnitSpeedCount != 0 ? (byte)1 : (byte)0;
            d->HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0;
            d->FastAscii = s.nonFastAsciiCount == 0 ? (byte)1 : (byte)0;

            int compCount;
            uint fl;

            if (!hasBoundCallbacks && kind != 0)
            {
                d->SkipOutput = 1;
                BurstMotionKernels.Execute(d);
                fl = d->Flags;
                compCount = d->CompletedCount;
                d->CompletedPtr = null;

                if ((fl & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                if ((fl & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                {
                    InvokeCallbacksNoOutput(s, count);
                }
            }
            else
            {
                TValue* outPtr = GetOutputBuffer(count);
                d->OutputPtr = (byte*)outPtr;
                d->SkipOutput = 0;

                fixed (AnimationCurveData* curvesPtr = s.curvesArray)
                {
                    d->CurvesPtr = curvesPtr;
                    if (kind != 0)
                    {
                        BurstMotionKernels.Execute(d);
                    }
                    else
                    {
                        DispatchGenericAdapter(s, outPtr, d);
                    }
                    d->CurvesPtr = null;
                }

                fl = d->Flags;
                compCount = d->CompletedCount;
                d->CompletedPtr = null;
                if (compCount < count)
                {
                    DispatchManagedCallbacks(s, outPtr, count, fl, hasBoundCallbacks);
                }
            }

            if (compCount > 0)
            {
                s.RemoveAll(completedPtr, compCount);
            }
        }

        internal override void FinishBatchedInPlace(ref BurstKernelData d)
        {
            var s = storage;
            int count = d.EndIndex;
            uint fl = d.Flags;

            if (d.SkipOutput != 0)
            {
                if (fl != 0)
                {
                    if ((fl & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                    if ((fl & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                    {
                        InvokeCallbacksNoOutput(s, count);
                    }
                }
            }
            else
            {
                DispatchManagedCallbacks(s, (TValue*)d.OutputPtr, count, fl, s.updateActionCount > 0);
            }
        }

        internal override void InvokeBatchedPlaying(byte* outputPtr, int count)
        {
            var s = storage;
            if (s.nonSingleStateCount == 0)
            {
                InvokeSingleStatePlayingRange(s, (TValue*)outputPtr, 0, count, count);
            }
            else if (s.zeroStateCount == s.updateActionCount)
            {
                InvokeZeroStatePlayingRange(s, (TValue*)outputPtr, 0, count, count);
            }
            else
            {
                InvokeMixedStatePlayingRange(s, (TValue*)outputPtr, 0, count, count);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void DispatchManagedCallbacks(
            MotionStorage<TValue, TOptions, TAdapter> s,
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
                    if (s.nonSingleStateCount == 0)
                    {
                        InvokeSingleStatePlayingRange(s, outputPtr, 0, count, count);
                    }
                    else if (s.zeroStateCount == s.updateActionCount)
                    {
                        InvokeZeroStatePlayingRange(s, outputPtr, 0, count, count);
                    }
                    else
                    {
                        InvokeMixedStatePlayingRange(s, outputPtr, 0, count, count);
                    }
                }
            }
            else if (hasBoundCallbacks || ((flags & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged))
            {
                InvokeCallbacks(s, outputPtr, 0, count);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void DispatchGenericAdapter(
            MotionStorage<TValue, TOptions, TAdapter> s,
            TValue* outputPtr,
            BurstKernelData* d)
        {
            int count = d->EndIndex;
            var progresses = new NativeArray<float>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var times = new NativeArray<double>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            var activeMask = new NativeArray<byte>(count, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            try
            {
                var pPtr = (float*)progresses.GetUnsafePtr();
                var tPtr = (double*)times.GetUnsafePtr();
                var mPtr = (byte*)activeMask.GetUnsafePtr();

                BurstMotionKernels.UpdateCoreGeneric(d, pPtr, tPtr, mPtr);

                var startPtr = s.GetStartValuesPtr();
                var endPtr = s.GetEndValuesPtr();
                var optionsPtr = s.GetOptionsPtr();
                TOptions defaultOpts = default;
                for (int i = 0; i < count; i++)
                {
                    if (mPtr[i] != 0)
                    {
                        ref var optRef = ref (optionsPtr != null ? ref optionsPtr[i] : ref defaultOpts);
                        outputPtr[i] = default(TAdapter).Evaluate(
                            ref startPtr[i],
                            ref endPtr[i],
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

            if (parallelFlagsPtr == null)
            {
                parallelFlagsPtr = (int*)UnsafeUtility.Malloc(sizeof(int), 4, Allocator.Persistent);
            }

            pipelineHandles ??= new JobHandle[MaxPipelineSlices];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void UpdateParallel(int count, double deltaTime, double unscaledDeltaTime, double realDeltaTime, byte fastMode)
        {
            if (!parallelOutput.IsCreated || parallelOutput.Length < count || !parallelCompletedList.IsCreated || parallelCompletedList.Capacity < count || parallelFlagsPtr == null || pipelineHandles == null)
            {
                EnsureParallelBuffers(count);
            }

            parallelCompletedList.Clear();
            *parallelFlagsPtr = 0;

            var s = storage;
            bool hasBoundCallbacks = s.updateActionCount > 0;
            byte skipOutput = (!hasBoundCallbacks && adapterKind != 0) ? (byte)1 : (byte)0;

            if (fastMode != 0 && adapterKind != 0)
            {
                var outputPtr = skipOutput != 0 ? null : (TValue*)parallelOutput.GetUnsafePtr();

                BurstKernelData baseData = default;
                baseData.DeltaTime = deltaTime;
                baseData.UnscaledDeltaTime = unscaledDeltaTime;
                baseData.RealDeltaTime = realDeltaTime;
                baseData.Slab = s.slabHeaderPtr;
                baseData.DestTimesPtr = s.timesPtr;
                baseData.OutputPtr = (byte*)outputPtr;
                baseData.AdapterKind = adapterKind;
                baseData.FastMode = fastMode;
                baseData.NonUnitSpeed = s.nonUnitSpeedCount != 0 ? (byte)1 : (byte)0;
                baseData.HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0;
                baseData.FastAscii = s.nonFastAsciiCount == 0 ? (byte)1 : (byte)0;
                baseData.SkipOutput = skipOutput;

                if (skipOutput == 0 && hasBoundCallbacks && JobsUtility.JobWorkerCount > 0)
                {
                    ExecuteParallelPipelined(s, ref baseData, outputPtr, count);
                    return;
                }

                int chunkSize = skipOutput != 0 ? 4096 : 2048;
                int chunkCount = (count + chunkSize - 1) / chunkSize;
                var chunkJob = new BurstKernelChunkJob
                {
                    BaseData = baseData,
                    PackedFlagsPtr = parallelFlagsPtr,
                    SliceOffset = 0,
                    TotalCount = count,
                    ChunkSize = chunkSize
                };
                chunkJob.Schedule(chunkCount, 1).Complete();

                uint flags = (uint)(*parallelFlagsPtr);

                if (skipOutput != 0)
                {
                    if (flags != 0)
                    {
                        if ((flags & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                        if ((flags & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                        {
                            InvokeCallbacksNoOutput(s, count);
                        }
                    }
                }
                else
                {
                    DispatchManagedCallbacks(s, outputPtr, count, flags, hasBoundCallbacks);
                }
                return;
            }

            fixed (AnimationCurveData* curvesPtr = s.curvesArray)
            {
                var job = new MotionUpdateJob<TValue, TOptions, TAdapter>
                {
                    TimesPtr = s.timesPtr,
                    LoopStartsPtr = s.loopStartsPtr,
                    DurationsPtr = s.durationsPtr,
                    InvDurationsPtr = s.invDurationsPtr,
                    ColdCorePtr = s.coldCorePtr,
                    StatusPtr = s.statusPtr,
                    StartValuesPtr = s.GetStartValuesPtr(),
                    EndValuesPtr = s.GetEndValuesPtr(),
                    OptionsPtr = s.GetOptionsPtr(),
                    CurvesPtr = curvesPtr,
                    PackedFlagsPtr = parallelFlagsPtr,
                    DeltaTime = deltaTime,
                    UnscaledDeltaTime = unscaledDeltaTime,
                    RealDeltaTime = realDeltaTime,
                    SkipOutput = skipOutput,
                    FastMode = fastMode,
                    HasColdManaged = s.hasColdManaged ? (byte)1 : (byte)0,
                    Output = parallelOutput,
                    CompletedIndexList = parallelCompletedList.AsParallelWriter()
                };

                int batchSize = skipOutput != 0 ? 4096 : (count >= 16384 ? 1024 : 256);
                job.Schedule(count, batchSize).Complete();

                uint flags = (uint)(*parallelFlagsPtr);
                if ((flags & BurstMotionKernels.FlagHasCompleted) != 0)
                {
                    s.MarkPendingRemovals();
                }

                if (skipOutput != 0)
                {
                    if ((flags & BurstMotionKernels.FlagHasCallbacks) != 0 && s.hasColdManaged)
                    {
                        InvokeCallbacksNoOutput(s, count);
                    }
                }
                else if (parallelCompletedList.Length < count)
                {
                    var outputPtr = (TValue*)parallelOutput.GetUnsafePtr();
                    DispatchManagedCallbacks(s, outputPtr, count, flags, hasBoundCallbacks);
                }
            }

            var compLen = parallelCompletedList.Length;
            if (compLen > 0)
            {
                s.RemoveAll(parallelCompletedList.GetUnsafePtr(), compLen);
            }
        }

        void ExecuteParallelPipelined(
            MotionStorage<TValue, TOptions, TAdapter> s,
            ref BurstKernelData baseData,
            TValue* outputPtr,
            int totalCount)
        {
            const int SubChunk = 1024;
            int rawSliceSize = (totalCount + MaxPipelineSlices - 1) / MaxPipelineSlices;
            int sliceSize = ((rawSliceSize + SubChunk - 1) / SubChunk) * SubChunk;
            if (sliceSize < SubChunk) sliceSize = SubChunk;

            var handles = pipelineHandles;
            int slices = 0;
            for (int start = 0; start < totalCount; start += sliceSize)
            {
                int end = start + sliceSize;
                if (end > totalCount || slices == MaxPipelineSlices - 1) end = totalCount;
                int subChunks = (end - start + SubChunk - 1) / SubChunk;
                var sliceJob = new BurstKernelChunkJob
                {
                    BaseData = baseData,
                    PackedFlagsPtr = parallelFlagsPtr,
                    SliceOffset = start,
                    TotalCount = end,
                    ChunkSize = SubChunk
                };
                handles[slices++] = sliceJob.Schedule(subChunks, 1);
                if (end == totalCount) break;
            }

            JobHandle.ScheduleBatchedJobs();
            pipelineNextSlice = 0;
            pipelineSliceCount = slices;
            s.activePipelineRunner = this;

            try
            {
                int sliceStart = 0;
                for (int p = 0; p < slices; p++)
                {
                    int sliceEnd = sliceStart + sliceSize;
                    if (sliceEnd > totalCount || p == slices - 1) sliceEnd = totalCount;

                    if (pipelineNextSlice <= p)
                    {
                        while (pipelineNextSlice <= p)
                        {
                            handles[pipelineNextSlice].Complete();
                            pipelineNextSlice++;
                        }
                        if (pipelineNextSlice >= slices)
                        {
                            pipelineSliceCount = 0;
                            s.activePipelineRunner = null;
                        }
                    }

                    uint curFlags = (uint)(*parallelFlagsPtr);
                    if ((curFlags & BurstMotionKernels.FlagHasSpecial) != 0)
                    {
                        CompleteActivePipeline();
                        uint allFlags = (uint)(*parallelFlagsPtr);
                        if ((allFlags & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                        InvokeCallbacks(s, outputPtr, sliceStart, totalCount);
                        return;
                    }

                    bool keepGoing;
                    if (s.nonSingleStateCount == 0)
                    {
                        keepGoing = InvokeSingleStatePlayingRange(s, outputPtr, sliceStart, sliceEnd, totalCount);
                    }
                    else if (s.zeroStateCount == s.updateActionCount)
                    {
                        keepGoing = InvokeZeroStatePlayingRange(s, outputPtr, sliceStart, sliceEnd, totalCount);
                    }
                    else
                    {
                        keepGoing = InvokeMixedStatePlayingRange(s, outputPtr, sliceStart, sliceEnd, totalCount);
                    }

                    if (!keepGoing)
                    {
                        uint allFlags = (uint)(*parallelFlagsPtr);
                        if ((allFlags & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
                        return;
                    }

                    sliceStart = sliceEnd;
                }

                uint finalFlags = (uint)(*parallelFlagsPtr);
                if ((finalFlags & BurstMotionKernels.FlagHasCompleted) != 0) s.MarkPendingRemovals();
            }
            finally
            {
                if (s.activePipelineRunner != null)
                {
                    CompleteActivePipeline();
                }
            }
        }

        static bool InvokeSingleStatePlayingRange(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int startIdx, int endIdx, int totalCount)
        {
            int pageBase = 0;
            int k = 0;
            var sPages = s.statePages;
            var aPages = s.actionPages;
            int expectedVersion = s.stateVersion;

            try
            {
                if (s.transformBindCount == s.updateActionCount)
                {
                    byte vk = s.valueKind;
                    byte* btPtr = s.bindTargetsPtr;
                    bool allBound = s.transformBindCount == totalCount;

                    for (int cur = startIdx; cur < endIdx;)
                    {
                        int p = cur >> MotionStorageBase.PageShift;
                        pageBase = p << MotionStorageBase.PageShift;
                        k = cur & MotionStorageBase.PageMask;
                        int kLimit = endIdx - pageBase;
                        if (kLimit > MotionStorageBase.PageSize) kLimit = MotionStorageBase.PageSize;

                        var sPage = sPages[p].Page;
                        var btBase = btPtr + pageBase;

                        if (vk == 1)
                        {
                            var v3Base = (Vector3*)outputPtr + pageBase;
                            if (allBound)
                            {
                                for (; k < kLimit; k++)
                                {
                                    byte bt = btBase[k];
                                    var tr = UnsafeUtility.As<object, Transform>(ref sPage[k].State);
                                    if (bt == TransformBindTarget.Position) tr.position = v3Base[k];
                                    else if (bt == TransformBindTarget.LocalPosition) tr.localPosition = v3Base[k];
                                    else tr.localScale = v3Base[k];

                                    if (s.stateVersion != expectedVersion)
                                    {
                                        s.EnsurePipelineCompleted();
                                        InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                        return false;
                                    }
                                }
                            }
                            else if (sPage != null)
                            {
                                for (; k < kLimit; k++)
                                {
                                    byte bt = btBase[k];
                                    if (bt != 0)
                                    {
                                        var tr = UnsafeUtility.As<object, Transform>(ref sPage[k].State);
                                        if (bt == TransformBindTarget.Position) tr.position = v3Base[k];
                                        else if (bt == TransformBindTarget.LocalPosition) tr.localPosition = v3Base[k];
                                        else tr.localScale = v3Base[k];

                                        if (s.stateVersion != expectedVersion)
                                        {
                                            s.EnsurePipelineCompleted();
                                            InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                            return false;
                                        }
                                    }
                                }
                            }
                        }
                        else
                        {
                            var qBase = (Quaternion*)outputPtr + pageBase;
                            if (sPage != null)
                            {
                                for (; k < kLimit; k++)
                                {
                                    byte bt = btBase[k];
                                    if (bt != 0)
                                    {
                                        var tr = UnsafeUtility.As<object, Transform>(ref sPage[k].State);
                                        if (bt == TransformBindTarget.Rotation) tr.rotation = qBase[k];
                                        else tr.localRotation = qBase[k];

                                        if (s.stateVersion != expectedVersion)
                                        {
                                            s.EnsurePipelineCompleted();
                                            InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                            return false;
                                        }
                                    }
                                }
                            }
                        }

                        cur = pageBase + kLimit;
                    }
                    return true;
                }

                if (s.transformBindCount == 0)
                {
                    bool allBound = s.updateActionCount == totalCount;
                    for (int cur = startIdx; cur < endIdx;)
                    {
                        int p = cur >> MotionStorageBase.PageShift;
                        pageBase = p << MotionStorageBase.PageShift;
                        k = cur & MotionStorageBase.PageMask;
                        int kLimit = endIdx - pageBase;
                        if (kLimit > MotionStorageBase.PageSize) kLimit = MotionStorageBase.PageSize;

                        var aPage = p < aPages.Length ? aPages[p].Page : null;
                        if (aPage != null)
                        {
                            var sPage = sPages[p].Page;
                            var outBase = outputPtr + pageBase;
                            if (allBound)
                            {
                                for (; k < kLimit; k++)
                                {
                                    var action = aPage[k].Action;
                                    UnsafeUtility.As<object, Action<TValue, object>>(ref action)(outBase[k], sPage[k].State);
                                    if (s.stateVersion != expectedVersion)
                                    {
                                        s.EnsurePipelineCompleted();
                                        InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                        return false;
                                    }
                                }
                            }
                            else
                            {
                                for (; k < kLimit; k++)
                                {
                                    var action = aPage[k].Action;
                                    if (action != null)
                                    {
                                        UnsafeUtility.As<object, Action<TValue, object>>(ref action)(outBase[k], sPage[k].State);
                                        if (s.stateVersion != expectedVersion)
                                        {
                                            s.EnsurePipelineCompleted();
                                            InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                            return false;
                                        }
                                    }
                                }
                            }
                        }

                        cur = pageBase + kLimit;
                    }
                    return true;
                }

                // Mixed Transform bindings and 1-state delegates in the same storage
                byte* bindTargets = s.bindTargetsPtr;
                for (int cur = startIdx; cur < endIdx;)
                {
                    int p = cur >> MotionStorageBase.PageShift;
                    pageBase = p << MotionStorageBase.PageShift;
                    k = cur & MotionStorageBase.PageMask;
                    int kLimit = endIdx - pageBase;
                    if (kLimit > MotionStorageBase.PageSize) kLimit = MotionStorageBase.PageSize;

                    var sPage = sPages[p].Page;
                    var aPage = aPages != null && p < aPages.Length ? aPages[p].Page : null;
                    var outBase = outputPtr + pageBase;
                    var btBase = bindTargets + pageBase;

                    if (sPage != null)
                    {
                        for (; k < kLimit; k++)
                        {
                            byte bt = btBase[k];
                            if (bt != 0)
                            {
                                MotionCallbackInvoke.InvokeTransform(sPage[k].State, bt, in outBase[k]);
                                if (s.stateVersion != expectedVersion)
                                {
                                    s.EnsurePipelineCompleted();
                                    InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                    return false;
                                }
                            }
                            else if (aPage != null)
                            {
                                var action = aPage[k].Action;
                                if (action != null)
                                {
                                    UnsafeUtility.As<object, Action<TValue, object>>(ref action)(outBase[k], sPage[k].State);
                                    if (s.stateVersion != expectedVersion)
                                    {
                                        s.EnsurePipelineCompleted();
                                        InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                        return false;
                                    }
                                }
                            }
                        }
                    }

                    cur = pageBase + kLimit;
                }
                return true;
            }
            catch (Exception ex)
            {
                s.EnsurePipelineCompleted();
                int nextIdx = HandlePlayingException(ex, s, pageBase + k);
                if (nextIdx < totalCount)
                {
                    InvokeCallbacks(s, outputPtr, nextIdx, totalCount);
                }
                return false;
            }
        }

        static bool InvokeZeroStatePlayingRange(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int startIdx, int endIdx, int totalCount)
        {
            int pageBase = 0;
            int k = 0;
            var aPages = s.actionPages;
            int expectedVersion = s.stateVersion;
            bool allBound = s.updateActionCount == totalCount;

            try
            {
                for (int cur = startIdx; cur < endIdx;)
                {
                    int p = cur >> MotionStorageBase.PageShift;
                    pageBase = p << MotionStorageBase.PageShift;
                    k = cur & MotionStorageBase.PageMask;
                    int kLimit = endIdx - pageBase;
                    if (kLimit > MotionStorageBase.PageSize) kLimit = MotionStorageBase.PageSize;

                    var aPage = aPages != null && p < aPages.Length ? aPages[p].Page : null;
                    if (aPage != null)
                    {
                        var outBase = outputPtr + pageBase;
                        if (allBound)
                        {
                            for (; k < kLimit; k++)
                            {
                                var action = aPage[k].Action;
                                UnsafeUtility.As<object, Action<TValue>>(ref action)(outBase[k]);
                                if (s.stateVersion != expectedVersion)
                                {
                                    s.EnsurePipelineCompleted();
                                    InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                    return false;
                                }
                            }
                        }
                        else
                        {
                            for (; k < kLimit; k++)
                            {
                                var action = aPage[k].Action;
                                if (action != null)
                                {
                                    UnsafeUtility.As<object, Action<TValue>>(ref action)(outBase[k]);
                                    if (s.stateVersion != expectedVersion)
                                    {
                                        s.EnsurePipelineCompleted();
                                        InvokeCallbacks(s, outputPtr, pageBase + k + 1, totalCount);
                                        return false;
                                    }
                                }
                            }
                        }
                    }

                    cur = pageBase + kLimit;
                }
                return true;
            }
            catch (Exception ex)
            {
                s.EnsurePipelineCompleted();
                int nextIdx = HandlePlayingException(ex, s, pageBase + k);
                if (nextIdx < totalCount)
                {
                    InvokeCallbacks(s, outputPtr, nextIdx, totalCount);
                }
                return false;
            }
        }

        static bool InvokeMixedStatePlayingRange(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int startIdx, int endIdx, int totalCount)
        {
            int idx = startIdx;
            var managedDataArray = s.managedDataArray;
            byte* btPtr = s.bindTargetsPtr;
            int expectedVersion = s.stateVersion;

            try
            {
                for (; idx < endIdx; idx++)
                {
                    byte bt = btPtr != null ? btPtr[idx] : (byte)0;
                    var action = bt == 0 ? s.GetAction(idx) : null;
                    if (bt != 0 || action != null)
                    {
                        MotionCallbackInvoke.InvokeGeneral(action, s.GetState(idx), bt, in outputPtr[idx], managedDataArray, idx);
                        if (s.stateVersion != expectedVersion)
                        {
                            s.EnsurePipelineCompleted();
                            InvokeCallbacks(s, outputPtr, idx + 1, totalCount);
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                s.EnsurePipelineCompleted();
                int nextIdx = HandlePlayingException(ex, s, idx);
                if (nextIdx < totalCount)
                {
                    InvokeCallbacks(s, outputPtr, nextIdx, totalCount);
                }
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int HandlePlayingException(Exception ex, MotionStorage<TValue, TOptions, TAdapter> s, int failedIdx)
        {
            int nextIdx = failedIdx;
            HandleUpdateException(ex, s, ref nextIdx);
            return nextIdx;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InvokeCallbacksNoOutput(MotionStorage<TValue, TOptions, TAdapter> s, int count)
        {
            var managedDataArray = s.managedDataArray;
            if (managedDataArray == null) return;

            for (int i = 0; i < count; i++)
            {
                var c = s.coldCorePtr + i;
                if (c->IsInSequence) continue;

                var status = (MotionStatus)s.statusPtr[i];
                if (status is MotionStatus.Playing or MotionStatus.Completed or MotionStatus.Delayed)
                {
                    ref var managedData = ref managedDataArray[i];
                    if (c->CompletedLoops > c->PrevCompletedLoops)
                    {
                        managedData.InvokeOnLoopComplete(c->CompletedLoops);
                    }

                    c = s.coldCorePtr + i;
                    if (status == MotionStatus.Completed && (MotionStatus)s.statusPtr[i] != c->PrevStatus)
                    {
                        managedData.InvokeOnComplete();
                    }
                }
            }
        }

        static void InvokeCallbacks(MotionStorage<TValue, TOptions, TAdapter> s, TValue* outputPtr, int startIndex, int count)
        {
            int lastIndex = startIndex;
            while (lastIndex < count)
            {
                try
                {
                    InvokeCallbacksLoop(s, outputPtr, lastIndex, ref lastIndex, count);
                    break;
                }
                catch (Exception ex)
                {
                    HandleUpdateException(ex, s, ref lastIndex);
                }
            }
        }

        static void InvokeCallbacksLoop(
            MotionStorage<TValue, TOptions, TAdapter> s,
            TValue* outputPtr,
            int startIndex,
            ref int lastIndex,
            int count)
        {
            for (int i = startIndex; i < count; i++)
            {
                var c = s.coldCorePtr + i;
                if (c->IsInSequence) continue;

                var status = (MotionStatus)s.statusPtr[i];
                if (status == MotionStatus.Playing)
                {
                    byte bt = s.bindTargetsPtr != null ? s.bindTargetsPtr[i] : (byte)0;
                    var action = bt == 0 ? s.GetAction(i) : null;
                    if (bt != 0 || action != null)
                    {
                        lastIndex = i;
                        MotionCallbackInvoke.InvokeGeneral(action, s.GetState(i), bt, in outputPtr[i], s.managedDataArray, i);
                    }

                    if (s.hasColdManaged && s.managedDataArray != null)
                    {
                        c = s.coldCorePtr + i;
                        if (c->CompletedLoops > c->PrevCompletedLoops)
                        {
                            var loopAction = s.managedDataArray[i].OnLoopCompleteAction;
                            if (loopAction != null)
                            {
                                ManagedMotionData.InvokeLoopActionSafe(loopAction, c->CompletedLoops);
                            }
                        }
                    }
                }
                else if (status == MotionStatus.Completed || status == MotionStatus.Delayed)
                {
                    InvokeDelayedOrCompleted(s, in outputPtr[i], status, ref lastIndex, i);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InvokeDelayedOrCompleted(
            MotionStorage<TValue, TOptions, TAdapter> s,
            in TValue value,
            MotionStatus status,
            ref int lastIndex,
            int index)
        {
            bool hasCold = s.hasColdManaged && s.managedDataArray != null;

            if (status == MotionStatus.Completed || !hasCold || !s.managedDataArray[index].SkipValuesDuringDelay)
            {
                byte bt = s.bindTargetsPtr != null ? s.bindTargetsPtr[index] : (byte)0;
                var action = bt == 0 ? s.GetAction(index) : null;
                if (bt != 0 || action != null)
                {
                    lastIndex = index;
                    MotionCallbackInvoke.InvokeGeneral(action, s.GetState(index), bt, in value, s.managedDataArray, index);
                }
            }

            if (s.hasColdManaged && s.managedDataArray != null)
            {
                var c = s.coldCorePtr + index;
                ref var managedData = ref s.managedDataArray[index];
                if (c->CompletedLoops > c->PrevCompletedLoops)
                {
                    managedData.InvokeOnLoopComplete(c->CompletedLoops);
                }

                c = s.coldCorePtr + index;
                if (status == MotionStatus.Completed && (MotionStatus)s.statusPtr[index] != c->PrevStatus)
                {
                    managedData.InvokeOnComplete();
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void HandleUpdateException(
            Exception ex,
            MotionStorage<TValue, TOptions, TAdapter> s,
            ref int lastIndex)
        {
            int i = lastIndex;
            var status = (MotionStatus)s.statusPtr[i];

            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            if (s.hasColdManaged && s.managedDataArray != null)
            {
                var c = s.coldCorePtr + i;
                ref var managedData = ref s.managedDataArray[i];
                if (managedData.CancelOnError)
                {
                    c->Status = MotionStatus.Canceled;
                    s.statusPtr[i] = (byte)MotionStatus.Canceled;
                    s.MarkPendingRemovals();
                    MotionManager.MarkBatchDirty();
                    managedData.OnCancelAction?.Invoke();
                }
                else
                {
                    if (c->CompletedLoops > c->PrevCompletedLoops)
                    {
                        managedData.InvokeOnLoopComplete(c->CompletedLoops);
                    }

                    c = s.coldCorePtr + i;
                    if (status == MotionStatus.Completed && (MotionStatus)s.statusPtr[i] != c->PrevStatus)
                    {
                        managedData.InvokeOnComplete();
                    }
                }
            }

            lastIndex = i + 1;
        }

        public override void Reset(double time, double unscaledTime, double realtime)
        {
            CompleteActivePipeline();
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            storage.Reset();
        }

        public void Dispose()
        {
            CompleteActivePipeline();
            if (persistentOutputPtr != null)
            {
                UnsafeUtility.Free(persistentOutputPtr, Allocator.Persistent);
                persistentOutputPtr = null;
                persistentOutputCap = 0;
            }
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
            if (parallelFlagsPtr != null)
            {
                UnsafeUtility.Free(parallelFlagsPtr, Allocator.Persistent);
                parallelFlagsPtr = null;
            }
        }
    }
}
