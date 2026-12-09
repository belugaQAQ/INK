// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>
    /// Dampens high-frequency noise from quantisation error using a time-windowed moving average of
    /// position, blended with the raw position depending on the average speed.
    /// Port of internal/wobble_smoother.{h,cc}.
    /// </summary>
    internal sealed class WobbleSmoother
    {
        private struct Sample
        {
            public Vec2 Position;
            public Vec2 WeightedPosition;
            public float Distance;
            public Duration Duration;
            public Time Time;
        }

        private sealed class State
        {
            public List<Sample> Samples = new List<Sample>();
            public Vec2 WeightedPositionSum;
            public float DistanceSum;
            public float DurationSum;

            public State Clone() => new State
            {
                Samples = new List<Sample>(Samples),
                WeightedPositionSum = WeightedPositionSum,
                DistanceSum = DistanceSum,
                DurationSum = DurationSum,
            };
        }

        private State _state = new State();
        private State _savedState = new State();
        private bool _saveActive;
        private WobbleSmootherParams _params = new WobbleSmootherParams();

        public void Reset(WobbleSmootherParams parameters, Vec2 position, Time time)
        {
            _state.Samples.Clear();
            _state.WeightedPositionSum = new Vec2(0, 0);
            _state.DistanceSum = 0;
            _state.DurationSum = 0;
            _state.Samples.Add(new Sample { Position = position, Time = time });
            _saveActive = false;
            _params = parameters;
        }

        public Vec2 Update(Vec2 position, Time time)
        {
            if (!_params.IsEnabled) return position;

            Sample last = _state.Samples[_state.Samples.Count - 1];
            Duration deltaTime = time - last.Time;
            var sample = new Sample
            {
                Position = position,
                WeightedPosition = position * (float)deltaTime.Value,
                Distance = Utils.Distance(position, last.Position),
                Duration = deltaTime,
                Time = time,
            };
            _state.Samples.Add(sample);
            _state.WeightedPositionSum += sample.WeightedPosition;
            _state.DistanceSum += sample.Distance;
            _state.DurationSum += (float)sample.Duration.Value;

            // Drop samples that fell out of the window.
            while (_state.Samples[0].Time < time - _params.Timeout)
            {
                Sample front = _state.Samples[0];
                _state.WeightedPositionSum -= front.WeightedPosition;
                _state.DistanceSum -= front.Distance;
                _state.DurationSum -= (float)front.Duration.Value;
                _state.Samples.RemoveAt(0);
            }

            if (_state.DurationSum == 0) return position;

            Vec2 avgPosition = _state.WeightedPositionSum / _state.DurationSum;
            float avgSpeed = _state.DistanceSum / _state.DurationSum;
            return Utils.Interp(avgPosition, position,
                                Utils.Normalize01(_params.SpeedFloor, _params.SpeedCeiling, avgSpeed));
        }

        public void Save()
        {
            _savedState = _state.Clone();
            _saveActive = true;
        }

        public void Restore()
        {
            if (_saveActive) _state = _savedState.Clone();
        }
    }
}
