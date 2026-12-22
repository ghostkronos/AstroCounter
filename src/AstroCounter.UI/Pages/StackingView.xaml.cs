namespace AstroCounter.UI.Pages;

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
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Library;
using AstroCounter.Core.Stacking;
using AstroCounter.UI.ViewModels;
using Microsoft.Win32;

/// <summary>Combines several photos of the same sky into one. Needs nothing but the photos; the rest is optional.</summary>
public partial class StackingView : UserControl
{
    private static readonly string[] Extensions = [".dng", ".fits", ".fit", ".fts", ".tif", ".tiff", ".png", ".jpg", ".jpeg", ".bmp"];
    private static readonly Brush Good = Frozen("#86D3B4"), Skipped = Frozen("#F3BC74"), Neutral = Frozen("#B9BBC0");

    private readonly ObservableCollection<Photo> _photos = [];
    private string[] _darks = [], _flats = [];
    private string _target;
    private StackingResult? _result;
    private bool _isTaking, _isFilling;
    // The photo whose frames are listed, and whether combining renews it or makes a new one.
    private string? _photoId;
    private bool _renews;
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

    public StackingView()
    {
        InitializeComponent();
        _target = NewTarget(DefaultFolder);
        PhotoList.ItemsSource = _photos;
        _photos.CollectionChanged += (_, _) => Refresh();
        DataContextChanged += (_, _) => Connect();
    }

    private static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AstroCounter");
    private PhotoViewModel? Vm => DataContext as PhotoViewModel;

