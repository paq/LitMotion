using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Collections;
using Unity.Burst.CompilerServices;
using Unity.Mathematics;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionData
    {
        public struct MotionState
        {
            public MotionStatus Status;
            public MotionStatus PrevStatus;
            public bool IsPreserved;
            public bool IsInSequence;

            public ushort CompletedLoops;
            public ushort PrevCompletedLoops;

            public double Time;
            public float PlaybackSpeed;

            public readonly bool WasStatusChanged => Status != PrevStatus;
            public readonly bool WasLoopCompleted => CompletedLoops > PrevCompletedLoops;

        }

        public struct MotionParameters
        {
            public float Duration;
            public Ease Ease;
#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
            public NativeAnimationCurve AnimationCurve;
#else
            public UnsafeAnimationCurve AnimationCurve;
#endif
            public MotionTimeKind TimeKind;
            public float Delay;
            public int Loops;
            public DelayType DelayType;
            public LoopType LoopType;

            public readonly double TotalDuration
            {
                get
                {
                    if (Loops < 0) return double.PositiveInfinity;
                    return Delay * (DelayType == DelayType.EveryLoop ? Loops : 1) + Duration * Loops;
                }
            }
        }

        public MotionState State;
        public MotionParameters Parameters;

        public readonly double TimeSinceStart => State.Time - Parameters.Delay;

        public void Update(double time, out float progress)
        {
            ref var state = ref State;
            ref var parameters = ref Parameters;

            state.PrevCompletedLoops = state.CompletedLoops;
            state.PrevStatus = state.Status;
            state.Time = time;

            double t;
            bool isCompleted;
            bool isDelayed;
            int clampedCompletedLoops;

            var duration = parameters.Duration;
            if (Hint.Unlikely(duration <= 0f))
            {
                ComputeZeroDuration(time, out t, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }
            else if (parameters.DelayType == DelayType.FirstLoop)
            {
                var timeSinceStart = time - parameters.Delay;
                var loops = parameters.Loops;
                isDelayed = timeSinceStart < 0.0;

                if (isDelayed)
                {
                    clampedCompletedLoops = 0;
                    isCompleted = loops == 0;
                    t = isCompleted ? 1.0 : 0.0;
                }
                else
                {
                    var completedLoops = (int)math.floor(timeSinceStart / duration);
                    clampedCompletedLoops = loops < 0 || completedLoops <= loops ? completedLoops : loops;
                    isCompleted = loops >= 0 && clampedCompletedLoops >= loops;
                    if (isCompleted)
                    {
                        t = 1.0;
                    }
                    else
                    {
                        var rawT = (timeSinceStart - (double)duration * clampedCompletedLoops) / duration;
                        t = math.clamp(rawT, 0.0, 1.0);
                    }
                }
            }
            else
            {
                ComputeEveryLoopDelay(time, out t, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }

            state.CompletedLoops = (ushort)clampedCompletedLoops;

            var loopType = parameters.LoopType;
            progress = loopType == LoopType.Restart
                ? GetEasedValue((float)t)
                : EvaluateLooped(loopType, t, clampedCompletedLoops);

            if (isCompleted)
            {
                state.Status = MotionStatus.Completed;
            }
            else if (isDelayed || time < 0.0)
            {
                state.Status = MotionStatus.Delayed;
            }
            else
            {
                state.Status = MotionStatus.Playing;
            }
        }

        readonly float EvaluateLooped(LoopType loopType, double t, int clampedCompletedLoops)
        {
            if (Hint.Unlikely(loopType == LoopType.Incremental))
            {
                return EvaluateIncremental(t, clampedCompletedLoops);
            }

            bool isOddLoop = (loopType is LoopType.Flip or LoopType.Yoyo) && ((clampedCompletedLoops + (int)t) & 1) != 0;
            float sampleT = (loopType == LoopType.Yoyo && isOddLoop) ? (float)(1.0 - t) : (float)t;
            float eased = GetEasedValue(sampleT);
            return (loopType == LoopType.Flip && isOddLoop) ? 1f - eased : eased;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly void ComputeZeroDuration(double time, out double t, out bool isCompleted, out bool isDelayed, out int clampedCompletedLoops)
        {
            time = math.max(time, 0.0);
            int completedLoops;
            var loops = Parameters.Loops;
            if (Parameters.DelayType == DelayType.FirstLoop || Parameters.Delay == 0f)
            {
                var timeSinceStart = State.Time - Parameters.Delay;
                isCompleted = loops >= 0 && timeSinceStart > 0.0;
                if (isCompleted)
                {
                    t = 1.0;
                    completedLoops = loops;
                }
                else
                {
                    t = 0.0;
                    completedLoops = timeSinceStart < 0.0 ? -1 : 0;
                }
                clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                isDelayed = timeSinceStart < 0.0;
            }
            else
            {
                completedLoops = (int)math.floor(time / Parameters.Delay);
                clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                isCompleted = loops >= 0 && clampedCompletedLoops > loops - 1;
                isDelayed = !isCompleted;
                t = isCompleted ? 1.0 : 0.0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly void ComputeEveryLoopDelay(double time, out double t, out bool isCompleted, out bool isDelayed, out int clampedCompletedLoops)
        {
            time = math.max(time, 0.0);
            var duration = Parameters.Duration;
            var delay = Parameters.Delay;
            var cycle = duration + delay;
            var currentLoopTime = math.fmod(time, cycle) - delay;
            var completedLoops = (int)math.floor(time / cycle);
            clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
            isCompleted = Parameters.Loops >= 0 && clampedCompletedLoops > Parameters.Loops - 1;
            isDelayed = currentLoopTime < 0.0;

            t = isCompleted ? 1.0 : math.clamp(currentLoopTime / duration, 0.0, 1.0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly float EvaluateIncremental(double t, int clampedCompletedLoops)
        {
            return GetEasedValue(1f) * clampedCompletedLoops + GetEasedValue((float)math.fmod(t, 1.0));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Complete(out float progress)
        {
            State.Status = MotionStatus.Completed;
            State.Time = Parameters.TotalDuration;
            State.CompletedLoops = (ushort)Parameters.Loops;

            progress = GetEasedValue(Parameters.LoopType switch
            {
                LoopType.Restart => 1f,
                LoopType.Flip or LoopType.Yoyo => (Parameters.Loops & 1) == 0 ? 0f : 1f,
                LoopType.Incremental => Parameters.Loops,
                _ => 1f
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly int GetClampedCompletedLoops(int completedLoops)
        {
            return Parameters.Loops < 0
                ? math.max(0, completedLoops)
                : math.clamp(completedLoops, 0, Parameters.Loops);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly float GetEasedValue(float value)
        {
            var ease = Parameters.Ease;
            if (ease == Ease.Linear) return value;
            if (Hint.Unlikely(ease == Ease.CustomAnimationCurve)) return EvaluateCustomCurve(value);
            return EaseUtility.Evaluate(value, ease);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly float EvaluateCustomCurve(float value)
        {
            return Parameters.AnimationCurve.Evaluate(value);
        }
    }

    /// <summary>
    /// A structure representing motion data.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionData<TValue, TOptions>
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
    {
        // Because of pointer casting, this field must always be placed at the beginning.
        public MotionData Core;

        public TValue StartValue;
        public TValue EndValue;
        public TOptions Options;

        public void Update<TAdapter>(double time, out TValue result)
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            Core.Update(time, out var progress);

            result = default(TAdapter).Evaluate(ref StartValue, ref EndValue, ref Options, new MotionEvaluationContext()
            {
                Progress = progress,
                Time = time,
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Complete<TAdapter>(out TValue result)
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            Core.Complete(out var progress);

            result = default(TAdapter).Evaluate(
                ref StartValue,
                ref EndValue,
                ref Options,
                new()
                {
                    Progress = progress,
                    Time = Core.State.Time,
                }
            );
        }
    }
}