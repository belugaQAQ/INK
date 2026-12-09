// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Globalization;

namespace InkStrokeModeler
{
    /// <summary>A vector (or point) in 2D space. Single precision, like the C++ original.</summary>
    public struct Vec2 : IEquatable<Vec2>
    {
        public float X;
        public float Y;

        public Vec2(float x, float y)
        {
            X = x;
            Y = y;
        }

        /// <summary>The length of the vector, i.e. its distance from the origin.</summary>
        public float Magnitude => (float)Math.Sqrt((double)X * X + (double)Y * Y);

        public bool IsFinite => IsFiniteFloat(X) && IsFiniteFloat(Y);

        internal static bool IsFiniteFloat(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        /// <summary>
        /// The difference in angle between this vector and another vector in radians [0, pi].
        /// Returns an error status if either of the inputs is non-finite.
        /// </summary>
        public StatusOr<float> AbsoluteAngleTo(Vec2 other)
        {
            if (!IsFinite || !other.IsFinite)
            {
                return Status.InvalidArgument(
                    "Non-finite inputs: this=" + this + "; other=" + other + ".");
            }
            float magnitude = Magnitude;
            float otherMagnitude = other.Magnitude;
            if (magnitude == 0 || otherMagnitude == 0) return 0f;

            Vec2 unit = this / magnitude;
            Vec2 otherUnit = other / otherMagnitude;
            float dot = DotProduct(unit, otherUnit);
            return (float)Math.Acos(Math.Max(-1f, Math.Min(1f, dot)));
        }

        public static float DotProduct(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

        public static Vec2 operator +(Vec2 l, Vec2 r) => new Vec2(l.X + r.X, l.Y + r.Y);
        public static Vec2 operator -(Vec2 l, Vec2 r) => new Vec2(l.X - r.X, l.Y - r.Y);
        public static Vec2 operator *(float s, Vec2 v) => new Vec2(s * v.X, s * v.Y);
        public static Vec2 operator *(Vec2 v, float s) => new Vec2(s * v.X, s * v.Y);
        public static Vec2 operator /(Vec2 v, float s) => new Vec2(v.X / s, v.Y / s);
        public static Vec2 operator -(Vec2 v) => new Vec2(-v.X, -v.Y);
        public static bool operator ==(Vec2 l, Vec2 r) => l.X == r.X && l.Y == r.Y;
        public static bool operator !=(Vec2 l, Vec2 r) => !(l == r);

        public bool Equals(Vec2 other) => this == other;
        public override bool Equals(object obj) => obj is Vec2 v && this == v;
        public override int GetHashCode() => unchecked((X.GetHashCode() * 397) ^ Y.GetHashCode());

        public override string ToString() =>
            "(" + X.ToString(CultureInfo.InvariantCulture) + ", " + Y.ToString(CultureInfo.InvariantCulture) + ")";
    }

    /// <summary>
    /// A duration of time (difference between two <see cref="Time"/>s). Unit-agnostic:
    /// it could be hours, seconds, or years.
    /// </summary>
    public readonly struct Duration : IEquatable<Duration>, IComparable<Duration>
    {
        public double Value { get; }

        public Duration(double value)
        {
            Value = value;
        }

        public static Duration operator +(Duration l, Duration r) => new Duration(l.Value + r.Value);
        public static Duration operator -(Duration l, Duration r) => new Duration(l.Value - r.Value);
        public static Duration operator *(Duration d, double s) => new Duration(d.Value * s);
        public static Duration operator *(double s, Duration d) => new Duration(s * d.Value);
        public static Duration operator /(Duration d, double s) => new Duration(d.Value / s);

        public static bool operator ==(Duration l, Duration r) => l.Value == r.Value;
        public static bool operator !=(Duration l, Duration r) => l.Value != r.Value;
        public static bool operator <(Duration l, Duration r) => l.Value < r.Value;
        public static bool operator >(Duration l, Duration r) => l.Value > r.Value;
        public static bool operator <=(Duration l, Duration r) => l.Value <= r.Value;
        public static bool operator >=(Duration l, Duration r) => l.Value >= r.Value;

        public bool Equals(Duration other) => Value == other.Value;
        public override bool Equals(object obj) => obj is Duration d && Value == d.Value;
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(Duration other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A point in time. Unit- and offset-agnostic; Time(0) has no specific meaning outside
    /// of the context it is used in.
    /// </summary>
    public readonly struct Time : IEquatable<Time>, IComparable<Time>
    {
        public double Value { get; }

        public Time(double value)
        {
            Value = value;
        }

        public static Time operator +(Time t, Duration d) => new Time(t.Value + d.Value);
        public static Time operator +(Duration d, Time t) => new Time(t.Value + d.Value);
        public static Time operator -(Time t, Duration d) => new Time(t.Value - d.Value);
        public static Duration operator -(Time l, Time r) => new Duration(l.Value - r.Value);

        public static bool operator ==(Time l, Time r) => l.Value == r.Value;
        public static bool operator !=(Time l, Time r) => l.Value != r.Value;
        public static bool operator <(Time l, Time r) => l.Value < r.Value;
        public static bool operator >(Time l, Time r) => l.Value > r.Value;
        public static bool operator <=(Time l, Time r) => l.Value <= r.Value;
        public static bool operator >=(Time l, Time r) => l.Value >= r.Value;

        public bool Equals(Time other) => Value == other.Value;
        public override bool Equals(object obj) => obj is Time t && Value == t.Value;
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(Time other) => Value.CompareTo(other.Value);
        public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A "kDown" event represents the beginning of the stroke, a "kUp" event represents the
    /// end of the stroke, and all events in between are "kMove" events.
    /// </summary>
    public enum InputEventType
    {
        Down = 0,
        Move = 1,
        Up = 2,
    }

    /// <summary>The input passed to the stroke modeler.</summary>
    public struct Input : IEquatable<Input>
    {
        public InputEventType EventType;

        /// <summary>The position of the input.</summary>
        public Vec2 Position;

        /// <summary>The time at which the input occurs.</summary>
        public Time Time;

        /// <summary>Pressure in [0, 1]. A negative value indicates unknown pressure.</summary>
        public float Pressure;

        /// <summary>
        /// Angle between the stylus and the screen plane, [0, pi/2]. A negative value
        /// indicates unknown tilt.
        /// </summary>
        public float Tilt;

        /// <summary>
        /// Angle between the projection of the stylus onto the screen and the positive
        /// x-axis, counter-clockwise, [0, 2pi). A negative value indicates unknown orientation.
        /// </summary>
        public float Orientation;

        /// <remarks>Note: <c>default(Input)</c> has zero (not -1) pressure/tilt/orientation. Use this constructor.</remarks>
        public Input(InputEventType eventType, Vec2 position, Time time,
                     float pressure = -1, float tilt = -1, float orientation = -1)
        {
            EventType = eventType;
            Position = position;
            Time = time;
            Pressure = pressure;
            Tilt = tilt;
            Orientation = orientation;
        }

        public bool Equals(Input o) =>
            EventType == o.EventType && Position == o.Position && Time == o.Time &&
            Pressure == o.Pressure && Tilt == o.Tilt && Orientation == o.Orientation;

        public override bool Equals(object obj) => obj is Input i && Equals(i);
        public override int GetHashCode() => unchecked((Position.GetHashCode() * 397) ^ Time.GetHashCode());
        public static bool operator ==(Input l, Input r) => l.Equals(r);
        public static bool operator !=(Input l, Input r) => !l.Equals(r);

        public override string ToString() =>
            "<Input: " + EventType + ", pos: " + Position + ", time: " + Time + ", pressure: " + Pressure +
            ", tilt: " + Tilt + ", orientation:" + Orientation + ">";

        /// <summary>Validates the input. Mirrors <c>ValidateInput</c> in types.cc.</summary>
        public Status Validate()
        {
            switch (EventType)
            {
                case InputEventType.Up:
                case InputEventType.Move:
                case InputEventType.Down:
                    break;
                default:
                    return Status.InvalidArgument("Unknown Input.event_type.");
            }
            var s = Validation.ValidateIsFiniteNumber(Position.X, "Input.position.x");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(Position.Y, "Input.position.y");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(Time.Value, "Input.time");
            if (!s.IsOk) return s;
            // Pressure / tilt / orientation intentionally not validated: some consumers forward NaN
            // for unknown values (same behaviour as the original).
            return Status.Ok;
        }
    }

    /// <summary>A modeled input produced by the stroke modeler.</summary>
    public struct Result : IEquatable<Result>
    {
        /// <summary>The position/velocity/acceleration of the stroke tip.</summary>
        public Vec2 Position;
        public Vec2 Velocity;
        public Vec2 Acceleration;

        /// <summary>The time at which this input occurs.</summary>
        public Time Time;

        /// <summary>See the corresponding fields on <see cref="Input"/>. -1 means unknown.</summary>
        public float Pressure;
        public float Tilt;
        public float Orientation;

        /// <summary>A result with all stylus fields marked unknown (-1), like a C++ default-constructed Result.</summary>
        public static Result Unknown => new Result
        {
            Pressure = -1,
            Tilt = -1,
            Orientation = -1,
        };

        public bool Equals(Result o) =>
            Position == o.Position && Velocity == o.Velocity && Acceleration == o.Acceleration &&
            Time == o.Time && Pressure == o.Pressure && Tilt == o.Tilt && Orientation == o.Orientation;

        public override bool Equals(object obj) => obj is Result r && Equals(r);
        public override int GetHashCode() => unchecked((Position.GetHashCode() * 397) ^ Time.GetHashCode());
        public static bool operator ==(Result l, Result r) => l.Equals(r);
        public static bool operator !=(Result l, Result r) => !l.Equals(r);

        public override string ToString() =>
            "<Result: pos: " + Position + ", vel: " + Velocity + ", acc: " + Acceleration + ", time: " + Time +
            ", pressure: " + Pressure + ", tilt: " + Tilt + ", orientation: " + Orientation + ">";
    }
}
