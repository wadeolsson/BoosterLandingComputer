"""Does matching the target's velocity actually remove the tail-chase lag?

The station-keeping law commands a lateral velocity proportional to the offset and
then drives the vehicle's velocity to it.  Flown at something that is itself moving,
that law has nowhere to put the target's velocity except into the offset: the vehicle
settles wherever offset * Kp equals the barge's speed, which is a standing error of
speed / Kp -- 8.3 m for every m/s at the gains in ModuleFlightComputer.

The fix adds the point's own velocity to the commanded velocity, so the proportional
term is free to go to zero.  This checks that claim against the real gains, including
the tilt bound, rather than against the algebra alone.

Run: python3 droneship_lead_sim.py
"""

import math

KP = 0.12            # ApproachLateralKp
KD = 0.75            # ApproachLateralKd
MAX_TILT_DEG = 25.0  # ApproachMaxTiltDegrees
MAX_APPROACH = 45.0  # ApproachMaxApproachSpeed
THRUST_ACCEL = 18.0  # a lightly loaded booster on its landing engine, m/s^2
DT = 0.02            # one physics tick
SETTLE_AFTER = 120.0 # seconds of flight before measuring the standing error


def run(barge_speed, lead, duration=240.0, start_offset=200.0):
    """Returns (mean |offset| after settling, max |offset| after settling)."""
    # One axis is enough: the lag is along the direction of travel.
    target_x = 0.0
    x = -start_offset          # vehicle starts behind the barge
    v = 0.0

    # The tilt bound caps lateral acceleration, exactly as the flight code does by
    # weighting the burn direction off the vertical.
    max_lateral = THRUST_ACCEL * math.tan(math.radians(MAX_TILT_DEG))

    samples = []
    t = 0.0
    while t < duration:
        target_x += barge_speed * DT

        offset = target_x - x
        desired = offset * KP
        if abs(desired) > MAX_APPROACH:              # cap the closing rate
            desired = math.copysign(MAX_APPROACH, desired)
        if lead:
            desired += barge_speed                   # then match the point's motion

        accel = (desired - v) * KD
        accel = max(-max_lateral, min(max_lateral, accel))

        v += accel * DT
        x += v * DT

        if t >= SETTLE_AFTER:
            samples.append(abs(offset))
        t += DT

    return sum(samples) / len(samples), max(samples)


def main():
    print(f"gains: Kp={KP} Kd={KD} tilt<={MAX_TILT_DEG} deg, thrust={THRUST_ACCEL} m/s^2")
    print(f"standing error predicted for the un-led law: speed / Kp = speed * {1.0 / KP:.2f}\n")
    print(f"{'barge m/s':>9} | {'no lead (m)':>22} | {'with lead (m)':>22} | verdict")
    print("-" * 78)

    failures = []
    for barge_speed in (0.0, 1.0, 3.0, 5.0, 8.0, 12.0):
        plain_mean, plain_max = run(barge_speed, lead=False)
        lead_mean, lead_max = run(barge_speed, lead=True)
        predicted = barge_speed / KP

        # The un-led law should sit at the predicted lag; the led law should reach the
        # deck.  Half a metre is the tolerance -- well inside the 2.5 m settle radius
        # the capture phase uses.
        ok = lead_mean < 0.5 and abs(plain_mean - predicted) < 0.5
        if not ok:
            failures.append(barge_speed)

        print(f"{barge_speed:9.1f} | mean {plain_mean:7.2f} max {plain_max:7.2f} "
              f"| mean {lead_mean:7.2f} max {lead_max:7.2f} "
              f"| {'ok' if ok else 'FAIL'} (predicted lag {predicted:.1f})")

    print()
    if failures:
        print(f"FAIL at barge speeds: {failures}")
        return 1

    print("PASS: the un-led law settles at exactly the predicted lag, and matching the")
    print("point's velocity drives it to zero at every speed tested.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
