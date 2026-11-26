using System.Runtime.CompilerServices;

namespace LitMotion
{
    internal static class Utf16StringHelper
    {
        public static void WriteInt32(ref char[] buffer, ref int bufferOffset, int value)
        {
            bool negative = value < 0;
            uint uval = negative ? unchecked((uint)(-value)) : (uint)value;

            if (!negative && uval < 10)
            {
                ArrayHelper.EnsureBufferCapacity(ref buffer, bufferOffset + 1);
                buffer[bufferOffset++] = (char)('0' + uval);
                return;
            }

            int digits = CountDigitsUInt32(uval);
            int start = bufferOffset;
            int end = start + digits + (negative ? 1 : 0);
            ArrayHelper.EnsureBufferCapacity(ref buffer, end);

            if (negative)
            {
                buffer[start++] = '-';
            }

            int pos = end - 1;
            while (uval >= 10)
            {
                uint q = uval / 10;
                buffer[pos--] = (char)('0' + (uval - q * 10));
                uval = q;
            }
            buffer[start] = (char)('0' + uval);
            bufferOffset = end;
        }

        public static void WriteInt64(ref char[] buffer, ref int bufferOffset, long value)
        {
            if (value >= int.MinValue && value <= int.MaxValue)
            {
                WriteInt32(ref buffer, ref bufferOffset, (int)value);
                return;
            }

            WriteInt64Large(ref buffer, ref bufferOffset, value);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteInt64Large(ref char[] buffer, ref int bufferOffset, long value)
        {
            bool negative = value < 0;
            ulong uval = negative ? unchecked((ulong)(-value)) : (ulong)value;

            int digits = CountDigitsUInt64(uval);
            int start = bufferOffset;
            int end = start + digits + (negative ? 1 : 0);
            ArrayHelper.EnsureBufferCapacity(ref buffer, end);

            if (negative)
            {
                buffer[start++] = '-';
            }

            int pos = end - 1;
            while (uval > uint.MaxValue)
            {
                ulong q = uval / 10;
                buffer[pos--] = (char)('0' + (uint)(uval - q * 10));
                uval = q;
            }

            uint u32 = (uint)uval;
            while (u32 >= 10)
            {
                uint q = u32 / 10;
                buffer[pos--] = (char)('0' + (u32 - q * 10));
                u32 = q;
            }
            buffer[start] = (char)('0' + u32);
            bufferOffset = end;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int CountDigitsUInt32(uint value)
        {
            if (value < 10000)
            {
                if (value < 100) return value < 10 ? 1 : 2;
                return value < 1000 ? 3 : 4;
            }
            if (value < 100000000)
            {
                if (value < 1000000) return value < 100000 ? 5 : 6;
                return value < 10000000 ? 7 : 8;
            }
            return value < 1000000000 ? 9 : 10;
        }

        static int CountDigitsUInt64(ulong value)
        {
            int digits = 1;
            while (value >= 10000)
            {
                value /= 10000;
                digits += 4;
            }
            if (value >= 100)
            {
                return digits + (value >= 1000 ? 3 : 2);
            }
            return digits + (value >= 10 ? 1 : 0);
        }
    }
}