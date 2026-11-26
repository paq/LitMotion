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
        [NativeDisableUnsafePtrRestriction] internal MotionData* CorePtr;
        [NativeDisableUnsafePtrRestriction] internal MotionValuePair<TValue>* ValuesPtr;
        [NativeDisableUnsafePtrRestriction] internal TOptions* OptionsPtr;
        [NativeDisableUnsafePtrRestriction] internal void* CurvesPtr;
        [NativeDisableUnsafePtrRestriction] internal int* HasSpecialPtr;
        [ReadOnly] public double DeltaTime;
        [ReadOnly] public double UnscaledDeltaTime;
        [ReadOnly] public double RealDeltaTime;
        [ReadOnly] internal byte SkipOutput;
        [ReadOnly] internal byte FastMode;

        [WriteOnly] public NativeList<int>.ParallelWriter CompletedIndexList;
        [WriteOnly] public NativeArray<TValue> Output;

        public void Execute([AssumeRange(0, int.MaxValue)] int index)
        {
            var cPtr = CorePtr + index;

            if (FastMode != 0)
            {
                uint flags = 0u;
                if (SkipOutput != 0)
                {
                    BurstMotionKernels.StepFastStatusOnly(ref *cPtr, DeltaTime, ref flags);
                }
                else
                {
                    float progress = FastMode == 2
                        ? BurstMotionKernels.StepFastRestartEased(ref *cPtr, DeltaTime, ref flags, out var currentTime)
                        : BurstMotionKernels.StepFastAnyCore(ref *cPtr, DeltaTime, ref flags, out currentTime);

                    var vPtr = ValuesPtr + index;
                    TOptions defaultOpts = default;
                    ref var optRef = ref (OptionsPtr != null ? ref OptionsPtr[index] : ref defaultOpts);
                    Output[index] = default(TAdapter).Evaluate(
                        ref vPtr->StartValue,
                        ref vPtr->EndValue,
                        ref optRef,
                        new MotionEvaluationContext
                        {
                            Progress = progress,
                            Time = currentTime,
                        });
                }

                if (Hint.Unlikely(flags != 0u) && HasSpecialPtr != null)
                {
                    *HasSpecialPtr = 1;
                }
                return;
            }

            ref var state = ref cPtr->State;
            ref var parameters = ref cPtr->Parameters;
            var status = state.Status;

            if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                Hint.Unlikely(state.IsPreserved && status is MotionStatus.Completed))
            {
                if (Hint.Unlikely(state.IsInSequence))
                {
                    if (HasSpecialPtr != null) *HasSpecialPtr = 1;
                    return;
                }

                var tk = parameters.TimeKind;
                var deltaTime = Hint.Likely(tk == MotionTimeKind.Time) ? DeltaTime
                    : (tk == MotionTimeKind.UnscaledTime ? UnscaledDeltaTime
                    : (tk == MotionTimeKind.Realtime ? RealDeltaTime : 0.0));

                var time = state.Time + deltaTime * state.PlaybackSpeed;
                if (SkipOutput != 0)
                {
                    cPtr->UpdateStatusOnly(time);
                }
                else
                {
                    cPtr->Update(time, CurvesPtr, index, out var progress);
                    var vPtr = ValuesPtr + index;
                    TOptions defaultOpts = default;
                    ref var optRef = ref (OptionsPtr != null ? ref OptionsPtr[index] : ref defaultOpts);
                    Output[index] = default(TAdapter).Evaluate(
                        ref vPtr->StartValue,
                        ref vPtr->EndValue,
                        ref optRef,
                        new MotionEvaluationContext
                        {
                            Progress = progress,
                            Time = time,
                        });
                }

                if (Hint.Unlikely(state.Status != MotionStatus.Playing || state.CompletedLoops > state.PrevCompletedLoops))
                {
                    if (HasSpecialPtr != null) *HasSpecialPtr = 1;
                }
            }
            else
            {
                if (HasSpecialPtr != null) *HasSpecialPtr = 1;
                if ((!state.IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
                {
                    CompletedIndexList.AddNoResize(index);
                    state.Status = MotionStatus.Disposed;
                }
            }
        }
    }
}
