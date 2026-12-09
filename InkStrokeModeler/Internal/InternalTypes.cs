// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Collections.Generic;

namespace InkStrokeModeler
{
    /// <summary>Position/velocity/acceleration of the modeled stroke tip (internal_types.h).</summary>
    internal struct TipState
    {
        public Vec2 Position;
        public Vec2 Velocity;
        public Vec2 Acceleration;
        public Time Time;

        public override string ToString() =>
            "<TipState: pos: " + Position + ", vel: " + Velocity + ", acc: " + Acceleration + ", time: " + Time + ">";
    }

    internal struct StylusState
    {
        public float Pressure;
        public float Tilt;
        public float Orientation;

        public static StylusState Unknown => new StylusState { Pressure = -1, Tilt = -1, Orientation = -1 };
    }

    /// <summary>Port of internal/utils.h and utils.cc.</summary>
    internal static class Utils
    {
        public static float Clamp01(float value) => Math.Max(0f, Math.Min(1f, value));

        /// <summary>Linearly maps value in [start, end] to [0, 1], clamped.</summary>
        public static float Normalize01(float start, float end, float value)
        {
            if (start == end) return value > start ? 1 : 0;
            return Clamp01((value - start) / (end - start));
        }

        public static float Interp(float start, float end, float amount) =>
            start + (end - start) * Clamp01(amount);

        public static Vec2 Interp(Vec2 start, Vec2 end, float amount) =>
            start + (end - start) * Clamp01(amount);

        public static Time Interp(Time start, Time end, float amount) =>
            start + (end - start) * (double)Clamp01(amount);

        public static float InverseLerp(float a, float b, float value)
        {
            if (b - a == 0f) return 0f;
            return (value - a) / (b - a);
        }

        /// <summary>Interpolates between two angles in [0, 2pi] along the shortest arc.</summary>
        public static float InterpAngle(float start, float end, float amount)
        {
            const double twoPi = 2 * Math.PI;
            float Normalize(float angle)
            {
                while (angle < 0) angle += (float)twoPi;
                while (angle > twoPi) angle -= (float)twoPi;
                return angle;
            }

            start = Normalize(start);
            end = Normalize(end);
            float delta = end - start;
            if (delta < -Math.PI) end += (float)twoPi;
            else if (delta > Math.PI) end -= (float)twoPi;
            return Normalize(Interp(start, end, amount));
        }

        public static float Distance(Vec2 start, Vec2 end) => (end - start).Magnitude;

        /// <summary>
        /// Returns the ratio along the segment [0, 1] of the point nearest to <paramref name="point"/>.
        /// </summary>
        public static float NearestPointOnSegment(Vec2 segmentStart, Vec2 segmentEnd, Vec2 point)
        {
            if (segmentStart == segmentEnd) return 0;
            Vec2 segmentVector = segmentEnd - segmentStart;
            Vec2 projectionVector = point - segmentStart;
            return Clamp01(Vec2.DotProduct(projectionVector, segmentVector) /
                           Vec2.DotProduct(segmentVector, segmentVector));
        }

        /// <summary>Interpolates all fields of a Result. Unknown (-1) stylus fields stay unknown.</summary>
        public static Result InterpResult(Result start, Result end, float amount)
        {
            return new Result
            {
                Position = Interp(start.Position, end.Position, amount),
                Velocity = Interp(start.Velocity, end.Velocity, amount),
                Acceleration = Interp(start.Acceleration, end.Acceleration, amount),
                Time = Interp(start.Time, end.Time, amount),
                Pressure = start.Pressure < 0 || end.Pressure < 0
                    ? -1
                    : Interp(start.Pressure, end.Pressure, amount),
                Tilt = start.Tilt < 0 || end.Tilt < 0
                    ? -1
                    : Interp(start.Tilt, end.Tilt, amount),
                Orientation = start.Orientation < 0 || end.Orientation < 0
                    ? -1
                    : InterpAngle(start.Orientation, end.Orientation, amount),
            };
        }

        /// <summary>
        /// Returns the (non-normalised) stroke normal for the given tip state, pointing left, or null
        /// if it cannot be computed.
        /// </summary>
        public static Vec2? GetStrokeNormal(TipState tip, Time prevTime)
        {
            const float cosineHalfDegree = 0.99996192f;
            Vec2 Orthogonal(Vec2 v) => new Vec2(-v.Y, v.X);
            Vec2 UnitVec(Vec2 x) => x / x.Magnitude;

            float vMagnitude = tip.Velocity.Magnitude;
            float aMagnitude = tip.Acceleration.Magnitude;

            // If both are zero we can't compute the stroke normal.
            if (vMagnitude == 0 && aMagnitude == 0) return null;

            // If either is zero, the normal is orthogonal to whichever is non-zero.
            if (vMagnitude == 0) return Orthogonal(tip.Acceleration);
            if (aMagnitude == 0) return Orthogonal(tip.Velocity);

            // If velocity and acceleration are (nearly) parallel/anti-parallel, avoid precision issues.
            if (Math.Abs(Vec2.DotProduct(tip.Velocity, tip.Acceleration)) >
                cosineHalfDegree * vMagnitude * aMagnitude)
            {
                return Orthogonal(tip.Velocity);
            }

            // velocity is the direction of the previous segment; velocity + acceleration * dt approximates
            // the next one. Normalise and add to get the average stroke direction at this point.
            Duration deltaT = tip.Time - prevTime;
            Vec2 strokeDir = UnitVec(tip.Velocity) +
                             UnitVec(tip.Velocity + tip.Acceleration * (float)deltaT.Value);
            return Orthogonal(strokeDir);
        }

        /// <summary>
        /// Projects <paramref name="position"/> along <paramref name="strokeNormal"/> onto the segment and
        /// returns the ratio along the segment, or null if there is no intersection within the segment.
        /// </summary>
        public static float? ProjectToSegmentAlongNormal(Vec2 segmentStart, Vec2 segmentEnd, Vec2 position, Vec2 strokeNormal)
        {
            float Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;

            Vec2 v = segmentEnd - segmentStart;
            float det = Cross(strokeNormal, v);
            if (det == 0) return null;

            Vec2 w = segmentStart - position;
            float param = Cross(w, strokeNormal) / det;
            if (param < 0 || param > 1) return null;
            return param;
        }
    }
}
