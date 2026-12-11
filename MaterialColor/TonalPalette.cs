using System.Collections.Generic;

namespace MaterialColor
{
    public sealed class TonalPalette
    {
        private readonly Dictionary<int, uint> _cache = new Dictionary<int, uint>();

        public double Hue { get; }
        public double Chroma { get; }

        private TonalPalette(double hue, double chroma)
        {
            Hue = hue;
            Chroma = chroma;
        }

        public static TonalPalette FromHueAndChroma(double hue, double chroma) => new TonalPalette(hue, chroma);

        public static TonalPalette FromInt(uint argb)
        {
            var hct = Hct.FromInt(argb);
            return new TonalPalette(hct.Hue, hct.Chroma);
        }

        public uint Tone(int tone)
        {
            tone = ColorUtils.ClampInt(0, 100, tone);
            if (_cache.TryGetValue(tone, out uint argb)) return argb;
            argb = Hct.From(Hue, Chroma, tone).Argb;
            _cache[tone] = argb;
            return argb;
        }

        public Hct GetHct(double tone) => Hct.From(Hue, Chroma, tone);
    }
}
