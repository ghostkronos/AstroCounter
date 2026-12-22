namespace AstroCounter.UI;

using System;
using System.Diagnostics;
using System.IO;
using AstroCounter.Core.Library;

/// <summary>
/// Maps that others made. Each is shown in a window of its own with a library of its own, so the user's photos and map
/// stay as they are and both can be looked at side by side.
/// </summary>
public static class SharedMaps
{
    private const string Variable = "ASTROCOUNTER_DATA", FolderName = "maps";

    /// <summary>The name of the map shown in this window; null when it is the user's own.</summary>
    public static string? Title { get; } = MapFile.TitleOf(LibraryStore.DefaultFolder);

    /// <summary>Also from the window of a map, further maps go beside it and not into it.</summary>
    private static string Folder
    {
        get
        {
            string own = LibraryStore.DefaultFolder;
            return MapFile.TitleOf(own) != null && Path.GetDirectoryName(own) is { } maps ? maps : Path.Combine(own, FolderName);
        }
    }

    /// <summary>Unpacks a map and shows it in a new window.</summary>
    public static string OpenBeside(string file)
    {
        var (folder, title) = MapFile.Unpack(file, Folder, LibraryStore.SettingsIn(LibraryStore.DefaultFolder));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.Environment[Variable] = folder;
        Process.Start(start)?.Dispose();
        return title;
    }

    /// <summary>The app was started with a map: this window shows it. Called before the window is made.</summary>
    public static void OpenHere(string file)
    {
        try
        {
            Environment.SetEnvironmentVariable(Variable, MapFile.Unpack(file, Folder, LibraryStore.SettingsIn(LibraryStore.DefaultFolder)).Folder);
        }
        catch (Exception e) when (e is MapFile.UnreadableException or IOException or UnauthorizedAccessException)
        {
            System.Windows.MessageBox.Show($"Bu harita açılamadı. / This map could not be opened.\n{file}", "AstroCounter");
        }
    }
}
