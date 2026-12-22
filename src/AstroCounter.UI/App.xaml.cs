using System.Configuration;
using System.IO;
using System.Threading;
using System.Windows;

namespace AstroCounter.UI;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (InstallingUpdate.IsAskedFor(e.Args))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            InstallUpdate(e.Args);
            return;
        }

        SessionEnding += (_, _) => IsWindowsEnding = true;
        if (Array.Find(e.Args, a => a.EndsWith(AstroCounter.Core.Library.MapFile.Extension, StringComparison.OrdinalIgnoreCase)) is { } map) SharedMaps.OpenHere(map);

        // Commands run async handlers; an exception escaping one would otherwise terminate the process.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            Log(args.Exception);
            bool tr = AstroCounter.Core.Astrometry.CataloguePlateSolver.UseTurkishLanguage;
            MessageBox.Show(
                (tr ? "Beklenmeyen bir hata oluştu:\n" : "An unexpected error occurred:\n") + args.Exception.Message,
                "AstroCounter",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };
        new MainWindow().Show();
    }

    /// <summary>Windows is shutting down: nothing that takes time may be started any more.</summary>
    public static bool IsWindowsEnding { get; private set; }

    private async void InstallUpdate(string[] args)
    {
        try
        {
            await InstallingUpdate.RunAsync(args, Log);
        }
        catch (Exception e)
        {
            Log(e);
        }

        Shutdown();
    }

    private static readonly Lock LogGate = new();

    /// <summary>Notes where an error came from, on this computer only, so that it can be found later.</summary>
    private static void Log(Exception error)
    {
        try
        {
            lock (LogGate)
            {
                string folder = AstroCounter.Core.Library.LibraryStore.DefaultFolder;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "errors.log");
                // Only the latest matter.
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}{error}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The message box is still shown.
        }
    }
}

