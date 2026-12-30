using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using K2FloodGuard;

internal static class DetectorTests
{
    private static int assertions;

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--replay")
            {
                Replay(args[1]);
                return 0;
            }
            if (args.Length != 0)
                throw new ArgumentException("Usage: DetectorTests.exe [--replay <raw-log>]");

            RunUnitTests();
            Console.WriteLine("Detector unit tests: OK (" + assertions + " assertions)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }

    private static void RunUnitTests()
    {
        TestNormalTyping();
        TestSingleKeyRepeat();
        TestDistinctRequirement();
        TestFloodAndCooldown();
        TestReset();
        TestSensitivityLevels();
    }

    private static void TestNormalTyping()
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        for (int i = 0; i < 40; i++)
        {
            DetectorResult result = detector.ProcessDown(
                (uint)(0x02 + (i % 13)), i * 120L);
            Assert(!result.Suppress && !result.Triggered,
                "Normal typing must not be suppressed.");
        }
    }

    private static void TestSingleKeyRepeat()
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        for (int i = 0; i < 40; i++)
        {
            DetectorResult result = detector.ProcessDown(0x02, i * 5L);
            Assert(!result.Suppress && !result.Triggered,
                "A single repeated key must not satisfy the multi-key flood signature.");
        }
    }

    private static void TestDistinctRequirement()
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        uint[] scans = { 0x02, 0x03, 0x04, 0x05 };
        for (int i = 0; i < 12; i++)
        {
            DetectorResult result = detector.ProcessDown(scans[i % scans.Length], i * 10L);
            Assert(!result.Suppress && !result.Triggered,
                "Too few distinct scan codes must not trigger protection.");
        }
    }

    private static void TestFloodAndCooldown()
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        for (int i = 0; i < 7; i++)
        {
            DetectorResult result = detector.ProcessDown((uint)(0x02 + i), i * 10L);
            Assert(!result.Suppress && !result.Triggered,
                "The detector triggered before the configured threshold.");
        }

        DetectorResult triggered = detector.ProcessDown(0x09, 70L);
        Assert(triggered.Suppress && triggered.Triggered && triggered.Blocking,
            "The eighth distinct fast key-down must trigger and be suppressed.");

        DetectorResult otherKey = detector.ProcessDown(0x1E, 80L);
        Assert(!otherKey.Suppress && otherKey.Blocking,
            "Unrelated keys must pass while a flood is being blocked.");

        DetectorResult continuing = detector.ProcessDown(0x02, 90L);
        Assert(continuing.Suppress && !continuing.Triggered && continuing.Blocking,
            "Continuing suspect input must be suppressed and extend the hold.");

        DetectorResult expired = detector.ProcessDown(0x02, 1590L);
        Assert(!expired.Suppress && !expired.Triggered && !expired.Blocking,
            "Protection must expire after the configured quiet period.");
    }

    private static void TestReset()
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        for (int i = 0; i < 8; i++)
            detector.ProcessDown((uint)(0x02 + i), i * 10L);

        detector.Reset();
        DetectorResult result = detector.ProcessDown(0x02, 1000L);
        Assert(!result.Suppress && !result.Triggered && !result.Blocking,
            "Reset must immediately clear the active block and recent history.");
    }

    private static void TestSensitivityLevels()
    {
        FloodDetector high = new FloodDetector(DetectorSettings.HighSensitivity());
        for (int i = 0; i < 5; i++)
            Assert(!high.ProcessDown((uint)(0x02 + i), i * 10L).Suppress,
                "High sensitivity triggered too early.");
        Assert(high.ProcessDown(0x07, 50L).Triggered,
            "High sensitivity did not trigger at its threshold.");

        FloodDetector low = new FloodDetector(DetectorSettings.LowSensitivity());
        for (int i = 0; i < 11; i++)
            Assert(!low.ProcessDown((uint)(0x02 + (i % 6)), i * 10L).Suppress,
                "Low sensitivity triggered too early.");
        Assert(low.ProcessDown(0x07, 110L).Triggered,
            "Low sensitivity did not trigger at its threshold.");
    }

    private static void Assert(bool condition, string message)
    {
        assertions++;
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static readonly Regex LogLine = new Regex(
        @"^(?<t>\d{2}:\d{2}:\d{2}\.\d{3}) \| (?<inj>INJ|HW) \| (?<dir>down|up|\?) \| .*? \| vk=(?<vk>[0-9A-F]{2}) scan=(?<scan>[0-9A-F]{2}) flags=(?<flags>\S*) extra=(?<extra>[0-9A-F]{8}) \| (?<dev>.*)$",
        RegexOptions.Compiled);

    /// <summary>
    /// 実際の生ログを再生するが、キー名・入力内容・デバイス ID は表示しない。
    /// </summary>
    private static void Replay(string path)
    {
        FloodDetector detector = new FloodDetector(DetectorSettings.Standard());
        long totalDown = 0;
        long suspectDown = 0;
        long suppressed = 0;
        long detections = 0;
        long detectionsBeforeK2 = 0;
        long passedBeforeFirstDetection = 0;
        long previousTimestamp = -1;
        long dayOffset = 0;
        bool seenK2 = false;
        bool seenDetection = false;

        using (StreamReader reader = new StreamReader(path))
        {
            string raw;
            while ((raw = reader.ReadLine()) != null)
            {
                Match match = LogLine.Match(raw);
                if (!match.Success || match.Groups["dir"].Value != "down" ||
                    match.Groups["inj"].Value == "INJ")
                    continue;

                long timestamp = ParseTimestamp(match.Groups["t"].Value);
                if (previousTimestamp >= 0 &&
                    timestamp + dayOffset < previousTimestamp - 43200000L)
                    dayOffset += 86400000L;
                timestamp += dayOffset;
                previousTimestamp = timestamp;

                string device = match.Groups["dev"].Value;
                if (device.StartsWith("K2", StringComparison.OrdinalIgnoreCase))
                    seenK2 = true;

                uint scanCode = uint.Parse(
                    match.Groups["scan"].Value,
                    NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture);
                bool suspect = FloodDetector.IsSuspectScanCode(scanCode);

                totalDown++;
                if (suspect)
                    suspectDown++;

                DetectorResult result = detector.ProcessDown(scanCode, timestamp);
                if (result.Triggered)
                {
                    detections++;
                    if (!seenK2)
                        detectionsBeforeK2++;
                    seenDetection = true;
                }

                if (result.Suppress)
                    suppressed++;
                else if (suspect && !seenDetection)
                    passedBeforeFirstDetection++;
            }
        }

        double rate = suspectDown == 0 ? 0.0 : suppressed * 100.0 / suspectDown;
        Console.WriteLine("Replay file: " + Path.GetFileName(path));
        Console.WriteLine("Down events: " + totalDown);
        Console.WriteLine("Suspect down events: " + suspectDown);
        Console.WriteLine("Detections: " + detections);
        Console.WriteLine("Suppressed suspect down events: " + suppressed);
        Console.WriteLine("Suppression rate: " + rate.ToString("F1", CultureInfo.InvariantCulture) + "%");
        Console.WriteLine("Detections before first K2 event: " + detectionsBeforeK2);
        Console.WriteLine("Suspect events passed before first detection: " + passedBeforeFirstDetection);
    }

    private static long ParseTimestamp(string value)
    {
        DateTime parsed = DateTime.ParseExact(
            value,
            "HH:mm:ss.fff",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None);
        return (long)parsed.TimeOfDay.TotalMilliseconds;
    }
}
