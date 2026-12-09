// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;

namespace InkStrokeModeler
{
    /// <summary>Equivalent of the subset of absl::StatusCode used by the original library.</summary>
    public enum StatusCode
    {
        Ok = 0,
        InvalidArgument = 1,
        FailedPrecondition = 2,
    }

    /// <summary>
    /// Lightweight replacement for absl::Status. Returned instead of throwing so the hot
    /// path (one call per input event) stays exception free, like the C++ original.
    /// </summary>
    public readonly struct Status : IEquatable<Status>
    {
        public StatusCode Code { get; }
        public string Message { get; }

        public Status(StatusCode code, string message)
        {
            Code = code;
            Message = message ?? string.Empty;
        }

        public bool IsOk => Code == StatusCode.Ok;

        public static Status Ok => default;
        public static Status InvalidArgument(string message) => new Status(StatusCode.InvalidArgument, message);
        public static Status FailedPrecondition(string message) => new Status(StatusCode.FailedPrecondition, message);

        public bool Equals(Status other) => Code == other.Code && Message == other.Message;
        public override bool Equals(object obj) => obj is Status s && Equals(s);
        public override int GetHashCode() => unchecked(((int)Code * 397) ^ (Message?.GetHashCode() ?? 0));
        public override string ToString() => IsOk ? "OK" : Code + ": " + Message;
    }

    /// <summary>Equivalent of absl::StatusOr&lt;T&gt;.</summary>
    public readonly struct StatusOr<T>
    {
        private readonly T _value;

        public Status Status { get; }
        public bool IsOk => Status.IsOk;

        public StatusOr(T value)
        {
            _value = value;
            Status = Status.Ok;
        }

        public StatusOr(Status status)
        {
            if (status.IsOk) throw new ArgumentException("An OK status must carry a value.", nameof(status));
            _value = default;
            Status = status;
        }

        /// <summary>The held value. Throws if the status is not OK.</summary>
        public T Value
        {
            get
            {
                if (!Status.IsOk) throw new InvalidOperationException(Status.ToString());
                return _value;
            }
        }

        public static implicit operator StatusOr<T>(T value) => new StatusOr<T>(value);
        public static implicit operator StatusOr<T>(Status status) => new StatusOr<T>(status);
    }
}
