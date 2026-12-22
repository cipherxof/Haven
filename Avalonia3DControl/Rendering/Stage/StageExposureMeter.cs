using System;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// Follows the brightness of the picture, as the eye does. The game measures the mean and the largest brightness of
    /// every picture, and moves slowly towards them.
    /// </summary>
    public sealed class StageExposureMeter
    {
        private const float StopsPerSecond = 1f / 3f;
        private const float SettledStops = 0.002f;

        private float _white;
        private float _middle;

        public bool HasValue { get; private set; }

        /// <summary>The last measurement did not change anything, so further pictures would look the same.</summary>
        public bool IsSettled { get; private set; }

        public void Reset()
        {
            HasValue = false;
            IsSettled = false;
        }

        /// <param name="seconds">The time since the last measurement. The first one counts at once.</param>
        public void Measure(float mean, float largest, StageExposure settings, float seconds)
        {
            ArgumentNullException.ThrowIfNull(settings);
            var (oldWhite, oldMiddle) = (_white, _middle);
            var white = Limit(Follow(GetStops(_white), GetStops(largest), seconds), settings);
            var middle = Follow(GetStops(_middle), GetStops(mean), seconds);
            _white = MathF.Pow(2, white);
            _middle = MathF.Pow(2, middle);
            _middle = MathF.Max(MathF.Min(_middle, _white * settings.UpperMiddle), _white * settings.LowerMiddle);
            _middle += (_white * settings.FixedMiddle - _middle) * settings.FixedMiddleShare;
            IsSettled = HasValue &&
                MathF.Abs(GetStops(_white) - GetStops(oldWhite)) < SettledStops &&
                MathF.Abs(GetStops(_middle) - GetStops(oldMiddle)) < SettledStops;
            HasValue = true;
        }

        /// <summary>The factor and the bend of c = c * x * (1 + c * x * y) / (1 + c * x).</summary>
        public Vector2 GetCurve(StageExposure settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!HasValue)
            {
                Measure(0.2f, 1, settings, 0);
                Reset();
            }
            var offset = MathF.Pow(2, -settings.OffsetStops);
            var white = MathF.Max(_white * offset, 1e-4f);
            var middle = MathF.Max(_middle * offset, 1e-4f);
            var key = MathF.Max(settings.Key, 1e-4f);
            var bend = middle / (key * white);
            return new Vector2(key / middle, bend * bend);
        }

        private float Follow(float current, float target, float seconds)
        {
            var step = StopsPerSecond * seconds;
            return HasValue ? current + Math.Clamp(target - current, -step, step) : target;
        }

        private static float Limit(float stops, StageExposure settings) =>
            MathF.Max(MathF.Min(stops, settings.MostStops - 1), settings.LeastStops - 1);

        private static float GetStops(float brightness) => brightness > 0 ? MathF.Log2(brightness) : -1;
    }
}
