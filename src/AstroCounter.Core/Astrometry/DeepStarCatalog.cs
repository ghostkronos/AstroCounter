namespace AstroCounter.Core.Astrometry;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;

/// <summary>
/// The faint stars of Gaia DR3, tens of millions of them, read straight from the file: only the pieces of sky that
/// are asked for are loaded. The file is optional; tools/build_deep_catalog.py makes it and describes its layout.
/// </summary>
internal sealed unsafe class DeepStarCatalog : IDisposable
{
    private const int Bands = 180;
    private const int StarBytes = 7;
    private const double Rad = Math.PI / 180.0;

    private readonly byte* _stars;
    private readonly uint* _start;
    private readonly int[] _firstCell;
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;

    public int Count { get; }
    public double FaintestMagnitude { get; }

    private DeepStarCatalog(MemoryMappedFile file, MemoryMappedViewAccessor view, byte* data, int[] firstCell, int count, double faintest)
    {
        (_file, _view) = (file, view);
        (_firstCell, Count, FaintestMagnitude) = (firstCell, count, faintest);
        _start = (uint*)(data + 16);
        _stars = data + 16 + (4L * (firstCell[Bands] + 1));
    }

    /// <summary>Null when the file is missing or damaged.</summary>
    public static DeepStarCatalog? TryOpen(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            long length = new FileInfo(path).Length;
            var first = new int[Bands + 1];
            for (int b = 0; b < Bands; b++) first[b + 1] = first[b] + Columns(b);
            long table = 16 + (4L * (first[Bands] + 1));
            if (length < table) return null;

            var file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* data = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
            uint count = ((uint*)data)[2];
            if (data[0] != 'G' || data[1] != 'D' || data[2] != 'E' || data[3] != 'P' || ((uint*)data)[1] != 1
                || length != table + ((long)count * StarBytes) || ((uint*)(data + 16))[first[Bands]] != count)
            {
                view.SafeMemoryMappedViewHandle.ReleasePointer();
                view.Dispose();
                file.Dispose();
                return null;
            }

            return new DeepStarCatalog(file, view, data, first, (int)count, ((uint*)data)[3] / 1000.0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Only for catalogues that are opened for a while; the program keeps its own until it ends.</summary>
    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }

    private static int Columns(int band) => Math.Max(1, (int)Math.Round(360.0 * Math.Cos((band - 89.5) * Rad), MidpointRounding.ToEven));

    /// <summary>
    /// Adds the stars of a circle, brightest first in whole steps of brightness, and stops after the step in which
    /// <paramref name="enough"/> are reached. The result still has to be sorted and cut.
    /// </summary>
    public void Query(double ra, double dec, double radius, double maxMag, int enough, List<GaiaTychoStar> result)
    {
        var cells = new List<(int Cell, int Band, int Column)>();
        int low = Math.Clamp((int)Math.Floor(dec - radius + 90), 0, Bands - 1), high = Math.Clamp((int)Math.Floor(dec + radius + 90), 0, Bands - 1);
        bool pole = dec + radius >= 90 || dec - radius <= -90;
        double ratio = pole ? 1 : Math.Sin(Math.Min(90, radius) * Rad) / Math.Cos(dec * Rad);
        double half = ratio >= 1 || radius >= 90 ? 180 : Math.Asin(ratio) / Rad;
        for (int b = low; b <= high; b++)
        {
            int n = Columns(b);
            int from = (int)Math.Floor((ra - half) * n / 360), to = (int)Math.Floor((ra + half) * n / 360);
            if (to - from >= n - 1) (from, to) = (0, n - 1);
            for (int c = from; c <= to; c++)
            {
                int column = ((c % n) + n) % n;
                cells.Add((_firstCell[b] + column, b, column));
            }
        }

        var next = new uint[cells.Count];
        for (int i = 0; i < next.Length; i++) next[i] = _start[cells[i].Cell];
        double chord = Math.Sin(Math.Min(90, radius / 2) * Rad);
        double limitSq = 4 * chord * chord;
        double cosDec = Math.Cos(dec * Rad), cx = cosDec * Math.Cos(ra * Rad), cy = cosDec * Math.Sin(ra * Rad), cz = Math.Sin(dec * Rad);
        for (double step = 11; ; step++)
        {
            int limit = (int)Math.Round(Math.Min(step, maxMag) * 1000);
            for (int i = 0; i < next.Length; i++)
            {
                var (cell, band, column) = cells[i];
                double wide = 360.0 / Columns(band);
                uint end = _start[cell + 1], at = next[i];
                for (; at < end; at++)
                {
                    byte* s = _stars + ((long)at * StarBytes);
                    int mag = *(ushort*)(s + 4);
                    if (mag > limit) break;
                    double starRa = (column + ((*(ushort*)s + 0.5) / 65536)) * wide, starDec = band - 90 + ((*(ushort*)(s + 2) + 0.5) / 65536);
                    double c = Math.Cos(starDec * Rad), x = c * Math.Cos(starRa * Rad), y = c * Math.Sin(starRa * Rad), z = Math.Sin(starDec * Rad);
                    if (((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) + ((z - cz) * (z - cz)) > limitSq) continue;

                    // Gaia's colour is about 1.3 times B-V. The numbers stand for places in this file, not Gaia's own.
                    float bv = s[6] == 255 ? 0.6f : ((s[6] / 25f) - 1f) / 1.3f;
                    result.Add(new GaiaTychoStar(-1L - at, (float)starRa, (float)starDec, mag / 1000f, bv, (float)x, (float)y, (float)z));
                }

                next[i] = at;
            }

            if (step >= maxMag || result.Count >= enough) return;
        }
    }
}
