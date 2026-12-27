using System;
using System.Collections.Generic;
using UnityEngine;

namespace BoosterLandingComputer
{
    public class ModuleFlightComputer : PartModule
    {
        private enum Phase { Idle, Boostback, Coast, EntryBurn, Approach, LandingBurn, Capture, Touchdown }

        // Boostback was committing full throttle the instant it decided to burn, regardless of
        // whether HoldDirection had actually gotten the nose pointed there yet -- real impulse
        // was going in a not-yet-correct direction during every reorientation. Splitting it into
        // an explicit turn-then-burn sequence means thrust never fires until attitude error is
        // small, matching how a real (especially a larger, slower-rotating) booster has to work.
        private enum BoostbackStage { Reorient, Burn }

        [KSPField(isPersistant = true)]
        public bool computerActive = false;

        [KSPField(isPersistant = true)]
        public double targetLatitude = -0.0972;

        [KSPField(isPersistant = true)]
        public double targetLongitude = -74.5577;

        [KSPField(isPersistant = true)]
        public double targetAltitude = 70.0;

        [KSPField(isPersistant = true)]
        public string targetName = "KSC Pad";

        // A target can be either a fixed place or a *reference* to a marker on another vessel.
        // The three coordinates above stay the resolved answer either way -- a tracked marker
        // rewrites them every tick -- so all the guidance maths downstream is unchanged and
        // simply reads a target that happens to move.
        //
        // This is what a droneship under way and a marker riding a robotic arm both need. A
        // snapshot taken when the player pressed the button is wrong by the time the vehicle
        // arrives, and in the arm's case wrong by the time the catch happens.
        [KSPField(isPersistant = true)]
        public string targetVesselId = "";

        [KSPField(isPersistant = true)]
        public string targetPointName = "";

        // Which interface group pairs with this catch. Interface points bind by number, so a
        // tower's "Catch 1" mates with "Interface 1" on both halves.
        [KSPField(isPersistant = true)]
        public int targetPointNumber = 1;

        // The approach route: the names of the points to fly through, in order, ending with the
        // destination. Stored as one delimited string because KSPField persists scalars, not
        // lists, and resolved by name every tick rather than cached as coordinates -- a gate on
        // a robotic arm is as entitled to move as a catch point is.
        [KSPField(isPersistant = true)]
        public string routePointNames = "";

        [KSPField(isPersistant = true)]
        public int routeIndex = 0;

        [KSPField(isPersistant = true, guiActive = true, guiName = "BLC Follow Gates")]
        [UI_Toggle(enabledText = "Yes", disabledText = "No")]
        public bool followGates = true;

        [KSPField(guiActive = true, guiName = "BLC Phase")]
        public string phaseReadout = "Idle";

        [KSPField(guiActive = true, guiName = "BLC Propellant")]
        public string propellantReadout = "--";

        [KSPField(guiActive = true, guiName = "BLC Target")]
        public string targetReadout = "KSC Pad";

        [KSPField(guiActive = true, guiName = "BLC Route")]
        public string routeReadout = "Direct";

        [KSPField(guiActive = true, guiName = "BLC Roll")]
        public string rollReadout = "Not aligned";

        private Phase phase = Phase.Idle;
        private Phase lastPhase = Phase.Idle;
        private bool trackedTargetLive;
        private bool trackedTargetLostWarned;
        private Guid parsedTargetVesselId = Guid.Empty;
        private string parsedTargetVesselIdSource = "";
        private bool captured;
        // Which of the two equivalent prong alignments is being flown, and whether that has
        // been decided yet. Latched rather than recomputed, for the reason set out where it is
        // used: the obvious test chatters at exactly the error where the two are equally good.
        private bool rollFlipped;
        private bool rollFlipDecided;

        // Signed, so a flight can be read. The unsigned error cannot tell a vehicle rotating
        // steadily through alignment from one oscillating about it, and cannot show the latch
        // reversing at all -- both look like the same bounded number. These two can.
        private double rollSignedDegrees = 0.0;
        private double rollLastSignedDegrees = 0.0;
        private double rollMeasuredAt = -1.0;
        private double rollCommandDegrees = 0.0;
        private int rollFlipCount;

        private bool captureHoldSettled;
        private double captureSupportedFor;
        private bool captureHoldPropellantWarned;
        private bool rollAlignmentEngaged;
        private double rollErrorDegrees = -1.0;
        private readonly List<LandingPoint> ownInterface = new List<LandingPoint>();
        private readonly List<LandingPoint> targetInterface = new List<LandingPoint>();
        private readonly List<LandingPoint> interfaceScan = new List<LandingPoint>();
        private bool approachFeasibilityWarned;
        private readonly List<string> route = new List<string>();
        private string routeSource = "";
        private double holdStartedAt = -1.0;
        private bool holdReleased;
        private bool wasPacked;
        private double packedSince = -1.0;
        private bool packedLogWarned;
        private LandingPoint activeWaypoint;
        private readonly List<LandingPoint> markerScratch = new List<LandingPoint>();

        // The tracked point's own velocity over the ground, and the sample it was measured
        // from. Not persisted: it is re-derived within a second of the computer starting, and
        // a velocity restored from a save would be a claim about motion that happened before
        // the scene existed.
        private Vector3d trackedTargetVelocity = Vector3d.zero;
        private string targetVelocityPointName = "";
        private double targetVelocitySampledAt = -1.0;
        private double targetVelocityLastLatitude;
        private double targetVelocityLastLongitude;
        private double targetVelocityLastAltitude;
        private double boostbackStartTime;
        private double bestBoostbackMiss = double.MaxValue;
        private BoostbackStage boostbackStage = BoostbackStage.Reorient;
        private Vector3d boostbackBurnDirection = Vector3d.zero;
        private double boostbackLastReaimMissDistance = double.MaxValue;
        private double boostbackBurnStartTime;
        private Vector3d filteredDirection = Vector3d.zero;
        private float lastCommandedThrottle = 0f;
        private readonly FlightLogger logger = new FlightLogger();

        // Propellant margin, recomputed once per tick and shared by the guidance phases,
        // the part's right-click readout and the telemetry log.
        private double remainingBurnSeconds;
        private double requiredBurnSeconds;

        // Scratch state for the per-tick propellant maths. The guidance runs inside the physics
        // loop, where anything allocated is allocated 50 times a second for the whole descent,
        // and the collector's pauses land directly on the control loop. Both of these are
        // cleared and refilled rather than rebuilt.
        private readonly List<ModuleEngines> activeEngines = new List<ModuleEngines>();
        private readonly Dictionary<int, double> propellantDemand = new Dictionary<int, double>();
        private double activeEnginesUt = double.NegativeInfinity;
        private bool lowPropellantWarned;
        private bool thrustStarvationWarned;

        // Continuously measured (not assumed) horizontal drag deceleration, sampled whenever
        // the engine is idle so thrust can't contaminate it. Self-calibrates to whatever this
        // specific vehicle's actual drag is, instead of guessing a fixed margin -- this is what
        // lets the impact predictor's "aim point" correct itself in real time rather than
        // committing to a one-shot calculation and hoping it holds.
        private double estimatedHorizontalDragDecel = 0.0;
        private double lastHorizontalSpeedForDrag = -1.0;
        private double lastUtForDrag = -1.0;
        private const double DragEstimateFilterAlpha = 0.2;

        // A deceleration is only drag at the dynamic pressure it was measured at, and q varies
        // by orders of magnitude over a descent. Dividing the measurement out into an effective
        // drag area (mass-normalised, so staging and propellant burn-off don't corrupt it) gives
        // a figure that stays valid when conditions change, and can be turned back into a
        // deceleration for whatever q the vehicle is in now -- including while the engine is
        // firing, when no clean measurement is possible.
        private double estimatedDragArea = 0.0;
        private const double MinQForDragCalibrationKpa = 0.05;

        // Samples are differences between consecutive observations, so they are only meaningful
        // if the observations are adjacent in time. Without this, the first unpowered tick after
        // a burn differenced across the entire burn -- turning the thrust the estimator exists
        // to exclude into its single largest input.
        private const double MaxDragSampleIntervalSeconds = 0.5;

        private const double MinSteerableSpeed = 0.5;
        private const double DirectionFilterAlpha = 0.35;
        private const float MaxThrottleChangePerTick = 0.08f;

        // Boostback: closed-loop on predicted (vacuum-ballistic, no drag) impact point. Stops as
        // soon as it's either close enough or no longer improving (rather than a blind time cap),
        // and skips the burn entirely if already on course when entering the phase.
        // Gain was 0.3 -- too weak to overcome a short (~3s), high-speed (~100 m/s) burn's
        // dominant retrograde component, so missDistance measured *monotonically increasing* for
        // the entire burn in every logged flight (e.g. 4664m -> 4831m). That made the "no longer
        // improving" exit trigger within ~2.4s every time, before MinBoostbackSeconds even
        // elapsed -- the burn was permanently pinned to its minimum duration, handing EntryBurn
        // and LandingBurn thousands of meters of residual miss to absorb downstream. Boostback
        // happens at high altitude with minimal dynamic pressure (~1 kPa in these flights), the
        // safest point in the whole descent to tilt hard off retrograde -- real boostback burns
        // tip substantially further than entry/landing burns for exactly this reason. Raising the
        // gain lets the same closed-loop exit logic actually do its job: keep burning as long as
        // it's still improving, instead of always bottoming out at the time floor.
        private const double BoostbackLateralGain = 1.2;
        private const double MinBoostbackSeconds = 3.0;
        private const double MaxBoostbackSeconds = 45.0;
        private const double BoostbackMissTolerance = 300.0;
        private const double BoostbackOvershootTolerance = 150.0;
        private const double BoostbackVelocityCancelledSpeed = 15.0;

        // Turn-then-burn: don't commit thrust until pointed close to the intended direction.
        // Once burning, the held direction is *not* re-derived from scratch every tick (that's a
        // tight feedback loop -- thrust changes velocity, which changes retrograde, which changes
        // the target, which the still-converging attitude is chasing, which perturbs velocity
        // again -- a recipe for exactly the back-and-forth flipping this was built to eliminate).
        // Instead it's held fixed, monitored against the live predicted miss, and only nudged
        // -- gradually, not snapped -- once that miss has drifted enough to be worth correcting.
        private const double BoostbackAlignmentToleranceDegrees = 5.0;
        private const double BoostbackReaimMissThresholdMeters = 150.0;
        private const double BoostbackReaimBlendFactor = 0.2;

        // Coast: ballistic, retrograde-facing, just watching -- the boring middle of the descent
        // where there's nothing useful to burn for yet.
        private const double CoastCorrectionMissThreshold = 800.0;
        private const float CoastCorrectionThrottle = 0.5f;

        // Entry burn: a real deceleration burn (unlike coast's occasional nudge), staying close
        // to retrograde with only a *bounded tilt* for steering -- not a redirect toward the
        // target the way boostback/coast lean. Triggers on dynamic pressure (the actual physical
        // reason a real entry burn exists -- managing reentry heating/loads) with an altitude
        // fallback for vehicles that never build up much Q. Targets a safe handoff speed at the
        // landing-burn trigger height rather than zero at the ground, since this isn't the final
        // commit -- same always-on, never-deferred shape as the landing burn's vertical law.
        private const double EntryBurnTriggerDynamicPressureKpa = 5.0;
        private const double CoastToEntryBurnHeight = 6000.0;
        private const double CoastHeightForLandingBurn = 3000.0;
        private const double EntryBurnHandoffSpeed = 150.0;
        private const double EntryBurnDecelFraction = 0.5;
        private const double EntryBurnKp = 1.0;
        private const double EntryBurnTiltWeight = 0.3;

        // Landing burn, modeled on the Falcon 9 / Starship final burn: vertical braking is a
        // non-negotiable, always-on floor (a real suicide burn never "waits" -- it commits from
        // ignition), and any leftover thrust budget after that floor's claim goes to fine lateral
        // steering. Position should mostly already be correct by now (boostback + entry burn did
        // the coarse work); this is the precision touchdown adjustment, not a redirect. Below the
        // hover zone, it won't commit to touching down while still meaningfully off-target --
        // it holds a gentle descent rate instead of trading position error for speed.
        private const double LandingBurnDecelSafetyMargin = 1.2;
        private const double LandingVerticalKp = 2.5;
        private const double MinTimeToGo = 3.0;
        private const double MaxSafeDynamicPressureKpa = 15.0;
        private const double FinalApproachHeight = 150.0;
        private const double LandingBurnMaxTiltDegrees = 20.0;
        private const double HoverZoneHeight = 30.0;
        private const double HoverPositionTolerance = 3.0;
        private const double HoverDescentSpeed = -0.3;
        private const double TouchdownVerticalSpeed = 0.5;
        private const double TouchdownHeight = 5.0;

        // How close to an elevated catch point the vehicle has to get before the hold takes
        // over. Far enough out that the hold still has room to null whatever descent the
        // braking law left behind, which at the decelerations a booster has is a metre or two.
        private const double CaptureHandoverHeight = 8.0;

        // What counts as parked. The hold takes over while the vehicle is still coming down,
        // so being in the capture phase is not the same as being somewhere an arm should close
        // on: these are the tolerances at which the vehicle has stopped arriving and is just
        // sitting there. Deliberately not a player setting -- a threshold that has to be
        // guessed is the thing this whole condition exists to replace.
        private const double CaptureSettledDistance = 2.5;
        private const double CaptureSettledSpeed = 1.5;

        // How long the vehicle has to register as resting on something before the hold gives up
        // the engines. KSP flickers between LANDED and FLYING for a vehicle supported by another
        // craft's structure -- the catch flight spent 51 of 145 samples LANDED while sitting
        // perfectly still -- so this accumulates the landed time rather than asking for it
        // consecutively, and the flicker stops mattering.
        private const double CaptureSupportedSeconds = 1.0;

