// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>Location of the projection point along the raw input polyline.</summary>
    internal struct RawInputProjection
    {
        public int SegmentIndex;
        public float RatioAlongSegment;
    }

    /// <summary>
    /// Models the state of the stylus (pressure, tilt, orientation) for a given modeled position,
    /// based on the state of the stylus at the original input points. The stored raw inputs are treated
    /// as a polyline; the modeled tip is projected onto it (closest point, or along the stroke normal)
    /// and the stylus state is linearly interpolated between the endpoints of that segment.
    /// Port of internal/stylus_state_modeler.{h,cc}.
    /// </summary>
    internal sealed class StylusStateModeler
    {
        private sealed class ModelerState
        {
            public bool ReceivedUnknownPressure;
            public bool ReceivedUnknownTilt;
            public bool ReceivedUnknownOrientation;

            // Doesn't contain end results, but reuses Result because it has all the fields needed.
            public List<Result> RawInputAndStylusStates = new List<Result>();

            public RawInputProjection Projection;

            public ModelerState Clone() => new ModelerState
            {
                ReceivedUnknownPressure = ReceivedUnknownPressure,
                ReceivedUnknownTilt = ReceivedUnknownTilt,
                ReceivedUnknownOrientation = ReceivedUnknownOrientation,
                RawInputAndStylusStates = new List<Result>(RawInputAndStylusStates),
                Projection = Projection,
            };
        }

        private ModelerState _state = new ModelerState();
        private ModelerState _savedState = new ModelerState();
        private bool _saveActive;
        private StylusStateModelerParams _params = new StylusStateModelerParams();

        /// <summary>Adds a state to the model, calculating velocity and acceleration from the previous position/time.</summary>
        public void Update(Vec2 position, Time time, StylusState state)
        {
            // NaN should probably be prohibited in Input validation, but current consumers forward NaN.
            if (state.Pressure < 0 || float.IsNaN(state.Pressure)) _state.ReceivedUnknownPressure = true;
            if (state.Tilt < 0 || float.IsNaN(state.Tilt)) _state.ReceivedUnknownTilt = true;
            if (state.Orientation < 0 || float.IsNaN(state.Orientation)) _state.ReceivedUnknownOrientation = true;

            if (!_params.UseStrokeNormalProjection &&
                _state.ReceivedUnknownPressure && _state.ReceivedUnknownTilt && _state.ReceivedUnknownOrientation)
            {
                // Stopped tracking all fields; no need to keep updating.
                _state.RawInputAndStylusStates.Clear();
                return;
            }

            Vec2 velocity = new Vec2(0, 0);
            Vec2 acceleration = new Vec2(0, 0);
            var states = _state.RawInputAndStylusStates;
            if (states.Count > 0 && time != states[states.Count - 1].Time)
            {
                Result back = states[states.Count - 1];
                float dt = (float)(time - back.Time).Value;
                velocity = (position - back.Position) / dt;
                acceleration = (velocity - back.Velocity) / dt;
            }

            states.Add(new Result
            {
                Position = position,
                Velocity = velocity,
                Acceleration = acceleration,
                Time = time,
                Pressure = state.Pressure,
                Tilt = state.Tilt,
                Orientation = state.Orientation,
            });
        }

        /// <summary>Clears the model and resets it.</summary>
        public void Reset(StylusStateModelerParams parameters)
        {
            _state.RawInputAndStylusStates.Clear();
            _state.Projection = new RawInputProjection { SegmentIndex = 0, RatioAlongSegment = 0 };
            _state.ReceivedUnknownPressure = false;
            _state.ReceivedUnknownTilt = false;
            _state.ReceivedUnknownOrientation = false;
            _saveActive = false;
            _params = parameters;
        }

        private static RawInputProjection ProjectAlongStrokeNormal(
            Vec2 position, Vec2 acceleration, Time time, Vec2 strokeNormal,
            List<Result> rawInputPolyline, RawInputProjection previousProjection)
        {
            // Track the best candidate separately for the left and right sides of the stroke, in case the
            // closest projection is not in the right direction.
            RawInputProjection? bestLeft = null;
            RawInputProjection? bestRight = null;
            float bestDistanceLeft = float.PositiveInfinity;
            float bestDistanceRight = float.PositiveInfinity;

            for (int i = previousProjection.SegmentIndex; i < rawInputPolyline.Count - 1; ++i)
            {
                Vec2 segmentStart = rawInputPolyline[i].Position;
                Vec2 segmentEnd = rawInputPolyline[i + 1].Position;

                // Intersection of the stroke normal with the polyline segment.
                float? segmentRatio = Utils.ProjectToSegmentAlongNormal(segmentStart, segmentEnd, position, strokeNormal);
                if (!segmentRatio.HasValue) continue;

                // Ignore a projection that would backtrack.
                if (i == previousProjection.SegmentIndex && segmentRatio.Value <= previousProjection.RatioAlongSegment)
                    continue;

                Vec2 projection = Utils.Interp(segmentStart, segmentEnd, segmentRatio.Value);
                float distance = Utils.Distance(position, projection);

                // Update either the best left or right projection depending on which side it lies; the
                // stroke normal always points to the left.
                var candidate = new RawInputProjection { SegmentIndex = i, RatioAlongSegment = segmentRatio.Value };
                float dot = Vec2.DotProduct(projection - position, strokeNormal);
                if (dot == 0)
                {
                    // Direct intersection, so it's the best candidate.
                    return candidate;
                }
                else if (dot < 0)
                {
                    if (distance < bestDistanceRight)
                    {
                        bestRight = candidate;
                        bestDistanceRight = distance;
                    }
                }
                else
                {
                    if (distance < bestDistanceLeft)
                    {
                        bestLeft = candidate;
                        bestDistanceLeft = distance;
                    }
                }
            }

            if (bestLeft.HasValue && bestRight.HasValue)
            {
                // Candidates on both sides: choose the one on the "outside" of the turn. The acceleration
                // points to the "inside" of the curve; compare with the (left-pointing) normal.
                return Vec2.DotProduct(strokeNormal, acceleration) > 0 ? bestRight.Value : bestLeft.Value;
            }

            if (bestRight.HasValue) return bestRight.Value;
            return bestLeft ?? previousProjection;
        }

        private static RawInputProjection ProjectToClosestPoint(
            Vec2 position, List<Result> rawInputPolyline, RawInputProjection previousProjection)
        {
            RawInputProjection? best = null;
            float minDistance = float.PositiveInfinity;
            for (int i = 0; i < rawInputPolyline.Count - 1; ++i)
            {
                Vec2 segmentStart = rawInputPolyline[i].Position;
                Vec2 segmentEnd = rawInputPolyline[i + 1].Position;
                float segmentRatio = Utils.NearestPointOnSegment(segmentStart, segmentEnd, position);
                // Ignore a projection that would backtrack.
                if (i == previousProjection.SegmentIndex && segmentRatio < previousProjection.RatioAlongSegment)
                    continue;
                float distance = Utils.Distance(position, Utils.Interp(segmentStart, segmentEnd, segmentRatio));
                if (distance <= minDistance)
                {
                    best = new RawInputProjection { SegmentIndex = i, RatioAlongSegment = segmentRatio };
                    minDistance = distance;
                }
            }
            return best ?? previousProjection;
        }

        /// <summary>
        /// Projects the next modeled tip state onto the raw input polyline, returning the interpolated
        /// input state. Must be called after at least one Update() since the last Reset() (otherwise it
        /// returns an unknown, meaningless Result). Discards earlier polyline segments, since the projection
        /// is not allowed to backtrack.
        /// </summary>
        public Result Project(TipState tip, Vec2? strokeNormal)
        {
            List<Result> states = _state.RawInputAndStylusStates;
            if (states.Count == 0) return Result.Unknown;

            if (_params.UseStrokeNormalProjection && strokeNormal.HasValue)
            {
                _state.Projection = ProjectAlongStrokeNormal(tip.Position, tip.Acceleration, tip.Time,
                                                             strokeNormal.Value, states, _state.Projection);
            }
            else
            {
                _state.Projection = ProjectToClosestPoint(tip.Position, states, _state.Projection);
            }

            // Discard earlier segments; the projection can't backtrack so we don't need them anymore.
            while (_state.Projection.SegmentIndex > 0)
            {
                _state.Projection.SegmentIndex--;
                states.RemoveAt(0);
            }

            Result projected = states.Count > 1
                ? Utils.InterpResult(states[0], states[1], _state.Projection.RatioAlongSegment)
                : states[0];

            // Correct the time and strip missing fields before returning.
            projected.Time = tip.Time;
            if (_state.ReceivedUnknownPressure) projected.Pressure = -1;
            if (_state.ReceivedUnknownTilt) projected.Tilt = -1;
            if (_state.ReceivedUnknownOrientation) projected.Orientation = -1;
            return projected;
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

        /// <summary>Deep copy, used by Predict() which must not mutate the real modeler.</summary>
        internal StylusStateModeler Copy()
        {
            return new StylusStateModeler
            {
                _state = _state.Clone(),
                _savedState = _savedState.Clone(),
                _saveActive = _saveActive,
                _params = _params,
            };
        }
    }
}
