#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Unity.Splines.Examples
{
    public partial class LoftRoadBehaviour
    {
        internal void ValidateUploadRangePointers()
        {
            var smallBefore = new float[12];
            for (int i = 0; i < smallBefore.Length; i++) smallBefore[i] = 1000f;
            var smallAfter = (float[])smallBefore.Clone();
            smallAfter[0] += 0.0001220703125f;
            smallAfter[11] -= 0.0001220703125f;
            if (!TryGetPackedFloatDirtyRange(smallBefore, smallAfter, 3, out int first, out int length)
                || first != 0 || length != 4)
                throw new InvalidOperationException("Small coordinate changes were dropped from the upload range.");

            foreach (int changedIndex in new[] { -1, 4, 7 })
            {
                float[] previous = { float.NaN, 1f, float.PositiveInfinity, 2f, 0f, 3f, 4f, float.NaN, 5f };
                float[] current = (float[])previous.Clone(), scratch = Array.Empty<float>();
                if (changedIndex == 4) current[4] = BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
                if (changedIndex == 7) current[7] = BitConverter.Int32BitsToSingle(0x7fc00001);
                bool changed = false, called = false;
                bool success = TryApplyPackedFloatDirtyRanges(current, previous,
                    new[] { new DirtyRange(0, 3) }, 3, ref scratch,
                    (starts, counts, count, values, total) => {
                        called = true;
                        if (count != 1 || total != 1 || Marshal.ReadInt32(starts) != changedIndex / 3)
                            throw new InvalidOperationException("Bitwise range trim lost an exact floating-point change.");
                        return total;
                    }, ref changed);
                if (!success || called != (changedIndex >= 0) || changed != called)
                    throw new InvalidOperationException("Upload trimming changed NaN or signed-zero semantics.");
            }

            foreach (int components in new[] { 2, 3 })
            foreach (bool multiple in new[] { false, true })
            {
                var ranges = multiple ? new List<DirtyRange> { new DirtyRange(1, 1), new DirtyRange(4, 2) }
                    : new List<DirtyRange> { new DirtyRange(2, 3) };
                float[] current = new float[8 * components], previous = new float[current.Length];
                for (int i = 0; i < current.Length; i++) current[i] = i + 1;
                float[] scratch = Array.Empty<float>();
                bool changed = false, called = false;
                bool success = TryApplyPackedFloatDirtyRanges(current, previous, ranges, components, ref scratch,
                    (starts, counts, count, values, total) => {
                        called = true;
                        var copied = new float[total * components];
                        Marshal.Copy(values, copied, 0, copied.Length);
                        var startArray = new int[count];
                        var countArray = new int[count];
                        Marshal.Copy(starts, startArray, 0, startArray.Length);
                        Marshal.Copy(counts, countArray, 0, countArray.Length);
                        int at = 0;
                        for (int r = 0; r < count; r++)
                            for (int j = 0; j < countArray[r] * components; j++)
                                if (copied[at++] != current[startArray[r] * components + j])
                                    throw new InvalidOperationException("Float upload pointer or range packing is incorrect.");
                        return total;
                    }, ref changed);
                if (!success || !called || !changed || (!multiple && scratch.Length != 0))
                    throw new InvalidOperationException("Contiguous float upload allocated staging storage or skipped its update.");
            }
            foreach (bool multiple in new[] { false, true })
            {
                var ranges = multiple ? new List<DirtyRange> { new DirtyRange(1, 1), new DirtyRange(4, 2) }
                    : new List<DirtyRange> { new DirtyRange(2, 3) };
                int[] current = { 10, 11, 12, 13, 14, 15, 16 }, scratch = Array.Empty<int>();
                bool changed = false, called = false;
                bool success = TryApplyPackedIntDirtyRanges(current, ranges, ref scratch,
                    (starts, counts, count, values, total) => {
                        called = true;
                        var copied = new int[total];
                        Marshal.Copy(values, copied, 0, copied.Length);
                        int at = 0;
                        foreach (var range in ranges)
                            for (int j = 0; j < range.count; j++)
                                if (copied[at++] != current[range.start + j])
                                    throw new InvalidOperationException("Integer upload pointer or range packing is incorrect.");
                        return total;
                    }, ref changed);
                if (!success || !called || !changed || (!multiple && scratch.Length != 0))
                    throw new InvalidOperationException("Contiguous integer upload allocated staging storage or skipped its update.");
            }
        }
    }
}
#endif
