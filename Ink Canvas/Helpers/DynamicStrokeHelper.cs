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
using System.Windows.Media;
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
        /// 高响应微过阻尼像素坐标系参数（参考 Google ink-stroke-modeler）：
        /// - SpringMassConstant = 1 / 12100, DragConstant = 224（阻尼比 ~1.02，稳态滞后仅 ~18.5ms，零过冲零振荡）
        /// - WobbleSmoother: 0.02s 轻窗口，10~55 px/s 仅过滤静止微抖，不吞噬慢速与小偏移书写
        /// - 360Hz 升采样 + 0.02px 停止阈值，确保低速/小偏移下完整收敛到目标点
        /// - 轻量 KalmanPredictor（12ms 前向预测 + 低速 120px/s 下不外推），抵消系统与显示器合成延迟
        /// </summary>
        public static StrokeModelParams CreateDefaultPixelParams()
        {
            return new StrokeModelParams
            {
                WobbleSmoother = new WobbleSmootherParams
                {
                    IsEnabled = true,
                    Timeout = new ModelDuration(0.02),
                    SpeedFloor = 10f,
                    SpeedCeiling = 55f,
                },
                PositionModeler = new PositionModelerParams
                {
                    SpringMassConstant = 1.0f / 12100f,
                    DragConstant = 224f,
                    LoopContractionMitigation = new PositionModelerParams.LoopContractionMitigationParameters
                    {
                        IsEnabled = false,
                    },
                },
                Sampling = new SamplingParams
                {
                    MinOutputRate = 360.0,
                    EndOfStrokeStoppingDistance = 0.02f,
                    EndOfStrokeMaxIterations = 40,
                    MaxOutputsPerCall = 10000,
                    MaxEstimatedAngleToTraversePerInput = 0.06,
                },
                StylusStateModeler = new StylusStateModelerParams
                {
                    UseStrokeNormalProjection = true,
                },
                Prediction = new KalmanPredictorParams
                {
                    ProcessNoise = 0.25,
                    MeasurementNoise = 1.8,
                    MinStableIteration = 4,
                    MaxTimeSamples = 20,
                    MinCatchupVelocity = 15f,
                    AccelerationWeight = 0.45f,
                    JerkWeight = 0.05f,
                    PredictionInterval = new ModelDuration(0.012),
                    Confidence = new KalmanPredictorParams.ConfidenceParameters
                    {
                        DesiredNumberOfSamples = 16,
                        MaxEstimationDistance = 12f,
                        MinTravelSpeed = 120f,
                        MaxTravelSpeed = 600f,
                        MaxLinearDeviation = 18f,
                        BaselineLinearityConfidence = 0.35f,
                    },
                },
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
        /// 将主动笔硬件压感 [0, 1] 映射为与 DynamicRibbonStroke 兼容的半径倍率：
        /// p=0 -> 0.25x，中性压感 p=0.5 -> 1.00x（与模拟笔锋默认起笔无缝衔接），p=1.0 -> 1.45x。
        /// </summary>
        private static float MapHardwarePressureToScale(float rawPressure)
        {
            float p = Clamp01(rawPressure >= 0f ? rawPressure : 0.5f);
            return p <= 0.5f
                ? Lerp(0.25f, 1.00f, p * 2.0f)
                : Lerp(1.00f, 1.45f, (p - 0.5f) * 2.0f);
        }

        /// <summary>
        /// 零相位双向弧长 EMA 速度平滑 + 双向空间半径斜率限幅 + 速度自适应收笔出锋/顿笔。
        /// 直接从 InkStrokeModeler 的连续物理速度或硬件压感生成每一采样点的 StylusPoint（统一编码至 DynamicRibbonStroke 压感空间）。
        /// </summary>
        public static StylusPointCollection BuildStyledPointsFromResults(
            IReadOnlyList<Result> points,
            double baseDiameter,
            bool applyFullEndTaper = true,
            bool preserveHardwarePressure = false,
            bool applyStartTaper = true,
            bool applyEndTaper = true,
            StyledPointsWorkspace workspace = null)
        {
            int count = points.Count;
            var result = new StylusPointCollection(count);
            if (count == 0) return result;

            float baseRadius = (float)Math.Max(1.0, baseDiameter * 0.5);

            if (count == 1)
            {
                float scale = (preserveHardwarePressure && points[0].Pressure >= 0f)
                    ? MapHardwarePressureToScale(points[0].Pressure)
                    : (applyFullEndTaper ? 1.02f : 0.96f);
                float encoded = (float)(scale / DynamicRibbonStroke.PressureToScaleFactor);
                result.Add(new StylusPoint(points[0].Position.X, points[0].Position.Y, ClampPressure(encoded)));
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

            if (preserveHardwarePressure)
            {
                float hwMinRadius = Math.Max(0.55f, baseRadius * 0.18f);
                float hwSmoothLen = Math.Max(baseRadius * 1.5f, 4.0f);

                for (int i = 0; i < count; i++)
                {
                    speedScales[i] = MapHardwarePressureToScale(points[i].Pressure);
                }

                // 轻度双向弧长平滑，抑制压感采样抖动同时保持跟手灵敏度
                fwdSpeed[0] = speedScales[0];
                for (int i = 1; i < count; i++)
                {
                    float alpha = 1f - (float)Math.Exp(-segLen[i] / hwSmoothLen);
                    fwdSpeed[i] = Lerp(fwdSpeed[i - 1], speedScales[i], alpha);
                }
                bwdSpeed[count - 1] = speedScales[count - 1];
                for (int i = count - 2; i >= 0; i--)
                {
                    float alpha = 1f - (float)Math.Exp(-segLen[i + 1] / hwSmoothLen);
                    bwdSpeed[i] = Lerp(bwdSpeed[i + 1], speedScales[i], alpha);
                }

                for (int i = 0; i < count; i++)
                {
                    float smoothedScale = 0.5f * (fwdSpeed[i] + bwdSpeed[i]);
                    radii[i] = Math.Max(hwMinRadius, baseRadius * smoothedScale);
                }

                const float hwMaxSlope = 0.35f;
                for (int i = 1; i < count; i++)
                    radii[i] = Math.Min(radii[i], radii[i - 1] + hwMaxSlope * segLen[i]);
                for (int i = count - 2; i >= 0; i--)
                    radii[i] = Math.Min(radii[i], radii[i + 1] + hwMaxSlope * segLen[i + 1]);

                for (int i = 0; i < count; i++)
                {
                    float scale = Math.Max(hwMinRadius, radii[i]) / baseRadius;
                    float encoded = (float)(scale / DynamicRibbonStroke.PressureToScaleFactor);
                    result.Add(new StylusPoint(points[i].Position.X, points[i].Position.Y, ClampPressure(encoded)));
                }
                return result;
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

            float totalLen = cumLen[count - 1];
            float exitWindow = Math.Min(totalLen * 0.35f, 45f);
            float exitPeakSpeed = 0f;

            for (int i = 0; i < count; i++)
            {
                float smoothedSpeed = 0.5f * (fwdSpeed[i] + bwdSpeed[i]);
                if (totalLen - cumLen[i] <= exitWindow && smoothedSpeed > exitPeakSpeed)
                {
                    exitPeakSpeed = smoothedSpeed;
                }
                float speedT = Clamp01(smoothedSpeed / 2200f);
                speedScales[i] = Lerp(1.14f, 0.58f, Smoothstep(speedT));
            }

            float dotThreshold = Math.Max(baseRadius * 2.5f, 4.0f);
            float fullTaperLen = Math.Max(baseRadius * 7.0f, 16.0f);

            // 仅整笔起始段触发轻点/短划饱满逻辑，避免冻结后续尾段误判为轻点
            if (applyStartTaper && totalLen < dotThreshold)
            {
                float dotScale = applyFullEndTaper ? 1.02f : 0.96f;
                float dotPressure = ClampPressure((float)(dotScale / DynamicRibbonStroke.PressureToScaleFactor));
                for (int i = 0; i < count; i++)
                {
                    result.Add(new StylusPoint(points[i].Position.X, points[i].Position.Y, dotPressure));
                }
                return result;
            }

            // 短笔画平滑渐入笔锋强度，避免刚越过长度阈值时笔宽骤然变细
            float taperStrength = applyStartTaper
                ? Smoothstep(Clamp01((totalLen - dotThreshold) / Math.Max(1.0f, fullTaperLen - dotThreshold)))
                : 1.0f;

            // 收笔出锋速度自适应：慢速停顿顿笔保持圆润饱满，快速甩笔自然拉长收尖
            float flickT = Smoothstep(Clamp01((exitPeakSpeed - 180f) / 900f));

            float startLen = applyStartTaper ? Math.Min(totalLen * 0.14f, Math.Max(baseRadius * 2.4f, 12f)) : 0f;
            float endLen = 0f;
            float targetEndMin = 1.0f;
            if (applyEndTaper)
            {
                if (applyFullEndTaper)
                {
                    endLen = Math.Min(
                        totalLen * Lerp(0.15f, 0.32f, flickT),
                        Math.Max(baseRadius * Lerp(2.0f, 5.8f, flickT), Lerp(10f, 36f, flickT)));
                    targetEndMin = Lerp(0.68f, 0.20f, flickT);
                }
                else
                {
                    endLen = Math.Min(
                        totalLen * Lerp(0.12f, 0.20f, flickT),
                        Math.Max(baseRadius * Lerp(1.8f, 2.8f, flickT), Lerp(10f, 16f, flickT)));
                    targetEndMin = Lerp(0.78f, 0.52f, flickT);
                }
            }

            float minRadius = Math.Max(0.45f, baseRadius * 0.20f);
            float startMin = Lerp(1.0f, 0.70f, taperStrength);
            float endMin = Lerp(1.0f, targetEndMin, taperStrength);

            for (int i = 0; i < count; i++)
            {
                float s = cumLen[i];
                float startTaper = (applyStartTaper && startLen > 0.001f)
                    ? Lerp(startMin, 1.0f, Smoothstep(Clamp01(s / startLen)))
                    : 1.0f;

                float distFromEnd = totalLen - s;
                float endTaper = (applyEndTaper && endLen > 0.001f)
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
        /// 终态笔画 3D (X, Y, Radius) 保形保宽简化（迭代版 RDP）：
        /// 在亚像素视觉无损前提下合并共线同宽冗余点，大幅降低满屏重绘 GPU 过绘与存档体积，
        /// 同时保留最大段长约束（40px）以确保点擦除与图形识别精度不受影响。
        /// </summary>
        public static StylusPointCollection SimplifyStyledPoints(StylusPointCollection points, double baseDiameter)
        {
            if (points == null || points.Count <= 4) return points;

            int n = points.Count;
            double posTol = Math.Max(0.15, baseDiameter * 0.035);
            double radiusTol = Math.Max(0.06, baseDiameter * 0.02);
            double radiusScale = Math.Max(1.0, baseDiameter * 0.5) * DynamicRibbonStroke.PressureToScaleFactor;
            const double maxSegLenSq = 40.0 * 40.0;

            bool[] keep = new bool[n];
            keep[0] = true;
            keep[n - 1] = true;

            int[] stackStart = new int[64];
            int[] stackEnd = new int[64];
            int sp = 0;
            stackStart[sp] = 0;
            stackEnd[sp] = n - 1;
            sp++;

            while (sp > 0)
            {
                sp--;
                int start = stackStart[sp];
                int end = stackEnd[sp];
                if (end - start <= 1) continue;

                StylusPoint a = points[start];
                StylusPoint b = points[end];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double segLenSq = dx * dx + dy * dy;
                double rA = a.PressureFactor * radiusScale;
                double rB = b.PressureFactor * radiusScale;

                double maxErr = 0.0;
                int maxIdx = -1;

                for (int i = start + 1; i < end; i++)
                {
                    StylusPoint p = points[i];
                    double t = 0.0;
                    if (segLenSq > 1e-8)
                    {
                        t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / segLenSq;
                        if (t < 0.0) t = 0.0;
                        else if (t > 1.0) t = 1.0;
                    }

                    double projX = a.X + dx * t;
                    double projY = a.Y + dy * t;
                    double ex = p.X - projX;
                    double ey = p.Y - projY;
                    double posErr = Math.Sqrt(ex * ex + ey * ey) / posTol;

                    double projR = rA + (rB - rA) * t;
                    double radErr = Math.Abs(p.PressureFactor * radiusScale - projR) / radiusTol;

                    double err = posErr > radErr ? posErr : radErr;
                    if (err > maxErr)
                    {
                        maxErr = err;
                        maxIdx = i;
                    }
                }

                int splitIdx = -1;
                if (maxErr > 1.0 && maxIdx > start)
                {
                    splitIdx = maxIdx;
                }
                else if (segLenSq > maxSegLenSq)
                {
                    splitIdx = (start + end) >> 1;
                }

                if (splitIdx > start && splitIdx < end)
                {
                    keep[splitIdx] = true;
                    if (sp + 2 > stackStart.Length)
                    {
                        int nextCap = stackStart.Length * 2;
                        Array.Resize(ref stackStart, nextCap);
                        Array.Resize(ref stackEnd, nextCap);
                    }
                    stackStart[sp] = start;
                    stackEnd[sp] = splitIdx;
                    sp++;
                    stackStart[sp] = splitIdx;
                    stackEnd[sp] = end;
                    sp++;
                }
            }

            int keptCount = 0;
            for (int i = 0; i < n; i++) if (keep[i]) keptCount++;
            if (keptCount >= n) return points;

            var simplified = new StylusPointCollection(keptCount);
            for (int i = 0; i < n; i++)
            {
                if (keep[i]) simplified.Add(points[i]);
            }
            return simplified;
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
                    if (dx * dx + dy * dy >= 0.5f * 0.5f || evt == InputEventType.Up)
                    {
                        modeled.Add(r);
                        lastEmitted = r.Position;
                    }
                }
            }

            if (modeled.Count < 2) return rawPoints;
            var styled = BuildStyledPointsFromResults(modeled, baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: false);
            return SimplifyStyledPoints(styled, baseDiameter);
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
        private float _lastRawPressure = -1f;
        private int _frozenEndIndex;

        private const float RawMoveEpsilonSq = 0.2f * 0.2f;
        private const float MinOutputDistanceSq = 0.5f * 0.5f;
        private const float PreviewPredictDistanceSq = 0.35f * 0.35f;
        private const float TerminalSnapDistanceSq = 0.15f * 0.15f;
        private const int TailKeepCount = 96;
        private const int FreezeTriggerCount = 160;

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

        private void StartInternal(Point pos, float rawPressure)
        {
            _stopwatch.Restart();
            _lastTimestampSec = 0.0;
            _lastRawPos = new Vec2((float)pos.X, (float)pos.Y);
            _lastEmittedPos = _lastRawPos;
            _hasHardwarePressure = DynamicStrokeHelper.IsHardwarePressure(rawPressure);
            _lastRawPressure = _hasHardwarePressure ? rawPressure : -1f;
            _modeledResults.Clear();
            _frozenEndIndex = 0;

            _stepBuffer.Clear();
            Status status = _modeler.Update(
                new Input(InputEventType.Down, _lastRawPos, new Time(0.0), _lastRawPressure),
                _stepBuffer);

            _started = status.IsOk;
            if (_stepBuffer.Count > 0)
            {
                _modeledResults.Add(_stepBuffer[0]);
                _lastEmittedPos = _stepBuffer[0].Position;
            }
        }

        public StylusPointCollection Start(Point pos, float rawPressure)
        {
            StartInternal(pos, rawPressure);
            return DynamicStrokeHelper.BuildStyledPointsFromResults(
                _modeledResults, _baseDiameter, applyFullEndTaper: false, preserveHardwarePressure: _hasHardwarePressure, workspace: _workspace);
        }

        /// <summary>
        /// 喂入单个输入点（仅推进物理模型，不立即构建预览，适合批量合并触控点）。
        /// </summary>
        public bool FeedPoint(Point pos, float rawPressure, double? explicitTimestampSec = null)
        {
            if (!_started)
            {
                StartInternal(pos, rawPressure);
                return true;
            }

            var currentPos = new Vec2((float)pos.X, (float)pos.Y);
            float rawDx = currentPos.X - _lastRawPos.X;
            float rawDy = currentPos.Y - _lastRawPos.Y;
            if (rawDx * rawDx + rawDy * rawDy < RawMoveEpsilonSq)
            {
                return false;
            }

            if (DynamicStrokeHelper.IsHardwarePressure(rawPressure)) _hasHardwarePressure = true;
            _lastRawPressure = _hasHardwarePressure ? rawPressure : -1f;

            double t;
            if (explicitTimestampSec.HasValue)
            {
                t = explicitTimestampSec.Value;
                if (t <= _lastTimestampSec) t = _lastTimestampSec + 0.0005;
                _lastTimestampSec = t;
            }
            else
            {
                t = NextTimestampSec();
            }

            _lastRawPos = currentPos;

            _stepBuffer.Clear();
            Status status = _modeler.Update(
                new Input(InputEventType.Move, currentPos, new Time(t), _lastRawPressure),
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

            return true;
        }

        /// <summary>
        /// 批量喂入同一输入包中的多个点，按时间均匀展开时间戳，避免合并点导致瞬时速度尖峰。
        /// </summary>
        public bool FeedPoints(StylusPointCollection points)
        {
            if (points == null || points.Count == 0) return false;
            if (points.Count == 1)
            {
                var p = points[0];
                return FeedPoint(new Point(p.X, p.Y), p.PressureFactor);
            }

            double prevT = _started ? _lastTimestampSec : 0.0;
            double nowT = _started ? _stopwatch.Elapsed.TotalSeconds : 0.0;
            if (nowT <= prevT) nowT = prevT + 0.0005 * points.Count;
            double span = nowT - prevT;

            bool anyAccepted = false;
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                double? ts = _started ? (prevT + span * (i + 1) / points.Count) : (double?)null;
                if (FeedPoint(new Point(p.X, p.Y), p.PressureFactor, ts))
                {
                    anyAccepted = true;
                }
            }
            return anyAccepted;
        }

        private void AppendPredictionAndRawTip(List<Result> target)
        {
            _predictBuffer.Clear();
            _modeler.Predict(_predictBuffer);

            Vec2 simLast = _lastEmittedPos;
            Result lastRef = target.Count > 0 ? target[target.Count - 1] : default(Result);
            float lastSpeed = lastRef.Velocity.Magnitude;
            float maxLeadDist = Math.Max(18f, lastSpeed * 0.015f);
            float maxLeadDistSq = maxLeadDist * maxLeadDist;

            int predCount = _predictBuffer.Count;
            int acceptedPredCount = 0;
            for (int i = 0; i < predCount; i++)
            {
                Result r = _predictBuffer[i];
                float leadDx = r.Position.X - _lastRawPos.X;
                float leadDy = r.Position.Y - _lastRawPos.Y;
                if (leadDx * leadDx + leadDy * leadDy > maxLeadDistSq)
                {
                    break;
                }

                float dx = r.Position.X - simLast.X;
                float dy = r.Position.Y - simLast.Y;
                bool isLast = (i == predCount - 1);
                if (dx * dx + dy * dy >= PreviewPredictDistanceSq || (isLast && dx * dx + dy * dy >= TerminalSnapDistanceSq))
                {
                    target.Add(r);
                    simLast = r.Position;
                    lastRef = r;
                    acceptedPredCount++;
                }
            }

            // 仅当预测尚未越过当前原始输入点（如起步前 3 帧或低速微移）时补齐真实指针位置，
            // 避免在 Kalman 前向预测已领先指针时发生向后回折。
            float rawSpanX = _lastRawPos.X - _lastEmittedPos.X;
            float rawSpanY = _lastRawPos.Y - _lastEmittedPos.Y;
            float rawSpanSq = rawSpanX * rawSpanX + rawSpanY * rawSpanY;
            bool passedRawTip = false;
            if (acceptedPredCount > 0 && rawSpanSq > 1e-4f)
            {
                float simSpanX = simLast.X - _lastEmittedPos.X;
                float simSpanY = simLast.Y - _lastEmittedPos.Y;
                float proj = (simSpanX * rawSpanX + simSpanY * rawSpanY) / rawSpanSq;
                if (proj >= 0.92f)
                {
                    passedRawTip = true;
                }
            }

            if (!passedRawTip)
            {
                float tipDx = _lastRawPos.X - simLast.X;
                float tipDy = _lastRawPos.Y - simLast.Y;
                if (tipDx * tipDx + tipDy * tipDy >= TerminalSnapDistanceSq)
                {
                    target.Add(new Result
                    {
                        Position = _lastRawPos,
                        Velocity = lastRef.Velocity,
                        Acceleration = default(Vec2),
                        Time = new Time(_lastTimestampSec),
                        Pressure = _hasHardwarePressure ? _lastRawPressure : lastRef.Pressure,
                        Tilt = lastRef.Tilt,
                        Orientation = lastRef.Orientation,
                    });
                }
            }
        }

        /// <summary>
        /// 基于当前模型状态构建增量预览帧（已冻结前缀块 + 常数级活跃尾部窗口），复杂度 O(1)。
        /// </summary>
        public DynamicPreviewFrame BuildPreviewFrame()
        {
            StylusPointCollection frozenChunk = null;
            if (_modeledResults.Count - _frozenEndIndex >= FreezeTriggerCount)
            {
                int newFrozenEnd = _modeledResults.Count - TailKeepCount;
                int ctxStart = Math.Max(0, _frozenEndIndex - 48);
                int ctxEnd = Math.Min(_modeledResults.Count, newFrozenEnd + 48);

                _previewResults.Clear();
                for (int i = ctxStart; i < ctxEnd; i++) _previewResults.Add(_modeledResults[i]);

                var styledCtx = DynamicStrokeHelper.BuildStyledPointsFromResults(
                    _previewResults,
                    _baseDiameter,
                    applyFullEndTaper: false,
                    preserveHardwarePressure: _hasHardwarePressure,
                    applyStartTaper: _frozenEndIndex == 0,
                    applyEndTaper: false,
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

            int tailCtxStart = Math.Max(0, _frozenEndIndex - 48);
            _previewResults.Clear();
            for (int i = tailCtxStart; i < _modeledResults.Count; i++) _previewResults.Add(_modeledResults[i]);

            AppendPredictionAndRawTip(_previewResults);

            var styledTailCtx = DynamicStrokeHelper.BuildStyledPointsFromResults(
                _previewResults,
                _baseDiameter,
                applyFullEndTaper: false,
                preserveHardwarePressure: _hasHardwarePressure,
                applyStartTaper: _frozenEndIndex == 0,
                applyEndTaper: true,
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
        /// 喂入新坐标并返回当前增量预览帧（已冻结前缀块 + 常数级活跃尾部窗口），将每帧计算与渲染复杂度降为 O(1)。
        /// </summary>
        public DynamicPreviewFrame? MoveAndBuildPreviewFrame(Point pos, float rawPressure)
        {
            if (!_started)
            {
                return new DynamicPreviewFrame(null, Start(pos, rawPressure));
            }

            if (!FeedPoint(pos, rawPressure))
            {
                return null;
            }

            return BuildPreviewFrame();
        }

        /// <summary>
        /// 批量喂入触控包中的所有点，并仅构建一次增量预览帧。
        /// </summary>
        public DynamicPreviewFrame? MoveBatchAndBuildPreviewFrame(StylusPointCollection points)
        {
            if (!FeedPoints(points))
            {
                return null;
            }

            return BuildPreviewFrame();
        }

        /// <summary>结束笔画并返回最终整条高质量动态笔锋点集（经保形保宽简化）。</summary>
        public StylusPointCollection End(Point? pos = null, float rawPressure = -1f)
        {
            if (!_started) return new StylusPointCollection();

            Vec2 endPos = pos.HasValue ? new Vec2((float)pos.Value.X, (float)pos.Value.Y) : _lastRawPos;
            double t = NextTimestampSec();

            _stepBuffer.Clear();
            float inputPressure = _hasHardwarePressure && rawPressure >= 0f ? rawPressure : _lastRawPressure;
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
                    if (dx * dx + dy * dy >= MinOutputDistanceSq || (isLast && dx * dx + dy * dy >= 0.01f))
                    {
                        _modeledResults.Add(r);
                        _lastEmittedPos = r.Position;
                    }
                }
            }

            // 兜底：若极短微移导致末端与抬笔点仍有可见偏差，补齐真实终点，避免抬笔后缩回
            float endDx = endPos.X - _lastEmittedPos.X;
            float endDy = endPos.Y - _lastEmittedPos.Y;
            if (endDx * endDx + endDy * endDy >= TerminalSnapDistanceSq)
            {
                Result lastRef = _modeledResults.Count > 0 ? _modeledResults[_modeledResults.Count - 1] : default(Result);
                _modeledResults.Add(new Result
                {
                    Position = endPos,
                    Velocity = lastRef.Velocity,
                    Acceleration = default(Vec2),
                    Time = new Time(t),
                    Pressure = _hasHardwarePressure ? inputPressure : lastRef.Pressure,
                    Tilt = lastRef.Tilt,
                    Orientation = lastRef.Orientation,
                });
                _lastEmittedPos = endPos;
            }

            var styled = DynamicStrokeHelper.BuildStyledPointsFromResults(
                _modeledResults, _baseDiameter, applyFullEndTaper: true, preserveHardwarePressure: _hasHardwarePressure, workspace: _workspace);
            return DynamicStrokeHelper.SimplifyStyledPoints(styled, _baseDiameter);
        }
    }

    /// <summary>
    /// 自定义 InkCanvas.DynamicRenderer：在非多指书写模式（如白板模式）及主动笔下，
    /// 拦截实时墨迹预览并直接使用 DynamicStrokeSession + DynamicRibbonStroke 渲染实时动态笔锋。
    /// 预览层直接挂载在 DynamicInkCanvas 常驻视觉叠加层中，零布局开销、零 VisualCanvas 分配。
    /// 当不满足动态笔锋条件（非动态笔锋模式、荧光笔、画图形、橡皮）时，回退到原生 DynamicRenderer。
    /// </summary>
    public sealed class DynamicRibbonRenderer : DynamicRenderer
    {
        private sealed class ActiveStrokeState
        {
            public DynamicStrokeSession Session;
            public StylusPointCollection LatestPoints;
            public StylusPointCollection FinalPoints;
            public List<StylusPointCollection> PendingFrozenChunks;
            public bool UpdatePending;
            public StrokeVisual Visual;
            public bool Ended;
            public bool Canceled;
            public bool CleanedUp;
        }

        private readonly DynamicInkCanvas _inkCanvas;
        private readonly Func<bool> _shouldModel;
        private readonly object _syncLock = new object();
        private readonly Dictionary<int, ActiveStrokeState> _activeStrokes = new Dictionary<int, ActiveStrokeState>();
        private readonly Queue<StylusPointCollection> _completedPointsQueue = new Queue<StylusPointCollection>();
        private readonly List<StrokeVisual> _pendingCleanupVisuals = new List<StrokeVisual>();
        private volatile bool _isInkMode = true;

        public DynamicRibbonRenderer(DynamicInkCanvas inkCanvas, Func<bool> shouldModel)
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
            List<StrokeVisual> visualsToRemove = null;
            lock (_syncLock)
            {
                foreach (var kv in _activeStrokes)
                {
                    kv.Value.Canceled = true;
                    kv.Value.Ended = true;
                    kv.Value.CleanedUp = true;
                    if (kv.Value.Visual != null)
                    {
                        if (visualsToRemove == null) visualsToRemove = new List<StrokeVisual>();
                        visualsToRemove.Add(kv.Value.Visual);
                        kv.Value.Visual = null;
                    }
                }
                _activeStrokes.Clear();
                _completedPointsQueue.Clear();
            }

            _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (visualsToRemove != null)
                {
                    for (int i = 0; i < visualsToRemove.Count; i++)
                    {
                        _inkCanvas.RemovePreviewVisual(visualsToRemove[i]);
                    }
                }
                if (_pendingCleanupVisuals.Count > 0)
                {
                    for (int i = 0; i < _pendingCleanupVisuals.Count; i++)
                    {
                        _inkCanvas.RemovePreviewVisual(_pendingCleanupVisuals[i]);
                    }
                    _pendingCleanupVisuals.Clear();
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

        private void ScheduleUiFlush(ActiveStrokeState state)
        {
            _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                StylusPointCollection tailPoints;
                StylusPointCollection finalPoints;
                List<StylusPointCollection> chunks = null;
                bool canceled;
                bool cleanedUp;

                lock (_syncLock)
                {
                    tailPoints = state.LatestPoints;
                    finalPoints = state.FinalPoints;
                    if (state.PendingFrozenChunks != null && state.PendingFrozenChunks.Count > 0)
                    {
                        chunks = new List<StylusPointCollection>(state.PendingFrozenChunks);
                        state.PendingFrozenChunks.Clear();
                    }
                    state.UpdatePending = false;
                    canceled = state.Canceled;
                    cleanedUp = state.CleanedUp;
                }

                if (canceled || cleanedUp)
                {
                    if (state.Visual != null)
                    {
                        _inkCanvas.RemovePreviewVisual(state.Visual);
                        state.Visual = null;
                    }
                    return;
                }

                if (state.Visual == null)
                {
                    state.Visual = new StrokeVisual(_inkCanvas.DefaultDrawingAttributes.Clone(), useRibbonRenderer: true);
                    _inkCanvas.AddPreviewVisual(state.Visual);
                }

                if (finalPoints != null && finalPoints.Count > 0)
                {
                    state.Visual.ReplaceAndRedraw(finalPoints);
                    return;
                }

                if (chunks != null)
                {
                    for (int i = 0; i < chunks.Count; i++)
                    {
                        state.Visual.UpdatePreview(new DynamicPreviewFrame(chunks[i], null));
                    }
                }
                if (tailPoints != null && tailPoints.Count > 0)
                {
                    state.Visual.UpdatePreview(new DynamicPreviewFrame(null, tailPoints));
                }
            }));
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
                StylusPointCollection initialTail = startPoints;
                List<StylusPointCollection> initialChunks = null;

                if (raw.Count > 1)
                {
                    for (int i = 1; i < raw.Count; i++)
                    {
                        session.FeedPoint(new Point(raw[i].X, raw[i].Y), raw[i].PressureFactor);
                    }
                    var frame = session.BuildPreviewFrame();
                    if (frame.FrozenChunk != null && frame.FrozenChunk.Count > 0)
                    {
                        initialChunks = new List<StylusPointCollection>(1) { frame.FrozenChunk };
                    }
                    if (frame.TailPoints != null && frame.TailPoints.Count > 0)
                    {
                        initialTail = frame.TailPoints;
                    }
                }

                var state = new ActiveStrokeState
                {
                    Session = session,
                    LatestPoints = initialTail,
                    PendingFrozenChunks = initialChunks,
                    UpdatePending = true,
                };

                lock (_syncLock)
                {
                    _activeStrokes[rawStylusInput.StylusDeviceId] = state;
                }

                ScheduleUiFlush(state);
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
                    var frame = state.Session.MoveBatchAndBuildPreviewFrame(raw);
                    if (frame.HasValue)
                    {
                        if (frame.Value.FrozenChunk != null && frame.Value.FrozenChunk.Count > 0)
                        {
                            if (state.PendingFrozenChunks == null)
                                state.PendingFrozenChunks = new List<StylusPointCollection>(2);
                            state.PendingFrozenChunks.Add(frame.Value.FrozenChunk);
                        }
                        state.LatestPoints = frame.Value.TailPoints;
                        if (!state.UpdatePending)
                        {
                            state.UpdatePending = true;
                            needDispatch = true;
                        }
                    }
                }

                if (needDispatch)
                {
                    ScheduleUiFlush(state);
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

                bool needDispatch = false;
                lock (_syncLock)
                {
                    if (raw != null && raw.Count > 1)
                    {
                        for (int i = 0; i < raw.Count - 1; i++)
                        {
                            state.Session.FeedPoint(new Point(raw[i].X, raw[i].Y), raw[i].PressureFactor);
                        }
                    }
                    var finalPoints = state.Session.End(endPos, endPressure);
                    if (finalPoints != null && finalPoints.Count > 0)
                    {
                        state.LatestPoints = finalPoints;
                        state.FinalPoints = finalPoints;
                        if (_completedPointsQueue.Count >= 8) _completedPointsQueue.Dequeue();
                        _completedPointsQueue.Enqueue(finalPoints.Clone());
                    }
                    state.Ended = true;
                    if (!state.UpdatePending && !state.CleanedUp)
                    {
                        state.UpdatePending = true;
                        needDispatch = true;
                    }
                }

                if (needDispatch)
                {
                    ScheduleUiFlush(state);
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
                StrokeVisual visual = state.Visual;
                if (visual == null)
                {
                    lock (_syncLock)
                    {
                        state.CleanedUp = true;
                    }
                    return;
                }

                _pendingCleanupVisuals.Add(visual);
                // 兜底清理：若 StrokeCollected 未触发，60ms 后自动移除预览层
                await Task.Delay(60);
                if (_pendingCleanupVisuals.Remove(visual))
                {
                    lock (_syncLock)
                    {
                        state.CleanedUp = true;
                    }
                    _inkCanvas.RemovePreviewVisual(visual);
                    state.Visual = null;
                }
            }
            catch { }
        }

        /// <summary>
        /// 在 StrokeCollected 完成 DynamicRibbonStroke 替换后调用，等待一帧渲染完成再移除预览层，杜绝闪烁。
        /// </summary>
        public async void NotifyStrokeCollected()
        {
            if (_pendingCleanupVisuals.Count == 0) return;
            var toRemove = new List<StrokeVisual>(_pendingCleanupVisuals);
            _pendingCleanupVisuals.Clear();

            try
            {
                await _inkCanvas.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(16);
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _inkCanvas.RemovePreviewVisual(toRemove[i]);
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
        private sealed class NonHitTestableContainerVisual : ContainerVisual
        {
            protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) => null;
            protected override GeometryHitTestResult HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
        }

        private readonly NonHitTestableContainerVisual _previewOverlay = new NonHitTestableContainerVisual();

        public DynamicInkCanvas()
        {
            AddVisualChild(_previewOverlay);
        }

        protected override int VisualChildrenCount => base.VisualChildrenCount + 1;

        protected override Visual GetVisualChild(int index)
        {
            int baseCount = base.VisualChildrenCount;
            return index == baseCount ? _previewOverlay : base.GetVisualChild(index);
        }

        public void AddPreviewVisual(Visual visual)
        {
            if (visual == null) return;
            if (!_previewOverlay.Children.Contains(visual))
            {
                _previewOverlay.Children.Add(visual);
            }
        }

        public void RemovePreviewVisual(Visual visual)
        {
            if (visual == null) return;
            _previewOverlay.Children.Remove(visual);
        }

        public void ClearPreviewVisuals()
        {
            _previewOverlay.Children.Clear();
        }

        public void SetDynamicRenderer(DynamicRenderer renderer)
        {
            if (renderer == null) return;
            DynamicRenderer = renderer;
        }
    }
}
