using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Collections;
using Unity.Burst.CompilerServices;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MotionSlabHeader
    {
        [NativeDisableUnsafePtrRestriction] public double* TimesPtr;
        [NativeDisableUnsafePtrRestriction] public double* LoopStartsPtr;
        [NativeDisableUnsafePtrRestriction] public float* DurationsPtr;
        [NativeDisableUnsafePtrRestriction] public float* InvDurationsPtr;
        [NativeDisableUnsafePtrRestriction] public MotionColdCore* ColdCorePtr;
        [NativeDisableUnsafePtrRestriction] public byte* StatusPtr;
        [NativeDisableUnsafePtrRestriction] public byte* EasesPtr;
        [NativeDisableUnsafePtrRestriction] public byte* StartValuesPtr;
        [NativeDisableUnsafePtrRestriction] public byte* EndValuesPtr;
        [NativeDisableUnsafePtrRestriction] public void* OptionsPtr;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MotionColdCore
    {
        public float PlaybackSpeed;
        public float Delay;
        public int Loops;
        public ushort CompletedLoops;
        public ushort PrevCompletedLoops;
        public MotionStatus Status;
        public MotionStatus PrevStatus;
        public bool IsPreserved;
        public bool IsInSequence;
        public byte CoreFlags;
        public byte EaseByte;
        public byte PackedTimeAndDelay;
        public LoopType LoopType;

        public MotionTimeKind TimeKind
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (MotionTimeKind)(PackedTimeAndDelay & 0x0F);
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => PackedTimeAndDelay = (byte)((PackedTimeAndDelay & 0xF0) | ((int)value & 0x0F));
        }

        public DelayType DelayType
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (DelayType)(PackedTimeAndDelay >> 4);
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => PackedTimeAndDelay = (byte)((PackedTimeAndDelay & 0x0F) | (((int)value & 0x0F) << 4));
        }

        public Ease Ease
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (Ease)EaseByte;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => EaseByte = (byte)value;
        }

        public readonly bool WasStatusChanged => Status != PrevStatus;
        public readonly bool WasLoopCompleted => CompletedLoops > PrevCompletedLoops;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly double GetTotalDuration(float duration)
        {
            if (Loops < 0) return double.PositiveInfinity;
            return Delay * (DelayType == DelayType.EveryLoop ? Loops : 1) + duration * Loops;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(
            double time,
            ref double storedTime,
            ref double storedLoopStart,
            float duration,
            float invDuration,
            void* curvesPtr,
            int index,
            out float progress)
        {
            PrevCompletedLoops = CompletedLoops;
            PrevStatus = Status;
            storedTime = time;

            double t;
            bool isCompleted;
            bool isDelayed;
            int clampedCompletedLoops;

            if (Hint.Unlikely(duration <= 0f))
            {
                ComputeZeroDuration(time, storedTime, out t, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }
            else if (Hint.Likely(DelayType == DelayType.FirstLoop))
            {
                var timeSinceStart = time - Delay;
                var loops = Loops;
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
                            t = math.min(timeSinceStart * (double)invDuration, 1.0);
                        }
                        else
                        {
                            isCompleted = true;
                            t = 1.0;
                        }
                    }
                    else
                    {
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

                        clampedCompletedLoops = loops < 0 || completedLoops <= loops ? completedLoops : loops;
                        isCompleted = loops >= 0 && clampedCompletedLoops >= loops;
                        t = isCompleted ? 1.0 : math.clamp(rem * invDurD, 0.0, 1.0);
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
                ComputeEveryLoopDelay(time, duration, out t, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }

            ushort storedLoops = clampedCompletedLoops > ushort.MaxValue ? ushort.MaxValue : (ushort)clampedCompletedLoops;
            CompletedLoops = storedLoops;
            storedLoopStart = (double)Delay + (double)storedLoops * (double)duration;

            var loopType = LoopType;
            progress = Hint.Likely(loopType == LoopType.Restart)
                ? GetEasedValue((float)t, curvesPtr, index)
                : EvaluateLooped(loopType, t, clampedCompletedLoops, curvesPtr, index);

            if (Hint.Unlikely(isCompleted))
            {
                Status = MotionStatus.Completed;
            }
            else if (Hint.Unlikely(isDelayed || time < 0.0))
            {
                Status = MotionStatus.Delayed;
            }
            else
            {
                Status = MotionStatus.Playing;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateStatusOnly(
            double time,
            ref double storedTime,
            ref double storedLoopStart,
            float duration)
        {
            PrevCompletedLoops = CompletedLoops;
            PrevStatus = Status;
            storedTime = time;

            bool isCompleted;
            bool isDelayed;
            int clampedCompletedLoops;

            if (Hint.Unlikely(duration <= 0f))
            {
                ComputeZeroDuration(time, storedTime, out _, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }
            else if (Hint.Likely(DelayType == DelayType.FirstLoop))
            {
                var timeSinceStart = time - Delay;
                var loops = Loops;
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
                ComputeEveryLoopDelay(time, duration, out _, out isCompleted, out isDelayed, out clampedCompletedLoops);
            }

            ushort storedLoops = clampedCompletedLoops > ushort.MaxValue ? ushort.MaxValue : (ushort)clampedCompletedLoops;
            CompletedLoops = storedLoops;
            storedLoopStart = (double)Delay + (double)storedLoops * (double)duration;

            if (Hint.Unlikely(isCompleted))
            {
                Status = MotionStatus.Completed;
            }
            else if (Hint.Unlikely(isDelayed || time < 0.0))
            {
                Status = MotionStatus.Delayed;
            }
            else
            {
                Status = MotionStatus.Playing;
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
        readonly void ComputeZeroDuration(double time, double rawStateTime, out double t, out bool isCompleted, out bool isDelayed, out int clampedCompletedLoops)
        {
            time = math.max(time, 0.0);
            int completedLoops;
            var loops = Loops;
            if (DelayType == DelayType.FirstLoop || Delay == 0f)
            {
                var timeSinceStart = rawStateTime - Delay;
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
                completedLoops = (int)math.floor(time / Delay);
                clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                isCompleted = loops >= 0 && clampedCompletedLoops > loops - 1;
                isDelayed = !isCompleted;
                t = isCompleted ? 1.0 : 0.0;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly void ComputeEveryLoopDelay(double time, float duration, out double t, out bool isCompleted, out bool isDelayed, out int clampedCompletedLoops)
        {
            time = math.max(time, 0.0);
            var delay = Delay;
            var cycle = duration + delay;
            var currentLoopTime = math.fmod(time, cycle) - delay;
            var completedLoops = (int)math.floor(time / cycle);
            clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
            isCompleted = Loops >= 0 && clampedCompletedLoops > Loops - 1;
            isDelayed = currentLoopTime < 0.0;

            double invDurD = duration > 0f ? 1.0 / (double)duration : 0.0;
            t = isCompleted ? 1.0 : math.clamp(currentLoopTime * invDurD, 0.0, 1.0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        readonly float EvaluateIncremental(double t, int clampedCompletedLoops, void* curvesPtr, int index)
        {
            return GetEasedValue(1f, curvesPtr, index) * clampedCompletedLoops + GetEasedValue((float)math.fmod(t, 1.0), curvesPtr, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Complete(ref double storedTime, float duration, void* curvesPtr, int index, out float progress)
        {
            Status = MotionStatus.Completed;
            int loops = Loops;
            var loopType = LoopType;
            if (Hint.Likely(loops == 1 && Delay == 0f && loopType == LoopType.Restart))
            {
                storedTime = duration;
                CompletedLoops = 1;
                progress = EaseByte != (byte)Ease.CustomAnimationCurve ? 1f : EvaluateCustomCurve(1f, curvesPtr, index);
                return;
            }

            storedTime = GetTotalDuration(duration);
            CompletedLoops = loops > ushort.MaxValue ? ushort.MaxValue : (ushort)loops;

            progress = GetEasedValue(loopType switch
            {
                LoopType.Restart => 1f,
                LoopType.Flip or LoopType.Yoyo => (loops & 1) == 0 ? 0f : 1f,
                LoopType.Incremental => loops,
                _ => 1f
            }, curvesPtr, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly int GetClampedCompletedLoops(int completedLoops)
        {
            return Loops < 0
                ? math.max(0, completedLoops)
                : math.clamp(completedLoops, 0, Loops);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly float GetEasedValue(float value, void* curvesPtr, int index)
        {
            var ease = (Ease)EaseByte;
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
