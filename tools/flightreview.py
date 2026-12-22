#!/usr/bin/env python3
"""Score recorded BoosterLandingComputer flights and flag failure signatures.

This reads the CSVs the mod writes to GameData/BoosterLandingComputer/FlightLogs
and grades each flight, so a test session ends with a verdict instead of a
directory of numbers to read by hand.

It scores flights that were flown; it does not re-fly them. Re-running guidance
offline would need a model of KSP's aerodynamics and terrain, which this
deliberately does not pretend to have. What it can do is catch the failures that
are visible in the record -- and the one that grounded the project in June 2026
was visible in the mass column all along.

Usage:
    tools/flightreview.py                 # score every log, newest campaign last
    tools/flightreview.py --since 2026062 # only matching log names
    tools/flightreview.py --detail NAME   # phase-by-phase trace of one flight
"""

import argparse
import csv
import glob
import os
import sys
from collections import OrderedDict

DEFAULT_LOG_DIR = os.path.join(
    os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
    "GameData", "BoosterLandingComputer", "FlightLogs")

# A touchdown the vehicle walks away from. KSP's stock landing legs break above
# roughly 6 m/s, so the threshold is the hardware's, not a taste.
SURVIVABLE_TOUCHDOWN_SPEED = 6.0
PRECISION_LANDING_METRES = 10.0
# Below this the vehicle is close enough to the ground that the log ending is a
# landing rather than a log that stops mid-descent.
NEAR_GROUND_METRES = 20.0


def read_flight(path):
    with open(path, newline="") as handle:
        rows = [row for row in csv.DictReader(handle)]
    return [row for row in rows if row.get("phase")]


def number(row, key, default=0.0):
    try:
        return float(row[key])
    except (KeyError, TypeError, ValueError):
        return default


def grade(rows):
    """Outcome, plus the few numbers that decide it."""
    last = rows[-1]
    phases = list(OrderedDict.fromkeys(row["phase"] for row in rows))

    height = number(last, "heightFromTerrain")
    descent = -number(last, "verticalSpeed")
    miss = number(last, "currentMissDistance")

    # Logs written since the situation column arrived say outright whether the
    # vehicle was still flying, so they need no guessing.
    situation = (last.get("situation") or "").strip()
    if situation == "CAPTURED":
        # A catch, written by the computer itself when the grapple welded it to
        # whatever caught it. The only outcome here the vehicle does not reach
        # under its own power, and the only one where the ground met it halfway.
        outcome = "CAUGHT"
    elif situation in ("LANDED", "SPLASHED"):
        outcome = "LANDED" if descent <= SURVIVABLE_TOUCHDOWN_SPEED else "HARD LANDING"
    elif situation:
        outcome = "CRASHED" if height <= NEAR_GROUND_METRES else "INCOMPLETE"
    elif "Touchdown" in phases:
        outcome = "LANDED" if descent <= SURVIVABLE_TOUCHDOWN_SPEED else "HARD LANDING"
    elif height <= NEAR_GROUND_METRES and descent <= SURVIVABLE_TOUCHDOWN_SPEED:
        # Older logs predate the situation column. Near the ground and nearly
        # stopped is the shape of a landing, but the record cannot confirm one --
        # the asterisk says the verdict was inferred, not read.
        outcome = "LANDED*"
    elif height <= NEAR_GROUND_METRES:
        outcome = "CRASHED"
    else:
        outcome = "INCOMPLETE"

    return outcome, height, descent, miss, phases


