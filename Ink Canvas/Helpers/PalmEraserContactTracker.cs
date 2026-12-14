using System;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 手掌板擦触点跟踪器：5 帧中值滤波防抖 + 几何均值阈值判定 + 3% 尺寸滞回死区。
    /// </summary>
    internal sealed class PalmEraserContactTracker
    {
        private const int HistoryCapacity = 5;
        private const double MinimumContact = 0.5;
        private const double MinimumEraserDimension = 24.0;
        private const double MaximumEraserDimension = 360.0;

        private readonly double[] _widths = new double[HistoryCapacity];
        private readonly double[] _heights = new double[HistoryCapacity];
        private readonly double[] _sorted = new double[HistoryCapacity];
        private int _count;
        private int _next;
        private double _width;
        private double _height;

        public bool IsPalm { get; private set; }

        public void Reset()
        {
            _count = 0;
            _next = 0;
            _width = 0;
            _height = 0;
            IsPalm = false;
        }

        public bool Update(
            double contactWidth,
            double contactHeight,
            double baseBoundsWidth,
            double thresholdWidth,
            double sizeFactor,
            bool isQuadIr,
            bool isCircleShape,
            out double width,
            out double height)
        {
            width = _width;
            height = _height;
            if (!IsValid(contactWidth, contactHeight, baseBoundsWidth, thresholdWidth, sizeFactor))
            {
                return IsPalm;
            }

            _widths[_next] = contactWidth;
            _heights[_next] = contactHeight;
            _next = (_next + 1) % HistoryCapacity;
            _count = Math.Min(_count + 1, HistoryCapacity);

            double medianWidth = Median(_widths);
            double medianHeight = Median(_heights);
            double metric = isQuadIr ? Math.Sqrt(medianWidth * medianHeight) : medianWidth;

            if (!IsPalm && (metric <= baseBoundsWidth || metric <= thresholdWidth))
            {
                return false;
            }

            ComputeEraserSize(medianWidth, medianHeight, sizeFactor, isCircleShape, out width, out height);
            if (IsPalm)
            {
                if (Math.Abs(width - _width) <= Math.Max(1.0, _width * 0.03))
                    width = _width;
                if (Math.Abs(height - _height) <= Math.Max(1.0, _height * 0.03))
                    height = _height;
            }

            _width = width;
            _height = height;
            IsPalm = true;
            return true;
        }

        private double Median(double[] values)
        {
            Array.Copy(values, _sorted, _count);
            Array.Sort(_sorted, 0, _count);
            int middle = _count / 2;
            return _count % 2 == 0
                ? _sorted[middle - 1] + (_sorted[middle] - _sorted[middle - 1]) * 0.5
                : _sorted[middle];
        }

        private static bool IsValid(double width, double height, double baseBoundsWidth, double threshold, double factor)
        {
            return IsFinite(width) && width >= MinimumContact
                && IsFinite(height) && height >= MinimumContact
                && IsFinite(baseBoundsWidth) && baseBoundsWidth > 0
                && IsFinite(threshold) && threshold > 0
                && IsFinite(factor) && factor > 0;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static double Clamp(double value, double min, double max)
        {
            return value < min ? min : (value > max ? max : value);
        }

        private static void ComputeEraserSize(
            double contactWidth,
            double contactHeight,
            double sizeFactor,
            bool isCircleShape,
            out double width,
            out double height)
        {
            double largest = Math.Max(contactWidth, contactHeight);
            double ratio = Math.Min(contactWidth, contactHeight) / largest;
            double scaled = largest * sizeFactor;
            if (isCircleShape)
            {
                // 椭圆面积为外接矩形的 pi/4，做面积补偿使擦除覆盖感一致
                scaled *= Math.Sqrt(4.0 / Math.PI);
            }

            double boundedLargest = Clamp(scaled, MinimumEraserDimension, MaximumEraserDimension);
            double boundedSmallest = Clamp(boundedLargest * ratio, MinimumEraserDimension, MaximumEraserDimension);
            width = contactWidth >= contactHeight ? boundedLargest : boundedSmallest;
            height = contactWidth >= contactHeight ? boundedSmallest : boundedLargest;
        }
    }
}
