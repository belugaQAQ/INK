using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace MaterialSymbols
{
    /// <summary>
    /// WPF vector icon control rendering Google Material Symbols (Rounded) with Outlined (FILL=0) and Filled (FILL=1) states.
    /// </summary>
    public class MaterialSymbolIcon : FrameworkElement
    {
        private static readonly ConcurrentDictionary<int, Geometry> _geometryCache =
            new ConcurrentDictionary<int, Geometry>();

        public static readonly DependencyProperty SymbolProperty =
            DependencyProperty.Register(
                nameof(Symbol),
                typeof(MaterialSymbol),
                typeof(MaterialSymbolIcon),
                new FrameworkPropertyMetadata(MaterialSymbol.None, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty IsFilledProperty =
            DependencyProperty.Register(
                nameof(IsFilled),
                typeof(bool),
                typeof(MaterialSymbolIcon),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty =
            TextElement.ForegroundProperty.AddOwner(
                typeof(MaterialSymbolIcon),
                new FrameworkPropertyMetadata(
                    Brushes.Black,
                    FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FontSizeProperty =
            DependencyProperty.Register(
                nameof(FontSize),
                typeof(double),
                typeof(MaterialSymbolIcon),
                new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public MaterialSymbol Symbol
        {
            get => (MaterialSymbol)GetValue(SymbolProperty);
            set => SetValue(SymbolProperty, value);
        }

        public bool IsFilled
        {
            get => (bool)GetValue(IsFilledProperty);
            set => SetValue(IsFilledProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        static MaterialSymbolIcon()
        {
            IsHitTestVisibleProperty.OverrideMetadata(typeof(MaterialSymbolIcon), new UIPropertyMetadata(false));
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double size = double.IsNaN(FontSize) ? 20.0 : FontSize;
            double w = double.IsNaN(Width) ? size : Width;
            double h = double.IsNaN(Height) ? size : Height;
            if (!double.IsInfinity(availableSize.Width)) w = Math.Min(w, availableSize.Width);
            if (!double.IsInfinity(availableSize.Height)) h = Math.Min(h, availableSize.Height);
            return new Size(Math.Max(0, w), Math.Max(0, h));
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            MaterialSymbol sym = Symbol;
            if (sym == MaterialSymbol.None) return;

            Brush fg = Foreground;
            if (fg == null) return;

            Geometry geo = GetOrBuildGeometry(sym, IsFilled);
            if (geo == null) return;

            double boxW = ActualWidth;
            double boxH = ActualHeight;
            if (boxW <= 0 || boxH <= 0) return;

            double minDim = Math.Min(boxW, boxH);
            // Material Symbols 960x960 画布四周自带约 10%~15% 留白，适当放大以匹配原 Segoe Fluent Icons 的视觉大小
            double targetSize = (double.IsNaN(FontSize) ? minDim : FontSize) * 1.22;
            double iconSize = Math.Min(targetSize, minDim * 1.15);
            if (iconSize <= 0) return;

            double scale = iconSize / 960.0;
            double offsetX = (boxW - iconSize) * 0.5;
            double offsetY = (boxH - iconSize) * 0.5;

            drawingContext.PushTransform(new TranslateTransform(offsetX, offsetY));
            drawingContext.PushTransform(new ScaleTransform(scale, scale));
            drawingContext.DrawGeometry(fg, null, geo);
            drawingContext.Pop();
            drawingContext.Pop();
        }

        private static Geometry GetOrBuildGeometry(MaterialSymbol symbol, bool filled)
        {
            int key = ((int)symbol << 1) | (filled ? 1 : 0);
            return _geometryCache.GetOrAdd(key, _ =>
            {
                string pathData = MaterialSymbolData.GetPath(symbol, filled);
                if (string.IsNullOrEmpty(pathData)) return null;

                var parsed = Geometry.Parse(pathData);
                var normalized = parsed.CloneCurrentValue();
                normalized.Transform = new TranslateTransform(0, 960);
                if (normalized.CanFreeze) normalized.Freeze();
                return normalized;
            });
        }
    }
}
