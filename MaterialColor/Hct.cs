using System;

namespace MaterialColor
{
    public sealed class ViewingConditions
    {
        public static readonly ViewingConditions Default = Make(
            ColorUtils.WhitePointD65,
            200.0 / Math.PI * ColorUtils.YFromLstar(50.0) / 100.0,
            50.0,
            2.0,
            false);

        public double Aw { get; }
        public double Nbb { get; }
        public double Ncb { get; }
        public double C { get; }
        public double Nc { get; }
        public double[] RgbD { get; }
        public double Fl { get; }
        public double FlRoot { get; }
        public double Z { get; }
        public double N { get; }

        private ViewingConditions(double n, double aw, double nbb, double ncb, double c, double nc, double[] rgbD, double fl, double flRoot, double z)
        {
            N = n;
            Aw = aw;
            Nbb = nbb;
            Ncb = ncb;
            C = c;
            Nc = nc;
            RgbD = rgbD;
            Fl = fl;
            FlRoot = flRoot;
            Z = z;
        }

        public static ViewingConditions Make(double[] whitePoint, double adaptingLuminance, double backgroundLstar, double surround, bool discountingIlluminant)
        {
            double[][] matrix = Cam16.XyzToCam16Rgb;
            double[] rgbW = ColorUtils.MatrixMultiply(whitePoint, matrix);
            double f = 0.8 + surround / 10.0;
            double c = f >= 0.9
                ? ColorUtils.Lerp(0.59, 0.69, (f - 0.9) * 10.0)
                : ColorUtils.Lerp(0.525, 0.59, (f - 0.8) * 10.0);
            double d = discountingIlluminant
                ? 1.0
                : f * (1.0 - 1.0 / 3.6 * Math.Exp((-adaptingLuminance - 42.0) / 92.0));
            d = ColorUtils.ClampDouble(0.0, 1.0, d);
            double nc = f;
            double[] rgbD =
            {
                d * (100.0 / rgbW[0]) + 1.0 - d,
                d * (100.0 / rgbW[1]) + 1.0 - d,
                d * (100.0 / rgbW[2]) + 1.0 - d,
            };
            double k = 1.0 / (5.0 * adaptingLuminance + 1.0);
            double k4 = k * k * k * k;
            double k4F = 1.0 - k4;
            double fl = k4 * adaptingLuminance + 0.1 * k4F * k4F * Math.Pow(5.0 * adaptingLuminance, 1.0 / 3.0);
            double n = ColorUtils.YFromLstar(backgroundLstar) / whitePoint[1];
            double z = 1.48 + Math.Sqrt(n);
            double nbb = 0.725 / Math.Pow(n, 0.2);
            double ncb = nbb;
            double[] rgbAFactors =
            {
                Math.Pow(fl * rgbD[0] * rgbW[0] / 100.0, 0.42),
                Math.Pow(fl * rgbD[1] * rgbW[1] / 100.0, 0.42),
                Math.Pow(fl * rgbD[2] * rgbW[2] / 100.0, 0.42),
            };
            double[] rgbA =
            {
                400.0 * rgbAFactors[0] / (rgbAFactors[0] + 27.13),
                400.0 * rgbAFactors[1] / (rgbAFactors[1] + 27.13),
                400.0 * rgbAFactors[2] / (rgbAFactors[2] + 27.13),
            };
            double aw = (2.0 * rgbA[0] + rgbA[1] + 0.05 * rgbA[2]) * nbb;
            return new ViewingConditions(n, aw, nbb, ncb, c, nc, rgbD, fl, Math.Pow(fl, 0.25), z);
        }
    }

    public sealed class Cam16
    {
        internal static readonly double[][] XyzToCam16Rgb =
        {
            new[] {  0.401288,  0.650173, -0.051461 },
            new[] { -0.250268,  1.204414,  0.045854 },
            new[] { -0.002079,  0.048952,  0.953127 },
        };

        private static readonly double[][] Cam16RgbToXyz =
        {
            new[] {  1.86206786, -1.01125463,  0.14918677 },
            new[] {  0.38752654,  0.62144744, -0.00897398 },
            new[] { -0.01584150, -0.03412294,  1.04996444 },
        };

