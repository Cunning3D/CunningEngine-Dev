using System;
using System.Threading;
using System.Threading.Tasks;

namespace Unity.Splines.Examples
{
    internal static partial class RoadJunctionSolver
    {
        private const int WorkRangeSize = 1024;
        private const int MaximumWorkerCount = 4;

        private static IntervalGroups SolveRanges(int count, Func<int, int, IntervalGroups> solveRange, CancellationToken cancellationToken)
        {
            int rangeCount = (count + WorkRangeSize - 1) / WorkRangeSize;
            int workers = Math.Min(MaximumWorkerCount, Math.Max(1, Environment.ProcessorCount - 2));
            if (rangeCount < MaximumWorkerCount || workers == 1) return solveRange(0, count);
            var results = new IntervalGroups[rangeCount];
            Parallel.For(0, rangeCount, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancellationToken }, index => {
                int start = index * WorkRangeSize;
                results[index] = solveRange(start, Math.Min(count, start + WorkRangeSize));
            });
            var groups = new IntervalGroups();
            for (int i = 0; i < results.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                groups.Merge(results[i]);
            }
            return groups;
        }
    }
}
