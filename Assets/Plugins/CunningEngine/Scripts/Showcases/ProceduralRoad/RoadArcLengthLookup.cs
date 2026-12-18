using System.Collections.Generic;

namespace Unity.Splines.Examples
{
    internal static class RoadArcLengthLookup
    {
        internal static int FindUpperSample(IReadOnlyList<float> cumulativeLengths, float distance)
        {
            int low = 1, high = cumulativeLengths.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (cumulativeLengths[middle] < distance) low = middle + 1;
                else high = middle;
            }
            return low;
        }
    }
}