        public double Hue { get; }
        public double Chroma { get; }
        public double J { get; }
        public double Q { get; }
        public double M { get; }
        public double S { get; }

        private Cam16(double hue, double chroma, double j, double q, double m, double s)
        {
            Hue = hue;
            Chroma = chroma;
            J = j;
            Q = q;
            M = m;
            S = s;
        }

        public static Cam16 FromInt(uint argb)
        {
            double[] xyz = ColorUtils.XyzFromArgb(argb);
            var vc = ViewingConditions.Default;
            double[] rgbT = ColorUtils.MatrixMultiply(xyz, XyzToCam16Rgb);
            double rD = vc.RgbD[0] * rgbT[0];
            double gD = vc.RgbD[1] * rgbT[1];
            double bD = vc.RgbD[2] * rgbT[2];

            double rAf = Math.Pow(vc.Fl * Math.Abs(rD) / 100.0, 0.42);
            double gAf = Math.Pow(vc.Fl * Math.Abs(gD) / 100.0, 0.42);
            double bAf = Math.Pow(vc.Fl * Math.Abs(bD) / 100.0, 0.42);

            double rA = Math.Sign(rD) * 400.0 * rAf / (rAf + 27.13);
            double gA = Math.Sign(gD) * 400.0 * gAf / (gAf + 27.13);
            double bA = Math.Sign(bD) * 400.0 * bAf / (bAf + 27.13);

            double a = (11.0 * rA + -12.0 * gA + bA) / 11.0;
            double b = (rA + gA - 2.0 * bA) / 9.0;
            double u = (20.0 * rA + 20.0 * gA + 21.0 * bA) / 20.0;
            double p2 = (40.0 * rA + 20.0 * gA + bA) / 20.0;

            double atan2 = Math.Atan2(b, a);
            double atanDegrees = atan2 * 180.0 / Math.PI;
            double hue = atanDegrees < 0 ? atanDegrees + 360.0 : (atanDegrees >= 360.0 ? atanDegrees - 360.0 : atanDegrees);
            double hueRadians = hue * Math.PI / 180.0;

            double ac = p2 * vc.Nbb;
            double j = 100.0 * Math.Pow(ac / vc.Aw, vc.C * vc.Z);
            double q = (4.0 / vc.C) * Math.Sqrt(j / 100.0) * (vc.Aw + 4.0) * vc.FlRoot;
            double huePrime = hue < 20.14 ? hue + 360.0 : hue;
            double eHue = 0.25 * (Math.Cos(huePrime * Math.PI / 180.0 + 2.0) + 3.8);
            double p1 = 50000.0 / 13.0 * eHue * vc.Nc * vc.Ncb;
            double t = p1 * Math.Sqrt(a * a + b * b) / (u + 0.305);
            double alpha = Math.Pow(t, 0.9) * Math.Pow(1.64 - Math.Pow(0.29, vc.N), 0.73);
            double c = alpha * Math.Sqrt(j / 100.0);
            double m = c * vc.FlRoot;
            double s = 50.0 * Math.Sqrt(alpha * vc.C / (vc.Aw + 4.0));
            return new Cam16(hue, c, j, q, m, s);
        }

