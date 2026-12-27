# Build spec: Sites and Signals

Revision 3. Revised against the source after milestone 0, against the
decisions taken on the propellant model, auto-arm and catch validation, and
again after the physics-range and packing work.

Changes from revision 1 are marked **[r2]**, and from revision 2 **[r3]**,
where they alter what gets built.

## 1. Goal

Two additions to the existing mod:

**Sites** -- a named group of Catch, Hold, Gate and Divert markers. A booster
asks a site for a catch slot, and the site gives it one.

**Signals** -- named flags that any marker, trigger or booster can set, clear
or wait on.

Done means this works: one launch, two boosters, two catch points, no input
after liftoff, each tower reacting only to its own booster.

### Out of scope

Don't build these, even if they look close:

- Lead compensation for moving targets (already built, see `TrackedTargetVelocity`)
- Changes to the guidance math or tuning
- Booster-to-booster collision avoidance
- Keepout enforcement
- Signals sent to unloaded vessels
- New part models (reuse the existing marker parts)
- **[r2]** A delta-v planner. The divert decision is a range check and a
  warning, never a reachability claim. See 4.6.

## 2. What milestone 0 established

Answers to revision 1's questions, from the source and from `Assembly-CSharp`
IL. Where this section contradicts revision 1's assumptions, this section wins.

### Two vessels can guide at once, including off-focus

`FlightInputHandler::FixedUpdate()` loops `FlightGlobals.VesselsLoaded` and
calls `Vessel::FeedInputFeed()` on every loaded vessel. `FeedInputFeed` invokes
`OnAutopilotUpdate` and then `OnFlyByWire` unconditionally, ahead of its
`loaded` / `packed` / `isControllable` checks. SAS rides on
`OnAutopilotUpdate` (attached by `VesselSAS::ConnectFlyByWire`), and
`Vessel::Update()` drives `autopilot.Update()` whenever unpacked. Neither is
gated on being the active vessel.

For non-focused vessels KSP zeroes pitch/yaw/roll to trim *before* calling
`FeedInputFeed`, so SAS writes land after the zeroing and survive. Throttle is
not touched.

Two caveats:

- `propagateControlUpdate` **is** gated on `isControllable`. A booster with no
  powered command part gets `OnFlyByWire` called and its throttle never reaches
  the engines. Silent failure.
- This path has never been exercised for a booster. The unattended tower runs
  in `ModuleCatchTrigger.FixedUpdate`, which proves nothing about
  `OnFlyByWire`. **[r2]** Milestone 0 therefore stays open until one booster
  has completed a full catch off-focus in game. See section 12.

### Static state

| State | Status |
|---|---|
| `CatchNet.Vehicles` | list, already multi-vessel; cleared only by `OnDestroy` |
| `LandingPointCatalog.Loaded` | same |
| `LandingPointCatalog.GroupScratch` | shared scratch, safe only because calls never nest |
| `ModuleCaptureNode.Grouped` | filters `other.vessel != vessel`, so two towers using one group name do not interfere |

Nothing assumes a single booster. **[r2]** `CatchNet.Vehicles` and
`LandingPointCatalog.Loaded` are reset on scene change, before new parts
register.

**[r2]** Two catch points on *one* vessel sharing a capture group do pool into
a single group that waits for every node in it. The mod warns when it sees
this.

### Targeting today

Entirely manual, from the part menu: five `KSPEvent` buttons, with
`BLC Target: Next Marker` cycling destinations on whatever `vessel.targetObject`
points at. There are no `KSPAction`s anywhere in the module -- not for
targeting, not for `Start Computer`. **[r2]** "No input after liftoff" therefore
needs the auto-arm path in section 9, which revision 1 did not specify.

### What counts as caught

Two endings, and only one sets `captured`:

1. `OnPartCouple` -- any coupling involving this vessel -> `captured = true`,
   `StopComputer(true)`.
