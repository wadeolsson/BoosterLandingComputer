"""Verifies the roll-alignment construction in TryBuildRollAlignedRotation.

Replicates the exact sequence of operations in a self-consistent right-handed
system. Handedness cancels out of the result because the construction only ever
pairs SignedAngle with AngleAxis, which Unity defines against each other, so a
pass here means the algebra and the code's ordering are right -- not that Unity's
conventions were guessed correctly (they are not guessed; they are relied on only
through that documented pairing).
"""
import math, random

def sub(a,b): return tuple(x-y for x,y in zip(a,b))
def mul(a,s): return tuple(x*s for x in a)
def dot(a,b): return sum(x*y for x,y in zip(a,b))
def cross(a,b): return (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])
def norm(a): return math.sqrt(dot(a,a))
def unit(a):
    n = norm(a)
    return tuple(x/n for x in a)
def project_on_plane(v, n):
    n = unit(n)
    return sub(v, mul(n, dot(v,n)))

def angle_axis(deg, axis):
    """Rodrigues rotation as a 3x3 matrix, right-handed."""
    a = unit(axis); t = math.radians(deg); c, s = math.cos(t), math.sin(t)
    x,y,z = a
    return [
        [c+x*x*(1-c),   x*y*(1-c)-z*s, x*z*(1-c)+y*s],
        [y*x*(1-c)+z*s, c+y*y*(1-c),   y*z*(1-c)-x*s],
        [z*x*(1-c)-y*s, z*y*(1-c)+x*s, c+z*z*(1-c)],
    ]

def matvec(M, v): return tuple(sum(M[i][j]*v[j] for j in range(3)) for i in range(3))
def matmul(A,B): return [[sum(A[i][k]*B[k][j] for k in range(3)) for j in range(3)] for i in range(3)]
def transpose(M): return [[M[j][i] for j in range(3)] for i in range(3)]

def signed_angle(a, b, axis):
    """Defined so angle_axis(signed_angle(a,b,axis), axis) maps a onto b."""
    a, b, axis = unit(a), unit(b), unit(axis)
    return math.degrees(math.atan2(dot(cross(a,b), axis), dot(a,b)))

def look_rotation(forward, up):
    """Basis whose local +Z maps to forward and local +Y to up."""
    z = unit(forward)
    x = unit(cross(up, z))
    y = cross(z, x)
    return [[x[0],y[0],z[0]],[x[1],y[1],z[1]],[x[2],y[2],z[2]]]

LOCAL_UP, LOCAL_FWD = (0.0,1.0,0.0), (0.0,0.0,1.0)

def run_case(seed):
    rnd = random.Random(seed)
    # An arbitrary current vehicle attitude.
    Q0 = matmul(angle_axis(rnd.uniform(0,360), unit((rnd.uniform(-1,1),rnd.uniform(-1,1),rnd.uniform(-1,1)))),
                angle_axis(rnd.uniform(0,360), (0,1,0)))
    # Prongs bolted to the hull: a fixed direction in the vehicle's own frame.
    line_local_true = unit((rnd.uniform(-1,1), rnd.uniform(-0.2,0.2), rnd.uniform(-1,1)))
    desired_up = unit((rnd.uniform(-0.3,0.3), 1.0, rnd.uniform(-0.3,0.3)))
    target_line = unit((rnd.uniform(-1,1), rnd.uniform(-0.3,0.3), rnd.uniform(-1,1)))

    own_line_world = matvec(Q0, line_local_true)

    # --- the code under test, step for step ---
    target_flat = unit(project_on_plane(target_line, desired_up))
    own_flat    = unit(project_on_plane(own_line_world, desired_up))
    if dot(own_flat, target_flat) < 0: target_flat = mul(target_flat, -1.0)
    roll_error = math.degrees(math.acos(max(-1,min(1,dot(own_flat,target_flat)))))

    line_local = matvec(transpose(Q0), own_flat)          # InverseTransformDirection
    line_local_flat = unit(project_on_plane(line_local, LOCAL_UP))
    alpha = signed_angle(LOCAL_FWD, line_local_flat, LOCAL_UP)
    target_forward = matvec(angle_axis(-alpha, desired_up), target_flat)
    Q = look_rotation(target_forward, desired_up)
    # --- end ---

    # Did it do what it claims?
    up_err = math.degrees(math.acos(max(-1,min(1, dot(unit(matvec(Q, LOCAL_UP)), desired_up)))))
    mapped = unit(project_on_plane(matvec(Q, line_local_flat), desired_up))
    line_err = math.degrees(math.acos(max(-1,min(1, dot(mapped, target_flat)))))
    return up_err, line_err, roll_error

# Wrapped so the vector helpers above can be imported (roll_slew.py reuses them)
# without the sweep running as an import side effect.
def main():
    worst_up = worst_line = 0.0
    rolls = []
    for seed in range(2000):
        u, l, r = run_case(seed)
        worst_up = max(worst_up, u); worst_line = max(worst_line, l); rolls.append(r)

    print("2000 random attitudes / prong placements / target bearings")
    print("  worst thrust-axis error : %.9f deg   (want ~0: Q*localUp == desiredUp)" % worst_up)
    print("  worst prong-line error  : %.9f deg   (want ~0: Q maps prongs onto target line)" % worst_line)
    print("  roll commanded: max %.1f deg, mean %.1f deg" % (max(rolls), sum(rolls)/len(rolls)))
    print()
    print("  nearer-of-two rule holds:" , "PASS" if max(rolls) <= 90.0 + 1e-9 else "FAIL -- exceeded 90 deg")
    # 1e-3 deg is the threshold that means anything here: it is four orders of magnitude
    # below the tightest alignment any catch geometry could care about, and comfortably
    # above the float noise of a dozen chained trig operations.
    TOL = 1e-3
    print("  construction correct:    ", "PASS" if worst_up < TOL and worst_line < TOL else "FAIL")


if __name__ == "__main__":
    main()
