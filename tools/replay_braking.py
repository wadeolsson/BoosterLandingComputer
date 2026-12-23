"""Replays a recorded landing burn under the old and new braking-height laws.

Why: the suicide-burn solver reaches zero speed at the bottom of whatever height
it is handed. Handed the height above *terrain* it flies through a catch point
several metres up; handed the height above the *target* it stops there. This takes
a real flight's state at landing-burn ignition and asks what each law would do.

Models thrust, weight and the vertical law only -- no drag, no tilt cosine loss,
no engine spool, no throttle rate limit, and a constant max thrust acceleration
taken at ignition (really it rises as propellant burns off). Both columns carry
the same optimism, so the comparison holds even though neither number is a
prediction of what KSP would show.
"""
import csv, os, sys

ARMS_ABOVE_GROUND = 8.0   # where the booster met the arms in both recorded flights
MARGIN = 1.2              # LandingBurnDecelSafetyMargin
DT = 0.02


def descend(h0, v0, max_accel, g, target_h, stop_at):
    """Fly the vertical law down. target_h is what the law brakes against;
    stop_at is the height we report arrival speed for."""
    h, v, t = h0, v0, 0.0
    while t < 300.0:
        height = max(0.0, min(h, h - target_h))
        required = (v * v) / (2.0 * max(height, 0.01)) if v < 0 else 0.0
        cmd = max(required * MARGIN, -g)
        throttle = max(0.0, min(1.0, (cmd + g) / max_accel))
        v += (throttle * max_accel - g) * DT
        h += v * DT
        t += DT
        if h <= stop_at:
            return v, t
    return None, t


def run(path):
    rows = list(csv.DictReader(open(path)))
    lb = [r for r in rows if r["phase"] == "LandingBurn"]
    if not lb:
        print("  no landing burn in", os.path.basename(path))
        return

    h0 = float(lb[0]["heightFromTerrain"])
    v0 = float(lb[0]["verticalSpeed"])
    a = float(lb[0]["maxThrustAccel"])
    g = float(lb[0]["gravityAccel"])
    last = rows[-1]

    print("  %s" % os.path.basename(path))
    print("    ignition:  h=%7.0f m   v=%7.1f m/s   maxAccel=%.1f m/s^2 (TWR %.1f)"
          % (h0, v0, a, a / g))
    print("    recorded:  reached h=%.1f m still descending at %.2f m/s"
          % (float(last["heightFromTerrain"]), float(last["verticalSpeed"])))

    old_v, _ = descend(h0, v0, a, g, 0.0, ARMS_ABOVE_GROUND)
    new_v, _ = descend(h0, v0, a, g, ARMS_ABOVE_GROUND, ARMS_ABOVE_GROUND)

    # Calibration against the one law we have real observations of. The gap is not a
    # consistent bias: flight 1 came out worse than modelled (no throttle rate limit or
    # engine spool here) and flight 2 better (the hover-zone branch, which this does not
    # model, held it slow). So treat these as bracketing reality, not predicting it. The
    # structural point survives either way -- the old law has no stop target at the arms
    # and the new one does.
    observed = float(last["verticalSpeed"])
    print("    OLD law (brakes to ground):  crosses the arms at %6.2f m/s" % old_v)
    print("    NEW law (brakes to target):  arrives at the arms at %6.2f m/s" % new_v)
    print("    calibration: this model put the OLD law at %.2f; the flight recorded %.2f."
          % (old_v, observed))
    print()


for p in sys.argv[1:]:
    run(p)
