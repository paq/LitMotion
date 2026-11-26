using System;
using System.Runtime.CompilerServices;

namespace LitMotion
{
    internal static class Error
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void IsNull<T>(T target)
        {
            if (target == null) ThrowTargetNull();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowTargetNull()
        {
            throw new ArgumentNullException("target");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Format()
        {
            throw new FormatException("Input string was not in a correct format.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Argument(string message)
        {
            throw new ArgumentException(message);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ArgumentNull(string message)
        {
            throw new ArgumentNullException(message);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ArgumentOutOfRange(string paramName)
        {
            throw new ArgumentOutOfRangeException(paramName);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void IndexOutOfRange()
        {
            throw new IndexOutOfRangeException();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MaxArraySizeReached()
        {
            throw new InvalidOperationException("char[] size reached maximum size of array(0x7FFFFFC7).");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MotionNotExists()
        {
            throw new InvalidOperationException("Motion has been destroyed or no longer exists.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MotionHasBeenCanceledOrCompleted()
        {
            throw new InvalidOperationException("Motion has already been canceled or completed.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MotionIsInSequence()
        {
            throw new InvalidOperationException("Cannot access the motion in sequence.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MotionBuilderNotInitialized()
        {
            throw new InvalidOperationException("MotionBuilder is either not initialized or has already run a Build (or Bind).");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InvalidEaseType()
        {
            throw new ArgumentException("Ease.CustomAnimationCurve cannot be specified directly.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InvalidScrambleMode()
        {
            throw new ArgumentException("ScrambleMode.Custom cannot be specified explicitly. Use WithScrambleMode(FixedString64Bytes) instead.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void MotionSequenceBuilderDisposed()
        {
            throw new InvalidOperationException("MotionSequenuceBuilder is either not initialized or has already run.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InvalidMotionTypeId()
        {
            throw new ArgumentException("Invalid type id.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void InfiniteLoopComplete()
        {
            throw new InvalidOperationException("Complete was ignored because it is not possible to complete a motion that loops infinitely. If you want to end the motion, call Cancel() instead.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SequenceMotionNotScheduled()
        {
            throw new ArgumentException("Cannot add a running motion to a sequence.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SequenceMotionInfiniteDuration()
        {
            throw new ArgumentException("Cannot add an infinitely looping motion to a sequence.");
        }
    }
}
