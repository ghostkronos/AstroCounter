namespace AstroCounter.Core.Updates;

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>A published version of the app.</summary>
public sealed record AppRelease(Version Version, Uri Address, long Size, string Sha256);

/// <summary>What is kept about updates between two runs.</summary>
/// <param name="Automatic">New versions are fetched and installed without asking.</param>
/// <param name="LastCheck">When the list of versions was last looked at.</param>
/// <param name="Installed">The version installed last, until the user was told of it.</param>
/// <param name="Failed">A version that could not be installed; it is not tried again by itself.</param>
public sealed record UpdateNotes(bool Automatic = true, DateTime LastCheck = default, Version? Installed = null, Version? Failed = null);

/// <summary>
/// Looks for new versions among the releases of the project on GitHub, fetches them and puts them in place of the
/// running one. Photos, map and settings are kept in another folder and are never touched. Nothing about the user is sent.
/// </summary>
public sealed class AppUpdater : IDisposable
{
    public const string ProgramName = "AstroCounter.UI.exe", InstallArgument = "--install-update";
    private const string Releases = "https://api.github.com/repos/ghostkronos/AstroCounter/releases/latest";
    private const string Downloads = "https://github.com/ghostkronos/AstroCounter/releases/download/";
    private const string NewFolder = ".astrocounter-new", OldFolder = ".astrocounter-old", ReadyFile = "ready";
    private const long LargestDownload = 2L << 30;

    private readonly string _data;
    private readonly HttpClient _client;
    private readonly Uri _releases;
    private readonly string _downloads;

    /// <param name="data">The folder with the user's library.</param>
    /// <param name="current">The version that is running.</param>
    /// <param name="handler">For tests.</param>
    public AppUpdater(string data, Version current, HttpMessageHandler? handler = null)
    {
        _data = data;
        Current = Plain(current);
        _client = handler == null ? new HttpClient() : new HttpClient(handler);
        _client.Timeout = Timeout.InfiniteTimeSpan;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("AstroCounter");
        // For trials, and only from this computer: anything else would let others decide what is installed.
        bool isTrial = Uri.TryCreate(Environment.GetEnvironmentVariable("ASTROCOUNTER_UPDATES"), UriKind.Absolute, out var trial) && trial is { IsLoopback: true, Scheme: "http" };
        _releases = isTrial ? trial! : new Uri(Releases);
        _downloads = isTrial ? trial!.GetLeftPart(UriPartial.Authority) + "/" : Downloads;
    }

    public Version Current { get; }
    private string Folder => Path.Combine(_data, "update");
    private string NotesFile => Path.Combine(_data, "update.json");

