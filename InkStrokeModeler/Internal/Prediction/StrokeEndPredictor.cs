// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>Common interface of the prediction strategies (internal/prediction/input_predictor.h).</summary>
    internal interface IInputPredictor
    {
        /// <summary>Clears any state; called at the start of each stroke.</summary>
        void Reset();

        /// <summary>Updates the predictor with a new (smoothed) input position.</summary>
        void Update(Vec2 position, Time time);

        /// <summary>Clears <paramref name="prediction"/> and fills it with the predicted tip states.</summary>
        void ConstructPrediction(TipState lastState, List<TipState> prediction);

        /// <summary>Deep copy, used for Save()/Restore().</summary>
        IInputPredictor MakeCopy();
    }

    /// <summary>
    /// Models a prediction as though the last seen input was the end of the stroke. Port of
    /// internal/prediction/stroke_end_predictor.{h,cc}.
    /// </summary>
    internal sealed class StrokeEndPredictor : IInputPredictor
    {
        private readonly PositionModelerParams _positionModelerParams;
        private readonly SamplingParams _samplingParams;
        private Vec2? _lastPosition;

        public StrokeEndPredictor(PositionModelerParams positionModelerParams, SamplingParams samplingParams)
        {
            _positionModelerParams = positionModelerParams;
            _samplingParams = samplingParams;
        }

        public void Reset() => _lastPosition = null;

        public void Update(Vec2 position, Time time) => _lastPosition = position;

        public void ConstructPrediction(TipState lastState, List<TipState> prediction)
        {
            prediction.Clear();
            if (!_lastPosition.HasValue) return;

            var modeler = new PositionModeler();
            modeler.Reset(lastState, _positionModelerParams);
            modeler.ModelEndOfStroke(_lastPosition.Value,
                                     new Duration(1.0 / _samplingParams.MinOutputRate),
                                     _samplingParams.EndOfStrokeMaxIterations,
                                     _samplingParams.EndOfStrokeStoppingDistance,
                                     prediction);
        }

        public IInputPredictor MakeCopy() =>
            new StrokeEndPredictor(_positionModelerParams, _samplingParams) { _lastPosition = _lastPosition };
    }
}
