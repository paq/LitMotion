using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LitMotion
{
    internal unsafe static partial class FixedStringHelper
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static byte GetScrambleByte(ScrambleMode scrambleMode, ref Random random)
        {
            switch (scrambleMode)
            {
                case ScrambleMode.Uppercase:
                    return (byte)('A' + random.NextInt(0, 26));
                case ScrambleMode.Lowercase:
                    return (byte)('a' + random.NextInt(0, 26));
                case ScrambleMode.Numerals:
                    return (byte)('0' + random.NextInt(0, 10));
                case ScrambleMode.All:
                    int r = random.NextInt(0, 62);
                    if (r < 26) return (byte)('a' + r);
                    if (r < 52) return (byte)('A' + (r - 26));
                    return (byte)('0' + (r - 52));
                default:
                    return 0;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static char GetScrambleChar(ScrambleMode scrambleMode, ref Random random)
        {
            return (char)GetScrambleByte(scrambleMode, ref random);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint MapAllByte(uint b)
        {
            uint r = (b * 62u) >> 8;
            if (r < 26u) return 'a' + r;
            if (r < 52u) return 'A' + (r - 26u);
            return '0' + (r - 52u);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool IsAscii(byte* ptr, int length)
        {
            int i = 0;
            while (i + 8 <= length)
            {
                if ((*(ulong*)(ptr + i) & 0x8080808080808080UL) != 0) return false;
                i += 8;
            }
            while (i < length)
            {
                if ((ptr[i] & 0x80) != 0) return false;
                i++;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool TryFillTextAscii(
            byte* startPtr,
            int startByteLen,
            byte* endPtr,
            int endByteLen,
            float t,
            ScrambleMode scrambleMode,
            ref Random randomState,
            byte* customPtr,
            int customByteLen,
            byte* dstPtr,
            int capacity,
            out int outLength)
        {
            if (!IsAscii(startPtr, startByteLen) || !IsAscii(endPtr, endByteLen))
            {
                outLength = 0;
                return false;
            }

            if (scrambleMode == ScrambleMode.Custom && !IsAscii(customPtr, customByteLen))
            {
                outLength = 0;
                return false;
            }

            int length = math.max(startByteLen, endByteLen);
            int currentTextLength = (int)math.round(length * t);
            int outPos = 0;

            int copyEnd = math.min(math.min(currentTextLength, endByteLen), capacity);
            if (copyEnd > 0)
            {
                Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(dstPtr, endPtr, copyEnd);
                outPos = copyEnd;
            }

            if (startByteLen > currentTextLength)
            {
                int copyStart = math.min(startByteLen - currentTextLength, capacity - outPos);
                if (copyStart > 0)
                {
                    Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(dstPtr + outPos, startPtr + currentTextLength, copyStart);
                    outPos += copyStart;
                }
            }

            int scrambleCount = math.min(length - currentTextLength, capacity - outPos);
            if (scrambleMode != ScrambleMode.None && scrambleCount > 0)
            {
                if (randomState.state == 0) randomState.InitState();

                if (scrambleMode is ScrambleMode.Uppercase or ScrambleMode.Lowercase)
                {
                    uint baseMask = scrambleMode == ScrambleMode.Uppercase ? ((uint)'A' * 0x01010101u) : ((uint)'a' * 0x01010101u);
                    byte baseByte = scrambleMode == ScrambleMode.Uppercase ? (byte)'A' : (byte)'a';
                    while (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint b0 = ((u & 0xFFu) * 26u) >> 8;
                        uint b1 = (((u >> 8) & 0xFFu) * 26u) >> 8;
                        uint b2 = (((u >> 16) & 0xFFu) * 26u) >> 8;
                        uint b3 = ((u >> 24) * 26u) >> 8;
                        *(uint*)(dstPtr + outPos) = baseMask + (b0 | (b1 << 8) | (b2 << 16) | (b3 << 24));
                        outPos += 4;
                        scrambleCount -= 4;
                    }
                    if (scrambleCount > 0)
                    {
                        uint u = randomState.NextUInt();
                        do
                        {
                            dstPtr[outPos++] = (byte)(baseByte + (((u & 0xFFu) * 26u) >> 8));
                            u >>= 8;
                        } while (--scrambleCount > 0);
                    }
                }
                else if (scrambleMode == ScrambleMode.Numerals)
                {
                    const uint baseMask = (uint)'0' * 0x01010101u;
                    while (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint b0 = ((u & 0xFFu) * 10u) >> 8;
                        uint b1 = (((u >> 8) & 0xFFu) * 10u) >> 8;
                        uint b2 = (((u >> 16) & 0xFFu) * 10u) >> 8;
                        uint b3 = ((u >> 24) * 10u) >> 8;
                        *(uint*)(dstPtr + outPos) = baseMask + (b0 | (b1 << 8) | (b2 << 16) | (b3 << 24));
                        outPos += 4;
                        scrambleCount -= 4;
                    }
                    if (scrambleCount > 0)
                    {
                        uint u = randomState.NextUInt();
                        do
                        {
                            dstPtr[outPos++] = (byte)('0' + (((u & 0xFFu) * 10u) >> 8));
                            u >>= 8;
                        } while (--scrambleCount > 0);
                    }
                }
                else if (scrambleMode == ScrambleMode.All)
                {
                    while (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint c0 = MapAllByte(u & 0xFFu);
                        uint c1 = MapAllByte((u >> 8) & 0xFFu);
                        uint c2 = MapAllByte((u >> 16) & 0xFFu);
                        uint c3 = MapAllByte(u >> 24);
                        *(uint*)(dstPtr + outPos) = c0 | (c1 << 8) | (c2 << 16) | (c3 << 24);
                        outPos += 4;
                        scrambleCount -= 4;
                    }
                    if (scrambleCount > 0)
                    {
                        uint u = randomState.NextUInt();
                        do
                        {
                            dstPtr[outPos++] = (byte)MapAllByte(u & 0xFFu);
                            u >>= 8;
                        } while (--scrambleCount > 0);
                    }
                }
                else if (scrambleMode == ScrambleMode.Custom && customByteLen > 0)
                {
                    uint len = (uint)customByteLen;
                    while (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint c0 = customPtr[((u & 0xFFu) * len) >> 8];
                        uint c1 = customPtr[(((u >> 8) & 0xFFu) * len) >> 8];
                        uint c2 = customPtr[(((u >> 16) & 0xFFu) * len) >> 8];
                        uint c3 = customPtr[((u >> 24) * len) >> 8];
                        *(uint*)(dstPtr + outPos) = c0 | (c1 << 8) | (c2 << 16) | (c3 << 24);
                        outPos += 4;
                        scrambleCount -= 4;
                    }
                    if (scrambleCount > 0)
                    {
                        uint u = randomState.NextUInt();
                        do
                        {
                            dstPtr[outPos++] = customPtr[((u & 0xFFu) * len) >> 8];
                            u >>= 8;
                        } while (--scrambleCount > 0);
                    }
                }
            }

            outLength = outPos;
            return true;
        }
    }
}
