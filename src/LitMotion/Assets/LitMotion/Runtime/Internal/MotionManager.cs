using System;
using System.Runtime.CompilerServices;
using LitMotion.Collections;
using Unity.IL2CPP.CompilerServices;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    [Il2CppSetOption(Option.NullChecks, false)]
    [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
    internal static partial class MotionManager
    {
        static FastListCore<MotionStorageBase> list;

        internal static byte BatchChecking;
        internal static byte BatchDirty;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void MarkBatchDirty()
        {
            if (BatchChecking != 0) BatchDirty = 1;
        }

        public static int MotionTypeCount { get; private set; }

        public static void Register<TValue, TOptions, TAdapter>(MotionStorage<TValue, TOptions, TAdapter> storage)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            list.Add(storage);
            MotionTypeCount++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double GetTime(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetTime(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetDelay(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetDelay(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetDuration(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetDuration(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double GetTotalDuration(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetTotalDuration(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetLoops(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetLoops(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetCompletedLoops(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetCompletedLoops(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float GetPlaybackSpeed(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetPlaybackSpeed(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetPlaybackSpeed(MotionHandle handle, float value)
        {
            CheckTypeId(handle);
            list[handle.StorageId].SetPlaybackSpeed(handle, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Preserve(MotionHandle handle)
        {
            CheckTypeId(handle);
            list[handle.StorageId].Preserve(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPreserved(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].IsPreserved(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            return ref list[handle.StorageId].GetManagedDataRef(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetDebugInfo(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Complete(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].Complete(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryComplete(MotionHandle handle, bool checkIsInSequence = true)
        {
            var storageId = handle.StorageId;
            if ((uint)storageId >= (uint)MotionTypeCount) return false;
            return list[storageId].TryComplete(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Cancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].Cancel(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryCancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            var storageId = handle.StorageId;
            if ((uint)storageId >= (uint)MotionTypeCount) return false;
            return list[storageId].TryCancel(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsValid(MotionHandle handle)
        {
            var storageId = handle.StorageId;
            if ((uint)storageId >= (uint)MotionTypeCount) return false;
            return list[storageId].IsValid(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsActive(MotionHandle handle)
        {
            var storageId = handle.StorageId;
            if ((uint)storageId >= (uint)MotionTypeCount) return false;
            return list[storageId].IsActive(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPlaying(MotionHandle handle)
        {
            var storageId = handle.StorageId;
            if ((uint)storageId >= (uint)MotionTypeCount) return false;
            return list[storageId].IsPlaying(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].SetTime(handle, time, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void AddToSequence(MotionHandle handle, out double motionDuration)
        {
            CheckTypeId(handle);
            list[handle.StorageId].AddToSequence(handle, out motionDuration);
        }

        // For MotionTracker
        public static (Type ValueType, Type OptionsType, Type AdapterType) GetMotionType(MotionHandle handle)
        {
            CheckTypeId(handle);
            var storageType = list[handle.StorageId].GetType();
            var valueType = storageType.GenericTypeArguments[0];
            var optionsType = storageType.GenericTypeArguments[1];
            var adapterType = storageType.GenericTypeArguments[2];
            return (valueType, optionsType, adapterType);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CheckTypeId(in MotionHandle handle)
        {
            if ((uint)handle.StorageId >= (uint)MotionTypeCount)
            {
                Error.InvalidMotionTypeId();
            }
        }
    }
}
