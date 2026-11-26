// Unity 7 also diagnoses directives in inactive branches. Suppress only this
// legacy guard so older Unity keeps its original development-build behavior.
#pragma warning disable UAC0009
#if UNITY_7000_0_OR_NEWER
#if UNITY_ENABLE_CHECKS || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#elif DEVELOPMENT_BUILD || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#pragma warning restore UAC0009

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;
using Unity.IL2CPP.CompilerServices;
using UnityEngine;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup]
#endif
    internal static class FastCallbackSentinels
    {
        public static readonly object NoState = new();
        public static readonly object MultiState = new();
    }

    internal static class TransformBindTarget
    {
        public const byte None = 0;
        public const byte Position = 1;
        public const byte LocalPosition = 2;
        public const byte LocalScale = 3;
        public const byte Rotation = 4;
        public const byte LocalRotation = 5;
    }

    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static unsafe class MotionCallbackInvoke
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvokeTransform<TValue>(object state, byte bindTarget, in TValue value)
            where TValue : unmanaged
        {
            var tr = UnsafeUtility.As<object, Transform>(ref state);
            fixed (TValue* pVal = &value)
            {
                switch (bindTarget)
                {
                    case TransformBindTarget.Position:
                        tr.position = *(Vector3*)pVal;
                        return;
                    case TransformBindTarget.LocalPosition:
                        tr.localPosition = *(Vector3*)pVal;
                        return;
                    case TransformBindTarget.LocalScale:
                        tr.localScale = *(Vector3*)pVal;
                        return;
                    case TransformBindTarget.Rotation:
                        tr.rotation = *(Quaternion*)pVal;
                        return;
                    case TransformBindTarget.LocalRotation:
                        tr.localRotation = *(Quaternion*)pVal;
                        return;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void InvokeGeneral<TValue>(
            object action,
            object state,
            byte bindTarget,
            in TValue value,
            ManagedMotionData[] coldArray,
            int index)
            where TValue : unmanaged
        {
            if (bindTarget != 0)
            {
                InvokeTransform(state, bindTarget, in value);
                return;
            }
            if (action == null) return;

            if (state != FastCallbackSentinels.NoState)
            {
                if (state != FastCallbackSentinels.MultiState)
                {
                    UnsafeUtility.As<object, Action<TValue, object>>(ref action)(value, state);
                }
                else
                {
                    coldArray[index].InvokeMultiState(action, in value);
                }
            }
            else
            {
                UnsafeUtility.As<object, Action<TValue>>(ref action)(value);
            }
        }
    }

    /// <summary>
    /// A structure that holds motion managed data.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public unsafe struct ManagedMotionData
    {
        public bool CancelOnError;
        public bool SkipValuesDuringDelay;
        public byte StateCount;
        public object State0;
        public object State1;
        public object State2;
        public object UpdateAction;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;

#if LITMOTION_DEBUG
        public string DebugName;
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateUnsafe<TValue>(in TValue value) where TValue : unmanaged
        {
            var action = UpdateAction;
            if (action != null) InvokeUpdateAction(action, in value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void InvokeUpdateAction<TValue>(object action, in TValue value) where TValue : unmanaged
        {
            var stateCount = StateCount;
            if (stateCount == 1)
            {
                UnsafeUtility.As<object, Action<TValue, object>>(ref action)(value, State0);
            }
            else if (stateCount == 0)
            {
                UnsafeUtility.As<object, Action<TValue>>(ref action)(value);
            }
            else
            {
                InvokeMultiState(action, in value);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal readonly void InvokeMultiState<TValue>(object action, in TValue value) where TValue : unmanaged
        {
            var stateCount = StateCount;
            if (stateCount == 2)
            {
                UnsafeUtility.As<object, Action<TValue, object, object>>(ref action)(value, State0, State1);
            }
            else if (stateCount == 3)
            {
                UnsafeUtility.As<object, Action<TValue, object, object, object>>(ref action)(value, State0, State1, State2);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnCancel()
        {
            var action = OnCancelAction;
            if (action != null) InvokeActionSafe(action);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnComplete()
        {
            var action = OnCompleteAction;
            if (action != null) InvokeActionSafe(action);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnLoopComplete(int completedLoops)
        {
            var action = OnLoopCompleteAction;
            if (action != null) InvokeLoopActionSafe(action, completedLoops);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void InvokeActionSafe(Action action)
        {
            try
            {
                action.Invoke();
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void InvokeLoopActionSafe(Action<int> action, int completedLoops)
        {
            try
            {
                action.Invoke(completedLoops);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }
    }
}
