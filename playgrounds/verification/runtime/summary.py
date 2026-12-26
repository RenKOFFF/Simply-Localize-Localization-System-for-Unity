"""Compare samples.csv from one or more Runtime probe builds. Stdlib only."""
import csv
import sys
from collections import defaultdict
from math import ceil
from statistics import median


def report(path):
    phases = defaultdict(list)
    with open(path, encoding="ascii", newline="") as stream:
        for row in csv.DictReader(stream):
            phases[row["mode"], row["phase"]].append(row)
    print(path)
    print("mode   phase        n  wait(ms) frame*    p95  worst     GC(KiB)   heap   unity   peak   labels  event  lang  live")
    for (mode, phase), rows in phases.items():
        def values(key):
            return [float(r[key]) for r in rows]

        gc = median(values("frameAllocBytes"))
        allocated = f"{gc/1024:.1f}" if gc >= 0 else "n/a"
        gaps = sorted(values("maxFrameMs"))
        print(f"{mode:6} {phase:11} {len(rows):2} {median(values('ms')):9.2f}"
              f" {median(gaps):6.2f} {gaps[ceil(.95 * len(gaps)) - 1]:6.2f} {max(gaps):6.2f}"
              f" {allocated:>11}"
              f" {max(values('heapUsedBytes'))/2**20:6.1f} {max(values('unityAllocatedBytes'))/2**20:7.1f}"
              f" {max(values('peakUnityBytes'))/2**20:6.1f}"
              f" {median(values('refreshes')):8.0f} {median(values('events')):6.0f}"
              f" {median(values('languageEvents')):5.0f} {max(values('resources')):5.0f}")
    print("frame* = median of per-operation maxima (ms); heap and unity = largest end sample (MiB).")


if __name__ == "__main__":
    for filename in sys.argv[1:]:
        report(filename)
