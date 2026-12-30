#!/usr/bin/env python3
"""Train a conservative K2 Flood Guard rule from an existing Raw Input log.

Only aggregate window features and threshold metadata are written to the model.
Raw key names, scan-code sequences, timestamps, and device IDs are never written.
"""

import argparse
from collections import deque
from dataclasses import dataclass
import json
import os
import re
import sys

SUSPECT_SCANS = set(range(0x02, 0x0F)) | {0x29, 0x49}
LINE_RE = re.compile(
    r"^(?P<t>\d{2}:\d{2}:\d{2}\.\d{3}) \| (?P<inj>INJ|HW) \| "
    r"(?P<dir>down|up|\?) \| .*? \| vk=(?P<vk>[0-9A-F]{2}) "
    r"scan=(?P<scan>[0-9A-F]{2}) flags=(?P<flags>\S*) "
    r"extra=(?P<extra>[0-9A-F]{8}) \| (?P<dev>.*)$"
)


@dataclass(frozen=True)
class Event:
    timestamp: int
    scan: int


@dataclass(frozen=True)
class Sample:
    timestamp: int
    down_count: int
    distinct_count: int
    suspect_ratio: float
    sequence_ratio: float


@dataclass(frozen=True)
class Candidate:
    min_downs: int
    min_distinct: int
    min_suspect: float
    min_sequence: float


def parse_timestamp(value):
    hours, minutes, rest = value.split(":")
    seconds, milliseconds = rest.split(".")
    return ((int(hours) * 60 + int(minutes)) * 60 + int(seconds)) * 1000 + int(milliseconds)


def load_events(path):
    events = []
    previous = None
    day_offset = 0
    with open(path, "r", encoding="utf-8", errors="replace") as handle:
        for raw in handle:
            match = LINE_RE.match(raw.rstrip("\r\n"))
            if not match or match.group("dir") != "down" or match.group("inj") == "INJ":
                continue
            timestamp = parse_timestamp(match.group("t"))
            if previous is not None and timestamp + day_offset < previous - 43200000:
                day_offset += 86400000
            timestamp += day_offset
            previous = timestamp
            events.append(Event(timestamp, int(match.group("scan"), 16)))
    if not events:
        raise ValueError("No usable key-down events were found in the log.")
    return events


def features_for(window):
    items = list(window)
    down_count = len(items)
    distinct_count = len({item.scan for item in items})
    suspect_count = sum(1 for item in items if item.scan in SUSPECT_SCANS)
    comparisons = max(0, down_count - 1)
    sequence_transitions = sum(
        1
        for previous, current in zip(items, items[1:])
        if abs(previous.scan - current.scan) == 1
    )
    return Sample(
        timestamp=items[-1].timestamp,
        down_count=down_count,
        distinct_count=distinct_count,
        suspect_ratio=suspect_count / down_count if down_count else 0.0,
        sequence_ratio=sequence_transitions / comparisons if comparisons else 0.0,
    )


def extract_samples(events, window_ms):
    if window_ms < 10 or window_ms > 1000:
        raise ValueError("window_ms must be between 10 and 1000.")
    window = deque()
    samples = []
    for event in events:
        if window and event.timestamp < window[0].timestamp:
            window.clear()
        window.append(event)
        while window and event.timestamp - window[0].timestamp > window_ms:
            window.popleft()
        samples.append(features_for(window))
    return samples


def find_incidents(events, samples):
    """Find high-rate seed groups, then include their lower-rate edges."""
    groups = []
    current = []
    for event in events:
        if event.scan not in SUSPECT_SCANS:
            continue
        if current and event.timestamp - current[-1].timestamp > 2000:
            groups.append(current)
            current = []
        current.append(event)
    if current:
        groups.append(current)

    incidents = []
    for group in groups:
        start = group[0].timestamp
        end = group[-1].timestamp
        has_seed = any(
            start <= sample.timestamp <= end
            and sample.down_count >= 20
            and sample.suspect_ratio >= 0.5
            for sample in samples
        )
        if has_seed:
            incidents.append((start, end))
    if not incidents:
        raise ValueError("No high-confidence flood incident was found; refusing to train.")
    return incidents


