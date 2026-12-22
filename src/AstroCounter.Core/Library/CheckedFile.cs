namespace AstroCounter.Core.Library;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// A small binary format for results that took long to work out. The file ends with a checksum, so that a damaged one
/// is noticed and made again instead of being shown.
/// </summary>
internal static class CheckedFile
{
    private const uint Magic = 0x31_4B_43_41;
    private const int HashSize = SHA256.HashSizeInBytes;

    /// <param name="target">Where to write.</param>
    /// <param name="kind">What the file holds, with the version of its layout.</param>
    /// <param name="key">What the result was made from.</param>
    /// <param name="body">Writes the result.</param>
    public static void Write(Stream target, string kind, string key, Action<BinaryWriter> body)
    {
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(kind);
            writer.Write(key);
            body(writer);
        }

        var bytes = memory.GetBuffer().AsSpan(0, (int)memory.Length);
        target.Write(bytes);
        target.Write(SHA256.HashData(bytes));
    }

    /// <summary>Null when the file is missing, damaged, of another kind, or refused by <paramref name="body"/>.</summary>
    public static T? Read<T>(string file, string kind, Func<string, BinaryReader, T?> body) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            byte[] bytes = File.ReadAllBytes(file);
            int length = bytes.Length - HashSize;
            if (length < sizeof(uint) || !SHA256.HashData(bytes.AsSpan(0, length)).AsSpan().SequenceEqual(bytes.AsSpan(length))) return null;
            using var reader = new BinaryReader(new MemoryStream(bytes, 0, length), Encoding.UTF8);
            return reader.ReadUInt32() == Magic && reader.ReadString() == kind ? body(reader.ReadString(), reader) : null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }
}
