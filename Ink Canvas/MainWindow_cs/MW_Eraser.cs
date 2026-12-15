using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow : Window
    {
        public bool isUsingGeometryEraser = false;
        private IncrementalStrokeHitTester _eraserHitTester = null;
        private bool _isGeometryErasingActive = false;
        private int? _overlayTouchDeviceId = null;

        public double eraserWidth = 90;
        public bool isEraserCircleShape = true;

        private System.Windows.Controls.Canvas _eraserOverlayCanvas;
        private Image _eraserFeedback;
        private TranslateTransform _eraserFeedbackTransform;

        // 手掌板擦状态
        private readonly Dictionary<int, PalmEraserContactTracker> _palmContacts = new Dictionary<int, PalmEraserContactTracker>();
        private readonly HashSet<int> _palmSuppressedTouches = new HashSet<int>();
        private PalmEraserContactTracker _palmContact;
        private TouchDevice _palmTouchDevice;
        private bool isPalmEraserActive = false;
        private InkCanvasEditingMode _palmPreviousEditingMode = InkCanvasEditingMode.Ink;
        private bool _palmPreviousManipulation = true;
        private double _palmPreviousWidth = 90;
        private double _palmHeight = 90;
        private Point? _palmLastPoint;

        private void EraserOverlayCanvas_Loaded(object sender, RoutedEventArgs e)
        {
            var canvas = sender as System.Windows.Controls.Canvas;
            if (canvas == null) return;
            _eraserOverlayCanvas = canvas;
            canvas.IsHitTestVisible = false;
            canvas.Visibility = Visibility.Collapsed;

            _eraserFeedback = FindName("EraserFeedback") as Image;
            if (_eraserFeedback != null)
            {
                _eraserFeedbackTransform = _eraserFeedback.RenderTransform as TranslateTransform;
            }

            canvas.StylusDown += (o, args) =>
            {
                if (args.StylusDevice != null && args.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus)
                {
                    canvas.CaptureStylus();
                    EraserOverlay_PointerDown(args.GetPosition(inkCanvas));
                    args.Handled = true;
                }
            };
            canvas.StylusMove += (o, args) =>
            {
                if (args.StylusDevice != null && args.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus && _isGeometryErasingActive)
                {
                    EraserOverlay_PointerMove(args.GetPosition(inkCanvas));
                    args.Handled = true;
                }
            };
            canvas.StylusUp += (o, args) =>
            {
                if (args.StylusDevice != null && args.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus)
                {
                    canvas.ReleaseStylusCapture();
                    EraserOverlay_PointerUp();
                    args.Handled = true;
                }
            };
            canvas.MouseDown += (o, args) =>
            {
                if (args.StylusDevice != null) return;
                canvas.CaptureMouse();
                EraserOverlay_PointerDown(args.GetPosition(inkCanvas));
                args.Handled = true;
            };
            canvas.MouseMove += (o, args) =>
            {
                if (args.StylusDevice != null || !_isGeometryErasingActive) return;
                EraserOverlay_PointerMove(args.GetPosition(inkCanvas));
                args.Handled = true;
            };
            canvas.MouseUp += (o, args) =>
            {
                if (args.StylusDevice != null) return;
                canvas.ReleaseMouseCapture();
                EraserOverlay_PointerUp();
                args.Handled = true;
            };
            canvas.TouchDown += (o, args) =>
            {
                if (_overlayTouchDeviceId.HasValue) return;
                _overlayTouchDeviceId = args.TouchDevice.Id;
                canvas.CaptureTouch(args.TouchDevice);
                EraserOverlay_PointerDown(args.GetTouchPoint(inkCanvas).Position);
                args.Handled = true;
            };
            canvas.TouchMove += (o, args) =>
            {
                if (_overlayTouchDeviceId != args.TouchDevice.Id || !_isGeometryErasingActive) return;
                EraserOverlay_PointerMove(args.GetTouchPoint(inkCanvas).Position);
                args.Handled = true;
            };
            canvas.TouchUp += (o, args) =>
            {
                if (_overlayTouchDeviceId != args.TouchDevice.Id) return;
                _overlayTouchDeviceId = null;
                canvas.ReleaseTouchCapture(args.TouchDevice);
                EraserOverlay_PointerUp();
                args.Handled = true;
            };

            UpdateEraserSizeFromSettings();
            UpdateEraserStyle();
        }

        private void UpdateEraserSizeFromSettings()
        {
            double k = 1.0;
            switch (Settings.Canvas.EraserSize)
            {
                case 0:
                    k = 0.5;
                    break;
                case 1:
                    k = 0.8;
                    break;
                case 3:
                    k = 1.25;
                    break;
                case 4:
                    k = 1.8;
                    break;
            }
            isEraserCircleShape = Settings.Canvas.EraserShapeType == 0;
            eraserWidth = k * 90.0 * (isEraserCircleShape ? 1.0 : 0.68);
        }

        private void UpdateEraserStyle()
        {
            if (_eraserFeedback == null) return;
            isEraserCircleShape = Settings.Canvas.EraserShapeType == 0;
            string resourceKey = isEraserCircleShape ? "EllipseEraserImageSource" : "RectangleEraserImageSource";
            var imageSource = TryFindResource(resourceKey) as DrawingImage;
            if (imageSource != null)
            {
                _eraserFeedback.Source = imageSource;
            }
        }

        private StylusShape CreateGeometryEraserShape()
        {
            double w = Math.Max(10.0, eraserWidth);
            double h = isPalmEraserActive
                ? Math.Max(10.0, _palmHeight)
                : (isEraserCircleShape ? w : w * 56.0 / 38.0);
            return isEraserCircleShape
                ? (StylusShape)new EllipseStylusShape(w, h)
                : new RectangleStylusShape(w, h);
        }

        private void SyncEraserFeedbackSize()
        {
            if (_eraserFeedback == null) return;
            double w = Math.Max(10.0, eraserWidth);
            double h = isPalmEraserActive
                ? Math.Max(10.0, _palmHeight)
                : (isEraserCircleShape ? w : w * 56.0 / 38.0);
            _eraserFeedback.Width = w;
            _eraserFeedback.Height = h;
            _eraserFeedback.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        private void EnableEraserOverlay(bool hitTestVisible = true)
        {
            if (_eraserOverlayCanvas == null) return;
            isUsingGeometryEraser = true;
            UpdateEraserStyle();
            SyncEraserFeedbackSize();
            _eraserOverlayCanvas.IsHitTestVisible = hitTestVisible;
            _eraserOverlayCanvas.Visibility = Visibility.Visible;
            if (_eraserFeedback != null)
            {
                _eraserFeedback.Visibility = Visibility.Collapsed;
            }
        }

        private void DisableEraserOverlay()
        {
            isUsingGeometryEraser = false;
            _isGeometryErasingActive = false;
            _overlayTouchDeviceId = null;
            if (_eraserHitTester != null)
            {
                try { _eraserHitTester.EndHitTesting(); } catch { }
                _eraserHitTester = null;
            }
            if (_eraserFeedback != null)
            {
                _eraserFeedback.Visibility = Visibility.Collapsed;
            }
            if (_eraserOverlayCanvas != null)
            {
                _eraserOverlayCanvas.IsHitTestVisible = false;
                _eraserOverlayCanvas.Visibility = Visibility.Collapsed;
            }
        }

        private void EraserOverlay_PointerDown(Point pt)
        {
            if (!isUsingGeometryEraser && !isPalmEraserActive) return;

            if (!isHidingSubPanelsWhenInking)
            {
                isHidingSubPanelsWhenInking = true;
                HideSubPanels();
            }

            _isGeometryErasingActive = true;
            SyncEraserFeedbackSize();

            if (_eraserHitTester != null)
            {
                try { _eraserHitTester.EndHitTesting(); } catch { }
            }
            _eraserHitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
            _eraserHitTester.StrokeHit += EraserHitTester_HitTestChanged;

            UpdateEraserFeedbackPosition(pt);
            _eraserHitTester.AddPoint(pt);
        }

        private void EraserOverlay_PointerMove(Point pt)
        {
            if (!_isGeometryErasingActive || _eraserHitTester == null) return;
            UpdateEraserFeedbackPosition(pt);
            _eraserHitTester.AddPoint(pt);
        }

        private void EraserOverlay_PointerUp()
        {
            _isGeometryErasingActive = false;
            if (_eraserHitTester != null)
            {
                try { _eraserHitTester.EndHitTesting(); } catch { }
                _eraserHitTester = null;
            }
            if (_eraserFeedback != null)
            {
                _eraserFeedback.Visibility = Visibility.Collapsed;
            }
            if (ReplacedStroke != null || AddedStroke != null)
            {
                timeMachine.CommitStrokeEraseHistory(ReplacedStroke, AddedStroke);
                AddedStroke = null;
                ReplacedStroke = null;
            }
        }

        private void UpdateEraserFeedbackPosition(Point pt)
        {
            if (_eraserFeedback == null) return;
            if (_eraserFeedback.Visibility != Visibility.Visible)
            {
                _eraserFeedback.Visibility = Visibility.Visible;
            }
            if (_eraserFeedbackTransform != null)
            {
                double fw = _eraserFeedback.Width > 0 ? _eraserFeedback.Width : _eraserFeedback.ActualWidth;
                double fh = _eraserFeedback.Height > 0 ? _eraserFeedback.Height : _eraserFeedback.ActualHeight;
                if (fw > 0) _eraserFeedbackTransform.X = pt.X - fw * 0.5;
                if (fh > 0) _eraserFeedbackTransform.Y = pt.Y - fh * 0.5;
            }
        }

        private void EraserHitTester_HitTestChanged(object sender, StrokeHitEventArgs args)
        {
            StrokeCollection eraseResult = args.GetPointEraseResults();
            Stroke hitStroke = args.HitStroke;
            if (hitStroke == null) return;

            if (eraseResult != null && eraseResult.Count > 0)
            {
                bool isRibbon = hitStroke is DynamicRibbonStroke
                    || hitStroke.ContainsPropertyData(DynamicStrokeHelper.ModeledPropertyGuid);
                if (isRibbon)
                {
                    eraseResult = DynamicRibbonStroke.UpgradeModeledStrokes(eraseResult, forceRibbon: true);
                }
                inkCanvas.Strokes.Replace(hitStroke, eraseResult);
            }
            else
            {
                inkCanvas.Strokes.Remove(hitStroke);
            }
        }

        private bool CanStartPalmEraser()
        {
            return Settings.Canvas.EnablePalmEraser
                && !forceEraser
                && drawingShapeMode == 0
                && !isInMultiTouchMode
                && !isSingleFingerDragMode
                && (inkCanvas.EditingMode == InkCanvasEditingMode.Ink || isPalmEraserActive)
                && (Settings.Advanced.TouchMultiplier != 0 || !Settings.Advanced.IsSpecialScreen);
        }

        private bool UpdatePalmContact(PalmEraserContactTracker contact, double width, double height, out double eraserW, out double eraserH)
        {
            var advanced = Settings.Advanced;
            bool nib = Settings.Startup.IsEnableNibMode;
            double sensitivity = Settings.Canvas.PalmEraserSensitivity == 0 ? 1.3
                : Settings.Canvas.PalmEraserSensitivity == 1 ? 1.0 : 0.75;
            double factor = nib ? advanced.NibModeBoundsWidthThresholdValue : advanced.FingerModeBoundsWidthThresholdValue;
            double threshold = Math.Max(BoundsWidth, BoundsWidth * factor * sensitivity);
            double scale = (nib ? advanced.NibModeBoundsWidthEraserSize : advanced.FingerModeBoundsWidthEraserSize)
                * (advanced.IsSpecialScreen ? advanced.TouchMultiplier : 1.0);
            return contact.Update(
                width,
                height,
                BoundsWidth,
                threshold,
                scale,
                advanced.IsQuadIR,
                isEraserCircleShape,
                out eraserW,
                out eraserH);
        }

        private bool TryHandlePalmTouch(TouchEventArgs e, bool down)
        {
            int id = e.TouchDevice.Id;
            if (isPalmEraserActive)
            {
                if (!CanStartPalmEraser())
                {
                    EndPalmEraser();
                }
                else if (_palmTouchDevice == e.TouchDevice)
                {
                    var tp = e.GetTouchPoint(inkCanvas);
                    if (UpdatePalmContact(_palmContact, tp.Bounds.Width, tp.Bounds.Height, out double w, out double h))
                    {
                        MovePalmEraser(tp.Position, w, h);
                    }
                }
                _palmSuppressedTouches.Add(id);
                e.Handled = true;
                return true;
            }

            if (_palmSuppressedTouches.Contains(id))
            {
                e.Handled = true;
                return true;
            }

            if (!CanStartPalmEraser() || (!down && !dec.Contains(id)) || (!down && dec.Count > 1))
            {
                return false;
            }

            if (!_palmContacts.TryGetValue(id, out var contact))
            {
                contact = new PalmEraserContactTracker();
                _palmContacts[id] = contact;
            }

            var touch = e.GetTouchPoint(inkCanvas);
            if (!UpdatePalmContact(contact, touch.Bounds.Width, touch.Bounds.Height, out double width, out double height))
            {
                return false;
            }

            CancelPalmTouchPreview(id);
            _palmTouchDevice = e.TouchDevice;
            _palmContact = contact;
            _palmSuppressedTouches.Add(id);
            BeginPalmEraser(touch.Position, width, height);
            inkCanvas.LostTouchCapture += PalmEraser_LostTouchCapture;
            inkCanvas.CaptureTouch(e.TouchDevice);
            e.Handled = true;
            return true;
        }

        private void CancelPalmTouchPreview(int id)
        {
            _dynamicRibbonRenderer?.CancelActiveStrokes();
            if (StrokeVisualList.TryGetValue(id, out var visual))
            {
                inkCanvas.RemovePreviewVisual(visual);
            }
            StrokeVisualList.Remove(id);
            TouchDownPointsList.Remove(id);
            DynamicStrokeSessionList.Remove(id);
        }

        private bool FinishPalmTouch(TouchEventArgs e)
        {
            int id = e.TouchDevice.Id;
            _palmContacts.Remove(id);
            bool suppressed = _palmSuppressedTouches.Remove(id);
            if (_palmTouchDevice == e.TouchDevice)
            {
                EndPalmEraser();
            }
            if (!suppressed) return false;

            dec.Remove(id);
            inkCanvas.ReleaseTouchCapture(e.TouchDevice);
            if (dec.Count == 0)
            {
                _palmSuppressedTouches.Clear();
            }
            e.Handled = true;
            return true;
        }

        private void PalmEraser_LostTouchCapture(object sender, TouchEventArgs e)
        {
            var contact = _palmContact;
            var device = e.TouchDevice;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (isPalmEraserActive && _palmContact == contact && _palmTouchDevice == device && device.Captured != inkCanvas)
                {
                    dec.Remove(device.Id);
                    _palmContacts.Remove(device.Id);
                    _palmSuppressedTouches.Remove(device.Id);
                    EndPalmEraser();
                }
            }), DispatcherPriority.Input);
        }

        private void BeginPalmEraser(Point position, double width, double height)
        {
            _palmPreviousEditingMode = inkCanvas.EditingMode;
            _palmPreviousWidth = eraserWidth;
            _palmPreviousManipulation = inkCanvas.IsManipulationEnabled;
            isPalmEraserActive = true;

            _dynamicRibbonRenderer?.SetInkMode(false);
            _dynamicRibbonRenderer?.CancelActiveStrokes();
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = false;

            eraserWidth = width;
            _palmHeight = height;
            _palmLastPoint = position;

            EnableEraserOverlay(hitTestVisible: false);
            EraserOverlay_PointerDown(position);
        }

        private void MovePalmEraser(Point position, double width, double height)
        {
            _palmLastPoint = position;
            if (Math.Abs(eraserWidth - width) > 0.5 || Math.Abs(_palmHeight - height) > 0.5)
            {
                eraserWidth = width;
                _palmHeight = height;
                SyncEraserFeedbackSize();
                if (_eraserHitTester != null)
                {
                    try { _eraserHitTester.EndHitTesting(); } catch { }
                    _eraserHitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                    _eraserHitTester.StrokeHit += EraserHitTester_HitTestChanged;
                    _eraserHitTester.AddPoint(position);
                }
            }
            EraserOverlay_PointerMove(position);
        }

        private void EndPalmEraser()
        {
            if (!isPalmEraserActive) return;
            inkCanvas.LostTouchCapture -= PalmEraser_LostTouchCapture;

            EraserOverlay_PointerUp();
            DisableEraserOverlay();

            isPalmEraserActive = false;
            _palmTouchDevice = null;
            _palmContact = null;
            _palmLastPoint = null;
            eraserWidth = _palmPreviousWidth;
            inkCanvas.IsManipulationEnabled = _palmPreviousManipulation;
            if (!forceEraser && drawingShapeMode == 0)
            {
                inkCanvas.EditingMode = _palmPreviousEditingMode == InkCanvasEditingMode.None
                    ? InkCanvasEditingMode.Ink
                    : _palmPreviousEditingMode;
            }
            _dynamicRibbonRenderer?.SetInkMode(inkCanvas.EditingMode == InkCanvasEditingMode.Ink);
        }
    }
}