def diagnose(rows):
    """Failure signatures visible in the record."""
    found = []

    # Thrust commanded, nothing consumed. The engine reports maxThrust whether or
    # not it has propellant, so a dry engine looks healthy everywhere except here:
    # the mass stops falling while the throttle climbs.
    starved_for = 0
    worst_throttle = 0.0
    for previous, current in zip(rows, rows[1:]):
        throttle = number(current, "throttle")
        burning = throttle > 0.05
        mass_unchanged = abs(number(current, "massTonnes") - number(previous, "massTonnes")) < 1e-6
        if burning and mass_unchanged:
            starved_for += 1
            worst_throttle = max(worst_throttle, throttle)
        else:
            starved_for = 0
        if starved_for >= 5:
            found.append(
                "propellant starvation: throttle to %.2f with no mass change" % worst_throttle)
            break

    # Descent still steepening below 100 m is the shape of a burn that is losing.
    low = [row for row in rows if number(row, "heightFromTerrain") < 100.0]
    if len(low) >= 5:
        speeds = [-number(row, "verticalSpeed") for row in low]
        if speeds[-1] > speeds[0] + 5.0 and speeds[-1] > 15.0:
            found.append("descent accelerating below 100 m (%.0f -> %.0f m/s)"
                         % (speeds[0], speeds[-1]))

    # Saturated throttle means the solver has no authority left to correct with.
    pinned = sum(1 for row in rows if number(row, "throttle") >= 0.99)
    if pinned >= 10:
        found.append("throttle pinned at full for %d samples" % pinned)

    # Present only in logs written after the propellant guard landed.
    if "remainingBurnSeconds" in rows[0]:
        underfunded = [
            row for row in rows
            if number(row, "requiredBurnSeconds", -1) >= 0
            and number(row, "remainingBurnSeconds") < number(row, "requiredBurnSeconds")]
        if underfunded:
            first = underfunded[0]
            found.append("burn underfunded from T+%.1fs (%.1fs left, %.1fs needed)"
                         % (number(first, "missionTime"),
                            number(first, "remainingBurnSeconds"),
                            number(first, "requiredBurnSeconds")))

    return found


def detail(path):
    rows = read_flight(path)
    if not rows:
        print("no usable rows in %s" % path)
        return
    print("%s\n" % os.path.basename(path))
    print("  %-7s %-12s %8s %9s %8s %7s" % ("T+", "PHASE", "HEIGHT", "V.SPEED", "THROTTLE", "MISS"))
    current = None
    for row in rows:
        if row["phase"] != current:
            current = row["phase"]
            print("  %-7.2f %-12s %8.1f %9.2f %8.2f %7.1f" % (
                number(row, "missionTime"), current, number(row, "heightFromTerrain"),
                number(row, "verticalSpeed"), number(row, "throttle"),
                number(row, "currentMissDistance")))
    last = rows[-1]
    print("  %-7.2f %-12s %8.1f %9.2f %8.2f %7.1f   <- final" % (
        number(last, "missionTime"), last["phase"], number(last, "heightFromTerrain"),
        number(last, "verticalSpeed"), number(last, "throttle"),
        number(last, "currentMissDistance")))

    outcome, _, descent, miss, _ = grade(rows)
    print("\n  %s -- %.1f m from target at %.1f m/s" % (outcome, miss, descent))
    for note in diagnose(rows):
        print("  ! %s" % note)


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--logs", default=DEFAULT_LOG_DIR, help="flight log directory")
    parser.add_argument("--since", default="", help="only logs whose name contains this")
    parser.add_argument("--detail", default="", help="trace one flight by (partial) name")
    args = parser.parse_args()

    paths = sorted(glob.glob(os.path.join(args.logs, "*.csv")))
    if args.since:
        paths = [p for p in paths if args.since in os.path.basename(p)]
    if args.detail:
        paths = [p for p in paths if args.detail in os.path.basename(p)]
        if not paths:
            sys.exit("no log matching %r" % args.detail)
        detail(paths[0])
        return
    if not paths:
        sys.exit("no logs in %s" % args.logs)

    print("%-17s %-13s %9s %9s %7s  %s" % ("FLIGHT", "OUTCOME", "MISS", "V.SPEED", "SECS", "NOTES"))

    tally = {}
    precise = 0
    scored = 0
    for path in paths:
        rows = read_flight(path)
        if len(rows) < 2:
            continue
        scored += 1
        outcome, _, descent, miss, _ = grade(rows)
        notes = diagnose(rows)
        tally[outcome] = tally.get(outcome, 0) + 1
        if (outcome == "CAUGHT" or outcome.startswith("LANDED")) \
                and miss <= PRECISION_LANDING_METRES:
            precise += 1
        print("%-17s %-13s %8.1fm %8.1f %7.1f  %s" % (
            os.path.basename(path)[:17], outcome, miss, descent,
            number(rows[-1], "missionTime"), "; ".join(notes)))

    print("\n%d flights scored" % scored)
    for outcome in sorted(tally):
        print("  %-13s %d" % (outcome, tally[outcome]))
    print("  %-13s %d  (landed or caught within %.0f m)" % ("precise", precise, PRECISION_LANDING_METRES))


if __name__ == "__main__":
    main()
