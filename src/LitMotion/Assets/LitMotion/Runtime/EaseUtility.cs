using System.Runtime.CompilerServices;
using static Unity.Mathematics.math;

namespace LitMotion
{
    /// <summary>
    /// Utility class that provides calculation of easing functions.
    /// </summary>
    public static class EaseUtility
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Evaluate(float t, Ease ease)
        {
            return ease switch
            {
                Ease.Linear => t,
                Ease.InQuad => InQuad(t),
                Ease.OutQuad => OutQuad(t),
                Ease.InOutQuad => InOutQuad(t),
                Ease.InCubic => InCubic(t),
                Ease.OutCubic => OutCubic(t),
                Ease.InOutCubic => InOutCubic(t),
                Ease.InQuart => InQuart(t),
                Ease.OutQuart => OutQuart(t),
                Ease.InOutQuart => InOutQuart(t),
                Ease.InQuint => InQuint(t),
                Ease.OutQuint => OutQuint(t),
                Ease.InOutQuint => InOutQuint(t),
                _ => EvaluateOther(t, ease),
            };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static float EvaluateOther(float t, Ease ease)
        {
            return ease switch
            {
                Ease.InSine => InSine(t),
                Ease.OutSine => OutSine(t),
                Ease.InOutSine => InOutSine(t),
                Ease.InExpo => InExpo(t),
                Ease.OutExpo => OutExpo(t),
                Ease.InOutExpo => InOutExpo(t),
                Ease.InCirc => InCirc(t),
                Ease.OutCirc => OutCirc(t),
                Ease.InOutCirc => InOutCirc(t),
                Ease.InElastic => InElastic(t),
                Ease.OutElastic => OutElastic(t),
                Ease.InOutElastic => InOutElastic(t),
                Ease.InBack => InBack(t),
                Ease.OutBack => OutBack(t),
                Ease.InOutBack => InOutBack(t),
                Ease.InBounce => InBounce(t),
                Ease.OutBounce => OutBounce(t),
                Ease.InOutBounce => InOutBounce(t),
                _ => t,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Linear(float x) => x;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InSine(float x) => 1f - cos(x * (PI * 0.5f));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutSine(float x) => sin(x * (PI * 0.5f));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutSine(float x) => -(cos(PI * x) - 1f) * 0.5f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InQuad(float x) => x * x;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutQuad(float x)
        {
            float u = 1f - x;
            return 1f - u * u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutQuad(float x)
        {
            if (x < 0.5f) return 2f * x * x;
            float u = -2f * x + 2f;
            return 1f - u * u * 0.5f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InCubic(float x) => x * x * x;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutCubic(float x)
        {
            float u = 1f - x;
            return 1f - u * u * u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutCubic(float x)
        {
            if (x < 0.5f) return 4f * x * x * x;
            float u = -2f * x + 2f;
            return 1f - u * u * u * 0.5f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InQuart(float x)
        {
            float x2 = x * x;
            return x2 * x2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutQuart(float x)
        {
            float u = 1f - x;
            float u2 = u * u;
            return 1f - u2 * u2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutQuart(float x)
        {
            if (x < 0.5f)
            {
                float x2 = x * x;
                return 8f * x2 * x2;
            }
            float u = -2f * x + 2f;
            float u2 = u * u;
            return 1f - u2 * u2 * 0.5f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InQuint(float x)
        {
            float x2 = x * x;
            return x2 * x2 * x;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutQuint(float x)
        {
            float u = 1f - x;
            float u2 = u * u;
            return 1f - u2 * u2 * u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutQuint(float x)
        {
            if (x < 0.5f)
            {
                float x2 = x * x;
                return 16f * x2 * x2 * x;
            }
            float u = -2f * x + 2f;
            float u2 = u * u;
            return 1f - u2 * u2 * u * 0.5f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InExpo(float x) => x == 0f ? 0f : exp2(10f * x - 10f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutExpo(float x) => x == 1f ? 1f : 1f - exp2(-10f * x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutExpo(float x)
        {
            return x == 0f ? 0f :
                x == 1f ? 1f :
                x < 0.5f ? exp2(20f * x - 10f) * 0.5f :
                (2f - exp2(-20f * x + 10f)) * 0.5f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InCirc(float x) => 1f - sqrt(1f - x * x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutCirc(float x)
        {
            float u = x - 1f;
            return sqrt(1f - u * u);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutCirc(float x)
        {
            if (x < 0.5f)
            {
                float u = 2f * x;
                return (1f - sqrt(1f - u * u)) * 0.5f;
            }
            else
            {
                float u = -2f * x + 2f;
                return (sqrt(1f - u * u) + 1f) * 0.5f;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InBack(float x)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float x2 = x * x;
            return c3 * x2 * x - c1 * x2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutBack(float x)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float u = x - 1f;
            float u2 = u * u;
            return 1f + c3 * u2 * u + c1 * u2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutBack(float x)
        {
            const float c1 = 1.70158f;
            const float c2 = c1 * 1.525f;

            if (x < 0.5f)
            {
                float u = 2f * x;
                return u * u * ((c2 + 1f) * u - c2) * 0.5f;
            }
            else
            {
                float u = 2f * x - 2f;
                return (u * u * ((c2 + 1f) * u + c2) + 2f) * 0.5f;
            }
        }

        public static float InElastic(float x)
        {
            const float c4 = 2f * PI / 3f;

            return x == 0f ? 0f :
                x == 1f ? 1f :
                -exp2(10f * x - 10f) * sin((x * 10f - 10.75f) * c4);
        }

        public static float OutElastic(float x)
        {
            const float c4 = 2f * PI / 3f;

            return x == 0f ? 0f :
                x == 1f ? 1f :
                exp2(-10f * x) * sin((x * 10f - 0.75f) * c4) + 1f;
        }

        public static float InOutElastic(float x)
        {
            const float c5 = 2f * PI / 4.5f;

            return x == 0f ? 0f :
                x == 1f ? 1f :
                x < 0.5f ?
                -(exp2(20f * x - 10f) * sin((20f * x - 11.125f) * c5)) * 0.5f :
                exp2(-20f * x + 10f) * sin((20f * x - 11.125f) * c5) * 0.5f + 1f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InBounce(float x) => 1f - OutBounce(1f - x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float OutBounce(float x)
        {
            const float n1 = 7.5625f;
            const float d1 = 2.75f;
            float t = x;

            if (t < 1f / d1)
            {
                return n1 * t * t;
            }
            else if (t < 2f / d1)
            {
                t -= 1.5f / d1;
                return n1 * t * t + 0.75f;
            }
            else if (t < 2.5f / d1)
            {
                t -= 2.25f / d1;
                return n1 * t * t + 0.9375f;
            }
            else
            {
                t -= 2.625f / d1;
                return n1 * t * t + 0.984375f;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float InOutBounce(float x)
        {
            return x < 0.5f ?
                (1f - OutBounce(1f - 2f * x)) * 0.5f :
                (1f + OutBounce(2f * x - 1f)) * 0.5f;
        }
    }
}
