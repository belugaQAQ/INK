// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>
    /// Mitigates loop contraction by interpolating between the spring-model result and the raw input
    /// polyline depending on a moving average of the input speed.
    /// Port of internal/loop_contraction_mitigation_modeler.{h,cc}.
    /// </summary>
    internal sealed class LoopContractionMitigationModeler
    {
        private struct SpeedSample
        {
            public float Speed;
            public Time Time;
        }

        private List<SpeedSample> _speedSamples = new List<SpeedSample>();
        private List<SpeedSample> _savedSpeedSamples = new List<SpeedSample>();
        private bool _saveActive;
        private PositionModelerParams.LoopContractionMitigationParameters _params =
            new PositionModelerParams.LoopContractionMitigationParameters();

        public void Reset(PositionModelerParams.LoopContractionMitigationParameters parameters)
        {
            _speedSamples.Clear();
            _saveActive = false;
            _params = parameters;
        }

        /// <summary>Current interpolation value: 1 = use the spring model unchanged, 0 = use raw input.</summary>
        public float GetInterpolationValue()
        {
            if (_speedSamples.Count == 0 || !_params.IsEnabled) return 1;

            float sum = 0;
            foreach (var s in _speedSamples) sum += s.Speed;
            float averageSpeed = sum / _speedSamples.Count;
            float sourceRatio = Utils.Clamp01(Utils.InverseLerp(_params.SpeedLowerBound, _params.SpeedUpperBound, averageSpeed));
            return Utils.Interp(_params.InterpolationStrengthAtSpeedLowerBound,
                                _params.InterpolationStrengthAtSpeedUpperBound, sourceRatio);
        }

        /// <summary>Adds a speed sample and returns the new interpolation value.</summary>
        public float Update(Vec2 velocity, Time time)
        {
            if (!_params.IsEnabled) return 1;

            _speedSamples.Add(new SpeedSample { Speed = velocity.Magnitude, Time = time });
            while (_speedSamples.Count > 0 &&
                   _speedSamples[_speedSamples.Count - 1].Time - _speedSamples[0].Time > _params.MinSpeedSamplingWindow)
            {
                _speedSamples.RemoveAt(0);
            }
            return GetInterpolationValue();
        }

        public void Save()
        {
            _savedSpeedSamples = new List<SpeedSample>(_speedSamples);
            _saveActive = true;
        }

        public void Restore()
        {
            if (_saveActive) _speedSamples = new List<SpeedSample>(_savedSpeedSamples);
        }

        internal LoopContractionMitigationModeler Copy()
        {
            return new LoopContractionMitigationModeler
            {
                _speedSamples = new List<SpeedSample>(_speedSamples),
                _savedSpeedSamples = new List<SpeedSample>(_savedSpeedSamples),
                _saveActive = _saveActive,
                _params = _params,
            };
        }
    }
}
