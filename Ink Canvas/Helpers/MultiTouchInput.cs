using System;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    public class VisualCanvas : FrameworkElement
    {
        protected override Visual GetVisualChild(int index)
        {
            return Visual;
        }

        protected override int VisualChildrenCount => 1;

        public VisualCanvas(DrawingVisual visual)
        {
            Visual = visual;
            IsHitTestVisible = false;
            AddVisualChild(visual);
        }

        public DrawingVisual Visual { get; }
    }

    /// <summary>
    ///     用于显示笔迹的类
    /// </summary>
    public class StrokeVisual : DrawingVisual
    {
        /// <summary>
        ///     创建显示笔迹的类
        /// </summary>
        public StrokeVisual() : this(new DrawingAttributes()
        {
            Color = Colors.Red,
            //FitToCurve = true,
            Width = 3,
            Height = 3
        })
        {
        }

        /// <summary>
        ///     创建显示笔迹的类
        /// </summary>
        /// <param name="drawingAttributes"></param>
        /// <param name="useRibbonRenderer">是否使用高质量矢量变宽丝带渲染（动态笔锋模式）</param>
        public StrokeVisual(DrawingAttributes drawingAttributes, bool useRibbonRenderer = false)
        {
            _drawingAttributes = drawingAttributes;
            _useRibbonRenderer = useRibbonRenderer;
        }

        /// <summary>
        ///     设置或获取显示的笔迹
        /// </summary>
        public Stroke Stroke { set; get; }

        /// <summary>
        ///     在笔迹中添加点
        /// </summary>
        /// <param name="point"></param>
        public void Add(StylusPoint point)
        {
            if (Stroke == null)
            {
                var collection = new StylusPointCollection { point };
                Stroke = _useRibbonRenderer
                    ? (Stroke)new DynamicRibbonStroke(collection, _drawingAttributes)
                    : new Stroke(collection) { DrawingAttributes = _drawingAttributes };
            }
            else
            {
                Stroke.StylusPoints.Add(point);
            }
        }

        /// <summary>
        ///     增量更新实时预览（已冻结前缀块追加为静态子 Visual，仅重绘常数长度的活跃尾部）
        /// </summary>
        public void UpdatePreview(DynamicPreviewFrame frame)
        {
            try
            {
                if (_useRibbonRenderer && !_drawingAttributes.IsHighlighter)
                {
                    double baseDia = Math.Max(1.0, (_drawingAttributes.Width + _drawingAttributes.Height) * 0.5);
                    Brush brush = DynamicRibbonStroke.GetFrozenBrush(_drawingAttributes.Color);

                    if (frame.FrozenChunk != null && frame.FrozenChunk.Count > 0)
                    {
                        var chunkGeo = DynamicRibbonStroke.BuildRibbonGeometry(frame.FrozenChunk, baseDia);
                        if (chunkGeo != null)
                        {
                            var chunkVisual = new DrawingVisual();
                            using (var dc = chunkVisual.RenderOpen())
                            {
                                dc.DrawGeometry(brush, null, chunkGeo);
                            }
                            Children.Add(chunkVisual);
                        }
                    }

                    if (frame.TailPoints != null && frame.TailPoints.Count > 0)
                    {
                        var tailGeo = DynamicRibbonStroke.BuildRibbonGeometry(frame.TailPoints, baseDia);
                        using (var dc = RenderOpen())
                        {
                            if (tailGeo != null) dc.DrawGeometry(brush, null, tailGeo);
                        }
                    }
                    return;
                }

                if (frame.TailPoints != null)
                {
                    ReplaceAndRedraw(frame.TailPoints);
                }
            }
            catch { }
        }

        /// <summary>
        ///     直接用完整的动态笔锋点集刷新实时预览（零相位双向笔锋）
        /// </summary>
        public void ReplaceAndRedraw(StylusPointCollection points)
        {
            if (points == null || points.Count == 0) return;
            try
            {
                if (Children.Count > 0) Children.Clear();
                if (_useRibbonRenderer && !_drawingAttributes.IsHighlighter)
                {
                    if (Stroke is DynamicRibbonStroke ribbon)
                    {
                        ribbon.StylusPoints = points;
                        ribbon.InvalidateGeometryCache();
                    }
                    else
                    {
                        Stroke = new DynamicRibbonStroke(points, _drawingAttributes);
                    }
                }
                else
                {
                    Stroke = new Stroke(points) { DrawingAttributes = _drawingAttributes };
                }

                using (var dc = RenderOpen())
                {
                    Stroke.Draw(dc);
                }
            }
            catch { }
        }

        /// <summary>
        ///     重新画出笔迹
        /// </summary>
        public void Redraw()
        {
            try
            {
                using (var dc = RenderOpen())
                {
                    Stroke?.Draw(dc);
                }
            }
            catch { }
        }

        /// <summary>
        ///     重新画出笔迹并附加低延迟预测追尾点（仅用于实时预览，不修改 Stroke 本体）
        /// </summary>
        public void Redraw(System.Collections.Generic.IList<StylusPoint> predictedTail)
        {
            if (predictedTail == null || predictedTail.Count == 0 || Stroke == null || Stroke.StylusPoints.Count == 0)
            {
                Redraw();
                return;
            }
            try
            {
                if (_useRibbonRenderer && !_drawingAttributes.IsHighlighter)
                {
                    var combined = new System.Collections.Generic.List<StylusPoint>(Stroke.StylusPoints.Count + predictedTail.Count);
                    foreach (var sp in Stroke.StylusPoints) combined.Add(sp);
                    for (int i = 0; i < predictedTail.Count; i++) combined.Add(predictedTail[i]);

                    double baseDiameter = Math.Max(1.0, (_drawingAttributes.Width + _drawingAttributes.Height) * 0.5);
                    var geo = DynamicRibbonStroke.BuildRibbonGeometry(combined, baseDiameter);
                    var brush = new SolidColorBrush(_drawingAttributes.Color);
                    if (brush.CanFreeze) brush.Freeze();
                    using (var dc = RenderOpen())
                    {
                        if (geo != null) dc.DrawGeometry(brush, null, geo);
                    }
                    return;
                }

                var tailPoints = new StylusPointCollection(predictedTail.Count + 1);
                tailPoints.Add(Stroke.StylusPoints[Stroke.StylusPoints.Count - 1]);
                for (int i = 0; i < predictedTail.Count; i++)
                {
                    tailPoints.Add(predictedTail[i]);
                }
                var tailStroke = new Stroke(tailPoints) { DrawingAttributes = _drawingAttributes };
                using (var dc = RenderOpen())
                {
                    Stroke.Draw(dc);
                    tailStroke.Draw(dc);
                }
            }
            catch { }
        }

        private readonly DrawingAttributes _drawingAttributes;
        private readonly bool _useRibbonRenderer;

        public static implicit operator Stroke(StrokeVisual v)
        {
            throw new NotImplementedException();
        }
    }
}
