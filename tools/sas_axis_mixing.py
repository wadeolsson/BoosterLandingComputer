"""Does lockedMode smear roll error into pitch and yaw?

Reproduces both branches of VesselSAS::ControlUpdate from the disassembly:

    rotationDelta = Inverse(Inverse(current) * lockedRotation).eulerAngles
    if (!lockedMode) { pitch,yaw <- PitchYawAngle(current, targetOrientation) }
    angularDelta = AngularTrim(rotationDelta)

Unity's eulerAngles is the ZXY decomposition: q == Ry(y) * Rx(x) * Rz(z).

The axis mapping, also from the disassembly, and not the one you would guess:

    rotationDelta.x = -neededPitch   ->  pidLockedPitch     (overwritten when !locked)
    rotationDelta.z =  neededYaw     ->  pidLockedYaw       (overwritten when !locked)
    rotationDelta.y                  ->  pidLockedRoll      (always from lockedRotation)

Roll is Y -- the reference transform's +Y is the nose, so rolling is a rotation
about it -- and Y is exactly the component the geometric branch leaves alone.

The case that matters is a vehicle holding station: the hold law tilts the
thrust axis to correct position, which is a genuine pitch/yaw demand, while
clocking asks for roll about the nose. The question is whether the pitch and
yaw the controller acts on depend on the roll error. If they do, a roll demand
lands on the gimbal and moves the vehicle off the point.
"""
import math

def qmul(a, b):
    w1,x1,y1,z1 = a; w2,x2,y2,z2 = b
    return (w1*w2-x1*x2-y1*y2-z1*z2, w1*x2+x1*w2+y1*z2-z1*y2,
            w1*y2-x1*z2+y1*w2+z1*x2, w1*z2+x1*y2-y1*x2+z1*w2)
def qconj(q): return (q[0], -q[1], -q[2], -q[3])
def qaxis(deg, ax):
    t = math.radians(deg)/2.0; s = math.sin(t)
    n = math.sqrt(sum(c*c for c in ax)) or 1.0
    return (math.cos(t), ax[0]/n*s, ax[1]/n*s, ax[2]/n*s)
def qrot(q, v):
    p = (0.0,)+tuple(v)
    r = qmul(qmul(q, p), qconj(q))
    return r[1:]

def euler_zxy(q):
    """Unity eulerAngles: returns (x,y,z) with q == Ry(y)*Rx(x)*Rz(z), degrees in [0,360)."""
    w,x,y,z = q
    sx = 2.0*(w*x - y*z)
    sx = max(-1.0, min(1.0, sx))
    ex = math.asin(sx)
    if abs(sx) > 0.9999:                      # gimbal lock
        ey = math.atan2(2.0*(x*z + w*y), 1.0 - 2.0*(x*x + y*y)); ez = 0.0
    else:
        ey = math.atan2(2.0*(w*y + x*z), 1.0 - 2.0*(x*x + y*y))
        ez = math.atan2(2.0*(w*z + x*y), 1.0 - 2.0*(x*x + z*z))
    return tuple(math.degrees(a) % 360.0 for a in (ex, ey, ez))

def trim(a): return a - 360.0 if a > 180.0 else a

def pitch_yaw_geometric(cur, target_up):
    """PitchYawAngle: the error between where the nose points and where it should,
    resolved on the vehicle's own pitch and yaw axes. Well conditioned by construction."""
    nose = qrot(cur, (0.0, 1.0, 0.0))                  # KSP: +Y is the thrust axis
    right = qrot(cur, (1.0, 0.0, 0.0))
    fwd  = qrot(cur, (0.0, 0.0, 1.0))
    d = [t - n for t, n in zip(target_up, nose)]
    return (math.degrees(sum(a*b for a,b in zip(d, fwd))),
            math.degrees(sum(a*b for a,b in zip(d, right))))

print("Thrust axis genuinely off by `tilt`, plus a roll demand about the nose.")
print("Pitch/yaw the controller acts on -- should depend on tilt alone:\n")
print(f"{'tilt':>6}{'roll cmd':>10}{'lockedMode pitch/yaw':>24}{'geometric pitch/yaw':>23}")
print("-" * 63)

worst_locked_spread = worst_geo_spread = 0.0
for tilt in (2.0, 5.0, 10.0, 20.0):
    locked_vals, geo_vals = [], []
    for roll in (0.0, 5.0, 15.0, 45.0, 90.0):
        cur = (1.0, 0.0, 0.0, 0.0)                       # nose along +Y
        aligned = qmul(qaxis(tilt, (1.0, 0.0, 0.0)),     # thrust axis tilted by `tilt`
                       qaxis(roll, (0.0, 1.0, 0.0)))     # rolled about the nose by `roll`

        delta = qconj(qmul(qconj(cur), aligned))
        ex, ey, ez = (trim(a) for a in euler_zxy(delta))
        locked_py = math.hypot(ex, ez)                   # X and Z are pitch and yaw

        target_up = qrot(aligned, (0.0, 1.0, 0.0))
        gp, gy = pitch_yaw_geometric(cur, target_up)
        geo_py = math.hypot(gp, gy)

        locked_vals.append(locked_py); geo_vals.append(geo_py)
        if roll in (0.0, 90.0):
            print(f"{tilt:>6.0f}{roll:>10.0f}{locked_py:>24.2f}{geo_py:>23.2f}")

    worst_locked_spread = max(worst_locked_spread, max(locked_vals) - min(locked_vals))
    worst_geo_spread = max(worst_geo_spread, max(geo_vals) - min(geo_vals))

print()
print("How much the pitch/yaw demand MOVES as roll goes 0 -> 90 deg (0 is correct):")
print(f"  lockedMode: {worst_locked_spread:.2f} deg of pitch/yaw invented by the roll demand")
print(f"  geometric : {worst_geo_spread:.2e} deg")
print()
print("PASS: roll leaks into pitch/yaw only in lockedMode"
      if worst_geo_spread < 1e-9 < worst_locked_spread else "FAIL: claim not reproduced")