        // How much worse the alignment being flown has to get before the other one is taken
        // instead: 105 degrees, i.e. 15 degrees past the point where they are equally good.
        // Any margin at all stops the chatter; this one costs at most 15 degrees of extra turn
        // and is wide enough that attitude noise cannot cross it.
        // How far ahead of the prongs the command may sit, and how much of the closing rate
        // is subtracted from it. The cap keeps SAS in the part of its range where it is linear;
        // the damping is what makes a capped command converge rather than saturate forever,
        // which is why the undamped version of this was withdrawn.
        private const double RollCommandMaxErrorDegrees = 25.0;
        private const double RollDampingSeconds = 0.9;

        // Approach: flying a route of gates and holds, which is a different problem from the
        // descent phases above. Those are all about shedding energy on the way down and never
        // need to *stop*. An approach does -- a hold point means arrive, stay put, and wait --
        // so the vertical law here commands an altitude rather than a braking profile, and the
        // lateral law is a plain position-and-velocity controller rather than ZEM/ZEV, which is
        // built around a fixed time-to-go that a station-keeping vehicle does not have.
        private const double GateCaptureRadius = 60.0;
        private const double HoldCaptureRadius = 12.0;
        private const double ApproachAltitudeKp = 0.35;
        private const double ApproachMaxClimbSpeed = 20.0;
        // 35, not the 18 this started at. Simulating the vertical law over a 2800 m handoff at
        // -200 m/s showed 18 m/s costing 47 seconds of full-throttle-equivalent burn against 36
        // at 35 m/s -- a fifth of the propellant budget spent purely on descending slowly. The
        // law still arrests cleanly at 50; it first fails to at 80, so this keeps real headroom.
        private const double ApproachMaxDescentSpeed = 35.0;
        private const double ApproachVerticalKp = 1.6;
        // How quickly the target's own motion is believed. It is measured by differencing
        // the marker's position, so it carries whatever jitter the marker's transform has;
        // half a second of smoothing costs a droneship under way almost nothing (its velocity
        // is near constant) and keeps arm wobble out of the steering demand.
        private const double TargetVelocityFilterSeconds = 0.5;

        // Samples further apart than this are not a velocity. A scene change, a warp, or a
        // vessel going off rails and back leaves a gap, and dividing a position jump by it
        // would invent a speed the target never had.
        private const double TargetVelocityMaxGap = 1.0;

        // Nothing a vehicle can land on moves this fast. Anything above it is a resolution
        // artefact -- the marker was re-resolved to a different part, or the owning vessel
        // was repacked -- and is discarded rather than steered on.
        private const double TargetVelocityMax = 200.0;

        private const double ApproachLateralKp = 0.12;
        private const double ApproachLateralKd = 0.75;
        private const double ApproachMaxTiltDegrees = 25.0;
        private const double ApproachMaxApproachSpeed = 45.0;

        // Catch geometry tolerances, used only to warn. Generous on purpose: the point is to
        // catch a build that cannot work at all, not to grade one that merely needs trimming.
        private const double ElevatedTargetThreshold = 2.0;
        private const double CaptureHoldPropellantWarningSeconds = 12.0;
        private const double CatchPointInterfaceOffsetWarning = 3.0;
        private const double InterfaceSpacingAbsoluteTolerance = 0.25;
        private const double InterfaceSpacingRelativeTolerance = 0.10;

        // Propellant margin. The burn the solver is about to commit to is only real if there
        // is propellant to pay for it, so the two numbers are compared directly: seconds of
        // burn left in the tanks against seconds of burn the stop requires. The factor is the
        // margin demanded on top of a nominal stop, covering tilt cosine loss, throttle rate
        // limiting and the fact that the required figure assumes a perfectly efficient burn.
        private const double PropellantMarginSafetyFactor = 1.25;
        private const double StandardGravity = 9.80665;

        [KSPEvent(guiActive = true, guiName = "Start Computer")]
        public void StartComputer()
        {
            if (computerActive) return;
            computerActive = true;
            phase = Phase.Boostback;
            lastPhase = Phase.Idle;
            boostbackStartTime = Planetarium.GetUniversalTime();
            lowPropellantWarned = false;
            thrustStarvationWarned = false;
            approachFeasibilityWarned = false;
            captured = false;
            rollAlignmentEngaged = false;
            captureHoldPropellantWarned = false;
            captureHoldSettled = false;
            captureSupportedFor = 0.0;
            rollFlipped = false;
            rollFlipDecided = false;
            rollFlipCount = 0;
            rollMeasuredAt = -1.0;
            rollLastSignedDegrees = 0.0;
            rollCommandDegrees = 0.0;
            wasPacked = false;
            packedSince = -1.0;
            packedLogWarned = false;
            vessel.OnFlyByWire += GuidanceUpdate;
            logger.Open(vessel.vesselName);
            UpdateButtonStates();
        }

        [KSPEvent(guiActive = true, guiName = "Stop Computer", active = false)]
        public void StopComputer()
        {
            // The button: hand the vehicle back as it is. A player stopping the computer by
            // hand is taking over, and having the throttle drop out from under them at that
            // moment is its own kind of surprise.
            StopComputer(false);
        }

        // cutThrottle distinguishes the endings that mean "the flight is over" from the one
        // that means "you have control". Detaching from OnFlyByWire only stops this module
        // writing the throttle -- it does not set it to anything, so whatever was last
        // commanded stands. For a vehicle that has just been caught that is a live engine
        // under a tower, which is how a successful capture still ended with the booster
        // burning: the coupling handler stopped the computer and nothing cut the thrust.
        private void StopComputer(bool cutThrottle)
        {
            if (!computerActive) return;

            if (cutThrottle)
            {
                lastCommandedThrottle = 0f;
                if (vessel.ctrlState != null) vessel.ctrlState.mainThrottle = 0f;
                if (vessel.isActiveVessel && FlightInputHandler.state != null)
                {
                    FlightInputHandler.state.mainThrottle = 0f;
                }
            }

            computerActive = false;
            phase = Phase.Idle;
            phaseReadout = phase.ToString();
            vessel.OnFlyByWire -= GuidanceUpdate;
            vessel.Autopilot.SAS.lockedMode = false;
            vessel.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
            logger.Close();
            UpdateButtonStates();
        }

        // Every flight ever logged landed at the same hardcoded KSC coordinates, because
        // that was the only target the computer could hold. The guidance itself was never
        // Kerbin-specific -- it reads gravity, pressure and terrain live -- so the pad was a
        // limit of the interface, not of the maths. These four give it somewhere else to go:
        // a map waypoint, another vessel (a droneship), the spot it is standing on, or the
        // pad as before.
        private const double KscPadLatitude = -0.0972;
        private const double KscPadLongitude = -74.5577;
        // The pad is a structure standing above the terrain mesh, so its touchdown height is
        // not TerrainAltitude() at those coordinates. This figure is the one every logged
        // landing was flown against; it stays measured rather than computed.
        private const double KscPadAltitude = 70.0;

        [KSPEvent(guiActive = true, guiName = "BLC Target: KSC Pad")]
        public void SetTargetKscPad()
        {
            ApplyTarget(KscPadLatitude, KscPadLongitude, KscPadAltitude, "KSC Pad");
        }

        [KSPEvent(guiActive = true, guiName = "BLC Target: Nav Waypoint")]
        public void SetTargetNavWaypoint()
        {
            var waypoint = NavWaypoint.fetch;
            if (waypoint == null || !waypoint.IsActive)
            {
                PostTargetRefusal("no active navigation waypoint -- set one on the map first.");
                return;
            }
            if (waypoint.Body != vessel.mainBody)
            {
                PostTargetRefusal($"waypoint is on {waypoint.Body.bodyName}, not {vessel.mainBody.bodyName}.");
                return;
            }

            // A waypoint's own Altitude is relative to the surface it was dropped on, so the
            // touchdown height comes from the terrain at those coordinates instead.
            ApplyTarget(waypoint.Latitude, waypoint.Longitude,
                SurfaceAltitudeAt(waypoint.Latitude, waypoint.Longitude), "Nav Waypoint");
        }

        [KSPEvent(guiActive = true, guiName = "BLC Target: Selected Vessel")]
        public void SetTargetSelectedVessel()
        {
            Vessel target = vessel.targetObject?.GetVessel();
            if (target == null)
            {
                PostTargetRefusal("no vessel targeted -- select one first.");
                return;
            }
            if (target == vessel)
            {
                PostTargetRefusal("cannot land on itself.");
                return;
            }
            if (target.mainBody != vessel.mainBody)
            {
                PostTargetRefusal($"{target.vesselName} is at {target.mainBody.bodyName}, not {vessel.mainBody.bodyName}.");
                return;
            }

            // A vessel carrying markers is asking to be approached at one of them, so this
            // hands straight over rather than aiming at the hull. The centre of mass of a catch
            // tower is a point inside the tower: it is the one place on the whole structure a
            // booster must not fly to, and it was reachable here by pressing the button whose
            // name most sounds like "land on that". Worse, aiming at it silently dropped marker
            // tracking, so the tower stopped recognising the booster as inbound and no trigger
            // on it could fire -- a wrong target that also disabled the arms.
            if (LandingPointCatalog.HasDestinations(target))
            {
                SetTargetMarker();
                return;
            }

            // Take the target's own altitude rather than the terrain's: a droneship floats at
            // sea level over a seafloor that may be kilometres down, and a landed vessel's
            // deck is above the ground it sits on.
            ApplyTarget(target.latitude, target.longitude, target.altitude, target.vesselName);
        }

        [KSPEvent(guiActive = true, guiName = "BLC Target: Here")]
        public void SetTargetHere()
        {
            // Standing on the pad before launch, this records the exact spot to come back to.
            double altitude = vessel.LandedOrSplashed
                ? vessel.altitude
                : SurfaceAltitudeAt(vessel.latitude, vessel.longitude);
            ApplyTarget(vessel.latitude, vessel.longitude, altitude, "Marked Spot");
        }

        // Cycles through the markers on whatever vessel is currently targeted. Cycling rather
        // than opening a chooser is a deliberate trade: KSP's part menu can hold a button but
        // not a list, and a tower with several catch points is still only a few presses away.
        // The readout names the selected point, so there is no guessing which one is armed.
        [KSPEvent(guiActive = true, guiName = "BLC Target: Next Marker")]
        public void SetTargetMarker()
        {
            Vessel target = vessel.targetObject?.GetVessel();
            if (target == null)
            {
                PostTargetRefusal("no vessel targeted -- select one first.");
                return;
            }
            if (target == vessel)
            {
                PostTargetRefusal("cannot land on itself.");
                return;
            }
            if (target.mainBody != vessel.mainBody)
            {
                PostTargetRefusal($"{target.vesselName} is at {target.mainBody.bodyName}, not {vessel.mainBody.bodyName}.");
                return;
            }

            List<LandingPoint> points = LandingPointCatalog.ForVessel(target);
            if (points.Count == 0)
            {
                PostTargetRefusal($"{target.vesselName} has no markers the computer can see.");
                return;
            }

            // Keepout volumes and divert points are not destinations; offering them here would
            // let a player arm a target that means the opposite of "go there".
            List<LandingPoint> destinations = new List<LandingPoint>();
            for (int i = 0; i < points.Count; i++)
            {
                MarkerRole role = points[i].Role;
                if (role == MarkerRole.Catch || role == MarkerRole.Hold || role == MarkerRole.Gate)
                {
                    destinations.Add(points[i]);
                }
            }

            if (destinations.Count == 0)
            {
                PostTargetRefusal($"{target.vesselName} has markers, but none that can be flown to.");
                return;
            }

            int next = 0;
            for (int i = 0; i < destinations.Count; i++)
            {
                if (destinations[i].PointName == targetPointName
                    && targetVesselId == target.id.ToString())
                {
                    next = (i + 1) % destinations.Count;
                    break;
                }
            }

            ApplyMarkerTarget(destinations[next], target);
        }

        // The route is every gate on the owning vessel in ascending number order, then the
        // destination. Ordering by the number the player dialled in is the whole mechanism:
        // "Gate 1, Gate 2, then Catch 1" is authored by placing three parts and setting two
        // sliders, with no sequencing UI to build or learn.
        //
        // One limitation worth stating plainly: gates belong to a vessel, not to a particular
        // catch point, so a tower with two catch points shares one corridor between them. That
        // is fine for a tower and wrong for a barge with pads at both ends; binding gates to a
        // destination is the obvious next move if it starts to bite.
        private void BuildRoute(LandingPoint destination, Vessel owner)
        {
            route.Clear();

            // Flying *to* a gate is a legitimate thing to ask for, and in that case the gate is
            // the destination rather than something on the way to one.
            if (followGates && destination.Role != MarkerRole.Gate)
            {
                List<LandingPoint> points = LandingPointCatalog.ForVessel(owner);
                points.Sort(CompareByPointName);

                for (int i = 0; i < points.Count; i++)
                {
                    if (points[i].Role == MarkerRole.Gate) route.Add(points[i].PointName);
                }
            }

            route.Add(destination.PointName);

            routeIndex = 0;
            routePointNames = string.Join("|", route.ToArray());
            routeSource = routePointNames;
            holdStartedAt = -1.0;
            holdReleased = false;
            approachFeasibilityWarned = false;
        }

        private static int CompareByPointName(LandingPoint a, LandingPoint b)
        {
            return string.CompareOrdinal(a.PointName, b.PointName);
        }

        // Rebuilt from the persisted string after a load, so a route survives a save in the
        // middle of an approach.
        private void EnsureRouteParsed()
        {
            if (routeSource == routePointNames) return;

            routeSource = routePointNames;
            route.Clear();
            if (string.IsNullOrEmpty(routePointNames)) return;

            string[] parts = routePointNames.Split('|');
            for (int i = 0; i < parts.Length; i++)
            {
                if (!string.IsNullOrEmpty(parts[i])) route.Add(parts[i]);
            }
        }

        // True while there is still a gate or hold to fly before the destination.
        private bool HasPendingWaypoints
        {
            get
            {
                EnsureRouteParsed();
                return routeIndex < route.Count - 1;
            }
        }

        private Phase NextDescentPhase()
        {
            // Roll alignment is deliberately NOT engaged here. Doing so was tried and was worse:
            // it put the clocking demand in at 3000 m and 112 m/s with the throttle pinned, and
            // the vehicle swung at 3.2 rad/s from the tick the approach began. Where it belongs
            // is still an open question -- see the roll columns in the telemetry log, which
            // exist to answer it from a flight rather than from another guess.
            return HasPendingWaypoints ? Phase.Approach : Phase.LandingBurn;
        }

