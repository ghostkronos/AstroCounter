namespace AstroCounter.UI.Pages;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AstroCounter.UI.ViewModels;

public partial class PhotosPage : UserControl
{
    public PhotosPage() => InitializeComponent();

    /// <summary>A click beside the photos gives the selection up. Buttons keep their clicks to themselves.</summary>
    private void Page_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at != null && at != sender; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at == SelectionBar || at is FrameworkElement { DataContext: PhotoCard }) return;
        }

        if (DataContext is MainViewModel { HasSelection: true } app) app.ClearSelectionCommand.Execute(null);
    }
}
