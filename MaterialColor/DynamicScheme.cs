using System;

namespace MaterialColor
{
    public enum ThemeVariant
    {
        Monochrome = 0,
        Neutral = 1,
        TonalSpot = 2,
        Vibrant = 3,
        Expressive = 4,
        Fidelity = 5,
        Content = 6,
        Rainbow = 7,
        FruitSalad = 8,
    }

    public enum ContrastLevel
    {
        Standard = 0,
        Medium = 1,
        High = 2,
    }

    public sealed class DynamicScheme
    {
        public const uint DefaultBlueSeed = 0xFF4285F4u;

        public uint SourceColorArgb { get; }
        public Hct SourceColorHct { get; }
        public ThemeVariant Variant { get; }
        public bool IsDark { get; }
        public double ContrastValue { get; }

        public TonalPalette PrimaryPalette { get; }
        public TonalPalette SecondaryPalette { get; }
        public TonalPalette TertiaryPalette { get; }
        public TonalPalette NeutralPalette { get; }
        public TonalPalette NeutralVariantPalette { get; }
        public TonalPalette ErrorPalette { get; }

        public uint Primary { get; }
        public uint OnPrimary { get; }
        public uint PrimaryContainer { get; }
        public uint OnPrimaryContainer { get; }
        public uint Secondary { get; }
        public uint OnSecondary { get; }
        public uint SecondaryContainer { get; }
        public uint OnSecondaryContainer { get; }
        public uint Tertiary { get; }
        public uint OnTertiary { get; }
        public uint TertiaryContainer { get; }
        public uint OnTertiaryContainer { get; }
        public uint Error { get; }
        public uint OnError { get; }
        public uint ErrorContainer { get; }
        public uint OnErrorContainer { get; }
        public uint Background { get; }
        public uint OnBackground { get; }
        public uint Surface { get; }
        public uint OnSurface { get; }
        public uint SurfaceVariant { get; }
        public uint OnSurfaceVariant { get; }
        public uint SurfaceContainerLowest { get; }
        public uint SurfaceContainerLow { get; }
        public uint SurfaceContainer { get; }
        public uint SurfaceContainerHigh { get; }
        public uint SurfaceContainerHighest { get; }
        public uint Outline { get; }
        public uint OutlineVariant { get; }
        public uint InverseSurface { get; }
        public uint InverseOnSurface { get; }
        public uint InversePrimary { get; }
        public uint SurfaceTint { get; }
        public uint Shadow { get; }
        public uint Scrim { get; }

