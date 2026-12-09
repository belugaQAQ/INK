// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>
    /// Kalman-filter based predictor: besides the "catch up" step it can predict an extension of the stroke
    /// beyond the last input position. Port of internal/prediction/kalman_predictor.{h,cc}.
    /// </summary>
    internal sealed class KalmanPredictor : IInputPredictor
    {
        public struct State
        {
            public Vec2 Position;
            public Vec2 Velocity;
            public Vec2 Acceleration;
            public Vec2 Jerk;
        }

        private readonly KalmanPredictorParams _predictorParams;
        private readonly SamplingParams _samplingParams;
        private Vec2? _lastPositionReceived;
        private List<Time> _sampleTimes = new List<Time>();
        private AxisPredictor _xPredictor;
        private AxisPredictor _yPredictor;

        public KalmanPredictor(KalmanPredictorParams predictorParams, SamplingParams samplingParams)
        {
            _predictorParams = predictorParams;
            _samplingParams = samplingParams;
            _xPredictor = new AxisPredictor(predictorParams.ProcessNoise, predictorParams.MeasurementNoise,
                                            predictorParams.MinStableIteration);
            _yPredictor = new AxisPredictor(predictorParams.ProcessNoise, predictorParams.MeasurementNoise,
                                            predictorParams.MinStableIteration);
        }

        private bool IsStable => _xPredictor.Stable && _yPredictor.Stable;

        private static State EvaluateCubic(State start, Duration deltaTime)
        {
            float dt = (float)deltaTime.Value;
            float dtSquared = dt * dt;
            float dtCubed = dtSquared * dt;

            State end;
            end.Position = start.Position + start.Velocity * dt + start.Acceleration * dtSquared / 2f +
                           start.Jerk * dtCubed / 6f;
            end.Velocity = start.Velocity + start.Acceleration * dt + start.Jerk * dtSquared / 2f;
            end.Acceleration = start.Acceleration + start.Jerk * dt;
            end.Jerk = start.Jerk;
            return end;
        }

        public void Reset()
        {
            _xPredictor.Reset();
            _yPredictor.Reset();
            _sampleTimes.Clear();
            _lastPositionReceived = null;
        }

        public void Update(Vec2 position, Time time)
        {
            _lastPositionReceived = position;
            _sampleTimes.Add(time);
            if (_predictorParams.MaxTimeSamples < 0 || _sampleTimes.Count > _predictorParams.MaxTimeSamples)
                _sampleTimes.RemoveAt(0);

            _xPredictor.Update(position.X);
            _yPredictor.Update(position.Y);
        }

        /// <summary>
        /// The current estimate of the tip's true state as modeled by the Kalman filters, or null if there is
        /// not yet enough data for a reasonable estimate.
        /// </summary>
        public State? GetEstimatedState()
        {
            if (!IsStable || _sampleTimes.Count == 0) return null;

            State s;
            s.Position = new Vec2((float)_xPredictor.GetPosition(), (float)_yPredictor.GetPosition());
            s.Velocity = new Vec2((float)_xPredictor.GetVelocity(), (float)_yPredictor.GetVelocity());
            s.Acceleration = new Vec2((float)_xPredictor.GetAcceleration(), (float)_yPredictor.GetAcceleration());
            s.Jerk = new Vec2((float)_xPredictor.GetJerk(), (float)_yPredictor.GetJerk());

            // The axis predictors are not time-aware (they assume a delta of 1 between measurements). Correct by
            // dividing velocity, acceleration and jerk by the average observed dt raised to the right power.
            float dt = (float)(_sampleTimes[_sampleTimes.Count - 1] - _sampleTimes[0]).Value / _sampleTimes.Count;
            float dtSquared = dt * dt;
            float dtCubed = dtSquared * dt;
            s.Velocity /= dt;
            s.Acceleration /= dtSquared;
            s.Jerk /= dtCubed;

            // We want predictions to tend more towards linearity, so reduce the acceleration and jerk.
            s.Acceleration *= _predictorParams.AccelerationWeight;
            s.Jerk *= _predictorParams.JerkWeight;
            return s;
        }

        public void ConstructPrediction(TipState lastState, List<TipState> prediction)
        {
            prediction.Clear();
            State? estimated = GetEstimatedState();
            if (!estimated.HasValue || !_lastPositionReceived.HasValue)
            {
                // Not enough data yet to construct a prediction.
                return;
            }

            Duration sampleDt = new Duration(1.0 / _samplingParams.MinOutputRate);
            ConstructCubicConnector(lastState, estimated.Value, _predictorParams, sampleDt, prediction);
            Time startTime = prediction.Count == 0 ? lastState.Time : prediction[prediction.Count - 1].Time;
            ConstructCubicPrediction(estimated.Value, _predictorParams, startTime, sampleDt,
                                     NumberOfPointsToPredict(estimated.Value), prediction);
        }

        private static void ConstructCubicPrediction(State estimated, KalmanPredictorParams parameters,
                                                     Time startTime, Duration sampleDt, int nSamples,
                                                     List<TipState> output)
        {
            State current = estimated;
            Time currentTime = startTime;
            for (int i = 0; i < nSamples; ++i)
            {
                State next = EvaluateCubic(current, sampleDt);
                currentTime += sampleDt;
                output.Add(new TipState
                {
                    Position = next.Position,
                    Velocity = next.Velocity,
                    Acceleration = next.Acceleration,
                    Time = currentTime,
                });
                current = next;
            }
        }

        private static void ConstructCubicConnector(TipState lastTip, State estimated, KalmanPredictorParams parameters,
                                                    Duration sampleDt, List<TipState> output)
        {
            // Estimate how long it takes the tip to travel from its last position to the estimated position,
            // based on start and end velocities. A minimum "reasonable" velocity avoids division by zero.
            float distanceTraveled = Math.Min(Utils.Distance(lastTip.Position, estimated.Position), float.MaxValue);
            float maxVelocityAtEnds = Math.Max(lastTip.Velocity.Magnitude, estimated.Velocity.Magnitude);
            var targetDuration = new Duration(distanceTraveled / Math.Max(maxVelocityAtEnds, parameters.MinCatchupVelocity));

            // Ensure there is always at least one sample, then pick a duration that is a multiple of sample dt.
            float rawPoints = (float)Math.Ceiling((float)(targetDuration.Value / sampleDt.Value));
            int nPoints = float.IsNaN(rawPoints) ? 1 : (int)Math.Max(rawPoints, 1f);
            Duration duration = nPoints * sampleDt;

            // Construct a cubic curve connecting the last tip state and the estimated state. With positions p0, p1,
            // velocities v0, v1 and times t0, t1 at the start/end, the curve is f(g(t)) where
            //   f(x) = ax^3 + bx^2 + cx + d,  g(t) = (t - t0) / (t1 - t0).
            // Solving for the four constraints gives
            //   a = 2p0 - 2p1 + (v0 + v1)(t1 - t0)
            //   b = -3p0 + 3p1 - (2v0 + v1)(t1 - t0)
            //   c = v0 (t1 - t0)
            //   d = p0
            // Note that only the position and velocity are connected smoothly; the acceleration may be
            // discontinuous at the start and end of the curve.
            float floatDuration = (float)duration.Value;
            Vec2 a = 2f * lastTip.Position - 2f * estimated.Position +
                     (lastTip.Velocity + estimated.Velocity) * floatDuration;
            Vec2 b = -3f * lastTip.Position + 3f * estimated.Position -
                     (2f * lastTip.Velocity + estimated.Velocity) * floatDuration;
            Vec2 c = lastTip.Velocity * floatDuration;
            Vec2 d = lastTip.Position;

            for (int i = 1; i <= nPoints; ++i)
            {
                float t = (float)i / nPoints;
                float tSquared = t * t;
                float tCubed = tSquared * t;
                Vec2 position = a * tCubed + b * tSquared + c * t + d;
                Vec2 velocity = 3f * a * tSquared + 2f * b * t + c;
                Vec2 acceleration = 6f * a * t + 2f * b;
                Time time = lastTip.Time + duration * (double)t;
                output.Add(new TipState
                {
                    Position = position,
                    Velocity = velocity / floatDuration,
                    Acceleration = acceleration / (floatDuration * floatDuration),
                    Time = time,
                });
            }
        }

        private int NumberOfPointsToPredict(State estimated)
        {
            KalmanPredictorParams.ConfidenceParameters confidence = _predictorParams.Confidence;

            float targetNumber = (float)(_predictorParams.PredictionInterval.Value * _samplingParams.MinOutputRate);

            // The more samples we've received, the less effect the noise from each individual input has.
            float sampleRatio = Math.Min(1f, (float)_xPredictor.NumIterations / confidence.DesiredNumberOfSamples);

            // The further the last given position is from the estimated position, the less confidence we have.
            float estimatedError = Utils.Distance(_lastPositionReceived.Value, estimated.Position);
            float normalizedError = 1f - Utils.Normalize01(0f, confidence.MaxEstimationDistance, estimatedError);

            // The state the prediction would end at if we predicted the full interval (confidence == 1).
            State endState = EvaluateCubic(estimated, _predictorParams.PredictionInterval);

            // If the prediction is not traveling quickly, changes in direction become more apparent,
            // making the prediction appear wobbly.
            float travelSpeed = Utils.Distance(estimated.Position, endState.Position) /
                                (float)_predictorParams.PredictionInterval.Value;
            float normalizedDistance = Utils.Normalize01(confidence.MinTravelSpeed, confidence.MaxTravelSpeed, travelSpeed);

            // If the actual prediction differs too much from the linear prediction, acceleration and jerk overtake
            // the velocity, and the prediction flies far off from the stroke.
            float deviationFromLinear = Utils.Distance(
                endState.Position,
                estimated.Position + (float)_predictorParams.PredictionInterval.Value * estimated.Velocity);
            float linearity = Utils.Interp(confidence.BaselineLinearityConfidence, 1f,
                                           1f - Utils.Normalize01(0f, confidence.MaxLinearDeviation, deviationFromLinear));

            float totalConfidence = sampleRatio * normalizedError * normalizedDistance * linearity;
            float points = (float)Math.Ceiling(targetNumber * totalConfidence);
            if (float.IsNaN(points) || points < 0f) return 0;
            return (int)Math.Min(points, int.MaxValue);
        }

        public IInputPredictor MakeCopy()
        {
            return new KalmanPredictor(_predictorParams, _samplingParams)
            {
                _lastPositionReceived = _lastPositionReceived,
                _sampleTimes = new List<Time>(_sampleTimes),
                _xPredictor = _xPredictor.Clone(),
                _yPredictor = _yPredictor.Clone(),
            };
        }
    }
}
