using UnityEngine;

namespace BoosterLandingComputer
{
    // Vessels carrying an active flight computer need to stay unpacked (physically simulated)
    // even while the player is focused on a different vessel, otherwise OnFlyByWire never fires.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class PhysicsRangeManager : MonoBehaviour
    {
        private const float UnpackDistance = 50000f;
        private const float PackDistance = 60000f;
        private const float LoadDistance = 75000f;
        private const float UnloadDistance = 100000f;

        private void Start()
        {
            GameEvents.onVesselLoaded.Add(OnVesselTouched);
            GameEvents.onVesselGoOffRails.Add(OnVesselTouched);
        }

        private void OnDestroy()
        {
            GameEvents.onVesselLoaded.Remove(OnVesselTouched);
            GameEvents.onVesselGoOffRails.Remove(OnVesselTouched);
        }

        private void OnVesselTouched(Vessel vessel)
        {
            if (vessel == null) return;
            if (vessel.FindPartModulesImplementing<ModuleFlightComputer>().Count == 0) return;

            Extend(vessel.vesselRanges.flying);
            Extend(vessel.vesselRanges.landed);
            Extend(vessel.vesselRanges.splashed);
        }

        private static void Extend(VesselRanges.Situation situation)
        {
            situation.unpack = Mathf.Max(situation.unpack, UnpackDistance);
            situation.pack = Mathf.Max(situation.pack, PackDistance);
            situation.load = Mathf.Max(situation.load, LoadDistance);
            situation.unload = Mathf.Max(situation.unload, UnloadDistance);
        }
    }
}
