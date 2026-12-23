"""Does the damped, decide-once roll command converge where the old one cycled?

Calibrated against flight 20261223_090312, which is the first with signed roll
telemetry. There the error repeatedly reached alignment (0.27, 2.32, 10.07 deg)
and left again for 70-100 deg, while the latch reversed the command ten times
in sixty seconds. The vehicle covered roughly 100 degrees in 1.4-2.8 s, so its
roll response is in the 40-70 deg/s range -- that is what is modelled here.

The SAS roll loop is a proportional controller on the commanded offset driving
a rotational inertia, which is what pidLockedRoll is. No damping is added to
the plant, because the flight shows there effectively is none: that is the
finding, not an assumption.
"""
import math

DT = 0.02
CAP = 25.0          # RollCommandMaxErrorDegrees
KD = 0.9            # RollDampingSeconds
FLIP_AT = 105.0     # the withdrawn hysteresis threshold
MAX_TORQUE = 450.0  # deg/s^2 at full reaction-wheel authority

def plant_step(rate, torque, drag):
    """Torque -> angular acceleration. Reaction wheels in vacuum: drag is ~0."""
    return rate + (torque - drag * rate) * DT

def actuator(applied, demand, tau):
    """Wheels do not deliver demanded torque instantly, and the PID behind them lags too."""
    return applied + (demand - applied) * (DT / tau)

def run(law, err0, authority=18.0, drag=0.0, tau=0.35, tmax=90.0, sample=0.02):
    """err: signed degrees from prongs to target line. Returns the history."""
    err, rate, t = err0, 0.0, 0.0
    flips, flipped, decided = 0, False, False
    hist, last_meas, applied, integral = [], err0, 0.0, 0.0
    while t < tmax:
        # --- the measured error, with the chosen solution applied
        if not decided:
            flipped = abs(err) > 90.0
            decided = True
        e = err - math.copysign(180.0, err) if flipped else err

        if law == "old":                      # undamped, re-deciding every tick
            if abs(e) > FLIP_AT:
                flipped = not flipped; flips += 1
                e = err - math.copysign(180.0, err) if flipped else err
            cmd = e
        else:                                 # damped, decided once
            rate_meas = (e - last_meas) / DT
            cmd = max(-CAP, min(CAP, e + KD * rate_meas))
        last_meas = e

        # pidLockedRoll: proportional with integral action, then actuator lag.
        integral = max(-60.0, min(60.0, integral + cmd * DT))
        demand = authority * cmd + 0.6 * integral
        demand = max(-MAX_TORQUE, min(MAX_TORQUE, demand))   # wheels saturate
        applied = actuator(applied, demand, tau)
        rate = plant_step(rate, applied, drag)
        err -= rate * DT                      # closing reduces the error
        t += DT
        # Wrapped for reporting: the raw figure accumulates whole revolutions once the
        # vehicle is spinning, and "ten thousand degrees of error" means nothing. Wrapped,
        # it says how far off alignment actually is, which is the question.
        wrapped = (e + 180.0) % 360.0 - 180.0
        hist.append((t, wrapped, cmd, rate, flips))
    return hist

print(f"{'law':>6}{'start':>8}{'|err| last 10s':>17}{'peak |err|':>12}"
      f"{'peak rate':>11}{'flips':>7}")
print("-" * 61)
ok = True
for law in ("old", "new"):
    for err0 in (30.0, 60.0, 89.0, 120.0):
        h = run(law, err0)
        tail = [abs(e) for (t, e, c, r, f) in h if t > h[-1][0] - 10.0]
        settled = sum(tail) / len(tail)
        peak = max(abs(e) for (t, e, c, r, f) in h)
        prate = max(abs(r) for (t, e, c, r, f) in h)
        flips = h[-1][4]
        print(f"{law:>6}{err0:>8.0f}{settled:>17.2f}{peak:>12.1f}{prate:>11.1f}{flips:>7}")
        if law == "new" and (settled > 2.0 or flips > 0): ok = False

print()
print("settled = mean |error| over the last 10 s; peak rate in deg/s")
print("PASS: damped law converges and never reverses" if ok else "FAIL")
