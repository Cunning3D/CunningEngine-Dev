#if UNITY_EDITOR
using System.Diagnostics;

namespace Unity.Splines.Examples
{
    internal static class RoadRuntimePerformance
    {
        internal struct Sample
        {
            public int count;
            public double totalMilliseconds, maxMilliseconds;
            public void Add(long started)
            {
                double duration = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                count++;
                totalMilliseconds += duration;
                if (duration > maxMilliseconds) maxMilliseconds = duration;
            }
        }
        internal struct RoadRefreshTiming
        {
            public double geometryMilliseconds, uploadMilliseconds, lanesMilliseconds, samplesMilliseconds;
        }
        internal static double Elapsed(long started) => (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        internal struct Snapshot
        {
            public Sample immediateGeometry, geometryBuild, geometryUpload, nativeGeometry, renderMesh, downstream, nativeSync;
            public int fullUploads, incrementalUploads;
            public Sample nativeRangeWrite, uploadTopologyCheck;
            public long uploadedBytes, candidateUploadBytes;
            public int uploadedRanges;
            public Sample contributionFingerprint, domainAssembly, segmentPathBuild;
            public Sample assemblyCompare, assemblyCopy, assemblyPrimitives, assemblyPack;
            public int segmentPathCacheHits;
            public Sample junctionBuild, junctionUpload, junctionRender, junctionDebug, junctionDownstream;
            public Sample laneCollect, laneMatch, laneCurves, roadProfiles, roadContributions;
            public Sample junctionPrepare, junctionProfiles, junctionObjects, junctionSurface, junctionZebra, junctionLanes;
        }
        private static Snapshot current;
        internal static long Start() => Stopwatch.GetTimestamp();
        internal static void RecordImmediate(long started) => current.immediateGeometry.Add(started);
        internal static void RecordBuild(long started) => current.geometryBuild.Add(started);
        internal static void RecordUpload(long started) => current.geometryUpload.Add(started);
        internal static void RecordNative(long started) => current.nativeGeometry.Add(started);
        internal static void RecordRangeWrite(long started, int ranges, int elements, int components)
        {
            current.nativeRangeWrite.Add(started);
            current.uploadedRanges += ranges;
            current.uploadedBytes += (long)elements * components * sizeof(float);
        }
        internal static void RecordCandidateUpload(int elements, int components)
            => current.candidateUploadBytes += (long)elements * components * sizeof(float);
        internal static void RecordUploadTopologyCheck(long started) => current.uploadTopologyCheck.Add(started);
        internal static void RecordSync(long started) => current.nativeSync.Add(started);
        internal static void RecordUploadPath(bool incremental)
        {
            if (incremental) current.incrementalUploads++;
            else current.fullUploads++;
        }
        internal static void RecordRender(long started) => current.renderMesh.Add(started);
        internal static void RecordDownstream(long started) => current.downstream.Add(started);
        internal static void RecordSegmentPathCacheHit() => current.segmentPathCacheHits++;
        internal static void RecordSegmentPathBuild(long started) => current.segmentPathBuild.Add(started);
        internal static void RecordContributionFingerprint(long started) => current.contributionFingerprint.Add(started);
        internal static void RecordAssemblyCompare(long started) => current.assemblyCompare.Add(started);
        internal static void RecordAssemblyCopy(long started) => current.assemblyCopy.Add(started);
        internal static void RecordAssemblyPrimitives(long started) => current.assemblyPrimitives.Add(started);
        internal static void RecordAssemblyPack(long started) => current.assemblyPack.Add(started);
        internal static void RecordDomainAssembly(long started) => current.domainAssembly.Add(started);
        internal static void RecordJunctionPrepare(long started) => current.junctionPrepare.Add(started);
        internal static void RecordJunctionProfiles(long started) => current.junctionProfiles.Add(started);
        internal static void RecordJunctionObjects(long started) => current.junctionObjects.Add(started);
        internal static void RecordJunctionSurface(long started) => current.junctionSurface.Add(started);
        internal static void RecordJunctionZebra(long started) => current.junctionZebra.Add(started);
        internal static void RecordJunctionLanes(long started) => current.junctionLanes.Add(started);
        internal static void RecordLaneCollect(long started) => current.laneCollect.Add(started);
        internal static void RecordLaneMatch(long started) => current.laneMatch.Add(started);
        internal static void RecordLaneCurves(long started) => current.laneCurves.Add(started);
        internal static void RecordRoadProfiles(long started) => current.roadProfiles.Add(started);
        internal static void RecordRoadContributions(long started) => current.roadContributions.Add(started);
        internal static void RecordJunctionBuild(long started) => current.junctionBuild.Add(started);
        internal static void RecordJunctionUpload(long started) => current.junctionUpload.Add(started);
        internal static void RecordJunctionRender(long started) => current.junctionRender.Add(started);
        internal static void RecordJunctionDebug(long started) => current.junctionDebug.Add(started);
        internal static void RecordJunctionDownstream(long started) => current.junctionDownstream.Add(started);
        internal static Snapshot Consume()
        {
            var result = current;
            current = default;
            return result;
        }
    }
}
#endif
