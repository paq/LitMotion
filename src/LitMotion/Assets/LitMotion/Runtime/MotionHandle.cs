using System;

namespace LitMotion
{
    /// <summary>
    /// An identifier that represents a specific motion entity.
    /// </summary>
    public struct MotionHandle : IEquatable<MotionHandle>
    {
        /// <summary>
        /// Represents an empty MotionHandle. This is the same as default(MotionHandle).
        /// </summary>
        public static readonly MotionHandle None = default;

        /// <summary>
        /// The ID of motion storage.
        /// </summary>
        public int StorageId;

        /// <summary>
        /// The ID of motion entity.
        /// </summary>
        public int Index;

        /// <summary>
        /// The generational version of motion entity.
        /// </summary>
        public int Version;

        /// <summary>
        /// Motion time
        /// </summary>
        public readonly double Time
        {
            get
            {
                return MotionManager.GetTime(this);
            }
            set
            {
                MotionManager.SetTime(this, value);
            }
        }

        /// <summary>
        /// The delay of the motion
        /// </summary>
        public readonly float Delay
        {
            get
            {
                return MotionManager.GetDelay(this);
            }
        }

        /// <summary>
        /// The duration of the motion
        /// </summary>
        public readonly float Duration
        {
            get
            {
                return MotionManager.GetDuration(this);
            }
        }

        /// <summary>
        /// The total duration of the motion
        /// </summary>
        public readonly double TotalDuration
        {
            get
            {
                return MotionManager.GetTotalDuration(this);
            }
        }

        /// <summary>
        /// The number of loops
        /// </summary>
        public readonly int Loops
        {
            get
            {
                return MotionManager.GetLoops(this);
            }
        }

        /// <summary>
        /// The number of loops completed
        /// </summary>
        public readonly int CompletedLoops
        {
            get
            {
                return MotionManager.GetCompletedLoops(this);
            }
        }

        /// <summary>
        /// Motion playback speed.
        /// </summary>
        public readonly float PlaybackSpeed
        {
            get
            {
                return MotionManager.GetPlaybackSpeed(this);
            }
            set
            {
                MotionManager.SetPlaybackSpeed(this, value);
            }
        }

        public override readonly string ToString()
        {
            return $"MotionHandle`{StorageId} ({Index}:{Version})";
        }

        public readonly bool Equals(MotionHandle other)
        {
            return Index == other.Index && Version == other.Version && StorageId == other.StorageId;
        }

        public override readonly bool Equals(object obj)
        {
            if (obj is MotionHandle handle) return Equals(handle);
            return false;
        }

        public override readonly int GetHashCode()
        {
            return HashCode.Combine(Index, Version, StorageId);
        }

        public static bool operator ==(MotionHandle a, MotionHandle b)
        {
            return a.Equals(b);
        }

        public static bool operator !=(MotionHandle a, MotionHandle b)
        {
            return !(a == b);
        }
    }
}