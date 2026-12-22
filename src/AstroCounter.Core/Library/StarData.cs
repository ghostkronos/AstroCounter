namespace AstroCounter.Core.Library;

using System.Runtime.InteropServices;
using AstroCounter.Core.Models;

/// <summary>Writes stars exactly as they are and much faster than text: a map easily holds a million of them.</summary>
internal static class StarData
{
    [Flags]
    private enum Has : byte { None = 0, Anomaly = 1, Sky = 2, PhotoBox = 4, Observations = 8, Offset = 16 }

    public static void Write(BinaryWriter to, IReadOnlyList<AstrophotographyObject> stars)
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        to.Write(stars.Count);
        foreach (var s in stars)
        {
            var has = (s.IsAnomaly ? Has.Anomaly : 0)
                | (s.RaDegrees.HasValue && s.DecDegrees.HasValue ? Has.Sky : 0)
                | (s.PhotoBox.HasValue ? Has.PhotoBox : 0)
                | (s.Observations != null ? Has.Observations : 0)
                | (s.TileOffsetX != 0 || s.TileOffsetY != 0 ? Has.Offset : 0);
            to.Write((byte)has);
            to.Write(s.Id);
            Write(to, s.Box);
            to.Write(s.Confidence);
            to.Write(s.Snr);
            WriteName(s.ClassName);
            WriteName(s.AnomalyType);
            WriteName(s.PanelId);
            if (has.HasFlag(Has.Offset))
            {
                to.Write(s.TileOffsetX);
                to.Write(s.TileOffsetY);
            }

            if (has.HasFlag(Has.Sky))
            {
                to.Write(s.RaDegrees!.Value);
                to.Write(s.DecDegrees!.Value);
            }

            if (has.HasFlag(Has.PhotoBox)) Write(to, s.PhotoBox!.Value);
            if (!has.HasFlag(Has.Observations)) continue;
            to.Write7BitEncodedInt(s.Observations!.Count);
            foreach (var o in s.Observations)
            {
                WriteName(o.PanelId);
                to.Write(o.Confidence);
            }
        }

        // Zero is no name; a number that was not used before is followed by the name it stands for from now on.
        void WriteName(string? name)
        {
            if (name == null) to.Write7BitEncodedInt(0);
            else if (names.TryGetValue(name, out int number)) to.Write7BitEncodedInt(number);
            else
            {
                names[name] = names.Count + 1;
                to.Write7BitEncodedInt(names.Count);
                to.Write(name);
            }
        }
    }

    public static List<AstrophotographyObject> Read(BinaryReader from)
    {
        var names = new List<string?> { null };
        int count = from.ReadInt32();
        var stars = new List<AstrophotographyObject>(count);
        for (int i = 0; i < count; i++)
        {
            var has = (Has)from.ReadByte();
            int id = from.ReadInt32();
            var box = ReadBox(from);
            float confidence = from.ReadSingle(), snr = from.ReadSingle();
            string className = ReadName() ?? "";
            string? anomaly = ReadName(), panelId = ReadName();
            float offsetX = 0, offsetY = 0;
            if (has.HasFlag(Has.Offset)) (offsetX, offsetY) = (from.ReadSingle(), from.ReadSingle());
            double? ra = null, dec = null;
            if (has.HasFlag(Has.Sky)) (ra, dec) = (from.ReadDouble(), from.ReadDouble());
            BoundingBox? photoBox = has.HasFlag(Has.PhotoBox) ? ReadBox(from) : null;
            PanelObservation[]? observations = null;
            if (has.HasFlag(Has.Observations))
            {
                observations = new PanelObservation[from.Read7BitEncodedInt()];
                for (int k = 0; k < observations.Length; k++) observations[k] = new PanelObservation(ReadName() ?? "", from.ReadSingle());
            }

            stars.Add(new AstrophotographyObject(id, box, confidence, className, offsetX, offsetY, snr, has.HasFlag(Has.Anomaly), anomaly, ra, dec, panelId)
            {
                Observations = observations,
                PhotoBox = photoBox,
            });
        }

        return stars;

        string? ReadName()
        {
            int number = from.Read7BitEncodedInt();
            if (number == names.Count) names.Add(from.ReadString());
            return names[number];
        }
    }

    public static void WriteNumbers(BinaryWriter to, IReadOnlyList<float>? numbers)
    {
        to.Write(numbers?.Count ?? -1);
        if (numbers != null) to.Write(MemoryMarshal.AsBytes(numbers.ToArray().AsSpan()));
    }

    public static float[]? ReadNumbers(BinaryReader from)
    {
        int count = from.ReadInt32();
        if (count < 0) return null;
        var numbers = new float[count];
        from.BaseStream.ReadExactly(MemoryMarshal.AsBytes(numbers.AsSpan()));
        return numbers;
    }

    private static void Write(BinaryWriter to, BoundingBox b)
    {
        to.Write(b.X);
        to.Write(b.Y);
        to.Write(b.Width);
        to.Write(b.Height);
    }

    private static BoundingBox ReadBox(BinaryReader from) => new(from.ReadSingle(), from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
}
