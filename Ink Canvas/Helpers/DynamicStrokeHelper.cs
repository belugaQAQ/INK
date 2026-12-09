using InkStrokeModeler;
using ModelDuration = InkStrokeModeler.Duration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 基于 InkStrokeModeler（物理弹簧 + 抖动平滑 + 环收缩缓解）实现 ICA 的全路径实时动态笔锋。
    /// 支持三条路径：
    /// 1. 单点触控 / 鼠标 / 数位板（WPF 原生 InkCanvas）：通过 <see cref="DynamicStrokePlugIn"/> 在 StylusPlugIn 实时管线中直接改写采样点并驱动内置 DynamicRenderer 实时渲染；
    /// 2. 多点触控模式（StrokeVisual）：通过 <see cref="DynamicStrokeSession"/> 实时建模 + Predict() 低延迟追尾预览；
    /// 3. 兜底离线建模：<see cref="ModelCompletedStroke"/> 用于未经实时管线的笔画。
    /// </summary>
    public static class DynamicStrokeHelper
    {
        /// <summary>标记某条 Stroke 已完成动态建模，避免 StrokeCollected 重复处理。</summary>
        public static readonly Guid ModeledPropertyGuid = new Guid("7E9F6C2B-4B41-4A9E-9F6A-3D2C8E1B5F01");

        /// <summary>
        /// 面向 WPF DIP（96 DPI，单位：像素/秒）调优的默认参数。
        /// 弹簧常数与阻尼为时间量纲，沿用 Google ink-stroke-modeler 的推荐值；
        /// 空间阈值按 1 cm ≈ 37.8 DIP 换算并针对教学大屏/鼠标书写做了平滑调优。
        /// </summary>
        public static StrokeModelParams CreateDefaultPixelParams()
        {
            return new StrokeModelParams
            {
                WobbleSmoother = new WobbleSmootherParams
                {
                    IsEnabled = true,
                    Timeout = new ModelDuration(0.04),
                    SpeedFloor = 45f,
                    SpeedCeiling = 120f,
                },
                PositionModeler = new PositionModelerParams
                {
                    SpringMassConstant = 11f / 32400f,
                    DragConstant = 72f,
                    LoopContractionMitigation = new PositionModelerParams.LoopContractionMitigationParameters
                    {
                        IsEnabled = true,
                        SpeedLowerBound = 150f,
                        SpeedUpperBound = 1600f,
                        InterpolationStrengthAtSpeedLowerBound = 1.0f,
                        InterpolationStrengthAtSpeedUpperBound = 0.35f,
                        MinSpeedSamplingWindow = new ModelDuration(0.04),
                    },
                },
                Sampling = new SamplingParams
                {
                    MinOutputRate = 180.0,
                    EndOfStrokeStoppingDistance = 0.5f,
                    EndOfStrokeMaxIterations = 20,
                    MaxOutputsPerCall = 10000,
                },
                StylusStateModeler = new StylusStateModelerParams
                {
                    UseStrokeNormalProjection = true,
                },
                Prediction = new StrokeEndPredictorParams(),
            };
        }

        /// <summary>判断某压感值是否来自真实压感笔（而非默认 0.5 或 0）。</summary>
        public static bool IsHardwarePressure(float pressure)
        {
            return pressure > 0.001f && Math.Abs(pressure - 0.5f) > 0.002f;
        }

        /// <summary>
        /// 将物理速度（px/s）映射为自然动态笔锋压感 [0.18, 0.76]：
        /// 慢写顿笔更粗，快扫出锋更细。
        /// </summary>
        public static float SpeedToPressure(float speedPxPerSec)
        {
            const float slowSpeed = 80f;
            const float fastSpeed = 1400f;
            const float maxPressure = 0.76f;
            const float minPressure = 0.18f;

            if (float.IsNaN(speedPxPerSec) || speedPxPerSec <= slowSpeed)
            {
                return maxPressure;
            }
            if (speedPxPerSec >= fastSpeed)
            {
                return minPressure;
            }

            float t = (speedPxPerSec - slowSpeed) / (fastSpeed - slowSpeed);
            float curved = (float)Math.Sqrt(t);
            return maxPressure + (minPressure - maxPressure) * curved;
        }

        public static float ClampPressure(float value)
        {
            if (float.IsNaN(value) || value < 0.05f) return 0.05f;
            if (value > 1.0f) return 1.0f;
            return value;
        }

        /// <summary>
        /// 兜底：对已完成收集的原始笔画执行 InkStrokeModeler 物理建模与动态笔锋计算。
        /// </summary>
        public static StylusPointCollection ModelCompletedStroke(StylusPointCollection rawPoints)
        {
            if (rawPoints == null || rawPoints.Count < 2)
            {
                return rawPoints;
            }

            var modeler = new StrokeModeler();
            Status initStatus = modeler.Reset(CreateDefaultPixelParams());
            if (!initStatus.IsOk)
            {
                return rawPoints;
            }

            const double dt = 1.0 / 120.0;
            var modeledResults = new List<Result>(rawPoints.Count * 2);

            double time = 0.0;
            Vec2 lastPos = new Vec2((float)rawPoints[0].X, (float)rawPoints[0].Y);
            modeler.Update(new Input(InputEventType.Down, lastPos, new Time(time)), modeledResults);

            for (int i = 1; i < rawPoints.Count; i++)
            {
                time += dt;
                var pos = new Vec2((float)rawPoints[i].X, (float)rawPoints[i].Y);
                InputEventType evt = (i == rawPoints.Count - 1) ? InputEventType.Up : InputEventType.Move;
                modeler.Update(new Input(evt, pos, new Time(time)), modeledResults);
                lastPos = pos;
            }

            if (modeledResults.Count < 2)
            {
                return rawPoints;
            }

            var output = new StylusPointCollection(modeledResults.Count);
            float smoothedPressure = 0.42f;
            const float emaAlpha = 0.35f;
            int total = modeledResults.Count;
            int taperCount = Math.Min(14, Math.Max(4, total / 5));

            for (int i = 0; i < total; i++)
            {
                Result r = modeledResults[i];
                float targetPressure = SpeedToPressure(r.Velocity.Magnitude);

                if (i < 4)
                {
                    float startFactor = 0.65f + 0.35f * (i / 4f);
                    targetPressure *= startFactor;
                }

                smoothedPressure = smoothedPressure + (targetPressure - smoothedPressure) * emaAlpha;
                float finalPressure = smoothedPressure;

                int distFromEnd = total - 1 - i;
                if (distFromEnd < taperCount)
                {
                    float ratio = (float)distFromEnd / taperCount;
                    finalPressure = 0.08f + (finalPressure - 0.08f) * ratio;
                }

                output.Add(new StylusPoint(r.Position.X, r.Position.Y, ClampPressure(finalPressure)));
            }

            return output;
        }
    }

    /// <summary>
    /// 单条笔画的实时动态笔锋会话（支持实时建模 + 预测追尾预览）。
    /// </summary>
    public sealed class DynamicStrokeSession
    {
        private readonly StrokeModeler _modeler = new StrokeModeler();
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private readonly List<Result> _buffer = new List<Result>(16);
        private readonly List<Result> _predictBuffer = new List<Result>(24);

        private bool _started;
        private bool _hasHardwarePressure;
        private double _lastTimestampSec = -1.0;
        private Vec2 _lastRawPos;
        private float _smoothedPressure = 0.42f;
        private int _emittedCount;
        private StylusPoint? _lastEmittedPoint;

        private const float EmaAlpha = 0.35f;

        public StylusPoint? LastEmittedPoint => _lastEmittedPoint;

        public DynamicStrokeSession()
        {
            _modeler.Reset(DynamicStrokeHelper.CreateDefaultPixelParams());
        }

        private double NextTimestampSec()
        {
            double now = _stopwatch.Elapsed.TotalSeconds;
            if (now <= _lastTimestampSec)
            {
                now = _lastTimestampSec + 0.0005;
            }
            _lastTimestampSec = now;
            return now;
        }

        public List<StylusPoint> Start(Point pos, float rawPressure)
        {
            _stopwatch.Restart();
            _lastTimestampSec = 0.0;
            _lastRawPos = new Vec2((float)pos.X, (float)pos.Y);
            _hasHardwarePressure = DynamicStrokeHelper.IsHardwarePressure(rawPressure);
            _smoothedPressure = _hasHardwarePressure ? rawPressure : 0.42f;
            _emittedCount = 0;
            _lastEmittedPoint = null;

            _buffer.Clear();
            float inputPressure = _hasHardwarePressure ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Down, _lastRawPos, new Time(0.0), inputPressure),
                _buffer);

            _started = status.IsOk;
            return ConvertBuffer(_buffer, isUp: false, commitState: true);
        }

        public List<StylusPoint> Move(Point pos, float rawPressure)
        {
            if (!_started)
            {
                return Start(pos, rawPressure);
            }

            if (DynamicStrokeHelper.IsHardwarePressure(rawPressure))
            {
                _hasHardwarePressure = true;
            }

            var currentPos = new Vec2((float)pos.X, (float)pos.Y);
            double t = NextTimestampSec();
            _lastRawPos = currentPos;

            _buffer.Clear();
            float inputPressure = _hasHardwarePressure ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Move, currentPos, new Time(t), inputPressure),
                _buffer);

            if (!status.IsOk)
            {
                return new List<StylusPoint>();
            }
            return ConvertBuffer(_buffer, isUp: false, commitState: true);
        }

        /// <summary>
        /// 获取当前帧的低延迟预测追尾点（不修改模型内部状态，仅用于实时预览绘制）。
        /// </summary>
        public List<StylusPoint> Predict()
        {
            if (!_started)
            {
                return new List<StylusPoint>();
            }

            _predictBuffer.Clear();
            Status status = _modeler.Predict(_predictBuffer);
            if (!status.IsOk || _predictBuffer.Count == 0)
            {
                return new List<StylusPoint>();
            }
            return ConvertBuffer(_predictBuffer, isUp: true, commitState: false);
        }

        public List<StylusPoint> End(Point? pos = null, float rawPressure = -1f)
        {
            if (!_started)
            {
                return new List<StylusPoint>();
            }

            Vec2 endPos = pos.HasValue ? new Vec2((float)pos.Value.X, (float)pos.Value.Y) : _lastRawPos;
            double t = NextTimestampSec();

            _buffer.Clear();
            float inputPressure = _hasHardwarePressure && rawPressure >= 0f ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Up, endPos, new Time(t), inputPressure),
                _buffer);

            _started = false;
            if (!status.IsOk)
            {
                return new List<StylusPoint>();
            }
            return ConvertBuffer(_buffer, isUp: true, commitState: true);
        }

        private List<StylusPoint> ConvertBuffer(List<Result> source, bool isUp, bool commitState)
        {
            var points = new List<StylusPoint>(source.Count);
            int count = source.Count;
            float localPressure = _smoothedPressure;
            int localEmitted = _emittedCount;

            for (int i = 0; i < count; i++)
            {
                Result r = source[i];
                float finalPressure;

                if (_hasHardwarePressure && r.Pressure >= 0f)
                {
                    finalPressure = r.Pressure;
                }
                else
                {
                    float target = DynamicStrokeHelper.SpeedToPressure(r.Velocity.Magnitude);
                    if (localEmitted < 4)
                    {
                        target *= 0.65f + 0.35f * (localEmitted / 4f);
                    }
                    localPressure = localPressure + (target - localPressure) * EmaAlpha;
                    finalPressure = localPressure;

                    if (isUp && count > 1)
                    {
                        float remainRatio = (float)(count - 1 - i) / (count - 1);
                        finalPressure = 0.08f + (finalPressure - 0.08f) * remainRatio;
                    }
                }

                localEmitted++;
                var sp = new StylusPoint(r.Position.X, r.Position.Y, DynamicStrokeHelper.ClampPressure(finalPressure));
                points.Add(sp);
                if (commitState)
                {
                    _lastEmittedPoint = sp;
                }
            }

            if (commitState)
            {
                _smoothedPressure = localPressure;
                _emittedCount = localEmitted;
            }

            return points;
        }
    }

    /// <summary>
    /// WPF InkCanvas 实时动态笔锋插件（继承 StylusPlugIn，插入在 InkCanvas.StylusPlugIns 首位）。
    /// 在 RealTimeStylus / 鼠标输入进入内置 DynamicRenderer 之前实时用 InkStrokeModeler 改写采样点位置与压感，
    /// 使鼠标、单点触控、主动笔在落笔书写瞬间即可实时呈现平滑动态笔锋，且抬笔无缝提交。
    /// </summary>
    public sealed class DynamicStrokePlugIn : StylusPlugIn
    {
        private readonly Func<bool> _shouldModel;
        private readonly object _syncLock = new object();
        private readonly Dictionary<int, DynamicStrokeSession> _sessions = new Dictionary<int, DynamicStrokeSession>();
        private volatile bool _lastStrokeWasModeled;

        public DynamicStrokePlugIn(Func<bool> shouldModel)
        {
            _shouldModel = shouldModel ?? throw new ArgumentNullException(nameof(shouldModel));
        }

        /// <summary>消费「上一条抬笔笔画已由实时管线完成建模」的标志。</summary>
        public bool ConsumeCompletedRealtimeStroke()
        {
            bool flag = _lastStrokeWasModeled;
            _lastStrokeWasModeled = false;
            return flag;
        }

        protected override void OnStylusDown(RawStylusInput rawStylusInput)
        {
            if (ShouldModelSafely())
            {
                try
                {
                    StylusPointCollection rawPoints = rawStylusInput.GetStylusPoints();
                    if (rawPoints != null && rawPoints.Count > 0)
                    {
                        var session = new DynamicStrokeSession();
                        var modeled = new List<StylusPoint>(rawPoints.Count * 2);
                        modeled.AddRange(session.Start(new Point(rawPoints[0].X, rawPoints[0].Y), rawPoints[0].PressureFactor));
                        for (int i = 1; i < rawPoints.Count; i++)
                        {
                            modeled.AddRange(session.Move(new Point(rawPoints[i].X, rawPoints[i].Y), rawPoints[i].PressureFactor));
                        }

                        lock (_syncLock)
                        {
                            _sessions[rawStylusInput.StylusDeviceId] = session;
                        }

                        ApplyModeledPoints(rawStylusInput, rawPoints, modeled, session.LastEmittedPoint);
                    }
                }
                catch { }
            }

            base.OnStylusDown(rawStylusInput);
        }

        protected override void OnStylusMove(RawStylusInput rawStylusInput)
        {
            DynamicStrokeSession session = null;
            lock (_syncLock)
            {
                _sessions.TryGetValue(rawStylusInput.StylusDeviceId, out session);
            }

            if (session != null)
            {
                try
                {
                    StylusPointCollection rawPoints = rawStylusInput.GetStylusPoints();
                    if (rawPoints != null && rawPoints.Count > 0)
                    {
                        var modeled = new List<StylusPoint>(rawPoints.Count * 2);
                        for (int i = 0; i < rawPoints.Count; i++)
                        {
                            modeled.AddRange(session.Move(new Point(rawPoints[i].X, rawPoints[i].Y), rawPoints[i].PressureFactor));
                        }

                        ApplyModeledPoints(rawStylusInput, rawPoints, modeled, session.LastEmittedPoint);
                    }
                }
                catch { }
            }

            base.OnStylusMove(rawStylusInput);
        }

        protected override void OnStylusUp(RawStylusInput rawStylusInput)
        {
            DynamicStrokeSession session = null;
            lock (_syncLock)
            {
                if (_sessions.TryGetValue(rawStylusInput.StylusDeviceId, out session))
                {
                    _sessions.Remove(rawStylusInput.StylusDeviceId);
                }
            }

            if (session != null)
            {
                try
                {
                    StylusPointCollection rawPoints = rawStylusInput.GetStylusPoints();
                    Point? endPos = null;
                    float endPressure = -1f;
                    var modeled = new List<StylusPoint>(24);

                    if (rawPoints != null && rawPoints.Count > 0)
                    {
                        for (int i = 0; i < rawPoints.Count - 1; i++)
                        {
                            modeled.AddRange(session.Move(new Point(rawPoints[i].X, rawPoints[i].Y), rawPoints[i].PressureFactor));
                        }
                        var last = rawPoints[rawPoints.Count - 1];
                        endPos = new Point(last.X, last.Y);
                        endPressure = last.PressureFactor;
                    }

                    modeled.AddRange(session.End(endPos, endPressure));
                    ApplyModeledPoints(rawStylusInput, rawPoints, modeled, session.LastEmittedPoint);
                    _lastStrokeWasModeled = true;
                }
                catch { }
            }

            base.OnStylusUp(rawStylusInput);
        }

        private bool ShouldModelSafely()
        {
            try
            {
                return _shouldModel();
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 用与原始 StylusPointDescription 兼容的格式将建模后的点写回 RawStylusInput。
        /// </summary>
        private static void ApplyModeledPoints(
            RawStylusInput rawStylusInput,
            StylusPointCollection rawPoints,
            List<StylusPoint> modeled,
            StylusPoint? fallbackPoint)
        {
            if (rawPoints == null) return;

            StylusPointDescription desc = rawPoints.Description;
            var replacement = new StylusPointCollection(desc);

            if (modeled.Count > 0)
            {
                for (int i = 0; i < modeled.Count; i++)
                {
                    replacement.Add(CreateCompatiblePoint(modeled[i], desc));
                }
            }
            else if (fallbackPoint.HasValue)
            {
                replacement.Add(CreateCompatiblePoint(fallbackPoint.Value, desc));
            }
            else
            {
                return;
            }

            if (replacement.Count > 0)
            {
                rawStylusInput.SetStylusPoints(replacement);
            }
        }

        private static StylusPoint CreateCompatiblePoint(StylusPoint src, StylusPointDescription desc)
        {
            int additionalCount = desc.PropertyCount - 3;
            if (additionalCount <= 0)
            {
                return new StylusPoint(src.X, src.Y, src.PressureFactor, desc, null);
            }
            return new StylusPoint(src.X, src.Y, src.PressureFactor, desc, new int[additionalCount]);
        }
    }
}

namespace Ink_Canvas
{
    /// <summary>
    /// 轻量 InkCanvas 派生类，用于暴露受保护的 StylusPlugIns 集合以挂载实时动态笔锋插件。
    /// </summary>
    public class DynamicInkCanvas : InkCanvas
    {
        public void AttachDynamicStrokePlugIn(Helpers.DynamicStrokePlugIn plugIn)
        {
            if (plugIn == null) return;
            if (!StylusPlugIns.Contains(plugIn))
            {
                StylusPlugIns.Insert(0, plugIn);
            }
        }
    }
}
