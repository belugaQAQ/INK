// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Globalization;

namespace InkStrokeModeler
{
    /// <summary>Port of internal/validation.h.</summary>
    internal static class Validation
    {
        private static string Fmt(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        public static Status ValidateIsFiniteNumber(double value, string label)
        {
            if (double.IsNaN(value)) return Status.InvalidArgument(label + " is NaN");
            if (double.IsInfinity(value)) return Status.InvalidArgument(label + " is infinite");
            return Status.Ok;
        }

        public static Status ValidateIsFiniteNumber(float value, string label) =>
            ValidateIsFiniteNumber((double)value, label);

        public static Status ValidateGreaterThanZero(double value, string label)
        {
            var s = ValidateIsFiniteNumber(value, label);
            if (!s.IsOk) return s;
            if (value <= 0)
                return Status.InvalidArgument(label + " must be greater than zero. Actual value: " + Fmt(value));
            return Status.Ok;
        }

        public static Status ValidateGreaterThanZero(float value, string label) =>
            ValidateGreaterThanZero((double)value, label);

        public static Status ValidateGreaterThanZero(int value, string label)
        {
            if (value <= 0)
                return Status.InvalidArgument(label + " must be greater than zero. Actual value: " + value);
            return Status.Ok;
        }

        public static Status ValidateGreaterThanOrEqualToZero(double value, string label)
        {
            var s = ValidateIsFiniteNumber(value, label);
            if (!s.IsOk) return s;
            if (value < 0)
                return Status.InvalidArgument(
                    label + " must be greater than or equal to zero. Actual value: " + Fmt(value));
            return Status.Ok;
        }

        public static Status ValidateGreaterThanOrEqualToZero(float value, string label) =>
            ValidateGreaterThanOrEqualToZero((double)value, label);
    }
}
