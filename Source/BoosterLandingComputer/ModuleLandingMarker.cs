using System;
using UnityEngine;

namespace BoosterLandingComputer
{
    // A placeable reference point.
    //
    // This is the system's primitive: it carries no behaviour of its own beyond reporting where
    // it is and what it is for. Vehicles decide what to do about it. That split is deliberate --
    // approach corridors, catch geometry and hazard volumes all become things a player authors
    // by placing and aiming parts in the editor, rather than cases the guidance code has to
    // recognise. A tower is whatever a player built that has points on it.
    //
    // Because the part is a normal part, it inherits two properties worth more than any feature
    // that could have been coded in its place: it can be offset freely with the editor gizmo,
    // and it can be attached to a robotic servo, in which case the point moves with the arm.
    public class ModuleLandingMarker : PartModule
    {
        // Set per part config, not by the player -- see MarkerRole.
        [KSPField]
        public string role = "Gate";

        // Points need to be told apart in a target list, and KSP has no stock text-entry UI for
        // a part field. A number the player can dial is the whole mechanism: it reads out as
        // "Catch 1", "Catch 2", which is all a target list needs, and costs no custom GUI.
        // For most roles this tells points apart. For interface points it does the opposite:
        // it binds them together. Points sharing a number are one reference described by
        // several points -- one per prong, one per arm -- and a pair states an orientation
        // that no single point can.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Point Number")]
        [UI_FloatRange(minValue = 1f, maxValue = 16f, stepIncrement = 1f)]
        public float pointNumber = 1f;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Hold Time", guiUnits = "s")]
        [UI_FloatRange(minValue = 0f, maxValue = 300f, stepIncrement = 5f)]
        public float holdSeconds = 0f;

        // A gate or a hold is usually wanted in open air, not bolted to the structure -- a
        // booster told to wait 300 m up needs a point 300 m up, and nobody wants to build a
        // 300 m mast to hang one on. The part stays where it is mounted; the point it reports
        // sits this far above it.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Height Above Part", guiUnits = "m")]
        [UI_FloatEdit(minValue = 0f, maxValue = 2000f, incrementLarge = 100f,
            incrementSmall = 10f, incrementSlide = 1f, sigFigs = 0)]
        public float altitudeOffset = 0f;

        // A timed hold is a guess at how long the ground will need. This is the alternative:
        // wait however long it takes and continue only when something clears the vehicle to.
        // That is the difference between a schedule and a handshake.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Wait For Release")]
        [UI_Toggle(enabledText = "Yes", disabledText = "No")]
        public bool waitForRelease = false;

        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Keepout Radius", guiUnits = "m")]
        [UI_FloatRange(minValue = 5f, maxValue = 250f, stepIncrement = 5f)]
        public float keepoutRadius = 25f;

