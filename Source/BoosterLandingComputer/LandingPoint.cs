using System;
using System.Collections.Generic;
using UnityEngine;

namespace BoosterLandingComputer
{
    // What a marker means to a vehicle flying toward it. The role lives in the part config
    // rather than in a player-facing dropdown: a player places the part whose job they want,
    // which keeps the vehicle's intent legible in the editor instead of hidden behind a menu.
    public enum MarkerRole
    {
        // Where the flight ends. The vehicle's own reference point is driven onto this one.
        Catch,

        // Fly here, stop, and wait -- either for a fixed time or until released. Turns a
        // split-second rendezvous into a handshake with slack in it.
        Hold,

        // A point to pass through on the way, defining the approach corridor. The vehicle
        // flies gate-then-goal, so approach geometry is authored by placing parts rather
        // than described in code.
        Gate,

        // A volume to stay out of. Carries a radius instead of just a position.
        Keepout,

        // Where to go when the primary goal is waved off.
        Divert,

        // Mating geometry, carried by both halves of a catch: on the tower's arms and on the
        // vehicle's prongs, paired by point number.
        //
        // Deliberately separate from Catch, and deliberately not a position reference. A catch
        // point sits on structure that does not move and owns *where* the vehicle goes; an
        // interface point rides the arms and owns only *which way it faces*. Keeping position
        // pinned to the immovable reference is what stops arm motion from dragging a vehicle
        // around during the most delicate seconds of the flight.
        Interface
    }

    // A marker resolved to a position a guidance law can use.
    //
    // Markers have to be selectable from vessels that are not loaded -- picking a droneship's
    // deck from the map view hundreds of kilometres away is the normal case, and an unloaded
    // vessel has no Part objects and no transforms to read. So a point can come from either of
    // two places, and `live` records which: a loaded vessel yields the marker's true current
    // transform (which matters when the marker rides a robotic arm and moves during the catch),
    // while an unloaded one yields the geodetic snapshot the marker persisted when it last
    // went off rails.
    public struct LandingPoint
    {
        public Guid VesselId;
        public string VesselName;
        public uint PartFlightId;
        public string PointName;
        public int PointNumber;
        public MarkerRole Role;

        public double Latitude;
        public double Longitude;
        public double Altitude;

        // Compass bearing the vehicle should arrive *from*, or negative for "any heading".
        // Taken from the part's own rotation in the editor -- information the player sets by
        // aiming the part and that would otherwise be thrown away.
        public double ApproachHeading;

        public float HoldSeconds;
        public bool WaitForRelease;
        public float KeepoutRadius;

        // True when read from a loaded part's transform, false when read from a saved snapshot.
        public bool Live;

        public string DisplayName
        {
            get { return VesselName + " / " + PointName; }
        }

        public Vector3d WorldPosition(CelestialBody body)
        {
            return body.GetWorldSurfacePosition(Latitude, Longitude, Altitude);
        }
    }

    // Finds the markers on a given vessel, loaded or not.
    public static class LandingPointCatalog
    {
        // Markers on loaded vessels register themselves here, so finding them costs no part
        // sweep and -- more importantly -- yields the marker's live transform rather than a
        // stale saved position.
        private static readonly List<ModuleLandingMarker> Loaded = new List<ModuleLandingMarker>();

        public static void Register(ModuleLandingMarker marker)
        {
            if (marker != null && !Loaded.Contains(marker)) Loaded.Add(marker);
        }

        public static void Unregister(ModuleLandingMarker marker)
        {
            Loaded.Remove(marker);
        }

        // Every marker on one vessel. Returns live points when the vessel is loaded and
        // persisted snapshots when it is not, so a caller gets the best available answer
        // without having to know which case it is in.
        // Whether this vessel offers anywhere a vehicle could be sent. Keepout volumes and
        // divert points do not count: they are markers, but they mean the opposite of "come
        // here", and a caller asking this is asking whether there is a destination.
        public static bool HasDestinations(Vessel target)
        {
            if (target == null) return false;

            var points = new List<LandingPoint>();
            ForVessel(target, points);

            for (int i = 0; i < points.Count; i++)
            {
                MarkerRole role = points[i].Role;
                if (role == MarkerRole.Catch || role == MarkerRole.Hold || role == MarkerRole.Gate)
                {
                    return true;
                }
            }

            return false;
        }

        public static List<LandingPoint> ForVessel(Vessel target)
        {
            var points = new List<LandingPoint>();
            ForVessel(target, points);
            return points;
        }

        // Fills a caller-owned list instead of returning a new one. The guidance loop re-resolves
        // its target every physics tick, and a list allocated there is a list allocated fifty
        // times a second for the length of a descent.
        public static void ForVessel(Vessel target, List<LandingPoint> points)
        {
            points.Clear();
            if (target == null) return;

            if (target.loaded)
            {
                for (int i = 0; i < Loaded.Count; i++)
                {
                    ModuleLandingMarker marker = Loaded[i];
                    if (marker == null || marker.vessel != target) continue;
                    points.Add(marker.ToLandingPoint());
                }
                return;
            }

            ProtoVessel proto = target.protoVessel;
            if (proto == null) return;

            for (int i = 0; i < proto.protoPartSnapshots.Count; i++)
            {
                ProtoPartSnapshot partSnapshot = proto.protoPartSnapshots[i];
                for (int m = 0; m < partSnapshot.modules.Count; m++)
                {
                    ProtoPartModuleSnapshot moduleSnapshot = partSnapshot.modules[m];
                    if (moduleSnapshot.moduleName != "ModuleLandingMarker") continue;

                    LandingPoint point;
                    if (TryReadSnapshot(moduleSnapshot, target, partSnapshot.flightID, out point))
                    {
                        points.Add(point);
                    }
                }
            }
        }

