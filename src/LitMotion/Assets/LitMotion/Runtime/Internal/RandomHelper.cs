using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace LitMotion
{
    internal static class RandomHelper
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float NextFloat(uint seed, double time, float min, float max)
        {
            return Create(seed, time).NextFloat(min, max);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float2 NextFloat2(uint seed, double time, in float2 min, in float2 max)
        {
            return Create(seed, time).NextFloat2(min, max);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float3 NextFloat3(uint seed, double time, in float3 min, in float3 max)
        {
            return Create(seed, time).NextFloat3(min, max);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint GetHash(uint seed, double time)
        {
            ulong bits = math.asulong(time);
            uint h = math.hash(new uint3(seed, (uint)bits, (uint)(bits >> 32)));
            return h == 0u ? 1u : h;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Unity.Mathematics.Random Create(uint seed, double time)
        {
            return new Unity.Mathematics.Random(GetHash(seed, time));
        }
    }
}