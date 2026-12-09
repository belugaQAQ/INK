using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 矢量变宽丝带笔迹（Variable-Width Ribbon Stroke）。
    /// 替代 WPF 原生粗糙的圆盘堆叠渲染，通过法线轮廓 + 二次贝塞尔中点平滑 + 圆帽填充
    /// 构造 C1 连续的抗锯齿 StreamGeometry，支持极高自由度的动态笔锋粗细变化，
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
            // pressure in [0.05, 1.0] -> 直径在 0.22x ~ 1.75x 之间平滑变化
            double p = Math.Max(0.05, Math.Min(1.0, pressure));
            double scale = 0.16 + 1.58 * p;
            return Math.Max(0.35, baseDiameter * 0.5 * scale);
        }

        /// <summary>
        /// 构造平滑变宽丝带轮廓（左右轮廓均采用二次贝塞尔中点曲线，两端圆帽闭合）。
        /// </summary>
        public static StreamGeometry BuildRibbonGeometry(IList<StylusPoint> rawPoints, double baseDiameter)
        {
            if (rawPoints == null || rawPoints.Count == 0) return null;

            // 1. 过滤极近重叠点，避免切线退化/法线翻转
            var pts = new List<Point>(rawPoints.Count);
            var radii = new List<double>(rawPoints.Count);

            Point prev = new Point(rawPoints[0].X, rawPoints[0].Y);
            pts.Add(prev);
            radii.Add(ComputeRadius(baseDiameter, rawPoints[0].PressureFactor));

            const double minDistSq = 0.25 * 0.25;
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
            if (n == 1)
            {
                var dotGeo = new StreamGeometry();
                using (var ctx = dotGeo.Open())
                {
                    double r = radii[0];
                    Point c = pts[0];
                    ctx.BeginFigure(new Point(c.X - r, c.Y), true, true);
                    ctx.ArcTo(new Point(c.X + r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.ArcTo(new Point(c.X - r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                }
                dotGeo.Freeze();
                return dotGeo;
            }

            // 2. 计算平滑法线并生成左、右轮廓点
            var left = new Point[n];
            var right = new Point[n];
            Vector lastNormal = new Vector(0, 1);

            for (int i = 0; i < n; i++)
            {
                Vector tangent;
                if (i == 0)
                {
                    tangent = pts[1] - pts[0];
                }
                else if (i == n - 1)
                {
                    tangent = pts[n - 1] - pts[n - 2];
                }
                else
                {
                    Vector t1 = pts[i] - pts[i - 1];
                    Vector t2 = pts[i + 1] - pts[i];
                    double l1 = t1.Length;
                    double l2 = t2.Length;
                    if (l1 > 1e-5) t1 /= l1;
                    if (l2 > 1e-5) t2 /= l2;
                    tangent = t1 + t2;
                    if (tangent.LengthSquared < 1e-6)
                    {
                        tangent = l2 > 1e-5 ? t2 : t1;
                    }
                }

                double len = tangent.Length;
                Vector normal;
                if (len > 1e-5)
                {
                    normal = new Vector(-tangent.Y / len, tangent.X / len);
                    lastNormal = normal;
                }
                else
                {
                    normal = lastNormal;
                }

                double r = radii[i];
                left[i] = new Point(pts[i].X + normal.X * r, pts[i].Y + normal.Y * r);
                right[i] = new Point(pts[i].X - normal.X * r, pts[i].Y - normal.Y * r);
            }

            // 3. 用二次贝塞尔中点曲线拼接左右轮廓 + 起终点半圆帽
            var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(left[0], true, true);

                // 左轮廓（0 -> n-1）
                if (n == 2)
                {
                    ctx.LineTo(left[1], true, false);
                }
                else
                {
                    for (int i = 1; i < n - 1; i++)
                    {
                        Point mid = MidPoint(left[i], left[i + 1]);
                        ctx.QuadraticBezierTo(left[i], mid, true, false);
                    }
                    ctx.LineTo(left[n - 1], true, false);
                }

                // 末端圆帽（left[n-1] -> right[n-1]）
                double endR = radii[n - 1];
                ctx.ArcTo(right[n - 1], new Size(endR, endR), 0, false, SweepDirection.Clockwise, true, false);

                // 右轮廓（n-1 -> 0）
                if (n == 2)
                {
                    ctx.LineTo(right[0], true, false);
                }
                else
                {
                    for (int i = n - 2; i >= 1; i--)
                    {
                        Point mid = MidPoint(right[i], right[i - 1]);
                        ctx.QuadraticBezierTo(right[i], mid, true, false);
                    }
                    ctx.LineTo(right[0], true, false);
                }

                // 起点圆帽（right[0] -> left[0]）
                double startR = radii[0];
                ctx.ArcTo(left[0], new Size(startR, startR), 0, false, SweepDirection.Clockwise, true, false);
            }

            geo.Freeze();
            return geo;
        }

        private static Point MidPoint(Point a, Point b) =>
            new Point((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5);
    }
}
