// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;
using System.Globalization;

namespace InkStrokeModeler
{
    // These classes contain parameters for tuning the behavior of the stroke modeler.
    //
    // The stroke modeler is unit-agnostic, in both time and space: instead of specific units we
    // refer to "unit distance" and "unit time". Many parameters have no sensible default (they
    // default to -1 and fail validation) and must be tuned for your use case.
    //
    // All parameter classes are mutable reference types; StrokeModeler.Reset() takes a deep copy,
    // so changing a params object afterwards does not affect an existing modeler.

    /// <summary>Parameters used for modeling the position of the pen.</summary>
    public sealed class PositionModelerParams
    {
        /// <summary>
        /// The mass of the "weight" being pulled along the path, divided by the spring constant.
        /// The displacement between the stroke tip and the input is divided by this value to get
        /// the acceleration of the stroke tip towards the input position.
        /// </summary>
        public float SpringMassConstant = 11f / 32400;

        /// <summary>The ratio of the pen's velocity subtracted from its acceleration per unit time, to simulate drag.</summary>
        public float DragConstant = 72f;

        /// <summary>
        /// The loop contraction mitigation corrects for loop contraction by interpolating between the
        /// result from the spring model, and the nearest point on the raw input polyline, based on a
        /// moving average of the speed of the raw inputs.
        /// </summary>
        public sealed class LoopContractionMitigationParameters
        {
            /// <summary>
            /// If false, all other params are ignored. If true, the others must be valid and
            /// <see cref="StylusStateModelerParams.UseStrokeNormalProjection"/> must be true.
            /// Defaults to false to preserve behaviour for existing uses.
            /// </summary>
            public bool IsEnabled = false;

            /// <summary>Slowest speed at which to start applying the mitigation. Must be &lt;= SpeedUpperBound and &gt;= 0.</summary>
            public float SpeedLowerBound = -1;

            /// <summary>Fastest speed at which to start applying the mitigation. Must be &gt;= SpeedLowerBound and &gt;= 0.</summary>
            public float SpeedUpperBound = -1;

            /// <summary>
            /// Interpolation value at SpeedLowerBound. 1 = unaltered spring model, 0 = raw input polyline.
            /// Must be &gt;= InterpolationStrengthAtSpeedUpperBound and &lt;= 1.
            /// </summary>
            public float InterpolationStrengthAtSpeedLowerBound = -1;

            /// <summary>Interpolation value at SpeedUpperBound. Must be &lt;= the lower-bound value and &gt;= 0.</summary>
            public float InterpolationStrengthAtSpeedUpperBound = -1;

            /// <summary>Window of samples used for the moving average of the speed. Must be &gt;= 0.</summary>
            public Duration MinSpeedSamplingWindow = new Duration(-1);

            public LoopContractionMitigationParameters Clone() => (LoopContractionMitigationParameters)MemberwiseClone();
        }

        public LoopContractionMitigationParameters LoopContractionMitigation = new LoopContractionMitigationParameters();

        public PositionModelerParams Clone()
        {
            var c = (PositionModelerParams)MemberwiseClone();
            c.LoopContractionMitigation = LoopContractionMitigation.Clone();
            return c;
        }
    }

    /// <summary>Parameters used for sampling.</summary>
    public sealed class SamplingParams
    {
        /// <summary>
        /// The minimum number of modeled inputs to output per unit time. Slower inputs are upsampled
        /// to at least this rate; faster inputs keep their rate.
        /// </summary>
        public double MinOutputRate = -1;

        /// <summary>
        /// Stop condition for end-of-stroke modeling: if the position is within this distance of the
        /// final raw input, or the last iteration moved less than this, stop iterating. Should be
        /// 2-3 orders of magnitude smaller than the expected distance between inputs.
        /// </summary>
        public float EndOfStrokeStoppingDistance = -1;

        /// <summary>Maximum number of iterations at the end of the stroke.</summary>
        public int EndOfStrokeMaxIterations = 20;

        /// <summary>
        /// Maximum number of outputs generated per call to Update or Predict. Avoids huge outputs if
        /// events arrive with a very long gap (e.g. app suspended and resumed).
        /// </summary>
        public int MaxOutputsPerCall = 100000;

