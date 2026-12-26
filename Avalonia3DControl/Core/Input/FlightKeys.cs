using System;
using System.Collections.Generic;
using Avalonia.Input;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Core.Input
{
    /// <summary>
    /// The keys that are held to fly, and how far they take the camera. Only the time counts, so the way is the same
    /// for every frame rate and every key repeat.
    /// </summary>
    public sealed class FlightKeys
    {
        /// <summary>Everything with one of these is a shortcut and not a flight.</summary>
        public const KeyModifiers ShortcutModifiers = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;
        public const float FastFactor = 3;
        /// <summary>After a frame that took longer, the camera would jump too far to follow it.</summary>
        public static readonly TimeSpan LongestStep = TimeSpan.FromSeconds(0.25);

        private readonly TimeProvider _time;
        private readonly HashSet<Key> _held = [];
        private bool _isFast;
        private long _countedUntil;
        private Vector3 _way;

        public FlightKeys(TimeProvider? time = null)
        {
            _time = time ?? TimeProvider.System;
        }

        public bool IsFlying => Direction != Vector3.Zero;

        /// <summary>To the right (X), up (Y) and forward (Z), with the length 1. Zero without keys, or when they cancel out.</summary>
        private Vector3 Direction
        {
            get
            {
                var direction = new Vector3(
                    Side(Key.D, Key.Right) - Side(Key.A, Key.Left),
                    Side(Key.E) - Side(Key.Q),
                    Side(Key.W, Key.Up) - Side(Key.S, Key.Down));
                return direction == Vector3.Zero ? direction : direction.Normalized();
            }
        }

        /// <summary>Returns false for a key that does not fly.</summary>
        public bool Press(Key key, KeyModifiers modifiers)
        {
            CountTime();
            _isFast = IsShift(key) || modifiers.HasFlag(KeyModifiers.Shift);
            if (!IsFlightKey(key))
            {
                return false;
            }
            _held.Add(key);
            return true;
        }

        public void Release(Key key, KeyModifiers modifiers)
        {
            CountTime();
            _isFast = !IsShift(key) && modifiers.HasFlag(KeyModifiers.Shift);
            _held.Remove(key);
        }

        public void ReleaseAll()
        {
            CountTime();
            _held.Clear();
        }

        /// <summary>The way since the last call: the seconds of flight to the right, up and forward.</summary>
        public Vector3 TakeWay()
        {
            CountTime();
            var way = _way;
            _way = Vector3.Zero;
            return way;
        }

        private void CountTime()
        {
            var now = _time.GetTimestamp();
            var elapsed = _time.GetElapsedTime(_countedUntil, now);
            _countedUntil = now;
            var seconds = (float)(elapsed < LongestStep ? elapsed : LongestStep).TotalSeconds;
            _way += Direction * seconds * (_isFast ? FastFactor : 1);
        }

        private int Side(params ReadOnlySpan<Key> keys)
        {
            foreach (var key in keys)
            {
                if (_held.Contains(key))
                {
                    return 1;
                }
            }
            return 0;
        }

        private static bool IsShift(Key key) => key is Key.LeftShift or Key.RightShift;

        private static bool IsFlightKey(Key key) =>
            key is Key.W or Key.A or Key.S or Key.D or Key.Q or Key.E or Key.Up or Key.Down or Key.Left or Key.Right;
    }
}
