import unittest

from tools.train_model import (
    Candidate,
    Event,
    extract_samples,
    find_incidents,
    matches,
    train,
)


class TrainModelTests(unittest.TestCase):
    def test_feature_calculation(self):
        events = [
            Event(0, 0x02),
            Event(10, 0x03),
            Event(20, 0x05),
            Event(30, 0x06),
        ]
        sample = extract_samples(events, 100)[-1]
        self.assertEqual(sample.down_count, 4)
        self.assertEqual(sample.distinct_count, 4)
        self.assertEqual(sample.suspect_ratio, 1.0)
        self.assertAlmostEqual(sample.sequence_ratio, 2.0 / 3.0)

    def test_old_events_leave_window(self):
        events = [Event(0, 0x02), Event(101, 0x03)]
        sample = extract_samples(events, 100)[-1]
        self.assertEqual(sample.down_count, 1)
        self.assertEqual(sample.distinct_count, 1)

    def test_training_finds_flood_and_rejects_normal_windows(self):
        events = []
        timestamp = 0
        for index in range(20):
            events.append(Event(timestamp, 0x20 + (index % 4)))
            timestamp += 200
        flood_start = timestamp
        for index in range(400):
            events.append(Event(timestamp, 0x02 + (index % 13)))
            timestamp += 5
        for index in range(20):
            events.append(Event(timestamp, 0x20 + (index % 4)))
            timestamp += 200

        samples = extract_samples(events, 100)
        incidents = find_incidents(events, samples)
        self.assertEqual(len(incidents), 1)
        self.assertEqual(incidents[0][0], flood_start)

        model = train(events, 100, 1500)
        self.assertEqual(model["TrainingFalsePositives"], 0)
        self.assertGreaterEqual(model["TrainingCoverage"], 0.5)
        candidate = Candidate(
            model["MinDowns"],
            model["MinDistinct"],
            model["MinSuspectRatio"],
            model["MinSequenceRatio"],
        )
        flood_sample = max(samples, key=lambda sample: sample.down_count)
        self.assertTrue(matches(flood_sample, candidate))

    def test_separate_normal_log_adds_hard_negatives(self):
        flood = [Event(index * 5, 0x02 + (index % 13)) for index in range(400)]
        normal = [Event(100000 + index * 200, 0x20 + (index % 4)) for index in range(20)]
        model = train(flood, 100, 1500, [normal])
        self.assertEqual(model["NegativeWindows"], len(normal))
        self.assertEqual(model["IncidentCount"], 1)

    def test_normal_only_log_is_rejected(self):
        events = [Event(index * 200, 0x20 + (index % 4)) for index in range(30)]
        with self.assertRaises(ValueError):
            train(events)


if __name__ == "__main__":
    unittest.main()