        /// <summary>
        /// Max absolute estimated angle (radians, (0, PI)) traversed per upsampled input step.
        /// -1 (the default) means input is not upsampled for this reason.
        /// </summary>
        public double MaxEstimatedAngleToTraversePerInput = -1;

        public SamplingParams Clone() => (SamplingParams)MemberwiseClone();
    }

    /// <summary>
    /// Parameters used for modeling the non-positional state of the stylus (pressure, tilt, orientation)
    /// once the position has been modeled, by projecting the modeled tip onto the raw input polyline.
    /// </summary>
    public sealed class StylusStateModelerParams
    {
        /// <summary>
        /// false: use the closest point on the polyline. true: cast a pair of rays normal to the stroke
        /// direction and intersect with the polyline (more accurate; required by loop contraction
        /// mitigation). Defaults to false to preserve behaviour for existing uses.
        /// </summary>
        public bool UseStrokeNormalProjection = false;

        public StylusStateModelerParams Clone() => (StylusStateModelerParams)MemberwiseClone();
    }

    /// <summary>Parameters used for smoothing the input to reduce wobble in the prediction.</summary>
    public sealed class WobbleSmootherParams
    {
        /// <summary>If false the wobble smoothing step is skipped and the remaining fields are ignored.</summary>
        public bool IsEnabled = true;

        /// <summary>
        /// Length of the window over which the moving average of speed and position are calculated.
        /// Good starting point: 2.5 / expected inputs per unit time.
        /// </summary>
        public Duration Timeout = new Duration(-1);

        /// <summary>At SpeedFloor the maximum smoothing is applied. Good starting point: 2% of expected input speed.</summary>
        public float SpeedFloor = -1;

        /// <summary>At SpeedCeiling no smoothing is applied. Good starting point: 3% of expected input speed.</summary>
        public float SpeedCeiling = -1;

        public WobbleSmootherParams Clone() => (WobbleSmootherParams)MemberwiseClone();
    }

    /// <summary>Base class of the prediction strategies (the C++ <c>std::variant</c>).</summary>
    public abstract class PredictionParams
    {
        internal abstract PredictionParams CloneInternal();
    }

    /// <summary>
    /// The "stroke end" prediction strategy: models a prediction as though the last seen input was
    /// the end-of-stroke. It uses the same Position/Sampling params as the overall model. It does not
    /// predict substantially into the future, it only quickly "catches up" to the raw input.
    /// </summary>
    public sealed class StrokeEndPredictorParams : PredictionParams
    {
        internal override PredictionParams CloneInternal() => new StrokeEndPredictorParams();
    }

    /// <summary>
    /// The Kalman filter based prediction strategy. Unlike the stroke-end predictor it can predict an
    /// extension of the stroke beyond the last input position, in addition to the "catch up" step.
    /// </summary>
    public sealed class KalmanPredictorParams : PredictionParams
    {
        /// <summary>Variance of the noise inherent to the stroke itself.</summary>
        public double ProcessNoise = -1;

        /// <summary>Variance of the noise that arises from errors in measurement of the stroke.</summary>
        public double MeasurementNoise = -1;

        /// <summary>Minimum number of inputs before the Kalman predictor is considered stable.</summary>
        public int MinStableIteration = 4;

        /// <summary>Maximum number of input timestamps saved to correct for non-uniform time steps.</summary>
        public int MaxTimeSamples = 20;

        /// <summary>
        /// Minimum velocity of the "catch up" part of the prediction (between the last Result and the
        /// estimated state). Good starting point: 3 orders of magnitude below the expected input speed.
        /// </summary>
        public float MinCatchupVelocity = -1;

        /// <summary>Weights of the acceleration (x²) and jerk (x³) terms. Closer to zero = more linear.</summary>
        public float AccelerationWeight = .5f;
        public float JerkWeight = .1f;

        /// <summary>
        /// Hint for the duration of the prediction beyond the last input. The actual duration may be
        /// less, based on the predictor's confidence, but never greater.
        /// </summary>
        public Duration PredictionInterval = new Duration(-1);

