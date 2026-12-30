using System;
using System.Collections.Generic;

namespace K2FloodGuard
{
    /// <summary>検知条件。時間はすべてミリ秒。</summary>
    public sealed class DetectorSettings
    {
        public readonly int WindowMs;
        public readonly int RequiredDowns;
        public readonly int RequiredDistinctScans;
        public readonly int HoldMs;

        public DetectorSettings(int windowMs, int requiredDowns, int requiredDistinctScans, int holdMs)
        {
            if (windowMs <= 0) throw new ArgumentOutOfRangeException("windowMs");
            if (requiredDowns <= 0) throw new ArgumentOutOfRangeException("requiredDowns");
            if (requiredDistinctScans <= 0 || requiredDistinctScans > requiredDowns)
                throw new ArgumentOutOfRangeException("requiredDistinctScans");
            if (holdMs <= 0) throw new ArgumentOutOfRangeException("holdMs");

            WindowMs = windowMs;
            RequiredDowns = requiredDowns;
            RequiredDistinctScans = requiredDistinctScans;
            HoldMs = holdMs;
        }

        public static DetectorSettings HighSensitivity()
        {
            return new DetectorSettings(80, 6, 4, 1200);
        }

        public static DetectorSettings Standard()
        {
            return new DetectorSettings(100, 8, 5, 1500);
        }

        public static DetectorSettings LowSensitivity()
        {
            return new DetectorSettings(200, 12, 6, 2000);
        }
    }

    public struct DetectorResult
    {
        public readonly bool Suppress;
        public readonly bool Triggered;
        public readonly bool Blocking;

        public DetectorResult(bool suppress, bool triggered, bool blocking)
        {
            Suppress = suppress;
            Triggered = triggered;
            Blocking = blocking;
        }
    }

    public interface IInputDetector
    {
        DetectorResult ProcessDown(uint scanCode, long nowMs);
        void Reset();
    }

    /// <summary>
    /// K2 の暴発ログに現れた、人間ではありえない速度の数字段入力を検出する。
    /// キーの内容を保存せず、スキャンコードと時刻だけを短時間保持する。
    /// </summary>
    public sealed class FloodDetector : IInputDetector
    {
        private struct TimedScan
        {
            public readonly long TimestampMs;
            public readonly uint ScanCode;

            public TimedScan(long timestampMs, uint scanCode)
            {
                TimestampMs = timestampMs;
                ScanCode = scanCode;
            }
        }

        private readonly DetectorSettings settings;
        private readonly Queue<TimedScan> recent = new Queue<TimedScan>();
        private long blockUntilMs = long.MinValue;

        public FloodDetector(DetectorSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            this.settings = new DetectorSettings(
                settings.WindowMs,
                settings.RequiredDowns,
                settings.RequiredDistinctScans,
                settings.HoldMs);
        }

        public DetectorResult ProcessDown(uint scanCode, long nowMs)
        {
            if (IsBlockActive(nowMs))
            {
                if (!IsSuspectScanCode(scanCode))
                    return new DetectorResult(false, false, true);

                // 暴発が続いている間は抑止を延長する。最後の該当入力から HoldMs 後に解除。
                blockUntilMs = nowMs + settings.HoldMs;
                return new DetectorResult(true, false, true);
            }

            if (!IsSuspectScanCode(scanCode))
                return new DetectorResult(false, false, false);

            // 単調増加する Stopwatch 時刻を前提とするが、逆行した場合は安全側にリセット。
            if (recent.Count > 0 && nowMs < recent.Peek().TimestampMs)
                recent.Clear();

            recent.Enqueue(new TimedScan(nowMs, scanCode));
            while (recent.Count > 0 && nowMs - recent.Peek().TimestampMs > settings.WindowMs)
                recent.Dequeue();

            if (recent.Count >= settings.RequiredDowns &&
                CountDistinctScans() >= settings.RequiredDistinctScans)
            {
                recent.Clear();
                blockUntilMs = nowMs + settings.HoldMs;
                return new DetectorResult(true, true, true);
            }

            return new DetectorResult(false, false, false);
        }

        public void Reset()
        {
            recent.Clear();
            blockUntilMs = long.MinValue;
        }

        /// <summary>
        /// 解析レポートで暴発時に集中していたスキャンコード。
        /// 02-0E: 数字段 / - / ' / Backspace、29: 半角全角等、49: PageUp。
        /// </summary>
        public static bool IsSuspectScanCode(uint scanCode)
        {
            return (scanCode >= 0x02 && scanCode <= 0x0E) ||
                   scanCode == 0x29 || scanCode == 0x49;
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

        private int CountDistinctScans()
        {
            HashSet<uint> scans = new HashSet<uint>();
            foreach (TimedScan item in recent)
                scans.Add(item.ScanCode);
            return scans.Count;
        }
    }
}
