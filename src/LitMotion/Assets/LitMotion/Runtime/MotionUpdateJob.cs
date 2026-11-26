using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace LitMotion
{
    /// <summary>
    /// A job that updates the status of the motion data and outputs the current value.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    /// <typeparam name="TAdapter">The type of adapter that support value animation</typeparam>
    [BurstCompile(CompileSynchronously = true)]
    public unsafe struct MotionUpdateJob<TValue, TOptions, TAdapter> : IJobParallelFor
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [NativeDisableUnsafePtrRestriction] internal double* TimesPtr;
        [NativeDisableUnsafePtrRestriction] internal double* LoopStartsPtr;
        [NativeDisableUnsafePtrRestriction] internal float* DurationsPtr;
        [NativeDisableUnsafePtrRestriction] internal float* InvDurationsPtr;
        [NativeDisableUnsafePtrRestriction] internal MotionColdCore* ColdCorePtr;
        [NativeDisableUnsafePtrRestriction] internal TValue* StartValuesPtr;
        [NativeDisableUnsafePtrRestriction] internal TValue* EndValuesPtr;
        [NativeDisableUnsafePtrRestriction] internal TOptions* OptionsPtr;
        [NativeDisableUnsafePtrRestriction] internal void* CurvesPtr;
        [NativeDisableUnsafePtrRestriction] internal int* PackedFlagsPtr;
        [ReadOnly] public double DeltaTime;
        [ReadOnly] public double UnscaledDeltaTime;
        [ReadOnly] public double RealDeltaTime;
        [ReadOnly] internal byte SkipOutput;
        [ReadOnly] internal byte FastMode;
        [ReadOnly] internal byte HasColdManaged;

        [WriteOnly] public NativeList<int>.ParallelWriter CompletedIndexList;
        [WriteOnly] public NativeArray<TValue> Output;

        public void Execute([AssumeRange(0, int.MaxValue)] int index)
        {
            if (FastMode != 0)
            {
                uint flags = 0u;
                if (SkipOutput != 0)
                {
                    BurstMotionKernels.StepFastStatusOnlySync(
                        TimesPtr, TimesPtr, LoopStartsPtr, DurationsPtr, ColdCorePtr,
                        index, DeltaTime, HasColdManaged, ref flags);
                }
                else
                {
                    float progress = FastMode == 2
                        ? BurstMotionKernels.StepFastRestartEasedSync(
                            TimesPtr, TimesPtr, LoopStartsPtr, DurationsPtr, InvDurationsPtr, ColdCorePtr,
                            index, DeltaTime, HasColdManaged, ref flags, out var currentTime)
                        : BurstMotionKernels.StepFastAnyCoreSync(
                            TimesPtr, TimesPtr, LoopStartsPtr, DurationsPtr, InvDurationsPtr, ColdCorePtr,
                            index, DeltaTime, HasColdManaged, ref flags, out currentTime);

                    TOptions defaultOpts = default;
                    ref var optRef = ref (OptionsPtr != null ? ref OptionsPtr[index] : ref defaultOpts);
                    Output[index] = default(TAdapter).Evaluate(
                        ref StartValuesPtr[index],
                        ref EndValuesPtr[index],
                        ref optRef,
                        new MotionEvaluationContext
                        {
                            Progress = progress,
                            Time = currentTime,
                        });
                }

                if (Hint.Unlikely(flags != 0u) && PackedFlagsPtr != null)
                {
                    BurstMotionKernels.AtomicOr(PackedFlagsPtr, (int)flags);
                }
                return;
            }

            var c = ColdCorePtr + index;
            var status = c->Status;

            if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                Hint.Unlikely(c->IsPreserved && status is MotionStatus.Completed))
            {
                if (Hint.Unlikely(c->IsInSequence))
                {
                    if (PackedFlagsPtr != null) BurstMotionKernels.AtomicOr(PackedFlagsPtr, (int)BurstMotionKernels.FlagHasSkipped);
                    return;
                }

                var tk = c->TimeKind;
                var deltaTime = Hint.Likely(tk == MotionTimeKind.Time) ? DeltaTime
                    : (tk == MotionTimeKind.UnscaledTime ? UnscaledDeltaTime
                    : (tk == MotionTimeKind.Realtime ? RealDeltaTime : 0.0));

                var time = TimesPtr[index] + deltaTime * c->PlaybackSpeed;
                if (SkipOutput != 0)
                {
                    c->UpdateStatusOnly(time, ref TimesPtr[index], ref LoopStartsPtr[index], DurationsPtr[index]);
                }
                else
                {
                    c->Update(time, ref TimesPtr[index], ref LoopStartsPtr[index], DurationsPtr[index], InvDurationsPtr[index], CurvesPtr, index, out var progress);
                    TOptions defaultOpts = default;
                    ref var optRef = ref (OptionsPtr != null ? ref OptionsPtr[index] : ref defaultOpts);
                    Output[index] = default(TAdapter).Evaluate(
                        ref StartValuesPtr[index],
                        ref EndValuesPtr[index],
                        ref optRef,
                        new MotionEvaluationContext
                        {
                            Progress = progress,
                            Time = time,
                        });
                }

                var newStatus = c->Status;
                if (Hint.Unlikely(newStatus != MotionStatus.Playing || (HasColdManaged != 0 && c->CompletedLoops > c->PrevCompletedLoops)))
                {
                    uint fl = (newStatus == MotionStatus.Completed && !c->IsPreserved)
                        ? (BurstMotionKernels.FlagHasCallbacks | BurstMotionKernels.FlagHasCompleted)
                        : BurstMotionKernels.FlagHasCallbacks;
                    if (PackedFlagsPtr != null) BurstMotionKernels.AtomicOr(PackedFlagsPtr, (int)fl);
                }
            }
            else
            {
                if (PackedFlagsPtr != null) BurstMotionKernels.AtomicOr(PackedFlagsPtr, (int)BurstMotionKernels.FlagHasSkipped);
                if ((!c->IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
                {
                    CompletedIndexList.AddNoResize(index);
                    c->Status = MotionStatus.Disposed;
                }
            }
        }
    }
}