        /// <summary>
        /// Parameters of the heuristics used to evaluate confidence in the prediction. Each heuristic
        /// yields a value in [0, 1]; the total confidence is their product.
        /// </summary>
        public sealed class ConfidenceParameters
        {
            /// <summary>Confidence grows with received samples: 0 at none, 1 at DesiredNumberOfSamples.</summary>
            public int DesiredNumberOfSamples = 20;

            /// <summary>Distance between last sample and current estimate: 1 at 0, 0 at >= this value. Start: 1.5 × MeasurementNoise.</summary>
            public float MaxEstimationDistance = -1;

            /// <summary>Speed of the prediction: 0 at MinTravelSpeed, 1 at MaxTravelSpeed. Start: 5% and 25% of input speed.</summary>
            public float MinTravelSpeed = -1;
            public float MaxTravelSpeed = -1;

            /// <summary>Linearity: 1 at zero deviation, BaselineLinearityConfidence at MaxLinearDeviation. Start: 10 × MeasurementNoise.</summary>
            public float MaxLinearDeviation = -1;
            public float BaselineLinearityConfidence = .4f;

            public ConfidenceParameters Clone() => (ConfidenceParameters)MemberwiseClone();
        }

        public ConfidenceParameters Confidence = new ConfidenceParameters();

        internal override PredictionParams CloneInternal()
        {
            var c = (KalmanPredictorParams)MemberwiseClone();
            c.Confidence = Confidence.Clone();
            return c;
        }
    }

    /// <summary>No prediction strategy. Attempting to construct a prediction results in an error.</summary>
    public sealed class DisabledPredictorParams : PredictionParams
    {
        internal override PredictionParams CloneInternal() => new DisabledPredictorParams();
    }

    /// <summary>Temporary params governing experimental changes in behavior; may be removed without warning.</summary>
    public sealed class ExperimentalParams
    {
        public ExperimentalParams Clone() => new ExperimentalParams();
    }

    /// <summary>Convenience collection of all the individual parameter classes.</summary>
    public sealed class StrokeModelParams
    {
        public WobbleSmootherParams WobbleSmoother = new WobbleSmootherParams();
        public PositionModelerParams PositionModeler = new PositionModelerParams();
        public SamplingParams Sampling = new SamplingParams();
        public StylusStateModelerParams StylusStateModeler = new StylusStateModelerParams();
        public PredictionParams Prediction = new StrokeEndPredictorParams();
        public ExperimentalParams Experimental = new ExperimentalParams();

        public StrokeModelParams Clone() => new StrokeModelParams
        {
            WobbleSmoother = WobbleSmoother.Clone(),
            PositionModeler = PositionModeler.Clone(),
            Sampling = Sampling.Clone(),
            StylusStateModeler = StylusStateModeler.Clone(),
            Prediction = Prediction.CloneInternal(),
            Experimental = Experimental.Clone(),
        };

        /// <summary>Returns an error if the given parameters are invalid.</summary>
        public Status Validate() => ParamsValidation.ValidateStrokeModelParams(this);
    }

    /// <summary>Port of params.cc validation functions.</summary>
    public static class ParamsValidation
    {
        // Cap on end_of_stroke_max_iterations; 1000 is way more than anyone needs (default 20).
        private const int MaxEndOfStrokeMaxIterations = 1000;
        // Chosen arbitrarily for what we think a "reasonable" Duration is.
        private static readonly Duration MaxSamplingWindow = new Duration(10000);

