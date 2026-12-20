namespace AstroCounter.Core.Processing;

using System;

/// <summary>Finds the value at a given rank without sorting everything, several times faster than a sort.</summary>
internal static class Selection
{
    /// <summary>
    /// The value that sorting would put at <paramref name="rank"/>. Reorders the span: smaller values end up before it.
    /// </summary>
    public static float Nth(Span<float> v, int rank)
    {
        int lo = 0, hi = v.Length - 1;
        while (hi - lo > 12)
        {
            int mid = (lo + hi) >> 1;
            if (v[mid] < v[lo]) (v[mid], v[lo]) = (v[lo], v[mid]);
            if (v[hi] < v[lo]) (v[hi], v[lo]) = (v[lo], v[hi]);
            if (v[hi] < v[mid]) (v[hi], v[mid]) = (v[mid], v[hi]);
            float pivot = v[mid];
            int i = lo, j = hi;
            while (i <= j)
            {
                while (v[i] < pivot) i++;
                while (v[j] > pivot) j--;
                if (i > j) break;
                (v[i], v[j]) = (v[j], v[i]);
                i++;
                j--;
            }

            if (rank <= j) hi = j;
            else if (rank >= i) lo = i;
            else return v[rank];
        }

        v[lo..(hi + 1)].Sort();
        return v[rank];
    }
}