        public static uint ToInt(double j, double c, double h)
        {
            var vc = ViewingConditions.Default;
            double alpha = (c == 0.0 || j == 0.0) ? 0.0 : c / Math.Sqrt(j / 100.0);
            double t = Math.Pow(alpha / Math.Pow(1.64 - Math.Pow(0.29, vc.N), 0.73), 1.0 / 0.9);
            double hRad = h * Math.PI / 180.0;
            double eHue = 0.25 * (Math.Cos(hRad + 2.0) + 3.8);
            double ac = vc.Aw * Math.Pow(j / 100.0, 1.0 / vc.C / vc.Z);
            double p1 = eHue * (50000.0 / 13.0) * vc.Nc * vc.Ncb;
            double p2 = ac / vc.Nbb;

            double hSin = Math.Sin(hRad);
            double hCos = Math.Cos(hRad);

            double gamma = 23.0 * (p2 + 0.305) * t / (23.0 * p1 + 11.0 * t * hCos + 108.0 * t * hSin);
            double a = gamma * hCos;
            double b = gamma * hSin;

            double rA = (460.0 * p2 + 451.0 * a + 288.0 * b) / 1403.0;
            double gA = (460.0 * p2 - 891.0 * a - 261.0 * b) / 1403.0;
            double bA = (460.0 * p2 - 220.0 * a - 6300.0 * b) / 1403.0;

            double rCBase = Math.Max(0.0, 27.13 * Math.Abs(rA) / (400.0 - Math.Abs(rA)));
            double rC = Math.Sign(rA) * (100.0 / vc.Fl) * Math.Pow(rCBase, 1.0 / 0.42);
            double gCBase = Math.Max(0.0, 27.13 * Math.Abs(gA) / (400.0 - Math.Abs(gA)));
            double gC = Math.Sign(gA) * (100.0 / vc.Fl) * Math.Pow(gCBase, 1.0 / 0.42);
            double bCBase = Math.Max(0.0, 27.13 * Math.Abs(bA) / (400.0 - Math.Abs(bA)));
            double bC = Math.Sign(bA) * (100.0 / vc.Fl) * Math.Pow(bCBase, 1.0 / 0.42);

            double rF = rC / vc.RgbD[0];
            double gF = gC / vc.RgbD[1];
            double bF = bC / vc.RgbD[2];

            double[] xyz = ColorUtils.MatrixMultiply(new[] { rF, gF, bF }, Cam16RgbToXyz);
            return ColorUtils.ArgbFromXyz(xyz[0], xyz[1], xyz[2]);
        }
    }

    public sealed class Hct
    {
        public double Hue { get; private set; }
        public double Chroma { get; private set; }
        public double Tone { get; private set; }
        public uint Argb { get; private set; }

        private Hct(uint argb)
        {
            SetInternalState(argb);
        }

        private void SetInternalState(uint argb)
        {
            Argb = argb;
            var cam = Cam16.FromInt(argb);
            Hue = cam.Hue;
            Chroma = cam.Chroma;
            Tone = ColorUtils.LstarFromArgb(argb);
        }

        public static Hct FromInt(uint argb) => new Hct(argb);

        public static Hct From(double hue, double chroma, double tone)
        {
            uint argb = SolveToInt(hue, chroma, tone);
            return new Hct(argb);
        }

        private static uint SolveToInt(double hue, double chroma, double tone)
        {
            if (chroma < 0.0001 || tone <= 0.0 || tone >= 100.0)
            {
                return ColorUtils.ArgbFromLstar(ColorUtils.ClampDouble(0.0, 100.0, tone));
            }

            hue = ColorUtils.SanitizeDegreesDouble(hue);
            uint exact = FindCamByJ(hue, chroma, tone, out bool foundExact);
            if (foundExact) return exact;

            // Binary search maximum achievable chroma inside sRGB gamut for (hue, tone)
            double low = 0.0;
            double high = chroma;
            uint best = ColorUtils.ArgbFromLstar(tone);
            for (int i = 0; i < 16; i++)
            {
                double mid = 0.5 * (low + high);
                uint candidate = FindCamByJ(hue, mid, tone, out bool ok);
                if (ok)
                {
                    best = candidate;
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }
            return best;
        }

        private static uint FindCamByJ(double hue, double chroma, double tone, out bool inGamut)
        {
            double low = 0.0;
            double high = 100.0;
            uint best = 0;
            double bestDelta = double.MaxValue;

            for (int i = 0; i < 18; i++)
            {
                double mid = 0.5 * (low + high);
                uint argb = Cam16.ToInt(mid, chroma, hue);
                double lstar = ColorUtils.LstarFromArgb(argb);
                double delta = Math.Abs(tone - lstar);

                // Check whether Cam16 -> sRGB round-trips within tolerance (meaning inside sRGB gamut)
                var roundTrip = Cam16.FromInt(argb);
                double hueDelta = ColorUtils.DifferenceDegrees(hue, roundTrip.Hue);
                double chromaDelta = Math.Abs(chroma - roundTrip.Chroma);

                if (delta < bestDelta && hueDelta < 4.0 && chromaDelta < 2.5)
                {
                    bestDelta = delta;
                    best = argb;
                }

                if (lstar < tone) low = mid;
                else high = mid;
            }

            inGamut = best != 0 && bestDelta < 1.0;
            return best;
        }
    }
}
