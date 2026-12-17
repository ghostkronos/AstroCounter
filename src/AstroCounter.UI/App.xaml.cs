using System.Configuration;
using System.Data;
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

        // Commands run async handlers; an exception escaping one would otherwise terminate the process.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            bool tr = AstroCounter.Core.Astrometry.CataloguePlateSolver.UseTurkishLanguage;
            MessageBox.Show(
                (tr ? "Beklenmeyen bir hata oluştu:\n" : "An unexpected error occurred:\n") + args.Exception.Message,
                "AstroCounter",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
    }
}

