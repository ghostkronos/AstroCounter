namespace AstroCounter.UI;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AstroCounter.Core.Library;
using AstroCounter.Core.Updates;

/// <summary>
/// The app was started from a freshly fetched package to take the place of the version before it. No main window is
/// opened; see <see cref="AppUpdater.StartInstalling"/>.
/// </summary>
internal static class InstallingUpdate
{
    public static bool IsAskedFor(string[] args) => args.Length == 4 && args[0] == AppUpdater.InstallArgument;

    public static async Task RunAsync(string[] args, Action<Exception> log)
    {
        string program = args[1], exe = Path.Combine(program, AppUpdater.ProgramName);
        bool startsAgain = args[3] == "1";
        if (!int.TryParse(args[2], out int before) || !File.Exists(exe)) return;
        var window = startsAgain ? MakeWindow() : null;
        window?.Show();
        var version = typeof(App).Assembly.GetName().Version!;
        using var updater = new AppUpdater(LibraryStore.DefaultFolder, version);
        try
        {
            // Another window, such as a map that someone shared, may still be using the files.
            bool isFree = await Task.Run(() => WaitForEnd(before, exe));
            if (isFree)
            {
                await Task.Run(() => AppUpdater.Install(AppContext.BaseDirectory, program));
                updater.Notes = updater.Notes with { Installed = updater.Current, Failed = null };
                TellWindows(program, updater.Current.ToString(3));
            }
            else updater.Notes = updater.Notes with { Failed = null };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log(e);
            updater.Notes = updater.Notes with { Failed = updater.Current };
        }

        if (startsAgain) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = program })?.Dispose();
        window?.Close();
    }

    /// <summary>If the app came with the setup program, Windows lists it with its version. The key is the AppId in installer/AstroCounter.iss.</summary>
    private static void TellWindows(string program, string version)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C1B7E0B-6A53-4C0B-9E0D-3B1D6E5B2A41}_is1", writable: true);
            if (key?.GetValue("InstallLocation") is string place && string.Equals(Path.TrimEndingDirectorySeparator(place), Path.TrimEndingDirectorySeparator(program), StringComparison.OrdinalIgnoreCase)) key.SetValue("DisplayVersion", version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Only the number in that list stays the old one.
        }
    }

    private static bool WaitForEnd(int before, string exe)
    {
        for (int i = 0; i < 120; i++)
        {
            if (!IsRunning()) return true;
            Thread.Sleep(500);
        }

        return false;

        bool IsRunning()
        {
            bool found = false;
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId || found) continue;
                    if (process.Id == before) found = true;
                    else if (process.ProcessName == Path.GetFileNameWithoutExtension(exe)) found = PathOf(process) is not { } path || string.Equals(path, exe, StringComparison.OrdinalIgnoreCase);
                }
            }

            return found;
        }
    }

    private static string? PathOf(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static Window MakeWindow()
    {
        bool tr = LibraryStore.SettingsIn(LibraryStore.DefaultFolder)?.Turkish == true;
        var app = Application.Current;
        return new Window
        {
            Title = "AstroCounter", Width = 420, Height = 170, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = (Brush)app.FindResource("Ground"), Foreground = (Brush)app.FindResource("Star"), FontFamily = (FontFamily)app.FindResource("TextFont"),
            Content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 32, 0),
                Children =
                {
                    new TextBlock { Text = tr ? "Yeni sürüm kuruluyor…" : "Installing the new version…", FontSize = 17 },
                    new TextBlock { Text = tr ? "Birazdan kendiliğinden açılır. Fotoğraflarınız ve haritanız yerinde." : "It opens by itself in a moment. Your photos and your map stay.", Style = (Style)app.FindResource("Note"), Margin = new Thickness(0, 6, 0, 16) },
                    new ProgressBar { IsIndeterminate = true, Height = 3 },
                },
            },
        };
    }
}
