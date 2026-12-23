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
        private static readonly List<ModuleFlightComputer> Vehicles = new List<ModuleFlightComputer>();

        public static void Register(ModuleFlightComputer computer)
        {
            if (computer != null && !Vehicles.Contains(computer)) Vehicles.Add(computer);
        }

        public static void Unregister(ModuleFlightComputer computer)
        {
            Vehicles.Remove(computer);
        }

        // The vehicle currently flying at a marker on this vessel, or null.
        //
        // Only vehicles with a running computer count: a booster sitting inert on the pad with
        // a stale target still set is not inbound, and treating it as such would have a tower
        // close its arms on nothing.
        public static ModuleFlightComputer FindInboundTo(Vessel owner)
        {
            if (owner == null) return null;
            string ownerId = owner.id.ToString();

            for (int i = 0; i < Vehicles.Count; i++)
            {
                ModuleFlightComputer computer = Vehicles[i];
                if (computer == null || computer.vessel == null) continue;
                if (computer.vessel == owner) continue;
                if (!computer.computerActive) continue;
                if (computer.targetVesselId != ownerId) continue;

                return computer;
            }

            return null;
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
