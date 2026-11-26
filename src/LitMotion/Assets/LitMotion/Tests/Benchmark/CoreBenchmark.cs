using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using LitMotion.Adapters;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.PerformanceTesting;
using UnityEngine;

namespace LitMotion.Tests.Benchmark
{
    /// <summary>
    /// Isolated micro- and cache-pressure benchmarks for LitMotion hot paths.
    /// Measures Update, Create, Builder chaining, Multi-Type L1 instruction cache residency,
    /// MotionHandle operations, Cancel/Complete/RemoveAll, SetTime, Sequence, and String motions.
    /// </summary>
    public unsafe class CoreBenchmark
    {
        const double Dt = 0.0137;
        const int Warmup = 20;
        const int Samples = 200;
        const int Large = 64000;

        static readonly Action NoOpAction = static () => { };
        static readonly Action<int> NoOpLoopAction = static _ => { };
        static readonly object StateObject = new();
        static readonly object StateObject2 = new();

        static readonly Action<float> NoOpFloat = static _ => { };
        static readonly Action<float, object> NoOpFloatState = static (_, _) => { };
        static readonly Action<float, object, object> NoOpFloatState2 = static (_, _, _) => { };
        static readonly Action<double, object> NoOpDoubleState = static (_, _) => { };
        static readonly Action<int, object> NoOpIntState = static (_, _) => { };
        static readonly Action<long, object> NoOpLongState = static (_, _) => { };
        static readonly Action<Vector2, object> NoOpVec2State = static (_, _) => { };
        static readonly Action<Vector3, object> NoOpVec3State = static (_, _) => { };
        static readonly Action<Vector4, object> NoOpVec4State = static (_, _) => { };
        static readonly Action<Quaternion, object> NoOpQuatState = static (_, _) => { };
        static readonly Action<Color, object> NoOpColorState = static (_, _) => { };
        static readonly Action<Rect, object> NoOpRectState = static (_, _) => { };
        static readonly Action<FixedString64Bytes, object> NoOpString64State = static (_, _) => { };

        ManualMotionDispatcher largeDispatcher;

#if UNITY_EDITOR
        bool prevCompileSynchronously;
        bool prevSafetyChecks;
        bool prevJobDebugger;
#endif

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
#if UNITY_EDITOR
            prevCompileSynchronously = BurstCompiler.Options.EnableBurstCompileSynchronously;
            prevSafetyChecks = BurstCompiler.Options.EnableBurstSafetyChecks;
            prevJobDebugger = JobsUtility.JobDebuggerEnabled;
            BurstCompiler.Options.EnableBurstCompileSynchronously = true;
            BurstCompiler.Options.EnableBurstSafetyChecks = false;
            JobsUtility.JobDebuggerEnabled = false;
#endif
            largeDispatcher = new ManualMotionDispatcher();
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            largeDispatcher.Reset();
            MotionDispatcher.Clear();
#if UNITY_EDITOR
            BurstCompiler.Options.EnableBurstCompileSynchronously = prevCompileSynchronously;
            BurstCompiler.Options.EnableBurstSafetyChecks = prevSafetyChecks;
            JobsUtility.JobDebuggerEnabled = prevJobDebugger;
#endif
        }

        static double ToMicroseconds(long ticks) => ticks * 1_000_000.0 / Stopwatch.Frequency;
        static double ToNanoseconds(long ticks) => ticks * 1_000_000_000.0 / Stopwatch.Frequency;

        static void MeasureActionUs(string name, Action action, int warmup = Warmup, int samples = Samples)
        {
            for (int i = 0; i < warmup; i++) action();

            var group = new SampleGroup(name, SampleUnit.Microsecond);
            for (int i = 0; i < samples; i++)
            {
                var start = Stopwatch.GetTimestamp();
                action();
                var end = Stopwatch.GetTimestamp();
                Measure.Custom(group, ToMicroseconds(end - start));
            }
        }

        static void MeasureUpdate(string name, ManualMotionDispatcher dispatcher, int warmup = Warmup, int samples = Samples)
        {
            MeasureActionUs(name, () => dispatcher.Update(Dt), warmup, samples);
        }