        private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        public static Status ValidateLoopContractionMitigationParameters(
            PositionModelerParams.LoopContractionMitigationParameters p)
        {
            if (!p.IsEnabled) return Status.Ok;
            if (p.SpeedLowerBound > p.SpeedUpperBound || p.SpeedLowerBound < 0)
            {
                return Status.InvalidArgument(
                    "LoopContractionMitigationParameters::speed_lower_bound must be smaller or equal to " +
                    "LoopContractionMitigationParameters::speed_upper_bound and greater than or equal to 0. " +
                    "Actual values: lower_bound:" + F(p.SpeedLowerBound) + ", upper_bound: " + F(p.SpeedUpperBound));
            }
            if (p.InterpolationStrengthAtSpeedLowerBound < p.InterpolationStrengthAtSpeedUpperBound ||
                p.InterpolationStrengthAtSpeedLowerBound > 1 ||
                p.InterpolationStrengthAtSpeedUpperBound < 0)
            {
                return Status.InvalidArgument(
                    "LoopContractionMitigationParameters::interpolation_strength_at_speed_lower_bound must be " +
                    "greater or equal to LoopContractionMitigationParameters::interpolation_strength_at_speed_upper_bound " +
                    "and in the interval [0, 1]. Actual values: at_lower_bound:" +
                    F(p.InterpolationStrengthAtSpeedLowerBound) + ", at_upper_bound: " +
                    F(p.InterpolationStrengthAtSpeedUpperBound));
            }
            if (p.MinSpeedSamplingWindow < new Duration(0) || p.MinSpeedSamplingWindow > MaxSamplingWindow)
            {
                return Status.InvalidArgument(
                    "LoopContractionMitigationParameters::min_speed_sampling_window must be in the interval [0, " +
                    F(MaxSamplingWindow.Value) + "]. Actual value: " + F(p.MinSpeedSamplingWindow.Value));
            }
            return Status.Ok;
        }

        public static Status ValidatePositionModelerParams(PositionModelerParams p)
        {
            var s = ValidateLoopContractionMitigationParameters(p.LoopContractionMitigation);
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(p.SpringMassConstant, "PositionModelerParams::spring_mass_constant");
            if (!s.IsOk) return s;
            return Validation.ValidateGreaterThanZero(p.DragConstant, "PositionModelerParams::drag_ratio");
        }

        public static Status ValidateSamplingParams(SamplingParams p)
        {
            var s = Validation.ValidateGreaterThanZero(p.MinOutputRate, "SamplingParams::min_output_rate");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(p.EndOfStrokeStoppingDistance, "SamplingParams::end_of_stroke_stopping_distance");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(p.EndOfStrokeMaxIterations, "SamplingParams::end_of_stroke_max_iterations");
            if (!s.IsOk) return s;
            if (p.EndOfStrokeMaxIterations > MaxEndOfStrokeMaxIterations)
            {
                return Status.InvalidArgument(
                    "SamplingParams::end_of_stroke_max_iterations must be at most " + MaxEndOfStrokeMaxIterations +
                    ". Actual value: " + p.EndOfStrokeMaxIterations);
            }
            s = Validation.ValidateGreaterThanZero(p.MaxOutputsPerCall, "SamplingParams::max_outputs_per_call");
            if (!s.IsOk) return s;
            if (p.MaxEstimatedAngleToTraversePerInput != -1)
            {
                s = Validation.ValidateGreaterThanZero(p.MaxEstimatedAngleToTraversePerInput,
                    "SamplingParams::max_estimated_angle_to_traverse_per_input");
                if (!s.IsOk) return s;
                if (p.MaxEstimatedAngleToTraversePerInput >= Math.PI)
                {
                    return Status.InvalidArgument(
                        "SamplingParams::max_estimated_angle_to_traverse_per_input must be less than kPi (" +
                        F(Math.PI) + "). Actual value: " + F(p.MaxEstimatedAngleToTraversePerInput));
                }
            }
            return Status.Ok;
        }

        public static Status ValidateStylusStateModelerParams(StylusStateModelerParams p) => Status.Ok;

        public static Status ValidateWobbleSmootherParams(WobbleSmootherParams p)
        {
            if (!p.IsEnabled) return Status.Ok;
            var s = Validation.ValidateGreaterThanOrEqualToZero(p.Timeout.Value, "WobbleSmootherParams::timeout");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanOrEqualToZero(p.SpeedFloor, "WobbleSmootherParams::speed_floor");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(p.SpeedCeiling, "WobbleSmootherParams::speed_ceiling");
            if (!s.IsOk) return s;
            if (p.SpeedCeiling < p.SpeedFloor)
            {
                return Status.InvalidArgument(
                    "WobbleSmootherParams::speed_ceiling must be greater than or equal to " +
                    "WobbleSmootherParams::speed_floor (" + F(p.SpeedFloor) + "). Actual value: " + F(p.SpeedCeiling));
            }
            return Status.Ok;
        }

