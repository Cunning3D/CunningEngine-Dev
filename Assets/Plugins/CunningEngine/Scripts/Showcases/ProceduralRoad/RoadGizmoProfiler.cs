#if UNITY_EDITOR
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;

namespace Unity.Splines.Examples
{
    public static class RoadGizmoProfiler
    {
        private sealed class Sample
        {
            public int calls;
            public double totalMilliseconds, maxMilliseconds;
        }
        private static readonly Dictionary<string, Sample> samples = new Dictionary<string, Sample>();
        private static double stopTime;
        private static bool recording;
        private static bool requestRepaints;
        private static long previousUpdate;
        private static readonly List<double> updateIntervals = new List<double>(64);
        public static long Begin() => recording ? Stopwatch.GetTimestamp() : 0;
        public static void End(long started, string category)
        {
            if (started == 0 || !recording) return;
            if (!samples.TryGetValue(category, out var sample)) samples.Add(category, sample = new Sample());
            double elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            sample.calls++;
            sample.totalMilliseconds += elapsed;
            sample.maxMilliseconds = System.Math.Max(sample.maxMilliseconds, elapsed);
        }

        [MenuItem("Tools/Cunning/Roads/Profile Road Gizmos")]
        private static void Profile() => StartWindow(true);

        internal static void ObserveAutomaticApply() => StartWindow(false);

        private static void StartWindow(bool forceRepaint)
        {
            requestRepaints = forceRepaint;
            previousUpdate = 0;
            updateIntervals.Clear();
            samples.Clear();
            stopTime = EditorApplication.timeSinceStartup + 2.0;
            recording = true;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            if (requestRepaints) SceneView.RepaintAll();
        }

        private static void Tick()
        {
            long now = Stopwatch.GetTimestamp();
            if (previousUpdate != 0) updateIntervals.Add((now - previousUpdate) * 1000.0 / Stopwatch.Frequency);
            previousUpdate = now;
            if (EditorApplication.timeSinceStartup < stopTime) { if (requestRepaints) SceneView.RepaintAll(); return; }
            recording = false;
            EditorApplication.update -= Tick;
            File.WriteAllText("Logs/road-gizmo-performance.json", Newtonsoft.Json.JsonConvert.SerializeObject(new {
                samples, editorUpdateIntervalsMilliseconds = updateIntervals.ToArray(), requestedRepaints = requestRepaints, recordedAtUtc = System.DateTime.UtcNow.ToString("O"),
                scope = "Road Gizmo and Scene GUI CPU callbacks over two seconds; excludes GPU time and complete editor frames."
            }));
        }
    }
}
#endif
