"""Replicates the Approach phase's vertical control law outside KSP.

What this is: a check that the law converges and arrests, run across a spread of
handoff states and vehicle thrust levels. It models thrust, weight and the control
law itself, and nothing else -- no drag, no terrain, no engine spool, no attitude
dynamics, no propellant drain. A case that passes here is not a case that lands.

It exists because the alternative was picking the gains by eye. It found two things
worth having: a hard floor near TWR 1.8 for a 2800 m handoff at -200 m/s, below which
no gain choice stops the vehicle, and that the original 18 m/s descent cap was
spending a fifth of a landing propellant budget on descending slowly.
"""

import math

def sim(h0, v0, max_accel, g=9.81, dt=0.02, label=""):
    """Replicates RunApproach's vertical law. h = height above waypoint, v = vertical speed."""
    KP_ALT, KP_V = 0.35, 1.6
    MAX_DESC, MAX_CLIMB, MARGIN = 18.0, 20.0, 1.2
    h, v, t, peak_throttle, fuel = h0, v0, 0.0, 0.0, 0.0
    while t < 400:
        err = -h                                   # targetAlt - alt
        desired = max(-MAX_DESC, min(KP_ALT * err, MAX_CLIMB))
        if err < 0.0:
            avail = max(max_accel - g, 0.1)
            arrestable = math.sqrt(2.0 * avail * (-err) / MARGIN)
            desired = max(desired, -arrestable)
        cmd = KP_V * (desired - v)
        cmd = max(cmd, -g)                          # never command downward thrust
        need = cmd + g                              # |radial*cmd - gravity|
        throttle = max(0.0, min(1.0, need / max_accel))
        peak_throttle = max(peak_throttle, throttle)
        fuel += throttle * dt
        v += (throttle * max_accel - g) * dt
        h += v * dt
        t += dt
        if h <= 0.0:
            return dict(label=label, outcome="REACHED", t=t, v_at_arrival=v,
                        peak_throttle=peak_throttle, burn_s=fuel)
        if h > h0 * 3 + 100:
            return dict(label=label, outcome="DIVERGED (climbed away)", t=t, h=h,
                        peak_throttle=peak_throttle, burn_s=fuel)
        if abs(v) < 0.05 and h < 2.0:
            return dict(label=label, outcome="SETTLED", t=t, v_at_arrival=v,
                        peak_throttle=peak_throttle, burn_s=fuel)
    return dict(label=label, outcome="TIMEOUT", h=h, v=v,
                peak_throttle=peak_throttle, burn_s=fuel)

cases = [
    # (height above waypoint, vertical speed, max thrust accel, description)
    (2800, -200, 20.0, "entry handoff, TWR~2 booster"),
    (2800, -200, 13.0, "entry handoff, marginal TWR~1.3"),
    (2800, -250, 30.0, "entry handoff, high TWR~3"),
    ( 400,  -40, 20.0, "short final to a gate"),
    (  50,   -5, 20.0, "close in, slow"),
    (   0,    0, 20.0, "already at the point (station keeping)"),
    ( -200,   0, 20.0, "below the point -- must climb"),
]

print("%-42s %-22s %7s %8s %9s %8s" % ("case", "outcome", "t(s)", "v_arr", "peak_thr", "burn_s"))
print("-" * 100)
for h, v, a, label in cases:
    r = sim(h, v, a, label=label)
    print("%-42s %-22s %7.1f %8s %9.2f %8.1f" % (
        r["label"], r["outcome"], r["t"],
        ("%.2f" % r["v_at_arrival"]) if "v_at_arrival" in r else "-",
        r["peak_throttle"], r["burn_s"]))