def label_samples(samples, incidents, boundary_ms=500):
    positives = []
    negatives = []
    for sample in samples:
        if any(start <= sample.timestamp <= end for start, end in incidents):
            positives.append(sample)
            continue
        near_incident = any(
            start - boundary_ms <= sample.timestamp <= end + boundary_ms
            for start, end in incidents
        )
        if not near_incident:
            negatives.append(sample)
    return positives, negatives


def matches(sample, candidate):
    return (
        sample.down_count >= candidate.min_downs
        and sample.distinct_count >= candidate.min_distinct
        and sample.suspect_ratio >= candidate.min_suspect
        and sample.sequence_ratio >= candidate.min_sequence
    )


def train(events, window_ms=100, hold_ms=1500, normal_event_sets=None):
    samples = extract_samples(events, window_ms)
    incidents = find_incidents(events, samples)
    positives, negatives = label_samples(samples, incidents)
    for normal_events in normal_event_sets or []:
        # Separate normal logs are hard negatives, including any unusual bursts they contain.
        negatives.extend(extract_samples(normal_events, window_ms))
    if not positives or not negatives:
        raise ValueError("Both positive and negative windows are required for training.")

    best = None
    for min_downs in (6, 8, 10, 12, 16):
        for min_distinct in (2, 3, 4, 5, 6, 8):
            if min_distinct > min_downs:
                continue
            for min_suspect in (0.5, 0.7, 0.85, 0.95):
                for min_sequence in (0.0, 0.2, 0.4, 0.6, 0.8):
                    candidate = Candidate(min_downs, min_distinct, min_suspect, min_sequence)
                    # Unseen data can still differ; zero here is only a training constraint.
                    if any(matches(sample, candidate) for sample in negatives):
                        continue
                    true_positives = sum(1 for sample in positives if matches(sample, candidate))
                    if not true_positives:
                        continue
                    coverage = true_positives / len(positives)
                    rank = (
                        coverage,
                        -min_downs,
                        min_distinct,
                        min_suspect,
                        min_sequence,
                    )
                    if best is None or rank > best[0]:
                        best = (rank, candidate, coverage)

    if best is None or best[2] < 0.5:
        raise ValueError("No conservative rule reached 50% coverage; keeping the default rule is safer.")

    _, candidate, coverage = best
    model = {
        "Version": 1,
        "WindowMs": window_ms,
        "MinDowns": candidate.min_downs,
        "MinDistinct": candidate.min_distinct,
        "MinSuspectRatio": candidate.min_suspect,
        "MinSequenceRatio": candidate.min_sequence,
        "HoldMs": hold_ms,
        "PositiveWindows": len(positives),
        "NegativeWindows": len(negatives),
        "IncidentCount": len(incidents),
        "TrainingCoverage": coverage,
        "TrainingFalsePositives": 0,
    }
    return model


def save_model(model, path):
    parent = os.path.dirname(os.path.abspath(path))
    os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        json.dump(model, handle, ensure_ascii=False, indent=2, sort_keys=True)
        handle.write("\n")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", help="Flood log supplying positive incidents; never modified or copied")
    parser.add_argument("--normal-log", action="append", default=[],
                        help="Separate normal typing log used as hard negatives; repeatable")
    parser.add_argument("--out", required=True, help="Output aggregate JSON model")
    parser.add_argument("--window-ms", type=int, default=100)
    parser.add_argument("--hold-ms", type=int, default=1500)
    args = parser.parse_args(argv)
    try:
        events = load_events(args.log)
        normal_event_sets = [load_events(path) for path in args.normal_log]
        model = train(events, args.window_ms, args.hold_ms, normal_event_sets)
        save_model(model, args.out)
    except (OSError, ValueError) as error:
        print("error: {}".format(error), file=sys.stderr)
        return 1
    print(json.dumps(model, ensure_ascii=False, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
