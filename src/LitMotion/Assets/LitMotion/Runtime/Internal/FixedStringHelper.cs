using System.Runtime.CompilerServices;
using Unity.Collections.LowLevel.Unsafe;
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
        static void CopyBytesFast(byte* dst, byte* src, int len)
        {
            int i = 0;
            while (i + 16 <= len)
            {
                *(ulong*)(dst + i) = *(ulong*)(src + i);
                *(ulong*)(dst + i + 8) = *(ulong*)(src + i + 8);
                i += 16;
            }
            if (i + 8 <= len)
            {
                *(ulong*)(dst + i) = *(ulong*)(src + i);
                i += 8;
            }
            if (i + 4 <= len)
            {
                *(uint*)(dst + i) = *(uint*)(src + i);
                i += 4;
            }
            while (i < len)
            {
                dst[i] = src[i];
                i++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int FillTextAsciiCore(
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
            int capacity)
        {
            int length = math.max(startByteLen, endByteLen);
            int currentTextLength = (int)math.round(length * t);
            int outPos = 0;

            int copyEnd = math.min(math.min(currentTextLength, endByteLen), capacity);
            if (copyEnd > 0)
            {
                CopyBytesFast(dstPtr, endPtr, copyEnd);
                outPos = copyEnd;
            }

            if (startByteLen > currentTextLength)
            {
                int copyStart = math.min(startByteLen - currentTextLength, capacity - outPos);
                if (copyStart > 0)
                {
                    CopyBytesFast(dstPtr + outPos, startPtr + currentTextLength, copyStart);
                    outPos += copyStart;
                }
            }

            int scrambleCount = math.min(length - currentTextLength, capacity - outPos);
            if (scrambleMode != ScrambleMode.None && scrambleCount > 0)
            {
                if (randomState.state == 0) randomState.InitState();

                if (scrambleMode is ScrambleMode.Uppercase or ScrambleMode.Lowercase)
                {
                    ulong baseMask64 = scrambleMode == ScrambleMode.Uppercase ? ((ulong)'A' * 0x0101010101010101UL) : ((ulong)'a' * 0x0101010101010101UL);
                    uint baseMask32 = (uint)baseMask64;
                    byte baseByte = (byte)baseMask64;

                    while (scrambleCount >= 8)
                    {
                        uint r0 = randomState.NextUInt();
                        ulong u = (ulong)r0 | ((ulong)(r0 * 0x85EBCA6Bu + 0xC2B2AE35u) << 32);
                        ulong even = u & 0x00FF00FF00FF00FFUL;
                        ulong odd = (u >> 8) & 0x00FF00FF00FF00FFUL;
                        *(ulong*)(dstPtr + outPos) = baseMask64 + (((even * 26UL) >> 8) & 0x00FF00FF00FF00FFUL) + ((odd * 26UL) & 0xFF00FF00FF00FF00UL);
                        outPos += 8;
                        scrambleCount -= 8;
                    }
                    if (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint even = u & 0x00FF00FFu;
                        uint odd = (u >> 8) & 0x00FF00FFu;
                        *(uint*)(dstPtr + outPos) = baseMask32 + (((even * 26u) >> 8) & 0x00FF00FFu) + ((odd * 26u) & 0xFF00FF00u);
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
                    const ulong baseMask64 = (ulong)'0' * 0x0101010101010101UL;
                    const uint baseMask32 = (uint)'0' * 0x01010101u;
                    while (scrambleCount >= 8)
                    {
                        uint r0 = randomState.NextUInt();
                        ulong u = (ulong)r0 | ((ulong)(r0 * 0x85EBCA6Bu + 0xC2B2AE35u) << 32);
                        ulong even = u & 0x00FF00FF00FF00FFUL;
                        ulong odd = (u >> 8) & 0x00FF00FF00FF00FFUL;
                        *(ulong*)(dstPtr + outPos) = baseMask64 + (((even * 10UL) >> 8) & 0x00FF00FF00FF00FFUL) + ((odd * 10UL) & 0xFF00FF00FF00FF00UL);
                        outPos += 8;
                        scrambleCount -= 8;
                    }
                    if (scrambleCount >= 4)
                    {
                        uint u = randomState.NextUInt();
                        uint even = u & 0x00FF00FFu;
                        uint odd = (u >> 8) & 0x00FF00FFu;
                        *(uint*)(dstPtr + outPos) = baseMask32 + (((even * 10u) >> 8) & 0x00FF00FFu) + ((odd * 10u) & 0xFF00FF00u);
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

            return outPos;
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

            outLength = FillTextAsciiCore(startPtr, startByteLen, endPtr, endByteLen, t, scrambleMode, ref randomState, customPtr, customByteLen, dstPtr, capacity);
            return true;
        }
    }
}