        private static Status ValidateKalmanPredictorParams(KalmanPredictorParams k)
        {
            var s = Validation.ValidateGreaterThanZero(k.ProcessNoise, "KalmanPredictorParams::process_noise");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(k.MeasurementNoise, "KalmanPredictorParams::measurement_noise");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(k.MinStableIteration, "KalmanPredictorParams::min_stable_iteration");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(k.MaxTimeSamples, "KalmanPredictorParams::max_time_samples");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(k.MinCatchupVelocity, "KalmanPredictorParams::min_catchup_velocity");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(k.AccelerationWeight, "KalmanPredictorParams::acceleration_weight");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(k.JerkWeight, "KalmanPredictorParams::jerk_weight");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(k.PredictionInterval.Value, "KalmanPredictorParams::prediction_interval");
            if (!s.IsOk) return s;

            var c = k.Confidence;
            s = Validation.ValidateGreaterThanZero(c.DesiredNumberOfSamples,
                "KalmanPredictorParams::ConfidenceParams::desired_number_of_samples");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanZero(c.MaxEstimationDistance,
                "KalmanPredictorParams::ConfidenceParams::max_estimation_distance");
            if (!s.IsOk) return s;
            s = Validation.ValidateGreaterThanOrEqualToZero(c.MinTravelSpeed,
                "KalmanPredictorParams::ConfidenceParams::min_travel_speed");
            if (!s.IsOk) return s;
            s = Validation.ValidateIsFiniteNumber(c.MaxTravelSpeed,
                "KalmanPredictorParams::ConfidenceParams::max_travel_speed");
            if (!s.IsOk) return s;
            if (c.MaxTravelSpeed < c.MinTravelSpeed)
            {
                return Status.InvalidArgument(
                    "KalmanPredictorParams::ConfidenceParams::max_travel_speed must be greater than or equal to " +
                    "KalmanPredictorParams::ConfidenceParams::min_travel_speed (" + F(c.MinTravelSpeed) +
                    "). Actual value: " + F(c.MaxTravelSpeed));
            }
            s = Validation.ValidateGreaterThanZero(c.MaxLinearDeviation,
                "KalmanPredictorParams::ConfidenceParams::max_linear_deviation");
            if (!s.IsOk) return s;
            if (c.BaselineLinearityConfidence < 0 || c.BaselineLinearityConfidence > 1)
            {
                return Status.InvalidArgument(
                    "KalmanPredictorParams::ConfidenceParams::baseline_linearity_confidence must lie in the " +
                    "interval [0, 1]. Actual value: " + F(c.BaselineLinearityConfidence));
            }
            return Status.Ok;
        }

        public static Status ValidatePredictionParams(PredictionParams p)
        {
            if (p is KalmanPredictorParams k) return ValidateKalmanPredictorParams(k);
            // StrokeEndPredictorParams and DisabledPredictorParams have nothing to validate.
            return Status.Ok;
        }

        public static Status ValidateStrokeModelParams(StrokeModelParams p)
        {
            if (p.PositionModeler.LoopContractionMitigation.IsEnabled &&
                !p.StylusStateModeler.UseStrokeNormalProjection)
            {
                return Status.InvalidArgument(
                    "`StylusStateModelerParams::UseStrokeNormalProjection` must be true if " +
                    "`PositionModelerParams::LoopContractionMitigationParameters::IsEnabled` is true.");
            }
            var s = ValidateWobbleSmootherParams(p.WobbleSmoother);
            if (!s.IsOk) return s;
            s = ValidatePositionModelerParams(p.PositionModeler);
            if (!s.IsOk) return s;
            s = ValidateSamplingParams(p.Sampling);
            if (!s.IsOk) return s;
            s = ValidateStylusStateModelerParams(p.StylusStateModeler);
            if (!s.IsOk) return s;
            return ValidatePredictionParams(p.Prediction);
        }
    }
}
