#if UNITY_EDITOR
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace Unity.Splines.Examples
{
    internal static class RoadPerformanceReportWriter
    {
        private static readonly object gate = new object();
        private static Task pending = Task.CompletedTask;

        internal static void Enqueue(string path, object snapshot)
        {
            lock (gate)
            {
                pending = pending.ContinueWith(_ =>
                {
                    try
                    {
                        string json = JsonConvert.SerializeObject(snapshot);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllText(path, json);
                    }
                    catch (Exception error) { UnityEngine.Debug.LogException(error); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }
}
#endif
