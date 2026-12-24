using System.Collections.Generic;

namespace BoosterLandingComputer
{
    // The channel between a vehicle flying an approach and the ground equipment expecting it.
    //
    // A tower needs to know what is inbound, how far out it is and how fast it is closing, and
    // it needs to know that while the player is looking at the booster rather than at the
    // tower. Both halves are loaded and unpacked whenever this matters -- PhysicsRangeManager
    // sees to that -- so this is a plain in-memory rendezvous rather than anything persisted.
    //
    // Keeping it a registry rather than having towers sweep the vessel list each tick matters
    // for the same reason everything else here avoids per-tick work: the interesting moment
    // lasts a few seconds and is sampled fifty times a second.
    public static class CatchNet
    {
        // A tower may be expecting more than one vehicle. Two side boosters coming back to one
        // pad, or a booster held at a gate while another is caught, are the normal shape of
        // this -- not an exotic case -- and they are told apart by which point each one is
        // flying to. Everything here therefore takes a point number: zero or less means "any",
        // which is what a tower with a single catch point wants and what every rule built
        // before there was a choice still means.
        public const int AnyPoint = 0;

        private static readonly List<ModuleFlightComputer> Vehicles = new List<ModuleFlightComputer>();

        public static void Register(ModuleFlightComputer computer)
        {
            if (computer != null && !Vehicles.Contains(computer)) Vehicles.Add(computer);
        }

        public static void Unregister(ModuleFlightComputer computer)
        {
            Vehicles.Remove(computer);
        }

        // Whether this vehicle is flying an approach to a marker on the given vessel.
        //
        // Only vehicles with a running computer count: a booster sitting inert on the pad with
        // a stale target still set is not inbound, and treating it as such would have a tower
        // close its arms on nothing.
        private static bool IsInboundTo(ModuleFlightComputer computer, Vessel owner, string ownerId)
        {
            if (computer == null || computer.vessel == null) return false;
            if (computer.vessel == owner) return false;
            if (!computer.computerActive) return false;
            return computer.targetVesselId == ownerId;
        }

        // The vehicle currently flying at the given point on this vessel, or null.
        //
        // The match is on the vehicle's final destination rather than on the leg it happens to
        // be flying: a booster three gates out is already this tower's problem, and an arm that
        // only recognised it once it was aimed at the catch point would have no warning at all.
        public static ModuleFlightComputer FindInboundTo(Vessel owner, int pointNumber)
        {
            if (owner == null) return null;
            string ownerId = owner.id.ToString();

            for (int i = 0; i < Vehicles.Count; i++)
            {
                ModuleFlightComputer computer = Vehicles[i];
                if (!IsInboundTo(computer, owner, ownerId)) continue;
                if (pointNumber > AnyPoint && computer.targetPointNumber != pointNumber) continue;

                return computer;
            }

            return null;
        }

        public static ModuleFlightComputer FindInboundTo(Vessel owner)
        {
            return FindInboundTo(owner, AnyPoint);
        }

        // Every vehicle inbound to this vessel, in registration order. Fills a caller-owned
        // list: this is read from FixedUpdate by every trigger on the tower.
        public static void AllInboundTo(Vessel owner, List<ModuleFlightComputer> into)
        {
            if (into == null) return;
            into.Clear();
            if (owner == null) return;

            string ownerId = owner.id.ToString();
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (IsInboundTo(Vehicles[i], owner, ownerId)) into.Add(Vehicles[i]);
            }
        }

        public static int CountInboundTo(Vessel owner)
        {
            if (owner == null) return 0;

            string ownerId = owner.id.ToString();
            int count = 0;
            for (int i = 0; i < Vehicles.Count; i++)
            {
                if (IsInboundTo(Vehicles[i], owner, ownerId)) count++;
            }

            return count;
        }

        // Whether something is inbound to this vessel, but to a different point than the one
        // asked about. A third silence to tell apart: a rule watching point 2 while the only
        // traffic is coming to point 1 is correctly quiet, and saying so stops that reading as
        // a fault.
        public static bool TrafficToOtherPoint(Vessel owner, int pointNumber)
        {
            if (owner == null || pointNumber <= AnyPoint) return false;

            string ownerId = owner.id.ToString();
            for (int i = 0; i < Vehicles.Count; i++)
            {
                ModuleFlightComputer computer = Vehicles[i];
                if (!IsInboundTo(computer, owner, ownerId)) continue;
                if (computer.targetPointNumber != pointNumber) return true;
            }

            return false;
        }

        // Whether some vehicle is flying an approach but not to this vessel.
        //
        // Only exists to tell two silences apart. A tower with nothing to say cannot
        // distinguish "the sky is empty" from "a booster is on its way to a point that is not
        // one of mine", and those call for opposite responses: wait, versus go and fix the
        // booster's target. Reporting them the same way turns a setup mistake into a mystery.
        public static bool TrafficElsewhere(Vessel owner)
        {
            if (owner == null) return false;
            string ownerId = owner.id.ToString();

            for (int i = 0; i < Vehicles.Count; i++)
            {
                ModuleFlightComputer computer = Vehicles[i];
                if (computer == null || computer.vessel == null) continue;
                if (computer.vessel == owner) continue;
                if (!computer.computerActive) continue;
                if (computer.targetVesselId == ownerId) continue;

                return true;
            }

            return false;
        }
    }
}
