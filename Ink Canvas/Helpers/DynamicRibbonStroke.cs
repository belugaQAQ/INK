using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 精确外公切线胶囊（Tapered Capsule）变宽笔迹渲染器。
    /// 相邻两采样圆 (P0, r0) -> (P1, r1) 之间按解析几何外公切线连接，并在节点处以圆平滑衔接：
    /// 数学上保证在任意急转弯、发卡弯、回钩处均 100% 光滑相切，彻底杜绝法线翻转、尖刺和拧麻花，
    /// 同时 100% 兼容 InkCanvas 的擦除、选中、变换与 TimeMachine 撤销重做。
    /// </summary>
    public class DynamicRibbonStroke : Stroke
    {
        private StreamGeometry _cachedGeometry;
        private int _cachedPointCount = -1;
        private double _cachedWidth = -1;
        private Point _cachedFirstPoint;
        private Point _cachedLastPoint;
        private float _cachedLastPressure = -1;

        public DynamicRibbonStroke(StylusPointCollection stylusPoints)
            : base(stylusPoints)
        {
            StylusPointsChanged += (_, __) => InvalidateGeometryCache();
            StylusPoints.Changed += (_, __) => InvalidateGeometryCache();
            DrawingAttributesChanged += (_, __) => InvalidateGeometryCache();
        }

        public DynamicRibbonStroke(StylusPointCollection stylusPoints, DrawingAttributes drawingAttributes)
            : base(stylusPoints, drawingAttributes)
        {
            StylusPointsChanged += (_, __) => InvalidateGeometryCache();
            StylusPoints.Changed += (_, __) => InvalidateGeometryCache();
            DrawingAttributesChanged += (_, __) => InvalidateGeometryCache();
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
            Brush brush = new SolidColorBrush(drawingAttributes.Color);
            if (brush.CanFreeze) brush.Freeze();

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
            // pressure = 0.5 -> 1.0x 设定笔宽；克制的钢笔粗细区间（约 0.42x ~ 1.38x）
            double p = Math.Max(0.05, Math.Min(1.0, pressure));
            double scale = 0.36 + 1.28 * p;
            return Math.Max(0.45, baseDiameter * 0.5 * scale);
        }

        /// <summary>
        /// 用精确外公切线胶囊（Tapered Capsule）构造零自交、零拐角尖刺的平滑抗锯齿 StreamGeometry。
        /// </summary>
        public static StreamGeometry BuildRibbonGeometry(IList<StylusPoint> rawPoints, double baseDiameter)
        {
            if (rawPoints == null || rawPoints.Count == 0) return null;

            // 1. 过滤极近重叠点（< 0.35px），保持首尾点完整
            var pts = new List<Point>(rawPoints.Count);
            var radii = new List<double>(rawPoints.Count);

            Point prev = new Point(rawPoints[0].X, rawPoints[0].Y);
            pts.Add(prev);
            radii.Add(ComputeRadius(baseDiameter, rawPoints[0].PressureFactor));

            const double minDistSq = 0.35 * 0.35;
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
                    DrawCircle(ctx, pts[0], radii[0]);
                }
                else
                {
                    // 起点圆帽
                    DrawCircle(ctx, pts[0], radii[0]);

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

                        // 始终补上端点圆关节，保证任意角度拐弯 100% 圆润无缺口无尖刺
                        DrawCircle(ctx, p1, r1);

                        if (d <= Math.Abs(dr) + 1e-5)
                        {
                            // 一个圆完全包含另一个圆，无需外公切四边形
                            continue;
                        }

                        // 外公切线解析解：cos(alpha) = (r0 - r1) / d, sin(alpha) = sqrt(1 - cos^2)
                        double ux = dx / d;
                        double uy = dy / d;
                        double nx = -uy;
                        double ny = ux;

                        double cosA = dr / d;
                        double sinA = Math.Sqrt(Math.Max(0.0, 1.0 - cosA * cosA));

                        // 左侧与右侧外公切法向量
                        double lvx = ux * cosA + nx * sinA;
                        double lvy = uy * cosA + ny * sinA;
                        double rvx = ux * cosA - nx * sinA;
                        double rvy = uy * cosA - ny * sinA;

                        Point aL = new Point(p0.X + r0 * lvx, p0.Y + r0 * lvy);
                        Point bL = new Point(p1.X + r1 * lvx, p1.Y + r1 * lvy);
                        Point bR = new Point(p1.X + r1 * rvx, p1.Y + r1 * rvy);
                        Point aR = new Point(p0.X + r0 * rvx, p0.Y + r0 * rvy);

                        ctx.BeginFigure(aL, true, true);
                        ctx.LineTo(bL, false, false);
                        ctx.LineTo(bR, false, false);
                        ctx.LineTo(aR, false, false);
                    }
                }
            }

            geo.Freeze();
            return geo;
        }

        private static void DrawCircle(StreamGeometryContext ctx, Point c, double r)
        {
            Size s = new Size(r, r);
            ctx.BeginFigure(new Point(c.X - r, c.Y), true, true);
            ctx.ArcTo(new Point(c.X + r, c.Y), s, 0, false, SweepDirection.Clockwise, false, false);
            ctx.ArcTo(new Point(c.X - r, c.Y), s, 0, false, SweepDirection.Clockwise, false, false);
        }
    }
}
