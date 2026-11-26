using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;

namespace LitMotion
{
    internal static class VibrationHelper
    {
        const float InvTwoPi = 1f / (2f * math.PI);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EvaluateStrength(in float strength, in int frequency, in float dampingRatio, in float t, out float result)
        {
            if (t == 1f || t == 0f)
            {
                result = 0f;
                return;
            }
            float angularFrequency = (frequency * t - 0.5f) * math.PI;
            float dampingFactor = dampingRatio * frequency * InvTwoPi;
            result = strength * (math.exp(-dampingFactor * t) * math.cos(angularFrequency));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EvaluateStrength(in Vector2 strength, in int frequency, in float dampingRatio, in float t, out Vector2 result)
        {
            if (t == 1f || t == 0f)
            {
                result = Vector2.zero;
                return;
            }
            float angularFrequency = (frequency * t - 0.5f) * math.PI;
            float dampingFactor = dampingRatio * frequency * InvTwoPi;
            float factor = math.exp(-dampingFactor * t) * math.cos(angularFrequency);
            result = new Vector2(strength.x * factor, strength.y * factor);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void EvaluateStrength(in Vector3 strength, in int frequency, in float dampingRatio, in float t, out Vector3 result)
        {
            if (t == 1f || t == 0f)
            {
                result = Vector3.zero;
                return;
            }
            float angularFrequency = (frequency * t - 0.5f) * math.PI;
            float dampingFactor = dampingRatio * frequency * InvTwoPi;
            float factor = math.exp(-dampingFactor * t) * math.cos(angularFrequency);
            result = new Vector3(strength.x * factor, strength.y * factor, strength.z * factor);
        }
    }
}