        private void ApplyMarkerTarget(LandingPoint point, Vessel owner)
        {
            targetVesselId = owner.id.ToString();
            targetPointName = point.PointName;
            targetPointNumber = point.PointNumber;
            trackedTargetLive = point.Live;
            trackedTargetLostWarned = false;
            ForgetTrackedTargetVelocity();

            targetLatitude = point.Latitude;
            targetLongitude = point.Longitude;
            targetAltitude = point.Altitude;
            targetName = point.DisplayName;
            UpdateTargetReadout();

            BuildRoute(point, owner);
            ReportCatchGeometry(point, owner);

            string tracking = point.Live ? "tracking" : "last known position";
            string via = route.Count > 1 ? $" via {route.Count - 1} gate(s)" : "";
            ScreenMessages.PostScreenMessage(
                $"BLC target: {point.DisplayName} ({tracking}){via}",
                5f, ScreenMessageStyle.UPPER_CENTER);
        }

        // Re-resolves a tracked marker into the working coordinates. Called every tick, so a
        // marker that moves -- a droneship making way, an arm swinging out -- stays the thing
        // the vehicle is actually flying at.
        //
        // When the owning vessel is unloaded the catalog returns its saved snapshot, which is
        // the right answer for a barge sitting still and a stale one for a barge under power.
        // Nothing can be done about that from here: an unloaded vessel is not being simulated.
        // The readout says which it is so the distinction is at least visible.
        private void RefreshTrackedTarget()
        {
            if (string.IsNullOrEmpty(targetVesselId) || string.IsNullOrEmpty(targetPointName)) return;

            Vessel owner = FindTargetVessel();
            if (owner == null || owner.mainBody != vessel.mainBody)
            {
                // The vessel is gone -- recovered, destroyed, or at another body. The last
                // resolved coordinates stand, because a vehicle mid-descent needs somewhere to
                // go, and the spot the target used to occupy is the best guess available.
                WarnTrackedTargetLost("target vessel is no longer there");
                ForgetTrackedTargetVelocity();
                return;
            }

            // The flight aims at the leg it is currently flying, not at where it eventually
            // wants to be.
            //
            // This is what decides which side of a tower a booster arrives from, and it is
            // settled far earlier than it looks. Boostback chooses where the ballistic arc
            // comes down; everything after that is a correction to a trajectory already
            // committed. Aiming that arc at the destination meant the vehicle fell toward the
            // tower from whatever bearing its separation point happened to give, and gates --
            // which only took effect below three kilometres -- were left trying to argue with
            // a descent that had already chosen its side.
            //
            // Aimed at the first gate instead, the arc comes down where the gate is. A gate
            // placed out on the open side is therefore approached from the open side, and the
            // final leg runs gate-to-tower in the direction the arms face. The vehicle may
            // overfly the tower on its way to the gate, which is harmless kilometres up.
            EnsureRouteParsed();
            string wanted = routeIndex >= 0 && routeIndex < route.Count
                ? route[routeIndex]
                : targetPointName;

            LandingPointCatalog.ForVessel(owner, markerScratch);

            for (int i = 0; i < markerScratch.Count; i++)
            {
                if (markerScratch[i].PointName != wanted) continue;

                LandingPoint point = markerScratch[i];
                targetLatitude = point.Latitude;
                targetLongitude = point.Longitude;
                targetAltitude = point.Altitude;
                targetName = point.DisplayName;
                trackedTargetLive = point.Live;
                UpdateTrackedTargetVelocity(wanted);
                return;
            }

            WarnTrackedTargetLost($"{wanted} is no longer reported by {owner.vesselName}");
        }

        // The tracked point's velocity over the ground, estimated by differencing its own
        // resolved position.
        //
        // Differencing the position rather than reading the owning vessel's velocity is what
        // makes this work for more than barges: a marker riding a robotic arm moves relative
        // to the vessel carrying it, and a vehicle flying at that marker has to follow the
        // arm, not the tower. Both show up here for free because both move the point.
        //
        // The difference is taken in geodetic terms and converted at the current tick, so the
        // planet's rotation and the floating origin cancel: both ends of the sample are
        // evaluated in the same frame, in the same instant, and what is left is motion over
        // the ground -- the same frame srf_velocity is in, which is where it gets used.
        private void UpdateTrackedTargetVelocity(string pointName)
        {
            double now = Planetarium.GetUniversalTime();

            // A leg change moves the tracked point tens of metres in one tick. That is the
            // route advancing, not the gate sprinting, so the estimate restarts rather than
            // reporting the jump as speed.
            bool restart = pointName != targetVelocityPointName
                || targetVelocitySampledAt < 0.0
                || now - targetVelocitySampledAt > TargetVelocityMaxGap;

            if (restart)
            {
                trackedTargetVelocity = Vector3d.zero;
                targetVelocityPointName = pointName;
                targetVelocitySampledAt = now;
                targetVelocityLastLatitude = targetLatitude;
                targetVelocityLastLongitude = targetLongitude;
                targetVelocityLastAltitude = targetAltitude;
                return;
            }

            double dt = now - targetVelocitySampledAt;
            if (dt <= 1e-4) return;

            CelestialBody body = vessel.mainBody;
            Vector3d previous = body.GetWorldSurfacePosition(targetVelocityLastLatitude,
                targetVelocityLastLongitude, targetVelocityLastAltitude);
            Vector3d current = body.GetWorldSurfacePosition(targetLatitude, targetLongitude,
                targetAltitude);

            Vector3d sample = (current - previous) / dt;
            if (sample.magnitude > TargetVelocityMax) sample = Vector3d.zero;

            double alpha = Clamp(dt / TargetVelocityFilterSeconds, 0.0, 1.0);
            trackedTargetVelocity += (sample - trackedTargetVelocity) * alpha;

            targetVelocitySampledAt = now;
            targetVelocityLastLatitude = targetLatitude;
            targetVelocityLastLongitude = targetLongitude;
            targetVelocityLastAltitude = targetAltitude;
        }

        // What the guidance should treat the target's motion as.
        //
        // Zero unless the marker is being read live. An unloaded vessel yields the snapshot it
        // persisted when it went off rails, which does not move however fast the barge was
        // going -- and a snapshot that updates in jumps when the vessel reloads would otherwise
        // read as enormous velocity at exactly the wrong moment.
        public Vector3d TrackedTargetVelocity()
        {
            return trackedTargetLive ? trackedTargetVelocity : Vector3d.zero;
        }

        private void ForgetTrackedTargetVelocity()
        {
            trackedTargetVelocity = Vector3d.zero;
            targetVelocityPointName = "";
            targetVelocitySampledAt = -1.0;
        }

        private void WarnTrackedTargetLost(string reason)
        {
            trackedTargetLive = false;
            if (trackedTargetLostWarned) return;

            trackedTargetLostWarned = true;
            ScreenMessages.PostScreenMessage(
                $"BLC: {reason}. Holding its last known position.",
                8f, ScreenMessageStyle.UPPER_CENTER);
        }

