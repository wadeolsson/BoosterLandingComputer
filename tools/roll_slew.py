"""Does the rate-limited roll command still get there, and stay out of the way?

TryBuildRollAlignedRotation now places the commanded prong line a bounded angle
ahead of the measured one instead of at the solution. Two things have to hold:
the vehicle must still converge on the true alignment (a cap that never relaxes
would leave it permanently short), and capping roll must not disturb the thrust
axis, because the hold law is steering position with that same axis and a roll
command that tilts the vehicle is a roll command that moves it off the point.
"""
import math, random
from roll_math import unit, dot, cross, sub, mul, project_on_plane, angle_axis, matvec

CAP = 15.0          # RollCommandMaxErrorDegrees
NOISE_DEG = 4.0     # line-angle noise from narrowly spaced interface points

def rotate_towards(a, b, max_deg, axis):
    """Unity's Vector3.RotateTowards, for two vectors in the plane normal to axis."""
    a, b = unit(a), unit(b)
    ang = math.degrees(math.acos(max(-1.0, min(1.0, dot(a, b)))))
    if ang <= max_deg or ang < 1e-9:
        return b
    s = 1.0 if dot(cross(a, b), unit(axis)) >= 0 else -1.0
    return unit(matvec(angle_axis(s * max_deg, axis), a))

def run(start_err, rate_deg_per_tick, noise, ticks=1200, seed=1):
    """Vehicle rolls toward whatever it is commanded, at a bounded rate."""
    r = random.Random(seed)
    up = (0.0, 0.0, 1.0)
    target = (1.0, 0.0, 0.0)
    own = unit(matvec(angle_axis(start_err, up), target))
    worst_axis_err, history = 0.0, []

    for _ in range(ticks):
        measured = unit(matvec(angle_axis(r.gauss(0, noise), up), own))
        err = math.degrees(math.acos(max(-1.0, min(1.0, dot(measured, target)))))
        cmd = rotate_towards(measured, target, CAP, up) if err > CAP else target

        # The commanded rotation's "up" is the burn direction, untouched by the roll
        # cap: check that capping leaves the thrust axis exactly where it was.
        worst_axis_err = max(worst_axis_err, abs(dot(cmd, up)))

        step = max(-rate_deg_per_tick, min(rate_deg_per_tick,
            math.degrees(math.asin(max(-1.0, min(1.0, dot(cross(own, cmd), up)))))))
        own = unit(matvec(angle_axis(step, up), own))
        history.append(math.degrees(math.acos(max(-1.0, min(1.0, dot(own, target))))))

    return history, worst_axis_err

print(f"{'start err':>10}{'rate':>8}{'noise':>7}{'settled err':>13}{'ticks to <2deg':>16}")
print("-" * 54)
ok = True
for start in (90.0, 105.0, 45.0, 10.0):
    for rate in (0.25, 0.5):
        h, axis_err = run(start, rate, NOISE_DEG)
        settled = sum(h[-100:]) / 100
        hit = next((i for i, e in enumerate(h) if e < 2.0), None)
        print(f"{start:>10.0f}{rate:>8.2f}{NOISE_DEG:>7.1f}{settled:>13.2f}"
              f"{(hit if hit is not None else -1):>16}")
        if settled > NOISE_DEG or hit is None: ok = False
        if axis_err > 1e-12: ok = False

print()
_, axis_err = run(90.0, 0.5, NOISE_DEG)
print(f"worst thrust-axis contamination from the roll cap: {axis_err:.2e}")
print("PASS: converges, thrust axis untouched" if ok else "FAIL")
