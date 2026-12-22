namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.UI.ViewModels;

/// <summary>
/// The one menu of a photo, the same on its card, on the map and on its own page. <c>PhotoMenu.For</c> gives an element
/// this menu for the right mouse button; with <c>PhotoMenu.OnClick</c> a button opens it with a click too.
/// </summary>
public static class PhotoMenu
{
    /// <summary>A <see cref="PhotoCard"/>, <see cref="PhotoItem"/> or <see cref="MosaicPanel"/>.</summary>
    public static readonly DependencyProperty ForProperty =
        DependencyProperty.RegisterAttached("For", typeof(object), typeof(PhotoMenu), new PropertyMetadata(null, OnForChanged));

    public static object? GetFor(DependencyObject d) => d.GetValue(ForProperty);
    public static void SetFor(DependencyObject d, object? value) => d.SetValue(ForProperty, value);

    public static readonly DependencyProperty OnClickProperty =
        DependencyProperty.RegisterAttached("OnClick", typeof(bool), typeof(PhotoMenu), new PropertyMetadata(false, OnOnClickChanged));

    public static bool GetOnClick(DependencyObject d) => (bool)d.GetValue(OnClickProperty);
    public static void SetOnClick(DependencyObject d, bool value) => d.SetValue(OnClickProperty, value);

    private static void OnForChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || element.ContextMenu != null) return;
        // Filled when it opens: what a photo can do changes with the map and the selection.
        element.ContextMenu = new ContextMenu();
        element.ContextMenuOpening += (_, args) => args.Handled = !Fill(element.ContextMenu, element);
    }

    private static void OnOnClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ButtonBase button) button.Click += (_, _) => OpenBelow(button);
    }

    private static void OpenBelow(ButtonBase button)
    {
        if (button.ContextMenu is not { } menu || !Fill(menu, button)) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Opens the menu of a photo of the map at the mouse.</summary>
    public static void Open(FrameworkElement place, MosaicPanel panel)
    {
        var menu = new ContextMenu { PlacementTarget = place, Placement = PlacementMode.MousePoint };
        if (Window.GetWindow(place)?.DataContext is MainViewModel vm && vm.Library.Find(panel) is { } photo && Fill(menu, place, vm, photo)) menu.IsOpen = true;
    }

    private static bool Fill(ContextMenu menu, FrameworkElement place)
    {
        if (Window.GetWindow(place)?.DataContext is not MainViewModel vm) return false;
        var photo = GetFor(place) switch
        {
            PhotoCard card => card.Photo,
            PhotoItem item => item,
            MosaicPanel panel => vm.Library.Find(panel),
            _ => null,
        };
        return photo != null && Fill(menu, place, vm, photo);
    }

    private static bool Fill(ContextMenu menu, FrameworkElement place, MainViewModel vm, PhotoItem photo)
    {
        // The start page and the photo page show no selection, so there the menu means the one photo.
        IReadOnlyList<PhotoItem> photos = vm.Page is AppPage.Photos or AppPage.Sky ? vm.TargetsOf(photo) : [photo];
        bool free = !vm.IsExporting;
        menu.Style = (Style)place.FindResource("PhotoMenuStyle");
        menu.Items.Clear();

        if (photos.Count > 1) menu.Items.Add(new MenuItem { Header = vm.SelectionText, Style = (Style)place.FindResource("PhotoMenuTitleStyle") });
        if (photos.Count == 1 && !vm.IsPhotoPage) Add(vm.L_OpenPhoto, "\uE8A7", !photo.IsMissing, () => vm.OpenPhoto(photo));
        if (photos.Any(p => !p.IsMissing && !vm.Library.IsOnMap(p))) Add(vm.L_AddToMap, "\uE710", free && photos.Any(vm.CanGoOnMap), () => vm.AddToMap(photos));
        if (photos.Any(vm.Library.IsOnMap))
        {
            Add(vm.L_ShowOnSky, "\uE774", true, () => vm.ShowOnMap([.. photos]));
            Add(vm.L_TakeOffMap, "\uE738", free, () => vm.TakeAway(photos, fromLibrary: false), vm.IsSkyPage ? vm.L_DeleteKey : null);
        }

        if (photos.Count == 1) Add(vm.L_SharePhoto, "\uE72D", !photo.IsMissing, () => vm.OpenPhoto(photo, PhotoStep.Share));
        menu.Items.Add(new Separator { Style = (Style)place.FindResource("PhotoMenuLineStyle") });
        Add(vm.L_RemovePhoto, "\uE74D", free, () => vm.TakeAway(photos, fromLibrary: true), vm.L_FileStays);
        return true;

        void Add(string text, string glyph, bool enabled, Action action, string? note = null)
        {
            var item = new MenuItem
            {
                Header = text, Tag = glyph, IsEnabled = enabled, InputGestureText = note ?? "",
                Style = (Style)place.FindResource("PhotoMenuItemStyle"),
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }
}
