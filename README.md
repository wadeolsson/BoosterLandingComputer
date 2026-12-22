# Booster Landing Computer

A booster return-and-landing autopilot for Kerbal Space Program 1.12.5. Add the
flight computer part to a booster, pick a target, press **Start Computer**, and
it flies the vehicle back and lands it without being the active vessel.

## Layout

```
GameData/BoosterLandingComputer/   installed mod (symlinked into the game)
  Parts/FlightComputer/            part model, textures, config
  Parts/Markers/                   the five landing-marker parts
  Parts/CatchTrigger/              the conditional trigger
  Parts/CatchGrapple/              the retuned grabbing unit
  Plugins/                         built assembly
  FlightLogs/                      one CSV per run of the computer
Source/BoosterLandingComputer/     C# source
tools/flightreview.py              scores recorded flights
tools/approach_sim.py              checks the approach control law outside KSP
tools/approach_tune.py             sweeps its constants
tools/package.sh                   builds the zip for the other players
```

Everything but the flight computer's own mesh is referenced from the stock
game rather than copied, so the zip stays small and ships none of Squad's
assets.

`GameData/BoosterLandingComputer` is symlinked into
`steamapps/common/Kerbal Space Program LandingMod/GameData/`, a dedicated,
otherwise-stock install. The repository is the live mod; there is no separate
deploy step.

## Building

```sh
msbuild Source/BoosterLandingComputer/BoosterLandingComputer.csproj
```

Mono's msbuild, against the KSP assemblies in the LandingMod install. A
post-build target copies the DLL into `GameData/.../Plugins/`, so a successful
build is already installed.

**KSP loads plugin assemblies once, at startup.** Restart the game to pick up a
new build; rebuilding while it runs changes nothing in the running session.

If `obj/` is ever deleted, run `msbuild -t:restore` on the project before
building again.

## Flying it

Right-click the part in flight:

| Control | Effect |
|---|---|
| Start / Stop Computer | hand control to the autopilot, or take it back |
| BLC Target: KSC Pad | the launch pad (the default) |
| BLC Target: Nav Waypoint | the active map navigation waypoint |
| BLC Target: Selected Vessel | whatever vessel is targeted — a droneship |
| BLC Target: Here | record the spot the vehicle is standing on |

Readouts show the current phase, the target and live range to it, and the
propellant margin as *seconds left / seconds needed*.

Retargeting is refused, out loud, if the destination is on another body or
nothing is selected; the previous target stays.

## How it flies

A phase machine, each phase owning throttle and attitude:

| Phase | Job |
|---|---|
| Boostback | turn, then burn, closing on the predicted impact point |
| Coast | ballistic, retrograde, watching |
| EntryBurn | shed speed before the thick air, triggered on dynamic pressure |
| LandingBurn | suicide burn recomputed every tick, ZEM/ZEV lateral steering |
| Touchdown | settle |

Two things are measured rather than assumed: drag (calibrated as an effective
area from unpowered flight, re-evaluated against live dynamic pressure) and
propellant (burn seconds remaining against burn seconds the stop requires).

## Reviewing flights

Every run writes a CSV to `GameData/BoosterLandingComputer/FlightLogs`.

```sh
tools/flightreview.py                    # score every flight
tools/flightreview.py --since 20260624   # one session
tools/flightreview.py --detail 155709    # phase-by-phase trace of one flight
```

It grades each flight and flags failure signatures — propellant starvation, a
descent still steepening near the ground, saturated throttle, an underfunded
burn. It scores flights that were flown; it does not re-fly them, and makes no
attempt to model KSP's aerodynamics.

## Catching boosters

The catch system is built from placeable reference points rather than from
code that knows what a tower is. A tower is whatever you built that has points
on it.

| Part | Means |
| --- | --- |
| **Catch Point Marker** | Where the flight ends. |
| **Hold Point Marker** | Come here, stop, and wait -- for a set time or until released. |
| **Approach Gate Marker** | Pass through here on the way in. |
| **Keepout Volume Marker** | Stay out of this sphere. *(Placeable and reported; the guidance does not yet route around it.)* |
| **Divert Point Marker** | Where to go if the approach is waved off. *(Placeable; not yet flown to.)* |
| **Approach Trigger** | Fires an action group when a condition about an inbound vehicle goes true. |
| **Booster Catch Grapple** | Holds the booster once the arms are around it. |

Markers are invisible and non-colliding in flight unless you switch visibility
on, which is worth doing while you are working out why a catch missed. Two
properties come free from their being ordinary parts, and both matter more
than anything that could have been coded instead: the editor offset gizmo
positions them anywhere, and **a marker attached to a robotic servo moves with
the arm**. A catch point on the arms is a catch point that tracks the arms.

### Building a tower

1. Put a **Catch Point** where the booster should end up, and an **Approach
   Gate** out on the open side -- that is what stops it arriving over the top
   of your tower. Gates are flown in ascending point-number order, then the
   destination. Give gates and holds a **Height Above Part** so they sit in
   open air instead of needing a mast.
2. Put **Catch Grapples** on the arm faces and bind their *Toggle Arming*
   action to an action group.
3. Author the arm motion in a **KAL-1000**, bound to another action group.
4. Fit **Approach Triggers**, one per rule, and point each at the group it
   should pull. *Time to contact* is usually the one you want.
5. For a handshake rather than a schedule, set the hold point to **Wait For
   Release** and set the trigger that finishes the arm travel to **Also Clears
   Hold**. The booster then waits as long as it takes and descends when the
   tower says so, instead of both sides guessing.

### On the booster

Target the tower, then press **BLC Target: Next Marker** to cycle its points.
Markers on *unloaded* vessels are selectable too -- a droneship deck hundreds
of kilometres away is the normal case -- but an unloaded vessel is not being
simulated, so its points come from the position it saved when it unloaded.
The target readout says `tracking` or `last known` so the difference is
visible rather than assumed.

### What to expect, honestly

None of this has flown. It compiles, the new control law was simulated across
seven cases (`tools/approach_sim.py`), and the capture path was verified on
synthetic logs. That is the whole of the evidence.

Two things the simulation does say. A gated approach is **expensive**: a
handoff 2800 m above the first waypoint at -200 m/s costs around 36 seconds of
full-throttle-equivalent burn, so budget for it or place the first gate low.
And there is a floor near **TWR 1.8** for that handoff, below which no control
law stops the vehicle in time; the computer warns when it sees this rather
than discovering it at the bottom.

The grapple's stock capture envelope -- 10 cm, 1 m/s, 43 degrees -- is why
holds exist. Nothing flies through a 10 cm window; the arms have to come to a
booster that is already holding still. The retuned part widens that to 0.6 m,
2.5 m/s and about 66 degrees, which is a guess to be corrected by catching
things.

## State

Developed over four days in June 2026, which took it from kilometre-scale
misses to repeated sub-2-metre landings; the logs of that campaign are in the
repository and are the project's real test record. Picked back up in December
2026.

Known gaps: no automatic abort or divert when the burn cannot be funded (it
warns, the pilot decides); landing on a moving droneship is targeted but the
target's motion is not led; nothing has been flown anywhere but Kerbin,
though nothing in the guidance assumes it.

In the catch system specifically: keepout volumes and divert points are
placeable and reported but not yet acted on, so nothing routes around a hazard
or flies a wave-off; gates belong to a vessel rather than to a particular
destination, so a tower with two catch points shares one corridor between
them; and the approach's descent profile brakes correctly but was tuned
against a simulation, not a flight.
