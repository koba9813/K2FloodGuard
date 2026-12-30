using System;
using System.Collections.Generic;

namespace K2FloodGuard
{
    public struct TimedInput
    {
        public readonly long TimestampMs;
        public readonly uint ScanCode;

        public TimedInput(long timestampMs, uint scanCode)
        {
            TimestampMs = timestampMs;
            ScanCode = scanCode;
        }
    }

    public struct InputFeature
    {
        public readonly int DownCount;
        public readonly int DistinctCount;
        public readonly double SuspectRatio;
        public readonly double SequenceRatio;

        public InputFeature(int downCount, int distinctCount, double suspectRatio, double sequenceRatio)
        {
            DownCount = downCount;
            DistinctCount = distinctCount;
            SuspectRatio = suspectRatio;
            SequenceRatio = sequenceRatio;
        }
    }

    /// <summary>学習器と実行時で同じ特徴量を使うための共通計算。</summary>
    public static class InputFeatureExtractor
    {
        public static InputFeature Compute(IEnumerable<TimedInput> events)
        {
            int downCount = 0;
            int suspectCount = 0;
            int comparisons = 0;
            int sequenceTransitions = 0;
            uint previous = 0;
            bool hasPrevious = false;
            HashSet<uint> distinct = new HashSet<uint>();

            foreach (TimedInput item in events)
            {
                downCount++;
                distinct.Add(item.ScanCode);
                if (FloodDetector.IsSuspectScanCode(item.ScanCode))
                    suspectCount++;

                if (hasPrevious)
                {
                    comparisons++;
                    uint difference = previous > item.ScanCode ?
                        previous - item.ScanCode : item.ScanCode - previous;
                    if (difference == 1)
                        sequenceTransitions++;
                }
                previous = item.ScanCode;
                hasPrevious = true;
            }

            return new InputFeature(
                downCount,
                distinct.Count,
                downCount == 0 ? 0.0 : (double)suspectCount / downCount,
                comparisons == 0 ? 0.0 : (double)sequenceTransitions / comparisons);
        }
    }

    /// <summary>学習済みのルールで判定する。抑止対象は既定検出器と同じキーだけ。</summary>
    public sealed class LearnedDetector : IInputDetector
    {
        private readonly Queue<TimedInput> recent = new Queue<TimedInput>();
        private long blockUntilMs = long.MinValue;

        public LearnedDetector(LearningModel model)
        {
            if (model == null)
                throw new ArgumentNullException("model");
            model.Validate();
            Model = model;
        }

        public LearningModel Model { get; private set; }

        public DetectorResult ProcessDown(uint scanCode, long nowMs)
        {
            if (IsBlockActive(nowMs))
            {
                if (!FloodDetector.IsSuspectScanCode(scanCode))
                    return new DetectorResult(false, false, true);

                blockUntilMs = nowMs + Model.HoldMs;
                return new DetectorResult(true, false, true);
            }

            if (recent.Count > 0 && nowMs < recent.Peek().TimestampMs)
                recent.Clear();

            recent.Enqueue(new TimedInput(nowMs, scanCode));
            while (recent.Count > 0 && nowMs - recent.Peek().TimestampMs > Model.WindowMs)
                recent.Dequeue();

            InputFeature feature = InputFeatureExtractor.Compute(recent);
            if (feature.DownCount >= Model.MinDowns &&
                feature.DistinctCount >= Model.MinDistinct &&
                feature.SuspectRatio >= Model.MinSuspectRatio &&
                feature.SequenceRatio >= Model.MinSequenceRatio)
            {
                recent.Clear();
                blockUntilMs = nowMs + Model.HoldMs;
                // 非対象キーで検知した場合も以降の暴発に備えるが、そのキーは通す。
                return new DetectorResult(
                    FloodDetector.IsSuspectScanCode(scanCode), true, true);
            }

            return new DetectorResult(false, false, false);
        }

        public void Reset()
        {
            recent.Clear();
            blockUntilMs = long.MinValue;
        }

        private bool IsBlockActive(long nowMs)
        {
            if (blockUntilMs == long.MinValue)
                return false;
            if (nowMs < blockUntilMs)
                return true;

            blockUntilMs = long.MinValue;
            recent.Clear();
            return false;
        }
    }
}