2. Capture phase, `captureHoldSettled && vessel.LandedOrSplashed` for one
   second -> `StopComputer(true)`, `captured` stays false. This is the
   resting-on-the-arms ending and it is a real catch.

**[r2]** Both count, both are validated. See section 8.

After `Part.Couple` the booster is welded into the tower's vessel and its
computer goes inactive, so `CatchNet` stops listing it. Slot release must not
go through `CatchNet`.

### Wait for release

`holdStartedAt` is stamped on arrival inside `HoldCaptureRadius`. When
`WaitForRelease` is set, `AdvanceRouteIfArrived` returns every tick until
`holdReleased` is true -- with no timeout, deliberately. Cleared by
`ReleaseHold()`, from the PAW button or from any trigger with
**Also Clears Hold**.

**[r2]** The new `waitSignal` / `waitTimeout` path is separate code. Existing
wait-for-release holds keep behaving exactly as they do now.

### Propellant

`EstimateRemainingBurnSeconds()` is real and resource-based: full-throttle
seconds of burn left.

`EstimateRequiredBurnSeconds()` is `vessel.srfSpeed / (a - g)`. **There is no
target in it** -- no distance, no leg, no hover. It answers only "can I stop
from my current speed", and it reads about zero in a hover. **[r2]** It is not
used for any reserve. See section 7.

### flightID stability

`Part.flightID` survives `Part.Couple` (which calls `CreateAttachJoint` and
does not touch it) and survives decoupling. The only in-flight reassignment is
`Part::OnAttachFlight`, via `ShipConstruction.GetUniqueFlightID`, whose only
callers are `AttachInput`, `OnPartDropped` and `RestoreLastAttachedPart` -- EVA
construction. Using part flightID as the holder identity is correct.

### Phases

Eight, in full: `Idle`, `Boostback`, `Coast`, `EntryBurn`, `Approach`,
`LandingBurn`, `Capture`, `Touchdown`.

### Loading, packing and deletion **[r3]**

Both decisions measure `Vector3.Distance` from the **active vessel** to the
other vessel, and both read the **other vessel's own** ranges, selected by
**its own situation**.

- `OrbitPhysicsManager::LateUpdate` compares against `pack` and `unpack`.
- `Vessel::Update` compares against `unload` and `load`.
- `Vessel::CheckKill` **destroys** a vessel outright when
  `mainBody.GetPressure(altitude) > 1.0` kPa and the distance to the active
  vessel is at or beyond `pack`. On Kerbin that is roughly the lower 25 km.

Situations are assigned by `Vessel::updateSituation`. Two consequences the
mod had to be fixed for, and both now are:

- Anything above `CelestialBody.atmosphereDepth` -- 70 km on Kerbin -- is
  `SUB_ORBITAL`, not `FLYING`. Stock subOrbital unloads at 15 km.
- `Vessel::Initialize` starts a launched vessel at `PRELAUNCH`, and
  `updateSituation` only promotes it to `LANDED` once `srfSpeed` exceeds
  2.5 m/s. A tower that never moves can hold `PRELAUNCH` for its whole life,
  whose stock pack range is 350 m.

`PhysicsRangeManager` now extends `flying`, `landed`, `splashed`,
`subOrbital` and `prelaunch` to unpack 50 km / pack 60 km / load 75 km /
unload 100 km. `orbit` and `escaping` stay stock.

`OnFlyByWire` fires for packed vessels -- `FeedInputFeed` invokes it before
testing `packed` or `isControllable` -- so `ModuleFlightComputer` carries its
own packed guard: no controls written, no phases or durations advanced, rows
still logged with `packed=1`, and on unpack duration timers are pushed
forward by the frozen interval while every rate estimate spanning it is
discarded.

## 3. Rules that apply everywhere

- Existing craft must behave the same. A blank site name means "use this
  vessel's own markers", as now.
- Assignments are sticky. A booster keeps its slot until it is caught,
  diverted or lost. Never re-pick every tick.
- Marker positions are still resolved every tick. Only the *choice* of marker
  is sticky.
