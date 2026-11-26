using System;
using System.Runtime.CompilerServices;
using Unity.IL2CPP.CompilerServices;

namespace LitMotion
{
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal sealed class SparseSetCore
    {
        public struct Slot : IEquatable<Slot>
        {
            public int Next;
            public int DenseIndex;
            public int Version;

            public readonly bool Equals(Slot other)
            {
                return other.Next == Next && other.DenseIndex == DenseIndex && other.Version == Version;
            }

            public override readonly bool Equals(object obj)
            {
                return obj is Slot entry && Equals(entry);
            }

            public override readonly int GetHashCode()
            {
                return HashCode.Combine(Next, DenseIndex, Version);
            }
        }

        Slot[] slots;
        int freeSlot = -1;
        int nextUnused;

        public int Capacity => slots.Length;

        public SparseSetCore(int initialCapacity = 32)
        {
            slots = new Slot[initialCapacity];
        }

        public void EnsureCapacity(int capacity)
        {
            if (slots == null)
            {
                slots = new Slot[capacity];
                return;
            }

            var prevLength = slots.Length;
            if (prevLength >= capacity) return;

            var newLength = prevLength;
            while (newLength < capacity)
            {
                newLength *= 2;
            }

            Array.Resize(ref slots, newLength);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            Array.Resize(ref slots, slots.Length * 2);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SparseIndex Alloc(int denseIndex)
        {
            var free = freeSlot;
            if (free >= 0)
            {
                ref var recycled = ref slots[free];
                freeSlot = recycled.Next;
                recycled.DenseIndex = denseIndex;
                return new SparseIndex(free, recycled.Version);
            }

            var idx = nextUnused;
            if ((uint)idx >= (uint)slots.Length)
            {
                Grow();
            }

            nextUnused = idx + 1;
            ref var slot = ref slots[idx];
            slot.DenseIndex = denseIndex;
            slot.Version = 1;
            return new SparseIndex(idx, 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Free(SparseIndex sparseIndex)
        {
            var idx = sparseIndex.Index;
            ref var slot = ref slots[idx];
            slot.Next = freeSlot;
            slot.DenseIndex = -1;
            var nextVer = slot.Version + 1;
            slot.Version = nextVer > 0 ? nextVer : 1;
            freeSlot = idx;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void FreeBatch(SparseIndex[] lookup, int count)
        {
            var arr = slots;
            int free = freeSlot;
            for (int i = 0; i < count; i++)
            {
                var si = lookup[i];
                if (si.Version != 0)
                {
                    int idx = si.Index;
                    ref var slot = ref arr[idx];
                    slot.Next = free;
                    slot.DenseIndex = -1;
                    int nextVer = slot.Version + 1;
                    slot.Version = nextVer > 0 ? nextVer : 1;
                    free = idx;
                }
            }
            freeSlot = free;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref Slot GetSlotRefUnchecked(int index)
        {
            return ref slots[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            if (nextUnused > 0)
            {
                slots.AsSpan(0, nextUnused).Clear();
                nextUnused = 0;
            }
            freeSlot = -1;
        }
    }
}
