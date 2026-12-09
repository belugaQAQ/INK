// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>
    /// Models a stroke from a raw input stream in several stages:
    /// - Wobble Smoothing: dampens high-frequency noise from quantization error.
    /// - Position Modeling: models the pen tip as a mass connected by a spring to a moving anchor.
    /// - Stylus State Modeling: constructs stylus states for modeled positions by interpolating over raw input.
    /// - Optional Prediction: StrokeEndPredictor or KalmanPredictor.
    ///
    /// Completely unit-agnostic in both time and space.
    /// Port of stroke_modeler.{h,cc}.
    /// </summary>
    public sealed class StrokeModeler
    {
        private struct InputAndCorrectedPosition
        {
            public Input Input;
            public Vec2 CorrectedPosition;
        }

        private IInputPredictor _predictor;
        private StrokeModelParams _strokeModelParams;

        private readonly WobbleSmoother _wobbleSmoother = new WobbleSmoother();
        private readonly PositionModeler _positionModeler = new PositionModeler();
        private readonly StylusStateModeler _stylusStateModeler = new StylusStateModeler();
        private readonly LoopContractionMitigationModeler _loopContractionMitigationModeler =
            new LoopContractionMitigationModeler();

        // Reused buffer to avoid reallocations on every Update/Predict.
        private readonly List<TipState> _tipStateBuffer = new List<TipState>();

        private InputAndCorrectedPosition? _lastInput;

        private IInputPredictor _savedPredictor;
        private InputAndCorrectedPosition? _savedLastInput;
        private bool _saveActive;

        private static Result MakeResultFromTipState(TipState tipState, Result stylusState) => new Result
        {
            Position = tipState.Position,
            Velocity = tipState.Velocity,
            Acceleration = tipState.Acceleration,
            Time = tipState.Time,
            Pressure = stylusState.Pressure,
            Tilt = stylusState.Tilt,
            Orientation = stylusState.Orientation,
        };

        private static void ModelStylus(
            List<TipState> tipStates,
            StylusStateModeler stylusStateModeler,
            LoopContractionMitigationModeler loopContractionMitigationModeler,
            List<Result> results,
            Time prevTime)
        {
            if (results.Capacity < results.Count + tipStates.Count)
            {
                results.Capacity = results.Count + tipStates.Count;
            }

            float interpValue = loopContractionMitigationModeler.GetInterpolationValue();
            for (int i = 0; i < tipStates.Count; ++i)
            {
                TipState tipState = tipStates[i];
                Vec2? strokeNormal = Utils.GetStrokeNormal(tipState, prevTime);
                Result projectedState = stylusStateModeler.Project(tipState, strokeNormal);
                Result modeledState = MakeResultFromTipState(tipState, projectedState);
                Result finalResult = Utils.InterpResult(projectedState, modeledState, interpValue);
                results.Add(finalResult);
                interpValue = loopContractionMitigationModeler.Update(finalResult.Velocity, tipState.Time);
                prevTime = tipState.Time;
            }
        }

        /// <summary>
        /// Clears any in-progress stroke and initializes (or re-initializes) the model with the given
        /// parameters. Returns an error if the parameters are invalid.
        /// </summary>
        public Status Reset(StrokeModelParams strokeModelParams)
        {
            if (strokeModelParams == null)
            {
                return Status.InvalidArgument("StrokeModelParams cannot be null.");
            }

            Status status = ParamsValidation.ValidateStrokeModelParams(strokeModelParams);
            if (!status.IsOk) return status;

            _strokeModelParams = strokeModelParams.Clone();
            ResetInternal();

            PredictionParams predictionParams = _strokeModelParams.Prediction;
            if (predictionParams is KalmanPredictorParams kalmanParams)
            {
                _predictor = new KalmanPredictor(kalmanParams, _strokeModelParams.Sampling);
            }
            else if (predictionParams is StrokeEndPredictorParams)
            {
                _predictor = new StrokeEndPredictor(_strokeModelParams.PositionModeler, _strokeModelParams.Sampling);
            }
            else if (predictionParams is DisabledPredictorParams)
            {
                _predictor = null;
            }

            _loopContractionMitigationModeler.Reset(_strokeModelParams.PositionModeler.LoopContractionMitigation);
            return Status.Ok;
        }

        /// <summary>
        /// Clears any in-progress stroke, keeping the same model parameters.
        /// Returns an error if the model has not yet been initialized via Reset(StrokeModelParams).
        /// </summary>
        public Status Reset()
        {
            if (_strokeModelParams == null)
            {
                return Status.FailedPrecondition("Initial call to Reset must pass StrokeModelParams.");
            }
            ResetInternal();
            return Status.Ok;
        }

        private void ResetInternal()
        {
            _lastInput = null;
            _saveActive = false;
        }

        /// <summary>
        /// Updates the model with a raw input and appends newly generated Results to <paramref name="results"/>.
        /// </summary>
        public Status Update(Input input, List<Result> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));

            if (_strokeModelParams == null)
            {
                return Status.FailedPrecondition("Stroke model has not yet been initialized");
            }

            Status status = input.Validate();
            if (!status.IsOk) return status;

            if (_lastInput.HasValue)
            {
                if (_lastInput.Value.Input == input)
                {
                    return Status.InvalidArgument("Received duplicate input");
                }
                if (input.Time < _lastInput.Value.Input.Time)
                {
                    return Status.InvalidArgument("Inputs travel backwards in time");
                }
            }

            switch (input.EventType)
            {
                case InputEventType.Down:
                    return ProcessDownEvent(input, results);
                case InputEventType.Move:
                    return ProcessMoveEvent(input, results);
                case InputEventType.Up:
                    return ProcessUpEvent(input, results);
                default:
                    return Status.InvalidArgument("Invalid EventType.");
            }
        }

        /// <summary>
        /// Models the input prediction without changing internal model state, clearing and filling
        /// <paramref name="results"/> with the new predicted Results.
        /// </summary>
        public Status Predict(List<Result> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            results.Clear();

            if (_strokeModelParams == null)
            {
                return Status.FailedPrecondition("Stroke model has not yet been initialized");
            }
            if (_predictor == null)
            {
                return Status.FailedPrecondition("Prediction has been disabled by StrokeModelParams.");
            }
            if (!_lastInput.HasValue)
            {
                return Status.FailedPrecondition("Cannot construct prediction when no stroke is in-progress");
            }

            _predictor.ConstructPrediction(_positionModeler.CurrentState, _tipStateBuffer);
            // Copy because ModelStylus() mutates the modelers passed in.
            StylusStateModeler predictionStylusModeler = _stylusStateModeler.Copy();
            LoopContractionMitigationModeler predictionLoopModeler = _loopContractionMitigationModeler.Copy();
            ModelStylus(_tipStateBuffer, predictionStylusModeler, predictionLoopModeler, results,
                        _lastInput.Value.Input.Time);
            return Status.Ok;
        }

        private Status ProcessDownEvent(Input input, List<Result> results)
        {
            if (_lastInput.HasValue)
            {
                return Status.FailedPrecondition("Received down event while stroke is in-progress");
            }

            _wobbleSmoother.Reset(_strokeModelParams.WobbleSmoother, input.Position, input.Time);
            _positionModeler.Reset(new TipState { Position = input.Position, Time = input.Time },
                                   _strokeModelParams.PositionModeler);
            _stylusStateModeler.Reset(_strokeModelParams.StylusStateModeler);
            _loopContractionMitigationModeler.Reset(_strokeModelParams.PositionModeler.LoopContractionMitigation);

            _stylusStateModeler.Update(input.Position, input.Time, new StylusState
            {
                Pressure = input.Pressure,
                Tilt = input.Tilt,
                Orientation = input.Orientation,
            });

            TipState tipState = _positionModeler.CurrentState;
            if (_predictor != null)
            {
                _predictor.Reset();
                _predictor.Update(input.Position, input.Time);
            }

            _lastInput = new InputAndCorrectedPosition
            {
                Input = input,
                CorrectedPosition = input.Position,
            };

            results.Add(new Result
            {
                Position = tipState.Position,
                Velocity = tipState.Velocity,
                Acceleration = tipState.Acceleration,
                Time = tipState.Time,
                Pressure = input.Pressure,
                Tilt = input.Tilt,
                Orientation = input.Orientation,
            });
            return Status.Ok;
        }

        private Status ProcessMoveEvent(Input input, List<Result> results)
        {
            if (!_lastInput.HasValue)
            {
                return Status.FailedPrecondition("Received move event while no stroke is in-progress");
            }

            Vec2 correctedPosition = _wobbleSmoother.Update(input.Position, input.Time);
            _stylusStateModeler.Update(correctedPosition, input.Time, new StylusState
            {
                Pressure = input.Pressure,
                Tilt = input.Tilt,
                Orientation = input.Orientation,
            });

            StatusOr<int> nSteps = PositionModeler.NumberOfStepsBetweenInputs(
                _positionModeler.CurrentState, _lastInput.Value.Input, input,
                _strokeModelParams.Sampling, _strokeModelParams.PositionModeler);
            if (!nSteps.IsOk) return nSteps.Status;

            _tipStateBuffer.Clear();
            if (_tipStateBuffer.Capacity < nSteps.Value) _tipStateBuffer.Capacity = nSteps.Value;
            _positionModeler.UpdateAlongLinearPath(
                _lastInput.Value.CorrectedPosition, _lastInput.Value.Input.Time,
                correctedPosition, input.Time, nSteps.Value, _tipStateBuffer);

            if (_predictor != null)
            {
                _predictor.Update(correctedPosition, input.Time);
            }
            _lastInput = new InputAndCorrectedPosition
            {
                Input = input,
                CorrectedPosition = correctedPosition,
            };
            ModelStylus(_tipStateBuffer, _stylusStateModeler, _loopContractionMitigationModeler,
                        results, _lastInput.Value.Input.Time);
            return Status.Ok;
        }

        private Status ProcessUpEvent(Input input, List<Result> results)
        {
            if (!_lastInput.HasValue)
            {
                return Status.FailedPrecondition("Received up event while no stroke is in-progress");
            }

            StatusOr<int> nSteps = PositionModeler.NumberOfStepsBetweenInputs(
                _positionModeler.CurrentState, _lastInput.Value.Input, input,
                _strokeModelParams.Sampling, _strokeModelParams.PositionModeler);
            if (!nSteps.IsOk) return nSteps.Status;

            _tipStateBuffer.Clear();
            int expectedCap = nSteps.Value + _strokeModelParams.Sampling.EndOfStrokeMaxIterations;
            if (_tipStateBuffer.Capacity < expectedCap) _tipStateBuffer.Capacity = expectedCap;

            _positionModeler.UpdateAlongLinearPath(
                _lastInput.Value.CorrectedPosition, _lastInput.Value.Input.Time,
                input.Position, input.Time, nSteps.Value, _tipStateBuffer);

            _positionModeler.ModelEndOfStroke(
                input.Position,
                new Duration(1.0 / _strokeModelParams.Sampling.MinOutputRate),
                _strokeModelParams.Sampling.EndOfStrokeMaxIterations,
                _strokeModelParams.Sampling.EndOfStrokeStoppingDistance,
                _tipStateBuffer);

            if (_tipStateBuffer.Count == 0)
            {
                // If no new states were generated (e.g. Up has the same timestamp as the last input),
                // emit the current state.
                _tipStateBuffer.Add(_positionModeler.CurrentState);
            }

            _stylusStateModeler.Update(input.Position, input.Time, new StylusState
            {
                Pressure = input.Pressure,
                Tilt = input.Tilt,
                Orientation = input.Orientation,
            });

            ModelStylus(_tipStateBuffer, _stylusStateModeler, _loopContractionMitigationModeler,
                        results, _lastInput.Value.Input.Time);
            // Stroke finished.
            _lastInput = null;
            return Status.Ok;
        }

        /// <summary>Saves the current modeler state so subsequent updates can be undone via Restore().</summary>
        public void Save()
        {
            _wobbleSmoother.Save();
            _positionModeler.Save();
            _stylusStateModeler.Save();
            _loopContractionMitigationModeler.Save();
            _savedLastInput = _lastInput;
            if (_predictor != null)
            {
                _savedPredictor = _predictor.MakeCopy();
            }
            _saveActive = true;
        }

        /// <summary>Restores the saved state of the modeler, discarding input after the last Save().</summary>
        public void Restore()
        {
            if (!_saveActive) return;

            _wobbleSmoother.Restore();
            _positionModeler.Restore();
            _stylusStateModeler.Restore();
            _loopContractionMitigationModeler.Restore();
            _lastInput = _savedLastInput;
            if (_savedPredictor != null)
            {
                _predictor = _savedPredictor.MakeCopy();
            }
        }
    }
}
