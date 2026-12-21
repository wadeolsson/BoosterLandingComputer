# Booster Landing Computer

A booster return-and-landing autopilot for Kerbal Space Program 1.12.5. Add the
flight computer part to a booster, pick a target, press **Start Computer**, and
it flies the vehicle back and lands it without being the active vessel.

## Layout

```
GameData/BoosterLandingComputer/   installed mod (symlinked into the game)
  Parts/FlightComputer/            part model, textures, config
  Plugins/                         built assembly
  FlightLogs/                      one CSV per run of the computer
Source/BoosterLandingComputer/     C# source
tools/flightreview.py              scores recorded flights
```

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

## State

Developed over four days in June 2026, which took it from kilometre-scale
misses to repeated sub-2-metre landings; the logs of that campaign are in the
repository and are the project's real test record. Picked back up in December
2026.

Known gaps: no automatic abort or divert when the burn cannot be funded (it
warns, the pilot decides); landing on a moving droneship is targeted but the
target's motion is not led; nothing has been flown anywhere but Kerbin,
though nothing in the guidance assumes it.
