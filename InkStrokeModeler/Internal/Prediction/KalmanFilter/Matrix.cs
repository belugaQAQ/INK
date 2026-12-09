// C# port of ink-stroke-modeler (https://github.com/google/ink-stroke-modeler)
// Original work Copyright 2022 Google LLC, licensed under the Apache License 2.0.
using System;

namespace InkStrokeModeler
{
    /// <summary>A 4-vector of doubles (internal/prediction/kalman_filter/matrix.h).</summary>
    internal struct Vec4
    {
        public double M0, M1, M2, M3;

        public Vec4(double a, double b, double c, double d)
        {
            M0 = a; M1 = b; M2 = c; M3 = d;
        }

        public double this[int i]
        {
            get
            {
                switch (i)
                {
                    case 0: return M0;
                    case 1: return M1;
                    case 2: return M2;
                    case 3: return M3;
                    default: throw new IndexOutOfRangeException();
                }
            }
            set
            {
                switch (i)
                {
                    case 0: M0 = value; break;
                    case 1: M1 = value; break;
                    case 2: M2 = value; break;
                    case 3: M3 = value; break;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public static double Dot(Vec4 l, Vec4 r)
        {
            double result = 0;
            for (int i = 0; i < 4; ++i) result += l[i] * r[i];
            return result;
        }

        public static Vec4 operator +(Vec4 l, Vec4 r)
        {
            Vec4 result = default;
            for (int i = 0; i < 4; ++i) result[i] = l[i] + r[i];
            return result;
        }

        public static Vec4 operator *(Vec4 v, double k)
        {
            Vec4 result = default;
            for (int i = 0; i < 4; ++i) result[i] = v[i] * k;
            return result;
        }

        public static Vec4 operator /(Vec4 v, double k)
        {
            Vec4 result = default;
            for (int i = 0; i < 4; ++i) result[i] = v[i] / k;
            return result;
        }

        /// <summary>Row-vector times matrix: result[i] = sum_j v[j] * m(j, i).</summary>
        public static Vec4 operator *(Vec4 v, Matrix4 m)
        {
            Vec4 result = default;
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    result[i] += v[j] * m[j, i];
            return result;
        }
    }

    /// <summary>
    /// A 4x4 matrix of doubles. Treated as an immutable value (every operator allocates a new matrix).
    /// </summary>
    internal sealed class Matrix4
    {
        private readonly double[] _a = new double[16];

        /// <summary>Identity matrix, like the default C++ constructor.</summary>
        public Matrix4()
        {
            for (int i = 0; i < 4; ++i) _a[i * 4 + i] = 1;
        }

        public Matrix4(double m00, double m01, double m02, double m03,
                       double m10, double m11, double m12, double m13,
                       double m20, double m21, double m22, double m23,
                       double m30, double m31, double m32, double m33)
        {
            _a[0] = m00; _a[1] = m01; _a[2] = m02; _a[3] = m03;
            _a[4] = m10; _a[5] = m11; _a[6] = m12; _a[7] = m13;
            _a[8] = m20; _a[9] = m21; _a[10] = m22; _a[11] = m23;
            _a[12] = m30; _a[13] = m31; _a[14] = m32; _a[15] = m33;
        }

        public static Matrix4 Zero() => new Matrix4(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        public double this[int row, int col]
        {
            get => _a[row * 4 + col];
            private set => _a[row * 4 + col] = value;
        }

        public Matrix4 Transpose()
        {
            var r = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    r[i, j] = this[j, i];
            return r;
        }

        public static Matrix4 OuterProduct(Vec4 l, Vec4 r)
        {
            var m = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    m[i, j] = l[i] * r[j];
            return m;
        }

        public static Matrix4 operator *(Matrix4 l, Matrix4 r)
        {
            var m = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    for (int k = 0; k < 4; ++k)
                        m[i, j] += l[i, k] * r[k, j];
            return m;
        }

        public static Matrix4 operator +(Matrix4 l, Matrix4 r)
        {
            var m = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    m[i, j] = l[i, j] + r[i, j];
            return m;
        }

        public static Matrix4 operator -(Matrix4 l, Matrix4 r)
        {
            var m = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    m[i, j] = l[i, j] - r[i, j];
            return m;
        }

        public static Matrix4 operator *(Matrix4 l, double k)
        {
            var m = Zero();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    m[i, j] = l[i, j] * k;
            return m;
        }

        /// <summary>Matrix times column vector.</summary>
        public static Vec4 operator *(Matrix4 m, Vec4 v)
        {
            Vec4 result = default;
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    result[i] += v[j] * m[i, j];
            return result;
        }
    }
}
