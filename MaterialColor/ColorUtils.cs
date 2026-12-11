using System;

namespace MaterialColor
{
    public static class ColorUtils
    {
        private static readonly double[][] SrgbToXyz =
        {
            new[] { 0.41233895, 0.35762064, 0.18051042 },
            new[] { 0.2126,     0.7152,     0.0722 },
            new[] { 0.01932141, 0.11916382, 0.95034478 },
        };

        private static readonly double[][] XyzToSrgb =
        {
            new[] {  3.2413774792388685, -1.5376652402851851, -0.49885366846268053 },
            new[] { -0.9691452513005321,  1.8758853451067872,  0.04156585616912061 },
            new[] {  0.05562093689691305, -0.20395524564742123, 1.0571799111220335 },
        };

        public static readonly double[] WhitePointD65 = { 95.047, 100.0, 108.883 };

        public static uint ArgbFromRgb(int red, int green, int blue)
        {
            return (0xFFu << 24) | (((uint)ClampInt(0, 255, red)) << 16) | (((uint)ClampInt(0, 255, green)) << 8) | (uint)ClampInt(0, 255, blue);
        }

        public static uint ArgbFromHex(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) throw new ArgumentException("Hex color cannot be empty.", nameof(hex));
            string clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6)
            {
                return 0xFF000000u | Convert.ToUInt32(clean, 16);
            }
            if (clean.Length == 8)
            {
                return Convert.ToUInt32(clean, 16);
            }
            throw new ArgumentException("Invalid hex color: " + hex, nameof(hex));
        }

        public static string HexFromArgb(uint argb) => "#" + (argb & 0x00FFFFFFu).ToString("X6");

        public static int AlphaFromArgb(uint argb) => (int)((argb >> 24) & 0xFFu);
        public static int RedFromArgb(uint argb) => (int)((argb >> 16) & 0xFFu);
        public static int GreenFromArgb(uint argb) => (int)((argb >> 8) & 0xFFu);
        public static int BlueFromArgb(uint argb) => (int)(argb & 0xFFu);

        public static double Linearized(int rgbComponent)
        {
            double normalized = rgbComponent / 255.0;
            return normalized <= 0.040449936
                ? normalized / 12.92 * 100.0
                : Math.Pow((normalized + 0.055) / 1.055, 2.4) * 100.0;
        }

        public static int Delinearized(double rgbComponent)
        {
            double normalized = rgbComponent / 100.0;
            double delinearized = normalized <= 0.0031308
                ? normalized * 12.92
                : 1.055 * Math.Pow(normalized, 1.0 / 2.4) - 0.055;
            return ClampInt(0, 255, (int)Math.Round(delinearized * 255.0));
        }

        public static uint ArgbFromLinrgb(double[] linrgb)
        {
            return ArgbFromRgb(
                Delinearized(linrgb[0]),
                Delinearized(linrgb[1]),
                Delinearized(linrgb[2]));
        }

        public static double[] XyzFromArgb(uint argb)
        {
            double r = Linearized(RedFromArgb(argb));
            double g = Linearized(GreenFromArgb(argb));
            double b = Linearized(BlueFromArgb(argb));
            return MatrixMultiply(new[] { r, g, b }, SrgbToXyz);
        }

        public static uint ArgbFromXyz(double x, double y, double z)
        {
            double[] lin = MatrixMultiply(new[] { x, y, z }, XyzToSrgb);
            return ArgbFromLinrgb(lin);
        }

        public static double LstarFromY(double y)
        {
            double e = 216.0 / 24389.0;
            double kappa = 24389.0 / 27.0;
            double yNormalized = y / 100.0;
            double fy = yNormalized <= e ? (kappa * yNormalized + 16.0) / 116.0 : Math.Pow(yNormalized, 1.0 / 3.0);
            return 116.0 * fy - 16.0;
        }

        public static double YFromLstar(double lstar)
        {
            double ke = 8.0;
            if (lstar > ke)
            {
                double ft = (lstar + 16.0) / 116.0;
                return ft * ft * ft * 100.0;
            }
            return lstar / (24389.0 / 27.0) * 100.0;
        }

        public static double LstarFromArgb(uint argb)
        {
            double y = XyzFromArgb(argb)[1];
            return LstarFromY(y);
        }

        public static uint ArgbFromLstar(double lstar)
        {
            double y = YFromLstar(lstar);
            int component = Delinearized(y);
            return ArgbFromRgb(component, component, component);
        }

        public static double ContrastRatioOfTones(double t1, double t2)
        {
            double y1 = YFromLstar(ClampDouble(0.0, 100.0, t1));
            double y2 = YFromLstar(ClampDouble(0.0, 100.0, t2));
            double lighter = Math.Max(y1, y2);
            double darker = Math.Min(y1, y2);
            return (lighter + 5.0) / (darker + 5.0);
        }

        public static double[] MatrixMultiply(double[] row, double[][] matrix)
        {
            double a = row[0] * matrix[0][0] + row[1] * matrix[0][1] + row[2] * matrix[0][2];
            double b = row[0] * matrix[1][0] + row[1] * matrix[1][1] + row[2] * matrix[1][2];
            double c = row[0] * matrix[2][0] + row[1] * matrix[2][1] + row[2] * matrix[2][2];
            return new[] { a, b, c };
        }

        public static double SanitizeDegreesDouble(double degrees)
        {
            degrees %= 360.0;
            if (degrees < 0.0) degrees += 360.0;
            return degrees;
        }

        public static double RotationDirection(double from, double to)
        {
            double increasingDifference = SanitizeDegreesDouble(to - from);
            return increasingDifference <= 180.0 ? 1.0 : -1.0;
        }

        public static double DifferenceDegrees(double a, double b)
        {
            return 180.0 - Math.Abs(Math.Abs(a - b) - 180.0);
        }

        public static double ClampDouble(double min, double max, double input)
        {
            if (input < min) return min;
            if (input > max) return max;
            return input;
        }

        public static int ClampInt(int min, int max, int input)
        {
            if (input < min) return min;
            if (input > max) return max;
            return input;
        }

        public static double Lerp(double start, double stop, double amount)
        {
            return (1.0 - amount) * start + amount * stop;
        }
    }
}
