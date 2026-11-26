using System;
using System.Runtime.CompilerServices;
using Unity.IL2CPP.CompilerServices;

namespace Unity.IL2CPP.CompilerServices
{
    internal enum Option
    {
        NullChecks = 1,
        ArrayBoundsChecks = 2,
        DivideByZeroChecks = 3,
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
    internal sealed class Il2CppSetOptionAttribute : Attribute
    {
        public Option Option { get; }
        public object Value { get; }

        public Il2CppSetOptionAttribute(Option option, object value)
        {
            Option = option;
            Value = value;
        }
    }
}

namespace LitMotion
{
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static class ArrayHelper
    {
        const int ArrayMaxSize = 0x7FFFFFC7;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EnsureCapacity<T>(ref T[] array, int minimumCapacity)
        {
            if (array != null && array.Length >= minimumCapacity) return;
            EnsureCapacitySlow(ref array, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void EnsureCapacitySlow<T>(ref T[] array, int minimumCapacity)
        {
            if (array == null)
            {
                array = new T[minimumCapacity];
            }
            else
            {
                var l = array.Length;
                if (l == 0) l = 1;
                while (l < minimumCapacity)
                {
                    l *= 2;
                }

                Array.Resize(ref array, l);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EnsureBufferCapacity(ref char[] buffer, int minimumCapacity)
        {
            if (buffer != null && minimumCapacity <= buffer.Length) return;
            EnsureBufferCapacitySlow(ref buffer, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void EnsureBufferCapacitySlow(ref char[] buffer, int minimumCapacity)
        {
            if (buffer == null)
            {
                Error.ArgumentNull(nameof(buffer));
            }

            var current = buffer.Length;
            if (minimumCapacity > current)
            {
                int num = minimumCapacity;
                if (num < 256)
                {
                    FastResize(ref buffer, 256);
                    return;
                }

                if (current == ArrayMaxSize)
                {
                    Error.MaxArraySizeReached();
                }

                var newSize = unchecked(current * 2);
                if (newSize < 0)
                {
                    num = ArrayMaxSize;
                }
                else if (num < newSize)
                {
                    num = newSize;
                }

                FastResize(ref buffer, num);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void FastResize(ref char[] array, int newSize)
        {
            if (newSize < 0) Error.ArgumentOutOfRange(nameof(newSize));

            char[] array2 = array;
            if (array2 == null)
            {
                array = new char[newSize];
                return;
            }

            if (array2.Length != newSize)
            {
                char[] array3 = new char[newSize];
                Buffer.BlockCopy(array2, 0, array3, 0, ((array2.Length > newSize) ? newSize : array2.Length) * sizeof(char));
                array = array3;
            }
        }
    }
}