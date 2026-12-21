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
                              "angularVelocity,dynamicPressureKpa,massTonnes,gravityAccel,maxThrustAccel");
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
                s.GravityAccel.ToString("F3"), s.MaxThrustAccel.ToString("F3")));
            writer.Flush();
        }

        public void Close()
        {
            writer?.Dispose();
            writer = null;
        }
    }
}
