namespace AstroCounter.Core.Stellarium;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

/// <summary>
/// Reads and switches on Stellarium's Remote Control plugin in its settings file, as the user would do under
/// Configuration, Plugins. Only the two switches are changed, and a copy of the file is kept beside it.
/// </summary>
/// <param name="Exists">There is a settings file; Stellarium makes it when it is opened for the first time.</param>
/// <param name="LoadsPlugin">"Load at startup" of the plugin.</param>
/// <param name="StartsServer">"Enable automatically on startup" of the plugin's server.</param>
/// <param name="Port">The port the server listens on.</param>
/// <param name="AsksPassword">The server was given a password, which this app does not know.</param>
public sealed record StellariumSetup(bool Exists, bool LoadsPlugin, bool StartsServer, int Port, bool AsksPassword)
{
    public const int UsualPort = 8090;
    public const string CopyEnding = ".astrocounter-yedek";
    private const string Plugins = "plugins_load_at_startup", Remote = "RemoteControl";

    public bool IsReady => LoadsPlugin && StartsServer;

    /// <summary>Another folder with Stellarium's settings, for trials that must leave the user's own alone.</summary>
    public static string? OtherFolder => Environment.GetEnvironmentVariable("ASTROCOUNTER_STELLARIUM") is { Length: > 0 } folder ? folder : null;

    public static string UsualPath => Path.Combine(OtherFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Stellarium"), "config.ini");

    /// <summary>Stellarium keeps its settings in memory, so the file may only be changed while it is closed.</summary>
    public static bool IsRunning
    {
        get
        {
            var running = Process.GetProcessesByName("stellarium");
            foreach (var process in running) process.Dispose();
            return running.Length > 0;
        }
    }

    public static StellariumSetup Read(string? path = null)
    {
        path ??= UsualPath;
        try
        {
            if (File.Exists(path)) return Of(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then the usual port is tried.
        }

        return new(false, false, false, UsualPort, false);
    }

    public static StellariumSetup Of(string settings)
    {
        var lines = Split(settings);
        bool Is(string section, string key) => string.Equals(Value(lines, section, key), "true", StringComparison.OrdinalIgnoreCase);
        int port = int.TryParse(Value(lines, Remote, "port"), NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is > 0 and < 65536 ? p : UsualPort;
        return new(true, Is(Plugins, Remote), Is(Remote, "autostart"), port, Is(Remote, "use_password"));
    }

    /// <summary>The same settings with the plugin and its server switched on.</summary>
    public static string SwitchedOn(string settings)
    {
        string end = settings.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = Split(settings);
        Set(lines, Plugins, Remote, "true");
        Set(lines, Remote, "autostart", "true");
        return string.Join(end, lines);
    }

    /// <summary>Switches the plugin on in the file. The first copy of the file is kept, since it is the user's own.</summary>
    public static void SwitchOn(string? path = null)
    {
        path ??= UsualPath;
        string before = File.ReadAllText(path), after = SwitchedOn(before);
        if (after == before) return;
        if (!File.Exists(path + CopyEnding)) File.Copy(path, path + CopyEnding);
        string next = path + ".astrocounter-yeni";
        File.WriteAllText(next, after, new UTF8Encoding(false));
        File.Move(next, path, overwrite: true);
    }

    private static List<string> Split(string settings) => [.. settings.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')];

    private static bool IsHeader(string line, string section) => string.Equals(line.Trim(), $"[{section}]", StringComparison.OrdinalIgnoreCase);

    private static int Find(List<string> lines, string section, string key)
    {
        bool inside = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('[')) inside = IsHeader(line, section);
            else if (inside && line.IndexOf('=') is > 0 and var at && string.Equals(line[..at].Trim(), key, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private static string? Value(List<string> lines, string section, string key) =>
        Find(lines, section, key) is >= 0 and var i ? lines[i][(lines[i].IndexOf('=') + 1)..].Trim() : null;

    private static void Set(List<string> lines, string section, string key, string value)
    {
        int at = Find(lines, section, key);
        if (at >= 0)
        {
            if (!string.Equals(Value(lines, section, key), value, StringComparison.OrdinalIgnoreCase)) lines[at] = lines[at][..(lines[at].IndexOf('=') + 1)] + " " + value;
            return;
        }

        int header = lines.FindIndex(l => IsHeader(l, section));
        if (header >= 0)
        {
            lines.Insert(header + 1, $"{key} = {value}");
            return;
        }

        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        lines.AddRange([$"[{section}]", $"{key} = {value}", ""]);
    }
}
