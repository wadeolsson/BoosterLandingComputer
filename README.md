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
| **Interface Point Marker** | Mating geometry. Fitted to *both* halves in matching numbers; sets orientation only. |
| **Approach Trigger** | Fires an action group when a condition about an inbound vehicle goes true. |
| **Booster Catch Grapple** | Holds the booster once the arms are around it. Reaches furthest; sticks out. |
| **Catch Pads / Strips** | The same job, flat. Five sizes that sit flush on an arm face or a deck. |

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
2. Put **Catch Pads** on the arm faces -- flat, flush, and always live, so there
   is nothing to arm and nothing to time. Use the **Catch Grapple** instead where
   you need its extra reach and do not mind the arm sticking out; that one does
   need its *Toggle Arming* action bound to an action group.
3. Author the arm motion in a **KAL-1000**, bound to another action group.
4. Fit **Approach Triggers**, one per rule, and point each at the group it
   should pull. For closing arms, leave the condition on **Vehicle is holding at
   point** -- the default, and the only one with nothing to tune. The booster
   brakes to the catch point, parks there, and the arms close on something that
   has stopped moving. Every other condition asks the arms to predict where the
   booster will be once they finish swinging, and that prediction has to be made
   against a descent whose last seconds vary with mass, throttle and how late the
   braking law catches up. Guess short and the booster flies into closed arms;
   guess long and it sinks past open ones. Use the timed conditions for work that
   should start *before* arrival -- swinging arms out to meet the booster, lights,
   water deluge -- and leave the catch itself to *Holding*.
5. For a handshake rather than a schedule, set the hold point to **Wait For
   Release** and set the trigger that finishes the arm travel to **Also Clears
   Hold**. The booster then waits as long as it takes and descends when the
   tower says so, instead of both sides guessing.

### Both arms, or neither

Capture welds. `ModuleGrappleNode.Grapple` calls `Part.Couple`, which merges
the two craft into one part tree and fixes the booster's pose at that instant.
So on a two-armed tower the first pad to fire decides the angle, and the pad
on the other arm -- a few centimetres or one physics tick behind -- is left
holding nothing. The booster ends up hanging off one arm, and no force will
settle it: it has stopped being a free body, so there is no contact left to
even out.

Set **Capture Group** to the same letter on both arms' pads. Grouped pads hold
their capture open until every pad in the group is seated, then arm together in
one physics frame. The part menu reads `A: 1/2 seated` while it waits.

Leave it on **Capture alone** for a single pad or a droneship deck, where there
is nothing to wait for.

### If the trigger never fires

A tower only recognises a vehicle that is tracking one of **its own markers**.
Use **BLC Target: Next Marker** with the tower selected. *Selected Vessel*,
*KSC Pad*, *Nav Waypoint* and *Here* all set a fixed coordinate, and a fixed
coordinate belongs to nobody -- the booster flies it perfectly and the tower
never sees anything coming.

The trigger readout says which case it is:

| Readout | Meaning |
|---|---|
| `No traffic` | nothing with a running computer is out there |
| `Not targeting this vessel` | a vehicle is inbound, but to a coordinate or another tower's marker |
| `Traffic, but not to point N` | a vehicle is inbound to this tower, but to a different point than this rule watches |
| `Not yet holding -- armed` | linked up, waiting for the booster to park |
| `Holding -- firing` | fired |

Also check **Fires Group** against the group the KAL-1000 motion is actually
bound to. A trigger pulling an unused action group looks identical to one that
works.

### More than one booster at a time

A tower can expect several vehicles at once. They are told apart by the point
each one is flying to, which is what the trigger's **Watches** setting selects:

- `Any inbound vehicle` -- the default, and what a single-point tower wants.
- `Vehicle bound for point N` -- only the vehicle whose *destination* is this
  tower's catch/hold point N.

So a pad serving two side boosters gets `Catch 1` and `Catch 2` markers, one arm
pair bound to each, and a trigger per pair watching its own number. The match is
on the vehicle's final destination, not the leg it is currently flying, so a
booster three gates out already counts as inbound and the arms get their warning
early.

