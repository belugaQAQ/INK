// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>
    /// Models the pen tip as a mass connected by a spring to a moving anchor (the raw input).
    /// Port of internal/position_modeler.{h,cc}.
    /// </summary>
    internal sealed class PositionModeler
    {
        private PositionModelerParams _params = new PositionModelerParams();
        private TipState _state;
        private TipState? _savedState;

        /// <summary>Initialises the model with the stroke's first position and time (zero velocity/acceleration).</summary>
        public void Reset(TipState state, PositionModelerParams parameters)
        {
            _params = parameters;
            _state = state;
            _savedState = null;
        }

        public TipState CurrentState => _state;
        public PositionModelerParams Params => _params;

        private static Vec2 SpringAcceleration(TipState tip, Vec2 anchor, PositionModelerParams p) =>
            (anchor - tip.Position) / p.SpringMassConstant - p.DragConstant * tip.Velocity;

        /// <summary>
        /// Estimates how many modeled steps are needed between two inputs. Returns an error if the
        /// inputs are too far apart or non-finite.
        /// </summary>
        public static StatusOr<int> NumberOfStepsBetweenInputs(
            TipState tipState, Input start, Input end,
            SamplingParams samplingParams, PositionModelerParams positionModelerParams)
        {
            Duration deltaT = end.Time - start.Time;
            float floatDelta = (float)deltaT.Value;
            int nSteps = (int)Math.Min(Math.Ceiling(floatDelta * samplingParams.MinOutputRate), int.MaxValue);

            Vec2 estimatedDeltaV = SpringAcceleration(tipState, end.Position, positionModelerParams) * floatDelta;
            Vec2 estimatedEndV = tipState.Velocity + estimatedDeltaV;
            StatusOr<float> estimatedAngle = tipState.Velocity.AbsoluteAngleTo(estimatedEndV);
            if (!estimatedAngle.IsOk)
            {
                return Status.InvalidArgument(
                    "Non-finite or enormous inputs. tip_state.velocity=" + tipState.Velocity +
                    "; tip_state.position=" + tipState.Position + "; end.position=" + end.Position + ".");
            }

            if (samplingParams.MaxEstimatedAngleToTraversePerInput > 0)
            {
                int stepsForAngle = (int)Math.Min(
                    Math.Ceiling(estimatedAngle.Value / samplingParams.MaxEstimatedAngleToTraversePerInput),
                    int.MaxValue);
                if (stepsForAngle > nSteps) nSteps = stepsForAngle;
            }

            if (nSteps > samplingParams.MaxOutputsPerCall)
            {
                return Status.InvalidArgument(
                    "Input events are too far apart; requested " + nSteps + " > " +
                    samplingParams.MaxOutputsPerCall + " samples.");
            }
            return nSteps;
        }

        /// <summary>Advances the model by one step towards the anchor and returns the new state.</summary>
        public TipState Update(Vec2 anchorPosition, Time time)
        {
            Duration deltaTime = time - _state.Time;
            _state.Acceleration = SpringAcceleration(_state, anchorPosition, _params);
            _state.Velocity += (float)deltaTime.Value * _state.Acceleration;
            _state.Position += (float)deltaTime.Value * _state.Velocity;
            _state.Time = time;
            return _state;
        }

        /// <summary>
        /// Updates along a linear path from the start anchor to the end anchor with
        /// <paramref name="nSamples"/> steps. The start position/time are not sent to the model (it must
        /// already have been provided by Reset or Update), so interpolation values are (1..n)/n.
        /// </summary>
        public void UpdateAlongLinearPath(Vec2 startAnchor, Time startTime, Vec2 endAnchor, Time endTime,
                                          int nSamples, List<TipState> output)
        {
            for (int i = 1; i <= nSamples; ++i)
            {
                float interp = (float)i / nSamples;
                Vec2 position = Utils.Interp(startAnchor, endAnchor, interp);
                Time time = Utils.Interp(startTime, endTime, interp);
                output.Add(Update(position, time));
            }
        }

        /// <summary>
        /// Models the end of the stroke by repeatedly updating with the final anchor position, retrying
        /// with smaller time steps on overshoot. Halts after max iterations, when within stop distance of
        /// the anchor, or when the previous and current states are within stop distance.
        /// </summary>
        public void ModelEndOfStroke(Vec2 anchorPosition, Duration deltaTime, int maxIterations,
                                     float stopDistance, List<TipState> output)
        {
            for (int i = 0; i < maxIterations; ++i)
            {
                // Update modifies the state, so keep a copy to retry with a smaller step if needed.
                TipState previous = _state;
                TipState candidate = Update(anchorPosition, previous.Time + deltaTime);
                if (Utils.Distance(previous.Position, candidate.Position) < stopDistance)
                {
                    // No longer making significant progress: as close as we can get without looping around.
                    return;
                }

                float closestT = Utils.NearestPointOnSegment(previous.Position, candidate.Position, anchorPosition);
                if (closestT < 1)
                {
                    // Overshot the anchor, retry with a smaller step.
                    deltaTime *= .5;
                    _state = previous;
                    continue;
                }
                output.Add(candidate);

                if (Utils.Distance(candidate.Position, anchorPosition) < stopDistance)
                {
                    // Within tolerance of the anchor.
                    return;
                }
            }
        }

        public void Save() => _savedState = _state;

        public void Restore()
        {
            if (_savedState.HasValue) _state = _savedState.Value;
        }
    }
}
