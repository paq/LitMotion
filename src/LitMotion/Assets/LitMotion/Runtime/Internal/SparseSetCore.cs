using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.IL2CPP.CompilerServices;

namespace LitMotion
{
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal unsafe sealed class SparseSetCore : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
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

        Slot* slotsPtr;
        int capacity;
        int freeSlot = -1;
        int nextUnused;

        public int Capacity => capacity;
        public int NextUnused => nextUnused;

        public SparseSetCore(int initialCapacity = 256)
        {
            slotsPtr = (Slot*)UnsafeUtility.Malloc((long)initialCapacity * sizeof(Slot), 16, Allocator.Persistent);
            capacity = initialCapacity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsIndexInRange(int index)
        {
            return (uint)index < (uint)nextUnused;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnsureCapacity(int minCapacity)
        {
            if (minCapacity <= capacity && slotsPtr != null) return;

            int newCap = capacity > 0 ? capacity : 256;
            while (newCap < minCapacity)
            {
                newCap = newCap < 65536 ? newCap * 4 : newCap * 2;
            }

            var newPtr = (Slot*)UnsafeUtility.Malloc((long)newCap * sizeof(Slot), 16, Allocator.Persistent);
            if (nextUnused > 0 && slotsPtr != null)
            {
                UnsafeUtility.MemCpy(newPtr, slotsPtr, (long)nextUnused * sizeof(Slot));
            }
            if (slotsPtr != null)
            {
                UnsafeUtility.Free(slotsPtr, Allocator.Persistent);
            }
            slotsPtr = newPtr;
            capacity = newCap;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Grow()
        {
            EnsureCapacity(capacity + 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SparseIndex Alloc(int denseIndex)
        {
            var free = freeSlot;
            if (free >= 0)
            {
                Slot* recycled = slotsPtr + free;
                freeSlot = recycled->Next;
                recycled->DenseIndex = denseIndex;
                return new SparseIndex(free, recycled->Version);
            }

            var idx = nextUnused;
            if ((uint)idx >= (uint)capacity)
            {
                Grow();
            }

            nextUnused = idx + 1;
            Slot* slot = slotsPtr + idx;
            slot->DenseIndex = denseIndex;
            slot->Version = 1;
            return new SparseIndex(idx, 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Free(SparseIndex sparseIndex)
        {
            var idx = sparseIndex.Index;
            Slot* slot = slotsPtr + idx;
            slot->Next = freeSlot;
            slot->DenseIndex = -1;
            var nextVer = slot->Version + 1;
            slot->Version = nextVer > 0 ? nextVer : 1;
            freeSlot = idx;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void FreeBatch(SparseIndex* lookupPtr, int count)
        {
            var arr = slotsPtr;
            int free = freeSlot;
            for (int i = 0; i < count; i++)
            {
                var si = lookupPtr[i];
                if (si.Version != 0)
                {
                    int idx = si.Index;
                    Slot* slot = arr + idx;
                    slot->Next = free;
                    slot->DenseIndex = -1;
                    int nextVer = slot->Version + 1;
                    slot->Version = nextVer > 0 ? nextVer : 1;
                    free = idx;
                }
            }
            freeSlot = free;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref Slot GetSlotRefUnchecked(int index)
        {
            return ref slotsPtr[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Reset()
        {
            nextUnused = 0;
            freeSlot = -1;
        }

        public void Dispose()
        {
            if (slotsPtr != null)
            {
                UnsafeUtility.Free(slotsPtr, Allocator.Persistent);
                slotsPtr = null;
                capacity = 0;
                nextUnused = 0;
                freeSlot = -1;
            }
        }
    }
}