- Never retarget after landing burn ignition. Log the problem and continue.
- Every wait has a timeout. Nothing hovers until it runs dry without a defined
  outcome.
- Every refusal has a readable reason, such as
  `No free slot at KSC-A: Left occupied, Right reserved`.
- Keep the logic testable. The slot allocator, signal store, trigger evaluator
  and propellant budget are plain C# with no Unity or KSP types. PartModules
  are thin adapters around them.
- **[r2]** All burn figures are full-throttle seconds, everywhere, including
  reserves and hover budgets.
- **[r2]** Use universal time for every timer. Never real time, never a tick
  counter that stops when the vessel unloads.

## 4. Sites

### 4.1 Marker fields

Added as persistent `KSPField`s. Note that `role` is already a non-persistent
`[KSPField]` read from the part config, so each role is a separate part; these
are additions, not a replacement for that.

| Field | On | Default | Meaning |
|---|---|---|---|
| `siteId` | all markers | blank | Site name. Blank means a private site for this vessel |
| `slotName` | Catch | blank | Name such as `Left`. Generate a stable one if blank |
| `slotPriority` | Catch | 0 | Lower is assigned first |
| `slotOpen` | Catch | true | Closed slots are never assigned |
| `routeId` | Catch, Gate | blank | Links a Catch to its gates |

Trim names and compare them case-insensitively.

### 4.2 How a site is built

A site is not a saved object. It is derived from the loaded markers that share
a `siteId`.

**[r2]** Derive it on demand with a one-frame cache rather than rebuilding on
vessel events. `LandingPointCatalog` already live-registers every marker, so an
event-driven rebuild is more machinery with more ways to go stale.

Several vessels can belong to one site, such as a tower plus an offshore divert
barge. Two towers sharing a name pool their catch points.

Picking gates for a Catch: find gates whose `routeId` matches.

1. If any are on the Catch's own vessel, use only those.
2. Otherwise, use matching gates from anywhere in the site.

Without rule 1, launching the same tower twice would mix both towers' gates
into one route. Keep the existing gate ordering within a route.

### 4.3 Slots

Each Catch marker is one slot.

`Free -> Reserved -> Occupied -> Free`

| Change | When |
|---|---|
| Free to Reserved | A booster is assigned |
| Reserved to Occupied | The validated catch test passes for the holder (section 8) |
| Reserved to Free | Holder diverts, is destroyed, or stays unloaded for 10 s |
| Occupied to Free | Holder is over 25 m from the marker for 2 s, is destroyed, or a release action fires |

`slotOpen` is separate from this state. Closing a slot blocks new assignments
but does not cancel a current one.

Measure the 25 m to the marker's current position, so that arms lowering a
booster keep the slot occupied. Make the distance configurable.

**[r2]** The 10 s unload rule is evaluated against universal time on reload,
not by a running timer: if the player flies away from booster and tower both,
nothing ticks and no timer would ever fire.

Save the state and holder on the Catch marker so quicksaves work.

Identify the holder by the guidance part's `flightID`, which milestone 0
confirmed is stable across coupling and decoupling.

### 4.4 Assigning a slot

Booster fields: `targetSite`, optional `targetSlot`, and `requestAt` (default:
start of boostback).

Request after separation, never while the booster is still attached to the
stack.

1. If `targetSlot` is set, consider only that slot.
2. Otherwise, take all slots that are free and open.
3. Drop slots whose Interface pairing does not match, if the mod can tell.
4. Sort by `slotPriority`, then `slotName`, then the marker part's `flightID`.
5. Reserve the first one.

Requests are queued within a tick and resolved in order of guidance part
`flightID`, so the outcome does not depend on the order KSP happens to update
parts in. Two boosters must never get the same slot.

### 4.5 When there is no slot

1. If the site has an unused Hold marker and the hover can be funded, go there
   and queue. First come, first served. One vessel per Hold.
2. Otherwise, go to a Divert marker.
3. If there is no Divert, keep today's behaviour and show a clear warning.

