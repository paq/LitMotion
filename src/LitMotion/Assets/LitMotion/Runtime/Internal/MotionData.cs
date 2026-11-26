using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Collections;
using Unity.Burst.CompilerServices;
using Unity.Mathematics;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionValuePair<TValue>
        where TValue : unmanaged
    {
        public TValue StartValue;
        public TValue EndValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MotionData
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MotionState
        {
            public double Time;
            public float PlaybackSpeed;
            public ushort CompletedLoops;
            public ushort PrevCompletedLoops;
            public MotionStatus Status;
            public MotionStatus PrevStatus;
            public bool IsPreserved;
            public bool IsInSequence;
            public byte CoreFlags;

            public readonly bool WasStatusChanged => Status != PrevStatus;
            public readonly bool WasLoopCompleted => CompletedLoops > PrevCompletedLoops;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MotionParameters
        {
            public double InvDuration;
            public float Duration;
            public float Delay;
            public int Loops;
            public byte EaseByte;
            public MotionTimeKind TimeKind;
            public DelayType DelayType;
            public LoopType LoopType;

            public Ease Ease
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                readonly get => (Ease)EaseByte;
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                set => EaseByte = (byte)value;
            }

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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(double time, void* curvesPtr, int index, out float progress)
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
            else if (Hint.Likely(parameters.DelayType == DelayType.FirstLoop))
            {
                var timeSinceStart = time - parameters.Delay;
                var loops = parameters.Loops;
                double dDur = duration;

                if (Hint.Likely(timeSinceStart >= 0.0))
                {
                    isDelayed = false;
                    if (timeSinceStart < dDur)
                    {
                        clampedCompletedLoops = 0;
                        if (Hint.Likely(loops != 0))
                        {
                            isCompleted = false;
                            t = math.min(timeSinceStart * parameters.InvDuration, 1.0);
                        }
                        else
                        {
                            isCompleted = true;
                            t = 1.0;
                        }
                    }
                    else
                    {
                        double invDur = parameters.InvDuration;
                        double approxRatio = math.min(timeSinceStart * invDur, (double)int.MaxValue);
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

                        clampedCompletedLoops = loops < 0 || completedLoops <= loops ? completedLoops : loops;
                        isCompleted = loops >= 0 && clampedCompletedLoops >= loops;
                        t = isCompleted ? 1.0 : math.clamp(rem * invDur, 0.0, 1.0);
                    }
                }
                else
                {
                    isDelayed = true;
                    clampedCompletedLoops = 0;
                    isCompleted = loops == 0;
                    t = isCompleted ? 1.0 : 0.0;
                }
            }
            else
            {
                ComputeEveryLoopDelay(time, out t, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }

            state.CompletedLoops = (ushort)clampedCompletedLoops;

            var loopType = parameters.LoopType;
            progress = Hint.Likely(loopType == LoopType.Restart)
                ? GetEasedValue((float)t, curvesPtr, index)
                : EvaluateLooped(loopType, t, clampedCompletedLoops, curvesPtr, index);

            if (Hint.Unlikely(isCompleted))
            {
                state.Status = MotionStatus.Completed;
            }
            else if (Hint.Unlikely(isDelayed || time < 0.0))
            {
                state.Status = MotionStatus.Delayed;
            }
            else
            {
                state.Status = MotionStatus.Playing;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateStatusOnly(double time)
        {
            ref var state = ref State;
            ref var parameters = ref Parameters;

            state.PrevCompletedLoops = state.CompletedLoops;
            state.PrevStatus = state.Status;
            state.Time = time;

            bool isCompleted;
            bool isDelayed;
            int clampedCompletedLoops;

            var duration = parameters.Duration;
            if (Hint.Unlikely(duration <= 0f))
            {
                ComputeZeroDuration(time, out _, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }
            else if (Hint.Likely(parameters.DelayType == DelayType.FirstLoop))
            {
                var timeSinceStart = time - parameters.Delay;
                var loops = parameters.Loops;
                double dDur = duration;

                if (Hint.Likely(timeSinceStart >= 0.0))
                {
                    isDelayed = false;
                    if (timeSinceStart < dDur)
                    {
                        clampedCompletedLoops = 0;
                        isCompleted = loops == 0;
                    }
                    else
                    {
                        double invDur = parameters.InvDuration;
                        double approxRatio = math.min(timeSinceStart * invDur, (double)int.MaxValue);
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

                        clampedCompletedLoops = loops < 0 || completedLoops <= loops ? completedLoops : loops;
                        isCompleted = loops >= 0 && clampedCompletedLoops >= loops;
                    }
                }
                else
                {
                    isDelayed = true;
                    clampedCompletedLoops = 0;
                    isCompleted = loops == 0;
                }
            }
            else
            {
                ComputeEveryLoopDelay(time, out _, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }

            state.CompletedLoops = (ushort)clampedCompletedLoops;

            if (Hint.Unlikely(isCompleted))
            {
                state.Status = MotionStatus.Completed;
            }
            else if (Hint.Unlikely(isDelayed || time < 0.0))
            {
                state.Status = MotionStatus.Delayed;
            }
            else
            {
                state.Status = MotionStatus.Playing;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly float EvaluateLooped(LoopType loopType, double t, int clampedCompletedLoops, void* curvesPtr, int index)
        {
            if (Hint.Unlikely(loopType == LoopType.Incremental))
            {
                return EvaluateIncremental(t, clampedCompletedLoops, curvesPtr, index);
            }

            bool isOddLoop = (loopType is LoopType.Flip or LoopType.Yoyo) && ((clampedCompletedLoops + (int)t) & 1) != 0;
            float sampleT = (loopType == LoopType.Yoyo && isOddLoop) ? (float)(1.0 - t) : (float)t;
            float eased = GetEasedValue(sampleT, curvesPtr, index);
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

            t = isCompleted ? 1.0 : math.clamp(currentLoopTime * Parameters.InvDuration, 0.0, 1.0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly float EvaluateIncremental(double t, int clampedCompletedLoops, void* curvesPtr, int index)
        {
            return GetEasedValue(1f, curvesPtr, index) * clampedCompletedLoops + GetEasedValue((float)math.fmod(t, 1.0), curvesPtr, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Complete(void* curvesPtr, int index, out float progress)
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
            }, curvesPtr, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly int GetClampedCompletedLoops(int completedLoops)
        {
            return Parameters.Loops < 0
                ? math.max(0, completedLoops)
                : math.clamp(completedLoops, 0, Parameters.Loops);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly float GetEasedValue(float value, void* curvesPtr, int index)
        {
            var ease = (Ease)Parameters.EaseByte;
            if (ease == Ease.Linear) return value;
            if (Hint.Unlikely(ease == Ease.CustomAnimationCurve)) return EvaluateCustomCurve(value, curvesPtr, index);
            return EaseUtility.Evaluate(value, ease);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float EvaluateCustomCurve(float value, void* curvesPtr, int index)
        {
            if (curvesPtr == null) return value;
#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
            return ((NativeAnimationCurve*)curvesPtr)[index].Evaluate(value);
#else
            return ((UnsafeAnimationCurve*)curvesPtr)[index].Evaluate(value);
#endif
        }
    }
}
