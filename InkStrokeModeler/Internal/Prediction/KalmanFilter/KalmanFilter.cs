// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;

namespace InkStrokeModeler
{
    /// <summary>
    /// Generates a state estimation based upon observations, which can then be used to compute predicted
    /// values. Port of internal/prediction/kalman_filter/kalman_filter.{h,cc}.
    /// </summary>
    internal sealed class KalmanFilter
    {
        // Estimate of the latent state (symbol X).
        private Vec4 _stateEstimation;
        // Covariance of the difference between prior predicted and posterior estimated latent state (P).
        private Matrix4 _errorCovariance = new Matrix4();
        // State transition matrix (F), derived from basic physics.
        private readonly Matrix4 _stateTransition;
        // Process noise covariance (Q).
        private readonly Matrix4 _processNoiseCovariance;
        // Vector to transform estimate to measurement (H).
        private readonly Vec4 _measurementVector;
        // Measurement noise variance (R).
        private readonly double _measurementNoiseVariance;
        // First iteration at which the filter is considered stable.
        private readonly int _minStableIteration;
        // Number of update iterations that have occurred.
        private int _iterNum;

        public KalmanFilter(Matrix4 stateTransition, Matrix4 processNoiseCovariance, Vec4 measurementVector,
                            double measurementNoiseVariance, int minStableIteration)
        {
            _stateTransition = stateTransition;
            _processNoiseCovariance = processNoiseCovariance;
            _measurementVector = measurementVector;
            _measurementNoiseVariance = measurementNoiseVariance;
            _minStableIteration = minStableIteration;
            _iterNum = 0;
        }

        public Vec4 StateEstimation => _stateEstimation;

        /// <summary>True only if the filter has seen enough data to be considered stable.</summary>
        public bool Stable => _iterNum >= _minStableIteration;

        /// <summary>Number of times Update() has been called since the last Reset().</summary>
        public int NumIterations => _iterNum;

        private void Predict()
        {
            // X = F * X
            _stateEstimation = _stateTransition * _stateEstimation;
            // P = F * P * F' + Q
            _errorCovariance = _stateTransition * _errorCovariance * _stateTransition.Transpose() +
                               _processNoiseCovariance;
        }

        public void Update(double observation)
        {
            if (_iterNum++ == 0)
            {
                // Only the state estimation is updated in the first iteration.
                _stateEstimation[0] = observation;
                return;
            }
            Predict();

            // Y = z - H * X
            double y = observation - Vec4.Dot(_measurementVector, _stateEstimation);
            // S = H * P * H' + R
            double s = Vec4.Dot(_measurementVector * _errorCovariance, _measurementVector) + _measurementNoiseVariance;
            // K = P * H' * inv(S)
            Vec4 kalmanGain = _measurementVector * _errorCovariance / s;

            // X = X + K * Y
            _stateEstimation = _stateEstimation + kalmanGain * y;

            // I_KH = eye(P) - K * H
            Matrix4 iKh = new Matrix4() - Matrix4.OuterProduct(kalmanGain, _measurementVector);

            // P = I_KH * P * I_KH' + K * R * K'
            _errorCovariance = iKh * _errorCovariance * iKh.Transpose() +
                               Matrix4.OuterProduct(kalmanGain, kalmanGain) * _measurementNoiseVariance;
        }

        public void Reset()
        {
            _stateEstimation = new Vec4(0, 0, 0, 0);
            _errorCovariance = new Matrix4(); // identity
            _iterNum = 0;
        }

        /// <summary>Deep copy (the matrices are immutable values, so sharing them is safe).</summary>
        public KalmanFilter Clone()
        {
            var c = new KalmanFilter(_stateTransition, _processNoiseCovariance, _measurementVector,
                                     _measurementNoiseVariance, _minStableIteration)
            {
                _stateEstimation = _stateEstimation,
                _errorCovariance = _errorCovariance,
                _iterNum = _iterNum,
            };
            return c;
        }
    }

    /// <summary>
    /// Predicts one dimension of stylus movement with one Kalman filter. Port of
    /// internal/prediction/kalman_filter/axis_predictor.{h,cc}.
    /// </summary>
    internal sealed class AxisPredictor
    {
        private const int PositionIndex = 0;
        private const int VelocityIndex = 1;
        private const int AccelerationIndex = 2;
        private const int JerkIndex = 3;

        // The filter assumes uniform time steps of 1; KalmanPredictor corrects for the real dt.
        private const double Dt = 1.0;
        private const double DtSquared = Dt * Dt;
        private const double DtCubed = Dt * Dt * Dt;

        private KalmanFilter _filter;

        public AxisPredictor(double processNoise, double measurementNoise, int minStableIteration)
        {
            _filter = MakeKalmanFilter(processNoise, measurementNoise, minStableIteration);
        }

        private AxisPredictor() { }

        private static KalmanFilter MakeKalmanFilter(double processNoise, double measurementNoise, int minStableIteration)
        {
            // State translation matrix is basic physics:
            //   new_pos = pos + v*dt + 1/2*a*dt^2 + 1/6*J*dt^3; new_v = v + a*dt + 1/2*J*dt^2;
            //   new_a = a + J*dt; new_j = J.
            var stateTransition = new Matrix4(
                1, Dt, .5 * DtSquared, 1.0 / 6 * DtCubed,
                0, 1, Dt, .5 * DtSquared,
                0, 0, 1, Dt,
                0, 0, 0, 1);

            // The system noise is modeled as a noisy force on the pen; this describes its impact on each state.
            var processNoiseVector = new Vec4(1.0 / 6 * DtCubed, 0.5 * DtSquared, Dt, 1.0);
            Matrix4 processNoiseCovariance = Matrix4.OuterProduct(processNoiseVector, processNoiseVector) * processNoise;

            // The sensor only detects location, so measurement only impacts the position.
            var measurementVector = new Vec4(1.0, 0.0, 0.0, 0.0);

            return new KalmanFilter(stateTransition, processNoiseCovariance, measurementVector,
                                    measurementNoise, minStableIteration);
        }

        public bool Stable => _filter.Stable;
        public void Reset() => _filter.Reset();
        public void Update(double observation) => _filter.Update(observation);
        public int NumIterations => _filter.NumIterations;
        public double GetPosition() => _filter.StateEstimation[PositionIndex];
        public double GetVelocity() => _filter.StateEstimation[VelocityIndex];
        public double GetAcceleration() => _filter.StateEstimation[AccelerationIndex];
        public double GetJerk() => _filter.StateEstimation[JerkIndex];

        public AxisPredictor Clone() => new AxisPredictor { _filter = _filter.Clone() };
    }
}
