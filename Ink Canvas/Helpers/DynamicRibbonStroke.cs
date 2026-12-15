using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 精确外公切线胶囊（Tapered Capsule）变宽笔迹渲染器。
    /// - 节点处用顺时针圆平滑衔接，相邻两圆之间用外公切四边形连接；
    /// - 四边形通过 2D 叉积强制统一为顺时针绕序（与圆同向），在 Nonzero 填充规则下 100% 实心无镂空、无拉链、无拐角尖刺；
    /// - 100% 兼容 InkCanvas 的擦除、选中、变换与 TimeMachine 撤销重做。
    /// </summary>
    public class DynamicRibbonStroke : Stroke
    {
        /// <summary>
        /// PressureFactor 到半径倍率的换算系数：
        /// DynamicStrokeHelper 将相对倍率 scale (0.08 ~ 1.20) 编码为 PressureFactor = scale / PressureToScaleFactor。
        /// </summary>
        public const double PressureToScaleFactor = 1.5;

        private static readonly ConcurrentDictionary<Color, SolidColorBrush> _brushCache =
            new ConcurrentDictionary<Color, SolidColorBrush>();

        public static SolidColorBrush GetFrozenBrush(Color color)
        {
            return _brushCache.GetOrAdd(color, c =>
            {
                var b = new SolidColorBrush(c);
                if (b.CanFreeze) b.Freeze();
                return b;
            });
        }

        private readonly EventHandler _pointsChangedHandler;
        private StreamGeometry _cachedGeometry;
        private int _cachedPointCount = -1;
        private double _cachedWidth = -1;
        private Point _cachedFirstPoint;
        private Point _cachedLastPoint;
        private float _cachedLastPressure = -1;

        public DynamicRibbonStroke(StylusPointCollection stylusPoints)
            : base(stylusPoints)
        {
            _pointsChangedHandler = (_, __) => InvalidateGeometryCache();
            StylusPointsChanged += _pointsChangedHandler;
            if (StylusPoints != null) StylusPoints.Changed += _pointsChangedHandler;
            DrawingAttributesChanged += (_, __) => InvalidateGeometryCache();
        }

        public DynamicRibbonStroke(StylusPointCollection stylusPoints, DrawingAttributes drawingAttributes)
            : base(stylusPoints, drawingAttributes)
        {
            _pointsChangedHandler = (_, __) => InvalidateGeometryCache();
            StylusPointsChanged += _pointsChangedHandler;
            if (StylusPoints != null) StylusPoints.Changed += _pointsChangedHandler;
            DrawingAttributesChanged += (_, __) => InvalidateGeometryCache();
        }

        protected override void OnStylusPointsReplaced(StylusPointsReplacedEventArgs e)
        {
            if (e != null)
            {
                if (e.PreviousStylusPoints != null) e.PreviousStylusPoints.Changed -= _pointsChangedHandler;
                if (e.NewStylusPoints != null) e.NewStylusPoints.Changed += _pointsChangedHandler;
            }
            InvalidateGeometryCache();
            base.OnStylusPointsReplaced(e);
        }

        public static Stroke UpgradeIfModeled(Stroke stroke, bool forceRibbon = false)
        {
            if (stroke == null || stroke is DynamicRibbonStroke) return stroke;
            if (stroke.DrawingAttributes != null && stroke.DrawingAttributes.IsHighlighter) return stroke;
            if (!forceRibbon && !stroke.ContainsPropertyData(DynamicStrokeHelper.ModeledPropertyGuid)) return stroke;

            var ribbon = new DynamicRibbonStroke(stroke.StylusPoints.Clone(), stroke.DrawingAttributes.Clone());
            foreach (Guid guid in stroke.GetPropertyDataIds())
            {
                ribbon.AddPropertyData(guid, stroke.GetPropertyData(guid));
            }
            if (!ribbon.ContainsPropertyData(DynamicStrokeHelper.ModeledPropertyGuid))
            {
                ribbon.AddPropertyData(DynamicStrokeHelper.ModeledPropertyGuid, true);
            }
            return ribbon;
        }

        public static StrokeCollection UpgradeModeledStrokes(StrokeCollection strokes, bool forceRibbon = false)
        {
            if (strokes == null || strokes.Count == 0) return strokes;
            var upgraded = new StrokeCollection();
            for (int i = 0; i < strokes.Count; i++)
            {
                upgraded.Add(UpgradeIfModeled(strokes[i], forceRibbon));
            }
            return upgraded;
        }

        public void InvalidateGeometryCache()
        {
            _cachedGeometry = null;
        }

        public override Stroke Clone()
        {
            var cloned = new DynamicRibbonStroke(StylusPoints.Clone(), DrawingAttributes.Clone());
            foreach (Guid guid in GetPropertyDataIds())
            {
                cloned.AddPropertyData(guid, GetPropertyData(guid));
            }
            return cloned;
        }

        protected override void DrawCore(DrawingContext drawingContext, DrawingAttributes drawingAttributes)
        {
            if (drawingContext == null || drawingAttributes == null) return;
            if (drawingAttributes.IsHighlighter)
            {
                base.DrawCore(drawingContext, drawingAttributes);
                return;
            }

            StylusPointCollection pts = StylusPoints;
            if (pts == null || pts.Count == 0) return;

            double baseDiameter = Math.Max(1.0, (drawingAttributes.Width + drawingAttributes.Height) * 0.5);
            Brush brush = GetFrozenBrush(drawingAttributes.Color);

            if (pts.Count == 1)
            {
                double r = ComputeRadius(baseDiameter, pts[0].PressureFactor);
                drawingContext.DrawEllipse(brush, null, new Point(pts[0].X, pts[0].Y), r, r);
                return;
            }

            Point firstPt = new Point(pts[0].X, pts[0].Y);
            Point lastPt = new Point(pts[pts.Count - 1].X, pts[pts.Count - 1].Y);
            float lastP = pts[pts.Count - 1].PressureFactor;

            if (_cachedGeometry == null
                || _cachedPointCount != pts.Count
                || Math.Abs(_cachedWidth - baseDiameter) > 0.001
                || _cachedFirstPoint != firstPt
                || _cachedLastPoint != lastPt
                || Math.Abs(_cachedLastPressure - lastP) > 0.001f)
            {
                _cachedGeometry = BuildRibbonGeometry(pts, baseDiameter);
                _cachedPointCount = pts.Count;
                _cachedWidth = baseDiameter;
                _cachedFirstPoint = firstPt;
                _cachedLastPoint = lastPt;
                _cachedLastPressure = lastP;
            }

            if (_cachedGeometry != null)
            {
                drawingContext.DrawGeometry(brush, null, _cachedGeometry);
            }
        }

        private static double ComputeRadius(double baseDiameter, float pressure)
        {
            double scale = Math.Max(0.08, Math.Min(1.5, pressure * PressureToScaleFactor));
            return Math.Max(0.4, baseDiameter * 0.5 * scale);
        }

        /// <summary>
        /// 用同向绕序的精确外公切线胶囊构造 100% 实心、零镂空、零拐角尖刺的抗锯齿 StreamGeometry。
        /// </summary>
        public static StreamGeometry BuildRibbonGeometry(IList<StylusPoint> rawPoints, double baseDiameter)
        {
            if (rawPoints == null || rawPoints.Count == 0) return null;

            var pts = new List<Point>(rawPoints.Count);
            var radii = new List<double>(rawPoints.Count);

            Point prev = new Point(rawPoints[0].X, rawPoints[0].Y);
            pts.Add(prev);
            radii.Add(ComputeRadius(baseDiameter, rawPoints[0].PressureFactor));

            const double minDistSq = 0.2 * 0.2;
            for (int i = 1; i < rawPoints.Count; i++)
            {
                Point cur = new Point(rawPoints[i].X, rawPoints[i].Y);
                double dx = cur.X - prev.X;
                double dy = cur.Y - prev.Y;
                bool isLast = (i == rawPoints.Count - 1);
                if (dx * dx + dy * dy >= minDistSq || isLast)
                {
                    if (isLast && dx * dx + dy * dy < 1e-6 && pts.Count > 1)
                    {
                        radii[radii.Count - 1] = ComputeRadius(baseDiameter, rawPoints[i].PressureFactor);
                    }
                    else
                    {
                        pts.Add(cur);
                        radii.Add(ComputeRadius(baseDiameter, rawPoints[i].PressureFactor));
                        prev = cur;
                    }
                }
            }

            int n = pts.Count;
            var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = geo.Open())
            {
                if (n == 1)
                {
                    DrawCircleCW(ctx, pts[0], radii[0]);
                }
                else
                {
                    DrawCircleCW(ctx, pts[0], radii[0]);

                    for (int i = 0; i < n - 1; i++)
                    {
                        Point p0 = pts[i];
                        Point p1 = pts[i + 1];
                        double r0 = radii[i];
                        double r1 = radii[i + 1];

                        double dx = p1.X - p0.X;
                        double dy = p1.Y - p0.Y;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        double dr = r0 - r1;

                        DrawCircleCW(ctx, p1, r1);

                        if (d <= Math.Abs(dr) + 1e-5)
                        {
                            continue;
                        }

                        double ux = dx / d;
                        double uy = dy / d;
                        double nx = -uy;
                        double ny = ux;

                        double cosA = dr / d;
                        double sinA = Math.Sqrt(Math.Max(0.0, 1.0 - cosA * cosA));

                        double lvx = ux * cosA + nx * sinA;
                        double lvy = uy * cosA + ny * sinA;
                        double rvx = ux * cosA - nx * sinA;
                        double rvy = uy * cosA - ny * sinA;

                        Point aL = new Point(p0.X + r0 * lvx, p0.Y + r0 * lvy);
                        Point bL = new Point(p1.X + r1 * lvx, p1.Y + r1 * lvy);
                        Point bR = new Point(p1.X + r1 * rvx, p1.Y + r1 * rvy);
                        Point aR = new Point(p0.X + r0 * rvx, p0.Y + r0 * rvy);

                        // 在 WPF 屏幕坐标（Y 向下）中，顺时针绕序满足 2D 叉积 (p1-p0) x (p2-p0) > 0。
                        // 强制与 DrawCircleCW 保持同向（正绕数），杜绝 Nonzero 填充正负抵消镂空！
                        double cross = (bL.X - aL.X) * (bR.Y - aL.Y) - (bL.Y - aL.Y) * (bR.X - aL.X);
                        if (cross >= 0)
                        {
                            ctx.BeginFigure(aL, true, true);
                            ctx.LineTo(bL, false, false);
                            ctx.LineTo(bR, false, false);
                            ctx.LineTo(aR, false, false);
                        }
                        else
                        {
                            ctx.BeginFigure(aL, true, true);
                            ctx.LineTo(aR, false, false);
                            ctx.LineTo(bR, false, false);
                            ctx.LineTo(bL, false, false);
                        }
                    }
                }
            }

            geo.Freeze();
            return geo;
        }

        private static void DrawCircleCW(StreamGeometryContext ctx, Point c, double r)
        {
            Size s = new Size(r, r);
            ctx.BeginFigure(new Point(c.X - r, c.Y), true, true);
            ctx.ArcTo(new Point(c.X + r, c.Y), s, 0, false, SweepDirection.Clockwise, false, false);
            ctx.ArcTo(new Point(c.X - r, c.Y), s, 0, false, SweepDirection.Clockwise, false, false);
        }
    }
}