The hold is bounded by `maxHoldSeconds` (default 20) **and** by the propellant
budget in section 7. **[r2]** Leave the hold when affordable hover seconds
reach zero.

### 4.6 Making Divert work

A Divert marker becomes a real landing target. Use it when:

- there is no slot or usable hold
- a wait times out with `onTimeout = Divert`
- the slot is lost before landing burn ignition

Use the existing guidance for the divert landing, ending in a normal touchdown
instead of a capture.

**[r2]** Before diverting, do a straight-line range check against remaining
burn seconds and warn if it looks short. Do not claim reachability: there is no
delta-v planner and building one is out of scope. If the check fails, still
divert -- a marginal divert beats hovering to dry -- but say so plainly.

**[r2]** Divert is excluded from targeting in two places, both of which need
changing: the destination filter in `SetTargetMarker`, and
`LandingPointCatalog.HasDestinations`.

## 5. Signals

### 5.1 Behaviour

A signal is a latched flag by default: once set, it stays set until cleared, so
a booster that starts waiting after `PAD_CLEAR` was sent still sees it.

| Operation | Effect |
|---|---|
| Set | On until cleared |
| Clear | Off |
| Pulse | On for exactly one physics tick |
| Consume | A waiter takes the signal and clears it, so only one waiter gets it |

Changes made during tick N become visible on tick N+1, which keeps results
independent of the order KSP updates parts in.

Resolution order within one tick, which settles every conflict:

1. Consumes resolve against the state visible during tick N. Lowest waiter
   `flightID` wins; it alone is recorded as having consumed, and the signal
   goes off.
2. Pulses issued on the previous tick expire.
3. Sets apply.
4. Pulses apply, and are marked to expire next tick.
5. Clears apply.

So Clear beats Set in the same tick, and **[r2]** Clear also beats Consume: a
waiter that tried to consume a signal cleared on the same tick does not get it.

### 5.2 Scope

- **Site** (default): `PAD_CLEAR` at site A is separate from `PAD_CLEAR` at site B.
- **Global**: shared by everything.

A booster uses its target site. A vessel with no site name gets its own private
scope.

### 5.3 Built-in signals

Published per slot, read-only to players:

- `sys.<slot>.free`
- `sys.<slot>.reserved`
- `sys.<slot>.occupied`
- `sys.<slot>.committed` (on from landing burn ignition until caught or lost)

Players cannot create names starting with `sys.`.

Slots prevent double-booking, not signals. A player's `PAD_CLEAR` can delay a
booster but can never let two boosters into one slot.

### 5.4 Saving

Keep latched signals in a `ScenarioModule`. Clear all static state on scene
change, revert and quickload before loading saved values. **[r2]** That reset
covers `CatchNet.Vehicles` and `LandingPointCatalog.Loaded` as well, and must
run before new parts register.

## 6. Waypoints that use signals

Added to Gate and Hold:

| Field | Default | Meaning |
|---|---|---|
| `arriveSignal` | blank | Set on arrival |
| `waitSignal` | blank | Hold here until this is on |
| `consumeSignal` | false | Consume it when passing |
| `waitTimeout` | 20 s | Longest wait |
| `onTimeout` | Divert | `Divert` or `Proceed` |

A Gate with a `waitSignal` that is already on is flown through without
stopping.

**[r2]** This is a separate path from `WaitForRelease`. Existing
wait-for-release holds get no timeout and change in no way.

## 7. The propellant model **[r2]**

All figures are full-throttle seconds. `a` is max thrust acceleration, `g` is
local gravity, `h` is height above the target.

```
reserve      = reserveFactor * sqrt(2*h*g / (a*(a - g))) + captureHoverAllowance
hoverSeconds = max(0, remainingBurnSeconds - reserve) * a/g
```

The square root is the full-throttle burn time of an optimal free-fall-then-
brake descent from height `h`: entry speed is `sqrt(2hg(a-g)/a)` and burn time
is that over `(a - g)`. `reserveFactor` defaults to 1.5 and is configurable.

