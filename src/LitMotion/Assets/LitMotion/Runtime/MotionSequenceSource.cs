using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using LitMotion.Collections;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
    internal struct MotionSequenceItem : IComparable<MotionSequenceItem>
    {
        public MotionSequenceItem(double position, double endPosition, MotionHandle handle)
        {
            Position = position;
            EndPosition = endPosition;
            Handle = handle;
        }

        public double Position;
        public double EndPosition;
        public MotionHandle Handle;

        public int CompareTo(MotionSequenceItem other)
        {
            return Position.CompareTo(other.Position);
        }
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup] // Managed object pool; safe to reuse between Play mode sessions.
#endif
    internal sealed class MotionSequenceSource : ILinkedPoolNode<MotionSequenceSource>
    {
        static LinkedPool<MotionSequenceSource> pool;

        public static MotionSequenceSource Rent()
        {
            if (!pool.TryPop(out var result)) result = new();
            return result;
        }

        public static void Return(MotionSequenceSource source)
        {
            if (source.itemBuffer != null)
            {
                ArrayPool<MotionSequenceItem>.Shared.Return(source.itemBuffer);
                source.itemBuffer = null;
            }

            source.itemCount = default;
            source.duration = default;
            source.time = default;
            source.firstActiveIndex = default;
            source.isInitialized = default;

            pool.TryPush(source);
        }

        public void Initialize(MotionHandle handle, MotionSequenceItem[] itemBuffer, int itemCount, double duration)
        {
            this.handle = handle;
            this.itemCount = itemCount;
            this.itemBuffer = itemBuffer;
            this.duration = duration;
            this.time = 0;
            this.firstActiveIndex = 0;
            this.isInitialized = false;

            if (itemBuffer != null && itemCount > 1 && !IsSorted(itemBuffer, itemCount))
            {
                Array.Sort(itemBuffer, 0, itemCount);
            }
        }

        static bool IsSorted(MotionSequenceItem[] buffer, int count)
        {
            for (int i = 1; i < count; i++)
            {
                if (buffer[i].Position < buffer[i - 1].Position) return false;
            }
            return true;
        }

        MotionSequenceSource()
        {
            onCompleteDelegate = OnComplete;
            onCancelDelegate = OnCancel;
        }

        readonly Action onCompleteDelegate;
        readonly Action onCancelDelegate;
        MotionSequenceSource next;

        MotionHandle handle;
        MotionSequenceItem[] itemBuffer;
        int itemCount;
        int firstActiveIndex;
        bool isInitialized;
        double duration;
        double time;

        public ref MotionSequenceSource NextNode => ref next;

        public Action OnCompleteDelegate => onCompleteDelegate;
        public Action OnCancelDelegate => onCancelDelegate;

        public ReadOnlySpan<MotionSequenceItem> Items => itemBuffer.AsSpan(0, itemCount);

        public double Time
        {
            get => time;
            set
            {
                var prevTime = time;
                if (isInitialized && value >= prevTime)
                {
                    if (value == prevTime) return;
                    time = value;

                    var buffer = itemBuffer;
                    var count = itemCount;
                    if (buffer == null || count == 0) return;

                    var startIdx = firstActiveIndex;
                    for (int i = startIdx; i < count; i++)
                    {
                        ref var item = ref buffer[i];
                        if (item.Position > value) break;

                        if (item.EndPosition >= prevTime)
                        {
                            MotionManager.SetTime(item.Handle, value - item.Position, false);
                        }
                        else if (i == startIdx)
                        {
                            startIdx++;
                        }
                    }

                    firstActiveIndex = startIdx;
                    return;
                }

                SetTimeFull(value);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void SetTimeFull(double value)
        {
            time = value;
            isInitialized = true;
            firstActiveIndex = 0;

            var buffer = itemBuffer;
            var count = itemCount;
            if (buffer == null || count == 0) return;

            var index = count - 1;
            while (index >= 0)
            {
                ref var item = ref buffer[index];
                if (item.Position < value) break;
                MotionManager.SetTime(item.Handle, value - item.Position, false);
                index--;
            }

            for (int i = 0; i <= index; i++)
            {
                ref var item = ref buffer[i];
                MotionManager.SetTime(item.Handle, value - item.Position, false);
            }
        }

        public double Duration => duration;

        void OnComplete()
        {
            if (!handle.IsValid()) return;
            if (MotionManager.GetDataRef(handle, false).State.IsPreserved) return;

            foreach (var item in Items)
            {
                MotionManager.Cancel(item.Handle, false);
            }

            Return(this);
        }

        void OnCancel()
        {
            foreach (var item in Items)
            {
                MotionManager.Cancel(item.Handle, false);
            }

            Return(this);
        }
    }
}