        // Reads a marker out of a saved module snapshot. A marker that has never been loaded
        // in flight has no recorded position yet -- it is skipped rather than reported at
        // latitude zero, which is a real place in the ocean south of KSC.
        private static bool TryReadSnapshot(ProtoPartModuleSnapshot snapshot, Vessel target,
            uint flightId, out LandingPoint point)
        {
            point = new LandingPoint();

            if (!ReadBool(snapshot, "positionRecorded")) return false;

            point.VesselId = target.id;
            point.VesselName = target.vesselName;
            point.PartFlightId = flightId;
            point.Role = ParseRole(snapshot.moduleValues.GetValue("role"));
            float number = ReadFloat(snapshot, "pointNumber", 1f);
            point.PointNumber = Mathf.RoundToInt(number);
            point.PointName = ModuleLandingMarker.ComposePointName(point.Role, number);
            point.Latitude = ReadDouble(snapshot, "markerLatitude", 0.0);
            point.Longitude = ReadDouble(snapshot, "markerLongitude", 0.0);
            point.Altitude = ReadDouble(snapshot, "markerAltitude", 0.0);
            point.ApproachHeading = ReadDouble(snapshot, "approachHeading", -1.0);
            point.HoldSeconds = ReadFloat(snapshot, "holdSeconds", 0f);
            point.WaitForRelease = ReadBool(snapshot, "waitForRelease");
            point.KeepoutRadius = ReadFloat(snapshot, "keepoutRadius", 0f);
            point.Live = false;
            return true;
        }

        // Every point of one role and number on a vessel. Points sharing a number are not
        // rivals to be disambiguated -- they are one reference described by several points,
        // which is what lets a pair state an orientation that a single point never could.
        public static void GroupForVessel(Vessel target, MarkerRole role, int number,
            List<LandingPoint> into)
        {
            into.Clear();
            if (target == null) return;

            ForVessel(target, GroupScratch);
            for (int i = 0; i < GroupScratch.Count; i++)
            {
                if (GroupScratch[i].Role != role) continue;
                if (GroupScratch[i].PointNumber != number) continue;
                into.Add(GroupScratch[i]);
            }
        }

        private static readonly List<LandingPoint> GroupScratch = new List<LandingPoint>();

        // The geometry a group states: where it is, which way it lies, and how far apart it is.
        //
        // The line is taken between the two points furthest apart, which for the two-point case
        // everyone will actually build is just the pair, and for more is the most numerically
        // stable choice available. It is returned unsigned in the sense that callers are
        // expected to treat it and its negation as equivalent: the points are interchangeable,
        // so the bearing is inherently modulo 180 degrees, and that is exactly the freedom that
        // lets a vehicle roll the shorter way round.
        public static bool TryGroupGeometry(List<LandingPoint> group, CelestialBody body,
            out Vector3d centroid, out Vector3d line, out double spacing)
        {
            centroid = Vector3d.zero;
            line = Vector3d.zero;
            spacing = 0.0;

            if (group == null || group.Count == 0 || body == null) return false;

            for (int i = 0; i < group.Count; i++) centroid += group[i].WorldPosition(body);
            centroid /= group.Count;

            if (group.Count < 2) return true;

            double best = -1.0;
            for (int i = 0; i < group.Count; i++)
            {
                for (int j = i + 1; j < group.Count; j++)
                {
                    Vector3d candidate = group[j].WorldPosition(body) - group[i].WorldPosition(body);
                    double length = candidate.magnitude;
                    if (length <= best) continue;
                    best = length;
                    line = candidate;
                }
            }

            spacing = best > 0.0 ? best : 0.0;
            return true;
        }

        public static MarkerRole ParseRole(string value)
        {
            if (string.IsNullOrEmpty(value)) return MarkerRole.Gate;

            try
            {
                return (MarkerRole)Enum.Parse(typeof(MarkerRole), value, true);
            }
            catch (ArgumentException)
            {
                Debug.LogWarning("[BLC] Unknown marker role '" + value + "', treating it as a gate.");
                return MarkerRole.Gate;
            }
        }

        private static double ReadDouble(ProtoPartModuleSnapshot snapshot, string name, double fallback)
        {
            double parsed;
            string raw = snapshot.moduleValues.GetValue(name);
            return double.TryParse(raw, out parsed) ? parsed : fallback;
        }

        private static float ReadFloat(ProtoPartModuleSnapshot snapshot, string name, float fallback)
        {
            float parsed;
            string raw = snapshot.moduleValues.GetValue(name);
            return float.TryParse(raw, out parsed) ? parsed : fallback;
        }

        private static bool ReadBool(ProtoPartModuleSnapshot snapshot, string name)
        {
            bool parsed;
            string raw = snapshot.moduleValues.GetValue(name);
            return bool.TryParse(raw, out parsed) && parsed;
        }
    }
}