    private void Connect()
    {
        if (Vm is not { } vm) return;
        vm.StackingOpened += Open;
        vm.App.PropertyChanged += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName)) SetTexts();
        };
        SetTexts();
    }

    /// <summary>The language can be switched at any time, also while frames are being combined.</summary>
    private void SetTexts()
    {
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
        MapButton.Content = T("Haritaya ekle", "Add to map");
        LightButton.Content = T("Işığı düzenle", "Adjust the light");
        ShowButton.Content = T("Klasörde göster", "Show in folder");
        CancelButton.Content = T("Durdur", "Stop");
        TargetButton.Content = T("Kayıt yeri", "Save to");
        if (_result != null)
        {
            ShowFrames(_result);
            Say(Summary(_result));
        }
        else if (_said is { } said)
        {
            Say(said.Tr, said.En);
        }

        Refresh();
    }

    /// <summary>Lists the frames of a photo, or takes new ones. A finished or running stack of the same photo is left as it is.</summary>
    private void Open(PhotoItem? photo, IReadOnlyList<string> frames)
    {
        if (_running != null)
        {
            if (frames.Count > 0) Say("Bir birleştirme sürüyor. Bitince bu kareleri yeniden ekleyin.", "Photos are being combined right now. Add these frames again when that is done.");
            return;
        }

        if (photo != null && photo.Id == _photoId) return;
        // Frames gathered for a new stack stay until it is made.
        if (photo != null || _photoId != null || _result != null) StartOver(photo);
        if (frames.Count > 0) Add(frames);
    }

    private void StartOver(PhotoItem? photo)
    {
        _isFilling = true;
        _result = null;
        _photos.Clear();
        _photoId = photo?.Id;
        _renews = photo is { IsStack: true };
        var recipe = photo?.Recipe ?? new StackRecipe([], []);
        (_darks, _flats) = (recipe.Darks.Where(File.Exists).ToArray(), recipe.Flats.Where(File.Exists).ToArray());
        SigmaSlider.Value = recipe.RejectionSigma;
        SkipBox.IsChecked = recipe.SkipBadFrames;
        GradientBox.IsChecked = recipe.ReduceGradient;
        Say("");
        _target = NewTarget(_renews && Path.GetDirectoryName(photo!.FilePath) is { } folder && Directory.Exists(folder) ? folder : DefaultFolder);
        _isFilling = false;

        if (_renews)
        {
            var there = photo!.SourceFrames.Where(File.Exists).ToList();
            foreach (string f in there) _photos.Add(new Photo(f));
            int gone = photo.SourceFrames.Count - there.Count + recipe.Darks.Count + recipe.Flats.Count - _darks.Length - _flats.Length;
            if (gone > 0) Say($"{gone} karenin dosyası yerinde değil; listeye alınmadı.", $"The files of {gone} frames are gone; they were left out.");
        }
        else if (photo?.FilePath is { } path)
        {
            _photos.Add(new Photo(path));
            Say("Bu fotoğrafla birleştirmek için aynı yerin başka karelerini ekleyin.", "To combine this photo, add more frames of the same sky.");
        }

        Refresh();
    }

    private void Say(string tr, string en)
    {
        Say(T(tr, en));
        _said = (tr, en);
    }

    private void Say(string text)
    {
        _said = null;
        Motion.SetText(StatusText, text);
        Motion.SetText(WorkText, text);
        StatusArea.Open = _running == null && text.Length > 0;
        if (Vm != null) Vm.App.StackingText = text;
    }

    private void ShowPercent(double percent)
    {
        Vm!.App.StackingPercent = percent;
        WorkStars.Percent = percent;
        WorkPercent.Text = Tr ? $"%{percent:0}" : $"{percent:0}%";
    }

    /// <summary>Stops a running stack, at closing.</summary>
    public void Stop() => _running?.Cancel();

    private (string Tr, string En)? _said;
    private bool Tr => Vm?.App.IsTurkish ?? true;
    private string T(string tr, string en) => Tr ? tr : en;

    private static Brush Frozen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static string NewTarget(string folder) => Path.Combine(folder, $"stack_{DateTime.Now:yyyy-MM-dd_HHmmss}.png");

    private void Refresh()
    {
        if (_isFilling) return;
        bool busy = _running != null;
        AddButton.IsEnabled = FolderButton.IsEnabled = Advanced.IsEnabled = TargetButton.IsEnabled = !busy;
        ClearButton.IsEnabled = !busy && _photos.Count > 0;
        StartButton.IsEnabled = !busy && _photos.Count >= 2;
        StartSlot.Open = !busy && _result == null;
        CancelSlot.Open = busy && !_isTaking;
        ResultSlot.Open = !busy && _result != null;
        Motion.SetShown(WorkArea, busy);
        Motion.SetShown(ListArea, !busy);
        StatusArea.Open = !busy && StatusText.Text.Length > 0;
        StartButton.Content = _renews ? T("Yeniden birleştir", "Combine again") : T("Birleştir", "Combine");
        if (_result == null)
        {
            PreviewPanel.Open = false;
        }

        Motion.SetShown(EmptyArea, _photos.Count == 0);
        CountText.Text = _photos.Count == 0 ? "" : T($"{_photos.Count} fotoğraf", _photos.Count == 1 ? "1 photo" : $"{_photos.Count} photos");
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
        if (SigmaText == null || _isFilling) return;
        ForgetResult();
        Refresh();
    }

    private void Setting_Click(object sender, RoutedEventArgs e)
    {
        ForgetResult();
        Refresh();
    }

    private string[] Choose(string title)
    {
        string mask = string.Join(";", Extensions.Select(e => "*" + e));
        var dialog = new OpenFileDialog { Title = title, Multiselect = true, Filter = $"{T("Fotoğraflar", "Photos")}|{mask}" };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileNames : [];
    }

    private void AddPhotos_Click(object sender, RoutedEventArgs e) => Add(Choose(T("Birleştirilecek fotoğraflar", "Photos to combine")));

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Fotoğrafların bulunduğu klasör", "Folder with the photos") };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) Add([dialog.FolderName]);
    }

    private void Darks_Click(object sender, RoutedEventArgs e)
    {
        ForgetResult();
        _darks = Choose(T("Dark kareler", "Dark frames"));
        Refresh();
    }

    private void Flats_Click(object sender, RoutedEventArgs e)
    {
        ForgetResult();
        _flats = Choose(T("Flat kareler", "Flat frames"));
        Refresh();
    }

    /// <summary>Adds photos and folders, for example ones dropped on the window.</summary>
    public void Add(IEnumerable<string> paths)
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
        Say(note ?? "");
        Refresh();
    }

    private static bool IsPhoto(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>A changed list no longer belongs to the finished picture.</summary>
    private void ForgetResult()
    {
        if (_result == null) return;
        _result = null;
        _target = NewTarget(Path.GetDirectoryName(_target)!);
        foreach (var p in _photos) p.Set("", Neutral);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ForgetResult();
        Say("");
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
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        if (_photos.Any(p => string.Equals(p.Path, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            Say("Sonuç, listedeki bir fotoğrafın üzerine kaydedilemez.", "The result cannot replace a photo in the list.");
            return;
        }

        ForgetResult();
        _target = dialog.FileName;
        Refresh();
    }

    private async void Start_Click(object sender, RoutedEventArgs e) => await StartAsync();

    public async Task StartAsync()
    {
        if (_running != null || _photos.Count < 2 || Vm is not { } vm) return;
        foreach (var p in _photos) p.Set("", Neutral);
        _running = new CancellationTokenSource();
        vm.IsStacking = true;
        ShowPercent(0);
        Say($"Fotoğraflar okunuyor (0/{_photos.Count})", $"Reading the photos (0/{_photos.Count})");
        Refresh();
        var progress = new Progress<StackingProgress>(p =>
        {
            if (_running == null || _isTaking) return;
            ShowPercent(Math.Max(vm.App.StackingPercent, p.Fraction * 100.0));
            Say(p.Message);
        });

        string message;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_target)!);
            var frames = _photos.Select(p => p.Path).ToList();
            var recipe = new StackRecipe(_darks, _flats, (float)SigmaSlider.Value, SkipBox.IsChecked == true, GradientBox.IsChecked == true);
            var options = new StackingOptions(
                frames, _target, _darks, _flats, recipe.RejectionSigma, recipe.SkipBadFrames, recipe.ReduceGradient);
            var result = await ImageStacker.StackAsync(options, progress, _running.Token);

            _isTaking = true;
            Say("Fotoğraflarım'a ekleniyor…", "Adding it to My photos…");
            Refresh();
            var made = await vm.StackFinishedAsync(_renews ? _photoId : null, result.PreviewPath, frames, recipe, SourceFrame.From(result.Frames, recipe));
            if (made != null) (_photoId, _renews) = (made.Id, true);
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
        _isTaking = false;
        vm.IsStacking = false;
        Say(message);
        if (_result == null && !(vm.App.IsPhotoPage && vm.IsCombineStep)) vm.App.StatusMessage = message;
        Refresh();
    }

    private void ShowResult(StackingResult result)
    {
        ShowFrames(result);
        _result = result;
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.DecodePixelWidth = 920;
        picture.UriSource = new Uri(result.PreviewPath);
        picture.EndInit();
        PreviewImage.Source = picture;
        PreviewPanel.Open = true;
    }

    private void ShowFrames(StackingResult result)
    {
        var byPath = result.Frames.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var p in _photos)
        {
            if (!byPath.TryGetValue(p.Path, out var f)) continue;
            if (f.IsDark) p.Set(T("Dark kare olarak kullanıldı", "Used as a dark frame"), Neutral);
            else if (f.Used) p.Set(f.Brightened ? T("Kullanıldı (çok karanlıktı, aydınlatıldı)", "Used (was very dark, brightened)") : T("Kullanıldı", "Used"), Good);
            else p.Set(T($"Atlandı: {f.Problem}", $"Left out: {f.Problem}"), Skipped);
        }
    }

    private string Summary(StackingResult r)
    {
        int used = r.Frames.Count(f => f.Used), darks = r.Frames.Count(f => f.IsDark), left = r.Frames.Count - used - darks;
        string text = r.NoiseReduction >= 1.05
            ? T($"Hazır: {used} fotoğraf birleştirildi, kumlanma {r.NoiseReduction:0.0} kat azaldı.",
                $"Done: {used} photos combined, {r.NoiseReduction:0.0} times less grain.")
            : T($"Hazır: {used} fotoğraf birleştirildi.", $"Done: {used} photos combined.");
        if (darks > 0) text += T($" {darks} dark kare tanındı.", $" {darks} dark frames recognised.");
        if (left > 0) text += T($" {left} fotoğraf atlandı, nedeni listede.", $" {left} photos were left out; the list says why.");
        return text;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Say("Durduruluyor…", "Stopping…");
        _running?.Cancel();
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_result != null) Process.Start("explorer.exe", $"/select,\"{_result.PreviewPath}\"");
    }
}
