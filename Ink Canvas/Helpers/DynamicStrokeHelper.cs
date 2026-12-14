using InkStrokeModeler;
using ModelDuration = InkStrokeModeler.Duration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 复用的笔锋计算工作区，消除每帧 7 个 float[] 数组的 GC 分配。
    /// </summary>
    public sealed class StyledPointsWorkspace
    {
        public float[] CumLen = new float[128];
        public float[] SegLen = new float[128];
        public float[] RawSpeed = new float[128];
        public float[] FwdSpeed = new float[128];
        public float[] BwdSpeed = new float[128];
        public float[] SpeedScales = new float[128];
        public float[] Radii = new float[128];

        public void EnsureCapacity(int count)
        {
            if (CumLen.Length >= count) return;
            int next = CumLen.Length;
            while (next < count) next *= 2;
            CumLen = new float[next];
            SegLen = new float[next];
            RawSpeed = new float[next];
            FwdSpeed = new float[next];
            BwdSpeed = new float[next];
            SpeedScales = new float[next];
            Radii = new float[next];
        }
    }

    public readonly struct DynamicPreviewFrame
    {
        public readonly StylusPointCollection FrozenChunk;
        public readonly StylusPointCollection TailPoints;

        public DynamicPreviewFrame(StylusPointCollection frozenChunk, StylusPointCollection tailPoints)
        {
            FrozenChunk = frozenChunk;
            TailPoints = tailPoints;
        }
    }

    /// <summary>
    /// 基于 InkStrokeModeler（物理弹簧 + 抖动平滑 + 弯道自适应加密）与零相位双向弧长动态笔锋算法
    /// 实现 ICA 的全路径高质量实时动态笔锋。
    /// </summary>
    public static class DynamicStrokeHelper
    {
        /// <summary>标记某条 Stroke 已完成动态建模，避免 StrokeCollected 重复处理。</summary>
        public static readonly Guid ModeledPropertyGuid = new Guid("7E9F6C2B-4B41-4A9E-9F6A-3D2C8E1B5F01");

        /// <summary>
        /// 生成从起点到终点的直线点集（长线段插值 1/3 与 2/3 锚点，保持与橡皮擦分段兼容）。
        /// </summary>
        public static StylusPointCollection BuildStraightLinePoints(Point start, Point end)
        {
            var pts = new StylusPointCollection
            {
                new StylusPoint(start.X, start.Y, 0.5f)
            };
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist > 100.0)
            {
                pts.Add(new StylusPoint(start.X + dx / 3.0, start.Y + dy / 3.0, 0.5f));
                pts.Add(new StylusPoint(start.X + dx * 2.0 / 3.0, start.Y + dy * 2.0 / 3.0, 0.5f));
            }
            pts.Add(new StylusPoint(end.X, end.Y, 0.5f));
            return pts;
        }

        /// <summary>
        /// 经过验证的微过阻尼像素坐标系参数（参考 oh_my_lazerboard / Google ink-stroke-modeler）：
        /// - SpringMassConstant = 1 / 2800, DragConstant = 112（阻尼比 ~1.06，零过冲零振荡）
        /// - WobbleSmoother: 0.06s 窗口，40~220 px/s 低速防抖
        /// - 240Hz 升采样 + 弯道转角自适应加密
        /// </summary>
        public static StrokeModelParams CreateDefaultPixelParams()
        {
            return new StrokeModelParams
            {
                WobbleSmoother = new WobbleSmootherParams
                {
                    IsEnabled = true,
                    Timeout = new ModelDuration(0.06),
                    SpeedFloor = 40f,
                    SpeedCeiling = 220f,
                },
                PositionModeler = new PositionModelerParams
                {
                    SpringMassConstant = 1.0f / 2800f,
                    DragConstant = 112f,
                    LoopContractionMitigation = new PositionModelerParams.LoopContractionMitigationParameters
                    {
                        IsEnabled = false,
                    },
                },
                Sampling = new SamplingParams
                {
                    MinOutputRate = 240.0,
                    EndOfStrokeStoppingDistance = 0.75f,
                    EndOfStrokeMaxIterations = 24,
                    MaxOutputsPerCall = 10000,
                    MaxEstimatedAngleToTraversePerInput = 0.06,
                },
                StylusStateModeler = new StylusStateModelerParams
                {
                    UseStrokeNormalProjection = true,
                },
                Prediction = new StrokeEndPredictorParams(),
            };
        }

        public static bool IsHardwarePressure(float pressure)
        {
            return pressure > 0.001f && Math.Abs(pressure - 0.5f) > 0.002f;
        }

        public static float ClampPressure(float value)
        {
            if (float.IsNaN(value) || value < 0.05f) return 0.05f;
            if (value > 1.0f) return 1.0f;
            return value;
        }

        private static float Smoothstep(float t) => t * t * (3f - 2f * t);
        private static float Lerp(float a, float b, float t) => a + (b - a) * t;
        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        /// <summary>
        /// 零相位双向弧长 EMA 速度平滑 + 双向空间半径斜率限幅（|dr/ds| <= 0.25）+ 起笔/收笔 smoothstep 笔锋。
        /// 直接从 InkStrokeModeler 的连续物理速度生成每一采样点的 StylusPoint（带编码压感）。
        /// </summary>
        public static StylusPointCollection BuildStyledPointsFromResults(
            IReadOnlyList<Result> points,
            double baseDiameter,
            bool applyFullEndTaper = true,
            bool preserveHardwarePressure = false,
            bool applyStartTaper = true,
            StyledPointsWorkspace workspace = null)
        {
            int count = points.Count;
            var result = new StylusPointCollection(count);
            if (count == 0) return result;

            float baseRadius = (float)Math.Max(1.0, baseDiameter * 0.5);

            if (count == 1)
            {
                float scale = applyFullEndTaper ? 1.05f : 0.85f;
                float p = (preserveHardwarePressure && points[0].Pressure >= 0f)
                    ? points[0].Pressure
                    : (float)(scale / DynamicRibbonStroke.PressureToScaleFactor);
                result.Add(new StylusPoint(points[0].Position.X, points[0].Position.Y, ClampPressure(p)));
                return result;
            }

            if (preserveHardwarePressure)
            {
                for (int i = 0; i < count; i++)
                {
                    float p = points[i].Pressure >= 0f ? points[i].Pressure : 0.5f;
                    result.Add(new StylusPoint(points[i].Position.X, points[i].Position.Y, ClampPressure(p)));
                }
                return result;
            }

            if (workspace == null) workspace = new StyledPointsWorkspace();
            workspace.EnsureCapacity(count);

            var cumLen = workspace.CumLen;
            var segLen = workspace.SegLen;
            var rawSpeed = workspace.RawSpeed;
            var fwdSpeed = workspace.FwdSpeed;
            var bwdSpeed = workspace.BwdSpeed;
            var speedScales = workspace.SpeedScales;
            var radii = workspace.Radii;

            cumLen[0] = 0f;
            segLen[0] = 0f;
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    float dx = points[i].Position.X - points[i - 1].Position.X;
                    float dy = points[i].Position.Y - points[i - 1].Position.Y;
                    segLen[i] = (float)Math.Sqrt(dx * dx + dy * dy);
                    cumLen[i] = cumLen[i - 1] + segLen[i];
                }
                rawSpeed[i] = points[i].Velocity.Magnitude;
            }

            // 起点速度沿用第 1 点，避免起笔 v=0 突然鼓大
            rawSpeed[0] = rawSpeed[1];

            // 零相位（正向 + 反向）弧长 EMA，彻底消除急转弯瞬时速度归零导致的圆球鼓包
            float smoothLen = Math.Max(baseRadius * 4.5f, 32f);

            fwdSpeed[0] = rawSpeed[0];
            for (int i = 1; i < count; i++)
            {
                float alpha = 1f - (float)Math.Exp(-segLen[i] / smoothLen);
                fwdSpeed[i] = Lerp(fwdSpeed[i - 1], rawSpeed[i], alpha);
            }

            bwdSpeed[count - 1] = rawSpeed[count - 1];
            for (int i = count - 2; i >= 0; i--)
            {
                float alpha = 1f - (float)Math.Exp(-segLen[i + 1] / smoothLen);
                bwdSpeed[i] = Lerp(bwdSpeed[i + 1], rawSpeed[i], alpha);
            }

            for (int i = 0; i < count; i++)
            {
                float smoothedSpeed = 0.5f * (fwdSpeed[i] + bwdSpeed[i]);
                float speedT = Clamp01(smoothedSpeed / 2200f);
                speedScales[i] = Lerp(1.14f, 0.58f, Smoothstep(speedT));
            }

            float totalLen = cumLen[count - 1];
            float dotThreshold = Math.Max(baseRadius * 4.0f, 6.0f);
            if (totalLen < dotThreshold)
            {
                // 轻点/短点（未形成有效笔画长度）时不收尖，保持饱满圆点
                float dotScale = applyFullEndTaper ? 1.05f : 0.85f;
                float dotPressure = ClampPressure((float)(dotScale / DynamicRibbonStroke.PressureToScaleFactor));
                for (int i = 0; i < count; i++)
                {
                    result.Add(new StylusPoint(points[i].Position.X, points[i].Position.Y, dotPressure));
                }
                return result;
            }

            float startLen = applyStartTaper ? Math.Min(totalLen * 0.14f, Math.Max(baseRadius * 2.4f, 12f)) : 0f;
            float endLen = applyFullEndTaper
                ? Math.Min(totalLen * 0.28f, Math.Max(baseRadius * 5.0f, 34f))
                : Math.Min(totalLen * 0.18f, Math.Max(baseRadius * 2.5f, 18f));

            float minRadius = Math.Max(0.75f, baseRadius * 0.18f);

            for (int i = 0; i < count; i++)
            {
                float s = cumLen[i];
                float startTaper = (applyStartTaper && startLen > 0.001f)
                    ? Lerp(0.68f, 1.0f, Smoothstep(Clamp01(s / startLen)))
                    : 1.0f;

                float distFromEnd = totalLen - s;
                float endMin = applyFullEndTaper ? 0.22f : 0.45f;
                float endTaper = endLen > 0.001f
                    ? Lerp(endMin, 1.0f, Smoothstep(Clamp01(distFromEnd / endLen)))
                    : 1.0f;

                radii[i] = Math.Max(minRadius, baseRadius * speedScales[i] * startTaper * endTaper);
            }

            // 双向空间斜率限幅 (|dr/ds| <= 0.25)，杜绝任何局部鼓包
            const float maxRadiusSlope = 0.25f;
            for (int i = 1; i < count; i++)
                radii[i] = Math.Min(radii[i], radii[i - 1] + maxRadiusSlope * segLen[i]);
            for (int i = count - 2; i >= 0; i--)
                radii[i] = Math.Min(radii[i], radii[i + 1] + maxRadiusSlope * segLen[i + 1]);

            for (int i = 0; i < count; i++)
            {
                float r = Math.Max(minRadius, radii[i]);
                float scale = r / baseRadius;
                float encodedPressure = (float)(scale / DynamicRibbonStroke.PressureToScaleFactor);
                result.Add(new StylusPoint(points[i].Position.X, points[i].Position.Y, ClampPressure(encodedPressure)));
            }

            return result;
        }

        /// <summary>
        /// 兜底：对已完成收集的原始笔画执行 InkStrokeModeler 物理建模与零相位动态笔锋计算。
        /// </summary>
        public static StylusPointCollection ModelCompletedStroke(StylusPointCollection rawPoints, double baseDiameter = 2.5)
        {
            if (rawPoints == null || rawPoints.Count == 0) return rawPoints;
            if (rawPoints.Count == 1)
            {
                var single = new List<Result>(1)
                {
                    new Result { Position = new Vec2((float)rawPoints[0].X, (float)rawPoints[0].Y), Pressure = -1f }
                };
                return BuildStyledPointsFromResults(single, baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: false);
            }

            var modeler = new StrokeModeler();
            if (!modeler.Reset(CreateDefaultPixelParams()).IsOk) return rawPoints;

            const double dt = 1.0 / 120.0;
            var modeled = new List<Result>(rawPoints.Count * 2);
            var stepBuf = new List<Result>(16);

            double time = 0.0;
            Vec2 lastEmitted = new Vec2((float)rawPoints[0].X, (float)rawPoints[0].Y);
            modeler.Update(new Input(InputEventType.Down, lastEmitted, new Time(time)), stepBuf);
            modeled.AddRange(stepBuf);

            for (int i = 1; i < rawPoints.Count; i++)
            {
                time += dt;
                var pos = new Vec2((float)rawPoints[i].X, (float)rawPoints[i].Y);
                InputEventType evt = (i == rawPoints.Count - 1) ? InputEventType.Up : InputEventType.Move;
                stepBuf.Clear();
                modeler.Update(new Input(evt, pos, new Time(time)), stepBuf);
                foreach (var r in stepBuf)
                {
                    float dx = r.Position.X - lastEmitted.X;
                    float dy = r.Position.Y - lastEmitted.Y;
                    if (dx * dx + dy * dy >= 1.5f * 1.5f || evt == InputEventType.Up)
                    {
                        modeled.Add(r);
                        lastEmitted = r.Position;
                    }
                }
            }

            if (modeled.Count < 2) return rawPoints;
            return BuildStyledPointsFromResults(modeled, baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: false);
        }
    }

    /// <summary>
    /// 单条笔画的实时动态笔锋会话：
    /// 持续累计 InkStrokeModeler 输出，每帧对 ModeledResults + Predict() 执行零相位双向笔锋计算，
    /// 实现边写边出完美收锋、转弯零鼓包、抬笔零跳变的实时书写体验。
    /// </summary>
    public sealed class DynamicStrokeSession
    {
        private readonly StrokeModeler _modeler = new StrokeModeler();
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private readonly List<Result> _modeledResults = new List<Result>(128);
        private readonly List<Result> _stepBuffer = new List<Result>(24);
        private readonly List<Result> _predictBuffer = new List<Result>(24);
        private readonly List<Result> _previewResults = new List<Result>(128);
        private readonly StyledPointsWorkspace _workspace = new StyledPointsWorkspace();
        private readonly double _baseDiameter;

        private bool _started;
        private bool _hasHardwarePressure;
        private double _lastTimestampSec = -1.0;
        private Vec2 _lastRawPos;
        private Vec2 _lastEmittedPos;
        private int _frozenEndIndex;

        private const float MinOutputDistanceSq = 1.5f * 1.5f;
        private const int TailKeepCount = 72;
        private const int FreezeTriggerCount = 120;

        public DynamicStrokeSession(double baseDiameter = 2.5)
        {
            _baseDiameter = Math.Max(1.0, baseDiameter);
            _modeler.Reset(DynamicStrokeHelper.CreateDefaultPixelParams());
        }

        private double NextTimestampSec()
        {
            double now = _stopwatch.Elapsed.TotalSeconds;
            if (now <= _lastTimestampSec) now = _lastTimestampSec + 0.0005;
            _lastTimestampSec = now;
            return now;
        }

        public StylusPointCollection Start(Point pos, float rawPressure)
        {
            _stopwatch.Restart();
            _lastTimestampSec = 0.0;
            _lastRawPos = new Vec2((float)pos.X, (float)pos.Y);
            _lastEmittedPos = _lastRawPos;
            _hasHardwarePressure = DynamicStrokeHelper.IsHardwarePressure(rawPressure);
            _modeledResults.Clear();
            _frozenEndIndex = 0;

            _stepBuffer.Clear();
            float inputPressure = _hasHardwarePressure ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Down, _lastRawPos, new Time(0.0), inputPressure),
                _stepBuffer);

            _started = status.IsOk;
            if (_stepBuffer.Count > 0)
            {
                _modeledResults.Add(_stepBuffer[0]);
                _lastEmittedPos = _stepBuffer[0].Position;
            }

            return DynamicStrokeHelper.BuildStyledPointsFromResults(
                _modeledResults, _baseDiameter, applyFullEndTaper: false, preserveHardwarePressure: _hasHardwarePressure, workspace: _workspace);
        }

        /// <summary>
        /// 喂入新坐标并返回当前增量预览帧（已冻结前缀块 + 常数级活跃尾部窗口），将每帧计算与渲染复杂度降为 O(1)。
        /// </summary>
        public DynamicPreviewFrame? MoveAndBuildPreviewFrame(Point pos, float rawPressure)
        {
            if (!_started)
            {
                return new DynamicPreviewFrame(null, Start(pos, rawPressure));
            }

            var currentPos = new Vec2((float)pos.X, (float)pos.Y);
            float rawDx = currentPos.X - _lastRawPos.X;
            float rawDy = currentPos.Y - _lastRawPos.Y;
            if (rawDx * rawDx + rawDy * rawDy < 0.25f)
            {
                return null;
            }

            if (DynamicStrokeHelper.IsHardwarePressure(rawPressure)) _hasHardwarePressure = true;

            double t = NextTimestampSec();
            _lastRawPos = currentPos;

            _stepBuffer.Clear();
            float inputPressure = _hasHardwarePressure ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Move, currentPos, new Time(t), inputPressure),
                _stepBuffer);

            if (status.IsOk)
            {
                for (int i = 0; i < _stepBuffer.Count; i++)
                {
                    Result r = _stepBuffer[i];
                    float dx = r.Position.X - _lastEmittedPos.X;
                    float dy = r.Position.Y - _lastEmittedPos.Y;
                    if (dx * dx + dy * dy >= MinOutputDistanceSq)
                    {
                        _modeledResults.Add(r);
                        _lastEmittedPos = r.Position;
                    }
                }
            }

            StylusPointCollection frozenChunk = null;
            if (_modeledResults.Count - _frozenEndIndex >= FreezeTriggerCount)
            {
                int newFrozenEnd = _modeledResults.Count - TailKeepCount;
                int ctxStart = Math.Max(0, _frozenEndIndex - 12);
                int ctxEnd = Math.Min(_modeledResults.Count, newFrozenEnd + 16);

                _previewResults.Clear();
                for (int i = ctxStart; i < ctxEnd; i++) _previewResults.Add(_modeledResults[i]);

                var styledCtx = DynamicStrokeHelper.BuildStyledPointsFromResults(
                    _previewResults,
                    _baseDiameter,
                    applyFullEndTaper: false,
                    preserveHardwarePressure: _hasHardwarePressure,
                    applyStartTaper: _frozenEndIndex == 0,
                    workspace: _workspace);

                int sliceStart = _frozenEndIndex - ctxStart;
                int sliceCount = newFrozenEnd - _frozenEndIndex + 1;
                if (sliceStart >= 0 && sliceStart + sliceCount <= styledCtx.Count)
                {
                    frozenChunk = new StylusPointCollection(sliceCount);
                    for (int i = 0; i < sliceCount; i++)
                    {
                        frozenChunk.Add(styledCtx[sliceStart + i]);
                    }
                    _frozenEndIndex = newFrozenEnd;
                }
            }

            _predictBuffer.Clear();
            _modeler.Predict(_predictBuffer);

            int tailCtxStart = Math.Max(0, _frozenEndIndex - 16);
            _previewResults.Clear();
            for (int i = tailCtxStart; i < _modeledResults.Count; i++) _previewResults.Add(_modeledResults[i]);

            Vec2 simLast = _lastEmittedPos;
            for (int i = 0; i < _predictBuffer.Count && i < 6; i++)
            {
                Result r = _predictBuffer[i];
                float dx = r.Position.X - simLast.X;
                float dy = r.Position.Y - simLast.Y;
                if (dx * dx + dy * dy >= MinOutputDistanceSq)
                {
                    _previewResults.Add(r);
                    simLast = r.Position;
                }
            }

            var styledTailCtx = DynamicStrokeHelper.BuildStyledPointsFromResults(
                _previewResults,
                _baseDiameter,
                applyFullEndTaper: true,
                preserveHardwarePressure: _hasHardwarePressure,
                applyStartTaper: _frozenEndIndex == 0,
                workspace: _workspace);

            StylusPointCollection tailPoints;
            if (_frozenEndIndex == 0)
            {
                tailPoints = styledTailCtx;
            }
            else
            {
                int tailSliceStart = _frozenEndIndex - tailCtxStart;
                int tailCount = styledTailCtx.Count - tailSliceStart;
                tailPoints = new StylusPointCollection(Math.Max(1, tailCount));
                for (int i = tailSliceStart; i < styledTailCtx.Count; i++)
                {
                    tailPoints.Add(styledTailCtx[i]);
                }
            }

            return new DynamicPreviewFrame(frozenChunk, tailPoints);
        }

        /// <summary>
        /// 喂入新坐标并返回当前整条实时预览点集（包含零延迟预测追尾与实时收锋）。
        /// </summary>
        public StylusPointCollection MoveAndBuildPreview(Point pos, float rawPressure)
        {
            if (!_started) return Start(pos, rawPressure);

            var currentPos = new Vec2((float)pos.X, (float)pos.Y);
            float rawDx = currentPos.X - _lastRawPos.X;
            float rawDy = currentPos.Y - _lastRawPos.Y;
            if (rawDx * rawDx + rawDy * rawDy < 0.25f)
            {
                return null; // 鼠标几乎未移动，跳过无效重绘
            }

            if (DynamicStrokeHelper.IsHardwarePressure(rawPressure)) _hasHardwarePressure = true;

            double t = NextTimestampSec();
            _lastRawPos = currentPos;

            _stepBuffer.Clear();
            float inputPressure = _hasHardwarePressure ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Move, currentPos, new Time(t), inputPressure),
                _stepBuffer);

            if (status.IsOk)
            {
                for (int i = 0; i < _stepBuffer.Count; i++)
                {
                    Result r = _stepBuffer[i];
                    float dx = r.Position.X - _lastEmittedPos.X;
                    float dy = r.Position.Y - _lastEmittedPos.Y;
                    if (dx * dx + dy * dy >= MinOutputDistanceSq)
                    {
                        _modeledResults.Add(r);
                        _lastEmittedPos = r.Position;
                    }
                }
            }

            // 拼接非破坏性预测追尾用于实时零延迟预览
            _predictBuffer.Clear();
            _modeler.Predict(_predictBuffer);

            _previewResults.Clear();
            _previewResults.AddRange(_modeledResults);
            Vec2 simLast = _lastEmittedPos;
            for (int i = 0; i < _predictBuffer.Count && i < 6; i++)
            {
                Result r = _predictBuffer[i];
                float dx = r.Position.X - simLast.X;
                float dy = r.Position.Y - simLast.Y;
                if (dx * dx + dy * dy >= MinOutputDistanceSq)
                {
                    _previewResults.Add(r);
                    simLast = r.Position;
                }
            }

            return DynamicStrokeHelper.BuildStyledPointsFromResults(
                _previewResults, _baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: _hasHardwarePressure, workspace: _workspace);
        }

        /// <summary>结束笔画并返回最终整条高质量动态笔锋点集。</summary>
        public StylusPointCollection End(Point? pos = null, float rawPressure = -1f)
        {
            if (!_started) return new StylusPointCollection();

            Vec2 endPos = pos.HasValue ? new Vec2((float)pos.Value.X, (float)pos.Value.Y) : _lastRawPos;
            double t = NextTimestampSec();

            _stepBuffer.Clear();
            float inputPressure = _hasHardwarePressure && rawPressure >= 0f ? rawPressure : -1f;
            Status status = _modeler.Update(
                new Input(InputEventType.Up, endPos, new Time(t), inputPressure),
                _stepBuffer);

            _started = false;
            if (status.IsOk)
            {
                for (int i = 0; i < _stepBuffer.Count; i++)
                {
                    Result r = _stepBuffer[i];
                    float dx = r.Position.X - _lastEmittedPos.X;
                    float dy = r.Position.Y - _lastEmittedPos.Y;
                    bool isLast = (i == _stepBuffer.Count - 1);
                    if (dx * dx + dy * dy >= MinOutputDistanceSq || (isLast && dx * dx + dy * dy > 0.04f))
                    {
                        _modeledResults.Add(r);
                        _lastEmittedPos = r.Position;
                    }
                }
            }

            return DynamicStrokeHelper.BuildStyledPointsFromResults(
                _modeledResults, _baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: _hasHardwarePressure, workspace: _workspace);
        }
    }

    /// <summary>
    /// WPF InkCanvas 实时动态笔锋插件（用于触控笔 / 非多点触控模式下的 RealTimeStylus 管线）。
    /// </summary>
    public sealed class DynamicStrokePlugIn : StylusPlugIn
    {
        private readonly Func<bool> _shouldModel;
        private readonly object _syncLock = new object();
        private readonly Dictionary<int, StrokeModeler> _modelers = new Dictionary<int, StrokeModeler>();
        private readonly Dictionary<int, Stopwatch> _timers = new Dictionary<int, Stopwatch>();
        private readonly Dictionary<int, double> _lastTimes = new Dictionary<int, double>();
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
                    var raw = rawStylusInput.GetStylusPoints();
                    if (raw != null && raw.Count > 0)
                    {
                        var modeler = new StrokeModeler();
                        modeler.Reset(DynamicStrokeHelper.CreateDefaultPixelParams());
                        var sw = Stopwatch.StartNew();
                        var buf = new List<Result>(8);
                        modeler.Update(new Input(InputEventType.Down, new Vec2((float)raw[0].X, (float)raw[0].Y), new Time(0), raw[0].PressureFactor), buf);

                        lock (_syncLock)
                        {
                            _modelers[rawStylusInput.StylusDeviceId] = modeler;
                            _timers[rawStylusInput.StylusDeviceId] = sw;
                            _lastTimes[rawStylusInput.StylusDeviceId] = 0;
                        }
                    }
                }
                catch { }
            }
            base.OnStylusDown(rawStylusInput);
        }

        protected override void OnStylusMove(RawStylusInput rawStylusInput)
        {
            StrokeModeler modeler = null;
            Stopwatch sw = null;
            double lastT = 0;
            lock (_syncLock)
            {
                if (_modelers.TryGetValue(rawStylusInput.StylusDeviceId, out modeler))
                {
                    sw = _timers[rawStylusInput.StylusDeviceId];
                    lastT = _lastTimes[rawStylusInput.StylusDeviceId];
                }
            }

            if (modeler != null && sw != null)
            {
                try
                {
                    var raw = rawStylusInput.GetStylusPoints();
                    if (raw != null && raw.Count > 0)
                    {
                        var buf = new List<Result>(raw.Count * 2);
                        for (int i = 0; i < raw.Count; i++)
                        {
                            double t = sw.Elapsed.TotalSeconds;
                            if (t <= lastT) t = lastT + 0.0005;
                            lastT = t;
                            modeler.Update(new Input(InputEventType.Move, new Vec2((float)raw[i].X, (float)raw[i].Y), new Time(t), raw[i].PressureFactor), buf);
                        }
                        lock (_syncLock)
                        {
                            _lastTimes[rawStylusInput.StylusDeviceId] = lastT;
                        }
                        if (buf.Count > 0)
                        {
                            ApplyResults(rawStylusInput, raw.Description, buf);
                        }
                    }
                }
                catch { }
            }
            base.OnStylusMove(rawStylusInput);
        }

        protected override void OnStylusUp(RawStylusInput rawStylusInput)
        {
            StrokeModeler modeler = null;
            Stopwatch sw = null;
            double lastT = 0;
            lock (_syncLock)
            {
                if (_modelers.TryGetValue(rawStylusInput.StylusDeviceId, out modeler))
                {
                    sw = _timers[rawStylusInput.StylusDeviceId];
                    lastT = _lastTimes[rawStylusInput.StylusDeviceId];
                    _modelers.Remove(rawStylusInput.StylusDeviceId);
                    _timers.Remove(rawStylusInput.StylusDeviceId);
                    _lastTimes.Remove(rawStylusInput.StylusDeviceId);
                }
            }

            if (modeler != null && sw != null)
            {
                try
                {
                    var raw = rawStylusInput.GetStylusPoints();
                    if (raw != null && raw.Count > 0)
                    {
                        var buf = new List<Result>(24);
                        double t = sw.Elapsed.TotalSeconds;
                        if (t <= lastT) t = lastT + 0.0005;
                        var last = raw[raw.Count - 1];
                        modeler.Update(new Input(InputEventType.Up, new Vec2((float)last.X, (float)last.Y), new Time(t), last.PressureFactor), buf);
                        if (buf.Count > 0)
                        {
                            ApplyResults(rawStylusInput, raw.Description, buf);
                        }
                        _lastStrokeWasModeled = true;
                    }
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

        private static void ApplyResults(RawStylusInput rawStylusInput, StylusPointDescription desc, List<Result> results)
        {
            var replacement = new StylusPointCollection(desc);
            int additionalCount = desc.PropertyCount - 3;
            for (int i = 0; i < results.Count; i++)
            {
                Result r = results[i];
                float p = DynamicStrokeHelper.ClampPressure(r.Pressure >= 0 ? r.Pressure : 0.5f);
                var sp = additionalCount <= 0
                    ? new StylusPoint(r.Position.X, r.Position.Y, p, desc, null)
                    : new StylusPoint(r.Position.X, r.Position.Y, p, desc, new int[additionalCount]);
                replacement.Add(sp);
            }
            if (replacement.Count > 0) rawStylusInput.SetStylusPoints(replacement);
        }
    }

    /// <summary>
    /// 自定义 InkCanvas.DynamicRenderer：在非多指书写模式（如白板模式）及主动笔下，
    /// 拦截实时墨迹预览并直接使用 DynamicStrokeSession + DynamicRibbonStroke 渲染实时动态笔锋。
    /// 当不满足动态笔锋条件（非动态笔锋模式、荧光笔、画图形、橡皮）时，回退到原生 DynamicRenderer。
    /// </summary>
    public sealed class DynamicRibbonRenderer : DynamicRenderer
    {
        private sealed class ActiveStrokeState
        {
            public DynamicStrokeSession Session;
            public StylusPointCollection LatestPoints;
            public List<StylusPointCollection> PendingFrozenChunks;
            public bool UpdatePending;
            public StrokeVisual Visual;
            public VisualCanvas Canvas;
            public bool Ended;
        }

        private readonly InkCanvas _inkCanvas;
        private readonly Func<bool> _shouldModel;
        private readonly object _syncLock = new object();
        private readonly Dictionary<int, ActiveStrokeState> _activeStrokes = new Dictionary<int, ActiveStrokeState>();
        private readonly Queue<StylusPointCollection> _completedPointsQueue = new Queue<StylusPointCollection>();
        private readonly List<VisualCanvas> _pendingCleanupCanvases = new List<VisualCanvas>();
        private volatile bool _isInkMode = true;

        public DynamicRibbonRenderer(InkCanvas inkCanvas, Func<bool> shouldModel)
        {
            _inkCanvas = inkCanvas ?? throw new ArgumentNullException(nameof(inkCanvas));
            _shouldModel = shouldModel ?? throw new ArgumentNullException(nameof(shouldModel));
        }

        public void SetInkMode(bool isInkMode)
        {
            _isInkMode = isInkMode;
        }

        public void CancelActiveStrokes()
        {
            List<VisualCanvas> canvasesToRemove = null;
            lock (_syncLock)
            {
                foreach (var kv in _activeStrokes)
                {
                    kv.Value.Ended = true;
                    if (kv.Value.Canvas != null)
                    {
                        if (canvasesToRemove == null) canvasesToRemove = new List<VisualCanvas>();
                        canvasesToRemove.Add(kv.Value.Canvas);
                    }
                }
                _activeStrokes.Clear();
                _completedPointsQueue.Clear();
            }

            _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (canvasesToRemove != null)
                {
                    for (int i = 0; i < canvasesToRemove.Count; i++)
                    {
                        _inkCanvas.Children.Remove(canvasesToRemove[i]);
                    }
                }
                if (_pendingCleanupCanvases.Count > 0)
                {
                    for (int i = 0; i < _pendingCleanupCanvases.Count; i++)
                    {
                        _inkCanvas.Children.Remove(_pendingCleanupCanvases[i]);
                    }
                    _pendingCleanupCanvases.Clear();
                }
            }));
        }

        public StylusPointCollection ConsumeCompletedPoints(Point? expectedStart = null)
        {
            lock (_syncLock)
            {
                while (_completedPointsQueue.Count > 0)
                {
                    var pts = _completedPointsQueue.Dequeue();
                    if (pts == null || pts.Count == 0) continue;
                    if (expectedStart.HasValue)
                    {
                        double dx = pts[0].X - expectedStart.Value.X;
                        double dy = pts[0].Y - expectedStart.Value.Y;
                        if (dx * dx + dy * dy > 100.0 * 100.0) continue;
                    }
                    return pts;
                }
                return null;
            }
        }

        private bool ShouldModelSafely()
        {
            try { return _isInkMode && _shouldModel(); }
            catch { return false; }
        }

        protected override void OnStylusDown(RawStylusInput rawStylusInput)
        {
            if (!ShouldModelSafely())
            {
                base.OnStylusDown(rawStylusInput);
                return;
            }

            try
            {
                var raw = rawStylusInput.GetStylusPoints();
                if (raw == null || raw.Count == 0)
                {
                    base.OnStylusDown(rawStylusInput);
                    return;
                }

                var da = DrawingAttributes;
                double baseDia = da != null ? (da.Width + da.Height) * 0.5 : 2.5;
                var session = new DynamicStrokeSession(baseDia);
                var startPoints = session.Start(new Point(raw[0].X, raw[0].Y), raw[0].PressureFactor);

                var state = new ActiveStrokeState
                {
                    Session = session,
                    LatestPoints = startPoints,
                    UpdatePending = true,
                };

                lock (_syncLock)
                {
                    _activeStrokes[rawStylusInput.StylusDeviceId] = state;
                }

                _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    StylusPointCollection points;
                    bool ended;
                    lock (_syncLock)
                    {
                        points = state.LatestPoints;
                        state.UpdatePending = false;
                        ended = state.Ended;
                    }
                    if (ended) return;

                    if (state.Visual == null)
                    {
                        state.Visual = new StrokeVisual(_inkCanvas.DefaultDrawingAttributes.Clone(), useRibbonRenderer: true);
                        state.Canvas = new VisualCanvas(state.Visual);
                        _inkCanvas.Children.Add(state.Canvas);
                    }
                    if (points != null && points.Count > 0)
                    {
                        state.Visual.ReplaceAndRedraw(points);
                    }
                }));
            }
            catch
            {
                base.OnStylusDown(rawStylusInput);
            }
        }

        protected override void OnStylusMove(RawStylusInput rawStylusInput)
        {
            ActiveStrokeState state;
            lock (_syncLock)
            {
                _activeStrokes.TryGetValue(rawStylusInput.StylusDeviceId, out state);
            }

            if (state == null)
            {
                base.OnStylusMove(rawStylusInput);
                return;
            }

            if (!_isInkMode)
            {
                CancelActiveStrokes();
                return;
            }

            try
            {
                var raw = rawStylusInput.GetStylusPoints();
                if (raw == null || raw.Count == 0) return;

                bool needDispatch = false;
                lock (_syncLock)
                {
                    if (state.Ended) return;
                    DynamicPreviewFrame? latestFrame = null;
                    for (int i = 0; i < raw.Count; i++)
                    {
                        var pt = raw[i];
                        var frame = state.Session.MoveAndBuildPreviewFrame(new Point(pt.X, pt.Y), pt.PressureFactor);
                        if (frame.HasValue)
                        {
                            if (frame.Value.FrozenChunk != null && frame.Value.FrozenChunk.Count > 0)
                            {
                                if (state.PendingFrozenChunks == null)
                                    state.PendingFrozenChunks = new List<StylusPointCollection>(2);
                                state.PendingFrozenChunks.Add(frame.Value.FrozenChunk);
                            }
                            latestFrame = frame;
                        }
                    }
                    if (latestFrame.HasValue)
                    {
                        state.LatestPoints = latestFrame.Value.TailPoints;
                        if (!state.UpdatePending)
                        {
                            state.UpdatePending = true;
                            needDispatch = true;
                        }
                    }
                }

                if (needDispatch)
                {
                    _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                    {
                        StylusPointCollection points;
                        List<StylusPointCollection> chunks = null;
                        bool ended;
                        lock (_syncLock)
                        {
                            points = state.LatestPoints;
                            if (state.PendingFrozenChunks != null && state.PendingFrozenChunks.Count > 0)
                            {
                                chunks = new List<StylusPointCollection>(state.PendingFrozenChunks);
                                state.PendingFrozenChunks.Clear();
                            }
                            state.UpdatePending = false;
                            ended = state.Ended;
                        }
                        if (ended || state.Visual == null) return;
                        if (chunks != null)
                        {
                            for (int i = 0; i < chunks.Count; i++)
                            {
                                state.Visual.UpdatePreview(new DynamicPreviewFrame(chunks[i], null));
                            }
                        }
                        if (points != null && points.Count > 0)
                        {
                            state.Visual.UpdatePreview(new DynamicPreviewFrame(null, points));
                        }
                    }));
                }
            }
            catch { }
        }

        protected override void OnStylusUp(RawStylusInput rawStylusInput)
        {
            ActiveStrokeState state;
            lock (_syncLock)
            {
                if (_activeStrokes.TryGetValue(rawStylusInput.StylusDeviceId, out state))
                {
                    _activeStrokes.Remove(rawStylusInput.StylusDeviceId);
                }
            }

            if (state == null)
            {
                base.OnStylusUp(rawStylusInput);
                return;
            }

            try
            {
                var raw = rawStylusInput.GetStylusPoints();
                Point? endPos = (raw != null && raw.Count > 0)
                    ? new Point(raw[raw.Count - 1].X, raw[raw.Count - 1].Y)
                    : (Point?)null;
                float endPressure = (raw != null && raw.Count > 0)
                    ? raw[raw.Count - 1].PressureFactor
                    : -1f;

                lock (_syncLock)
                {
                    var finalPoints = state.Session.End(endPos, endPressure);
                    if (finalPoints != null && finalPoints.Count > 0)
                    {
                        state.LatestPoints = finalPoints;
                        if (_completedPointsQueue.Count >= 8) _completedPointsQueue.Dequeue();
                        _completedPointsQueue.Enqueue(finalPoints.Clone());
                    }
                    state.Ended = true;
                }

                rawStylusInput.NotifyWhenProcessed(state);
            }
            catch { }
        }

        protected override async void OnStylusUpProcessed(object callbackData, bool targetVerified)
        {
            base.OnStylusUpProcessed(callbackData, targetVerified);
            if (!(callbackData is ActiveStrokeState state)) return;

            try
            {
                if (state.Canvas != null)
                {
                    _pendingCleanupCanvases.Add(state.Canvas);
                    // 兜底清理：若 StrokeCollected 未触发，60ms 后自动移除预览层
                    await Task.Delay(60);
                    if (_pendingCleanupCanvases.Remove(state.Canvas))
                    {
                        _inkCanvas.Children.Remove(state.Canvas);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 在 StrokeCollected 完成 DynamicRibbonStroke 替换后调用，等待一帧渲染完成再移除预览层，杜绝闪烁。
        /// </summary>
        public async void NotifyStrokeCollected()
        {
            if (_pendingCleanupCanvases.Count == 0) return;
            var toRemove = new List<VisualCanvas>(_pendingCleanupCanvases);
            _pendingCleanupCanvases.Clear();

            try
            {
                await _inkCanvas.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(16);
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _inkCanvas.Children.Remove(toRemove[i]);
                }
            }
            catch { }
        }
    }
}

namespace Ink_Canvas
{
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

        public void SetDynamicRenderer(DynamicRenderer renderer)
        {
            if (renderer == null) return;
            DynamicRenderer = renderer;
        }
    }
}
