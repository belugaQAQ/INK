using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    public partial class MainWindow : Window
    {
        #region Multi-Touch

        bool isInMultiTouchMode = false;
        private void BorderMultiTouchMode_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (isInMultiTouchMode)
            {
                inkCanvas.StylusDown -= MainWindow_StylusDown;
                inkCanvas.StylusMove -= MainWindow_StylusMove;
                inkCanvas.StylusUp -= MainWindow_StylusUp;
                inkCanvas.TouchDown -= MainWindow_TouchDown;
                inkCanvas.TouchDown += Main_Grid_TouchDown;
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                isInMultiTouchMode = false;
            }
            else
            {
                inkCanvas.StylusDown += MainWindow_StylusDown;
                inkCanvas.StylusMove += MainWindow_StylusMove;
                inkCanvas.StylusUp += MainWindow_StylusUp;
                inkCanvas.TouchDown += MainWindow_TouchDown;
                inkCanvas.TouchDown -= Main_Grid_TouchDown;
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                isInMultiTouchMode = true;
            }
        }

        private void MainWindow_TouchDown(object sender, TouchEventArgs e)
        {
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                || inkCanvas.EditingMode == InkCanvasEditingMode.Select) return;

            if (!isHidingSubPanelsWhenInking)
            {
                isHidingSubPanelsWhenInking = true;
                HideSubPanels(); // 书写时自动隐藏二级菜单
            }

            double boundWidth = e.GetTouchPoint(null).Bounds.Width;
            if ((Settings.Advanced.TouchMultiplier != 0 || !Settings.Advanced.IsSpecialScreen) //启用特殊屏幕且触摸倍数为 0 时禁用橡皮
                && (boundWidth > BoundsWidth))
            {
                if (drawingShapeMode == 0 && forceEraser) return;
                double EraserThresholdValue = Settings.Startup.IsEnableNibMode ? Settings.Advanced.NibModeBoundsWidthThresholdValue : Settings.Advanced.FingerModeBoundsWidthThresholdValue;
                if (boundWidth > BoundsWidth * EraserThresholdValue)
                {
                    boundWidth *= (Settings.Startup.IsEnableNibMode ? Settings.Advanced.NibModeBoundsWidthEraserSize : Settings.Advanced.FingerModeBoundsWidthEraserSize);
                    if (Settings.Advanced.IsSpecialScreen) boundWidth *= Settings.Advanced.TouchMultiplier;
                    inkCanvas.EraserShape = new EllipseStylusShape(boundWidth, boundWidth);
                    TouchDownPointsList[e.TouchDevice.Id] = InkCanvasEditingMode.EraseByPoint;
                    inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
                }
                else
                {
                    inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
                    inkCanvas.EditingMode = InkCanvasEditingMode.EraseByStroke;
                }
            }
            else
            {
                inkCanvas.EraserShape = forcePointEraser ? new EllipseStylusShape(50, 50) : new EllipseStylusShape(5, 5);
                TouchDownPointsList[e.TouchDevice.Id] = InkCanvasEditingMode.None;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
            }
        }

        private void MainWindow_StylusDown(object sender, StylusDownEventArgs e)
        {
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                || inkCanvas.EditingMode == InkCanvasEditingMode.Select) return;

            TouchDownPointsList[e.StylusDevice.Id] = InkCanvasEditingMode.None;

            if (Settings.Canvas.InkStyle == 0 && inkColor <= 100 && e.StylusDevice.TabletDevice.Type != TabletDeviceType.Stylus)
            {
                try
                {
                    double baseDia = (inkCanvas.DefaultDrawingAttributes.Width + inkCanvas.DefaultDrawingAttributes.Height) * 0.5;
                    var session = new DynamicStrokeSession(baseDia);
                    DynamicStrokeSessionList[e.StylusDevice.Id] = session;
                    var pts = e.GetStylusPoints(this);
                    if (pts.Count > 0)
                    {
                        var first = pts[0];
                        var modeled = session.Start(new Point(first.X, first.Y), first.PressureFactor);
                        var strokeVisual = GetStrokeVisual(e.StylusDevice.Id);
                        strokeVisual.ReplaceAndRedraw(modeled);
                    }
                }
                catch { }
            }
        }

        private async void MainWindow_StylusUp(object sender, StylusEventArgs e)
        {
            try
            {
                if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus)
                {
                    // 数位板 TabletDeviceType.Stylus
                }
                else
                {
                    try
                    {
                        // 触摸屏 TabletDeviceType.Touch 
                        var strokeVisual = GetStrokeVisual(e.StylusDevice.Id);
                        if (DynamicStrokeSessionList.TryGetValue(e.StylusDevice.Id, out var session))
                        {
                            var pts = e.GetStylusPoints(this);
                            Point? endPos = pts.Count > 0 ? new Point(pts[pts.Count - 1].X, pts[pts.Count - 1].Y) : (Point?)null;
                            float endPressure = pts.Count > 0 ? pts[pts.Count - 1].PressureFactor : -1f;
                            var finalPoints = session.End(endPos, endPressure);
                            if (finalPoints != null && finalPoints.Count > 0)
                            {
                                strokeVisual.ReplaceAndRedraw(finalPoints);
                            }
                            if (strokeVisual.Stroke != null)
                            {
                                strokeVisual.Stroke.AddPropertyData(DynamicStrokeHelper.ModeledPropertyGuid, true);
                            }
                        }

                        if (strokeVisual.Stroke != null)
                        {
                            inkCanvas.Strokes.Add(strokeVisual.Stroke);
                            inkCanvas_StrokeCollected(inkCanvas, new InkCanvasStrokeCollectedEventArgs(strokeVisual.Stroke));
                            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                            await Task.Delay(16); // 等待渲染墨迹完成前预览墨迹不被删除，避免闪烁
                            inkCanvas.Children.Remove(GetVisualCanvas(e.StylusDevice.Id));
                        }
                        else
                        {
                            inkCanvas.Children.Remove(GetVisualCanvas(e.StylusDevice.Id));
                        }
                    }
                    catch(Exception ex) {
                        LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
            }
            try
            {
                StrokeVisualList.Remove(e.StylusDevice.Id);
                VisualCanvasList.Remove(e.StylusDevice.Id);
                TouchDownPointsList.Remove(e.StylusDevice.Id);
                DynamicStrokeSessionList.Remove(e.StylusDevice.Id);
                if (StrokeVisualList.Count == 0 || VisualCanvasList.Count == 0 || TouchDownPointsList.Count == 0)
                {
                    StrokeVisualList.Clear();
                    VisualCanvasList.Clear();
                    TouchDownPointsList.Clear();
                    DynamicStrokeSessionList.Clear();
                }
            }
            catch { }
        }

        private void MainWindow_StylusMove(object sender, StylusEventArgs e)
        {
            try
            {
                if (GetTouchDownPointsList(e.StylusDevice.Id) != InkCanvasEditingMode.None) return;
                try
                {
                    if (e.StylusDevice.StylusButtons[1].StylusButtonState == StylusButtonState.Down) return;
                }
                catch { }
                var strokeVisual = GetStrokeVisual(e.StylusDevice.Id);
                var stylusPointCollection = e.GetStylusPoints(this);
                if (DynamicStrokeSessionList.TryGetValue(e.StylusDevice.Id, out var session))
                {
                    DynamicPreviewFrame? latestFrame = null;
                    foreach (var stylusPoint in stylusPointCollection)
                    {
                        var frame = session.MoveAndBuildPreviewFrame(new Point(stylusPoint.X, stylusPoint.Y), stylusPoint.PressureFactor);
                        if (frame.HasValue)
                        {
                            if (frame.Value.FrozenChunk != null && frame.Value.FrozenChunk.Count > 0)
                            {
                                strokeVisual.UpdatePreview(new DynamicPreviewFrame(frame.Value.FrozenChunk, null));
                            }
                            latestFrame = frame;
                        }
                    }
                    if (latestFrame.HasValue && latestFrame.Value.TailPoints != null)
                    {
                        strokeVisual.UpdatePreview(new DynamicPreviewFrame(null, latestFrame.Value.TailPoints));
                    }
                }
                else
                {
                    foreach (var stylusPoint in stylusPointCollection)
                    {
                        strokeVisual.Add(new StylusPoint(stylusPoint.X, stylusPoint.Y, stylusPoint.PressureFactor));
                    }
                    strokeVisual.Redraw();
                }
            }
            catch { }
        }

        private StrokeVisual GetStrokeVisual(int id)
        {
            if (StrokeVisualList.TryGetValue(id, out var visual))
            {
                return visual;
            }

            bool useRibbon = Settings.Canvas.InkStyle == 0 && inkColor <= 100;
            var strokeVisual = new StrokeVisual(inkCanvas.DefaultDrawingAttributes.Clone(), useRibbon);
            StrokeVisualList[id] = strokeVisual;
            var visualCanvas = new VisualCanvas(strokeVisual);
            VisualCanvasList[id] = visualCanvas;
            inkCanvas.Children.Add(visualCanvas);

            return strokeVisual;
        }

        private VisualCanvas GetVisualCanvas(int id)
        {
            if (VisualCanvasList.TryGetValue(id, out var visualCanvas))
            {
                return visualCanvas;
            }
            return null;
        }

        private InkCanvasEditingMode GetTouchDownPointsList(int id)
        {
            if (TouchDownPointsList.TryGetValue(id, out var inkCanvasEditingMode))
            {
                return inkCanvasEditingMode;
            }
            return inkCanvas.EditingMode;
        }

        private Dictionary<int, InkCanvasEditingMode> TouchDownPointsList { get; } = new Dictionary<int, InkCanvasEditingMode>();
        private Dictionary<int, StrokeVisual> StrokeVisualList { get; } = new Dictionary<int, StrokeVisual>();
        private Dictionary<int, VisualCanvas> VisualCanvasList { get; } = new Dictionary<int, VisualCanvas>();
        private Dictionary<int, DynamicStrokeSession> DynamicStrokeSessionList { get; } = new Dictionary<int, DynamicStrokeSession>();

        #region Mouse Realtime Dynamic Stroke

        private DynamicStrokeSession _mouseDynamicSession;
        private StrokeVisual _mouseStrokeVisual;
        private VisualCanvas _mouseVisualCanvas;

        private bool ShouldHandleMouseRealtimeDynamicStroke(MouseEventArgs e)
        {
            return e.StylusDevice == null
                && Settings.Canvas.InkStyle == 0
                && inkColor <= 100
                && drawingShapeMode == 0
                && !forceEraser
                && inkCanvas.EditingMode == InkCanvasEditingMode.Ink;
        }

        private void inkCanvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!ShouldHandleMouseRealtimeDynamicStroke(e)) return;

            try
            {
                if (!isHidingSubPanelsWhenInking)
                {
                    isHidingSubPanelsWhenInking = true;
                    HideSubPanels();
                }

                // 若上次异常未清理，先兜底清理
                CleanupMouseDynamicPreview();

                Point pos = e.GetPosition(inkCanvas);
                double baseDia = (inkCanvas.DefaultDrawingAttributes.Width + inkCanvas.DefaultDrawingAttributes.Height) * 0.5;
                _mouseDynamicSession = new DynamicStrokeSession(baseDia);
                _mouseStrokeVisual = new StrokeVisual(inkCanvas.DefaultDrawingAttributes.Clone(), useRibbonRenderer: true);
                _mouseVisualCanvas = new VisualCanvas(_mouseStrokeVisual);
                inkCanvas.Children.Add(_mouseVisualCanvas);

                var startPoints = _mouseDynamicSession.Start(pos, -1f);
                _mouseStrokeVisual.ReplaceAndRedraw(startPoints);

                inkCanvas.CaptureMouse();
                e.Handled = true;
            }
            catch (Exception ex)
            {
                CleanupMouseDynamicPreview();
                LogHelper.WriteLogToFile("Mouse realtime dynamic stroke down error: " + ex.Message, LogHelper.LogType.Error);
            }
        }

        private void inkCanvas_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_mouseDynamicSession == null || _mouseStrokeVisual == null) return;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                FinishMouseRealtimeDynamicStroke(e.GetPosition(inkCanvas));
                return;
            }

            try
            {
                Point pos = e.GetPosition(inkCanvas);
                var frame = _mouseDynamicSession.MoveAndBuildPreviewFrame(pos, -1f);
                if (frame.HasValue)
                {
                    _mouseStrokeVisual.UpdatePreview(frame.Value);
                }
                e.Handled = true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile("Mouse realtime dynamic stroke move error: " + ex.Message, LogHelper.LogType.Error);
            }
        }

        private void inkCanvas_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_mouseDynamicSession == null) return;

            FinishMouseRealtimeDynamicStroke(e.GetPosition(inkCanvas));
            e.Handled = true;
        }

        private void inkCanvas_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_mouseDynamicSession == null) return;
            FinishMouseRealtimeDynamicStroke(null);
        }

        private async void FinishMouseRealtimeDynamicStroke(Point? endPos)
        {
            var session = _mouseDynamicSession;
            var strokeVisual = _mouseStrokeVisual;
            var visualCanvas = _mouseVisualCanvas;

            _mouseDynamicSession = null;
            _mouseStrokeVisual = null;
            _mouseVisualCanvas = null;

            if (inkCanvas.IsMouseCaptured)
            {
                inkCanvas.ReleaseMouseCapture();
            }

            if (session == null || strokeVisual == null)
            {
                if (visualCanvas != null) inkCanvas.Children.Remove(visualCanvas);
                return;
            }

            try
            {
                var finalPoints = session.End(endPos, -1f);
                if (finalPoints != null && finalPoints.Count > 0)
                {
                    strokeVisual.ReplaceAndRedraw(finalPoints);
                }

                Stroke finalStroke = strokeVisual.Stroke;
                if (finalStroke != null && finalStroke.StylusPoints.Count > 0)
                {
                    finalStroke.AddPropertyData(DynamicStrokeHelper.ModeledPropertyGuid, true);
                    inkCanvas.Strokes.Add(finalStroke);
                    await Task.Delay(5);
                    if (visualCanvas != null) inkCanvas.Children.Remove(visualCanvas);
                    inkCanvas_StrokeCollected(inkCanvas, new InkCanvasStrokeCollectedEventArgs(finalStroke));
                }
                else
                {
                    if (visualCanvas != null) inkCanvas.Children.Remove(visualCanvas);
                }
            }
            catch (Exception ex)
            {
                if (visualCanvas != null) inkCanvas.Children.Remove(visualCanvas);
                LogHelper.WriteLogToFile("Mouse realtime dynamic stroke up error: " + ex.Message, LogHelper.LogType.Error);
            }
        }

        private void CleanupMouseDynamicPreview()
        {
            if (_mouseVisualCanvas != null)
            {
                inkCanvas.Children.Remove(_mouseVisualCanvas);
            }
            _mouseDynamicSession = null;
            _mouseStrokeVisual = null;
            _mouseVisualCanvas = null;
            if (inkCanvas.IsMouseCaptured)
            {
                inkCanvas.ReleaseMouseCapture();
            }
        }

        #endregion

        #endregion

        int lastTouchDownTime = 0, lastTouchUpTime = 0;

        Point iniP = new Point(0, 0);
        bool isLastTouchEraser = false;
        private bool forcePointEraser = true;

        private void Main_Grid_TouchDown(object sender, TouchEventArgs e)
        {
            if (!isHidingSubPanelsWhenInking)
            {
                isHidingSubPanelsWhenInking = true;
                HideSubPanels(); // 书写时自动隐藏二级菜单
            }

            if (NeedUpdateIniP())
            {
                iniP = e.GetTouchPoint(inkCanvas).Position;
            }
            if (drawingShapeMode == 9 && isFirstTouchCuboid == false)
            {
                MouseTouchMove(iniP);
            }
            inkCanvas.Opacity = 1;
            double boundsWidth = GetTouchBoundWidth(e);
            if ((Settings.Advanced.TouchMultiplier != 0 || !Settings.Advanced.IsSpecialScreen) //启用特殊屏幕且触摸倍数为 0 时禁用橡皮
                && (boundsWidth > BoundsWidth))
            {
                isLastTouchEraser = true;
                if (drawingShapeMode == 0 && forceEraser) return;
                double EraserThresholdValue = Settings.Startup.IsEnableNibMode ? Settings.Advanced.NibModeBoundsWidthThresholdValue : Settings.Advanced.FingerModeBoundsWidthThresholdValue;
                if (boundsWidth > BoundsWidth * EraserThresholdValue)
                {
                    boundsWidth *= (Settings.Startup.IsEnableNibMode ? Settings.Advanced.NibModeBoundsWidthEraserSize : Settings.Advanced.FingerModeBoundsWidthEraserSize);
                    if (Settings.Advanced.IsSpecialScreen) boundsWidth *= Settings.Advanced.TouchMultiplier;
                    inkCanvas.EraserShape = new EllipseStylusShape(boundsWidth, boundsWidth);
                    inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
                }
                else
                {
                    if (BtnPPTSlideShowEnd.Visibility == Visibility.Visible && inkCanvas.Strokes.Count == 0 && Settings.PowerPointSettings.IsEnableFingerGestureSlideShowControl)
                    {
                        isLastTouchEraser = false;
                        inkCanvas.EditingMode = InkCanvasEditingMode.GestureOnly;
                        inkCanvas.Opacity = 0.1;
                    }
                    else
                    {
                        inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
                        inkCanvas.EditingMode = InkCanvasEditingMode.EraseByStroke;
                    }
                }
            }
            else
            {
                isLastTouchEraser = false;
                inkCanvas.EraserShape = forcePointEraser ? new EllipseStylusShape(50, 50) : new EllipseStylusShape(5, 5);
                if (forceEraser) return;
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
            }
        }

        public double GetTouchBoundWidth(TouchEventArgs e)
        {
            var args = e.GetTouchPoint(null).Bounds;
            if (!Settings.Advanced.IsQuadIR) return args.Width;
            else return Math.Sqrt(args.Width * args.Height); //四边红外
        }

        //记录触摸设备ID
        private List<int> dec = new List<int>();
        //中心点
        Point centerPoint;
        InkCanvasEditingMode lastInkCanvasEditingMode = InkCanvasEditingMode.Ink;
        bool isSingleFingerDragMode = false;

        private void inkCanvas_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            dec.Add(e.TouchDevice.Id);
            //设备1个的时候，记录中心点
            if (dec.Count == 1)
            {
                TouchPoint touchPoint = e.GetTouchPoint(inkCanvas);
                centerPoint = touchPoint.Position;

                //记录第一根手指点击时的 StrokeCollection
                lastTouchDownStrokeCollection = inkCanvas.Strokes.Clone();
            }
            //设备两个及两个以上，将画笔功能关闭
            if (dec.Count > 1 || isSingleFingerDragMode || !Settings.Gesture.IsEnableTwoFingerGesture)
            {
                if (isInMultiTouchMode || !Settings.Gesture.IsEnableTwoFingerGesture) return;
                if (inkCanvas.EditingMode != InkCanvasEditingMode.None && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
                {
                    lastInkCanvasEditingMode = inkCanvas.EditingMode;
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    _dynamicRibbonRenderer?.SetInkMode(false);
                    _dynamicRibbonRenderer?.CancelActiveStrokes();
                }
            }
        }

        private void inkCanvas_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            //手势完成后切回之前的状态（多指书写模式下由多指流程接管，禁止中途切回 Ink）
            if (!isInMultiTouchMode && dec.Count > 1)
            {
                if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                {
                    inkCanvas.EditingMode = lastInkCanvasEditingMode;
                }
            }
            dec.Remove(e.TouchDevice.Id);
            inkCanvas.Opacity = 1;
            if (dec.Count == 0)
            {
                if (lastTouchDownStrokeCollection.Count() != inkCanvas.Strokes.Count() &&
                    !(drawingShapeMode == 9 && !isFirstTouchCuboid))
                {
                    int whiteboardIndex = CurrentWhiteboardIndex;
                    if (currentMode == 0)
                    {
                        whiteboardIndex = 0;
                    }
                    strokeCollections[whiteboardIndex] = lastTouchDownStrokeCollection;
                }
            }
        }
        private void inkCanvas_ManipulationStarting(object sender, ManipulationStartingEventArgs e)
        {
            e.Mode = ManipulationModes.All;
        }

        private void inkCanvas_ManipulationInertiaStarting(object sender, ManipulationInertiaStartingEventArgs e)
        {

        }

        private void Main_Grid_ManipulationCompleted(object sender, ManipulationCompletedEventArgs e)
        {
            if (e.Manipulators.Count() == 0)
            {
                if (forceEraser) return;
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
            }
        }

        private void Main_Grid_ManipulationDelta(object sender, ManipulationDeltaEventArgs e)
        {
            if (isInMultiTouchMode || !Settings.Gesture.IsEnableTwoFingerGesture) return;
            if ((dec.Count >= 2 && (Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode || BtnPPTSlideShowEnd.Visibility != Visibility.Visible)) || isSingleFingerDragMode)
            {
                Matrix m = new Matrix();
                ManipulationDelta md = e.DeltaManipulation;
                // Translation
                Vector trans = md.Translation;
                // Rotate, Scale
                if (Settings.Gesture.IsEnableTwoFingerGestureTranslateOrRotation)
                {
                    double rotate = md.Rotation;
                    Vector scale = md.Scale;
                    Point center = GetMatrixTransformCenterPoint(e.ManipulationOrigin, e.Source as FrameworkElement);
                    if (Settings.Gesture.IsEnableTwoFingerZoom)
                        m.ScaleAt(scale.X, scale.Y, center.X, center.Y);
                    if (Settings.Gesture.IsEnableTwoFingerRotation)
                        m.RotateAt(rotate, center.X, center.Y);
                    if (Settings.Gesture.IsEnableTwoFingerTranslate)
                        m.Translate(trans.X, trans.Y);
                    // handle Elements
                    List<UIElement> elements = InkCanvasElementsHelper.GetAllElements(inkCanvas);
                    foreach (UIElement element in elements)
                    {
                        if (Settings.Gesture.IsEnableTwoFingerTranslate)
                        {
                            ApplyElementMatrixTransform(element, m);
                        }
                        else
                        {
                            ApplyElementMatrixTransform(element, m);
                        }
                    }
                }
                // handle strokes
                if (Settings.Gesture.IsEnableTwoFingerZoom)
                {
                    foreach (Stroke stroke in inkCanvas.Strokes)
                    {
                        stroke.Transform(m, false);
                        try
                        {
                            stroke.DrawingAttributes.Width *= md.Scale.X;
                            stroke.DrawingAttributes.Height *= md.Scale.Y;
                        }
                        catch { }
                    };
                }
                else
                {
                    foreach (Stroke stroke in inkCanvas.Strokes)
                    {
                        stroke.Transform(m, false);
                    };
                }
                foreach (Circle circle in circles)
                {
                    circle.R = GetDistance(circle.Stroke.StylusPoints[0].ToPoint(), circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].ToPoint()) / 2;
                    circle.Centroid = new Point(
                        (circle.Stroke.StylusPoints[0].X + circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].X) / 2,
                        (circle.Stroke.StylusPoints[0].Y + circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].Y) / 2
                    );
                }
            }
        }
    }
}
