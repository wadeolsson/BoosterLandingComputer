"""Sensitivity sweep for the Approach phase's descent-rate cap and thrust floor.

Same model and same caveats as approach_sim.py -- see that file. This one answers
"what should the constant be", which is how ApproachMaxDescentSpeed ended up at 35.
"""

import math

def sim(h0, v0, max_accel, max_desc, g=9.81, dt=0.02):
    KP_ALT, KP_V, MAX_CLIMB, MARGIN = 0.35, 1.6, 20.0, 1.2
    h, v, t, fuel = h0, v0, 0.0, 0.0
    while t < 600:
        err = -h
        desired = max(-max_desc, min(KP_ALT * err, MAX_CLIMB))
        if err < 0.0:
            avail = max(max_accel - g, 0.1)
            desired = max(desired, -math.sqrt(2.0 * avail * (-err) / MARGIN))
        cmd = max(KP_V * (desired - v), -g)
        throttle = max(0.0, min(1.0, (cmd + g) / max_accel))
        fuel += throttle * dt
        v += (throttle * max_accel - g) * dt
        h += v * dt
        t += dt
        if h <= 0.0:
            return ("HIT" if v < -2.0 else "ok"), t, v, fuel
        if abs(v) < 0.05 and h < 2.0:
            return "ok", t, v, fuel
    return "timeout", t, v, fuel

print("Descent-rate cap sensitivity -- handoff at 2800 m above the gate, TWR~2 (a=20)")
print("%10s %8s %8s %9s %9s" % ("cap(m/s)", "verdict", "t(s)", "v_arr", "burn_s"))
for cap in (12, 18, 25, 35, 50, 80):
    verdict, t, v, fuel = sim(2800, -200, 20.0, cap)
    print("%10d %8s %8.1f %9.2f %9.1f" % (cap, verdict, t, v, fuel))

print()
print("Same, but handing off from a realistic gate height (400 m, -40 m/s)")
print("%10s %8s %8s %9s %9s" % ("cap(m/s)", "verdict", "t(s)", "v_arr", "burn_s"))
for cap in (12, 18, 25, 35, 50):
    verdict, t, v, fuel = sim(400, -40, 20.0, cap)
    print("%10d %8s %8.1f %9.2f %9.1f" % (cap, verdict, t, v, fuel))

print()
print("Minimum TWR that can arrest a 2800 m / -200 m/s handoff:")
for a in (13, 15, 18, 20, 25, 30):
    verdict, t, v, fuel = sim(2800, -200, float(a), 18)
    print("   a=%4.1f m/s^2 (TWR %.2f): %-8s v_arrival=%8.2f  burn_s=%5.1f" % (
        a, a / 9.81, verdict, v, fuel))