        public DynamicScheme(
            uint sourceColorArgb = DefaultBlueSeed,
            bool isDark = false,
            ThemeVariant variant = ThemeVariant.TonalSpot,
            ContrastLevel contrast = ContrastLevel.Standard)
        {
            SourceColorArgb = sourceColorArgb;
            SourceColorHct = Hct.FromInt(sourceColorArgb);
            Variant = variant;
            IsDark = isDark;
            ContrastValue = contrast == ContrastLevel.High ? 1.0 : (contrast == ContrastLevel.Medium ? 0.5 : 0.0);

            double hue = SourceColorHct.Hue;
            double chroma = SourceColorHct.Chroma;

            switch (variant)
            {
                case ThemeVariant.Monochrome:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    break;
                case ThemeVariant.Neutral:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, IsBlue(hue) ? 12.0 : 8.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(hue, IsBlue(hue) ? 6.0 : 4.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(RotateHue(hue, new[] { 0.0, 38.0, 105.0, 161.0, 204.0, 278.0, 333.0, 360.0 }, new[] { -32.0, 26.0, 10.0, -39.0, 24.0, -15.0, -32.0 }), 20.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, 1.4);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, 1.4 * 2.2);
                    break;
                case ThemeVariant.Vibrant:
                {
                    double secHue = RotateHue(hue, new[] { 0.0, 38.0, 105.0, 140.0, 333.0, 360.0 }, new[] { -14.0, 10.0, -14.0, 10.0, -14.0 });
                    double terHue = RotateHue(hue, new[] { 0.0, 38.0, 71.0, 105.0, 140.0, 161.0, 253.0, 333.0, 360.0 }, new[] { -72.0, 35.0, 24.0, -24.0, 62.0, 50.0, 62.0, -72.0 });
                    double neuHue = secHue;
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, 74.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(secHue, 56.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(terHue, 56.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(neuHue, 28.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(neuHue, 28.0 * 1.29);
                    break;
                }
                case ThemeVariant.Expressive:
                {
                    double neuHue = RotateHue(hue, new[] { 0.0, 71.0, 124.0, 253.0, 278.0, 300.0, 360.0 }, new[] { 10.0, 0.0, 10.0, 0.0, 10.0, 0.0 });
                    double neuChroma = isDark ? (IsYellow(neuHue) ? 6.0 : 14.0) : 18.0;
                    double nvMult = (neuHue >= 105.0 && neuHue < 125.0) ? 1.6 : 2.3;
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, isDark ? 36.0 : 48.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(RotateHue(hue, new[] { 0.0, 105.0, 140.0, 204.0, 253.0, 278.0, 300.0, 333.0, 360.0 }, new[] { -160.0, 155.0, -100.0, 96.0, -96.0, -156.0, -165.0, -160.0 }), isDark ? 16.0 : 24.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(RotateHue(hue, new[] { 0.0, 105.0, 140.0, 204.0, 253.0, 278.0, 300.0, 333.0, 360.0 }, new[] { -165.0, 160.0, -105.0, 101.0, -101.0, -160.0, -170.0, -165.0 }), 48.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(neuHue, neuChroma);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(neuHue, neuChroma * nvMult);
                    break;
                }
                case ThemeVariant.Fidelity:
                case ThemeVariant.Content:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, chroma);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(hue, Math.Max(chroma - 32.0, chroma * 0.5));
                    TertiaryPalette = TonalPalette.FromHueAndChroma(ColorUtils.SanitizeDegreesDouble(hue + 60.0), chroma);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, chroma / 8.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, chroma / 8.0 + 4.0);
                    break;
                case ThemeVariant.Rainbow:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, 48.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(hue, 16.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(ColorUtils.SanitizeDegreesDouble(hue + 60.0), 24.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, 0.0);
                    break;
                case ThemeVariant.FruitSalad:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(ColorUtils.SanitizeDegreesDouble(hue - 50.0), 48.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(ColorUtils.SanitizeDegreesDouble(hue - 50.0), 36.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(hue, 36.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, 10.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, 16.0);
                    break;
                case ThemeVariant.TonalSpot:
                default:
                    PrimaryPalette = TonalPalette.FromHueAndChroma(hue, isDark ? 26.0 : 32.0);
                    SecondaryPalette = TonalPalette.FromHueAndChroma(hue, 16.0);
                    TertiaryPalette = TonalPalette.FromHueAndChroma(RotateHue(hue, new[] { 0.0, 20.0, 71.0, 161.0, 333.0, 360.0 }, new[] { -40.0, 48.0, -32.0, 40.0, -32.0 }), 28.0);
                    NeutralPalette = TonalPalette.FromHueAndChroma(hue, 5.0);
                    NeutralVariantPalette = TonalPalette.FromHueAndChroma(hue, 5.0 * 1.7);
                    break;
            }

            double errorHue = PiecewiseHue(hue, new[] { 0.0, 3.0, 13.0, 23.0, 33.0, 43.0, 153.0, 273.0, 360.0 }, new[] { 12.0, 22.0, 32.0, 12.0, 22.0, 32.0, 22.0, 12.0 });
            double errorChroma = variant == ThemeVariant.Vibrant ? 80.0 : (variant == ThemeVariant.Expressive ? 64.0 : (variant == ThemeVariant.Neutral ? 50.0 : 60.0));
            ErrorPalette = TonalPalette.FromHueAndChroma(errorHue, errorChroma);

            double surfaceChromaMult = NeutralSurfaceMultiplier(variant, NeutralPalette.Hue, isDark);
            int surfaceTone = isDark ? 4 : (IsYellow(NeutralPalette.Hue) ? 99 : (variant == ThemeVariant.Vibrant ? 97 : 98));
            int lowestTone = isDark ? 0 : 100;
            int lowTone = isDark ? 6 : (IsYellow(NeutralPalette.Hue) ? 98 : (variant == ThemeVariant.Vibrant ? 95 : 96));
            int containerTone = isDark ? 9 : (IsYellow(NeutralPalette.Hue) ? 96 : (variant == ThemeVariant.Vibrant ? 92 : 94));
            int highTone = isDark ? 12 : (IsYellow(NeutralPalette.Hue) ? 94 : (variant == ThemeVariant.Vibrant ? 90 : 92));
            int highestTone = isDark ? 15 : (IsYellow(NeutralPalette.Hue) ? 92 : (variant == ThemeVariant.Vibrant ? 88 : 90));

            Surface = NeutralPalette.Tone(surfaceTone);
            Background = Surface;
            SurfaceContainerLowest = NeutralPalette.Tone(lowestTone);
            SurfaceContainerLow = ToneWithChroma(NeutralPalette, lowTone, surfaceChromaMult);
            SurfaceContainer = ToneWithChroma(NeutralPalette, containerTone, surfaceChromaMult);
            SurfaceContainerHigh = ToneWithChroma(NeutralPalette, highTone, surfaceChromaMult);
            SurfaceContainerHighest = ToneWithChroma(NeutralPalette, highestTone, surfaceChromaMult);
            SurfaceVariant = SurfaceContainerHighest;

            double onSurfaceMult = variant == ThemeVariant.Vibrant ? 1.1 : (variant == ThemeVariant.TonalSpot ? 1.7 : (variant == ThemeVariant.Neutral ? 2.2 : 1.6));
            double onSurfaceBaseTone = variant == ThemeVariant.Vibrant
                ? FindMaxChromaTone(NeutralPalette.Hue, NeutralPalette.Chroma * 1.1, 0, 100)
                : highestTone;
            double onSurfaceTone = EnsureContrast(onSurfaceBaseTone, highestTone, isDark ? 11.0 : 9.0, isDark);
            OnSurface = ToneWithChroma(NeutralPalette, onSurfaceTone, onSurfaceMult);
            OnBackground = OnSurface;

            double onSurfaceVarMult = variant == ThemeVariant.Vibrant ? 1.0 : (variant == ThemeVariant.TonalSpot ? 1.7 : (variant == ThemeVariant.Neutral ? 2.2 : 1.6));
            double onSurfaceVarTone = EnsureContrast(highestTone, highestTone, isDark ? 6.0 : 4.5, isDark);
            OnSurfaceVariant = ToneWithChroma(NeutralPalette, onSurfaceVarTone, onSurfaceVarMult);

            double outlineTone = EnsureContrast(highestTone, highestTone, isDark ? 3.0 : 3.0, isDark);
            Outline = ToneWithChroma(NeutralPalette, outlineTone, onSurfaceVarMult);
            double outlineVarTone = isDark ? Math.Min(45, highestTone + 18) : Math.Max(65, highestTone - 18);
            OutlineVariant = ToneWithChroma(NeutralPalette, outlineVarTone, onSurfaceVarMult);

            double priTone = GetPrimaryTone2025(variant, PrimaryPalette, isDark);
            priTone = EnsureContrast(priTone, highestTone, 4.5, isDark);
            Primary = PrimaryPalette.Tone((int)Math.Round(priTone));

            double onPriTone = EnsureContrast(priTone, priTone, 6.0, !isDark);
            OnPrimary = PrimaryPalette.Tone((int)Math.Round(onPriTone));

            double priContTone = GetPrimaryContainerTone2025(variant, PrimaryPalette, isDark);
            PrimaryContainer = PrimaryPalette.Tone((int)Math.Round(priContTone));
            double onPriContTone = EnsureContrast(priContTone, priContTone, 6.0, priContTone < 50.0);
            OnPrimaryContainer = PrimaryPalette.Tone((int)Math.Round(onPriContTone));

            double secTone = EnsureContrast(isDark ? 80.0 : FindMaxChromaTone(SecondaryPalette.Hue, SecondaryPalette.Chroma, 0, 90), highestTone, 4.5, isDark);
            Secondary = SecondaryPalette.Tone((int)Math.Round(secTone));
            OnSecondary = SecondaryPalette.Tone((int)Math.Round(EnsureContrast(secTone, secTone, 6.0, !isDark)));
            double secContTone = isDark ? 25.0 : 90.0;
            SecondaryContainer = SecondaryPalette.Tone((int)Math.Round(secContTone));
            OnSecondaryContainer = SecondaryPalette.Tone((int)Math.Round(EnsureContrast(secContTone, secContTone, 6.0, !isDark)));

            double terTone = EnsureContrast(isDark ? 85.0 : FindMaxChromaTone(TertiaryPalette.Hue, TertiaryPalette.Chroma, 0, 90), highestTone, 4.5, isDark);
            Tertiary = TertiaryPalette.Tone((int)Math.Round(terTone));
            OnTertiary = TertiaryPalette.Tone((int)Math.Round(EnsureContrast(terTone, terTone, 6.0, !isDark)));
            double terContTone = isDark ? 30.0 : 90.0;
            TertiaryContainer = TertiaryPalette.Tone((int)Math.Round(terContTone));
            OnTertiaryContainer = TertiaryPalette.Tone((int)Math.Round(EnsureContrast(terContTone, terContTone, 6.0, !isDark)));

            double errTone = isDark
                ? FindMinChromaTone(ErrorPalette.Hue, ErrorPalette.Chroma, 0, 98)
                : FindMaxChromaTone(ErrorPalette.Hue, ErrorPalette.Chroma, 0, 100);
            errTone = EnsureContrast(errTone, highestTone, 4.5, isDark);
            Error = ErrorPalette.Tone((int)Math.Round(errTone));
            OnError = ErrorPalette.Tone((int)Math.Round(EnsureContrast(errTone, errTone, 6.0, !isDark)));
            double errContTone = isDark ? 30.0 : 90.0;
            ErrorContainer = ErrorPalette.Tone((int)Math.Round(errContTone));
            OnErrorContainer = ErrorPalette.Tone((int)Math.Round(EnsureContrast(errContTone, errContTone, 6.0, !isDark)));

            InverseSurface = NeutralPalette.Tone(isDark ? 98 : 4);
            InverseOnSurface = NeutralPalette.Tone(isDark ? 10 : 95);
            InversePrimary = PrimaryPalette.Tone(isDark ? 40 : 80);

            SurfaceTint = Primary;
            Shadow = 0xFF000000u;
            Scrim = 0xFF000000u;
        }

        private static double GetPrimaryTone2025(ThemeVariant variant, TonalPalette primary, bool isDark)
        {
            if (variant == ThemeVariant.Neutral) return isDark ? 80.0 : 40.0;
            if (variant == ThemeVariant.TonalSpot) return isDark ? 80.0 : FindMaxChromaTone(primary.Hue, primary.Chroma, 0, 100);
            if (variant == ThemeVariant.Expressive) return FindMaxChromaTone(primary.Hue, primary.Chroma, 0, IsYellow(primary.Hue) ? 25 : (IsCyan(primary.Hue) ? 88 : 98));
            if (variant == ThemeVariant.Vibrant) return FindMaxChromaTone(primary.Hue, primary.Chroma, 0, IsCyan(primary.Hue) ? 88 : 98);
            return isDark ? 80.0 : 40.0;
        }

        private static double GetPrimaryContainerTone2025(ThemeVariant variant, TonalPalette primary, bool isDark)
        {
            if (variant == ThemeVariant.Neutral) return isDark ? 30.0 : 90.0;
            if (variant == ThemeVariant.TonalSpot) return isDark ? FindMinChromaTone(primary.Hue, primary.Chroma, 35, 93) : FindMaxChromaTone(primary.Hue, primary.Chroma, 0, 90);
            if (variant == ThemeVariant.Expressive) return isDark ? FindMaxChromaTone(primary.Hue, primary.Chroma, 30, 93) : FindMaxChromaTone(primary.Hue, primary.Chroma, 78, IsCyan(primary.Hue) ? 88 : 90);
            if (variant == ThemeVariant.Vibrant) return isDark ? FindMinChromaTone(primary.Hue, primary.Chroma, 66, 93) : FindMaxChromaTone(primary.Hue, primary.Chroma, 66, IsCyan(primary.Hue) ? 88 : 93);
            return isDark ? 30.0 : 90.0;
        }

        private static double NeutralSurfaceMultiplier(ThemeVariant variant, double neutralHue, bool isDark)
        {
            if (variant == ThemeVariant.Neutral) return 1.6;
            if (variant == ThemeVariant.TonalSpot) return 1.4;
            if (variant == ThemeVariant.Vibrant) return 1.15;
            if (variant == ThemeVariant.Expressive) return IsYellow(neutralHue) ? 1.6 : 1.3;
            return 1.0;
        }

        private static uint ToneWithChroma(TonalPalette palette, double tone, double chromaMultiplier)
        {
            int t = ColorUtils.ClampInt(0, 100, (int)Math.Round(tone));
            if (Math.Abs(chromaMultiplier - 1.0) < 0.001) return palette.Tone(t);
            return Hct.From(palette.Hue, palette.Chroma * chromaMultiplier, t).Argb;
        }

        private static double EnsureContrast(double startTone, double bgTone, double targetRatio, bool preferLighter)
        {
            if (ColorUtils.ContrastRatioOfTones(startTone, bgTone) >= targetRatio) return startTone;
            int step = preferLighter ? 1 : -1;
            int t = ColorUtils.ClampInt(0, 100, (int)Math.Round(startTone));
            while (t >= 0 && t <= 100)
            {
                if (ColorUtils.ContrastRatioOfTones(t, bgTone) >= targetRatio) return t;
                t += step;
            }
            return preferLighter ? 100.0 : 0.0;
        }

        private static double FindMaxChromaTone(double hue, double targetChroma, int lowerBound, int upperBound)
        {
            double bestTone = lowerBound;
            double bestChroma = -1.0;
            for (int t = upperBound; t >= lowerBound; t--)
            {
                double c = Hct.From(hue, targetChroma, t).Chroma;
                if (c >= targetChroma - 0.5) return t;
                if (c > bestChroma)
                {
                    bestChroma = c;
                    bestTone = t;
                }
            }
            return bestTone;
        }

        private static double FindMinChromaTone(double hue, double targetChroma, int lowerBound, int upperBound)
        {
            double bestTone = lowerBound;
            double bestChroma = -1.0;
            for (int t = lowerBound; t <= upperBound; t++)
            {
                double c = Hct.From(hue, targetChroma, t).Chroma;
                if (c >= targetChroma - 0.5) return t;
                if (c > bestChroma)
                {
                    bestChroma = c;
                    bestTone = t;
                }
            }
            return bestTone;
        }

        private static bool IsYellow(double hue) => hue >= 105.0 && hue < 125.0;
        private static bool IsCyan(double hue) => hue >= 170.0 && hue < 207.0;
        private static bool IsBlue(double hue) => hue >= 250.0 && hue < 270.0;

        private static double RotateHue(double sourceHue, double[] hues, double[] rotations)
        {
            for (int i = 0; i < hues.Length - 1; i++)
            {
                if (sourceHue >= hues[i] && sourceHue < hues[i + 1])
                {
                    return ColorUtils.SanitizeDegreesDouble(sourceHue + rotations[i]);
                }
            }
            return sourceHue;
        }

        private static double PiecewiseHue(double sourceHue, double[] hues, double[] outHues)
        {
            for (int i = 0; i < hues.Length - 1; i++)
            {
                if (sourceHue >= hues[i] && sourceHue < hues[i + 1])
                {
                    return outHues[i];
                }
            }
            return sourceHue;
        }
    }
}
