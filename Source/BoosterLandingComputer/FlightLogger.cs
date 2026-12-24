using System;
using System.IO;
using System.Reflection;

namespace BoosterLandingComputer
{
    public struct FlightSample
    {
        public double Ut;
        public double MissionTime;
        public string Phase;
        public double Latitude;
        public double Longitude;
        public double Altitude;
        public double HeightFromTerrain;
        public double VerticalSpeed;
        public double HorizontalSpeed;
        public double SurfaceSpeed;
        public float Throttle;
        public double CurrentMissDistance;
        public double PredictedMissDistance;
        public double AngularVelocity;
        public double DynamicPressureKpa;
        public double MassTonnes;
        public double GravityAccel;
        public double MaxThrustAccel;
        public double RemainingBurnSeconds;
        public double RequiredBurnSeconds;

        // Roll diagnostics. Three flights have now been spent guessing at why clocking
        // destabilises the vehicle, and two mechanisms that looked certain were refuted by
        // simulation afterwards. These are here so the fourth flight answers it instead:
        // whether alignment was engaged at all, and what error it was working against.
        public bool RollAligning;
        public double RollErrorDegrees;
        public double RollSignedDegrees;
        public bool RollFlipped;
        public int RollFlipCount;
        public double RollCommandDegrees;

        // How fast the point being flown at is itself moving, and how fast the vehicle is
        // moving relative to it. A droneship catch is judged by the second number; the first
        // is there to show whether the estimator saw the deck move at all, which is the thing
        // that fails silently if the owning vessel is unloaded.
        public double TargetSpeed;
        public double ClosingSpeed;

        // Whether the game was treating this vehicle as flyable at all.
        //
        // These exist for one specific failure: OnFlyByWire is invoked for every loaded vessel,
        // but propagateControlUpdate -- the step that carries ctrlState to the engines -- is
        // gated on isControllable. A booster with no powered command part therefore gets its
        // guidance run and its throttle ignored, which from the outside looks exactly like a
        // guidance bug. Logging all three turns that into a reading instead of a theory.
        public bool IsActiveVessel;
        public bool Packed;
        public bool Controllable;

        // What the engines actually did, as opposed to what they could have done.
        //
        // maxThrustAccel is capability: it is computed from maxThrust and reads the same
        // whether the engine is lit or cold, so it cannot tell a throttle command that reached
        // the engines from one that was written and ignored. finalThrust is the output.
        //
        // The ignited count is taken separately from a raw walk of the parts rather than from
        // the guidance's own engine list, which already filters on ignited and not-flamed-out.
        // Reusing that list would make an empty one ambiguous between "nothing lit" and
        // "everything flamed out", which are different faults.
        public double ActualThrustKn;
        public int EnginesIgnited;
        public string Situation;
    }

    // Writes one CSV file per computer run to GameData/BoosterLandingComputer/FlightLogs,
    // so a flight can be replayed/plotted afterward instead of just observed live.
    public class FlightLogger
    {
        private const double SampleIntervalSeconds = 0.2;

        private StreamWriter writer;
        private double lastSampleUt = double.NegativeInfinity;

        public void Open(string vesselName)
        {
            Close();

            string pluginsDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string logDir = Path.Combine(Directory.GetParent(pluginsDir).FullName, "FlightLogs");
            Directory.CreateDirectory(logDir);

            string safeName = string.Join("_", vesselName.Split(Path.GetInvalidFileNameChars()));
            string fileName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{safeName}.csv";

            writer = new StreamWriter(Path.Combine(logDir, fileName), false);
            writer.WriteLine("ut,missionTime,phase,latitude,longitude,altitude,heightFromTerrain,verticalSpeed," +
                              "horizontalSpeed,surfaceSpeed,throttle,currentMissDistance,predictedMissDistance," +
                              "angularVelocity,dynamicPressureKpa,massTonnes,gravityAccel,maxThrustAccel," +
                              "remainingBurnSeconds,requiredBurnSeconds,rollAligning," +
                              "rollErrorDegrees,rollSignedDegrees,rollFlipped," +
                              "rollFlipCount,rollCommandDegrees,targetSpeed,closingSpeed," +
                              "active,packed,controllable,actualThrust,enginesIgnited," +
                              "situation");
            writer.Flush();
            lastSampleUt = double.NegativeInfinity;
        }

        public void LogSample(FlightSample s)
        {
            if (writer == null || s.Ut - lastSampleUt < SampleIntervalSeconds) return;
            lastSampleUt = s.Ut;

            writer.WriteLine(string.Join(",",
                s.Ut.ToString("F3"), s.MissionTime.ToString("F3"), s.Phase,
                s.Latitude.ToString("F6"), s.Longitude.ToString("F6"), s.Altitude.ToString("F1"),
                s.HeightFromTerrain.ToString("F1"), s.VerticalSpeed.ToString("F2"), s.HorizontalSpeed.ToString("F2"),
                s.SurfaceSpeed.ToString("F2"), s.Throttle.ToString("F2"), s.CurrentMissDistance.ToString("F1"),
                s.PredictedMissDistance.ToString("F1"), s.AngularVelocity.ToString("F3"),
                s.DynamicPressureKpa.ToString("F3"), s.MassTonnes.ToString("F3"),
                s.GravityAccel.ToString("F3"), s.MaxThrustAccel.ToString("F3"),
                Csv(s.RemainingBurnSeconds), Csv(s.RequiredBurnSeconds),
                s.RollAligning ? "1" : "0", s.RollErrorDegrees.ToString("F2"),
                s.RollSignedDegrees.ToString("F2"), s.RollFlipped ? "1" : "0",
                s.RollFlipCount.ToString(), s.RollCommandDegrees.ToString("F2"),
                s.TargetSpeed.ToString("F2"), s.ClosingSpeed.ToString("F2"),
                s.IsActiveVessel ? "1" : "0", s.Packed ? "1" : "0", s.Controllable ? "1" : "0",
                s.ActualThrustKn.ToString("F2"), s.EnginesIgnited.ToString(),
                s.Situation));
            writer.Flush();
        }

        // A stop the engines cannot pay for at any throttle is a legitimate reading, but
        // infinity has no useful CSV spelling (and localises to a symbol some parsers choke
        // on), so it is written as -1 -- out of range for a real duration, unambiguous to plot.
        private static string Csv(double seconds)
        {
            return double.IsInfinity(seconds) || double.IsNaN(seconds)
                ? "-1"
                : seconds.ToString("F2");
        }

        public void Close()
        {
            writer?.Dispose();
            writer = null;
        }
    }
}
