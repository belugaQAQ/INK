using InkStrokeModeler;
using ModelDuration = InkStrokeModeler.Duration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 基于 InkStrokeModeler（物理弹簧 + 抖动平滑 + 弯道自适应加密）与 DynamicRibbonStroke（矢量变宽丝带）
    /// 实现 ICA 的全路径高质量实时动态笔锋。
    /// </summary>
    public static class DynamicStrokeHelper
    {
        /// <summary>标记某条 Stroke 已完成动态建模，避免 StrokeCollected 重复处理。</summary>
        public static readonly Guid ModeledPropertyGuid = new Guid("7E9F6C2B-4B41-4A9E-9F6A-3D2C8E1B5F01");

        /// <summary>
        /// 面向 WPF DIP（96 DPI，单位：像素/秒）深度调优的 InkStrokeModeler 参数：
        /// - 关闭过度拉回原始折线的 LoopContractionMitigation，充分发挥正版弹簧模型的顺滑度；
        /// - 打开 MaxEstimatedAngleToTraversePerInput 弯道自动加密，彻底消除急转折角；
        /// - 调优 WobbleSmoother 速度区间，有效抹平鼠标低速锯齿抖动。
        /// </summary>
        public static StrokeModelParams CreateDefaultPixelParams()
        {
            return new StrokeModelParams
            {
                WobbleSmoother = new WobbleSmootherParams
                {
                    IsEnabled = true,
                    Timeout = new ModelDuration(0.045),
                    SpeedFloor = 100f,
                    SpeedCeiling = 380f,
                },
                PositionModeler = new PositionModelerParams
                {
                    // 略高于默认的质量常数配合临界阻尼：对 60~125Hz 鼠标与 120~240Hz 触控屏都极度顺滑且跟手
                    SpringMassConstant = 1.0f / 2200f,
                    DragConstant = 68f,
                    LoopContractionMitigation = new PositionModelerParams.LoopContractionMitigationParameters
                    {
                        IsEnabled = false,
                    },
                },
                Sampling = new SamplingParams
                {
                    MinOutputRate = 240.0,
                    EndOfStrokeStoppingDistance = 0.35f,
                    EndOfStrokeMaxIterations = 24,
                    MaxOutputsPerCall = 10000,
                    // 弯道每步最大转角 ~3.4°，自动在拐弯处加密采样
                    MaxEstimatedAngleToTraversePerInput = 0.06,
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
        /// 将平滑后的物理速度（px/s）映射为自然书写动态压感 [0.16, 0.82]：
        /// 慢写顿笔更厚重，快扫行笔收细出锋。
        /// </summary>
        public static float SpeedToPressure(float speedPxPerSec)
        {
            const float slowSpeed = 90f;
            const float fastSpeed = 1800f;
            const float maxPressure = 0.82f;
            const float minPressure = 0.16f;

            if (float.IsNaN(speedPxPerSec) || speedPxPerSec <= slowSpeed)
            {
                return maxPressure;
            }
            if (speedPxPerSec >= fastSpeed)
            {
                return minPressure;
            }

            float t = (speedPxPerSec - slowSpeed) / (fastSpeed - slowSpeed);
            // Smoothstep + 轻微幂曲线，中速书写过渡更自然
            float smooth = t * t * (3f - 2f * t);
            return maxPressure + (minPressure - maxPressure) * smooth;
        }

        public static float ClampPressure(float value)
        {
            if (float.IsNaN(value) || value < 0.05f) return 0.05f;
            if (value > 1.0f) return 1.0f;
            return value;
        }

        /// <summary>
        /// 兜底：对已完成收集的原始笔画执行 InkStrokeModeler 物理建模与弧长平滑动态笔锋计算。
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

            // 计算累计弧长，按弧长做起笔入锋、收笔出锋与变化率限幅
            int total = modeledResults.Count;
            var arcLen = new double[total];
            arcLen[0] = 0;
            for (int i = 1; i < total; i++)
            {
                float dx = modeledResults[i].Position.X - modeledResults[i - 1].Position.X;
                float dy = modeledResults[i].Position.Y - modeledResults[i - 1].Position.Y;
                arcLen[i] = arcLen[i - 1] + Math.Sqrt(dx * dx + dy * dy);
            }
            double totalLen = arcLen[total - 1];

            var output = new StylusPointCollection(total);
            float smoothedSpeed = 250f;
            float currentPressure = 0.35f;
            const double startTaperLen = 14.0;
            double endTaperLen = Math.Min(32.0, totalLen * 0.25);

            for (int i = 0; i < total; i++)
            {
                Result r = modeledResults[i];
                double ds = i > 0 ? (arcLen[i] - arcLen[i - 1]) : 0.0;

                float speed = r.Velocity.Magnitude;
                smoothedSpeed = smoothedSpeed + (speed - smoothedSpeed) * 0.22f;
                float target = SpeedToPressure(smoothedSpeed);

                // 起笔按弧长平滑顿入
                if (arcLen[i] < startTaperLen)
                {
                    float k = (float)(arcLen[i] / startTaperLen);
                    float smoothK = k * k * (3f - 2f * k);
                    target = 0.28f + (target - 0.28f) * smoothK;
                }

                // 弧长变化率限幅（Slew-Rate Limiting），杜绝鼓包和串珠
                float maxDelta = (float)Math.Max(0.015, ds * 0.012);
                float delta = target - currentPressure;
                if (delta > maxDelta) delta = maxDelta;
                else if (delta < -maxDelta) delta = -maxDelta;
                currentPressure += delta;

                float finalPressure = currentPressure;

                // 收笔按末端弧长自然出锋
                double remain = totalLen - arcLen[i];
                if (endTaperLen > 1.0 && remain < endTaperLen)
                {
                    float ratio = (float)(remain / endTaperLen);
                    float smoothRatio = ratio * ratio * (3f - 2f * ratio);
                    finalPressure = 0.06f + (finalPressure - 0.06f) * smoothRatio;
                }

                output.Add(new StylusPoint(r.Position.X, r.Position.Y, ClampPressure(finalPressure)));
            }

            return output;
        }
    }

    /// <summary>
    /// 单条笔画的实时动态笔锋会话（带速度时间窗滤波、弧长变化率限幅、弧长起笔/收笔出锋与低延迟预测）。
    /// </summary>
    public sealed class DynamicStrokeSession
    {
        private readonly StrokeModeler _modeler = new StrokeModeler();
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private readonly List<Result> _buffer = new List<Result>(24);
        private readonly List<Result> _predictBuffer = new List<Result>(24);

        private bool _started;
        private bool _hasHardwarePressure;
        private double _lastTimestampSec = -1.0;
        private Vec2 _lastRawPos;
        private Vec2 _lastModeledPos;
        private double _totalArcLength;
        private float _smoothedSpeed = 260f;
        private float _currentPressure = 0.32f;
        private StylusPoint? _lastEmittedPoint;

        private const double StartTaperArcLen = 14.0;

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
            _lastModeledPos = _lastRawPos;
            _totalArcLength = 0.0;
            _smoothedSpeed = 260f;
            _hasHardwarePressure = DynamicStrokeHelper.IsHardwarePressure(rawPressure);
            _currentPressure = _hasHardwarePressure ? rawPressure : 0.30f;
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
            int count = source.Count;
            var points = new List<StylusPoint>(count);
            if (count == 0) return points;

            float localSpeed = _smoothedSpeed;
            float localPressure = _currentPressure;
            double localArc = _totalArcLength;
            Vec2 prevPos = _lastModeledPos;

            // 预计算本段弧长用于收笔平滑出锋
            double segmentTotalArc = 0;
            if (isUp && count > 1)
            {
                Vec2 p0 = prevPos;
                for (int i = 0; i < count; i++)
                {
                    float dx = source[i].Position.X - p0.X;
                    float dy = source[i].Position.Y - p0.Y;
                    segmentTotalArc += Math.Sqrt(dx * dx + dy * dy);
                    p0 = source[i].Position;
                }
            }
            double segmentTravelled = 0;

            for (int i = 0; i < count; i++)
            {
                Result r = source[i];
                float dx = r.Position.X - prevPos.X;
                float dy = r.Position.Y - prevPos.Y;
                double ds = Math.Sqrt(dx * dx + dy * dy);
                prevPos = r.Position;
                localArc += ds;
                segmentTravelled += ds;

                float finalPressure;
                if (_hasHardwarePressure && r.Pressure >= 0f)
                {
                    finalPressure = r.Pressure;
                }
                else
                {
                    float speed = r.Velocity.Magnitude;
                    localSpeed = localSpeed + (speed - localSpeed) * 0.22f;
                    float target = DynamicStrokeHelper.SpeedToPressure(localSpeed);

                    // 起笔按弧长平滑入锋
                    if (localArc < StartTaperArcLen)
                    {
                        float k = (float)(localArc / StartTaperArcLen);
                        float smoothK = k * k * (3f - 2f * k);
                        target = 0.28f + (target - 0.28f) * smoothK;
                    }

                    // 按弧长限幅，彻底杜绝鼓包/串珠
                    float maxDelta = (float)Math.Max(0.012, ds * 0.011);
                    float delta = target - localPressure;
                    if (delta > maxDelta) delta = maxDelta;
                    else if (delta < -maxDelta) delta = -maxDelta;
                    localPressure += delta;

                    finalPressure = localPressure;

                    // 收笔/预测追尾按弧长平滑收尖
                    if (isUp && count > 1)
                    {
                        float remainRatio = segmentTotalArc > 1e-3
                            ? (float)Math.Max(0.0, 1.0 - segmentTravelled / segmentTotalArc)
                            : (float)(count - 1 - i) / (count - 1);
                        float smoothRatio = remainRatio * remainRatio * (3f - 2f * remainRatio);
                        finalPressure = 0.06f + (finalPressure - 0.06f) * smoothRatio;
                    }
                }

                var sp = new StylusPoint(r.Position.X, r.Position.Y, DynamicStrokeHelper.ClampPressure(finalPressure));
                points.Add(sp);
                if (commitState)
                {
                    _lastEmittedPoint = sp;
                }
            }

            if (commitState)
            {
                _smoothedSpeed = localSpeed;
                _currentPressure = localPressure;
                _totalArcLength = localArc;
                _lastModeledPos = prevPos;
            }

            return points;
        }
    }

    /// <summary>
    /// WPF InkCanvas 实时动态笔锋插件（继承 StylusPlugIn，插入在 InkCanvas.StylusPlugIns 首位）。
    /// 用于触控笔 / 单点触控的 RealTimeStylus 实时管线。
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
            try { return _shouldModel(); }
            catch { return false; }
        }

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
