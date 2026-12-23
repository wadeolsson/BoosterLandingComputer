"""Does the approach law oscillate when it is handed a long lateral offset?

Flight 21:19:13 entered Approach 248 m from its gate and held attitude to
within 0.27 rad/s. Flight 21:29:20 entered 957 m out and was swinging at
3.2 rad/s within three ticks, at lower dynamic pressure and a lower descent
rate -- so neither air nor speed explains it. Roll alignment also moved in
that flight, so the two causes are confounded in the logs and have to be
separated somewhere roll does not exist. This is that place: the vertical
law, the lateral law, the bounded-tilt combination and the direction filter
from HoldStationAt, plus a first-order attitude lag, and no roll at all.
"""
import math

KP_ALT, KP_V = 0.35, 1.6
MAX_DESC, MAX_CLIMB, MARGIN = 35.0, 20.0, 1.2
KP_LAT, KD_LAT = 0.12, 0.75
MAX_APPROACH, MAX_TILT_DEG = 45.0, 25.0
FILTER_ALPHA = 0.35

def sim(h0, v0, x0, vx0, max_accel, g=9.81, dt=0.02, tau=0.45, tmax=120.0):
    """h above waypoint, x lateral offset. tau: attitude time constant (s)."""
    h, v, x, vx, t = h0, v0, x0, vx0, 0.0
    tilt_cmd_filt, tilt_actual = 0.0, 0.0
    peak_rate, swings, prev_sign = 0.0, 0, 0
    max_tilt_w = math.tan(math.radians(MAX_TILT_DEG))

    while t < tmax and h > 0.0:
        # --- vertical
        err = -h
        desired = max(-MAX_DESC, min(KP_ALT * err, MAX_CLIMB))
        if err < 0.0:
            avail = max(max_accel - g, 0.1)
            desired = max(desired, -math.sqrt(2.0 * avail * (-err) / MARGIN))
        cmd_v = max(KP_V * (desired - v), -g)
        vert_accel = cmd_v + g                       # |radial*cmd - gravity|

        # --- lateral
        des_vx = KP_LAT * x
        if abs(des_vx) > MAX_APPROACH:
            des_vx = math.copysign(MAX_APPROACH, des_vx)
        lat_accel = (des_vx - vx) * KD_LAT

        # --- bounded tilt, exactly as HoldStationAt combines them
        desired_w = abs(lat_accel) / max_accel if max_accel > 0 else 0.0
        tilt_w = math.copysign(min(desired_w, max_tilt_w), lat_accel)
        need = vert_accel * math.sqrt(1.0 + tilt_w * tilt_w)
        throttle = max(0.0, min(1.0, need / max_accel))

        # --- the commanded direction is filtered, then the vehicle lags it
        tilt_cmd_filt += (tilt_w - tilt_cmd_filt) * FILTER_ALPHA
        rate = (tilt_cmd_filt - tilt_actual) / tau
        tilt_actual += rate * dt
        peak_rate = max(peak_rate, abs(rate))
        s = 1 if rate > 0.02 else (-1 if rate < -0.02 else 0)
        if s and prev_sign and s != prev_sign: swings += 1
        if s: prev_sign = s

        # --- integrate with thrust along the (lagged) actual attitude
        a = throttle * max_accel
        ang = math.atan(tilt_actual)
        v += (a * math.cos(ang) - g) * dt
        vx += (-a * math.sin(ang)) * dt
        h += v * dt
        x += vx * dt
        t += dt

    return dict(t=t, peak_rate=peak_rate, swings=swings, x_end=x, v_end=v, h_end=h)

print("Approach handed off at 3000 m, with the lateral offset each flight actually had.")
print(f"{'offset':>8}{'descent':>9}{'reversals':>11}{'peak tilt rate':>16}{'miss at ground':>16}")
print("-" * 60)
rows = []
for x0, v0, label in [(248.0, -155.0, "21:19:13 (stable)"),
                      (957.0, -112.0, "21:29:20 (thrashed)")]:
    r = sim(3000.0, v0, x0, 23.0 if x0 < 500 else 43.0, max_accel=34.98)
    rows.append((x0, r))
    print(f"{x0:>8.0f}{v0:>9.0f}{r['swings']:>11}{r['peak_rate']:>16.3f}"
          f"{abs(r['x_end']):>16.1f}   {label}")

print()
print("Sweep of lateral offset, everything else held at the stable flight's values:")
print(f"{'offset':>8}{'reversals':>11}{'peak tilt rate':>16}")
print("-" * 36)
for x0 in (100, 200, 250, 400, 600, 800, 957, 1200):
    r = sim(3000.0, -155.0, float(x0), 23.0, max_accel=34.98)
    print(f"{x0:>8}{r['swings']:>11}{r['peak_rate']:>16.3f}")