Rules:

- If `a <= g`, hover seconds are zero. No hovering on an engine that cannot
  hold the vehicle up.
- Refuse the hold if the engine's minimum throttle exceeds `g/a`: a vehicle
  that cannot throttle down to hover will climb away instead of holding.
- Never use `EstimateRequiredBurnSeconds` for the reserve. It reads about zero
  in a hover, which would make an empty tank look affordable.
- Leave the hold when hover seconds reach zero.

## 8. What counts as caught, validated **[r2]**

Both endings count, and both are checked against the reserved slot:

- **Coupling** counts only if it is to the vessel that owns the reserved slot.
  Grappling something else is not this slot being filled.
- **Resting** counts only within the slot's capture radius of the reserved
  marker. Landing beside the tower is not a catch.

A booster with no reserved slot (a private site, today's behaviour) keeps
today's unvalidated endings.

## 9. Auto-arm **[r2]**

Revision 1 assumed the booster could already target and start itself. It
cannot: both are PAW buttons.

- Add an `autoArm` toggle, default **off**, so existing craft do not change.
- Record the root part's `flightID` at launch. Start only once that part is no
  longer in this vessel, plus a configurable delay (default 2 s). A centre core
  must not start when its side boosters leave.
- If the booster itself contains the root part, warn and require the action.
- Add an `Arm` `KSPAction`. Fired while still attached, it waits for
  separation.
- Resolve the target by site name. Never through `vessel.targetObject`.
- If `isControllable` is false at start, show a clear error -- this is the
  silent failure from section 2.
- Before launch, warn if the booster has no command part of its own.

## 9.1 Focus handoff **[r3]**

Part of milestone 2. Auto-arm lets a booster fly itself; this is what keeps
the game simulating it while it does.

- Add an `autoFocusTower` toggle, **on by default when `autoArm` is on**.
- After separation, cut the ship's throttle, then switch focus to the tower,
  well before anything reaches 60 km.
- **Warn** if the ship will fall back below the 1 kPa line before the catch
  should be finished. Beyond `pack` from the active vessel and below that
  line, `Vessel::CheckKill` deletes it -- the ship would not go on rails, it
  would cease to exist.
- **Warn** if a booster is heading beyond 60 km from the tower.
- Return focus to the ship only once every booster on that site is caught,
  landed or lost **and** slot states have settled.
- If the ship is unloaded, switching back may reload the scene. Slots and
  signals must survive that, so neither may live only in scene-local state.
- The player can cancel the switch in either direction.

## 10. Triggers

Extend `ModuleCatchTrigger`. Do not replace it.

### 10.1 Conditions

Keep the six existing ones: `Holding`, `TimeToContact`, `Range`, `Height`,
`Speed`, `Inbound`. Add:

- `Signal` -- a named signal is on
- `SlotState` -- a slot is in a given state

Up to four condition rows, each with a NOT toggle, combined with All or Any. No
nesting. For anything more complex, one trigger sets a signal and another reads
it.

Implement the rows as flat fields (`cond1Type`, `cond1Value`, and so on). KSP
loses custom nested objects when parts are cloned or mirrored in the editor.

A trigger with no active rows never fires.

### 10.2 Outputs

A trigger can do any of:

- fire an action group (existing)
- set, clear or pulse a signal
- open, close or release a slot

Options: delay in seconds, and once or repeat. A repeating trigger must go
false before it can fire again.

Optional timeout: if the conditions are not met within X seconds of arming, set
`timeoutSignal`. Arming starts when `armSignal` turns on, or on load if that is
blank.

### 10.3 Watching the right booster

Add `watchSlot`. Conditions such as Range and Speed then read the booster
holding that slot.

If `watchSlot` is blank:

- one Catch on the vessel: use it
- several: use the booster with the soonest contact, and warn in the PAW

**[r2]** Revision 1 asked for the first-match lookup to be replaced and
deleted. Part of this already exists: `FindInboundTo(Vessel, int)`,
`AllInboundTo`, `CountInboundTo` and `TrafficToOtherPoint` were added keyed by
marker point number. Add:

```csharp
IReadOnlyList<InboundInfo> FindAllInboundTo(Vessel ground);
InboundInfo FindInboundToSlot(SlotKey slot);   // null if none
```

Keep an any-inbound lookup rather than deleting it: `TestFire` uses it, and a
blank-site vessel has no slot key to pass.

## 11. UI

Part menu: show site, slot, state, holder name and any warning.

Edit window: the stock part menu has no text box, so names need a small IMGUI
window opened from a button. Offer existing site and signal names as
pick-lists. Lock game controls while a text field has focus and always release
the lock on close, or typing "m" opens the map.

Status window (flight only):

- each site with its slots, states and holders
- each booster with its phase, target and what it is waiting for
- signals that are on
- the last 20 events with timestamps

Warnings:

- a trigger or waypoint waits on a signal nothing can set
- a booster targets a site that does not exist
- two slots in one site share a name
- a site has no Divert
- **[r2]** separate catch points on one vessel share a capture group

## 12. Build order

Finish and test each milestone before starting the next. Commit after each.

| # | Build | Passes when |
|---|---|---|
| 0 | Read the code, answer the questions | Summary written **and** one booster has completed a full catch off-focus in game |
| 1 | Slot allocator, signal store, trigger evaluator, propellant budget as plain C#, with unit tests | Section 13 unit tests pass |
| 2 | Site fields, slots, assignment, new CatchNet lookups, auto-arm, focus handoff | Two boosters get different slots. Existing craft still catch |
| 3 | Signals, waypoint waits, extended triggers | Test C passes |
| 4 | Hold queue and Divert | Tests D and E pass |
| 5 | UI, warnings, saving | Tests F and G pass |

**[r2]** Milestone 0 stays open until the off-focus catch is confirmed.
Milestone 1 may proceed meanwhile, because it is plain C# and depends on
nothing in flight. Milestone 2 does not start until milestone 0 closes.

## 13. Tests

### Unit tests

- Two requests on one tick get different slots
- Two requests for one slot: one wins, the other gets a reason
- Assignment is identical whatever order the requests arrive in within a tick
- A closed slot is never assigned, and closing it does not cancel its holder
- A signal set before a waiter arrives is still seen
- A pulse lasts exactly one tick
- Set and Clear on the same tick results in Clear
- Two consumers, one signal: exactly one gets it
- Same signal name at two sites stays separate
- All, Any and NOT each work, including with empty rows
- A repeating trigger does not fire again until it has gone false
- **[r2]** Hover seconds are zero when `a <= g`
- **[r2]** Hover seconds fall to zero as the reserve grows with height
- **[r2]** The hold is refused when minimum throttle exceeds `g/a`

### In-game tests

| | Scenario | Expected |
|---|---|---|
| 0 | **[r2]** One booster, one tower, player focused on the tower from separation | Full catch with no input. Throttle and ignition work off-focus |
| A | Existing tower and booster, untouched | Same behaviour as before |
| B | Two boosters, one site, two catch points | Different slots. Each tower's triggers follow only its own booster |
| C | Booster 2 waits at a gate until booster 1 is caught | It proceeds within a tick or two of the signal |
| D | Two boosters, one slot, no Hold | The second diverts and lands |
| E | Booster waits on a signal that never arrives | It diverts at the timeout |
| F | Quicksave with one booster reserved and one occupied, then reload | Slots, holders and signals are restored |
| G | Same tower craft launched twice under one site name | Each booster flies its own tower's gates |

Run B at least 10 times and record every failure with its reason. One success
is not a pass.

## 14. Report back

At the end of each milestone:

- what changed, by file
- which tests ran and their results, with in-game tests marked not run if they
  need a human
- anything in this spec that did not match the code
- any default changed, and why