        // Markers are invisible in flight by default -- they are reference geometry, not
        // hardware. But a player debugging why a catch missed needs to see where the points
        // actually are, so visibility is a switch rather than a rule.
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "Visible In Flight")]
        [UI_Toggle(enabledText = "Yes", disabledText = "No")]
        public bool showInFlight = false;

        // The geodetic snapshot, so this point stays selectable while its vessel is unloaded.
        // positionRecorded guards against reporting a never-flown marker as sitting at
        // (0, 0), which is a real location in the ocean south of KSC.
        [KSPField(isPersistant = true)] public bool positionRecorded = false;
        [KSPField(isPersistant = true)] public double markerLatitude = 0.0;
        [KSPField(isPersistant = true)] public double markerLongitude = 0.0;
        [KSPField(isPersistant = true)] public double markerAltitude = 0.0;
        [KSPField(isPersistant = true)] public double approachHeading = -1.0;

        [KSPField(guiActive = true, guiName = "Point")]
        public string pointReadout = "--";

        private bool renderersHidden;

        // Both of these are read once per marker per physics tick by a vehicle resolving its
        // target. Recomputing them there would mean an Enum.Parse and a fresh string fifty
        // times a second each, so they are resolved once and refreshed only when their input
        // actually changes.
        private MarkerRole cachedRole;
        private bool roleCached;
        private string cachedPointName;
        private float cachedPointNumber = float.NaN;

        public MarkerRole Role
        {
            get
            {
                if (!roleCached)
                {
                    cachedRole = LandingPointCatalog.ParseRole(role);
                    roleCached = true;
                }
                return cachedRole;
            }
        }

        public string PointName
        {
            get
            {
                if (cachedPointName == null || cachedPointNumber != pointNumber)
                {
                    cachedPointNumber = pointNumber;
                    cachedPointName = ComposePointName(Role, pointNumber);
                }
                return cachedPointName;
            }
        }

        public static string ComposePointName(MarkerRole role, float number)
        {
            return role + " " + Mathf.RoundToInt(number);
        }

        public override void OnStart(StartState state)
        {
            base.OnStart(state);

            ConfigureFieldVisibility();
            pointReadout = PointName;

            if (state == StartState.Editor) return;

            LandingPointCatalog.Register(this);
            ApplyFlightAppearance();
            RecordPosition();
        }

        private void OnDestroy()
        {
            LandingPointCatalog.Unregister(this);
        }

        // Only the fields that matter for this part's role are shown. A keepout radius on a
        // gate, or a hold time on a hazard volume, would be a control that silently does
        // nothing -- worse than no control at all.
        private void ConfigureFieldVisibility()
        {
            MarkerRole parsedRole = Role;

            Fields["holdSeconds"].guiActiveEditor = parsedRole == MarkerRole.Hold;
            Fields["waitForRelease"].guiActiveEditor = parsedRole == MarkerRole.Hold;
            Fields["altitudeOffset"].guiActiveEditor = parsedRole == MarkerRole.Gate
                || parsedRole == MarkerRole.Hold
                || parsedRole == MarkerRole.Divert;
            Fields["keepoutRadius"].guiActiveEditor = parsedRole == MarkerRole.Keepout;

            BaseField visibility = Fields["showInFlight"];
            visibility.OnValueModified += OnVisibilityChanged;
        }

        private void OnVisibilityChanged(object value)
        {
            if (HighLogic.LoadedSceneIsFlight) ApplyFlightAppearance();
        }

        [KSPEvent(guiActive = true, guiName = "Toggle Point Visibility")]
        public void ToggleVisibility()
        {
            showInFlight = !showInFlight;
            ApplyFlightAppearance();
        }

        // Colliders go away unconditionally: a reference point that can be hit is a reference
        // point that can destroy the thing aiming at it. Renderers follow the player's switch.
        private void ApplyFlightAppearance()
        {
            Collider[] colliders = part.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++) colliders[i].enabled = false;

            bool hide = !showInFlight;
            if (hide == renderersHidden) return;

            Renderer[] renderers = part.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++) renderers[i].enabled = !hide;
            renderersHidden = hide;
        }

        public override void OnSave(ConfigNode node)
        {
            // Recorded before the base call, which is what writes the persistent fields out.
            // This is the hook that makes an unloaded vessel's points usable: KSP builds a
            // ProtoVessel from the live parts when a vessel unloads, and that passes through
            // here, so the last thing a marker does before vanishing is write down where it was.
            RecordPosition();
            base.OnSave(node);
        }

        private void RecordPosition()
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            if (vessel == null || vessel.mainBody == null || part == null) return;

            Vector3d position = part.transform.position;
            CelestialBody body = vessel.mainBody;

            markerLatitude = body.GetLatitude(position);
            markerLongitude = body.GetLongitude(position);
            // The offset is folded in here rather than at the reader, so a point means the same
            // thing whether it was read live or out of a save.
            markerAltitude = body.GetAltitude(position) + altitudeOffset;
            approachHeading = ComputeApproachHeading(position, body);
            positionRecorded = true;

            // Assigned only when it actually differs: this runs in the per-tick path, and
            // string comparison is cheaper than the string churn of reassigning regardless.
            string name = PointName;
            if (pointReadout != name) pointReadout = name;
        }

        // The compass bearing the part's nose points along, which a vehicle reads as the
        // direction to arrive from. This is a free bonus of the part having a rotation the
        // player already set; gates remain the primary and more expressive way to author an
        // approach, since a gate fixes distance and altitude as well as bearing.
        private double ComputeApproachHeading(Vector3d position, CelestialBody body)
        {
            Vector3d up = (position - body.position).normalized;
            Vector3d forward = Vector3d.Exclude(up, part.transform.forward);
            if (forward.sqrMagnitude < 1e-12) return -1.0;
            forward = forward.normalized;

            Vector3d north = Vector3d.Exclude(up, body.bodyTransform.up);
            if (north.sqrMagnitude < 1e-12) return -1.0;
            north = north.normalized;

            Vector3d east = Vector3d.Cross(up, north);

            double heading = Math.Atan2(Vector3d.Dot(forward, east), Vector3d.Dot(forward, north))
                * 180.0 / Math.PI;
            if (heading < 0.0) heading += 360.0;
            return heading;
        }

        // The live reading, used whenever this marker's vessel is loaded. Going through the
        // transform rather than the saved snapshot is the entire reason a marker on a moving
        // arm works: the point reports where the arm has carried it, this tick.
        public LandingPoint ToLandingPoint()
        {
            RecordPosition();

            return new LandingPoint
            {
                VesselId = vessel != null ? vessel.id : Guid.Empty,
                VesselName = vessel != null ? vessel.vesselName : "(unknown)",
                PartFlightId = part != null ? part.flightID : 0u,
                PointName = PointName,
                Role = Role,
                Latitude = markerLatitude,
                Longitude = markerLongitude,
                Altitude = markerAltitude,
                ApproachHeading = approachHeading,
                HoldSeconds = holdSeconds,
                WaitForRelease = waitForRelease,
                KeepoutRadius = keepoutRadius,
                Live = true
            };
        }

        public override string GetInfo()
        {
            switch (Role)
            {
                case MarkerRole.Catch:
                    return "Marks where a flight ends. A vehicle drives its own reference point onto this one.";
                case MarkerRole.Hold:
                    return "Marks a place to stop and wait before continuing.";
                case MarkerRole.Gate:
                    return "Marks a point to pass through on the way in, shaping the approach corridor.";
                case MarkerRole.Keepout:
                    return "Marks a volume to stay out of.";
                case MarkerRole.Divert:
                    return "Marks where to go if the approach is waved off.";
                case MarkerRole.Interface:
                    return "Mating geometry. Fit these in matching numbers to both halves of a "
                         + "catch -- one per prong, one per arm -- and the pair states which way "
                         + "the vehicle must face. Sets orientation only; the catch point still "
                         + "decides where the vehicle goes.";
                default:
                    return "A placeable reference point.";
            }
        }
    }
}