With more than one vehicle on the way, the trigger readout names the one it has
latched onto -- worth checking before trusting two boosters to one tower.

### Catching on something that moves

The computer re-resolves its target marker every tick, so a droneship making way
is a legal target: it flies at the deck, not at the water. It also matches the
point's velocity rather than just closing on its position, which is the
difference between landing on a barge and trailing behind one.

That matters more than it sounds. Without it the vehicle settles wherever the
position term alone can hold it, which is the barge's speed divided by the
lateral gain -- about **8 m of standing error for every m/s the deck is making**,
so 42 m behind a 5 m/s barge, against a capture radius of 2.5 m. See
`tools/droneship_lead_sim.py`.

Two things to know:

- **The owning vessel must be loaded.** Unloaded, the catalog can only report the
  snapshot the markers saved when the vessel went off rails, which does not move
  however fast the barge is going. The target readout says `tracking` when the
  marker is live and `last known` when it is not, and adds `moving N m/s` when
  the estimator can see the deck move. `PhysicsRangeManager` keeps vessels
  unpacked to 50 km, so this is usually fine -- but a barge a hundred kilometres
  downrange is a saved position, not a moving one.
- **Holding is judged relative to the deck.** A booster parked three metres above
  a barge doing 8 m/s is holding perfectly as far as the arms are concerned, and
  the `Holding` trigger reads it that way.

The same machinery covers a marker riding a robotic arm, because an arm that
moves moves the point: the vehicle follows the arm.

### Interface point spacing

Put the pair as far apart as the vehicle allows. Two points define the line the
computer clocks to, and the angle of that line is only as steady as the points
are far apart: a centimetre of wobble in one point swings the line about half a
degree at three metres' spacing and nearly three degrees at half a metre. The
command is rate-limited and absorbs most of that, but the measurement is still
the measurement, and wide prongs cost nothing.

### Getting the prongs over the arms

A catch point says *where*. It cannot say which way round the vehicle should be,
so on its own a booster arrives at an arbitrary clock angle. **Interface points**
say which way.

Fit them in matching numbers to both halves -- one on each prong of the booster,
one on each arm of the tower, all numbered the same as the catch point they serve.
Two points state a bearing, which is the one thing a single point can never do.
One per prong is enough: the landing guidance already controls the thrust axis, so
roll is the only unknown left, and a pair pins it. Three or more buys nothing.

They set **orientation only**. Position stays pinned to the catch point, which is
bolted to structure that does not move, so closing arms can turn a booster but
never drag it around during the last seconds of an approach. That separation is
the whole reason the two kinds of point exist.

Alignment engages at the hold point, where the vehicle is stationary and has time,
or failing that at the start of the landing burn. Because the two points of a pair
are interchangeable, there are two correct answers and the computer takes the
nearer one -- worst-case roll is 90 degrees, never 180.

When you arm a target, the computer checks the geometry and says so:

```
BLC: interface geometry matches (3.20 m).
BLC: this vehicle's interface points are 3.20 m apart;
     Tower Interface 1 is 4.10 m. These cannot mate.
BLC: Catch 1 sits 4.2 m from the centre of Interface 1.
     The vehicle will be placed outside the arms.
```

That check cannot run in the editor, where it would be most useful -- the two
craft are never in the editor together, so neither can measure itself against the
other. Arming is the first moment both halves exist, and it is still well before
the approach begins.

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

Pads capture at any angle. The capture direction is a node transform's +Z, and
on a flat pad the only transform available is the model root, whose +Z lies
along the face rather than out of it -- so the angular gate is switched off
rather than left to mean something it does not. That suits a catch anyway:
arms close from the side, and capture welds the craft at the pose they are
already in, so an unconstrained angle costs nothing.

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

Roll alignment drives stock SAS in locked mode, writing a full attitude
quaternion each tick. The construction is verified in `tools/roll_math.py` over
2000 random attitudes, prong placements and target bearings; what is not verified
is how KSP's SAS gains behave when asked to hold three axes on a tall booster,
which only flying will tell.