        // The id is parsed once per distinct string rather than once per tick: parsing a Guid
        // by catching the failure is expensive, and this runs inside the physics loop.
        private Vessel FindTargetVessel()
        {
            if (parsedTargetVesselIdSource != targetVesselId)
            {
                parsedTargetVesselIdSource = targetVesselId;
                try
                {
                    parsedTargetVesselId = new Guid(targetVesselId);
                }
                catch (FormatException)
                {
                    parsedTargetVesselId = Guid.Empty;
                }
                catch (OverflowException)
                {
                    parsedTargetVesselId = Guid.Empty;
                }
            }

            if (parsedTargetVesselId == Guid.Empty) return null;

            List<Vessel> all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] != null && all[i].id == parsedTargetVesselId) return all[i];
            }
            return null;
        }

        private void ApplyTarget(double latitude, double longitude, double altitude, string name)
        {
            // Setting a fixed target drops any marker being tracked -- otherwise the next
            // tick's refresh would quietly overwrite the coordinates just chosen.
            targetVesselId = "";
            targetPointName = "";
            trackedTargetLive = false;
            ForgetTrackedTargetVelocity();

            // A fixed place has no gates and no holds -- there is nothing on the way to it.
            route.Clear();
            routePointNames = "";
            routeSource = "";
            routeIndex = 0;
            holdStartedAt = -1.0;
            holdReleased = false;

            targetLatitude = latitude;
            targetLongitude = longitude;
            targetAltitude = altitude;
            targetName = name;
            UpdateTargetReadout();

            ScreenMessages.PostScreenMessage(
                $"BLC target: {name} ({latitude:F4}, {longitude:F4}) at {altitude:F0}m",
                5f, ScreenMessageStyle.UPPER_CENTER);
        }

        private void PostTargetRefusal(string reason)
        {
            // Refusing out loud and keeping the previous target beats silently retargeting to
            // somewhere the vehicle cannot reach.
            ScreenMessages.PostScreenMessage($"BLC: {reason} Target unchanged ({targetName}).",
                6f, ScreenMessageStyle.UPPER_CENTER);
        }

        // Sea level is the floor: over water TerrainAltitude() returns the seafloor, which is
        // not where a vehicle stops.
        private double SurfaceAltitudeAt(double latitude, double longitude)
        {
            double terrain = vessel.mainBody.TerrainAltitude(latitude, longitude);
            return vessel.mainBody.ocean ? Math.Max(terrain, 0.0) : terrain;
        }

        private void UpdateRouteReadout()
        {
            EnsureRouteParsed();

            if (route.Count <= 1)
            {
                routeReadout = "Direct";
                return;
            }

            int leg = Math.Min(routeIndex + 1, route.Count);
            string holding = holdStartedAt >= 0.0 ? " (holding)" : "";
            string current = route[Math.Min(Math.Max(routeIndex, 0), route.Count - 1)];
            routeReadout = $"{leg}/{route.Count} {current}{holding}";
        }

        private void UpdateRollReadout()
        {
            if (!rollAlignmentEngaged)
            {
                rollReadout = "Not aligned";
                return;
            }

            rollReadout = rollErrorDegrees < 0.0
                ? "No interface pair"
                : $"{rollErrorDegrees:F1} deg to Interface {targetPointNumber}";
        }

        private void UpdateTargetReadout()
        {
            if (vessel == null) { targetReadout = targetName; return; }
            double missKm = HorizontalMissToTarget(vessel.GetWorldPos3D()).magnitude / 1000.0;
            string distance = missKm >= 1.0
                ? $"{missKm:F1} km"
                : $"{missKm * 1000.0:F0} m";

            // Whether the target is being tracked live or held from a snapshot changes how much
            // the number above can be trusted, so it is shown rather than inferred.
            bool tracking = !string.IsNullOrEmpty(targetVesselId);
            string suffix = tracking ? (trackedTargetLive ? ", tracking" : ", last known") : "";

            Vector3d motion = TrackedTargetVelocity();
            string moving = motion.magnitude >= 0.5 ? $", moving {motion.magnitude:F1} m/s" : "";

            targetReadout = $"{targetName} ({distance}{suffix}{moving})";
        }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (state == StartState.Editor) return;

            CatchNet.Register(this);
            GameEvents.onPartCouple.Add(OnPartCouple);
            UpdateButtonStates();

            if (computerActive)
            {
                phase = Phase.Boostback;
                lastPhase = Phase.Idle;
                vessel.OnFlyByWire += GuidanceUpdate;
                logger.Open(vessel.vesselName);
            }
        }

        private void OnDestroy()
        {
            CatchNet.Unregister(this);
            GameEvents.onPartCouple.Remove(OnPartCouple);
            if (vessel != null) vessel.OnFlyByWire -= GuidanceUpdate;
            logger.Close();
        }

        // Being caught looks like a docking event, because that is what it is: the grapple
        // welds the booster and the tower into one vessel. The moment that happens the computer
        // has to let go -- a guidance law still commanding throttle and attitude while bolted
        // to a tower is fighting the structure holding it, and it is the structure that loses.
        //
        // Any coupling counts, not only a grapple. If this vehicle has become part of something
        // else by any means, it is no longer flying itself.
        private void OnPartCouple(GameEvents.FromToAction<Part, Part> action)
        {
            if (!computerActive) return;
            if (action.from == null || action.to == null) return;
            if (action.from.vessel != vessel && action.to.vessel != vessel) return;

            captured = true;

            // Logged before stopping, because StopComputer closes the log -- without this the
            // one row that says a catch happened would never be written, and the review tool
            // would read a successful catch as an abandoned flight.
            try
            {
                LogTelemetry(lastCommandedThrottle);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[BLC] Could not log the capture sample: " + e.Message);
            }

            ScreenMessages.PostScreenMessage(
                "BLC: captured. Engines off, releasing control.",
                8f, ScreenMessageStyle.UPPER_CENTER);
            StopComputer(true);
        }

        // What ground equipment is allowed to ask about an inbound vehicle. Exposed as methods
        // rather than by making the guidance internals public, so a tower reads the same
        // resolved target the guidance is actually flying at.
        public Vector3d ResolvedTargetWorldPosition()
        {
            return TargetWorldPosition();
        }

        public string PhaseName
        {
            get { return phase.ToString(); }
        }

        private void UpdateButtonStates()
        {
            Events["StartComputer"].active = !computerActive;
            Events["StopComputer"].active = computerActive;
        }

        // Universal time runs on while a vessel is on rails, so every stored timestamp is
        // older on resume than the vehicle's own experience of the flight. Two kinds of state
        // care, and they want opposite treatment.
        private void ResumeFromPacked(FlightCtrlState ctrl)
        {
            double now = Planetarium.GetUniversalTime();
            double frozen = packedSince >= 0.0 ? Math.Max(0.0, now - packedSince) : 0.0;
            wasPacked = false;
            packedSince = -1.0;

            // Durations the vehicle is meant to have spent doing something are pushed forward
            // by the frozen interval, so they measure flying time rather than wall time. A
            // 30-second hold interrupted by a two-minute pack is not already over.
            if (holdStartedAt >= 0.0) holdStartedAt += frozen;
            if (boostbackBurnStartTime > 0.0) boostbackBurnStartTime += frozen;

            // Rate estimates are the opposite case: each divides a difference between two
            // samples by the time between them, and the sample from before the pack describes
            // a vehicle that has since been teleported along its orbit. Shifting those
            // timestamps would produce a confident, wrong derivative; discarding them costs
            // one tick of estimate and is honest.
            ForgetTrackedTargetVelocity();
            rollMeasuredAt = -1.0;
            lastUtForDrag = -1.0;
            lastHorizontalSpeedForDrag = -1.0;
            activeEnginesUt = double.NegativeInfinity;

            // The throttle rate limiter ramps from the last value this module commanded. After
            // a pack that value is a claim about an engine the game was not running, so it is
            // re-seeded from the throttle the vehicle actually has.
            lastCommandedThrottle = ctrl.mainThrottle;

            // lastPhase is left alone on purpose. Re-entering the current phase would re-run
            // its entry actions -- redeploying gear, re-posting messages -- for an event that
            // is not a phase change. The phase simply continues.
        }

        private void GuidanceUpdate(FlightCtrlState ctrl)
        {
            if (!computerActive || vessel == null) return;

            // OnFlyByWire fires for every loaded vessel whether or not it is packed:
            // Vessel::FeedInputFeed invokes the autopilot and fly-by-wire callbacks before it
            // checks `packed` or `isControllable`. So without this guard the guidance keeps
            // running on a vessel that is on rails -- reading frozen physics, differentiating
            // across stalled time, and writing a throttle into a FlightCtrlState that
            // propagateControlUpdate will never deliver. None of it reaches the vehicle, but
            // all of it corrupts the computer's own state, and the log fills with rows that
            // look like a flight and are not.
            //
            // Rows are still written while packed, with packed=1, because the gap in the log
            // is the evidence: it is how a review tells "the guidance made a bad call" apart
            // from "the game stopped simulating the vehicle".
            if (vessel.packed)
            {
                if (!wasPacked)
                {
                    wasPacked = true;
                    packedSince = Planetarium.GetUniversalTime();
                }

                // Deliberately not the outer catch: a failure to log while on rails must not
                // shut the computer down, because it will be needed again on unpack.
                try
                {
                    LogTelemetry(lastCommandedThrottle);
                }
                catch (Exception e)
                {
                    if (!packedLogWarned)
                    {
                        packedLogWarned = true;
                        Debug.LogWarning("[BLC] Could not log while packed: " + e.Message);
                    }
                }
                return;
            }

            if (wasPacked) ResumeFromPacked(ctrl);

            try
            {
                bool enteringPhase = phase != lastPhase;

                // Ahead of everything else: a tracked marker may have moved since last tick,
                // and every phase below is entitled to the current answer rather than one
                // that was true when the player pressed the button.
                RefreshTrackedTarget();

                // Once per tick, ahead of the phases, so every phase and the telemetry log see
                // the same figures rather than each recomputing its own.
                UpdatePropellantMargin(EstimateMaxThrustAccel());

                switch (phase)
                {
                    case Phase.Boostback:
                        RunBoostback(ctrl, enteringPhase);
                        break;
                    case Phase.Coast:
                        RunCoast(ctrl, enteringPhase);
                        break;
                    case Phase.EntryBurn:
                        RunEntryBurn(ctrl, enteringPhase);
                        break;
                    case Phase.Approach:
                        RunApproach(ctrl, enteringPhase);
                        break;
                    case Phase.LandingBurn:
                        RunLandingBurn(ctrl, enteringPhase);
                        break;
                    case Phase.Capture:
                        RunCapture(ctrl, enteringPhase);
                        break;
                    case Phase.Touchdown:
                        RunTouchdown(ctrl);
                        break;
                }

                // Defense-in-depth against any residual chattering in the guidance math: real
                // engines don't snap throttle instantly either, and this keeps any leftover
                // tick-to-tick noise from showing up as the abrupt on/off bursts seen before.
                ctrl.mainThrottle = Mathf.Clamp(ctrl.mainThrottle,
                    lastCommandedThrottle - MaxThrottleChangePerTick,
                    lastCommandedThrottle + MaxThrottleChangePerTick);
                lastCommandedThrottle = ctrl.mainThrottle;

                // Whenever the engine genuinely isn't firing this tick, regardless of phase, take
                // the opportunity to measure real drag instead of assuming it.
                if (ctrl.mainThrottle < 0.01f) UpdateDragEstimate();

                lastPhase = phase;
                phaseReadout = phase.ToString();
                UpdateRouteReadout();
                UpdateRollReadout();
                UpdateTargetReadout();
                LogTelemetry(ctrl.mainThrottle);
            }
            catch (Exception e)
            {
                // Unity swallows exceptions thrown from event callbacks and keeps calling this
                // every tick regardless -- without this catch, a bug here means the computer
                // silently stops commanding throttle/attitude at all (no engine, no steering)
                // with zero indication anything went wrong, forever, instead of failing loudly.
                Debug.LogException(e);
                ScreenMessages.PostScreenMessage(
                    $"Flight computer error, stopping: {e.GetType().Name}: {e.Message}",
                    8f, ScreenMessageStyle.UPPER_CENTER);
                StopComputer();
            }
        }

        private void LogTelemetry(float throttle)
        {
            Vector3d horizontalVelocity = Vector3d.Exclude(LocalRadial(), vessel.srf_velocity);

            double actualThrustKn;
            int enginesIgnited;
            SampleEngineOutput(out actualThrustKn, out enginesIgnited);

            logger.LogSample(new FlightSample
            {
                Ut = Planetarium.GetUniversalTime(),
                MissionTime = Planetarium.GetUniversalTime() - boostbackStartTime,
                Phase = phase.ToString(),
                Latitude = vessel.latitude,
                Longitude = vessel.longitude,
                Altitude = vessel.altitude,
                HeightFromTerrain = GroundRelativeHeight(),
                VerticalSpeed = vessel.verticalSpeed,
                HorizontalSpeed = horizontalVelocity.magnitude,
                SurfaceSpeed = vessel.srfSpeed,
                Throttle = throttle,
                CurrentMissDistance = HorizontalMissToTarget(vessel.GetWorldPos3D()).magnitude,
                PredictedMissDistance = HorizontalMissToTarget(PredictImpactPosition()).magnitude,
                AngularVelocity = vessel.angularVelocity.magnitude,
                DynamicPressureKpa = vessel.dynamicPressurekPa,
                MassTonnes = vessel.GetTotalMass(),
                GravityAccel = vessel.graviticAcceleration.magnitude,
                MaxThrustAccel = EstimateMaxThrustAccel(),
                RemainingBurnSeconds = remainingBurnSeconds,
                RequiredBurnSeconds = requiredBurnSeconds,
                RollAligning = rollAlignmentEngaged,
                RollErrorDegrees = rollErrorDegrees,
                RollSignedDegrees = rollSignedDegrees,
                RollFlipped = rollFlipped,
                RollFlipCount = rollFlipCount,
                RollCommandDegrees = rollCommandDegrees,
                ActualThrustKn = actualThrustKn,
                EnginesIgnited = enginesIgnited,
                IsActiveVessel = vessel.isActiveVessel,
                Packed = vessel.packed,
                Controllable = vessel.IsControllable,
                TargetSpeed = TrackedTargetVelocity().magnitude,
                ClosingSpeed = (vessel.srf_velocity - TrackedTargetVelocity()).magnitude,
                // Whether the vehicle is still flying is a fact the game already knows, and
                // recording it ends the guesswork over how a log finished. Without it a flight
                // that touched down and one whose log simply stopped are the same few numbers,
                // and the difference had to be inferred from height and descent rate.
                // CAPTURED is not one of KSP's situations, and it is the only outcome that
                // distinguishes a catch from a landing in the log -- which is what the review
                // tool grades on.
                Situation = captured ? "CAPTURED" : vessel.situation.ToString()
            });
        }

        private void RunBoostback(FlightCtrlState ctrl, bool enteringPhase)
        {
            if (enteringPhase)
            {
                bestBoostbackMiss = double.MaxValue;
                boostbackStage = BoostbackStage.Reorient;
            }

            Vector3d missHorizontal = HorizontalMissToTarget(PredictImpactPosition());
            double missDistance = missHorizontal.magnitude;

            // Already heading toward the target with no burn at all -- don't waste fuel.
            if (enteringPhase && missDistance <= BoostbackMissTolerance)
            {
                ctrl.mainThrottle = 0f;
                phase = Phase.Coast;
                return;
            }

            Vector3d velocity = vessel.srf_velocity;
            Vector3d horizontalVelocity = Vector3d.Exclude(LocalRadial(), velocity);

            // Boostback's real job is killing the ascent stage's horizontal velocity (the
            // "turn around and head back" maneuver), not nailing position precisely -- that's
            // the entry burn's and landing burn's job. Keeping the lateral bias small and
            // strictly perpendicular to retrograde (a tilt, not a blend) means the burn stays
            // mostly a velocity-cancel, instead of overshooting past zero velocity and
            // re-accelerating hard in a new direction just to chase the predicted miss number,
            // which wastes fuel and hands the rest of the descent a much faster entry.
            Vector3d retro = velocity.magnitude >= MinSteerableSpeed ? -velocity.normalized : Vector3d.zero;
            Vector3d tilt = retro.magnitude > 1e-6 ? SafeNormalized(Vector3d.Exclude(retro, missHorizontal)) : SafeNormalized(missHorizontal);
            Vector3d desiredBurnDirection = retro + BoostbackLateralGain * tilt;

            if (boostbackStage == BoostbackStage.Reorient)
            {
                // No thrust yet -- nothing to misdirect, and no thrust means velocity (and hence
                // retrograde) isn't being perturbed by the burn itself, so the target is stable
                // while the attitude catches up to it.
                if (desiredBurnDirection.magnitude > 1e-6) HoldDirection(desiredBurnDirection, enteringPhase);
                ctrl.mainThrottle = 0f;

                if (AngleBetweenDegrees(vessel.ReferenceTransform.up, desiredBurnDirection) <= BoostbackAlignmentToleranceDegrees)
                {
                    boostbackStage = BoostbackStage.Burn;
                    boostbackBurnDirection = SafeNormalized(desiredBurnDirection);
                    boostbackLastReaimMissDistance = missDistance;
                    boostbackBurnStartTime = Planetarium.GetUniversalTime();
                }
                return;
            }

            // --- Burn stage: hold the committed direction. Don't re-derive it from scratch every
            // tick (that's the feedback loop that caused the flipping); only nudge it, gradually,
            // once the live predicted miss has drifted far enough from where it was when this
            // direction was last set to actually be worth correcting. ---
            if (Math.Abs(missDistance - boostbackLastReaimMissDistance) > BoostbackReaimMissThresholdMeters)
            {
                boostbackBurnDirection = SafeNormalized(
                    boostbackBurnDirection * (1.0 - BoostbackReaimBlendFactor) +
                    desiredBurnDirection.normalized * BoostbackReaimBlendFactor);
                boostbackLastReaimMissDistance = missDistance;
            }

            if (boostbackBurnDirection.magnitude > 1e-6)
            {
                HoldDirection(boostbackBurnDirection, false);
            }
            ctrl.mainThrottle = 1f;

            if (missDistance < bestBoostbackMiss) bestBoostbackMiss = missDistance;

            // Measured from when burning actually started, not from phase entry -- Reorient now
            // takes a real, variable amount of time with zero throttle, and that time was
            // silently eating the entire "burn for at least MinBoostbackSeconds" floor before the
            // engine ever lit. Measured result: 2.8s of Reorient, then only 0.8s of actual burn
            // before exiting (velocity dropped under the cancelled threshold almost immediately
            // for a booster that separated at a lower speed than usual) -- nowhere near enough
            // time for even one gradual re-aim nudge to trigger, let alone matter.
            double elapsed = Planetarium.GetUniversalTime() - boostbackBurnStartTime;
            bool closeEnough = missDistance <= BoostbackMissTolerance;
            bool pastBestPoint = missDistance > bestBoostbackMiss + BoostbackOvershootTolerance;
            bool velocityCancelled = horizontalVelocity.magnitude <= BoostbackVelocityCancelledSpeed;
            bool minTimeElapsed = elapsed >= MinBoostbackSeconds;

            if ((minTimeElapsed && (closeEnough || pastBestPoint || velocityCancelled)) || elapsed >= MaxBoostbackSeconds)
            {
                ctrl.mainThrottle = 0f;
                phase = Phase.Coast;
            }
        }

        private void RunCoast(FlightCtrlState ctrl, bool enteringPhase)
        {
            Vector3d missHorizontal = HorizontalMissToTarget(PredictImpactPosition());

            if (missHorizontal.magnitude > CoastCorrectionMissThreshold)
            {
                Vector3d burnDirection = SafeNormalized(missHorizontal);
                if (burnDirection.magnitude > 1e-6) HoldDirection(burnDirection, enteringPhase);
                ctrl.mainThrottle = CoastCorrectionThrottle;
            }
            else
            {
                HoldRetrogradeOnly(enteringPhase);
                ctrl.mainThrottle = 0f;
            }

            double height = GroundRelativeHeight();
            bool descending = vessel.verticalSpeed < 0;
            bool dynamicPressureTrigger = vessel.dynamicPressurekPa >= EntryBurnTriggerDynamicPressureKpa;
            bool heightFallback = height <= CoastToEntryBurnHeight;

            if (descending && (dynamicPressureTrigger || heightFallback))
            {
                phase = Phase.EntryBurn;
            }
        }

        private void RunEntryBurn(FlightCtrlState ctrl, bool enteringPhase)
        {
            double height = GroundRelativeHeight();
            double maxThrustAccel = EstimateMaxThrustAccel();
            Vector3d gravity = vessel.graviticAcceleration;
            double maxDecel = Math.Max(maxThrustAccel - gravity.magnitude, 0.0);

            // Same always-on, never-deferred shape as the landing burn's vertical floor, but
            // targeting a safe speed to arrive at the landing-burn handoff height with, not zero
            // at the ground -- this is a deceleration burn, not the final commit.
            double remainingHeight = Math.Max(height - CoastHeightForLandingBurn, 0.0);
            double comfortDecel = maxDecel * EntryBurnDecelFraction;
            double allowedSpeedNow = -Math.Sqrt(EntryBurnHandoffSpeed * EntryBurnHandoffSpeed + 2.0 * comfortDecel * remainingHeight);
            double verticalAccelCmd = EntryBurnKp * (allowedSpeedNow - vessel.verticalSpeed);
            verticalAccelCmd = Math.Max(verticalAccelCmd, -gravity.magnitude);

            double thrustAccelNeeded = verticalAccelCmd + gravity.magnitude;
            ctrl.mainThrottle = maxThrustAccel > 0 ? Mathf.Clamp01((float)(thrustAccelNeeded / maxThrustAccel)) : 0f;

            // Direction: stay close to retrograde, only *tilting* (perpendicular bias, bounded by
            // EntryBurnTiltWeight) toward correcting course -- not turning to face the target.
            Vector3d velocity = vessel.srf_velocity;
            Vector3d retro = velocity.magnitude >= MinSteerableSpeed ? -velocity.normalized : Vector3d.zero;

            // Tilting off retrograde only buys anything while the engine is actually pushing.
            // With no thrust, a held tilt does nothing but present an angle of attack to the
            // airstream -- aerodynamics then nudge the trajectory in whatever direction that
            // tilt happens to be facing, which is just as likely to push it away from the pad as
            // toward it, and isn't accounted for in the impact prediction at all. Hold pure
            // retrograde whenever there's no real thrust to vector.
            Vector3d burnDirection = retro;
            if (ctrl.mainThrottle >= 0.01f)
            {
                Vector3d missHorizontal = HorizontalMissToTarget(PredictImpactPosition());
                Vector3d tilt = retro.magnitude > 1e-6 ? SafeNormalized(Vector3d.Exclude(retro, missHorizontal)) : SafeNormalized(missHorizontal);
                burnDirection = retro + EntryBurnTiltWeight * tilt;
            }

            if (burnDirection.magnitude > 1e-6) HoldDirection(burnDirection, enteringPhase);

            if (height <= CoastHeightForLandingBurn && vessel.verticalSpeed < 0)
            {
                phase = NextDescentPhase();
            }
        }

        private void RunLandingBurn(FlightCtrlState ctrl, bool enteringPhase)
        {
            // Landing legs are for landing. Putting them out on the way into a set of closing
            // arms is at best untidy and at worst what fouls the catch.
            if (enteringPhase && !TargetIsElevated()) vessel.ActionGroups.SetGroup(KSPActionGroup.Gear, true);

            double height = BrakingHeight();
            double maxThrustAccel = EstimateMaxThrustAccel();
            Vector3d gravity = vessel.graviticAcceleration;
            Vector3d radial = LocalRadial();

            // --- Vertical: a real suicide burn, always on, never deferred. ---
            // Previously: a target descent-speed curve (-sqrt(2*comfortDecel*height)) chased by
            // a P-term. That curve is *more* permissive (allows higher speed at a given height)
            // the *larger* comfortDecel is, since a bigger reserved margin means it trusts itself
            // to brake harder later -- raising the fraction made it wait longer, not less.
            // Worse, the curve's slope diverges as height->0, so a finite-gain P-controller
            // chasing it falls further behind the closer it gets, with less room left to recover.
            // Measured result: throttle sat at exactly 0.00 for 14 seconds and 2400m of freefall,
            // only reaching full throttle at 145m -- already too late by then.
            // Instead, compute the deceleration actually required, right now, to reach v=0 at
            // h=0 from the *current* state (v^2 = 2*a*h), recomputed fresh every tick. This has
            // no lag to fall behind on: if last tick undershot, this tick's v and h already
            // reflect that, so the required number is automatically higher -- it's the curve
            // and the controller collapsed into one self-correcting calculation.
            Vector3d rHoriz = HorizontalMissToTarget(vessel.GetWorldPos3D());
            Vector3d vHoriz = Vector3d.Exclude(radial, vessel.srf_velocity);

            double verticalAccelCmd;
            if (height <= HoverZoneHeight && rHoriz.magnitude > HoverPositionTolerance)
            {
                // Still meaningfully off-target this close to the ground -- don't rush to stop,
                // hold a steady gentle descent instead so there's time to finish centering.
                verticalAccelCmd = LandingVerticalKp * (HoverDescentSpeed - vessel.verticalSpeed);
            }
            else
            {
                double requiredDecel = vessel.verticalSpeed < 0
                    ? (vessel.verticalSpeed * vessel.verticalSpeed) / (2.0 * Math.Max(height, 0.01))
                    : 0.0;
                // A small margin, not a large reserved fraction: covers tilt cosine loss, throttle
                // rate limiting, and engine response lag, without reintroducing a wide "it's fine
                // to coast" envelope.
                verticalAccelCmd = requiredDecel * LandingBurnDecelSafetyMargin;
            }

            verticalAccelCmd = Math.Max(verticalAccelCmd, -gravity.magnitude);

            // verticalThrustAccel is exactly radial*(verticalAccelCmd + g) -- always >= 0, i.e.
            // always points away from the ground, by construction (never needs a safety clamp).
            Vector3d verticalThrustAccel = radial * verticalAccelCmd - gravity;

            // --- Lateral: Zero-Effort-Miss/Zero-Effort-Velocity, restricted to the horizontal
            // plane only (gravity has no horizontal component, so it naturally drops out of
            // zem/zev here -- no vertical safety implications, just precision steering). This is
            // the fine touchdown-point correction; the coarse work already happened in boostback
            // and the entry burn. ---
            // The textbook a = -(6/T^2)(r + v*T) + (2/T)*v assumes r points FROM target TO
            // vehicle (vehicle's position relative to target). rHoriz here is the opposite sign
            // (HorizontalMissToTarget points FROM vehicle TO target, matching its use everywhere
            // else as a "tilt toward target" vector) -- substituting r = -rHoriz into that
            // formula gives the signs below. Getting this backwards doesn't just misbehave, it
            // actively accelerates away from the target, harder the faster it's already closing.
            double timeToGo = Math.Max(EstimateTimeToImpact(), MinTimeToGo);
            Vector3d zemHoriz = rHoriz - vHoriz * timeToGo;
            Vector3d lateralThrustAccel = (6.0 / (timeToGo * timeToGo)) * zemHoriz + (2.0 / timeToGo) * vHoriz;

            // Steer by *tilting* off the vertical floor's own thrust axis, bounded to a fixed
            // maximum angle -- the same shape Boostback/EntryBurn already use, not a vector-sum-
            // then-clip-to-leftover-budget. The old leftover-budget approach let lateral claim
            // *all* of maxThrustAccel whenever the vertical floor happened to want near-zero
            // thrust (e.g. still comfortably ahead of the glideslope, nothing to brake yet) --
            // which is exactly when it would swing the whole vehicle to a near-90-degree flat
            // burn. A real, larger, slower-rotating booster can't survive that without flipping.
            // Bounding the angle directly, and scaling throttle to still hit the intended vertical
            // decel through that tilt, keeps the lean physically bounded no matter how much
            // lateral correction ZEM/ZEV would otherwise ask for.
            double qSafeFraction = height <= FinalApproachHeight
                ? 1.0
                : Math.Max(0.0, 1.0 - vessel.dynamicPressurekPa / MaxSafeDynamicPressureKpa);

            Vector3d primaryDirection = verticalThrustAccel.magnitude > 1e-3 ? verticalThrustAccel.normalized : radial;
            Vector3d lateralDirection = SafeNormalized(Vector3d.Exclude(primaryDirection, lateralThrustAccel));
            double maxTiltWeight = Math.Tan(LandingBurnMaxTiltDegrees * Math.PI / 180.0) * qSafeFraction;
            double desiredTiltWeight = maxThrustAccel > 0 ? lateralThrustAccel.magnitude / maxThrustAccel : 0.0;
            double tiltWeight = Math.Min(desiredTiltWeight, maxTiltWeight);

            Vector3d burnDirection = primaryDirection + tiltWeight * lateralDirection;
            double requiredAccelMagnitude = verticalThrustAccel.magnitude * Math.Sqrt(1.0 + tiltWeight * tiltWeight);

            if (requiredAccelMagnitude > 1e-3 && maxThrustAccel > 0 && burnDirection.magnitude > 1e-6)
            {
                HoldDirection(burnDirection, enteringPhase);
                ctrl.mainThrottle = Mathf.Clamp01((float)(requiredAccelMagnitude / maxThrustAccel));
            }
            else
            {
                ctrl.mainThrottle = 0f;
            }

            double descentSpeed = -vessel.verticalSpeed;
            if (vessel.LandedOrSplashed)
            {
                phase = Phase.Touchdown;
            }
            else if (TargetIsElevated())
            {
                // Arriving at a catch point is not touching down, and it cannot be tested for
                // the same way. On the ground the vehicle is already stopped when it gets
                // there, because the ground stopped it. At a catch point nothing does but the
                // hold -- so requiring touchdown speed before handing over to the hold waits
                // for the one thing only the hold can bring about, and the vehicle sails
                // through the arms at a few metres a second with the braking law still flying
                // it down to a point it has already passed. Hand over on arrival instead and
                // let the hold kill the rest.
                if (height <= CaptureHandoverHeight) phase = Phase.Capture;
            }
            else if (height <= TouchdownHeight && descentSpeed <= TouchdownVerticalSpeed)
            {
                phase = Phase.Touchdown;
            }
        }

        // Waiting in the arms. Holds position at the catch point and does nothing else: the
        // flight ends when the grapple welds the vehicle to whatever caught it, which arrives
        // as a coupling event and stops the computer from there.
        private void RunCapture(FlightCtrlState ctrl, bool enteringPhase)
        {
            if (enteringPhase)
            {
                ScreenMessages.PostScreenMessage(
                    "BLC: holding at the catch point. Waiting for capture.",
                    8f, ScreenMessageStyle.UPPER_CENTER);
            }

            double distanceToPoint = HoldStationAt(TargetWorldPosition(), targetAltitude,
                TrackedTargetVelocity(), ctrl, enteringPhase);

            // Once settled, stay settled. Arms take a second or two to swing, and a booster
            // that drifts 3 m during the swing has not stopped being the thing they were sent
            // to close on -- dropping the flag mid-motion would strand a half-closed arm.
            // Settled means still *relative to the thing catching it*, not still over the
            // ground. A booster parked three metres above a barge making eight metres a second
            // is holding perfectly as far as the arms are concerned, and judging it by absolute
            // speed would leave it flagged as manoeuvring for the whole catch -- so the arms,
            // which wait on this flag, would never close.
            double settleSpeed = (vessel.srf_velocity - TrackedTargetVelocity()).magnitude;

            if (!captureHoldSettled
                && distanceToPoint <= CaptureSettledDistance
                && settleSpeed <= CaptureSettledSpeed)
            {
                captureHoldSettled = true;
                ScreenMessages.PostScreenMessage(
                    "BLC: parked at the catch point.", 8f, ScreenMessageStyle.UPPER_CENTER);
            }

            // Resting on the arms is a catch, whether or not anything welded.
            //
            // The grapple coupling is the clean ending, but it is not the only one: a booster
            // can come to rest on structure with no capture at all, and then this phase holds
            // it there under power for as long as the tanks last. The last flight did exactly
            // that -- stopped dead, 0.1 m from the point, roll error down to 0.0 degrees,
            // sitting on the arms at 28% throttle with nothing left to do. Something is holding
            // the vehicle up; it does not need the engines to.
            //
            // Deliberately not a touchdown: touchdown means the ground. This is the same
            // ending the coupling takes, reached by the vehicle noticing it is supported.
            if (captureHoldSettled && vessel.LandedOrSplashed)
            {
                captureSupportedFor += TimeWarp.fixedDeltaTime;

                if (captureSupportedFor >= CaptureSupportedSeconds)
                {
                    ctrl.mainThrottle = 0f;

                    try { LogTelemetry(0f); }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[BLC] Could not log the resting sample: " + e.Message);
                    }

                    ScreenMessages.PostScreenMessage(
                        "BLC: resting on the catch structure. Engines off, releasing control.",
                        8f, ScreenMessageStyle.UPPER_CENTER);
                    StopComputer(true);
                    return;
                }
            }

            // Hovering is not free, and unlike every other phase this one has no natural end.
            // Saying so once gives the player somewhere to go before the tanks decide for them.
            if (!captureHoldPropellantWarned
                && remainingBurnSeconds < CaptureHoldPropellantWarningSeconds)
            {
                captureHoldPropellantWarned = true;
                ScreenMessages.PostScreenMessage(
                    $"BLC: {remainingBurnSeconds:F0}s of burn left while holding for capture.",
                    10f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        // Flies the route: to each gate in turn, holding station at any hold point, then hands
        // the final descent to the landing burn.
        //
        // The vertical law commands an *altitude* rather than a braking profile, which is the
        // difference between an approach and a descent: a vehicle on an approach may need to
        // climb, and at a hold point needs to stay exactly where it is for as long as it is
        // told to. That is also what makes a hold worth having -- a booster that can wait for
        // the arms turns a split-second rendezvous into a handshake with slack in it, at the
        // cost of the propellant to hover.
        private void RunApproach(FlightCtrlState ctrl, bool enteringPhase)
        {
            if (!ResolveActiveWaypoint())
            {
                // Nothing to fly to. Falling through to the landing burn is the safe failure:
                // it aims at the destination coordinates, which are always populated.
                phase = Phase.LandingBurn;
                return;
            }

            Vector3d waypointPosition = activeWaypoint.WorldPosition(vessel.mainBody);
            double distance = HoldStationAt(waypointPosition, activeWaypoint.Altitude,
                TrackedTargetVelocity(), ctrl, enteringPhase);

            WarnIfApproachUnarrestable(activeWaypoint.Altitude - vessel.altitude,
                EstimateMaxThrustAccel(), vessel.graviticAcceleration.magnitude);
            AdvanceRouteIfArrived(distance);
        }

        // Flies to a point and stays there. Shared by the approach, which uses it to thread
        // gates and sit at holds, and by the capture hold, which uses it to wait in the arms.
        // One control law rather than two, because two copies of a hover controller drift
        // apart the moment either is tuned.
        private double HoldStationAt(Vector3d pointPosition, double pointAltitude,
            Vector3d pointVelocity, FlightCtrlState ctrl, bool enteringPhase)
        {
            Vector3d waypointPosition = pointPosition;
            Vector3d vesselPosition = vessel.GetWorldPos3D();
            Vector3d radial = LocalRadial();
            Vector3d gravity = vessel.graviticAcceleration;
            double maxThrustAccel = EstimateMaxThrustAccel();

            Vector3d offset = waypointPosition - vesselPosition;
            Vector3d lateralOffset = Vector3d.Exclude(radial, offset);
            Vector3d lateralVelocity = Vector3d.Exclude(radial, vessel.srf_velocity);
            double altitudeError = pointAltitude - vessel.altitude;

            // The point's own motion, split the same way. Holding station over something that
            // is itself moving means matching its velocity and closing the remaining offset on
            // top of that -- not flying at where it is, which is a tail chase that settles at
            // a standing error of the target's speed divided by the position gain. At the
            // gains here that is eight metres for every metre per second the deck is making.
            Vector3d pointLateralVelocity = Vector3d.Exclude(radial, pointVelocity);
            double pointVerticalSpeed = Vector3d.Dot(pointVelocity, radial);

            // --- Vertical: command a rate toward the waypoint's altitude, then an acceleration
            // toward that rate. Clamped, because an unclamped proportional term a kilometre
            // below a gate asks for a climb rate no booster should be making that close in.
            double desiredVerticalSpeed = Clamp(ApproachAltitudeKp * altitudeError,
                -ApproachMaxDescentSpeed, ApproachMaxClimbSpeed);

            // Descending, cap the rate at what this vehicle can still arrest before the
            // waypoint (v^2 = 2*a*h, on the thrust left over after holding itself up). Without
            // this the proportional term alone is safe but wasteful: it saturates the throttle
            // the moment the vehicle is a few m/s fast, which from kilometres up means braking
            // to a crawl far too early and paying for the whole descent in propellant. With it,
            // the vehicle comes down as fast as it can still stop.
            if (altitudeError < 0.0)
            {
                double availableDecel = Math.Max(maxThrustAccel - gravity.magnitude, 0.1);
                double arrestable = Math.Sqrt(2.0 * availableDecel * (-altitudeError)
                    / LandingBurnDecelSafetyMargin);
                desiredVerticalSpeed = Math.Max(desiredVerticalSpeed, -arrestable);
            }
            // Ride the deck's heave. Added after the arrest limit rather than before it: the
            // limit is about what this vehicle can stop from, which is a fact about the
            // vehicle, while matching a rising or falling point is a fact about the point.
            desiredVerticalSpeed += pointVerticalSpeed;

            double verticalAccelCmd = ApproachVerticalKp * (desiredVerticalSpeed - vessel.verticalSpeed);

            // Never command downward thrust: the floor is free fall.
            verticalAccelCmd = Math.Max(verticalAccelCmd, -gravity.magnitude);
            Vector3d verticalThrustAccel = radial * verticalAccelCmd - gravity;

            // --- Lateral: position and velocity, with the closing speed capped so the vehicle
            // does not arrive at a gate faster than it can stop. A hold point reached at 80 m/s
            // is a hold point flown straight through.
            Vector3d desiredLateralVelocity = lateralOffset * ApproachLateralKp;
            double desiredSpeed = desiredLateralVelocity.magnitude;
            if (desiredSpeed > ApproachMaxApproachSpeed)
            {
                desiredLateralVelocity *= ApproachMaxApproachSpeed / desiredSpeed;
            }

            // The cap is on the closing rate, so the point's own velocity is added after it.
            // Capping the sum would tell a vehicle chasing a barge already making way that it
            // may not close at all, and the faster the barge the less it would be allowed to
            // catch up -- the opposite of what the limit is for.
            desiredLateralVelocity += pointLateralVelocity;

            Vector3d lateralThrustAccel = (desiredLateralVelocity - lateralVelocity) * ApproachLateralKd;

            // --- Combine by tilting off the vertical axis, bounded, as every other powered
            // phase here does. Same reason as the landing burn: a vector sum lets lateral claim
            // the whole thrust budget whenever vertical happens to want little, which swings the
            // vehicle flat at exactly the wrong moment.
            Vector3d primaryDirection = verticalThrustAccel.magnitude > 1e-3
                ? verticalThrustAccel.normalized
                : radial;
            Vector3d lateralDirection = SafeNormalized(Vector3d.Exclude(primaryDirection, lateralThrustAccel));

            double maxTiltWeight = Math.Tan(ApproachMaxTiltDegrees * Math.PI / 180.0);
            double desiredTiltWeight = maxThrustAccel > 0 ? lateralThrustAccel.magnitude / maxThrustAccel : 0.0;
            double tiltWeight = Math.Min(desiredTiltWeight, maxTiltWeight);

            Vector3d burnDirection = primaryDirection + tiltWeight * lateralDirection;
            double requiredAccelMagnitude = verticalThrustAccel.magnitude * Math.Sqrt(1.0 + tiltWeight * tiltWeight);

            if (requiredAccelMagnitude > 1e-3 && maxThrustAccel > 0 && burnDirection.magnitude > 1e-6)
            {
                HoldDirection(burnDirection, enteringPhase);
                ctrl.mainThrottle = Mathf.Clamp01((float)(requiredAccelMagnitude / maxThrustAccel));
            }
            else
            {
                HoldDirection(radial, enteringPhase);
                ctrl.mainThrottle = 0f;
            }

            return offset.magnitude;
        }

        // A gated approach asks the vehicle to stop in mid-air, which a booster with barely
        // more thrust than weight cannot do from a fast descent however well it is flown.
        // Simulation puts the floor near TWR 1.8 for a handoff at 2800 m and -200 m/s.
        //
        // This warns rather than acts. Changing the descent law out from under a vehicle that
        // is already committed is its own hazard, and the one time it would matter most is the
        // time it is least tested -- so the same line as the propellant guard is taken: say so
        // loudly, once, and leave the decision with the player until this has flown.
        private void WarnIfApproachUnarrestable(double altitudeError, double maxThrustAccel,
            double gravityMagnitude)
        {
            if (approachFeasibilityWarned) return;
            if (altitudeError >= 0.0 || vessel.verticalSpeed >= 0.0) return;

            double availableDecel = maxThrustAccel - gravityMagnitude;
            if (availableDecel <= 0.0)
            {
                approachFeasibilityWarned = true;
                ScreenMessages.PostScreenMessage(
                    "BLC: cannot hover -- thrust is below weight. The approach will not stop.",
                    10f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            double arrestable = Math.Sqrt(2.0 * availableDecel * (-altitudeError));
            if (-vessel.verticalSpeed <= arrestable) return;

            approachFeasibilityWarned = true;
            ScreenMessages.PostScreenMessage(
                $"BLC: descending at {-vessel.verticalSpeed:F0} m/s with only {arrestable:F0} m/s "
                + "arrestable before the waypoint -- the approach cannot be flown as planned.",
                10f, ScreenMessageStyle.UPPER_CENTER);
        }

        // Decides when this leg is done. A gate is a doorway -- being near it is passing
        // through it. A hold is a destination, so it wants a tighter radius and then a wait.
        private void AdvanceRouteIfArrived(double distance)
        {
            if (activeWaypoint.Role == MarkerRole.Hold)
            {
                if (distance > HoldCaptureRadius) return;

                double now = Planetarium.GetUniversalTime();
                if (holdStartedAt < 0.0)
                {
                    holdStartedAt = now;
                    EngageRollAlignment();
                    string until = activeWaypoint.WaitForRelease
                        ? "until released"
                        : $"{activeWaypoint.HoldSeconds:F0}s";
                    ScreenMessages.PostScreenMessage(
                        $"BLC holding at {activeWaypoint.PointName} ({until}).",
                        5f, ScreenMessageStyle.UPPER_CENTER);
                }

                // A hold set to wait for release does exactly that, for as long as it takes.
                // Only an explicit clearance ends it -- a timer would turn the handshake back
                // into the schedule it exists to replace.
                if (!holdReleased)
                {
                    if (activeWaypoint.WaitForRelease) return;
                    if (now - holdStartedAt < activeWaypoint.HoldSeconds) return;
                }

                ScreenMessages.PostScreenMessage(
                    holdReleased
                        ? $"BLC released from {activeWaypoint.PointName}, continuing."
                        : $"BLC hold complete at {activeWaypoint.PointName}, continuing.",
                    5f, ScreenMessageStyle.UPPER_CENTER);

                AdvanceRoute();
                return;
            }

            if (distance <= GateCaptureRadius) AdvanceRoute();
        }

        private void AdvanceRoute()
        {
            routeIndex++;
            holdStartedAt = -1.0;
            holdReleased = false;

            if (!HasPendingWaypoints)
            {
                // A vehicle with no hold point still has to arrive clocked, so the final burn
                // engages alignment too. A hold is the better place for it -- stationary, with
                // time in hand -- but it must not be the only one.
                EngageRollAlignment();
                phase = Phase.LandingBurn;
            }
        }

        // Checks, at the moment a target is armed, that the catch being asked for is
        // geometrically possible -- while there is still time to do something about it.
        //
        // This cannot happen in the editor, where it would be most useful: the two craft are
        // never in the editor together, so neither one can measure itself against the other.
        // Arming is the first moment both halves exist, and it is still well before the
        // approach starts.
        //
        // Both of these are silent otherwise: a vehicle with no interface points says nothing.
        private void ReportCatchGeometry(LandingPoint destination, Vessel owner)
        {
            if (destination.Role != MarkerRole.Catch) return;

            LandingPointCatalog.GroupForVessel(owner, MarkerRole.Interface, destination.PointNumber, targetInterface);
            if (targetInterface.Count == 0) return;

            Vector3d targetCentroid, targetLine, ownCentroid, ownLine;
            double targetSpacing, ownSpacing;
            if (!LandingPointCatalog.TryGroupGeometry(targetInterface, vessel.mainBody,
                    out targetCentroid, out targetLine, out targetSpacing)) return;

            // Does the catch point actually sit between the arms? This is the mistake that
            // stays invisible until a booster hovers politely beside the structure instead of
            // inside it.
            Vector3d radial = (targetCentroid - vessel.mainBody.position).normalized;
            double offset = Vector3d.Exclude(radial, destination.WorldPosition(vessel.mainBody) - targetCentroid).magnitude;
            if (offset > CatchPointInterfaceOffsetWarning)
            {
                ScreenMessages.PostScreenMessage(
                    $"BLC: {destination.PointName} sits {offset:F1} m from the centre of "
                    + $"Interface {destination.PointNumber}. The vehicle will be placed outside the arms.",
                    10f, ScreenMessageStyle.UPPER_CENTER);
            }

            if (targetInterface.Count < 2) return;
            if (!ResolveOwnInterfaceGroup())
            {
                ScreenMessages.PostScreenMessage(
                    $"BLC: {owner.vesselName} offers Interface {destination.PointNumber}, but this "
                    + "vehicle has no matching interface pair -- it will arrive at an arbitrary roll.",
                    10f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            if (!LandingPointCatalog.TryGroupGeometry(ownInterface, vessel.mainBody,
                    out ownCentroid, out ownLine, out ownSpacing)) return;

            // Spacings that disagree cannot mate however well the vehicle is flown, and no
            // amount of flight testing will reveal why. A single point could never report this.
            double mismatch = Math.Abs(ownSpacing - targetSpacing);
            double allowed = Math.Max(InterfaceSpacingAbsoluteTolerance,
                InterfaceSpacingRelativeTolerance * Math.Max(ownSpacing, targetSpacing));

            if (mismatch > allowed)
            {
                ScreenMessages.PostScreenMessage(
                    $"BLC: this vehicle's interface points are {ownSpacing:F2} m apart; "
                    + $"{owner.vesselName} Interface {destination.PointNumber} is {targetSpacing:F2} m. "
                    + "These cannot mate.",
                    12f, ScreenMessageStyle.UPPER_CENTER);
            }
            else
            {
                ScreenMessages.PostScreenMessage(
                    $"BLC: interface geometry matches ({ownSpacing:F2} m).",
                    5f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        private void EngageRollAlignment()
        {
            if (rollAlignmentEngaged) return;
            rollAlignmentEngaged = true;

            Quaternion unused;
            if (TryBuildRollAlignedRotation(LocalRadial(), out unused))
            {
                ScreenMessages.PostScreenMessage(
                    $"BLC aligning to Interface {targetPointNumber} ({rollErrorDegrees:F0} deg to turn).",
                    6f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        // Whether the vehicle is parked at its catch point waiting to be grabbed.
        //
        // This is what a tower arm actually wants to know, and the reason it is worth asking
        // rather than timing: every distance or time threshold a player can set has to be
        // guessed against a descent whose last seconds vary with mass, throttle and wind, and
        // guessing it early closes the arms into the booster's path. Waiting for the vehicle
        // to say it has stopped cannot be early, because there is nothing left to be early for.
        public bool IsWaitingToBeCaught
        {
            get { return phase == Phase.Capture && captureHoldSettled; }
        }

        // Lets a hold end early. Exposed as a method as well as a button so ground equipment
        // can clear a booster to continue once it is actually ready for it -- the handshake
        // the hold exists to make possible.
        public void ReleaseHold()
        {
            holdReleased = true;
        }

        [KSPEvent(guiActive = true, guiName = "BLC Release Hold")]
        public void ReleaseHoldEvent()
        {
            if (phase != Phase.Approach || holdStartedAt < 0.0)
            {
                ScreenMessages.PostScreenMessage("BLC: not holding.", 4f, ScreenMessageStyle.UPPER_CENTER);
                return;
            }

            ReleaseHold();
        }

        private bool ResolveActiveWaypoint()
        {
            EnsureRouteParsed();

            if (routeIndex < 0 || routeIndex >= route.Count) return false;

            Vessel owner = FindTargetVessel();
            if (owner == null) return false;

            LandingPointCatalog.ForVessel(owner, markerScratch);
            string wanted = route[routeIndex];

            for (int i = 0; i < markerScratch.Count; i++)
            {
                if (markerScratch[i].PointName != wanted) continue;
                activeWaypoint = markerScratch[i];
                return true;
            }

            return false;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private void RunTouchdown(FlightCtrlState ctrl)
        {
            // Zeroing ctrl only zeroes this tick's command, and the module stops being asked
            // after StopComputer detaches -- so on its own that leaves the last throttle the
            // vessel was given standing on a vehicle that has just landed.
            ctrl.mainThrottle = 0f;
            StopComputer(true);
        }

        // How far there is left to stop in.
        //
        // This used to be the height above the terrain, which is right for a pad and wrong for
        // everything this project now exists to do. The suicide-burn solver reaches zero speed
        // at the bottom of whatever height it is given, so against terrain it will always fly
        // *through* a catch point several metres up and keep going. Flight 20261222_184741 is
        // exactly that: 10.9 m/s at 7.7 m with the throttle at 0.54, perfectly on profile to
        // stop at ground level, straight into arms that were already closed.
        //
        // Taking whichever of the two comes first keeps a pad landing identical -- there the
        // target sits on the terrain and the two agree -- while letting the vehicle stop in
        // mid-air where it has been asked to.
        private double BrakingHeight()
        {
            double aboveGround = GroundRelativeHeight();
            double aboveTarget = vessel.altitude - targetAltitude;
            return Math.Max(0.0, Math.Min(aboveGround, aboveTarget));
        }

        // Whether the target is a place to stop in the air rather than ground to settle onto.
        private bool TargetIsElevated()
        {
            return targetAltitude - SurfaceAltitudeAt(targetLatitude, targetLongitude)
                > ElevatedTargetThreshold;
        }

        private Vector3d TargetWorldPosition()
        {
            return vessel.mainBody.GetWorldSurfacePosition(targetLatitude, targetLongitude, targetAltitude);
        }

        private Vector3d LocalRadial()
        {
            return (vessel.GetWorldPos3D() - vessel.mainBody.position).normalized;
        }

        private Vector3d HorizontalMissToTarget(Vector3d fromWorldPos)
        {
            return Vector3d.Exclude(LocalRadial(), TargetWorldPosition() - fromWorldPos);
        }

        // Time to fall (free-fall, no thrust/drag) from current altitude to target altitude.
        // Used both for impact-point prediction and as the guidance time-to-go estimate.
        private double EstimateTimeToImpact()
        {
            double g = vessel.graviticAcceleration.magnitude;
            double deltaH = vessel.altitude - targetAltitude;
            if (g <= 0 || deltaH <= 0) return 0.0;

            double verticalSpeed = vessel.verticalSpeed;
            double discriminant = verticalSpeed * verticalSpeed + 2.0 * g * deltaH;
            return (verticalSpeed + Math.Sqrt(discriminant)) / g;
        }

        // Predicted impact point: free-fall vertically (no thrust/drag modeled there), but the
        // horizontal component bleeds off at estimatedHorizontalDragDecel -- a continuously
        // *measured* rate (see UpdateDragEstimate), not an assumed constant, so this prediction
        // self-corrects to whatever this vehicle's actual drag is instead of needing a guessed
        // overshoot margin tuned per craft.
        private Vector3d PredictImpactPosition()
        {
            double timeToImpact = EstimateTimeToImpact();
            if (timeToImpact <= 0) return vessel.GetWorldPos3D();

            Vector3d horizontalVelocity = Vector3d.Exclude(LocalRadial(), vessel.srf_velocity);
            double speed = horizontalVelocity.magnitude;
            if (speed < 1e-6) return vessel.GetWorldPos3D();

            double dragDecel = CurrentHorizontalDragDecel();
            double stopTime = dragDecel > 1e-6 ? speed / dragDecel : double.MaxValue;
            double effectiveTime = Math.Min(timeToImpact, stopTime);
            double distance = speed * effectiveTime - 0.5 * dragDecel * effectiveTime * effectiveTime;

            return vessel.GetWorldPos3D() + horizontalVelocity.normalized * distance;
        }

        // Drag deceleration for the conditions the vehicle is in right now. Calibrating on an
        // effective area and re-evaluating against live q keeps the prediction tracking through
        // a powered descent, where the direct measurement is unavailable and the last clean
        // reading -- taken higher up, in thinner air -- would otherwise be held long past the
        // point where it described anything. Falls back to the raw measurement before the first
        // calibration lands.
        private double CurrentHorizontalDragDecel()
        {
            if (estimatedDragArea <= 0.0) return estimatedHorizontalDragDecel;

            double massTonnes = vessel.GetTotalMass();
            if (massTonnes <= 0.0) return estimatedHorizontalDragDecel;

            return estimatedDragArea * vessel.dynamicPressurekPa / massTonnes;
        }

        // Measures horizontal drag deceleration directly from observed flight whenever the
        // engine isn't firing (so thrust can't be mistaken for drag) -- this is the "keep
        // rechecking instead of committing to a number it thinks will work" mechanism: every
        // unpowered tick is a fresh data point that corrects the impact predictor used by
        // boostback's and the entry burn's targeting.
        private void UpdateDragEstimate()
        {
            double ut = Planetarium.GetUniversalTime();
            double horizontalSpeed = Vector3d.Exclude(LocalRadial(), vessel.srf_velocity).magnitude;

            if (lastUtForDrag > 0)
            {
                double dt = ut - lastUtForDrag;
                if (dt > 1e-3 && dt <= MaxDragSampleIntervalSeconds)
                {
                    double decelObserved = (lastHorizontalSpeedForDrag - horizontalSpeed) / dt;
                    if (decelObserved > 0)
                    {
                        estimatedHorizontalDragDecel = estimatedHorizontalDragDecel * (1.0 - DragEstimateFilterAlpha)
                            + decelObserved * DragEstimateFilterAlpha;

                        // q*area/mass has units of acceleration with q in kPa and mass in
                        // tonnes, so the same arithmetic inverts to an area and back again.
                        double q = vessel.dynamicPressurekPa;
                        double massTonnes = vessel.GetTotalMass();
                        if (q >= MinQForDragCalibrationKpa && massTonnes > 0.0)
                        {
                            double areaObserved = decelObserved * massTonnes / q;
                            estimatedDragArea = estimatedDragArea <= 0.0
                                ? areaObserved
                                : estimatedDragArea * (1.0 - DragEstimateFilterAlpha)
                                    + areaObserved * DragEstimateFilterAlpha;
                        }
                    }
                }
            }

            lastHorizontalSpeedForDrag = horizontalSpeed;
            lastUtForDrag = ut;
        }

        // heightFromTerrain is distance to the terrain *mesh*, which over ocean means the
        // seafloor, not the water surface -- it can read hundreds of meters when the vessel
        // is actually seconds from splashing down. Taking the min against sea-level altitude
        // (the water surface) fixes that without breaking the over-land case, where terrain
        // is at/above sea level and heightFromTerrain is already the smaller, correct value.
        private double GroundRelativeHeight()
        {
            return vessel.heightFromTerrain >= 0
                ? Math.Min(vessel.heightFromTerrain, vessel.altitude)
                : vessel.altitude;
        }

        // An engine that has run its tanks dry still reports its full maxThrust -- that number
        // describes the hardware, not whether there is anything left to burn. Selecting on
        // EngineIgnited alone therefore credited the vehicle with thrust it could not produce,
        // and every consumer of EstimateMaxThrustAccel() inherited the lie: the suicide-burn
        // solver divided a required deceleration by an authority that did not exist and
        // commanded a throttle that moved nothing. Flight 20260624_155709 is that failure in
        // full -- mass frozen at the 6.375t dry figure from T+2.4s while commanded throttle
        // climbed 0.12 -> 0.94 and vertical speed ran -5 -> -28 m/s into the ground.
        // flameout is the engine's own report that it is starved, so excluding those engines
        // makes the estimate describe thrust actually available this tick. With every engine
        // dry the estimate goes to zero, and the phases' existing "maxThrustAccel > 0" guards
        // stop commanding a throttle that cannot be honoured.
        // Five callers want this list each tick. FindPartModulesImplementing walks every part
        // and every module on it and hands back a fresh list each time, so it is gathered once
        // per tick and shared -- the engine set cannot change between callers within one tick.
        private List<ModuleEngines> ActiveEngines()
        {
            double ut = Planetarium.GetUniversalTime();
            if (ut == activeEnginesUt) return activeEngines;

            activeEngines.Clear();
            var parts = vessel.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                var modules = parts[i].Modules;
                for (int j = 0; j < modules.Count; j++)
                {
                    var engine = modules[j] as ModuleEngines;
                    if (engine != null && engine.EngineIgnited && !engine.flameout && engine.maxThrust > 0f)
                        activeEngines.Add(engine);
                }
            }

            activeEnginesUt = ut;
            return activeEngines;
        }

        // Engine output, from a raw walk of every engine on the vessel.
        //
        // Separate from ActiveEngines() on purpose: that list exists to answer "what can I
        // steer with" and filters accordingly. This one exists to answer "did anything
        // happen", and for that an engine that is lit but flamed out has to be visible.
        private void SampleEngineOutput(out double thrustKn, out int ignited)
        {
            thrustKn = 0.0;
            ignited = 0;

            var parts = vessel.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                var modules = parts[i].Modules;
                for (int j = 0; j < modules.Count; j++)
                {
                    var engine = modules[j] as ModuleEngines;
                    if (engine == null) continue;

                    thrustKn += engine.finalThrust;
                    if (engine.EngineIgnited) ignited++;
                }
            }
        }

        private double EstimateMaxThrustAccel()
        {
            var engines = ActiveEngines();
            double maxThrustKn = 0.0;
            for (int i = 0; i < engines.Count; i++)
                maxThrustKn += engines[i].maxThrust * (engines[i].thrustPercentage / 100f);

            float massTonnes = vessel.GetTotalMass();
            return massTonnes > 0f ? maxThrustKn / massTonnes : 0.0;
        }

        // Excluding flamed-out engines keeps the computer honest, but only once the tanks are
        // already empty -- by then the vehicle is seconds from the ground with nothing left to
        // stop it. This is the predictive half: how long the engines could keep firing at full
        // throttle, so the shortfall can be seen while there is still time to act on it.
        //
        // Units: thrust[kN] / (Isp[s] * g0[m/s^2]) is kN*s/m, and a kN is 1000 kg*m/s^2, so the
        // quotient is tonnes/s. Dividing that by the mass of one unit of the mixture (sum of
        // ratio * density) gives mixture units/s, and each propellant draws its ratio of that.
        // Zero-density propellants (IntakeAir, ElectricCharge) carry no mass and would divide
        // into a meaningless duration, so they are left out of the limiting comparison.
        private double EstimateRemainingBurnSeconds()
        {
            var engines = ActiveEngines();
            if (engines.Count == 0) return 0.0;

            var demandPerResource = propellantDemand;
            demandPerResource.Clear();

            foreach (var engine in engines)
            {
                double isp = engine.realIsp > 0f
                    ? engine.realIsp
                    : engine.atmosphereCurve.Evaluate((float)(vessel.staticPressurekPa / 101.325));
                if (isp <= 0.0) continue;

                double massFlowTonnesPerSecond =
                    (engine.maxThrust * (engine.thrustPercentage / 100f)) / (isp * StandardGravity);

                double massPerMixtureUnit = 0.0;
                foreach (var propellant in engine.propellants)
                {
                    var definition = PartResourceLibrary.Instance.GetDefinition(propellant.id);
                    if (definition != null) massPerMixtureUnit += propellant.ratio * definition.density;
                }
                if (massPerMixtureUnit <= 0.0) continue;

                double mixtureUnitsPerSecond = massFlowTonnesPerSecond / massPerMixtureUnit;

                foreach (var propellant in engine.propellants)
                {
                    var definition = PartResourceLibrary.Instance.GetDefinition(propellant.id);
                    if (definition == null || definition.density <= 0f) continue;

                    double demand = propellant.ratio * mixtureUnitsPerSecond;
                    if (demand <= 0.0) continue;

                    double running;
                    demandPerResource.TryGetValue(propellant.id, out running);
                    demandPerResource[propellant.id] = running + demand;
                }
            }

            // No mass-bearing propellant among the firing engines means this vehicle's
            // endurance cannot be judged this way (a jet burning only intake air, an ion drive
            // on charge). That is unknown, not empty -- reporting zero here would condemn every
            // such burn as underfunded. Infinity leaves the margin check to pass quietly.
            if (demandPerResource.Count == 0) return double.PositiveInfinity;

            // Whichever propellant runs out first ends the burn, so the shortest duration wins.
            double shortest = double.MaxValue;
            foreach (var entry in demandPerResource)
                shortest = Math.Min(shortest, AvailableResourceUnits(entry.Key) / entry.Value);

            return shortest == double.MaxValue ? 0.0 : shortest;
        }

        private double AvailableResourceUnits(int resourceId)
        {
            double total = 0.0;
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                var resource = vessel.parts[i].Resources.Get(resourceId);
                if (resource != null && resource.flowState) total += resource.amount;
            }
            return total;
        }

        // Seconds of burn the stop actually costs, from the current state: shed the whole
        // surface velocity at the net deceleration thrust can produce once gravity has taken
        // its cut. Infinite when thrust cannot even hold the vehicle up, which is the correct
        // answer -- no amount of burn time stops it.
        private double EstimateRequiredBurnSeconds(double maxThrustAccel)
        {
            double netDecel = maxThrustAccel - vessel.graviticAcceleration.magnitude;
            if (netDecel <= 0.01) return double.PositiveInfinity;
            return vessel.srfSpeed / netDecel;
        }

        private void UpdatePropellantMargin(double maxThrustAccel)
        {
            remainingBurnSeconds = EstimateRemainingBurnSeconds();
            requiredBurnSeconds = EstimateRequiredBurnSeconds(maxThrustAccel);

            if (maxThrustAccel <= 0.0)
            {
                propellantReadout = "NO THRUST";
                if (!thrustStarvationWarned)
                {
                    thrustStarvationWarned = true;
                    ScreenMessages.PostScreenMessage(
                        "BLC: no thrust available -- engines dry or shut down.",
                        8f, ScreenMessageStyle.UPPER_CENTER);
                }
                return;
            }

            bool underfunded = requiredBurnSeconds * PropellantMarginSafetyFactor > remainingBurnSeconds;

            string left = double.IsInfinity(remainingBurnSeconds)
                ? "unmetered" : string.Format("{0:F1}s left", remainingBurnSeconds);
            propellantReadout = double.IsInfinity(requiredBurnSeconds)
                ? string.Format("{0} / stop impossible", left)
                : string.Format("{0} / {1:F1}s needed", left, requiredBurnSeconds);

            // Warn once rather than every tick: the pilot needs to know in time to stage, abort
            // or stretch the descent, and a message repeating 50 times a second buries that.
            if (underfunded && !lowPropellantWarned && phase != Phase.Idle && phase != Phase.Touchdown)
            {
                lowPropellantWarned = true;
                ScreenMessages.PostScreenMessage(
                    string.Format("BLC: landing burn underfunded -- {0:F1}s of propellant for a {1:F1}s stop.",
                        remainingBurnSeconds, requiredBurnSeconds),
                    8f, ScreenMessageStyle.UPPER_CENTER);
            }
        }

        private static Vector3d SafeNormalized(Vector3d v)
        {
            return v.magnitude > 1e-6 ? v.normalized : Vector3d.zero;
        }

        private static double AngleBetweenDegrees(Vector3d a, Vector3d b)
        {
            if (a.magnitude < 1e-6 || b.magnitude < 1e-6) return 0.0;
            double dot = Vector3d.Dot(a.normalized, b.normalized);
            dot = Math.Max(-1.0, Math.Min(1.0, dot));
            return Math.Acos(dot) * (180.0 / Math.PI);
        }

        private void HoldRetrogradeOnly(bool resetPid)
        {
            Vector3d velocity = vessel.srf_velocity;
            if (velocity.magnitude < MinSteerableSpeed) return;
            HoldDirection(-velocity, resetPid);
        }

        // SAS auto-modes (Retrograde etc.) read the navball's global orbit/surface display
        // mode, which is meaningless for a vessel that isn't camera-focused. Driving SAS's
        // direction lock directly avoids that, and avoids hand-built quaternions entirely.
        // Builds the full attitude the vehicle should hold: the thrust axis the guidance law
        // asked for, plus the roll that puts its prongs over the arms.
        //
        // Stock SAS can do this and the existing code deliberately avoids it, for a reason that
        // no longer applies. SetTargetOrientation constrains one axis and leaves roll free;
        // locked mode chases a full quaternion through three separate PIDs (pitch, roll and
        // yaw) and so controls all three axes. The catch was that lockedRotation is captured
        // once when fly-by-wire connects, which freezes the vehicle to a stale attitude. Writing
        // it fresh every tick turns the same flag from a trap into the mechanism.
        //
        // Returns false whenever there is nothing to align to, and the caller then falls back
        // to the single-axis path that has always been used -- a vehicle with no interface
        // points flies exactly as it did before.
        private bool TryBuildRollAlignedRotation(Vector3d desiredUpWorld, out Quaternion rotation)
        {
            rotation = Quaternion.identity;

            // Cleared up front: every early return below means "no alignment available", and
            // leaving the last good figure in place would have the readout quietly reporting a
            // measurement that is no longer being made.
            rollErrorDegrees = -1.0;
            rollSignedDegrees = 0.0;

            if (!rollAlignmentEngaged || vessel == null || vessel.ReferenceTransform == null) return false;

            Vessel owner = FindTargetVessel();
            if (owner == null) return false;

            LandingPointCatalog.GroupForVessel(owner, MarkerRole.Interface, targetPointNumber, targetInterface);
            if (targetInterface.Count < 2) return false;
            if (!ResolveOwnInterfaceGroup()) return false;

            Vector3d targetCentroid, targetLine, ownCentroid, ownLine;
            double targetSpacing, ownSpacing;
            if (!LandingPointCatalog.TryGroupGeometry(targetInterface, vessel.mainBody,
                    out targetCentroid, out targetLine, out targetSpacing)) return false;
            if (!LandingPointCatalog.TryGroupGeometry(ownInterface, vessel.mainBody,
                    out ownCentroid, out ownLine, out ownSpacing)) return false;

            Vector3 up = ((Vector3)desiredUpWorld).normalized;
            if (up.sqrMagnitude < 1e-6f) return false;

            // Both lines are flattened into the plane the vehicle rolls in, since only the
            // component across the thrust axis says anything about clock angle.
            Vector3 targetFlat = Vector3.ProjectOnPlane((Vector3)targetLine, up);
            Vector3 ownFlat = Vector3.ProjectOnPlane((Vector3)ownLine, up);
            if (targetFlat.sqrMagnitude < 1e-8f || ownFlat.sqrMagnitude < 1e-8f) return false;
            targetFlat.Normalize();
            ownFlat.Normalize();

            // The points of a pair are interchangeable, so a line and its reverse mean the same
            // thing, and taking whichever already faces the way the vehicle does picks the
            // nearer of the two -- worst-case roll of 90 degrees instead of 180.
            //
            // Picking it afresh each tick is what tore the vehicle apart. That test decides at
            // exactly 90 degrees of error, where the two alignments are equally good, so a
            // booster turning through 90 crosses the boundary, the commanded attitude jumps
            // 180 degrees, SAS reverses into it, overshoots back across, and the thing sits in
            // a limit cycle being told to roll both ways fifty times a second.
            //
            // So the choice is made once and kept. It changes only when the alignment being
            // flown has become clearly the worse of the two, which attitude noise cannot do.
            // Decided once, at engagement, and never revisited.
            //
            // The hysteresis this replaces still reversed: a vehicle that overshoots past the
            // threshold flips, and flipping is a 180-degree step in the commanded attitude, so
            // the overshoot that caused it gets answered with the largest disturbance the
            // controller can be given. The last flight did that ten times in sixty seconds
            // while repeatedly passing within a degree of correct alignment.
            //
            // Re-deciding was never worth anything anyway. The choice exists only to avoid
            // turning 179 degrees when one would do, and that question is settled the moment
            // alignment engages. Nothing the vehicle does afterwards is new information about
            // which way round its own prongs are -- it is the same two solutions it started
            // with, and picking between them mid-hold cannot be anything but a disturbance.
            if (!rollFlipDecided)
            {
                rollFlipped = Vector3.Dot(ownFlat, targetFlat) < 0f;
                rollFlipDecided = true;
            }

            if (rollFlipped) targetFlat = -targetFlat;

            rollErrorDegrees = Vector3.Angle(ownFlat, targetFlat);
            rollSignedDegrees = Vector3.SignedAngle(ownFlat, targetFlat, up);

            // Brake into alignment instead of arriving at speed.
            //
            // The vehicle reaches alignment unaided -- the last flight passed within a degree
            // of it several times -- and leaves again immediately, because nothing in the loop
            // knows how fast it is closing. Roll is a booster's lowest-inertia axis and it had
            // three reaction wheels at full authority, so the problem was never getting there.
            //
            // The damping term is the rate of change of the error, differenced from this same
            // measurement rather than read from the vehicle's angular velocity. That is on
            // purpose: angularVelocity would need its axis and sign convention assumed, and two
            // assumptions of exactly that kind have already cost a flight each this session.
            // A difference of rollSignedDegrees is in the command's own convention by
            // construction, so there is no handedness left to get wrong.
            double now = Planetarium.GetUniversalTime();
            double dt = now - rollMeasuredAt;
            double errorRate = (dt > 1e-4 && dt < 1.0 && rollMeasuredAt > 0.0)
                ? (rollSignedDegrees - rollLastSignedDegrees) / dt
                : 0.0;
            rollMeasuredAt = now;
            rollLastSignedDegrees = rollSignedDegrees;

            // Lead the command by the damped error. Closing fast makes this smaller than the
            // error, and closing fast enough makes it change sign -- which is the command to
            // start braking, and the thing the undamped version could never express.
            double damped = rollSignedDegrees + RollDampingSeconds * errorRate;
            double commanded = Clamp(damped, -RollCommandMaxErrorDegrees, RollCommandMaxErrorDegrees);
            rollCommandDegrees = commanded;

            targetFlat = Quaternion.AngleAxis((float)commanded, up) * ownFlat;

            // A bounded lead was tried here -- commanding the prong line only so many degrees
            // ahead of where it actually points -- and it is withdrawn. It converges in
            // simulation, but it turns an absolute command into a rate one: until the error
            // falls inside the cap the demand regenerates at the cap every tick, so the roll
            // PID sits saturated for the whole turn, winding up against a target that moves
            // with the vehicle. The flight it shipped in was the worst so far.

            // Where the vehicle's own interface line lies in its own frame. This is fixed by
            // where the prongs are bolted on, so it is the bridge between "which way the hull
            // is facing" and "which way the prongs are facing".
            Vector3 lineLocal = vessel.ReferenceTransform.InverseTransformDirection(ownFlat);
            Vector3 lineLocalFlat = Vector3.ProjectOnPlane(lineLocal, Vector3.up);
            if (lineLocalFlat.sqrMagnitude < 1e-8f) return false;
            lineLocalFlat.Normalize();

            // SignedAngle and AngleAxis are defined against each other -- AngleAxis(SignedAngle(
            // a, b, axis), axis) maps a onto b -- so pairing them keeps this correct without
            // having to reason about handedness, which is the standard way to get it backwards.
            float alpha = Vector3.SignedAngle(Vector3.forward, lineLocalFlat, Vector3.up);
            Vector3 targetForward = Quaternion.AngleAxis(-alpha, up) * targetFlat;
            if (targetForward.sqrMagnitude < 1e-8f) return false;

            rotation = Quaternion.LookRotation(targetForward, up);
            return true;
        }

        // The vehicle's own half of the pairing. Prefers the group whose number matches the
        // catch being flown to; failing that, accepts a sole interface group, because a booster
        // with exactly one set of prongs has said all it needs to and should not be made to
        // match numbers with a tower it has never met.
        private bool ResolveOwnInterfaceGroup()
        {
            LandingPointCatalog.GroupForVessel(vessel, MarkerRole.Interface, targetPointNumber, ownInterface);
            if (ownInterface.Count >= 2) return true;

            LandingPointCatalog.ForVessel(vessel, interfaceScan);
            ownInterface.Clear();

            int number = int.MinValue;
            for (int i = 0; i < interfaceScan.Count; i++)
            {
                if (interfaceScan[i].Role != MarkerRole.Interface) continue;
                if (number == int.MinValue) number = interfaceScan[i].PointNumber;
                else if (interfaceScan[i].PointNumber != number) return false; // more than one group: ambiguous
                ownInterface.Add(interfaceScan[i]);
            }

            return ownInterface.Count >= 2;
        }

        private void HoldDirection(Vector3d worldDirection, bool resetPid)
        {
            if (worldDirection.magnitude < 1e-6) return;
            Vector3d normalized = worldDirection.normalized;

            // The commanded direction is recomputed fresh every tick from live state and can
            // jitter tick-to-tick (most acutely near touchdown, where the guidance law's gain
            // grows as 1/timeToGo^2) -- feeding that raw and noisy into SAS gives it a constantly
            // moving target it can't settle onto. Smoothing it gives SAS something trackable.
            filteredDirection = (resetPid || filteredDirection.magnitude < 1e-6)
                ? normalized
                : SafeNormalized(filteredDirection * (1.0 - DirectionFilterAlpha) + normalized * DirectionFilterAlpha);

            // VesselAutopilot.Update() (stock, runs every physics tick) checks the SAS action
            // group flag *first* and calls Disable() whenever it's off -- so Enable() alone
            // gets silently undone on the very next tick unless the action group is also set.
            // This is also what the SAS keybind itself does, so it's the same engagement path
            // manual control already gets, just driven from code instead of a keypress.
            vessel.ActionGroups.SetGroup(KSPActionGroup.SAS, true);

            var autopilot = vessel.Autopilot;
            if (!autopilot.Enabled) autopilot.Enable(VesselAutopilot.AutopilotMode.StabilityAssist);

            // How ControlUpdate() actually splits the work, from the disassembly:
            //
            //     rotationDelta = Inverse(GetRotationDelta()).eulerAngles;   // vs lockedRotation
            //     if (!lockedMode) {
            //         PitchYawAngle(ReferenceTransform, targetOrientation, out p, out y);
            //         rotationDelta.x = p;  rotationDelta.y = y;             // overwritten
            //     }
            //     angularDelta.{x,y,z} = AngularTrim(rotationDelta.{x,y,z});
            //
            // Roll comes from lockedRotation in BOTH modes. lockedMode only decides whether
            // pitch and yaw come from it as well -- as two components of a ZXY Euler
            // decomposition -- or from PitchYawAngle, which measures them geometrically
            // against targetOrientation and stays well conditioned at large errors.
            //
            // So roll alignment never needed lockedMode, and switching it on was the whole
            // problem: it took pitch and yaw off the geometric path and onto the Euler one,
            // where a rotation that is not purely about one axis in that frame has its error
            // spread across all three components. The hold law tilts to correct position, which
            // is a pitch and yaw error by construction, so roll and translation were being
            // decomposed into each other every tick. A roll demand came out as a position
            // excursion, the hold law answered it with more tilt, and that is the wobble.
            //
            // Staying in the geometric branch and writing lockedRotation for its roll gets
            // clocking for free, on the one axis that was always going to carry it. It is also
            // well conditioned here for a specific reason: the aligned rotation is built around
            // the same thrust axis that targetOrientation asks for, so the residual between
            // them is near enough a pure roll, which is exactly the case the Euler z component
            // reports cleanly.
            var sas = autopilot.SAS;
            sas.lockedMode = false;
            sas.SetTargetOrientation((Vector3)filteredDirection, resetPid);

            Quaternion aligned;
            if (TryBuildRollAlignedRotation(filteredDirection, out aligned))
            {
                sas.lockedRotation = aligned;
            }
        }
    }
}
