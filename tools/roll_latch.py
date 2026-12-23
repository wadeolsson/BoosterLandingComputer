"""Does the alignment choice chatter?

The prong line is a line, so it and its reverse mean the same thing, and the
computer has to pick one each tick. The old rule picked by the sign of the dot
product, which decides at exactly 90 degrees of error -- the error a booster
turning into alignment has to pass through. This measures how often the choice
reverses as the vehicle sweeps the boundary with ordinary attitude noise, which
is what the vehicle feels as a commanded 180-degree flip.
"""
import math, random

HYST = -0.2588  # cos(105 deg), as in ModuleFlightComputer

def old_rule(errors):
    flips, prev = 0, None
    for e in errors:
        flipped = math.cos(math.radians(e)) < 0.0
        if prev is not None and flipped != prev: flips += 1
        prev = flipped
    return flips

def new_rule(errors):
    flips, flipped, decided = 0, False, False
    for e in errors:
        dot = math.cos(math.radians(e))
        if not decided:
            flipped, decided = dot < 0.0, True
        elif (-dot if flipped else dot) < HYST:
            flipped = not flipped; flips += 1
    return flips

def sweep(center, noise_deg, n=600, seed=0):
    """Vehicle parked near `center` degrees of error, jittering by noise."""
    r = random.Random(seed)
    return [center + r.gauss(0, noise_deg) for _ in range(n)]

print(f"{'scenario':<34}{'old flips':>11}{'new flips':>11}")
print("-" * 56)
worst_new = 0
for center, noise, label in [
    (90.0, 0.5,  "parked at the 90 deg boundary"),
    (90.0, 2.0,  "boundary, noisy attitude"),
    (88.0, 3.0,  "just inside, noisy"),
    (92.0, 3.0,  "just outside, noisy"),
    (45.0, 2.0,  "mid-range (should be quiet)"),
    (175.0, 2.0, "near-reversed prongs"),
]:
    errs = sweep(center, noise, seed=abs(hash(label)) % 1000)
    o, nw = old_rule(errs), new_rule(errs)
    worst_new = max(worst_new, nw)
    print(f"{label:<34}{o:>11}{nw:>11}")

# A booster actually turning in: error decays from 120 deg toward 0.
r = random.Random(7)
turning = [120.0 * math.exp(-i / 90.0) + r.gauss(0, 1.5) for i in range(600)]
o, nw = old_rule(turning), new_rule(turning)
print(f"{'turning in from 120 deg':<34}{o:>11}{nw:>11}")
worst_new = max(worst_new, nw)

print()
print(f"worst-case reversals under the new rule: {worst_new}")
print("PASS: no chatter" if worst_new <= 1 else f"FAIL: still reversing {worst_new}x")
