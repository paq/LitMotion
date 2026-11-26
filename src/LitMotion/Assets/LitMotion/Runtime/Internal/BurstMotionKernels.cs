using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Adapters;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct BurstKernelData
    {
        public double DeltaTime;
        public double UnscaledDeltaTime;
        public double RealDeltaTime;
        [NativeDisableUnsafePtrRestriction] public MotionSlabHeader* Slab;
        [NativeDisableUnsafePtrRestriction] public double* DestTimesPtr;
        [NativeDisableUnsafePtrRestriction] public byte* OutputPtr;
        [NativeDisableUnsafePtrRestriction] public void* CurvesPtr;
        [NativeDisableUnsafePtrRestriction] public int* CompletedPtr;
        public int StartIndex;
        public int EndIndex;
        public int CompletedCount;
        public uint Flags;
        public short AdapterKind;
        public byte FastMode;
        public byte NonUnitSpeed;
        public byte HasColdManaged;
        public byte FastAscii;
        public byte SkipOutput;
        public byte Speculative;
        public byte SpeculativeClean;
    }

    [BurstCompile(CompileSynchronously = true)]
    internal unsafe struct BurstKernelChunkJob : Unity.Jobs.IJobParallelFor
    {
        public BurstKernelData BaseData;
        [NativeDisableUnsafePtrRestriction] public int* PackedFlagsPtr;
        public int SliceOffset;
        public int TotalCount;
        public int ChunkSize;

        public void Execute(int chunkIndex)
        {
            int start = SliceOffset + chunkIndex * ChunkSize;
            int end = start + ChunkSize;
            if (end > TotalCount) end = TotalCount;

            var localData = BaseData;
            localData.StartIndex = start;
            localData.EndIndex = end;
            localData.Flags = 0u;

            BurstMotionKernels.ExecuteInline(ref localData);

            if (Hint.Unlikely(localData.Flags != 0u) && PackedFlagsPtr != null)
            {
                BurstMotionKernels.AtomicOr(PackedFlagsPtr, (int)localData.Flags);
            }
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class BurstMotionKernels
    {
        public const uint FlagHasCallbacks = 1u;
        public const uint FlagHasSkipped = 2u;
        public const uint FlagHasCompleted = 4u;
        const uint Playing4 = 0x03030303u;
        const ulong Playing8 = 0x0303030303030303UL;
        public const uint FlagHasSpecial = FlagHasCallbacks | FlagHasSkipped;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void AtomicOr(int* target, int bits)
        {
            int cur = *target;
            while ((cur & bits) != bits)
            {
                int prev = System.Threading.Interlocked.CompareExchange(ref *target, cur | bits, cur);
                if (prev == cur) break;
                cur = prev;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint LoopFastLimit(int loops)
        {
            uint u = (uint)loops;
            return u < (uint)ushort.MaxValue ? u : (uint)ushort.MaxValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool CanRunSteady(in BurstKernelData d)
        {
            return d.NonUnitSpeed == 0 && d.DeltaTime >= 0.0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float4 EvaluateEase4(float4 t, Ease ease)
        {
            switch (ease)
            {
                case Ease.Linear:
                    return t;
                case Ease.OutQuad:
                {
                    float4 u = 1f - t;
                    return 1f - u * u;
                }
                case Ease.InQuad:
                    return t * t;
                case Ease.InOutQuad:
                {
                    float4 u = -2f * t + 2f;
                    return math.select(1f - u * u * 0.5f, 2f * t * t, t < 0.5f);
                }
                case Ease.OutCubic:
                {
                    float4 u = 1f - t;
                    return 1f - u * u * u;
                }
                case Ease.InCubic:
                    return t * t * t;
                case Ease.InOutCubic:
                {
                    float4 u = -2f * t + 2f;
                    return math.select(1f - u * u * u * 0.5f, 4f * t * t * t, t < 0.5f);
                }
                case Ease.OutQuart:
                {
                    float4 u = 1f - t;
                    float4 u2 = u * u;
                    return 1f - u2 * u2;
                }
                case Ease.InQuart:
                {
                    float4 t2 = t * t;
                    return t2 * t2;
                }
                case Ease.OutQuint:
                {
                    float4 u = 1f - t;
                    float4 u2 = u * u;
                    return 1f - u2 * u2 * u;
                }
                case Ease.InQuint:
                {
                    float4 t2 = t * t;
                    return t2 * t2 * t;
                }
                default:
                    return new float4(
                        EaseUtility.Evaluate(t.x, ease),
                        EaseUtility.Evaluate(t.y, ease),
                        EaseUtility.Evaluate(t.z, ease),
                        EaseUtility.Evaluate(t.w, ease));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float4 EvaluateVibrationFactor4(int4 freq, float4 dampingRatio, float4 t)
        {
            float4 f = (float4)freq;
            float4 ang = (f * t - 0.5f) * math.PI;
            float4 damp = (-1f / (2f * math.PI)) * dampingRatio * f * t;
            float4 factor = math.exp(damp) * math.cos(ang);
            return math.select(factor, float4.zero, (t == 0f) | (t == 1f));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepSteady4(
            byte* statusPtr,
            double* srcTimes,
            double* dstTimes,
            double* loopStarts,
            float* durations,
            float* invDurations,
            int i,
            double4 dt4,
            out float4 tf,
            out double4 curTimes)
        {
            if (Hint.Likely(*(uint*)(statusPtr + i) == Playing4))
            {
                curTimes = *(double4*)(srcTimes + i) + dt4;
                double4 rem = curTimes - *(double4*)(loopStarts + i);
                double4 dDur = new double4(*(float4*)(durations + i));
                if (Hint.Likely(math.all(rem < dDur)))
                {
                    *(double4*)(dstTimes + i) = curTimes;
                    tf = math.min((float4)rem * *(float4*)(invDurations + i), 1f);
                    return true;
                }
            }
            else
            {
                curTimes = default;
            }
            tf = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepSteadyEased4(
            ref BurstKernelData d,
            int i,
            double4 dt4,
            out float4 p4,
            out double4 curTimes)
        {
            if (Hint.Likely(TryStepSteady4(d.Slab->StatusPtr, d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, i, dt4, out var tf, out curTimes)))
            {
                if (d.FastMode == 2)
                {
                    uint e4 = *(uint*)(d.Slab->EasesPtr + i);
                    uint e0 = e4 & 0xFFu;
                    if (Hint.Likely(e4 == e0 * 0x01010101u))
                    {
                        p4 = EvaluateEase4(tf, (Ease)e0);
                        return true;
                    }
                    p4 = new float4(
                        EaseUtility.Evaluate(tf.x, (Ease)e0),
                        EaseUtility.Evaluate(tf.y, (Ease)((e4 >> 8) & 0xFFu)),
                        EaseUtility.Evaluate(tf.z, (Ease)((e4 >> 16) & 0xFFu)),
                        EaseUtility.Evaluate(tf.w, (Ease)(e4 >> 24)));
                    return true;
                }

                var c0 = d.Slab->ColdCorePtr + i;
                var c1 = c0 + 1;
                var c2 = c0 + 2;
                var c3 = c0 + 3;
                if (Hint.Likely(
                    c0->LoopType != LoopType.Incremental &&
                    c1->LoopType != LoopType.Incremental &&
                    c2->LoopType != LoopType.Incremental &&
                    c3->LoopType != LoopType.Incremental))
                {
                    p4 = new float4(
                        EvalSteadySingleCore(c0, tf.x),
                        EvalSteadySingleCore(c1, tf.y),
                        EvalSteadySingleCore(c2, tf.z),
                        EvalSteadySingleCore(c3, tf.w));
                    return true;
                }
            }

            p4 = default;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float EvalSteadySingleCore(MotionColdCore* c, float tf)
        {
            var ease = (Ease)c->EaseByte;
            var loopType = c->LoopType;
            if (loopType == LoopType.Restart)
            {
                return ease == Ease.Linear ? tf : EaseUtility.Evaluate(tf, ease);
            }
            bool isOdd = (c->CompletedLoops & 1) != 0;
            float sampleT = (loopType == LoopType.Yoyo && isOdd) ? (1f - tf) : tf;
            float eased = ease == Ease.Linear ? sampleT : EaseUtility.Evaluate(sampleT, ease);
            return (loopType == LoopType.Flip && isOdd) ? (1f - eased) : eased;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepSteadyScalar(
            ref BurstKernelData d,
            int i,
            double dt,
            out float progress,
            out double curTime)
        {
            if (Hint.Likely(d.Slab->StatusPtr[i] == (byte)MotionStatus.Playing))
            {
                curTime = d.Slab->TimesPtr[i] + dt;
                double rem = curTime - d.Slab->LoopStartsPtr[i];
                double dDur = d.Slab->DurationsPtr[i];
                if (Hint.Likely(rem < dDur))
                {
                    float tf = math.min((float)rem * d.Slab->InvDurationsPtr[i], 1f);
                    if (d.FastMode == 2)
                    {
                        d.DestTimesPtr[i] = curTime;
                        var ease = (Ease)d.Slab->EasesPtr[i];
                        progress = ease == Ease.Linear ? tf : EaseUtility.Evaluate(tf, ease);
                        return true;
                    }
                    var c = d.Slab->ColdCorePtr + i;
                    if (Hint.Likely(c->LoopType != LoopType.Incremental))
                    {
                        d.DestTimesPtr[i] = curTime;
                        progress = EvalSteadySingleCore(c, tf);
                        return true;
                    }
                }
            }
            else
            {
                curTime = 0.0;
            }
            progress = 0f;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void StepFastStatusOnlySync(
            double* srcTimes,
            double* dstTimes,
            double* loopStarts,
            float* durations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double deltaTime,
            byte hasColdManaged,
            ref uint flags)
        {
            var c = cores + i;
            double currentTime = srcTimes[i] + deltaTime * c->PlaybackSpeed;
            dstTimes[i] = currentTime;

            ushort prevLoops = c->CompletedLoops;
            MotionStatus oldStatus = c->Status;
            c->PrevCompletedLoops = prevLoops;
            c->PrevStatus = oldStatus;

            double dDur = durations[i];
            double rem = currentTime - loopStarts[i];
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(c->Loops)))
            {
                c->Status = MotionStatus.Playing;
                statusPtr[i] = (byte)MotionStatus.Playing;
                return;
            }

            StepFastStatusOnlyBoundary(loopStarts, durations, cores, statusPtr, i, currentTime, hasColdManaged, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StepFastStatusOnlyBoundary(
            double* loopStarts,
            float* durations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double currentTime,
            byte hasColdManaged,
            ref uint flags)
        {
            var c = cores + i;
            ushort prevLoops = c->PrevCompletedLoops;
            double delay = c->Delay;
            double timeSinceStart = currentTime - delay;
            int loops = c->Loops;
            double dDur = durations[i];

            if (timeSinceStart < 0.0)
            {
                c->CompletedLoops = 0;
                loopStarts[i] = delay;
                if (loops == 0)
                {
                    c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                    flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                }
                else
                {
                    c->Status = MotionStatus.Delayed; statusPtr[i] = (byte)MotionStatus.Delayed;
                    flags |= FlagHasCallbacks;
                }
                return;
            }

            if (timeSinceStart < dDur)
            {
                c->CompletedLoops = 0;
                loopStarts[i] = delay;
                if (loops == 0)
                {
                    c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                    flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                }
                else
                {
                    c->Status = MotionStatus.Playing; statusPtr[i] = (byte)MotionStatus.Playing;
                }
                return;
            }

            double invDurD = 1.0 / dDur;
            double approxRatio = math.min(timeSinceStart * invDurD, (double)int.MaxValue);
            int completedLoops = (int)math.floor(approxRatio);
            double rem = timeSinceStart - (double)completedLoops * dDur;
            if (Hint.Unlikely(rem >= dDur))
            {
                if (completedLoops < int.MaxValue) completedLoops++;
            }
            else if (Hint.Unlikely(rem < 0.0))
            {
                completedLoops--;
            }

            int clampedLoops = (loops >= 0 && completedLoops > loops) ? loops : completedLoops;
            ushort storedLoops = clampedLoops > ushort.MaxValue ? ushort.MaxValue : (ushort)clampedLoops;
            c->CompletedLoops = storedLoops;
            loopStarts[i] = delay + (double)storedLoops * dDur;

            if (loops >= 0 && clampedLoops >= loops)
            {
                c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                return;
            }

            c->Status = MotionStatus.Playing; statusPtr[i] = (byte)MotionStatus.Playing;
            if (hasColdManaged != 0 && storedLoops > prevLoops)
            {
                flags |= FlagHasCallbacks;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastRestartTSync(
            double* srcTimes,
            double* dstTimes,
            double* loopStarts,
            float* durations,
            float* invDurations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double deltaTime,
            byte hasColdManaged,
            ref uint flags,
            out double currentTime)
        {
            var c = cores + i;
            currentTime = srcTimes[i] + deltaTime * c->PlaybackSpeed;
            dstTimes[i] = currentTime;

            ushort prevLoops = c->CompletedLoops;
            MotionStatus oldStatus = c->Status;
            c->PrevCompletedLoops = prevLoops;
            c->PrevStatus = oldStatus;

            double dDur = durations[i];
            double rem = currentTime - loopStarts[i];
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(c->Loops)))
            {
                c->Status = MotionStatus.Playing;
                statusPtr[i] = (byte)MotionStatus.Playing;
                return math.min((float)rem * invDurations[i], 1f);
            }

            return StepFastRestartBoundary(loopStarts, durations, cores, statusPtr, i, currentTime, hasColdManaged, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float StepFastRestartBoundary(
            double* loopStarts,
            float* durations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double currentTime,
            byte hasColdManaged,
            ref uint flags)
        {
            var c = cores + i;
            ushort prevLoops = c->PrevCompletedLoops;
            double delay = c->Delay;
            double timeSinceStart = currentTime - delay;
            int loops = c->Loops;
            double dDur = durations[i];

            if (timeSinceStart < 0.0)
            {
                c->CompletedLoops = 0;
                loopStarts[i] = delay;
                if (loops == 0)
                {
                    c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                    flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                    return 1f;
                }
                c->Status = MotionStatus.Delayed; statusPtr[i] = (byte)MotionStatus.Delayed;
                flags |= FlagHasCallbacks;
                return 0f;
            }

            if (timeSinceStart < dDur)
            {
                c->CompletedLoops = 0;
                loopStarts[i] = delay;
                if (loops == 0)
                {
                    c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                    flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                    return 1f;
                }
                c->Status = MotionStatus.Playing; statusPtr[i] = (byte)MotionStatus.Playing;
                return math.min((float)(timeSinceStart / dDur), 1f);
            }

            double invDurD = 1.0 / dDur;
            double approxRatio = math.min(timeSinceStart * invDurD, (double)int.MaxValue);
            int completedLoops = (int)math.floor(approxRatio);
            double rem = timeSinceStart - (double)completedLoops * dDur;
            if (Hint.Unlikely(rem >= dDur))
            {
                if (completedLoops < int.MaxValue) completedLoops++;
                rem -= dDur;
            }
            else if (Hint.Unlikely(rem < 0.0))
            {
                completedLoops--;
                rem += dDur;
            }

            int clampedLoops = (loops >= 0 && completedLoops > loops) ? loops : completedLoops;
            ushort storedLoops = clampedLoops > ushort.MaxValue ? ushort.MaxValue : (ushort)clampedLoops;
            c->CompletedLoops = storedLoops;
            loopStarts[i] = delay + (double)storedLoops * dDur;

            if (loops >= 0 && clampedLoops >= loops)
            {
                c->Status = MotionStatus.Completed; statusPtr[i] = (byte)MotionStatus.Completed;
                flags |= c->IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                return 1f;
            }

            c->Status = MotionStatus.Playing; statusPtr[i] = (byte)MotionStatus.Playing;
            if (hasColdManaged != 0 && storedLoops > prevLoops)
            {
                flags |= FlagHasCallbacks;
            }
            return math.clamp((float)(rem * invDurD), 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastRestartEasedSync(
            double* srcTimes,
            double* dstTimes,
            double* loopStarts,
            float* durations,
            float* invDurations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double deltaTime,
            byte hasColdManaged,
            ref uint flags,
            out double currentTime)
        {
            float t = StepFastRestartTSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, deltaTime, hasColdManaged, ref flags, out currentTime);
            var ease = (Ease)cores[i].EaseByte;
            return ease == Ease.Linear ? t : EaseUtility.Evaluate(t, ease);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastAnyCoreSync(
            double* srcTimes,
            double* dstTimes,
            double* loopStarts,
            float* durations,
            float* invDurations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double deltaTime,
            byte hasColdManaged,
            ref uint flags,
            out double currentTime)
        {
            var c = cores + i;
            currentTime = srcTimes[i] + deltaTime * c->PlaybackSpeed;
            dstTimes[i] = currentTime;

            ushort prevLoops = c->CompletedLoops;
            MotionStatus oldStatus = c->Status;
            c->PrevCompletedLoops = prevLoops;
            c->PrevStatus = oldStatus;

            double dDur = durations[i];
            double rem = currentTime - loopStarts[i];
            var loopType = c->LoopType;
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(c->Loops) && loopType != LoopType.Incremental))
            {
                c->Status = MotionStatus.Playing;
                statusPtr[i] = (byte)MotionStatus.Playing;
                float tf = math.min((float)rem * invDurations[i], 1f);
                return EvalSteadySingleCore(c, tf);
            }

            return StepFastAnyBoundary(dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, currentTime, hasColdManaged, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float StepFastAnyBoundary(
            double* dstTimes,
            double* loopStarts,
            float* durations,
            float* invDurations,
            MotionColdCore* cores,
            byte* statusPtr,
            int i,
            double currentTime,
            byte hasColdManaged,
            ref uint flags)
        {
            var c = cores + i;
            c->Update(currentTime, ref dstTimes[i], ref loopStarts[i], durations[i], invDurations[i], null, i, out var progress);
            var newStatus = c->Status;
            statusPtr[i] = (byte)newStatus;
            if (newStatus != MotionStatus.Playing || (hasColdManaged != 0 && c->CompletedLoops > c->PrevCompletedLoops))
            {
                flags |= (newStatus == MotionStatus.Completed && !c->IsPreserved)
                    ? (FlagHasCallbacks | FlagHasCompleted)
                    : FlagHasCallbacks;
            }
            return progress;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepCoreFull(
            ref BurstKernelData d,
            int i,
            ref int compCount,
            ref uint flags,
            out float progress,
            out double currentTime)
        {
            var c = d.Slab->ColdCorePtr + i;
            byte* statusPtr = d.Slab->StatusPtr;
            var status = (MotionStatus)statusPtr[i];

            if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                Hint.Unlikely(c->IsPreserved && status is MotionStatus.Completed))
            {
                if (Hint.Unlikely(c->IsInSequence))
                {
                    flags |= FlagHasSkipped;
                    progress = 0f;
                    currentTime = 0.0;
                    return false;
                }

                var tk = c->TimeKind;
                var dt = Hint.Likely(tk == MotionTimeKind.Time) ? d.DeltaTime
                    : (tk == MotionTimeKind.UnscaledTime ? d.UnscaledDeltaTime
                    : (tk == MotionTimeKind.Realtime ? d.RealDeltaTime : 0.0));

                currentTime = d.Slab->TimesPtr[i] + dt * c->PlaybackSpeed;
                c->Update(currentTime, ref d.DestTimesPtr[i], ref d.Slab->LoopStartsPtr[i], d.Slab->DurationsPtr[i], d.Slab->InvDurationsPtr[i], d.CurvesPtr, i, out progress);

                var newStatus = c->Status;
                statusPtr[i] = (byte)newStatus;
                if (Hint.Unlikely(newStatus != MotionStatus.Playing || (d.HasColdManaged != 0 && c->CompletedLoops > c->PrevCompletedLoops)))
                {
                    flags |= (newStatus == MotionStatus.Completed && !c->IsPreserved)
                        ? (FlagHasCallbacks | FlagHasCompleted)
                        : FlagHasCallbacks;
                }

                return true;
            }

            flags |= FlagHasSkipped;
            if ((!c->IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
            {
                d.CompletedPtr[compCount++] = i;
                c->Status = MotionStatus.Disposed; statusPtr[i] = (byte)MotionStatus.Disposed;
            }

            progress = 0f;
            currentTime = 0.0;
            return false;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void Execute([NoAlias] BurstKernelData* d)
        {
            ExecuteInline(ref *d);
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void EvaluateBatch([NoAlias] BurstKernelData* items, int count)
        {
            for (int b = 0; b < count; b++)
            {
                ref var d = ref items[b];
                if (d.AdapterKind > 0)
                {
                    ExecuteInline(ref d);
                }
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateCoreGeneric(
            [NoAlias] BurstKernelData* d,
            [NoAlias] float* progressesPtr,
            [NoAlias] double* outTimesPtr,
            [NoAlias] byte* activeMaskPtr)
        {
            int start = d->StartIndex;
            int end = d->EndIndex;
            int compCount = 0;
            uint localFlags = 0u;

            for (int i = start; i < end; i++)
            {
                if (TryStepCoreFull(ref *d, i, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    progressesPtr[i] = progress;
                    outTimesPtr[i] = currentTime;
                    activeMaskPtr[i] = 1;
                }
                else
                {
                    activeMaskPtr[i] = 0;
                }
            }

            d->CompletedCount = compCount;
            d->Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ExecuteInline(ref BurstKernelData d)
        {
            if (d.Speculative != 0)
            {
                if (d.FastMode == 0 || !CanRunSteady(in d))
                {
                    d.SpeculativeClean = 0;
                    return;
                }
                d.SpeculativeClean = 1;
            }

            if (d.SkipOutput != 0)
            {
                ExecNoOutput(ref d);
                return;
            }

            switch (d.AdapterKind)
            {
                case 1: ExecFloat(ref d); break;
                case 2: ExecDouble(ref d); break;
                case 3: ExecInt(ref d); break;
                case 4: ExecLong(ref d); break;
                case 5: ExecFloat2(ref d); break;
                case 6: ExecFloat3(ref d); break;
                case 7: ExecFloat4(ref d); break;
                case 8: ExecQuaternion(ref d); break;
                case 9: ExecPunchFloat(ref d); break;
                case 10: ExecPunchVec2(ref d); break;
                case 11: ExecPunchVec3(ref d); break;
                case 12: ExecShakeFloat(ref d); break;
                case 13: ExecShakeVec2(ref d); break;
                case 14: ExecShakeVec3(ref d); break;
                case 15: ExecString32(ref d); break;
                case 16: ExecString64(ref d); break;
                case 17: ExecString128(ref d); break;
                case 18: ExecString512(ref d); break;
                case 19: ExecString4096(ref d); break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecNoOutput(ref BurstKernelData d)
        {
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte hasCold = d.HasColdManaged;

            double* srcTimes = d.Slab->TimesPtr;
            double* dstTimes = d.DestTimesPtr;
            double* loopStarts = d.Slab->LoopStartsPtr;
            float* durations = d.Slab->DurationsPtr;
            var cores = d.Slab->ColdCorePtr;
            byte* statusPtr = d.Slab->StatusPtr;

            if (d.FastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    int limit8 = end - 7;
                    for (; i < limit8; i += 8)
                    {
                        double4 t0 = *(double4*)(srcTimes + i) + dt4;
                        double4 t1 = *(double4*)(srcTimes + i + 4) + dt4;
                        double4 r0 = t0 - *(double4*)(loopStarts + i);
                        double4 r1 = t1 - *(double4*)(loopStarts + i + 4);
                        double4 dur0 = new double4(*(float4*)(durations + i));
                        double4 dur1 = new double4(*(float4*)(durations + i + 4));

                        if (Hint.Likely(*(ulong*)(statusPtr + i) == Playing8 && math.all((r0 < dur0) & (r1 < dur1))))
                        {
                            *(double4*)(dstTimes + i) = t0;
                            *(double4*)(dstTimes + i + 4) = t1;
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 8; k++)
                            {
                                StepFastStatusOnlySync(srcTimes, dstTimes, loopStarts, durations, cores, statusPtr, i + k, dt, hasCold, ref localFlags);
                            }
                        }
                    }

                    if (i + 4 <= end)
                    {
                        double4 t0 = *(double4*)(srcTimes + i) + dt4;
                        double4 r0 = t0 - *(double4*)(loopStarts + i);
                        double4 dur0 = new double4(*(float4*)(durations + i));
                        if (Hint.Likely(*(uint*)(statusPtr + i) == Playing4 && math.all(r0 < dur0)))
                        {
                            *(double4*)(dstTimes + i) = t0;
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                StepFastStatusOnlySync(srcTimes, dstTimes, loopStarts, durations, cores, statusPtr, i + k, dt, hasCold, ref localFlags);
                            }
                        }
                        i += 4;
                    }

                    for (; i < end; i++)
                    {
                        double t = srcTimes[i] + dt;
                        if (Hint.Likely(statusPtr[i] == (byte)MotionStatus.Playing && t - loopStarts[i] < (double)durations[i]))
                        {
                            dstTimes[i] = t;
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            StepFastStatusOnlySync(srcTimes, dstTimes, loopStarts, durations, cores, statusPtr, i, dt, hasCold, ref localFlags);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    StepFastStatusOnlySync(srcTimes, dstTimes, loopStarts, durations, cores, statusPtr, i, dt, hasCold, ref localFlags);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            double udt = d.UnscaledDeltaTime;
            double rdt = d.RealDeltaTime;
            int* completedPtr = d.CompletedPtr;
            int compCount = 0;

            for (; i < end; i++)
            {
                var c = cores + i;
                var status = c->Status;

                if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                    Hint.Unlikely(c->IsPreserved && status is MotionStatus.Completed))
                {
                    if (Hint.Unlikely(c->IsInSequence))
                    {
                        localFlags |= FlagHasSkipped;
                        continue;
                    }

                    var tk = c->TimeKind;
                    var stepDt = Hint.Likely(tk == MotionTimeKind.Time) ? dt
                        : (tk == MotionTimeKind.UnscaledTime ? udt
                        : (tk == MotionTimeKind.Realtime ? rdt : 0.0));

                    var currentTime = srcTimes[i] + stepDt * c->PlaybackSpeed;
                    c->UpdateStatusOnly(currentTime, ref dstTimes[i], ref loopStarts[i], durations[i]);

                    var newStatus = c->Status;
                    statusPtr[i] = (byte)newStatus;
                    if (Hint.Unlikely(newStatus != MotionStatus.Playing || (hasCold != 0 && c->CompletedLoops > c->PrevCompletedLoops)))
                    {
                        localFlags |= (newStatus == MotionStatus.Completed && !c->IsPreserved)
                            ? (FlagHasCallbacks | FlagHasCompleted)
                            : FlagHasCallbacks;
                    }
                }
                else
                {
                    localFlags |= FlagHasSkipped;
                    if ((!c->IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
                    {
                        completedPtr[compCount++] = i;
                        c->Status = MotionStatus.Disposed; statusPtr[i] = (byte)MotionStatus.Disposed;
                    }
                }
            }

            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecFloat(ref BurstKernelData d)
        {
            var startVals = (float*)d.Slab->StartValuesPtr;
            var endVals = (float*)d.Slab->EndValuesPtr;
            var dst = (float*)d.OutputPtr;
            double* srcTimes = d.Slab->TimesPtr;
            double* dstTimes = d.DestTimesPtr;
            double* loopStarts = d.Slab->LoopStartsPtr;
            float* durations = d.Slab->DurationsPtr;
            float* invDurations = d.Slab->InvDurationsPtr;
            var cores = d.Slab->ColdCorePtr;
            byte* statusPtr = d.Slab->StatusPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    if (fastMode == 2)
                    {
                        byte* easesPtr = d.Slab->EasesPtr;
                        const ulong OutQuad8 = (ulong)Ease.OutQuad * 0x0101010101010101UL;
                        int limit8 = end - 7;
                        for (; i < limit8; i += 8)
                        {
                            ulong e8 = *(ulong*)(easesPtr + i);
                            if (e8 == 0UL)
                            {
                                double4 t0 = *(double4*)(srcTimes + i) + dt4;
                                double4 t1 = *(double4*)(srcTimes + i + 4) + dt4;
                                double4 r0 = t0 - *(double4*)(loopStarts + i);
                                double4 r1 = t1 - *(double4*)(loopStarts + i + 4);
                                double4 dur0 = new double4(*(float4*)(durations + i));
                                double4 dur1 = new double4(*(float4*)(durations + i + 4));

                                if (Hint.Likely(*(ulong*)(statusPtr + i) == Playing8 && math.all((r0 < dur0) & (r1 < dur1))))
                                {
                                    *(double4*)(dstTimes + i) = t0;
                                    *(double4*)(dstTimes + i + 4) = t1;
                                    float4 p0 = math.min((float4)r0 * *(float4*)(invDurations + i), 1f);
                                    float4 p1 = math.min((float4)r1 * *(float4*)(invDurations + i + 4), 1f);
                                    *(float4*)(dst + i) = math.lerp(*(float4*)(startVals + i), *(float4*)(endVals + i), p0);
                                    *(float4*)(dst + i + 4) = math.lerp(*(float4*)(startVals + i + 4), *(float4*)(endVals + i + 4), p1);
                                }
                                else
                                {
                                    if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                                    for (int k = 0; k < 8; k++)
                                    {
                                        int idx = i + k;
                                        float p = StepFastRestartTSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, idx, dt, hasCold, ref localFlags, out _);
                                        dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                                    }
                                }
                            }
                            else if (e8 == OutQuad8)
                            {
                                double4 t0 = *(double4*)(srcTimes + i) + dt4;
                                double4 t1 = *(double4*)(srcTimes + i + 4) + dt4;
                                double4 r0 = t0 - *(double4*)(loopStarts + i);
                                double4 r1 = t1 - *(double4*)(loopStarts + i + 4);
                                double4 dur0 = new double4(*(float4*)(durations + i));
                                double4 dur1 = new double4(*(float4*)(durations + i + 4));

                                if (Hint.Likely(*(ulong*)(statusPtr + i) == Playing8 && math.all((r0 < dur0) & (r1 < dur1))))
                                {
                                    *(double4*)(dstTimes + i) = t0;
                                    *(double4*)(dstTimes + i + 4) = t1;
                                    float4 tf0 = math.min((float4)r0 * *(float4*)(invDurations + i), 1f);
                                    float4 tf1 = math.min((float4)r1 * *(float4*)(invDurations + i + 4), 1f);
                                    float4 u0 = 1f - tf0;
                                    float4 u1 = 1f - tf1;
                                    float4 p0 = 1f - u0 * u0;
                                    float4 p1 = 1f - u1 * u1;
                                    *(float4*)(dst + i) = math.lerp(*(float4*)(startVals + i), *(float4*)(endVals + i), p0);
                                    *(float4*)(dst + i + 4) = math.lerp(*(float4*)(startVals + i + 4), *(float4*)(endVals + i + 4), p1);
                                }
                                else
                                {
                                    if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                                    for (int k = 0; k < 8; k++)
                                    {
                                        int idx = i + k;
                                        float t = StepFastRestartTSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, idx, dt, hasCold, ref localFlags, out _);
                                        float u = 1f - t;
                                        dst[idx] = math.lerp(startVals[idx], endVals[idx], 1f - u * u);
                                    }
                                }
                            }
                            else
                            {
                                break;
                            }
                        }
                    }

                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            *(float4*)(dst + i) = math.lerp(*(float4*)(startVals + i), *(float4*)(endVals + i), p4);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(srcTimes, dstTimes, loopStarts, durations, invDurations, cores, statusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = math.lerp(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = math.lerp(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecDouble(ref BurstKernelData d)
        {
            var startVals = (double*)d.Slab->StartValuesPtr;
            var endVals = (double*)d.Slab->EndValuesPtr;
            var dst = (double*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            *(double4*)(dst + i) = math.lerp(*(double4*)(startVals + i), *(double4*)(endVals + i), new double4(p4));
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = math.lerp(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = math.lerp(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecInt(ref BurstKernelData d)
        {
            var startVals = (int*)d.Slab->StartValuesPtr;
            var endVals = (int*)d.Slab->EndValuesPtr;
            var opts = (IntegerOptions*)d.Slab->OptionsPtr;
            var dst = (int*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            dst[i] = default(IntMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p4.x, Time = ct4.x });
                            dst[i + 1] = default(IntMotionAdapter).Evaluate(ref startVals[i + 1], ref endVals[i + 1], ref opts[i + 1], new MotionEvaluationContext { Progress = p4.y, Time = ct4.y });
                            dst[i + 2] = default(IntMotionAdapter).Evaluate(ref startVals[i + 2], ref endVals[i + 2], ref opts[i + 2], new MotionEvaluationContext { Progress = p4.z, Time = ct4.z });
                            dst[i + 3] = default(IntMotionAdapter).Evaluate(ref startVals[i + 3], ref endVals[i + 3], ref opts[i + 3], new MotionEvaluationContext { Progress = p4.w, Time = ct4.w });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dst[idx] = default(IntMotionAdapter).Evaluate(ref startVals[idx], ref endVals[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dst[i] = default(IntMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dst[i] = default(IntMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dst[i] = default(IntMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dst[i] = default(IntMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecLong(ref BurstKernelData d)
        {
            var startVals = (long*)d.Slab->StartValuesPtr;
            var endVals = (long*)d.Slab->EndValuesPtr;
            var opts = (IntegerOptions*)d.Slab->OptionsPtr;
            var dst = (long*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            dst[i] = default(LongMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p4.x, Time = ct4.x });
                            dst[i + 1] = default(LongMotionAdapter).Evaluate(ref startVals[i + 1], ref endVals[i + 1], ref opts[i + 1], new MotionEvaluationContext { Progress = p4.y, Time = ct4.y });
                            dst[i + 2] = default(LongMotionAdapter).Evaluate(ref startVals[i + 2], ref endVals[i + 2], ref opts[i + 2], new MotionEvaluationContext { Progress = p4.z, Time = ct4.z });
                            dst[i + 3] = default(LongMotionAdapter).Evaluate(ref startVals[i + 3], ref endVals[i + 3], ref opts[i + 3], new MotionEvaluationContext { Progress = p4.w, Time = ct4.w });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dst[idx] = default(LongMotionAdapter).Evaluate(ref startVals[idx], ref endVals[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dst[i] = default(LongMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dst[i] = default(LongMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dst[i] = default(LongMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dst[i] = default(LongMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecFloat2(ref BurstKernelData d)
        {
            var startVals = (float2*)d.Slab->StartValuesPtr;
            var endVals = (float2*)d.Slab->EndValuesPtr;
            var dst = (float2*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            *(float4*)(dst + i) = math.lerp(*(float4*)(startVals + i), *(float4*)(endVals + i), p4.xxyy);
                            *(float4*)(dst + i + 2) = math.lerp(*(float4*)(startVals + i + 2), *(float4*)(endVals + i + 2), p4.zzww);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = math.lerp(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = math.lerp(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecFloat3(ref BurstKernelData d)
        {
            var startVals = (float3*)d.Slab->StartValuesPtr;
            var endVals = (float3*)d.Slab->EndValuesPtr;
            var dst = (float3*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p4.x);
                            dst[i + 1] = math.lerp(startVals[i + 1], endVals[i + 1], p4.y);
                            dst[i + 2] = math.lerp(startVals[i + 2], endVals[i + 2], p4.z);
                            dst[i + 3] = math.lerp(startVals[i + 3], endVals[i + 3], p4.w);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = math.lerp(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = math.lerp(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecFloat4(ref BurstKernelData d)
        {
            var startVals = (float4*)d.Slab->StartValuesPtr;
            var endVals = (float4*)d.Slab->EndValuesPtr;
            var dst = (float4*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p4.x);
                            dst[i + 1] = math.lerp(startVals[i + 1], endVals[i + 1], p4.y);
                            dst[i + 2] = math.lerp(startVals[i + 2], endVals[i + 2], p4.z);
                            dst[i + 3] = math.lerp(startVals[i + 3], endVals[i + 3], p4.w);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = math.lerp(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = math.lerp(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = math.lerp(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = math.lerp(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float4 NlerpQuat(float4 a, float4 b, float progress)
        {
            if (math.dot(a, b) < 0f) b = -b;
            float4 r = a + progress * (b - a);
            float lenSq = math.dot(r, r);
            return lenSq > 1.17549435E-38f ? r * math.rsqrt(lenSq) : new float4(0f, 0f, 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecQuaternion(ref BurstKernelData d)
        {
            var startVals = (float4*)d.Slab->StartValuesPtr;
            var endVals = (float4*)d.Slab->EndValuesPtr;
            var dst = (float4*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            dst[i] = NlerpQuat(startVals[i], endVals[i], p4.x);
                            dst[i + 1] = NlerpQuat(startVals[i + 1], endVals[i + 1], p4.y);
                            dst[i + 2] = NlerpQuat(startVals[i + 2], endVals[i + 2], p4.z);
                            dst[i + 3] = NlerpQuat(startVals[i + 3], endVals[i + 3], p4.w);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out _);
                                dst[idx] = NlerpQuat(startVals[idx], endVals[idx], p);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out _)))
                        {
                            dst[i] = NlerpQuat(startVals[i], endVals[i], p);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                            dst[i] = NlerpQuat(startVals[i], endVals[i], p);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out _);
                    dst[i] = NlerpQuat(startVals[i], endVals[i], p);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out _))
                {
                    dst[i] = NlerpQuat(startVals[i], endVals[i], progress);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void LoadPunchOptions4(PunchOptions* opts, int i, out int4 freq4, out float4 damp4)
        {
            int4 p01 = *(int4*)(opts + i);
            int4 p23 = *(int4*)(opts + i + 2);
            freq4 = new int4(p01.xz, p23.xz);
            damp4 = math.asfloat(new int4(p01.yw, p23.yw));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecPunchFloat(ref BurstKernelData d)
        {
            var startVals = (float*)d.Slab->StartValuesPtr;
            var endVals = (float*)d.Slab->EndValuesPtr;
            var opts = (PunchOptions*)d.Slab->OptionsPtr;
            var dst = (float*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                *(float4*)(dst + i) = *(float4*)(startVals + i);
                            }
                            else
                            {
                                LoadPunchOptions4(opts, i, out var freq4, out var damp4);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                *(float4*)(dst + i) = *(float4*)(startVals + i) + *(float4*)(endVals + i) * factor4;
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dst[idx] = default(FloatPunchMotionAdapter).Evaluate(ref startVals[idx], ref endVals[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecPunchVec2(ref BurstKernelData d)
        {
            var startVals = (Vector2*)d.Slab->StartValuesPtr;
            var endVals = (Vector2*)d.Slab->EndValuesPtr;
            var opts = (PunchOptions*)d.Slab->OptionsPtr;
            var dst = (Vector2*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                *(float4*)(dst + i) = *(float4*)(startVals + i);
                                *(float4*)(dst + i + 2) = *(float4*)(startVals + i + 2);
                            }
                            else
                            {
                                LoadPunchOptions4(opts, i, out var freq4, out var damp4);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                *(float4*)(dst + i) = *(float4*)(startVals + i) + *(float4*)(endVals + i) * factor4.xxyy;
                                *(float4*)(dst + i + 2) = *(float4*)(startVals + i + 2) + *(float4*)(endVals + i + 2) * factor4.zzww;
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dst[idx] = default(Vector2PunchMotionAdapter).Evaluate(ref startVals[idx], ref endVals[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecPunchVec3(ref BurstKernelData d)
        {
            var startVals = (float3*)d.Slab->StartValuesPtr;
            var endVals = (float3*)d.Slab->EndValuesPtr;
            var opts = (PunchOptions*)d.Slab->OptionsPtr;
            var dst = (float3*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out _)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                dst[i] = startVals[i];
                                dst[i + 1] = startVals[i + 1];
                                dst[i + 2] = startVals[i + 2];
                                dst[i + 3] = startVals[i + 3];
                            }
                            else
                            {
                                LoadPunchOptions4(opts, i, out var freq4, out var damp4);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                dst[i] = startVals[i] + endVals[i] * factor4.x;
                                dst[i + 1] = startVals[i + 1] + endVals[i + 1] * factor4.y;
                                dst[i + 2] = startVals[i + 2] + endVals[i + 2] * factor4.z;
                                dst[i + 3] = startVals[i + 3] + endVals[i + 3] * factor4.w;
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            var sv = (Vector3*)startVals;
                            var ev = (Vector3*)endVals;
                            var dv = (Vector3*)dst;
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dv[idx] = default(Vector3PunchMotionAdapter).Evaluate(ref sv[idx], ref ev[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    var sv2 = (Vector3*)startVals;
                    var ev2 = (Vector3*)endVals;
                    var dv2 = (Vector3*)dst;
                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dv2[i] = default(Vector3PunchMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dv2[i] = default(Vector3PunchMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                var sv3 = (Vector3*)startVals;
                var ev3 = (Vector3*)endVals;
                var dv3 = (Vector3*)dst;
                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dv3[i] = default(Vector3PunchMotionAdapter).Evaluate(ref sv3[i], ref ev3[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            var svFull = (Vector3*)startVals;
            var evFull = (Vector3*)endVals;
            var dvFull = (Vector3*)dst;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dvFull[i] = default(Vector3PunchMotionAdapter).Evaluate(ref svFull[i], ref evFull[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float EvalShakeNoise1(in ShakeOptions o, float p, double ct)
        {
            return o.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat(o.RandomSeed, ct, -1f, 1f)
                : ShakeNoise.PerlinNoise(o.RandomSeed, 0, p * o.Frequency);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float2 EvalShakeNoise2(in ShakeOptions o, float p, double ct)
        {
            return o.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat2(o.RandomSeed, ct, new float2(-1f), new float2(1f))
                : ShakeNoise.PerlinNoise2(o.RandomSeed, p * o.Frequency);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float3 EvalShakeNoise3(in ShakeOptions o, float p, double ct)
        {
            return o.ShakeMode == ShakeMode.Random
                ? RandomHelper.NextFloat3(o.RandomSeed, ct, new float3(-1f), new float3(1f))
                : ShakeNoise.PerlinNoise3(o.RandomSeed, p * o.Frequency);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecShakeFloat(ref BurstKernelData d)
        {
            var startVals = (float*)d.Slab->StartValuesPtr;
            var endVals = (float*)d.Slab->EndValuesPtr;
            var opts = (ShakeOptions*)d.Slab->OptionsPtr;
            var dst = (float*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                *(float4*)(dst + i) = *(float4*)(startVals + i);
                            }
                            else
                            {
                                var o0 = opts + i; var o1 = o0 + 1; var o2 = o0 + 2; var o3 = o0 + 3;
                                int4 freq4 = new int4(o0->Frequency, o1->Frequency, o2->Frequency, o3->Frequency);
                                float4 damp4 = new float4(o0->DampingRatio, o1->DampingRatio, o2->DampingRatio, o3->DampingRatio);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                float4 mult4 = new float4(
                                    (p4.x is 0f or 1f) ? 0f : EvalShakeNoise1(in *o0, p4.x, ct4.x),
                                    (p4.y is 0f or 1f) ? 0f : EvalShakeNoise1(in *o1, p4.y, ct4.y),
                                    (p4.z is 0f or 1f) ? 0f : EvalShakeNoise1(in *o2, p4.z, ct4.z),
                                    (p4.w is 0f or 1f) ? 0f : EvalShakeNoise1(in *o3, p4.w, ct4.w));
                                *(float4*)(dst + i) = *(float4*)(startVals + i) + *(float4*)(endVals + i) * (factor4 * mult4);
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dst[idx] = default(FloatShakeMotionAdapter).Evaluate(ref startVals[idx], ref endVals[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref startVals[i], ref endVals[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecShakeVec2(ref BurstKernelData d)
        {
            var startVals = (float2*)d.Slab->StartValuesPtr;
            var endVals = (float2*)d.Slab->EndValuesPtr;
            var opts = (ShakeOptions*)d.Slab->OptionsPtr;
            var dst = (float2*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                *(float4*)(dst + i) = *(float4*)(startVals + i);
                                *(float4*)(dst + i + 2) = *(float4*)(startVals + i + 2);
                            }
                            else
                            {
                                var o0 = opts + i; var o1 = o0 + 1; var o2 = o0 + 2; var o3 = o0 + 3;
                                int4 freq4 = new int4(o0->Frequency, o1->Frequency, o2->Frequency, o3->Frequency);
                                float4 damp4 = new float4(o0->DampingRatio, o1->DampingRatio, o2->DampingRatio, o3->DampingRatio);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                float2 m0 = (p4.x is 0f or 1f) ? float2.zero : EvalShakeNoise2(in *o0, p4.x, ct4.x) * factor4.x;
                                float2 m1 = (p4.y is 0f or 1f) ? float2.zero : EvalShakeNoise2(in *o1, p4.y, ct4.y) * factor4.y;
                                float2 m2 = (p4.z is 0f or 1f) ? float2.zero : EvalShakeNoise2(in *o2, p4.z, ct4.z) * factor4.z;
                                float2 m3 = (p4.w is 0f or 1f) ? float2.zero : EvalShakeNoise2(in *o3, p4.w, ct4.w) * factor4.w;
                                *(float4*)(dst + i) = *(float4*)(startVals + i) + *(float4*)(endVals + i) * new float4(m0, m1);
                                *(float4*)(dst + i + 2) = *(float4*)(startVals + i + 2) + *(float4*)(endVals + i + 2) * new float4(m2, m3);
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            var sv = (Vector2*)startVals;
                            var ev = (Vector2*)endVals;
                            var dv = (Vector2*)dst;
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dv[idx] = default(Vector2ShakeMotionAdapter).Evaluate(ref sv[idx], ref ev[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    var sv2 = (Vector2*)startVals;
                    var ev2 = (Vector2*)endVals;
                    var dv2 = (Vector2*)dst;
                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dv2[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dv2[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                var sv3 = (Vector2*)startVals;
                var ev3 = (Vector2*)endVals;
                var dv3 = (Vector2*)dst;
                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dv3[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref sv3[i], ref ev3[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            var svFull = (Vector2*)startVals;
            var evFull = (Vector2*)endVals;
            var dvFull = (Vector2*)dst;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dvFull[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref svFull[i], ref evFull[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecShakeVec3(ref BurstKernelData d)
        {
            var startVals = (float3*)d.Slab->StartValuesPtr;
            var endVals = (float3*)d.Slab->EndValuesPtr;
            var opts = (ShakeOptions*)d.Slab->OptionsPtr;
            var dst = (float3*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            if (math.all((p4 == 0f) | (p4 == 1f)))
                            {
                                dst[i] = startVals[i];
                                dst[i + 1] = startVals[i + 1];
                                dst[i + 2] = startVals[i + 2];
                                dst[i + 3] = startVals[i + 3];
                            }
                            else
                            {
                                var o0 = opts + i; var o1 = o0 + 1; var o2 = o0 + 2; var o3 = o0 + 3;
                                int4 freq4 = new int4(o0->Frequency, o1->Frequency, o2->Frequency, o3->Frequency);
                                float4 damp4 = new float4(o0->DampingRatio, o1->DampingRatio, o2->DampingRatio, o3->DampingRatio);
                                float4 factor4 = EvaluateVibrationFactor4(freq4, damp4, p4);
                                dst[i] = (p4.x is 0f or 1f) ? startVals[i] : startVals[i] + endVals[i] * (factor4.x * EvalShakeNoise3(in *o0, p4.x, ct4.x));
                                dst[i + 1] = (p4.y is 0f or 1f) ? startVals[i + 1] : startVals[i + 1] + endVals[i + 1] * (factor4.y * EvalShakeNoise3(in *o1, p4.y, ct4.y));
                                dst[i + 2] = (p4.z is 0f or 1f) ? startVals[i + 2] : startVals[i + 2] + endVals[i + 2] * (factor4.z * EvalShakeNoise3(in *o2, p4.z, ct4.z));
                                dst[i + 3] = (p4.w is 0f or 1f) ? startVals[i + 3] : startVals[i + 3] + endVals[i + 3] * (factor4.w * EvalShakeNoise3(in *o3, p4.w, ct4.w));
                            }
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            var sv = (Vector3*)startVals;
                            var ev = (Vector3*)endVals;
                            var dv = (Vector3*)dst;
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                dv[idx] = default(Vector3ShakeMotionAdapter).Evaluate(ref sv[idx], ref ev[idx], ref opts[idx], new MotionEvaluationContext { Progress = p, Time = ct });
                            }
                        }
                    }

                    var sv2 = (Vector3*)startVals;
                    var ev2 = (Vector3*)endVals;
                    var dv2 = (Vector3*)dst;
                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            dv2[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            dv2[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref sv2[i], ref ev2[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                var sv3 = (Vector3*)startVals;
                var ev3 = (Vector3*)endVals;
                var dv3 = (Vector3*)dst;
                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    dv3[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref sv3[i], ref ev3[i], ref opts[i], new MotionEvaluationContext { Progress = p, Time = ct });
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            var svFull = (Vector3*)startVals;
            var evFull = (Vector3*)endVals;
            var dvFull = (Vector3*)dst;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    dvFull[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref svFull[i], ref evFull[i], ref opts[i], new MotionEvaluationContext { Progress = progress, Time = ct });
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void EvalString32(ref FixedString32Bytes s, ref FixedString32Bytes e, ref StringOptions o, float p, double ct, byte fastAscii, ref FixedString32Bytes dst)
        {
            var rng = RandomHelper.Create(o.RandomSeed, ct);
            if (fastAscii != 0)
                FixedStringHelper.InterpolateFastAscii(ref s, ref e, p, o.ScrambleMode, ref rng, ref o.CustomScrambleChars, ref dst);
            else
                FixedStringHelper.InterpolateInPlace(ref s, ref e, p, o.ScrambleMode, o.RichTextEnabled, ref rng, ref o.CustomScrambleChars, ref dst);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void EvalString64(ref FixedString64Bytes s, ref FixedString64Bytes e, ref StringOptions o, float p, double ct, byte fastAscii, ref FixedString64Bytes dst)
        {
            var rng = RandomHelper.Create(o.RandomSeed, ct);
            if (fastAscii != 0)
                FixedStringHelper.InterpolateFastAscii(ref s, ref e, p, o.ScrambleMode, ref rng, ref o.CustomScrambleChars, ref dst);
            else
                FixedStringHelper.InterpolateInPlace(ref s, ref e, p, o.ScrambleMode, o.RichTextEnabled, ref rng, ref o.CustomScrambleChars, ref dst);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void EvalString128(ref FixedString128Bytes s, ref FixedString128Bytes e, ref StringOptions o, float p, double ct, byte fastAscii, ref FixedString128Bytes dst)
        {
            var rng = RandomHelper.Create(o.RandomSeed, ct);
            if (fastAscii != 0)
                FixedStringHelper.InterpolateFastAscii(ref s, ref e, p, o.ScrambleMode, ref rng, ref o.CustomScrambleChars, ref dst);
            else
                FixedStringHelper.InterpolateInPlace(ref s, ref e, p, o.ScrambleMode, o.RichTextEnabled, ref rng, ref o.CustomScrambleChars, ref dst);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void EvalString512(ref FixedString512Bytes s, ref FixedString512Bytes e, ref StringOptions o, float p, double ct, byte fastAscii, ref FixedString512Bytes dst)
        {
            var rng = RandomHelper.Create(o.RandomSeed, ct);
            if (fastAscii != 0)
                FixedStringHelper.InterpolateFastAscii(ref s, ref e, p, o.ScrambleMode, ref rng, ref o.CustomScrambleChars, ref dst);
            else
                FixedStringHelper.InterpolateInPlace(ref s, ref e, p, o.ScrambleMode, o.RichTextEnabled, ref rng, ref o.CustomScrambleChars, ref dst);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void EvalString4096(ref FixedString4096Bytes s, ref FixedString4096Bytes e, ref StringOptions o, float p, double ct, byte fastAscii, ref FixedString4096Bytes dst)
        {
            var rng = RandomHelper.Create(o.RandomSeed, ct);
            if (fastAscii != 0)
                FixedStringHelper.InterpolateFastAscii(ref s, ref e, p, o.ScrambleMode, ref rng, ref o.CustomScrambleChars, ref dst);
            else
                FixedStringHelper.InterpolateInPlace(ref s, ref e, p, o.ScrambleMode, o.RichTextEnabled, ref rng, ref o.CustomScrambleChars, ref dst);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecString32(ref BurstKernelData d)
        {
            var startVals = (FixedString32Bytes*)d.Slab->StartValuesPtr;
            var endVals = (FixedString32Bytes*)d.Slab->EndValuesPtr;
            var opts = (StringOptions*)d.Slab->OptionsPtr;
            var dst = (FixedString32Bytes*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;
            byte fastAscii = d.FastAscii;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            EvalString32(ref startVals[i], ref endVals[i], ref opts[i], p4.x, ct4.x, fastAscii, ref dst[i]);
                            EvalString32(ref startVals[i + 1], ref endVals[i + 1], ref opts[i + 1], p4.y, ct4.y, fastAscii, ref dst[i + 1]);
                            EvalString32(ref startVals[i + 2], ref endVals[i + 2], ref opts[i + 2], p4.z, ct4.z, fastAscii, ref dst[i + 2]);
                            EvalString32(ref startVals[i + 3], ref endVals[i + 3], ref opts[i + 3], p4.w, ct4.w, fastAscii, ref dst[i + 3]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                EvalString32(ref startVals[idx], ref endVals[idx], ref opts[idx], p, ct, fastAscii, ref dst[idx]);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            EvalString32(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            EvalString32(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    EvalString32(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    EvalString32(ref startVals[i], ref endVals[i], ref opts[i], progress, ct, fastAscii, ref dst[i]);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecString64(ref BurstKernelData d)
        {
            var startVals = (FixedString64Bytes*)d.Slab->StartValuesPtr;
            var endVals = (FixedString64Bytes*)d.Slab->EndValuesPtr;
            var opts = (StringOptions*)d.Slab->OptionsPtr;
            var dst = (FixedString64Bytes*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;
            byte fastAscii = d.FastAscii;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            EvalString64(ref startVals[i], ref endVals[i], ref opts[i], p4.x, ct4.x, fastAscii, ref dst[i]);
                            EvalString64(ref startVals[i + 1], ref endVals[i + 1], ref opts[i + 1], p4.y, ct4.y, fastAscii, ref dst[i + 1]);
                            EvalString64(ref startVals[i + 2], ref endVals[i + 2], ref opts[i + 2], p4.z, ct4.z, fastAscii, ref dst[i + 2]);
                            EvalString64(ref startVals[i + 3], ref endVals[i + 3], ref opts[i + 3], p4.w, ct4.w, fastAscii, ref dst[i + 3]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                EvalString64(ref startVals[idx], ref endVals[idx], ref opts[idx], p, ct, fastAscii, ref dst[idx]);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            EvalString64(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            EvalString64(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    EvalString64(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    EvalString64(ref startVals[i], ref endVals[i], ref opts[i], progress, ct, fastAscii, ref dst[i]);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecString128(ref BurstKernelData d)
        {
            var startVals = (FixedString128Bytes*)d.Slab->StartValuesPtr;
            var endVals = (FixedString128Bytes*)d.Slab->EndValuesPtr;
            var opts = (StringOptions*)d.Slab->OptionsPtr;
            var dst = (FixedString128Bytes*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;
            byte fastAscii = d.FastAscii;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    double4 dt4 = new double4(dt);
                    for (; i + 4 <= end; i += 4)
                    {
                        if (Hint.Likely(TryStepSteadyEased4(ref d, i, dt4, out var p4, out var ct4)))
                        {
                            EvalString128(ref startVals[i], ref endVals[i], ref opts[i], p4.x, ct4.x, fastAscii, ref dst[i]);
                            EvalString128(ref startVals[i + 1], ref endVals[i + 1], ref opts[i + 1], p4.y, ct4.y, fastAscii, ref dst[i + 1]);
                            EvalString128(ref startVals[i + 2], ref endVals[i + 2], ref opts[i + 2], p4.z, ct4.z, fastAscii, ref dst[i + 2]);
                            EvalString128(ref startVals[i + 3], ref endVals[i + 3], ref opts[i + 3], p4.w, ct4.w, fastAscii, ref dst[i + 3]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            for (int k = 0; k < 4; k++)
                            {
                                int idx = i + k;
                                float p = fastMode == 2
                                    ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out var ct)
                                    : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, idx, dt, hasCold, ref localFlags, out ct);
                                EvalString128(ref startVals[idx], ref endVals[idx], ref opts[idx], p, ct, fastAscii, ref dst[idx]);
                            }
                        }
                    }

                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            EvalString128(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            EvalString128(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    EvalString128(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    EvalString128(ref startVals[i], ref endVals[i], ref opts[i], progress, ct, fastAscii, ref dst[i]);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecString512(ref BurstKernelData d)
        {
            var startVals = (FixedString512Bytes*)d.Slab->StartValuesPtr;
            var endVals = (FixedString512Bytes*)d.Slab->EndValuesPtr;
            var opts = (StringOptions*)d.Slab->OptionsPtr;
            var dst = (FixedString512Bytes*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;
            byte fastAscii = d.FastAscii;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            EvalString512(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            EvalString512(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    EvalString512(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    EvalString512(ref startVals[i], ref endVals[i], ref opts[i], progress, ct, fastAscii, ref dst[i]);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ExecString4096(ref BurstKernelData d)
        {
            var startVals = (FixedString4096Bytes*)d.Slab->StartValuesPtr;
            var endVals = (FixedString4096Bytes*)d.Slab->EndValuesPtr;
            var opts = (StringOptions*)d.Slab->OptionsPtr;
            var dst = (FixedString4096Bytes*)d.OutputPtr;
            int i = d.StartIndex;
            int end = d.EndIndex;
            double dt = d.DeltaTime;
            uint localFlags = 0u;
            byte fastMode = d.FastMode;
            byte hasCold = d.HasColdManaged;
            byte fastAscii = d.FastAscii;

            if (fastMode != 0)
            {
                if (CanRunSteady(in d))
                {
                    for (; i < end; i++)
                    {
                        if (Hint.Likely(TryStepSteadyScalar(ref d, i, dt, out var p, out var ct)))
                        {
                            EvalString4096(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                        else
                        {
                            if (d.Speculative != 0) { d.SpeculativeClean = 0; return; }
                            p = fastMode == 2
                                ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct)
                                : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                            EvalString4096(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                        }
                    }

                    d.CompletedCount = 0;
                    d.Flags = localFlags;
                    return;
                }

                for (; i < end; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEasedSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out var ct)
                        : StepFastAnyCoreSync(d.Slab->TimesPtr, d.DestTimesPtr, d.Slab->LoopStartsPtr, d.Slab->DurationsPtr, d.Slab->InvDurationsPtr, d.Slab->ColdCorePtr, d.Slab->StatusPtr, i, dt, hasCold, ref localFlags, out ct);
                    EvalString4096(ref startVals[i], ref endVals[i], ref opts[i], p, ct, fastAscii, ref dst[i]);
                }
                d.CompletedCount = 0;
                d.Flags = localFlags;
                return;
            }

            int compCount = 0;
            for (; i < end; i++)
            {
                if (TryStepCoreFull(ref d, i, ref compCount, ref localFlags, out var progress, out var ct))
                {
                    EvalString4096(ref startVals[i], ref endVals[i], ref opts[i], progress, ct, fastAscii, ref dst[i]);
                }
            }
            d.CompletedCount = compCount;
            d.Flags = localFlags;
        }
    }
}