        static void AddFloat(ManualMotionDispatcher dispatcher, int count, int bindMode, Ease ease = Ease.Linear)
        {
            dispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(count);
            for (int i = 0; i < count; i++)
            {
                var builder = LMotion.Create(0f, 1f, 1f)
                    .WithEase(ease)
                    .WithLoops(-1)
                    .WithScheduler(dispatcher.Scheduler);

                if (bindMode == 0) builder.RunWithoutBinding();
                else if (bindMode == 1) builder.Bind(NoOpFloat);
                else builder.Bind(StateObject, NoOpFloatState);
            }
        }

        static void Populate16Types(IMotionScheduler scheduler, int perType)
        {
            var quatEnd = Quaternion.Euler(10f, 90f, 30f);
            var rectStart = new Rect(0f, 0f, 1f, 1f);
            var rectEnd = new Rect(1f, 1f, 2f, 2f);

            for (int i = 0; i < perType; i++)
            {
                LMotion.Create(0f, 1f, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                LMotion.Create(0.0, 1.0, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpDoubleState);
                LMotion.Create(0, 100, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpIntState);
                LMotion.Create(0L, 100L, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpLongState);
                LMotion.Create(Vector2.zero, Vector2.one, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec2State);
                LMotion.Create(Vector3.zero, Vector3.one, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec3State);
                LMotion.Create(Vector4.zero, Vector4.one, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec4State);
                LMotion.Create(Quaternion.identity, quatEnd, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpQuatState);
                LMotion.Create(Color.black, Color.white, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpColorState);
                LMotion.Create(rectStart, rectEnd, 1f).WithEase(Ease.OutQuad).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpRectState);
                LMotion.Punch.Create(0f, 1f, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                LMotion.Punch.Create(Vector2.zero, Vector2.one, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec2State);
                LMotion.Punch.Create(Vector3.zero, Vector3.one, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec3State);
                LMotion.Shake.Create(0f, 1f, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                LMotion.Shake.Create(Vector2.zero, Vector2.one, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec2State);
                LMotion.Shake.Create(Vector3.zero, Vector3.one, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpVec3State);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Create16TypesChainedBatch(int batches)
        {
            var quatEnd = Quaternion.Euler(10f, 90f, 30f);
            var rectStart = new Rect(0f, 0f, 1f, 1f);
            var rectEnd = new Rect(1f, 1f, 2f, 2f);

            for (int i = 0; i < batches; i++)
            {
                LMotion.Create(0f, 1f, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpFloatState);
                LMotion.Create(0.0, 1.0, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpDoubleState);
                LMotion.Create(0, 100, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpIntState);
                LMotion.Create(0L, 100L, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpLongState);
                LMotion.Create(Vector2.zero, Vector2.one, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec2State);
                LMotion.Create(Vector3.zero, Vector3.one, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec3State);
                LMotion.Create(Vector4.zero, Vector4.one, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec4State);
                LMotion.Create(Quaternion.identity, quatEnd, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpQuatState);
                LMotion.Create(Color.black, Color.white, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpColorState);
                LMotion.Create(rectStart, rectEnd, 2f).WithEase(Ease.OutQuad).WithDelay(0.05f).WithLoops(2, LoopType.Yoyo).WithOnComplete(NoOpAction).Bind(StateObject, NoOpRectState);
                LMotion.Punch.Create(0f, 1f, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpFloatState);
                LMotion.Punch.Create(Vector2.zero, Vector2.one, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec2State);
                LMotion.Punch.Create(Vector3.zero, Vector3.one, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec3State);
                LMotion.Shake.Create(0f, 1f, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpFloatState);
                LMotion.Shake.Create(Vector2.zero, Vector2.one, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec2State);
                LMotion.Shake.Create(Vector3.zero, Vector3.one, 2f).WithFrequency(12).WithDampingRatio(0.5f).WithDelay(0.05f).WithOnComplete(NoOpAction).Bind(StateObject, NoOpVec3State);
            }
        }

        [Test, Performance]
        public void L1Cache_MultiType_Update()
        {
            // 16 distinct generic UpdateRunner<TValue, TOptions, TAdapter> instantiations per tick (main-thread Run path: count=8 <= 16)
            {
                var dispatcher = new ManualMotionDispatcher();
                Populate16Types(dispatcher.Scheduler, 8);
                MeasureUpdate("L1i MultiType Update (16 types x 8 = 128, Run+Bind)", dispatcher, 30, 300);
                dispatcher.Reset();
            }

            // 16 distinct generic runners per tick (parallel Schedule path: count=64 > 16)
            {
                var dispatcher = new ManualMotionDispatcher();
                Populate16Types(dispatcher.Scheduler, 64);
                MeasureUpdate("L1i MultiType Update (16 types x 64 = 1024, Schedule+Bind)", dispatcher, 30, 200);
                dispatcher.Reset();
            }

            // Real PlayerLoop MotionDispatcher.Update(PlayerLoopTiming.Update) across 16 generic runners
            {
                MotionDispatcher.Clear();
                Populate16Types(MotionScheduler.Update, 8);
                MeasureActionUs("L1i MotionDispatcher.Update (16 types x 8 = 128)", static () =>
                {
                    MotionDispatcher.Update(PlayerLoopTiming.Update);
                }, 30, 300);
                MotionDispatcher.Clear();
            }
        }

        [Test, Performance]
        public void L1Cache_MultiType_Create()
        {
            const int batches = 500; // 500 * 16 = 8000 motions across 16 generic types
            const int totalMotions = batches * 16;
            const int iterations = 30;

            MotionDispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<double, NoOptions, DoubleMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<int, IntegerOptions, IntMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<long, IntegerOptions, LongMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector2, NoOptions, Vector2MotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector3, NoOptions, Vector3MotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector4, NoOptions, Vector4MotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Quaternion, NoOptions, QuaternionMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Color, NoOptions, ColorMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Rect, NoOptions, RectMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<float, PunchOptions, FloatPunchMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector2, PunchOptions, Vector2PunchMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector3, PunchOptions, Vector3PunchMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<float, ShakeOptions, FloatShakeMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector2, ShakeOptions, Vector2ShakeMotionAdapter>(1024);
            MotionDispatcher.EnsureStorageCapacity<Vector3, ShakeOptions, Vector3ShakeMotionAdapter>(1024);

            for (int w = 0; w < 5; w++)
            {
                Create16TypesChainedBatch(batches);
                MotionDispatcher.Clear();
            }

            var group = new SampleGroup("L1i MultiType Chained Create (16 types) [ns/motion]", SampleUnit.Nanosecond);
            for (int n = 0; n < iterations; n++)
            {
                var start = Stopwatch.GetTimestamp();
                Create16TypesChainedBatch(batches);
                var end = Stopwatch.GetTimestamp();
                Measure.Custom(group, ToNanoseconds(end - start) / totalMotions);
                MotionDispatcher.Clear();
            }
        }

        static void MeasureCreate(string name, Action<int> create)
        {
            const int count = 10000;
            const int iterations = 40;

            MotionDispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(16384);

            for (int n = 0; n < 8; n++)
            {
                create(count);
                MotionDispatcher.Clear();
            }

            var group = new SampleGroup($"{name} [ns/motion]", SampleUnit.Nanosecond);
            for (int n = 0; n < iterations; n++)
            {
                var start = Stopwatch.GetTimestamp();
                create(count);
                var end = Stopwatch.GetTimestamp();
                Measure.Custom(group, ToNanoseconds(end - start) / count);
                MotionDispatcher.Clear();
            }
        }

        [Test, Performance]
        public void Create_HotPaths()
        {
            MeasureCreate("Create Bind(action)", static count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).Bind(NoOpFloat);
            });

            MeasureCreate("Create Bind(state)", static count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).Bind(StateObject, NoOpFloatState);
            });

            MeasureCreate("Create Bind(s0, s1)", static count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).Bind(StateObject, StateObject2, NoOpFloatState2);
            });

            MeasureCreate("Create Bind(state) ImmediateBind=false", static count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).WithImmediateBind(false).Bind(StateObject, NoOpFloatState);
            });

            MeasureCreate("Create Chained(Ease+Delay+Loops+OnComplete) Bind(state)", static count =>
            {
                for (int i = 0; i < count; i++)
                {
                    LMotion.Create(0f, 1f, 3f)
                        .WithEase(Ease.OutQuad)
                        .WithDelay(0.1f)
                        .WithLoops(2, LoopType.Yoyo)
                        .WithOnComplete(NoOpAction)
                        .WithOnLoopComplete(NoOpLoopAction)
                        .Bind(StateObject, NoOpFloatState);
                }
            });

            MeasureCreate("Create RunWithoutBinding", static count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).RunWithoutBinding();
            });

            var settings = new MotionSettings<float, NoOptions>
            {
                StartValue = 0f,
                EndValue = 1f,
                Duration = 3f,
                Ease = Ease.OutQuad,
                Loops = 2,
                LoopType = LoopType.Yoyo,
                ImmediateBind = true
            };
            MeasureCreate("Create(MotionSettings) Bind(state)", count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(settings).Bind(StateObject, NoOpFloatState);
            });

            var curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            MeasureCreate("Create AnimationCurve Bind(state)", count =>
            {
                for (int i = 0; i < count; i++) LMotion.Create(0f, 1f, 3f).WithEase(curve).Bind(StateObject, NoOpFloatState);
            });
        }

        [Test, Performance]
        public void Update_Scaling()
        {
            foreach (var count in new[] { 1, 16, 100, 1000, 10000 })
            {
                var dispatcher = new ManualMotionDispatcher();
                AddFloat(dispatcher, count, 2, Ease.OutQuad);
                MeasureUpdate($"Update float Bind(state) N={count}", dispatcher);
                dispatcher.Reset();
            }

            foreach (var count in new[] { 100, 1000, 10000 })
            {
                var dispatcher = new ManualMotionDispatcher();
                AddFloat(dispatcher, count, 0, Ease.OutQuad);
                MeasureUpdate($"Update float NoBind N={count}", dispatcher);
                dispatcher.Reset();
            }

            largeDispatcher.Reset();
            AddFloat(largeDispatcher, Large, 2, Ease.OutQuad);
            MeasureUpdate($"Update float Bind(state) N={Large}", largeDispatcher);

            largeDispatcher.Reset();
            AddFloat(largeDispatcher, Large, 0, Ease.OutQuad);
            MeasureUpdate($"Update float NoBind N={Large}", largeDispatcher);
            largeDispatcher.Reset();

            // Idle runners (16 types, 0 active motions)
            {
                var dispatcher = new ManualMotionDispatcher();
                Populate16Types(dispatcher.Scheduler, 1);
                dispatcher.Reset();
                MeasureUpdate("Update 16 idle runners (0 motions)", dispatcher);
            }

            // Mixed states (Delayed + Playing + Looping)
            {
                var dispatcher = new ManualMotionDispatcher();
                dispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(1024);
                var scheduler = dispatcher.Scheduler;
                for (int i = 0; i < 1000; i++)
                {
                    var b = LMotion.Create(0f, 1f, 0.05f)
                        .WithEase(Ease.OutCubic)
                        .WithLoops(-1, LoopType.Yoyo)
                        .WithScheduler(scheduler);
                    if ((i & 3) == 0) b = b.WithDelay(10f, skipValuesDuringDelay: (i & 7) == 0);
                    if ((i & 15) == 0) b = b.WithOnLoopComplete(NoOpLoopAction);
                    b.Bind(StateObject, NoOpFloatState);
                }
                MeasureUpdate("Update float Mixed(Delay+LoopCallback+Yoyo) N=1000", dispatcher);
                dispatcher.Reset();
            }
        }

        [Test, Performance]
        public void Lifecycle_Sequence_And_String()
        {
            const int count = 10000;
            const int iterations = 40;

            // Handle IsActive / TryCancel / Cancel / RemoveAll / Complete / SetTime
            {
                var dispatcher = new ManualMotionDispatcher();
                dispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(16384);
                var scheduler = dispatcher.Scheduler;
                var handles = new MotionHandle[count];

                for (int i = 0; i < count; i++)
                {
                    handles[i] = LMotion.Create(0f, 1f, 10f).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                }
                dispatcher.Update(Dt);

                // Warmup IsActive + SetTime
                for (int w = 0; w < 5; w++)
                {
                    for (int i = 0; i < count; i++) _ = handles[i].IsActive();
                    for (int i = 0; i < 1000; i++) handles[i].Time = 0.5;
                }

                var isActiveGroup = new SampleGroup("MotionHandle.IsActive [ns/call]", SampleUnit.Nanosecond);
                for (int n = 0; n < iterations; n++)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    int activeCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (handles[i].IsActive()) activeCount++;
                    }
                    var t1 = Stopwatch.GetTimestamp();
                    if (activeCount == -1) UnityEngine.Debug.Log(activeCount);
                    Measure.Custom(isActiveGroup, ToNanoseconds(t1 - t0) / count);
                }

                var setTimeGroup = new SampleGroup("MotionHandle.set_Time [ns/call]", SampleUnit.Nanosecond);
                for (int n = 0; n < iterations; n++)
                {
                    double targetTime = (n % 10) * 0.1 + 0.05;
                    var t0 = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 2000; i++)
                    {
                        handles[i].Time = targetTime;
                    }
                    var t1 = Stopwatch.GetTimestamp();
                    Measure.Custom(setTimeGroup, ToNanoseconds(t1 - t0) / 2000.0);
                }

                dispatcher.Reset();

                var cancelGroup = new SampleGroup("MotionHandle.Cancel [ns/motion]", SampleUnit.Nanosecond);
                var removeGroup = new SampleGroup("Update RemoveAll(canceled) [ns/motion]", SampleUnit.Nanosecond);
                var completeGroup = new SampleGroup("MotionHandle.Complete [ns/motion]", SampleUnit.Nanosecond);

                for (int n = 0; n < iterations + 5; n++)
                {
                    for (int i = 0; i < count; i++)
                    {
                        handles[i] = LMotion.Create(0f, 1f, 1f).WithLoops(-1).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                    }
                    dispatcher.Update(Dt);

                    var t0 = Stopwatch.GetTimestamp();
                    for (int i = 0; i < count; i++) handles[i].Cancel();
                    var t1 = Stopwatch.GetTimestamp();
                    dispatcher.Update(Dt);
                    var t2 = Stopwatch.GetTimestamp();

                    for (int i = 0; i < count; i++)
                    {
                        handles[i] = LMotion.Create(0f, 1f, 1f).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState);
                    }
                    dispatcher.Update(Dt);

                    var t3 = Stopwatch.GetTimestamp();
                    for (int i = 0; i < count; i++) handles[i].Complete();
                    var t4 = Stopwatch.GetTimestamp();
                    dispatcher.Update(Dt);

                    if (n >= 5)
                    {
                        Measure.Custom(cancelGroup, ToNanoseconds(t1 - t0) / count);
                        Measure.Custom(removeGroup, ToNanoseconds(t2 - t1) / count);
                        Measure.Custom(completeGroup, ToNanoseconds(t4 - t3) / count);
                    }
                }

                dispatcher.Reset();
            }

            // Sequence update (100 and 1000 items)
            foreach (var seqCount in new[] { 100, 1000 })
            {
                var dispatcher = new ManualMotionDispatcher();
                var scheduler = dispatcher.Scheduler;
                var seqBuilder = LSequence.Create();
                for (int i = 0; i < seqCount; i++)
                {
                    seqBuilder.Append(LMotion.Create(0f, 1f, 100f).WithScheduler(scheduler).Bind(StateObject, NoOpFloatState));
                }
                seqBuilder.Run(x => x.WithScheduler(scheduler));
                MeasureUpdate($"Sequence Update ({seqCount} appended items)", dispatcher);
                dispatcher.Reset();
            }

            // FixedString64Bytes update
            {
                var dispatcher = new ManualMotionDispatcher();
                var scheduler = dispatcher.Scheduler;
                FixedString64Bytes startStr = "";
                FixedString64Bytes endStr = "LitMotion L1 Cache Benchmark Text!";
                for (int i = 0; i < 500; i++)
                {
                    LMotion.String.Create64Bytes(startStr, endStr, 1f)
                        .WithScrambleChars(ScrambleMode.Uppercase)
                        .WithLoops(-1)
                        .WithScheduler(scheduler)
                        .Bind(StateObject, NoOpString64State);
                }
                MeasureUpdate("Update FixedString64Bytes Scramble N=500", dispatcher);
                dispatcher.Reset();
            }
        }
    }
}