    public static Version Plain(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public UpdateNotes Notes
    {
        get
        {
            try
            {
                if (File.Exists(NotesFile)) return JsonSerializer.Deserialize<UpdateNotes>(File.ReadAllText(NotesFile)) ?? new();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // Then as at the first start.
            }

            return new();
        }
        set
        {
            Directory.CreateDirectory(_data);
            string next = NotesFile + ".new";
            File.WriteAllText(next, JsonSerializer.Serialize(value));
            File.Move(next, NotesFile, overwrite: true);
        }
    }

    /// <summary>The latest release, or null when there is none newer than this version.</summary>
    public async Task<AppRelease?> FindAsync(CancellationToken cancel = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        string text = await _client.GetStringAsync(_releases, limit.Token).ConfigureAwait(false);
        return Read(text, _downloads) is { } release && release.Version > Current ? release : null;
    }

    /// <summary>
    /// Reads GitHub's answer. A release without a zip package, or without the checksum GitHub gives for it, cannot be
    /// installed and counts as none.
    /// </summary>
    internal static AppRelease? Read(string json, string downloads = Downloads)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (IsTrue(root, "draft") || IsTrue(root, "prerelease")) return null;
        if (!Version.TryParse(Text(root, "tag_name").TrimStart('v', 'V', '.'), out var version) || !root.TryGetProperty("assets", out var assets)) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            string address = Text(asset, "browser_download_url"), digest = Text(asset, "digest");
            if (!Text(asset, "name").EndsWith("win-x64.zip", StringComparison.OrdinalIgnoreCase) || !address.StartsWith(downloads, StringComparison.Ordinal)) continue;
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71) continue;
            if (!asset.TryGetProperty("size", out var size) || !size.TryGetInt64(out long bytes) || bytes is <= 0 or > LargestDownload) continue;
            return new(Plain(version), new Uri(address), bytes, digest[7..]);
        }

        return null;

        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        static bool IsTrue(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }

    private string PackageOf(Version version) => Path.Combine(Folder, version.ToString(3));

    /// <summary>A version that was fetched before and only has to be installed.</summary>
    public Version? FindReady() => !Directory.Exists(Folder) ? null : Directory.GetDirectories(Folder)
        .Where(d => File.Exists(Path.Combine(d, ReadyFile)))
        .Select(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : null)
        .Where(v => v != null && v > Current).Max();

    /// <summary>Fetches a version and unpacks it beside the library. It is only used if its checksum is right.</summary>
    public async Task FetchAsync(AppRelease release, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        string package = PackageOf(release.Version), zip = package + ".zip";
        if (File.Exists(Path.Combine(package, ReadyFile))) return;
        if (Directory.Exists(package)) Directory.Delete(package, recursive: true);
        Directory.CreateDirectory(Folder);
        try
        {
            using (var answer = await _client.GetAsync(release.Address, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
            {
                answer.EnsureSuccessStatusCode();
                using var from = await answer.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                using var to = File.Create(zip);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 17];
                long done = 0;
                while (true)
                {
                    // A connection that has died says nothing about it.
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    limit.CancelAfter(TimeSpan.FromSeconds(60));
                    int n = await from.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    done += n;
                    if (done > release.Size) throw new InvalidDataException("The download is larger than announced.");
                    hash.AppendData(buffer, 0, n);
                    await to.WriteAsync(buffer.AsMemory(0, n), cancel).ConfigureAwait(false);
                    progress?.Report(100.0 * done / release.Size);
                }

                if (done != release.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The download is damaged.");
                }
            }

            await Task.Run(() => ZipFile.ExtractToDirectory(zip, package), cancel).ConfigureAwait(false);
            if (!File.Exists(Path.Combine(package, ProgramName))) throw new InvalidDataException("The package does not hold the app.");
            File.WriteAllText(Path.Combine(package, ReadyFile), "");
        }
        catch
        {
            if (Directory.Exists(package)) TryDelete(package);
            throw;
        }
        finally
        {
            File.Delete(zip);
        }
    }

    /// <summary>
    /// Starts the fetched version, which waits until this one has closed and then takes its place. The new program does
    /// that itself, since a running one cannot replace itself; so it is also certain to run on this computer.
    /// </summary>
    public void StartInstalling(Version version, string program, bool startsAgain)
    {
        // The library is only read by the new version, but it is the user's work: a copy of it as it was stays.
        string library = Path.Combine(_data, "library.json");
        if (File.Exists(library)) File.Copy(library, Path.Combine(_data, "library.before-update.json"), overwrite: true);
        // Taken back by the new version once it is in place; so one that cannot even start is not tried again and again.
        Notes = Notes with { Failed = version };
        string package = PackageOf(version);
        var start = new ProcessStartInfo(Path.Combine(package, ProgramName)) { UseShellExecute = false, WorkingDirectory = package };
        foreach (string argument in (string[])[InstallArgument, program, Environment.ProcessId.ToString(), startsAgain ? "1" : "0"]) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }

    /// <summary>
    /// Copies a package over the program in another folder. Files that do not belong to the app are left alone. If
    /// anything goes wrong, everything is as it was before.
    /// </summary>
    public static void Install(string package, string program)
    {
        string fresh = Path.Combine(program, NewFolder), old = Path.Combine(program, OldFolder);
        CleanUp(program);
        if (Directory.Exists(old)) throw new IOException($"{old} is in use.");
        var files = Directory.GetFiles(package, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(package, f)).Where(f => f != ReadyFile).ToList();
        var moved = new System.Collections.Generic.List<string>();
        var placed = new System.Collections.Generic.List<string>();
        try
        {
            // The slow part first, beside the program: a full disk is noticed before anything was changed.
            foreach (string file in files) Copy(Path.Combine(package, file), Path.Combine(fresh, file));
            foreach (string file in files)
            {
                string target = Path.Combine(program, file);
                if (File.Exists(target))
                {
                    Move(target, Path.Combine(old, file));
                    moved.Add(file);
                }

                Move(Path.Combine(fresh, file), target);
                placed.Add(file);
            }
        }
        catch
        {
            foreach (string file in placed) File.Delete(Path.Combine(program, file));
            foreach (string file in moved) File.Move(Path.Combine(old, file), Path.Combine(program, file), overwrite: true);
            CleanUp(program);
            throw;
        }

        CleanUp(program);

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
        }

        static void Move(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            for (int i = 0; ; i++)
            {
                try
                {
                    File.Move(from, to);
                    return;
                }
                catch (Exception e) when (i < 20 && e is (IOException or UnauthorizedAccessException))
                {
                    // A virus scanner may still be looking at it.
                    Thread.Sleep(250);
                }
            }
        }
    }

    private static void CleanUp(string program)
    {
        TryDelete(Path.Combine(program, NewFolder));
        TryDelete(Path.Combine(program, OldFolder));
    }

    /// <summary>Removes packages that are installed by now.</summary>
    public void RemoveOld(string program)
    {
        CleanUp(program);
        if (!Directory.Exists(Folder)) return;
        foreach (string package in Directory.GetDirectories(Folder))
        {
            if (!Version.TryParse(Path.GetFileName(package), out var v) || v <= Current || !File.Exists(Path.Combine(package, ReadyFile))) TryDelete(package);
        }
    }

    /// <summary>Whether files can be written beside the program; not in C:\Program Files, for instance.</summary>
    public static bool CanWriteTo(string program)
    {
        try
        {
            string probe = Path.Combine(program, ".astrocounter-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still in use; it goes at the next start.
        }
    }

    public void Dispose() => _client.Dispose();
}
