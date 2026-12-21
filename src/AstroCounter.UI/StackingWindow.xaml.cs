namespace AstroCounter.UI;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Stacking;
using Microsoft.Win32;

/// <summary>Combines several photos of the same sky into one. Needs nothing but the photos; the rest is optional.</summary>
public partial class StackingWindow : Window
{
    private static readonly string[] Extensions = [".dng", ".fits", ".fit", ".fts", ".tif", ".tiff", ".png", ".jpg", ".jpeg", ".bmp"];
    private static readonly Brush Good = Frozen("#4ADE80"), Skipped = Frozen("#FBBF24"), Neutral = Frozen("#7DD3FC");

    private readonly bool _tr;
    private readonly Func<string, IReadOnlyList<string>, Task> _openInApp;
    private readonly ObservableCollection<Photo> _photos = [];
    private string[] _darks = [], _flats = [];
    private string _target;
    private string? _resultPath;
    private IReadOnlyList<string> _usedFrames = [];
    private CancellationTokenSource? _running;

    public sealed class Photo(string path) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string Name => System.IO.Path.GetFileName(Path);
        public string Status { get; private set; } = "";
        public Brush StatusColor { get; private set; } = Neutral;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Set(string status, Brush color)
        {
            (Status, StatusColor) = (status, color);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    public StackingWindow(Window owner, bool turkish, Func<string, IReadOnlyList<string>, Task> openInApp)
    {
        _tr = turkish;
        _openInApp = openInApp;

        // The button and slider styles live in the main window.
        Resources.MergedDictionaries.Add(owner.Resources);
        InitializeComponent();
        Owner = owner;
        Icon = owner.Icon;
        _target = NewTarget(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AstroCounter"));

        Title = T("Fotoğrafları birleştir (stackleme)", "Combine photos (stacking)");
        Heading.Text = T("Fotoğrafları birleştir", "Combine photos");
        Intro.Text = T(
            "Aynı yerin art arda çekilmiş fotoğraflarını ekleyin. Program yıldızları üst üste getirir, kumlanmayı azaltır, uydu izlerini siler. Ne kadar çok fotoğraf, o kadar temiz sonuç.",
            "Add photos taken one after another of the same sky. The stars are laid on top of each other, grain is reduced and satellite trails removed. The more photos, the cleaner the result.");
        AddButton.Content = T("Fotoğraf ekle", "Add photos");
        FolderButton.Content = T("Klasör ekle", "Add folder");
        ClearButton.Content = T("Listeyi temizle", "Clear list");
        EmptyText.Text = T(
            "Fotoğrafları ya da klasörü buraya sürükleyin.\nMercek kapağı kapalı çekilen karanlık kareler de aynı listede olabilir, program onları tanır.",
            "Drag photos or a folder here.\nDark frames taken with the lens covered can be in the same list; they are recognised.");
        Advanced.Header = T("Gelişmiş ayarlar (isteğe bağlı)", "Advanced settings (optional)");
        DarkButton.Content = T("Dark kareleri seç", "Choose dark frames");
        FlatButton.Content = T("Flat kareleri seç", "Choose flat frames");
        SkipBox.Content = T("Bulanık ya da bulutlu fotoğrafları kendiliğinden atla", "Leave out blurred or cloudy photos");
        GradientBox.Content = T("Kenar kararmasını ve şehir ışığını gider", "Even out dark corners and city light");
        StartButton.Content = T("Birleştir", "Combine");
        OpenButton.Content = T("Fotoğraflarıma ekle", "Add to my photos");
        ShowButton.Content = T("Klasörde göster", "Show in folder");
        CancelButton.Content = T("Durdur", "Stop");
        TargetButton.Content = T("Kayıt yeri", "Save to");

        PhotoList.ItemsSource = _photos;
        _photos.CollectionChanged += (_, _) => Refresh();
        Refresh();
    }

    private string T(string tr, string en) => _tr ? tr : en;

    private static Brush Frozen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static string NewTarget(string folder) => Path.Combine(folder, $"stack_{DateTime.Now:yyyy-MM-dd_HHmmss}.png");

    private void Refresh()
    {
        bool busy = _running != null;
        AddButton.IsEnabled = FolderButton.IsEnabled = Advanced.IsEnabled = TargetButton.IsEnabled = !busy;
        ClearButton.IsEnabled = !busy && _photos.Count > 0;
        StartButton.IsEnabled = !busy && _photos.Count >= 2;
        StartButton.Visibility = busy || _resultPath != null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = ShowButton.Visibility = !busy && _resultPath != null ? Visibility.Visible : Visibility.Collapsed;
        if (_resultPath == null)
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
        }

        EmptyText.Visibility = _photos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _photos.Count == 0 ? "" : T($"{_photos.Count} fotoğraf", $"{_photos.Count} photos");
        TargetText.Text = _target;
        TargetText.ToolTip = _target;
        DarkText.Text = _darks.Length == 0
            ? T("Sıcak pikselleri temizler. Mercek kapalıyken, aynı ayarlarla çekilir.", "Removes hot pixels. Taken with the lens covered and the same settings.")
            : T($"{_darks.Length} dark kare seçildi", $"{_darks.Length} dark frames chosen");
        FlatText.Text = _flats.Length == 0
            ? T("Toz lekelerini ve kenar kararmasını düzeltir. Düz, aydınlık bir yüzey çekilir.", "Corrects dust spots and dark corners. Taken of an even, bright surface.")
            : T($"{_flats.Length} flat kare seçildi", $"{_flats.Length} flat frames chosen");
        UpdateSigmaText();
    }

    private void UpdateSigmaText() => SigmaText.Text = T(
        $"Ayıklama gücü: {SigmaSlider.Value:0.0}. Küçük değer uydu izlerini daha sıkı siler, büyük değer daha çok veri korur.",
        $"Rejection: {SigmaSlider.Value:0.0}. Lower removes satellite trails more strictly, higher keeps more data.");

    private void Sigma_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SigmaText != null) UpdateSigmaText();
    }

    private string[] Choose(string title)
    {
        string mask = string.Join(";", Extensions.Select(e => "*" + e));
        var dialog = new OpenFileDialog { Title = title, Multiselect = true, Filter = $"{T("Fotoğraflar", "Photos")}|{mask}" };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : [];
    }

    private void AddPhotos_Click(object sender, RoutedEventArgs e) => Add(Choose(T("Birleştirilecek fotoğraflar", "Photos to combine")));

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Fotoğrafların bulunduğu klasör", "Folder with the photos") };
        if (dialog.ShowDialog(this) == true) Add([dialog.FolderName]);
    }

    private void Darks_Click(object sender, RoutedEventArgs e)
    {
        _darks = Choose(T("Dark kareler", "Dark frames"));
        Refresh();
    }

    private void Flats_Click(object sender, RoutedEventArgs e)
    {
        _flats = Choose(T("Flat kareler", "Flat frames"));
        Refresh();
    }

    /// <summary>Adds frames chosen in the main window.</summary>
    public void AddFrames(IReadOnlyList<string> paths)
    {
        if (_running != null)
        {
            MessageBox.Show(this, T(
                "Bir birleştirme sürüyor. Bitince bu kareleri yeniden ekleyin.",
                "Photos are being combined right now. Add these frames again when that is done."), Title);
            return;
        }

        Add(paths);
    }

    private void Add(IEnumerable<string> paths)
    {
        if (_running != null) return;
        var files = new List<string>();
        string? note = null;
        foreach (string path in paths)
        {
            if (!Directory.Exists(path))
            {
                if (IsPhoto(path)) files.Add(path);
                continue;
            }

            try
            {
                // Folders often hold finished pictures next to the originals; the originals are the many.
                var kinds = Directory.GetFiles(path).Where(IsPhoto).GroupBy(f => Path.GetExtension(f).ToLowerInvariant())
                    .OrderByDescending(g => g.Count()).ToList();
                if (kinds.Count == 0)
                {
                    note = T("Bu klasörde desteklenen fotoğraf yok.", "This folder holds no supported photos.");
                    continue;
                }

                files.AddRange(kinds[0].Order(StringComparer.OrdinalIgnoreCase));
                int rest = kinds.Skip(1).Sum(g => g.Count());
                if (rest > 0)
                {
                    note = T(
                        $"Yalnızca {kinds[0].Key} dosyaları eklendi; klasördeki diğer {rest} görsel alınmadı.",
                        $"Only the {kinds[0].Key} files were added; {rest} other pictures in the folder were left out.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                note = T("Klasör okunamadı.", "The folder could not be read.");
            }
        }

        var known = _photos.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ForgetResult();
        foreach (string file in files.Where(known.Add)) _photos.Add(new Photo(file));
        StatusText.Text = note ?? "";
        Refresh();
    }

    private static bool IsPhoto(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>A changed list no longer belongs to the finished picture.</summary>
    private void ForgetResult()
    {
        if (_resultPath == null) return;
        _resultPath = null;
        _target = NewTarget(Path.GetDirectoryName(_target)!);
        foreach (var p in _photos) p.Set("", Neutral);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ForgetResult();
        StatusText.Text = "";
        _photos.Clear();
        Refresh();
    }

    private void PhotoList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || _running != null || PhotoList.SelectedItems.Count == 0) return;
        ForgetResult();
        foreach (var p in PhotoList.SelectedItems.Cast<Photo>().ToList()) _photos.Remove(p);
        Refresh();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _running == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Add(paths);
        e.Handled = true;
    }

    private void Target_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = T("Sonuç nereye kaydedilsin?", "Where should the result be saved?"),
            Filter = "PNG|*.png",
            FileName = Path.GetFileName(_target),
        };
        string folder = Path.GetDirectoryName(_target)!;
        if (Directory.Exists(folder)) dialog.InitialDirectory = folder;
        if (dialog.ShowDialog(this) != true) return;
        if (_photos.Any(p => string.Equals(p.Path, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = T("Sonuç, listedeki bir fotoğrafın üzerine kaydedilemez.", "The result cannot replace a photo in the list.");
            return;
        }

        ForgetResult();
        _target = dialog.FileName;
        Refresh();
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        foreach (var p in _photos) p.Set("", Neutral);
        _running = new CancellationTokenSource();
        Progress.Value = 0;
        Refresh();
        var progress = new Progress<StackingProgress>(p =>
        {
            if (_running == null) return;
            Progress.Value = Math.Max(Progress.Value, p.Fraction);
            StatusText.Text = p.Message;
        });

        string message;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
            var options = new StackingOptions(
                _photos.Select(p => p.Path).ToList(), _target, _darks, _flats, (float)SigmaSlider.Value,
                SkipBox.IsChecked == true, GradientBox.IsChecked == true);
            var result = await ImageStacker.StackAsync(options, progress, _running.Token);
            ShowResult(result);
            message = Summary(result);
        }
        catch (OperationCanceledException)
        {
            message = T("Durduruldu. Hiçbir dosya değişmedi.", "Stopped. No file was changed.");
        }
        catch (StackingException ex)
        {
            message = ex.Message;
        }
        catch (Exception ex)
        {
            message = T($"Birleştirme tamamlanamadı: {ex.Message}", $"The photos could not be combined: {ex.Message}");
        }

        _running.Dispose();
        _running = null;
        StatusText.Text = message;
        Refresh();
    }

    private void ShowResult(StackingResult result)
    {
        var byPath = result.Frames.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var p in _photos)
        {
            if (!byPath.TryGetValue(p.Path, out var f)) continue;
            if (f.IsDark) p.Set(T("Dark kare olarak kullanıldı", "Used as a dark frame"), Neutral);
            else if (f.Used) p.Set(T("Kullanıldı", "Used"), Good);
            else p.Set(T($"Atlandı: {f.Problem}", $"Left out: {f.Problem}"), Skipped);
        }

        _resultPath = result.PreviewPath;
        _usedFrames = result.Frames.Where(f => f.Used).Select(f => f.Path).ToList();
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = 660;
        picture.UriSource = new Uri(result.PreviewPath);
        picture.EndInit();
        PreviewImage.Source = picture;
        PreviewPanel.Visibility = Visibility.Visible;
    }

    private string Summary(StackingResult r)
    {
        int used = r.Frames.Count(f => f.Used), darks = r.Frames.Count(f => f.IsDark), left = r.Frames.Count - used - darks;
        string text = T(
            $"Hazır: {used} fotoğraf birleştirildi, kumlanma {r.NoiseReduction:0.0} kat azaldı.",
            $"Done: {used} photos combined, {r.NoiseReduction:0.0} times less grain.");
        if (darks > 0) text += T($" {darks} dark kare tanındı.", $" {darks} dark frames recognised.");
        if (left > 0) text += T($" {left} fotoğraf atlandı, nedeni listede.", $" {left} photos were left out; the list says why.");
        return text;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        StatusText.Text = T("Durduruluyor…", "Stopping…");
        _running?.Cancel();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_resultPath == null) return;
        string path = _resultPath;
        Close();
        await _openInApp(path, _usedFrames);
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_resultPath != null) Process.Start("explorer.exe", $"/select,\"{_resultPath}\"");
    }

    private void Window_Closing(object? sender, CancelEventArgs e) => _running?.Cancel();
}
