using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Adapters;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct BurstStepContext
    {
        public double DeltaTime;
        public double UnscaledDeltaTime;
        public double RealDeltaTime;
        public void* OptionsPtr;
        public void* CurvesPtr;
        public int* CompletedPtr;
        public int Count;
        public int CompletedCount;
        public uint Flags;
        public byte FastMode;
        public byte UniformEase;
    }

    internal unsafe delegate void ManagedKernelLauncher(
        MotionData* corePtr,
        byte* valuesPtr,
        byte* outputPtr,
        BurstStepContext* ctx);

    [BurstCompile(CompileSynchronously = true)]
    internal unsafe struct BurstNoOutputChunkJob : Unity.Jobs.IJobParallelFor
    {
        [Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public MotionData* CorePtr;
        [Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public int* HasSpecialPtr;
        public double DeltaTime;
        public int Count;
        public int ChunkSize;

        public void Execute(int chunkIndex)
        {
            int start = chunkIndex * ChunkSize;
            int end = start + ChunkSize;
            if (end > Count) end = Count;

            uint localFlags = 0u;
            for (int i = start; i < end; i++)
            {
                BurstMotionKernels.StepFastStatusOnly(ref CorePtr[i], DeltaTime, ref localFlags);
            }

            if (Hint.Unlikely(localFlags != 0u) && HasSpecialPtr != null)
            {
                *HasSpecialPtr = 1;
            }
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    internal static unsafe class BurstMotionKernels
    {
        public const uint FlagHasCallbacks = 1u;
        public const uint FlagHasSkipped = 2u;
        public const uint FlagHasCompleted = 4u;
        public const uint FlagHasSpecial = FlagHasCallbacks | FlagHasSkipped;

        public static ManagedKernelLauncher GetLauncher(int adapterKind)
        {
            return adapterKind switch
            {
                1 => UpdateFloat,
                2 => UpdateDouble,
                3 => UpdateInt,
                4 => UpdateLong,
                5 => UpdateFloat2,
                6 => UpdateFloat3,
                7 => UpdateFloat4,
                8 => UpdateQuaternion,
                9 => UpdatePunchFloat,
                10 => UpdatePunchVec2,
                11 => UpdatePunchVec3,
                12 => UpdateShakeFloat,
                13 => UpdateShakeVec2,
                14 => UpdateShakeVec3,
                15 => UpdateString32,
                16 => UpdateString64,
                17 => UpdateString128,
                18 => UpdateString512,
                19 => UpdateString4096,
                _ => null,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint LoopFastLimit(int loops)
        {
            uint u = (uint)loops;
            return u < (uint)ushort.MaxValue ? u : (uint)ushort.MaxValue;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void StepFastStatusOnly(ref MotionData core, double deltaTime, ref uint flags)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;

            double currentTime = state.Time + deltaTime * state.PlaybackSpeed;
            ushort prevLoops = state.CompletedLoops;
            state.PrevCompletedLoops = prevLoops;
            state.PrevStatus = state.Status;
            state.Time = currentTime;

            double dDur = parameters.Duration;
            double rem = (currentTime - parameters.Delay) - (double)prevLoops * dDur;
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(parameters.Loops)))
            {
                state.Status = MotionStatus.Playing;
                return;
            }

            StepFastStatusOnlyBoundary(ref core, currentTime, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StepFastStatusOnlyBoundary(ref MotionData core, double currentTime, ref uint flags)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;
            ushort prevLoops = state.PrevCompletedLoops;
            double timeSinceStart = currentTime - parameters.Delay;
            int loops = parameters.Loops;

            if (timeSinceStart < 0.0)
            {
                state.CompletedLoops = 0;
                if (loops == 0)
                {
                    state.Status = MotionStatus.Completed;
                    flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                }
                else
                {
                    state.Status = MotionStatus.Delayed;
                    flags |= FlagHasCallbacks;
                }
                return;
            }

            double dDur = parameters.Duration;
            if (timeSinceStart < dDur)
            {
                state.CompletedLoops = 0;
                if (loops == 0)
                {
                    state.Status = MotionStatus.Completed;
                    flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                }
                else
                {
                    state.Status = MotionStatus.Playing;
                }
                return;
            }

            double ratio = timeSinceStart / dDur;
            int completedLoops = ratio >= int.MaxValue ? int.MaxValue : (int)math.floor(ratio);
            int clampedLoops = (loops >= 0 && completedLoops > loops) ? loops : completedLoops;
            state.CompletedLoops = (ushort)clampedLoops;

            if (loops >= 0 && clampedLoops >= loops)
            {
                state.Status = MotionStatus.Completed;
                flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                return;
            }

            state.Status = MotionStatus.Playing;
            if ((ushort)clampedLoops > prevLoops)
            {
                flags |= FlagHasCallbacks;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastRestartT(ref MotionData core, double deltaTime, ref uint flags, out double currentTime)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;

            currentTime = state.Time + deltaTime * state.PlaybackSpeed;
            ushort prevLoops = state.CompletedLoops;
            state.PrevCompletedLoops = prevLoops;
            state.PrevStatus = state.Status;
            state.Time = currentTime;

            double dDur = parameters.Duration;
            double rem = (currentTime - parameters.Delay) - (double)prevLoops * dDur;
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(parameters.Loops)))
            {
                state.Status = MotionStatus.Playing;
                return (float)(rem * parameters.InvDuration);
            }

            return StepFastRestartBoundary(ref core, currentTime, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float StepFastRestartBoundary(ref MotionData core, double currentTime, ref uint flags)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;
            ushort prevLoops = state.PrevCompletedLoops;
            double timeSinceStart = currentTime - parameters.Delay;
            int loops = parameters.Loops;

            if (timeSinceStart < 0.0)
            {
                state.CompletedLoops = 0;
                if (loops == 0)
                {
                    state.Status = MotionStatus.Completed;
                    flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                    return 1f;
                }
                state.Status = MotionStatus.Delayed;
                flags |= FlagHasCallbacks;
                return 0f;
            }

            double dDur = parameters.Duration;
            if (timeSinceStart < dDur)
            {
                state.CompletedLoops = 0;
                if (loops == 0)
                {
                    state.Status = MotionStatus.Completed;
                    flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                    return 1f;
                }
                state.Status = MotionStatus.Playing;
                return math.min((float)(timeSinceStart / dDur), 1f);
            }

            double ratio = timeSinceStart / dDur;
            int completedLoops = ratio >= int.MaxValue ? int.MaxValue : (int)math.floor(ratio);
            int clampedLoops = (loops >= 0 && completedLoops > loops) ? loops : completedLoops;
            state.CompletedLoops = (ushort)clampedLoops;

            if (loops >= 0 && clampedLoops >= loops)
            {
                state.Status = MotionStatus.Completed;
                flags |= state.IsPreserved ? FlagHasCallbacks : (FlagHasCallbacks | FlagHasCompleted);
                return 1f;
            }

            state.Status = MotionStatus.Playing;
            if ((ushort)clampedLoops > prevLoops)
            {
                flags |= FlagHasCallbacks;
            }
            return math.clamp((float)(ratio - clampedLoops), 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastRestartEased(ref MotionData core, double deltaTime, ref uint flags, out double currentTime)
        {
            float t = StepFastRestartT(ref core, deltaTime, ref flags, out currentTime);
            var ease = (Ease)core.Parameters.EaseByte;
            return ease == Ease.Linear ? t : EaseUtility.Evaluate(t, ease);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float StepFastAnyCore(ref MotionData core, double deltaTime, ref uint flags, out double currentTime)
        {
            ref var state = ref core.State;
            ref var parameters = ref core.Parameters;

            currentTime = state.Time + deltaTime * state.PlaybackSpeed;
            ushort prevLoops = state.CompletedLoops;
            state.PrevCompletedLoops = prevLoops;
            state.PrevStatus = state.Status;
            state.Time = currentTime;

            double dDur = parameters.Duration;
            double rem = (currentTime - parameters.Delay) - (double)prevLoops * dDur;
            var loopType = parameters.LoopType;
            if (Hint.Likely(rem >= 0.0 && rem < dDur && (uint)prevLoops < LoopFastLimit(parameters.Loops) && loopType != LoopType.Incremental))
            {
                state.Status = MotionStatus.Playing;
                float tf = (float)(rem * parameters.InvDuration);
                var ease = (Ease)parameters.EaseByte;
                if (loopType == LoopType.Restart)
                {
                    return ease == Ease.Linear ? tf : EaseUtility.Evaluate(tf, ease);
                }
                bool isOdd = (prevLoops & 1) != 0;
                float sampleT = (loopType == LoopType.Yoyo && isOdd) ? (1f - tf) : tf;
                float eased = ease == Ease.Linear ? sampleT : EaseUtility.Evaluate(sampleT, ease);
                return (loopType == LoopType.Flip && isOdd) ? (1f - eased) : eased;
            }

            return StepFastAnyBoundary(ref core, currentTime, ref flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float StepFastAnyBoundary(ref MotionData core, double currentTime, ref uint flags)
        {
            ref var state = ref core.State;
            core.Update(currentTime, null, 0, out var progress);
            var newStatus = state.Status;
            if (newStatus != MotionStatus.Playing || state.CompletedLoops > state.PrevCompletedLoops)
            {
                flags |= (newStatus == MotionStatus.Completed && !state.IsPreserved)
                    ? (FlagHasCallbacks | FlagHasCompleted)
                    : FlagHasCallbacks;
            }
            return progress;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepCore(
            ref MotionData core,
            double deltaTime,
            double unscaledDeltaTime,
            double realDeltaTime,
            void* curvesPtr,
            int index,
            int* completedPtr,
            ref int completedCount,
            ref uint flags,
            out float progress,
            out double currentTime)
        {
            ref var state = ref core.State;
            var status = state.Status;

            if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                Hint.Unlikely(state.IsPreserved && status is MotionStatus.Completed))
            {
                if (Hint.Unlikely(state.IsInSequence))
                {
                    flags |= FlagHasSkipped;
                    progress = 0f;
                    currentTime = 0.0;
                    return false;
                }

                var tk = core.Parameters.TimeKind;
                var dt = Hint.Likely(tk == MotionTimeKind.Time) ? deltaTime
                    : (tk == MotionTimeKind.UnscaledTime ? unscaledDeltaTime
                    : (tk == MotionTimeKind.Realtime ? realDeltaTime : 0.0));

                currentTime = state.Time + dt * state.PlaybackSpeed;
                core.Update(currentTime, curvesPtr, index, out progress);

                var newStatus = state.Status;
                if (Hint.Unlikely(newStatus != MotionStatus.Playing || state.CompletedLoops > state.PrevCompletedLoops))
                {
                    flags |= (newStatus == MotionStatus.Completed && !state.IsPreserved)
                        ? (FlagHasCallbacks | FlagHasCompleted)
                        : FlagHasCallbacks;
                }

                return true;
            }

            flags |= FlagHasSkipped;
            if ((!state.IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
            {
                completedPtr[completedCount++] = index;
                state.Status = MotionStatus.Disposed;
            }

            progress = 0f;
            currentTime = 0.0;
            return false;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateNoOutput(
            [NoAlias] MotionData* corePtr,
            [NoAlias] BurstStepContext* ctx)
        {
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;

            if (ctx->FastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    StepFastStatusOnly(ref corePtr[i], deltaTime, ref localFlags);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                var cPtr = corePtr + i;
                ref var state = ref cPtr->State;
                var status = state.Status;

                if (Hint.Likely(status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                    Hint.Unlikely(state.IsPreserved && status is MotionStatus.Completed))
                {
                    if (Hint.Unlikely(state.IsInSequence))
                    {
                        localFlags |= FlagHasSkipped;
                        continue;
                    }

                    var tk = cPtr->Parameters.TimeKind;
                    var dt = Hint.Likely(tk == MotionTimeKind.Time) ? deltaTime
                        : (tk == MotionTimeKind.UnscaledTime ? unscaledDeltaTime
                        : (tk == MotionTimeKind.Realtime ? realDeltaTime : 0.0));

                    var currentTime = state.Time + dt * state.PlaybackSpeed;
                    cPtr->UpdateStatusOnly(currentTime);

                    var newStatus = state.Status;
                    if (Hint.Unlikely(newStatus != MotionStatus.Playing || state.CompletedLoops > state.PrevCompletedLoops))
                    {
                        localFlags |= (newStatus == MotionStatus.Completed && !state.IsPreserved)
                            ? (FlagHasCallbacks | FlagHasCompleted)
                            : FlagHasCallbacks;
                    }
                }
                else
                {
                    localFlags |= FlagHasSkipped;
                    if ((!state.IsPreserved && status is MotionStatus.Completed) || status is MotionStatus.Canceled)
                    {
                        completedPtr[compCount++] = i;
                        state.Status = MotionStatus.Disposed;
                    }
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateCoreGeneric(
            [NoAlias] MotionData* corePtr,
            [NoAlias] float* progressesPtr,
            [NoAlias] double* timesPtr,
            [NoAlias] byte* activeMaskPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;
            uint localFlags = 0u;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    progressesPtr[i] = progress;
                    timesPtr[i] = currentTime;
                    activeMaskPtr[i] = 1;
                }
                else
                {
                    activeMaskPtr[i] = 0;
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool TryStepFast4FloatT(MotionData* c, double deltaTime, out float4 tf)
        {
            var c0 = c;
            var c1 = c + 1;
            var c2 = c + 2;
            var c3 = c + 3;

            double t0 = c0->State.Time + deltaTime * c0->State.PlaybackSpeed;
            double t1 = c1->State.Time + deltaTime * c1->State.PlaybackSpeed;
            double t2 = c2->State.Time + deltaTime * c2->State.PlaybackSpeed;
            double t3 = c3->State.Time + deltaTime * c3->State.PlaybackSpeed;

            ushort pl0 = c0->State.CompletedLoops;
            ushort pl1 = c1->State.CompletedLoops;
            ushort pl2 = c2->State.CompletedLoops;
            ushort pl3 = c3->State.CompletedLoops;

            double d0 = c0->Parameters.Duration;
            double d1 = c1->Parameters.Duration;
            double d2 = c2->Parameters.Duration;
            double d3 = c3->Parameters.Duration;

            double r0 = (t0 - c0->Parameters.Delay) - (double)pl0 * d0;
            double r1 = (t1 - c1->Parameters.Delay) - (double)pl1 * d1;
            double r2 = (t2 - c2->Parameters.Delay) - (double)pl2 * d2;
            double r3 = (t3 - c3->Parameters.Delay) - (double)pl3 * d3;

            if (Hint.Likely(
                r0 >= 0.0 && r0 < d0 && (uint)pl0 < LoopFastLimit(c0->Parameters.Loops) &&
                r1 >= 0.0 && r1 < d1 && (uint)pl1 < LoopFastLimit(c1->Parameters.Loops) &&
                r2 >= 0.0 && r2 < d2 && (uint)pl2 < LoopFastLimit(c2->Parameters.Loops) &&
                r3 >= 0.0 && r3 < d3 && (uint)pl3 < LoopFastLimit(c3->Parameters.Loops)))
            {
                c0->State.PrevCompletedLoops = pl0; c0->State.PrevStatus = c0->State.Status; c0->State.Time = t0; c0->State.Status = MotionStatus.Playing;
                c1->State.PrevCompletedLoops = pl1; c1->State.PrevStatus = c1->State.Status; c1->State.Time = t1; c1->State.Status = MotionStatus.Playing;
                c2->State.PrevCompletedLoops = pl2; c2->State.PrevStatus = c2->State.Status; c2->State.Time = t2; c2->State.Status = MotionStatus.Playing;
                c3->State.PrevCompletedLoops = pl3; c3->State.PrevStatus = c3->State.Status; c3->State.Time = t3; c3->State.Status = MotionStatus.Playing;

                tf = new float4(
                    (float)(r0 * c0->Parameters.InvDuration),
                    (float)(r1 * c1->Parameters.InvDuration),
                    (float)(r2 * c2->Parameters.InvDuration),
                    (float)(r3 * c3->Parameters.InvDuration));
                return true;
            }

            tf = default;
            return false;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateFloat(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float>*)valuesPtr;
            var dst = (float*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode == 2)
            {
                var ease = (Ease)ctx->UniformEase;
                switch (ease)
                {
                    case Ease.Linear:
                    {
                        int i = 0;
                        int limit4 = count - 3;
                        for (; i < limit4; i += 4)
                        {
                            if (Hint.Likely(TryStepFast4FloatT(corePtr + i, deltaTime, out var tf)))
                            {
                                float4 v01 = *(float4*)(vals + i);
                                float4 v23 = *(float4*)(vals + i + 2);
                                float4 s4 = new float4(v01.xz, v23.xz);
                                float4 e4 = new float4(v01.yw, v23.yw);
                                *(float4*)(dst + i) = math.lerp(s4, e4, tf);
                            }
                            else
                            {
                                for (int k = 0; k < 4; k++)
                                {
                                    float p = StepFastRestartT(ref corePtr[i + k], deltaTime, ref localFlags, out _);
                                    var v = vals + i + k;
                                    dst[i + k] = math.lerp(v->StartValue, v->EndValue, p);
                                }
                            }
                        }
                        for (; i < count; i++)
                        {
                            float p = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                        }
                        break;
                    }
                    case Ease.OutQuad:
                    {
                        int i = 0;
                        int limit4 = count - 3;
                        for (; i < limit4; i += 4)
                        {
                            if (Hint.Likely(TryStepFast4FloatT(corePtr + i, deltaTime, out var tf)))
                            {
                                float4 u = 1f - tf;
                                float4 p = 1f - u * u;
                                float4 v01 = *(float4*)(vals + i);
                                float4 v23 = *(float4*)(vals + i + 2);
                                float4 s4 = new float4(v01.xz, v23.xz);
                                float4 e4 = new float4(v01.yw, v23.yw);
                                *(float4*)(dst + i) = math.lerp(s4, e4, p);
                            }
                            else
                            {
                                for (int k = 0; k < 4; k++)
                                {
                                    float t = StepFastRestartT(ref corePtr[i + k], deltaTime, ref localFlags, out _);
                                    float u = 1f - t;
                                    var v = vals + i + k;
                                    dst[i + k] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                                }
                            }
                        }
                        for (; i < count; i++)
                        {
                            float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            float u = 1f - t;
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                        }
                        break;
                    }
                    case Ease.InQuad:
                        for (int i = 0; i < count; i++)
                        {
                            float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, t * t);
                        }
                        break;
                    case Ease.OutCubic:
                        for (int i = 0; i < count; i++)
                        {
                            float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            float u = 1f - t;
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u * u);
                        }
                        break;
                    case Ease.InCubic:
                        for (int i = 0; i < count; i++)
                        {
                            float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, t * t * t);
                        }
                        break;
                    default:
                        for (int i = 0; i < count; i++)
                        {
                            float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                            var v = vals + i;
                            dst[i] = math.lerp(v->StartValue, v->EndValue, EaseUtility.Evaluate(t, ease));
                        }
                        break;
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            if (fastMode == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, progress);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateDouble(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<double>*)valuesPtr;
            var dst = (double*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode == 2 && (Ease)ctx->UniformEase == Ease.OutQuad)
            {
                for (int i = 0; i < count; i++)
                {
                    float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                    float u = 1f - t;
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out _)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, progress);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateInt(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<int>*)valuesPtr;
            var opts = (IntegerOptions*)ctx->OptionsPtr;
            var dst = (int*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(IntMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = p, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(IntMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateLong(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<long>*)valuesPtr;
            var opts = (IntegerOptions*)ctx->OptionsPtr;
            var dst = (long*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(LongMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = p, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(LongMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateFloat2(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float2>*)valuesPtr;
            var dst = (float2*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode == 2)
            {
                var ease = (Ease)ctx->UniformEase;
                if (ease == Ease.Linear)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float p = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                    }
                }
                else if (ease == Ease.OutQuad)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        float u = 1f - t;
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                    }
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, EaseUtility.Evaluate(t, ease));
                    }
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            if (fastMode == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, progress);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateFloat3(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float3>*)valuesPtr;
            var dst = (float3*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode == 2)
            {
                var ease = (Ease)ctx->UniformEase;
                if (ease == Ease.Linear)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float p = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                    }
                }
                else if (ease == Ease.OutQuad)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        float u = 1f - t;
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                    }
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, EaseUtility.Evaluate(t, ease));
                    }
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            if (fastMode == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, progress);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateFloat4(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float4>*)valuesPtr;
            var dst = (float4*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode == 2)
            {
                var ease = (Ease)ctx->UniformEase;
                if (ease == Ease.Linear)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float p = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                    }
                }
                else if (ease == Ease.OutQuad)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        float u = 1f - t;
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, 1f - u * u);
                    }
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        float t = StepFastRestartT(ref corePtr[i], deltaTime, ref localFlags, out _);
                        var v = vals + i;
                        dst[i] = math.lerp(v->StartValue, v->EndValue, EaseUtility.Evaluate(t, ease));
                    }
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            if (fastMode == 1)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, p);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    dst[i] = math.lerp(v->StartValue, v->EndValue, progress);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateQuaternion(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float4>*)valuesPtr;
            var dst = (float4*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out _)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out _);
                    var v = vals + i;
                    float4 a = v->StartValue;
                    float4 b = v->EndValue;
                    if (math.dot(a, b) < 0f) b = -b;
                    float4 r = a + progress * (b - a);
                    float lenSq = math.dot(r, r);
                    dst[i] = lenSq > 1.17549435E-38f ? r * math.rsqrt(lenSq) : new float4(0f, 0f, 0f, 1f);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out _))
                {
                    var v = vals + i;
                    float4 a = v->StartValue;
                    float4 b = v->EndValue;
                    if (math.dot(a, b) < 0f) b = -b;
                    float4 r = a + progress * (b - a);
                    float lenSq = math.dot(r, r);
                    dst[i] = lenSq > 1.17549435E-38f ? r * math.rsqrt(lenSq) : new float4(0f, 0f, 0f, 1f);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdatePunchFloat(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float>*)valuesPtr;
            var opts = (PunchOptions*)ctx->OptionsPtr;
            var dst = (float*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(FloatPunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdatePunchVec2(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<Vector2>*)valuesPtr;
            var opts = (PunchOptions*)ctx->OptionsPtr;
            var dst = (Vector2*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(Vector2PunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdatePunchVec3(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<Vector3>*)valuesPtr;
            var opts = (PunchOptions*)ctx->OptionsPtr;
            var dst = (Vector3*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(Vector3PunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(Vector3PunchMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateShakeFloat(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<float>*)valuesPtr;
            var opts = (ShakeOptions*)ctx->OptionsPtr;
            var dst = (float*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(FloatShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateShakeVec2(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<Vector2>*)valuesPtr;
            var opts = (ShakeOptions*)ctx->OptionsPtr;
            var dst = (Vector2*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(Vector2ShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateShakeVec3(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<Vector3>*)valuesPtr;
            var opts = (ShakeOptions*)ctx->OptionsPtr;
            var dst = (Vector3*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    dst[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    dst[i] = default(Vector3ShakeMotionAdapter).Evaluate(ref v->StartValue, ref v->EndValue, ref opts[i], new MotionEvaluationContext { Progress = progress, Time = currentTime });
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateString32(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<FixedString32Bytes>*)valuesPtr;
            var opts = (StringOptions*)ctx->OptionsPtr;
            var dst = (FixedString32Bytes*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateString64(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<FixedString64Bytes>*)valuesPtr;
            var opts = (StringOptions*)ctx->OptionsPtr;
            var dst = (FixedString64Bytes*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateString128(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<FixedString128Bytes>*)valuesPtr;
            var opts = (StringOptions*)ctx->OptionsPtr;
            var dst = (FixedString128Bytes*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateString512(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<FixedString512Bytes>*)valuesPtr;
            var opts = (StringOptions*)ctx->OptionsPtr;
            var dst = (FixedString512Bytes*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }

        [BurstCompile(CompileSynchronously = true)]
        public static void UpdateString4096(
            [NoAlias] MotionData* corePtr,
            [NoAlias] byte* valuesPtr,
            [NoAlias] byte* outputPtr,
            [NoAlias] BurstStepContext* ctx)
        {
            var vals = (MotionValuePair<FixedString4096Bytes>*)valuesPtr;
            var opts = (StringOptions*)ctx->OptionsPtr;
            var dst = (FixedString4096Bytes*)outputPtr;
            int count = ctx->Count;
            double deltaTime = ctx->DeltaTime;
            uint localFlags = 0u;
            byte fastMode = ctx->FastMode;

            if (fastMode != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    float progress = fastMode == 2
                        ? StepFastRestartEased(ref corePtr[i], deltaTime, ref localFlags, out var currentTime)
                        : StepFastAnyCore(ref corePtr[i], deltaTime, ref localFlags, out currentTime);
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
                ctx->CompletedCount = 0;
                ctx->Flags = localFlags;
                return;
            }

            double unscaledDeltaTime = ctx->UnscaledDeltaTime;
            double realDeltaTime = ctx->RealDeltaTime;
            void* curvesPtr = ctx->CurvesPtr;
            int* completedPtr = ctx->CompletedPtr;
            int compCount = 0;

            for (int i = 0; i < count; i++)
            {
                if (TryStepCore(ref corePtr[i], deltaTime, unscaledDeltaTime, realDeltaTime, curvesPtr, i, completedPtr, ref compCount, ref localFlags, out var progress, out var currentTime))
                {
                    var v = vals + i;
                    ref var o = ref opts[i];
                    var randomState = RandomHelper.Create(o.RandomSeed, currentTime);
                    FixedStringHelper.InterpolateInPlace(ref v->StartValue, ref v->EndValue, progress, o.ScrambleMode, o.RichTextEnabled, ref randomState, ref o.CustomScrambleChars, ref dst[i]);
                }
            }

            ctx->CompletedCount = compCount;
            ctx->Flags = localFlags;
        }
    }
}
