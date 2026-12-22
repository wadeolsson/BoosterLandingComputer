using UnityEngine;

namespace BoosterLandingComputer
{
    // Vessels carrying an active flight computer need to stay unpacked (physically simulated)
    // even while the player is focused on a different vessel, otherwise OnFlyByWire never fires.
    //
    // The same applies to ground equipment expecting one. A tower only matters while the player
    // is looking at the booster, and a packed tower runs no triggers and moves no servos --
    // Breaking Ground gates servo motion on the vessel being loaded and unpacked, though
    // notably not on it being the focused one, which is what makes an unattended catch
    // possible at all.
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
            if (!NeedsExtendedRange(vessel)) return;

            Extend(vessel.vesselRanges.flying);
            Extend(vessel.vesselRanges.landed);
            Extend(vessel.vesselRanges.splashed);
        }

        // Checked by walking the parts rather than with FindPartModulesImplementing, which
        // allocates a list per call; this runs on every vessel load.
        private static bool NeedsExtendedRange(Vessel vessel)
        {
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                Part part = vessel.parts[i];
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    PartModule module = part.Modules[m];
                    if (module is ModuleFlightComputer) return true;
                    if (module is ModuleCatchTrigger) return true;
                }
            }
            return false;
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
