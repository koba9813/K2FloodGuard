using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using K2FloodGuard;

internal static class LearnedDetectorTests
{
    private static int assertions;

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 4 && args[0] == "--replay" && args[2] == "--model")
            {
                Replay(args[1], args[3]);
                return 0;
            }
            if (args.Length != 0)
                throw new ArgumentException("Usage: LearnedDetectorTests.exe [--replay <log> --model <model>]");

            RunUnitTests();
            Console.WriteLine("Learned detector unit tests: OK (" + assertions + " assertions)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }

    private static LearningModel CreateModel()
    {
        return new LearningModel
        {
            Version = 1,
            WindowMs = 100,
            MinDowns = 6,
            MinDistinct = 4,
            MinSuspectRatio = 0.5,
            MinSequenceRatio = 0.5,
            HoldMs = 1500,
            TrainingCoverage = 1.0,
            TrainingFalsePositives = 0
        };
    }

    private static void RunUnitTests()
    {
        TestFeatureCalculation();
        TestNormalTyping();
        TestFlood();
        TestFastNonSequentialInput();
        TestNonSuspectTrigger();
        TestCooldownAndReset();
        TestModelValidation();
    }

    private static void TestFeatureCalculation()
    {
        TimedInput[] events =
        {
            new TimedInput(0, 0x02), new TimedInput(10, 0x03),
            new TimedInput(20, 0x05), new TimedInput(30, 0x06)
        };
        InputFeature feature = InputFeatureExtractor.Compute(events);
        Assert(feature.DownCount == 4 && feature.DistinctCount == 4, "Feature counts are wrong.");
        Assert(feature.SuspectRatio == 1.0, "Suspect ratio is wrong.");
        Assert(Math.Abs(feature.SequenceRatio - 2.0 / 3.0) < 0.000001,
            "Sequence ratio is wrong.");
    }

    private static void TestNormalTyping()
    {
        LearnedDetector detector = new LearnedDetector(CreateModel());
        for (int i = 0; i < 40; i++)
        {
            DetectorResult result = detector.ProcessDown(
                (uint)(0x20 + (i % 4)), i * 120L);
            Assert(!result.Suppress && !result.Triggered,
                "Normal typing triggered the learned detector.");
        }
    }

    private static void TestFlood()
    {
        LearnedDetector detector = new LearnedDetector(CreateModel());
        for (int i = 0; i < 5; i++)
            Assert(!detector.ProcessDown((uint)(0x02 + i), i * 10L).Triggered,
                "Learned detector triggered before its threshold.");

        DetectorResult result = detector.ProcessDown(0x07, 50L);
        Assert(result.Triggered && result.Suppress && result.Blocking,
            "Learned detector did not suppress the flood threshold event.");
    }

    private static void TestFastNonSequentialInput()
    {
        LearnedDetector detector = new LearnedDetector(CreateModel());
        uint[] scans = { 0x02, 0x05, 0x08, 0x0B, 0x03, 0x06, 0x09, 0x0C };
        for (int i = 0; i < scans.Length; i++)
        {
            DetectorResult result = detector.ProcessDown(scans[i], i * 5L);
            Assert(!result.Triggered && !result.Suppress,
                "Fast but non-sequential input matched the flood signature.");
        }
    }

    private static void TestNonSuspectTrigger()
    {
        LearnedDetector detector = new LearnedDetector(CreateModel());
        for (int i = 0; i < 5; i++)
            detector.ProcessDown((uint)(0x02 + i), i * 10L);

        DetectorResult other = detector.ProcessDown(0x1E, 50L);
        Assert(other.Triggered && !other.Suppress && other.Blocking,
            "A non-suspect key must pass even when it completes a detection window.");
        DetectorResult next = detector.ProcessDown(0x02, 60L);
        Assert(next.Suppress && next.Blocking,
            "Suspect input after a non-suspect trigger must be suppressed.");
    }

    private static void TestCooldownAndReset()
    {
        LearnedDetector detector = new LearnedDetector(CreateModel());
        for (int i = 0; i < 6; i++)
            detector.ProcessDown((uint)(0x02 + i), i * 10L);

        Assert(detector.ProcessDown(0x02, 60L).Suppress,
            "Continuing flood input was not suppressed.");
        DetectorResult expired = detector.ProcessDown(0x02, 1560L);
        Assert(!expired.Suppress && !expired.Triggered,
            "Learned detector did not expire after its quiet period.");

        detector.Reset();
        Assert(!detector.ProcessDown(0x02, 2000L).Suppress,
            "Reset did not clear learned detector state.");
    }

    private static void TestModelValidation()
    {
        LearningModel tooEarly = CreateModel();
        tooEarly.MinDowns = 5;
        AssertThrows(tooEarly, "A model that triggers before six downs was accepted.");

        LearningModel falsePositive = CreateModel();
        falsePositive.TrainingFalsePositives = 1;
        AssertThrows(falsePositive, "A model with training false positives was accepted.");

        LearningModel notFinite = CreateModel();
        notFinite.MinSuspectRatio = double.NaN;
        AssertThrows(notFinite, "A non-finite model threshold was accepted.");
    }

    private static void AssertThrows(LearningModel model, string message)
    {
        bool thrown = false;
        try { new LearnedDetector(model); }
        catch (InvalidDataException) { thrown = true; }
        Assert(thrown, message);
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

    private static void Replay(string logPath, string modelPath)
    {
        LearningModel model = LearningModel.Load(modelPath);
        LearnedDetector detector = new LearnedDetector(model);
        long totalDown = 0, suspectDown = 0, suppressed = 0, detections = 0;
        long detectionsBeforeK2 = 0, passedBeforeFirst = 0, passedAfterFirst = 0;
        long previousTimestamp = -1, dayOffset = 0;
        bool seenK2 = false, seenDetection = false;

        using (StreamReader reader = new StreamReader(logPath))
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
                uint scanCode = uint.Parse(match.Groups["scan"].Value,
                    NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                bool suspect = FloodDetector.IsSuspectScanCode(scanCode);

                totalDown++;
                if (suspect) suspectDown++;
                DetectorResult result = detector.ProcessDown(scanCode, timestamp);
                if (result.Triggered)
                {
                    detections++;
                    if (!seenK2) detectionsBeforeK2++;
                    seenDetection = true;
                }
                if (result.Suppress)
                    suppressed++;
                else if (suspect && !seenDetection)
                    passedBeforeFirst++;
                else if (suspect)
                    passedAfterFirst++;
            }
        }

        double rate = suspectDown == 0 ? 0.0 : suppressed * 100.0 / suspectDown;
        Console.WriteLine("Model: MinDowns=" + model.MinDowns +
            ", MinDistinct=" + model.MinDistinct +
            ", MinSuspectRatio=" + model.MinSuspectRatio.ToString(CultureInfo.InvariantCulture) +
            ", MinSequenceRatio=" + model.MinSequenceRatio.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine("Down events: " + totalDown);
        Console.WriteLine("Suspect down events: " + suspectDown);
        Console.WriteLine("Detections: " + detections);
        Console.WriteLine("Suppressed suspect down events: " + suppressed);
        Console.WriteLine("Suppression rate: " + rate.ToString("F1", CultureInfo.InvariantCulture) + "%");
        Console.WriteLine("Detections before first K2 event: " + detectionsBeforeK2);
        Console.WriteLine("Suspect events passed before first detection: " + passedBeforeFirst);
        Console.WriteLine("Suspect events passed after first detection: " + passedAfterFirst);
    }

    private static long ParseTimestamp(string value)
    {
        DateTime parsed = DateTime.ParseExact(value, "HH:mm:ss.fff",
            CultureInfo.InvariantCulture, DateTimeStyles.None);
        return (long)parsed.TimeOfDay.TotalMilliseconds;
    }
}
