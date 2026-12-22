namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Export;
using AstroCounter.Core.Library;
using AstroCounter.Core.Models;
using AstroCounter.Core.Processing;
using Microsoft.Win32;
using SkiaSharp;

/// <summary>What can be done with one photo, in the order of the strip at the bottom of its page.</summary>
public enum PhotoStep { Combine, Light, Place, Objects, Count, Share }

/// <summary>One entry of the strip.</summary>
public sealed class PhotoStepItem(PhotoViewModel owner, PhotoStep step, string glyph) : INotifyPropertyChanged
{
    public string Glyph { get; } = glyph;
    public string Label => owner.StepLabel(step);
    public bool IsDone => owner.IsStepDone(step);
    public bool IsAvailable => step == PhotoStep.Combine || owner.HasPhoto;
    public bool IsCurrent { get => owner.Step == step; set { if (value) owner.Step = step; } }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

/// <summary>
/// The page of one photo. It has its own picture and does not need the map, so that a photo whose place in the sky is
/// unknown can be worked on as well. Settings go straight into the photo's record, which every page shows.
/// </summary>
public sealed class PhotoViewModel : INotifyPropertyChanged
{
    /// <summary>Enough to look at closely; stars are always counted and saved in full size.</summary>
    private const int LongestShownSide = 2600;

    private bool _framesTurkish;

    private readonly MainViewModel _app;
    private PhotoItem? _photo;
    private PhotoStep _step = PhotoStep.Combine;
    private SKBitmap? _picture;
    private BitmapSource? _shown;
    private CancellationTokenSource? _reading, _drawing;
    private string _problem = "";
    private bool _isReading, _lightChanged, _showOriginal, _isStacking;

    public PhotoViewModel(MainViewModel app)
    {
        _app = app;
        Steps =
        [
            new(this, PhotoStep.Combine, "\uE81E"),
            new(this, PhotoStep.Light, "\uE706"),
            new(this, PhotoStep.Place, "\uE707"),
            new(this, PhotoStep.Objects, "\uE734"),
            new(this, PhotoStep.Count, "\uE8EF"),
            new(this, PhotoStep.Share, "\uE72D"),
        ];
        _app.Library.Changed += OnLibraryChanged;
        _app.PropertyChanged += OnAppChanged;

        BackCommand = new RelayCommand(_app.LeavePhoto);
        AddToMapCommand = new RelayCommand(() => _app.AddToMap([_photo!]),
            () => HasPhoto && !IsOnMap && !IsSearching && !_app.IsExporting);
        ShowOnMapCommand = new RelayCommand(() => _app.ShowOnMap(_photo!), () => IsOnMap);
        TakeOffMapCommand = new RelayCommand(() => _app.TakeAway([_photo!], fromLibrary: false), () => IsOnMap && !_app.IsExporting);
        RemoveCommand = new RelayCommand(() => _app.TakeAway([_photo!], fromLibrary: true), () => HasPhoto && !_app.IsExporting);
        GoToLightCommand = new RelayCommand(() => Step = PhotoStep.Light, () => HasPhoto);
        GoToPlaceCommand = new RelayCommand(() => Step = PhotoStep.Place, () => HasPhoto);
        ResetLightCommand = new RelayCommand(ResetLight, () => HasLight);
        LightToMapCommand = new RelayCommand(() => _ = _app.ApplyLightToMapAsync(_photo!.Panel), () => CanGiveLightToMap);
        FindPlaceCommand = new RelayCommand(() => _ = _app.FindPlaceOfAsync(_photo!), () => HasPhoto && !IsSearching && !_app.IsExporting);
        CountCommand = new RelayCommand(() => _ = CountAsync(), () => HasPhoto && !_isCounting && !_app.IsExporting);
        UndoRegionCommand = new RelayCommand(() => { _mask.RemoveLast(); OnRegionsChanged(); }, () => !_mask.IsEmpty);
        ClearRegionsCommand = new RelayCommand(() => { _mask.Clear(); OnRegionsChanged(); }, () => !_mask.IsEmpty);
        SavePictureCommand = new RelayCommand(() => _ = SavePictureAsync(), () => HasPhoto && !_app.IsExporting);
        SaveListCommand = new RelayCommand(SaveList, () => HasCount && !_app.IsExporting);
        ProcessAgainCommand = new RelayCommand(() => _ = _app.ProcessAgainAsync([_photo!]), () => IsFileChanged && !IsSearching && !_app.IsLoading && !_app.IsExporting);
    }

    public MainViewModel App => _app;
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The combine step has to show this photo's frames, or these new ones.</summary>
    public event Action<PhotoItem?, IReadOnlyList<string>>? StackingOpened;

    /// <summary>Asks the view to bring a point of the photo to its middle.</summary>
    public event Action<Point>? CenterRequested;

    private bool Tr => _app.IsTurkish;
    private string T(string tr, string en) => Tr ? tr : en;
    private MosaicPanel? Panel => _photo?.Panel;

    // ---------------------------------------------------------------- opening and leaving

    public PhotoItem? Item => _photo;
    public bool HasPhoto => _photo is { IsMissing: false };
    public string Title => _step == PhotoStep.Combine ? T("Fotoğrafları birleştir", "Combine photos") : _photo?.Name ?? "";
    public string? FilePath => _photo?.FilePath;
    public double Width => HasOtherSize && _fileSize.Width > 0 ? _fileSize.Width : Panel?.Width ?? 0;
    public double Height => HasOtherSize && _fileSize.Height > 0 ? _fileSize.Height : Panel?.Height ?? 0;
    public BitmapSource? Picture { get => _shown; private set => Set(ref _shown, value); }
    public bool IsReading { get => _isReading; private set => Set(ref _isReading, value); }
    public string Problem { get => _problem; private set => Set(ref _problem, value); }
    public string L_Reading => T("Fotoğraf açılıyor…", "Opening the photo…");

    public void Open(PhotoItem photo, PhotoStep step)
    {
        Show(photo);
        SetStep(step, []);
        if (_picture == null && !_isReading) _ = ReadPictureAsync(photo);
    }

    public void OpenNewStack(IReadOnlyList<string> frames)
    {
        if (!_isStacking) Show(null);
        SetStep(PhotoStep.Combine, frames);
    }

    private void Show(PhotoItem? photo)
    {
        if (ReferenceEquals(photo, _photo)) return;
        if (Panel != null) Panel.PropertyChanged -= OnPanelChanged;
        ForgetPicture();
        _photo = photo;
        _mask.Clear();
        _regions = [];
        _tool = ScanTool.Pan;
        _showOriginal = false;
        ForgetCount();
        ForgetObjects();
        if (Panel != null) Panel.PropertyChanged += OnPanelChanged;
        _fileSize = default;
        ShowFrames();
        RefreshAll();
    }

    private void ForgetPicture()
    {
        _reading?.Cancel();
        _drawing?.Cancel();
        // A running redraw may still read it: drop the reference and let the garbage collector take it.
        _picture = null;
        _clean = default;
        _isPeeking = false;
        Picture = null;
        Problem = "";
        IsReading = false;
    }

    /// <summary>Another page is shown: the big picture is given back, the small one in the list is brought up to date.</summary>
    public void Leave()
    {
        if (_photo != null && _picture != null && _lightChanged) _ = _app.RenewThumbnailAsync(_photo, _picture);
        _lightChanged = false;
        ForgetPicture();
    }

    private async Task ReadPictureAsync(PhotoItem photo)
    {
        _reading?.Cancel();
        var token = CancellationToken.None;
        IsReading = true;
        try
        {
            // The file may have been changed or moved since it was last seen.
            var current = await _app.CheckFileAsync(photo);
            if (_photo?.Id != photo.Id || !_app.IsPhotoPage) return;
            if (current == null)
            {
                IsReading = false;
                Problem = T("Bu fotoğrafın dosyası yerinde değil veya açılamıyor.", "The file of this photo was moved or cannot be opened.");
                return;
            }

            photo = current;
            Show(photo);
            _reading?.Cancel();
            token = (_reading = new CancellationTokenSource()).Token;
            IsReading = true;
            var (picture, size) = await Task.Run(() =>
            {
                using var full = ImagePreprocessor.LoadImage(photo.FilePath!);
                return (MainViewModel.CreateDownscaledSkiaProxy(full, LongestShownSide), (full.Width, full.Height));
            }, token);
            if (token.IsCancellationRequested) return;
            _picture = picture;
            _fileSize = size;
            _lightChanged = false;
            Notify(nameof(Width), nameof(Height));
            await DrawAsync(immediately: true);
            await _app.LoadSavedCountOfAsync(photo);
            await ShowCountAsync();
            await FindObjectsAsync();
        }
        catch (OperationCanceledException)
        {
            // Another photo was opened.
        }
        catch (Exception ex)
        {
            if (_photo?.Id == photo.Id && !token.IsCancellationRequested) Problem = T($"Fotoğraf açılamadı: {ex.Message}", $"The photo could not be opened: {ex.Message}");
        }
        finally
        {
            if (token != CancellationToken.None && !token.IsCancellationRequested) IsReading = false;
        }
    }

    private async Task DrawAsync(bool immediately)
    {
        if (_picture is not { } picture || Panel is not { } panel) return;
        _drawing?.Cancel();
        var token = (_drawing = new CancellationTokenSource()).Token;
        var look = _showOriginal || _isPeeking ? PhotoLook.Original : panel.Look;
        try
        {
            if (!immediately) await Task.Delay(30, token);
            var shown = await Task.Run(() =>
            {
                var clean = picture;
                if (look.HasCleaning)
                {
                    // The slow part is kept, so that the light can be changed without doing it again.
                    lock (_cleanGate)
                    {
                        if (_clean.Picture == null || _clean.Of != picture || _clean.Vignette != look.Vignette || _clean.Denoise != look.Denoise)
                        {
                            token.ThrowIfCancellationRequested();
                            _clean = (picture, look.Vignette, look.Denoise, look.Clean(picture));
                        }

                        clean = _clean.Picture!;
                    }
                }

                using var toned = (look with { Vignette = 0, Denoise = 0 }).Apply(clean);
                return MainViewModel.ConvertToWpfBitmap(toned);
            }, token);
            if (!token.IsCancellationRequested) Picture = shown;
        }
        catch (OperationCanceledException)
        {
            // A newer setting is being drawn.
        }
    }

    private void OnLibraryChanged()
    {
        if (_photo == null) return;
        if (_app.Library.Photos.Contains(_photo))
        {
            RefreshMapState();
            RefreshFileState();
            return;
        }

        // The file changed or the frames were combined again: the same photo with a new picture.
        if (_app.Library.Photos.FirstOrDefault(p => p.Id == _photo.Id) is { } renewed)
        {
            bool open = _app.IsPhotoPage && _picture != null;
            Show(renewed);
            if (open) _ = ReadPictureAsync(renewed);
            return;
        }

        Show(null);
        if (_app.IsPhotoPage && !_isStacking) _app.LeavePhoto();
    }

    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            RefreshAll();
            if (_framesTurkish != Tr)
            {
                _framesTurkish = Tr;
                ShowFrames();
            }

            if (_objectsTurkish != Tr && _picture != null) _ = FindObjectsAsync();
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedEngineMode)) RefreshCount();
        else if (e.PropertyName == nameof(MainViewModel.MosaicPanelCount)) RefreshMapState();
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MosaicPanel.Brightness) or nameof(MosaicPanel.Exposure) or nameof(MosaicPanel.Contrast) or nameof(MosaicPanel.Vignette) or nameof(MosaicPanel.Denoise):
                _lightChanged = true;
                RefreshLight();
                _ = DrawAsync(immediately: false);
                break;
            case nameof(MosaicPanel.PlaceSearch):
                RefreshPlace();
                if (Panel!.PlaceSearch == PlaceSearch.Finished) _ = AfterPlaceSearchAsync();
                break;
            case nameof(MosaicPanel.ConfidenceThreshold) or nameof(MosaicPanel.IsAutoConfidenceEnabled):
                FilterCount();
                break;
        }
    }

    private async Task AfterPlaceSearchAsync()
    {
        if (_picture == null) return;
        await FindObjectsAsync();
        await ShowCountAsync();
    }

    /// <summary>The app has worked on this photo again: its new results are shown.</summary>
    internal void OnResultsChanged()
    {
        RefreshPlace();
        if (_picture != null) _ = AfterPlaceSearchAsync();
    }

    // ---------------------------------------------------------------- a file that changed after it was processed

    private (int Width, int Height) _fileSize;

    public ICommand ProcessAgainCommand { get; }
    public bool IsFileChanged => _photo is { IsChanged: true, IsMissing: false };
    /// <summary>What is known about the old file would be drawn at wrong places over the new one.</summary>
    private bool HasOtherSize => _photo is { IsChanged: true, HasOtherSize: true };
    public string L_ProcessAgain => _app.L_ProcessAgain;
    public string FileChangedText => HasOtherSize
        ? T("Bu fotoğrafın dosyası sonradan değişmiş ve boyutu artık farklı. Yeri ve sayımı eski dosyaya ait, bu yüzden üzerine çizilmiyor.",
            "The file of this photo has changed since and now has another size. Its place and count belong to the old file, so they are not drawn over it.")
        : T("Bu fotoğrafın dosyası sonradan değişmiş. Yeri ve sayımı eski dosyaya ait.",
            "The file of this photo has changed since. Its place and count belong to the old file.");

    private void RefreshFileState()
    {
        Notify(nameof(IsFileChanged), nameof(FileChangedText), nameof(Width), nameof(Height));
        RefreshLayers();
        RefreshCount();
    }

    // ---------------------------------------------------------------- the frames a photo was combined from

    private IReadOnlyList<SourceFrameRow> _frameRows = [];
    private string _framesText = "";
    private bool _showsFrames;

    /// <summary>Only for photos that were combined in the app; nothing is said about others.</summary>
    public bool HasFrames => HasPhoto && _photo!.IsStack;
    public string FramesText { get => _framesText; private set => Set(ref _framesText, value); }
    public IReadOnlyList<SourceFrameRow> FrameRows { get => _frameRows; private set => Set(ref _frameRows, value); }
    public bool ShowsFrames { get => _showsFrames; set => Set(ref _showsFrames, value); }
    public string L_FramesToolTip => T("Bu fotoğrafın hangi karelerden yapıldığını gösterir", "Shows the frames this photo was made from");

    /// <summary>Lists the frames, and then, once all files were looked for, which of them are gone.</summary>
    private async void ShowFrames()
    {
        var photo = _photo;
        FramesText = photo == null ? "" : SourceFrameRow.Summary(photo, 0);
        FrameRows = [];
        if (photo is not { IsStack: true }) return;
        var rows = await Task.Run(() =>
        {
            var gone = SourceFrameRow.Paths(photo).Where(p => !File.Exists(p)).ToHashSet();
            return (Gone: gone.Count, List: SourceFrameRow.List(photo, gone));
        });
        if (photo != _photo) return;
        FramesText = SourceFrameRow.Summary(photo, rows.Gone);
        FrameRows = rows.List;
    }

    // ---------------------------------------------------------------- the strip

    public IReadOnlyList<PhotoStepItem> Steps { get; }

    public PhotoStep Step { get => _step; set => SetStep(value, []); }

    private void SetStep(PhotoStep step, IReadOnlyList<string> frames)
    {
        if (!HasPhoto && step != PhotoStep.Combine) step = PhotoStep.Combine;
        bool changed = _step != step;
        _step = step;
        if (step == PhotoStep.Combine) StackingOpened?.Invoke(_photo, frames);
        if (!changed) return;
        if (step != PhotoStep.Count) Tool = ScanTool.Pan;
        Notify(nameof(Step), nameof(Title), nameof(IsCombineStep), nameof(IsNotCombineStep), nameof(IsLightStep), nameof(IsPlaceStep),
            nameof(IsObjectsStep), nameof(IsCountStep), nameof(IsShareStep));
        _app.OnPhotoStepChanged();
        RefreshLayers();
        foreach (var s in Steps) s.Refresh();
    }

    public bool IsCombineStep => _step == PhotoStep.Combine;
    public bool IsNotCombineStep => !IsCombineStep;
    public bool IsLightStep => _step == PhotoStep.Light;
    public bool IsPlaceStep => _step == PhotoStep.Place;
    public bool IsObjectsStep => _step == PhotoStep.Objects;
    public bool IsCountStep => _step == PhotoStep.Count;
    public bool IsShareStep => _step == PhotoStep.Share;

    public string StepLabel(PhotoStep step) => step switch
    {
        PhotoStep.Combine => T("Birleştir", "Combine"),
        PhotoStep.Light => T("Işık", "Light"),
        PhotoStep.Place => T("Yerini bul", "Find its place"),
        PhotoStep.Objects => T("Cisimler", "Objects"),
        PhotoStep.Count => T("Sayım", "Count"),
        _ => T("Paylaş", "Share"),
    };

    public bool IsStepDone(PhotoStep step) => HasPhoto && step switch
    {
        PhotoStep.Combine => _photo!.IsStack,
        PhotoStep.Light => HasLight,
        PhotoStep.Place => IsSolved,
        PhotoStep.Count => _app.IsCountCurrent(Panel!),
        _ => false,
    };

    // ---------------------------------------------------------------- the shared actions

    public ICommand BackCommand { get; }
    public ICommand AddToMapCommand { get; }
    public ICommand ShowOnMapCommand { get; }
    public ICommand TakeOffMapCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand GoToLightCommand { get; }
    public ICommand GoToPlaceCommand { get; }

    public bool IsOnMap => _photo != null && _app.Library.IsOnMap(_photo);
    public bool CanGoOnMap => HasPhoto && !IsOnMap;
    public string L_Back => T("Geri", "Back");
    public string L_AddToMap => _app.L_AddToMap;
    public string L_ShowOnMap => _app.L_ShowOnSky;
    public string L_TakeOffMap => _app.L_TakeOffMap;
    public string L_MoreActions => _app.L_MorePhoto;

    // ---------------------------------------------------------------- combine

    /// <summary>Set by the view while frames are being combined. Only one stack is made at a time.</summary>
    public bool IsStacking
    {
        get => _isStacking;
        set
        {
            if (!Set(ref _isStacking, value)) return;
            _app.OnStackingChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Takes the finished stack into the list and shows it, if the user is still looking at the combine step.</summary>
    public async Task<PhotoItem?> StackFinishedAsync(
        string? renewId, string path, IReadOnlyList<string> frames, StackRecipe recipe, IReadOnlyList<SourceFrame> outcome)
    {
        var made = await _app.TakeStackAsync(renewId, path, frames, recipe, outcome);
        if (made == null) return null;
        if (!_app.IsPhotoPage || !IsCombineStep)
        {
            _app.ShowStackDone(made);
            return made;
        }

        Show(made);
        if (_picture == null && !_isReading) _ = ReadPictureAsync(made);
        return made;
    }

    // ---------------------------------------------------------------- light

    public double Brightness { get => Panel?.Brightness ?? 0; set { if (Panel != null) Panel.Brightness = value; } }
    public double Exposure { get => Panel?.Exposure ?? 1; set { if (Panel != null) Panel.Exposure = value; } }
    public double Contrast { get => Panel?.Contrast ?? 1; set { if (Panel != null) Panel.Contrast = value; } }
    public string BrightnessText => $"{Brightness:+#0;-#0;0}";
    public string ExposureText => $"{Exposure:F2}x";
    public string ContrastText => $"{Contrast:F2}x";
    public double Vignette { get => Panel?.Vignette ?? 0; set { if (Panel != null) Panel.Vignette = value; } }
    public double Denoise { get => Panel?.Denoise ?? 0; set { if (Panel != null) Panel.Denoise = value; } }
    public string VignetteText => Amount(Vignette);
    public string DenoiseText => Amount(Denoise);
    private string Amount(double value) => value < 0.5 ? T("Kapalı", "Off") : T($"%{value:0}", $"{value:0}%");
    private bool HasLight => Panel is { Look.IsOriginal: false };

    private readonly Lock _cleanGate = new();
    private (SKBitmap? Of, double Vignette, double Denoise, SKBitmap? Picture) _clean;
    private bool _isPeeking;

    /// <summary>The photo itself is held down: its original is shown for as long.</summary>
    public bool IsPeeking
    {
        get => _isPeeking;
        set
        {
            if (value && (!HasLight || _showOriginal || !IsLightStep)) return;
            if (!Set(ref _isPeeking, value)) return;
            _ = DrawAsync(immediately: true);
            Notify(nameof(IsShowingOriginal));
        }
    }

    public bool IsShowingOriginal => _isPeeking || (_showOriginal && HasLight);
    public string L_OriginalShown => T("Aslı", "Original");
    public bool CanGiveLightToMap => IsOnMap && _app.MosaicPanelCount > 1;

    public bool ShowOriginal
    {
        get => _showOriginal;
        set
        {
            if (!Set(ref _showOriginal, value)) return;
            Notify(nameof(IsShowingOriginal));
            _ = DrawAsync(immediately: true);
        }
    }

    public ICommand ResetLightCommand { get; }
    public ICommand LightToMapCommand { get; }

    private void ResetLight()
    {
        if (Panel != null) Panel.Look = PhotoLook.Original;
        ShowOriginal = false;
    }

    public string L_LightIntro => T(
        "Sönük yıldızları ve bulutsuları daha görünür yapın. Dosyanız değişmez; ayar yalnızca gösterirken ve kaydederken uygulanır.",
        "Make faint stars and nebulae easier to see. Your file is not changed; the setting is only used for showing and saving.");
    public string L_Brightness => T("Parlaklık", "Brightness");
    public string L_Exposure => T("Pozlama", "Exposure");
    public string L_Contrast => T("Kontrast", "Contrast");
    public string L_ShowOriginal => T("Aslını göster", "Show the original");
    public string L_PeekNote => T("Fotoğrafa basılı tutunca da aslı görünür.", "Holding the mouse down on the photo shows it too.");
    public string L_Vignette => T("Köşe kararmasını gider", "Even out dark corners");
    public string L_VignetteToolTip => T("Merceğin kenarlara doğru kararttığı yerleri aydınlatır (vinyet)", "Brightens what the lens darkens towards the edges (vignetting)");
    public string L_Denoise => T("Kumlanmayı azalt", "Reduce grain");
    public string L_DenoiseToolTip => T("Gökyüzündeki kumlanmayı yumuşatır, yıldızlara dokunmaz. Çok açarsanız en sönük ayrıntılar da silinebilir.",
        "Smooths the grain of the sky and leaves the stars alone. Too much can wipe out the faintest details.");
    public string L_ResetLight => T("Sıfırla", "Reset");
    public string L_LightToMap => T("Haritadaki tüm fotoğraflara uygula", "Use for all photos on the map");

    // ---------------------------------------------------------------- place

    public bool IsSolved => HasPhoto && Panel!.IsSolved;
    public bool IsNotSolved => HasPhoto && !Panel!.IsSolved;
    public bool IsSearching => Panel?.PlaceSearch == PlaceSearch.Running;
    public string PlaceStatus => !HasPhoto ? "" : IsSearching ? T("Yeri aranıyor…", "Looking for its place…")
        : IsSolved ? Panel!.StatusText
        : Panel!.PlaceSearch == PlaceSearch.NotStarted ? T("Yeri henüz aranmadı", "Its place has not been looked for yet")
        : T("Yeri bulunamadı", "Place not found");

    public string PlaceNote
    {
        get
        {
            if (!HasPhoto) return "";
            if (IsSearching)
            {
                return T("Yıldızların dizilişi katalogla karşılaştırılıyor. Beklemeniz gerekmez, başka bir adıma geçebilirsiniz.",
                    "The pattern of the stars is compared with a catalogue. You need not wait; go on with another step.");
            }

            if (IsSolved)
            {
                return IsOnMap
                    ? T("Fotoğraf haritada, gökyüzündeki yerinde duruyor.", "The photo is on the map, at its place in the sky.")
                    : T("Şimdi haritaya ekleyebilirsiniz.", "You can add it to the map now.");
            }

            if (Panel!.PlaceSearch == PlaceSearch.NotStarted)
            {
                return T("Yıldızların dizilişinden fotoğrafın gökyüzünün neresini gösterdiği bulunur.",
                    "The pattern of the stars tells which part of the sky the photo shows.");
            }

            string guess = Panel.EstimatedTarget == null ? "" : T(
                $"Dosya adına göre tahmin: {Panel.EstimatedTarget}. Kesin olmadığı için haritaya konmaz.\n\n",
                $"A guess from the file name: {Panel.EstimatedTarget}. It is not certain, so it is not put on the map.\n\n");
            return guess + T(
                "Şunları deneyebilirsiniz: daha çok yıldız görünen bir kare, aynı yerin birkaç karesini birleştirmek, ya da bu yerin yakınından yeri bilinen bir fotoğrafı haritaya eklemek.",
                "You can try: a frame with more stars, combining several frames of the same sky, or first adding a nearby photo whose place is known.");
        }
    }

    public string CenterText => IsSolved ? Panel!.CenterCoordinatesText : "";
    public string FieldText => IsSolved ? $"{Panel!.Wcs!.FovWidthDegrees:0.0#}° × {Panel.Wcs.FovHeightDegrees:0.0#}°" : "";
    public string ScaleText => IsSolved ? T($"{Panel!.Wcs!.PixelScaleArcsec:0.0#} yay saniyesi/piksel", $"{Panel!.Wcs!.PixelScaleArcsec:0.0#} arcsec/pixel") : "";
    public string L_Center => T("Merkezi", "Centre");
    public string L_Field => T("Gösterdiği alan", "Field of view");
    public string L_Scale => T("Ölçek", "Scale");
    public string L_FindPlace => IsSolved ? T("Yeniden ara", "Look again") : T("Yerini bul", "Find its place");
    public ICommand FindPlaceCommand { get; }

    // ---------------------------------------------------------------- objects

    private IReadOnlyList<CataloguePlateSolver.AstronomicalTarget> _objects = [];
    private CataloguePlateSolver.AstronomicalTarget? _object;
    private bool _objectsTurkish;
    private bool _showConstellations = true, _showNames = true, _showDeepSky = true, _showGrid;

    public IReadOnlyList<CataloguePlateSolver.AstronomicalTarget> Objects { get => _objects; private set => Set(ref _objects, value); }
    public CataloguePlateSolver.AstronomicalTarget? SelectedObject
    {
        get => _object;
        set
        {
            if (!Set(ref _object, value)) return;
            RefreshLayers();
            if (MarkerPixel is { } pixel) CenterRequested?.Invoke(pixel);
        }
    }

    public string ObjectsText => !IsSolved
        ? T("Fotoğrafta hangi cisimlerin olduğunu söylemek için önce yerinin bulunması gerekir.",
            "To tell which objects are in the photo, its place has to be found first.")
        : _objects.Count == 0
            ? T("Bu alanda katalogda tanınmış bir cisim yok.", "The catalogue has no known object in this field.")
            : T($"Bu alanda {_objects.Count} bilinen cisim var. Göstermek için birine tıklayın.", $"{_objects.Count} known objects are in this field. Click one to see it.");

    public string L_Constellations => T("Takımyıldızlar", "Constellations");
    public string L_StarNames => T("Yıldız haritası", "Star map");
    public string L_DeepSky => T("Galaksi, bulutsu ve kümeler", "Galaxies, nebulae and clusters");
    public string L_Grid => T("Koordinat ızgarası", "Coordinate grid");
    public bool WantsConstellations { get => _showConstellations; set { _showConstellations = value; RefreshLayers(); } }
    public bool WantsStarNames { get => _showNames; set { _showNames = value; RefreshLayers(); } }
    public bool WantsDeepSky { get => _showDeepSky; set { _showDeepSky = value; RefreshLayers(); } }
    public bool WantsGrid { get => _showGrid; set { _showGrid = value; RefreshLayers(); } }

    private void ForgetObjects()
    {
        _objects = [];
        _object = null;
    }

    private async Task FindObjectsAsync()
    {
        var panel = Panel;
        _objectsTurkish = Tr;
        SelectedObject = null;
        Objects = panel is { IsSolved: true, Wcs: { } wcs }
            ? await Task.Run(() => CataloguePlateSolver.GetTargetsInField(wcs, panel.Width, panel.Height))
            : [];
        if (panel != Panel) ForgetObjects();
        Notify(nameof(Objects), nameof(ObjectsText));
    }

    // ---------------------------------------------------------------- what is drawn over the photo

    public WcsMatrix? Wcs => IsSolved && !HasOtherSize ? Panel!.Wcs : null;
    public bool ShowConstellations => IsObjectsStep ? _showConstellations : IsShareStep && _shareConstellations;
    public bool ShowStarNames => IsObjectsStep && _showNames;
    public bool ShowDeepSky => IsObjectsStep ? _showDeepSky : IsShareStep && _shareDeepSky;
    public bool ShowGrid => IsObjectsStep ? _showGrid : IsShareStep && _shareGrid;
    public bool ShowMarks => IsCountStep ? _showMarks : IsShareStep && _shareMarks;
    public IReadOnlyList<AstrophotographyObject> Marks => ShowMarks && !HasOtherSize ? _counted : [];
    public IReadOnlyList<SelectionRegion> Regions => IsCountStep ? _regions : [];
    public Point? MarkerPixel => IsObjectsStep && _object != null && Wcs is { } wcs && wcs.EquatorialToPixel(_object.Coordinates, out double x, out double y)
        ? new Point(x, y) : null;
    public CataloguePlateSolver.AstronomicalTarget? ShownObject => IsObjectsStep ? _object : null;
    public SkyLayers ShownLayers => (ShowConstellations ? SkyLayers.Constellations | SkyLayers.ConstellationNames : 0) | (ShowStarNames ? SkyLayers.Stars | SkyLayers.StarNames : 0)
        | (ShowDeepSky ? SkyLayers.DeepSky : 0) | (ShowGrid ? SkyLayers.Grid : 0) | (ShowMarks ? SkyLayers.Counted : 0);

    private void RefreshLayers() => Notify(nameof(Wcs), nameof(ShowConstellations), nameof(ShowStarNames), nameof(ShowDeepSky), nameof(ShowGrid),
        nameof(ShowMarks), nameof(Marks), nameof(Regions), nameof(ShownLayers), nameof(ShownObject),
        nameof(WantsConstellations), nameof(WantsStarNames), nameof(WantsDeepSky), nameof(WantsGrid), nameof(WantsMarks),
        nameof(SharesMarks), nameof(SharesConstellations), nameof(SharesDeepSky), nameof(SharesGrid));

    // ---------------------------------------------------------------- count

    private readonly ScanMask _mask = new();
    private IReadOnlyList<SelectionRegion> _regions = [];
    private RegionKind _regionKind = RegionKind.Exclude;
    private ScanTool _tool = ScanTool.Pan;
    private DetectionResult? _count;
    private bool _justCounted;
    private IReadOnlyList<float>? _noise;
    private bool _isCounting, _showMarks = true;
    private IReadOnlyList<AstrophotographyObject> _counted = [];
    private FilteredResult? _filtered;

    public ICommand CountCommand { get; }
    public ICommand UndoRegionCommand { get; }
    public ICommand ClearRegionsCommand { get; }

    public bool HasCount => _count != null;
    public bool IsCounting { get => _isCounting; private set { if (Set(ref _isCounting, value)) RefreshCount(); } }
    public bool IsCountStale => HasCount && !_app.IsCountCurrent(Panel!);
    /// <summary>Not a number while nothing was counted.</summary>
    public double CountValue => _filtered?.TotalCount ?? double.NaN;
    public string CountCaption => HasCount
        ? _mask.IsEmpty ? T("yıldız ve gök cismi", "stars and objects") : T("yıldız ve gök cismi, seçilen alanda", "stars and objects in the chosen area")
        : IsCounting ? T("Sayılıyor…", "Counting…") : T("Henüz sayılmadı", "Not counted yet");
    public string StaleText => T("Güncel değil: bu sayım başka bir yöntemle ya da programın eski bir sürümüyle yapıldı.",
        "Out of date: this count was made with another method or an older version of the app.");
    public string L_Count => HasCount ? T("Yeniden say", "Count again") : T("Yıldızları say", "Count the stars");
    public int BrightCount => _filtered?.Tier1Count ?? 0;
    public int MediumCount => _filtered?.Tier2Count ?? 0;
    public int FaintCount => _filtered == null ? 0 : _filtered.Tier3Count + _filtered.NoiseCount;
    public string L_Bright => T("Belirgin", "Clear");
    public string L_Medium => T("Orta", "Medium");
    public string L_Faint => T("Sönük", "Faint");
    public int UnusualCount => _filtered?.FilteredObjects.Count(o => o.IsAnomaly) ?? 0;
    public bool HasUnusual => UnusualCount > 0;
    public string UnusualText => T($"{UnusualCount} parlak cisim yıldız kataloğunda yok. Gezegen, uydu izi veya geçici bir cisim olabilir.",
        $"{UnusualCount} bright objects are not in the star catalogue. They may be planets, satellite trails or something passing.");

    /// <summary>How far the count can be trusted; empty when that was not measured.</summary>
    public string ReliabilityText
    {
        get
        {
            if (_filtered is not { TotalCount: > 0 } || !_mask.IsEmpty || IsCountStale) return "";
            // A count of an earlier run may also lack it because it was not saved then.
            if (_noise == null) return _justCounted ? T("Doğruluk ölçülemedi (gökyüzü tam siyah)", "Accuracy unknown (sky is pure black)") : "";
            int wrong = Math.Min(_filtered.TotalCount, AutoConfidenceCalculator.EstimateFalseCount(_noise, Panel!.ConfidenceThreshold));
            return wrong == 0 ? T("✓ Yanlış sayım beklenmiyor", "✓ No false detections expected")
                : T($"Tahminen {Numbers.Grouped(wrong)} tanesi gürültü", $"About {Numbers.Grouped(wrong)} may be noise");
        }
    }

    public bool HasReliability => ReliabilityText.Length > 0;
    public string ReliabilityToolTip => _app.L_CountReliabilityToolTip;

    public bool IsAutoSensitivity
    {
        get => Panel?.IsAutoConfidenceEnabled ?? true;
        set { if (Panel != null) Panel.IsAutoConfidenceEnabled = value; }
    }

    /// <summary>The slider runs from few to many stars, the other way round than the threshold.</summary>
    public double Sensitivity
    {
        get => 1.0 - (Panel?.ConfidenceThreshold ?? 0.25f);
        set
        {
            if (Panel == null || Math.Abs(value - Sensitivity) < 0.004) return;
            Panel.IsAutoConfidenceEnabled = false;
            Panel.ConfidenceThreshold = (float)(1.0 - value);
        }
    }

    public string L_Sensitivity => T("Hassasiyet", "Sensitivity");
    public string L_Fewer => T("Yalnızca belirginler", "Only clear ones");
    public string L_More => T("Sönükler de", "Faint ones too");
    public string L_AutoSensitivity => T("Kendiliğinden ayarla (önerilen)", "Set by itself (recommended)");
    public string L_ShowMarks => T("Sayılanları fotoğrafta işaretle", "Mark the counted ones on the photo");
    public string L_Method => T("Yöntem", "Method");
    public string L_Area => T("Sayılacak alan", "Area to count");
    public string L_AreaNote => T("Ağaç, ışık veya tarih yazısı gibi yerleri dışarıda bırakabilirsiniz.", "Leave out things like trees, lights or a date stamp.");
    public bool WantsMarks { get => _showMarks; set { _showMarks = value; RefreshLayers(); } }

    public ScanTool Tool
    {
        get => _tool;
        set
        {
            if (Set(ref _tool, value)) Notify(nameof(IsPanTool), nameof(IsRectangleTool), nameof(IsPolygonTool), nameof(ToolHint));
        }
    }

    public bool IsPanTool { get => _tool == ScanTool.Pan; set { if (value) Tool = ScanTool.Pan; } }
    public bool IsRectangleTool { get => _tool == ScanTool.Rectangle; set { if (value) Tool = ScanTool.Rectangle; } }
    public bool IsPolygonTool { get => _tool == ScanTool.Polygon; set { if (value) Tool = ScanTool.Polygon; } }
    public string ToolHint => _tool switch
    {
        ScanTool.Rectangle => T("Fotoğrafın üzerinde sürükleyerek çizin.", "Drag on the photo to draw."),
        ScanTool.Polygon => T("Köşeleri tıklayın, çift tıklayarak bitirin. Esc vazgeçer.", "Click the corners, double-click to finish. Esc cancels."),
        _ => "",
    };
    public RegionKind RegionKind => _regionKind;
    public bool IsExclude { get => _regionKind == RegionKind.Exclude; set { if (value) SetRegionKind(RegionKind.Exclude); } }
    public bool IsInclude { get => _regionKind == RegionKind.Include; set { if (value) SetRegionKind(RegionKind.Include); } }
    public string L_Exclude => T("Dışarıda bırak", "Leave out");
    public string L_Include => T("Yalnızca burası", "Only here");
    public string L_UndoRegion => T("Son çizimi geri al", "Undo last area");
    public string L_ClearRegions => T("Alanları temizle", "Clear areas");

    private void SetRegionKind(RegionKind kind)
    {
        _regionKind = kind;
        Notify(nameof(IsExclude), nameof(IsInclude), nameof(RegionKind));
    }

    public void AddRegion(IReadOnlyList<Vector2> points)
    {
        if (points.Count < 3) return;
        _mask.Add(new SelectionRegion(_regionKind, points));
        OnRegionsChanged();
    }

    private void OnRegionsChanged()
    {
        _regions = _mask.Regions.ToList();
        FilterCount();
        CommandManager.InvalidateRequerySuggested();
    }

    private void ForgetCount()
    {
        _count = null;
        _noise = null;
        _justCounted = false;
        _filtered = null;
        _counted = [];
    }

    private async Task CountAsync()
    {
        if (_photo is not { } photo) return;
        IsCounting = true;
        try
        {
            var result = await _app.CountStarsOfAsync(photo);
            if (result == null || photo != _photo) return;
            _justCounted = true;
            await ShowCountAsync();
        }
        finally
        {
            IsCounting = false;
        }
    }

    /// <summary>Shows the stars kept with the photo; the ones a place is known for are compared with the catalogue.</summary>
    private async Task ShowCountAsync()
    {
        if (Panel is not { CountedStars: { } stars } panel)
        {
            ForgetCount();
            RefreshCount();
            return;
        }

        var checkedStars = panel is { IsSolved: true, Wcs: { } wcs }
            ? await Task.Run(() => TransientAnomalyDetector.DetectAnomalies(stars, wcs, panel.Width, panel.Height, requireCalibration: true)
                .Select(o =>
                {
                    var sky = wcs.PixelToEquatorial(o.CenterX, o.CenterY);
                    return o.WithCelestialCoordinates(sky.RaDegrees, sky.DecDegrees, panel.Id);
                }).ToList())
            : stars;
        if (panel != Panel) return;
        _noise = panel.CountedNoise;
        _count = new DetectionResult(checkedStars, panel.Width, panel.Height, 1, TimeSpan.Zero, "", panel.AutoConfidenceThreshold);
        FilterCount();
    }

    private void FilterCount()
    {
        _filtered = Panel == null ? null : _count?.Filter(Panel.ConfidenceThreshold, _mask);
        _counted = _filtered?.FilteredObjects ?? [];
        RefreshCount();
        RefreshLayers();
    }

    // ---------------------------------------------------------------- share

    private bool _shareMarks, _shareConstellations, _shareDeepSky, _shareGrid, _shareSmall;
    private string _shareFormat = "JPG";

    public ICommand SavePictureCommand { get; }
    public ICommand SaveListCommand { get; }
    public string L_ShareIntro => T("Fotoğrafı ışık ayarlarıyla birlikte yeni bir dosyaya kaydeder. Asıl dosyanız değişmez.",
        "Saves the photo with its light settings to a new file. Your original is not changed.");
    public string L_ShareDraw => T("Üzerine çizilsin", "Draw on it");
    public string L_ShareMarks => T("Sayılan yıldızlar", "Counted stars");
    public string L_ShareSize => T("Boyut", "Size");
    public string L_ShareFull => T($"Asıl boyut ({Width:0} × {Height:0})", $"Full size ({Width:0} × {Height:0})");
    public string L_ShareSmall => T("Küçük (mesaj ve internet için)", "Small (for messages and the web)");
    public string L_ShareFormat => T("Dosya türü", "File type");
    public string ShareFormatNote => _shareFormat switch
    {
        "JPG" => T("Her yerde açılır, dosyası küçüktür.", "Opens everywhere, small file."),
        "PNG" => T("Kayıpsızdır, dosyası büyüktür.", "Lossless, large file."),
        _ => T("Kayıpsızdır, başka programlarda işlemek için.", "Lossless, for further work in other programs."),
    };
    public string L_SavePicture => T("Fotoğrafı kaydet…", "Save the photo…");
    public string L_SaveList => T("Yıldız listesini kaydet…", "Save the star list…");
    public string L_SaveListNote => T("Sayılan yıldızların konumları, tablo programları için (CSV) ya da yazılımlar için (JSON).",
        "The positions of the counted stars, for spreadsheets (CSV) or for programs (JSON).");
    public bool SharesMarks { get => _shareMarks; set { _shareMarks = value; RefreshLayers(); } }
    public bool SharesConstellations { get => _shareConstellations; set { _shareConstellations = value; RefreshLayers(); } }
    public bool SharesDeepSky { get => _shareDeepSky; set { _shareDeepSky = value; RefreshLayers(); } }
    public bool SharesGrid { get => _shareGrid; set { _shareGrid = value; RefreshLayers(); } }
    public bool IsFullSize { get => !_shareSmall; set { if (value) SetShareSmall(false); } }
    public bool IsSmallSize { get => _shareSmall; set { if (value) SetShareSmall(true); } }
    public bool IsJpg { get => _shareFormat == "JPG"; set { if (value) SetShareFormat("JPG"); } }
    public bool IsPng { get => _shareFormat == "PNG"; set { if (value) SetShareFormat("PNG"); } }
    public bool IsTiff { get => _shareFormat == "TIFF"; set { if (value) SetShareFormat("TIFF"); } }

    private void SetShareSmall(bool small)
    {
        _shareSmall = small;
        Notify(nameof(IsFullSize), nameof(IsSmallSize));
    }

    private void SetShareFormat(string format)
    {
        _shareFormat = format;
        Notify(nameof(IsJpg), nameof(IsPng), nameof(IsTiff), nameof(ShareFormatNote));
    }

    /// <summary>The user chooses where to save. The photo itself, or a frame it was made from, is never written over.</summary>
    private string? AskWhere(string title, string filter, string name)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = name };
        if (dialog.ShowDialog() != true || _photo == null) return null;
        string chosen = Path.GetFullPath(dialog.FileName);
        if (!_app.Library.Photos.SelectMany(p => p.SourceFrames.Append(p.FilePath)).OfType<string>()
                .Any(f => string.Equals(f, chosen, StringComparison.OrdinalIgnoreCase))) return chosen;
        _app.StatusMessage = T("Asıl fotoğrafın üzerine kaydedilmez. Başka bir ad seçin.", "The original photo is not written over. Choose another name.");
        return null;
    }

    private Task SavePictureAsync()
    {
        string ext = _shareFormat.ToLowerInvariant();
        string? target = AskWhere(L_SavePicture, $"{_shareFormat} (*.{ext})|*.{ext}", $"{_photo!.Name}_{T("paylas", "share")}.{ext}");
        return target == null ? Task.CompletedTask : SavePictureAsync(target);
    }

    public Task SavePictureAsync(string target)
    {
        var (photo, panel) = (_photo!, Panel!);
        const int smallSide = 2048;
        bool shrink = _shareSmall && Math.Max(panel.Width, panel.Height) > smallSide;
        double scale = shrink ? smallSide / (double)Math.Max(panel.Width, panel.Height) : 1.0;
        var stars = _counted;
        var config = new ExportConfig(
            _shareFormat, IncludeBoundingBoxes: _shareMarks, IncludeLabels: false,
            IncludeSphericalGrid: _shareGrid && IsSolved, IncludeConstellations: _shareConstellations && IsSolved,
            ResolutionMode: shrink ? "Custom" : "Native",
            CustomWidth: Math.Max(1, (int)Math.Round(panel.Width * scale)), CustomHeight: Math.Max(1, (int)Math.Round(panel.Height * scale)),
            TotalDetectedCount: stars.Count,
            FallbackBrightness: panel.Brightness, FallbackExposure: panel.Exposure, FallbackContrast: panel.Contrast,
            FallbackVignette: panel.Vignette, FallbackDenoise: panel.Denoise,
            IncludeDsoMarkers: _shareDeepSky && IsSolved, UseTurkishLanguage: Tr, IncludeCountInWatermark: HasCount && !IsCountStale);
        var wcs = Wcs;
        return _app.RunImageExportAsync(_shareFormat, photo.Name,
            (progress, token) => ResultExporter.ExportAdvancedImage(photo.FilePath, stars, target, config, wcs, null, null, progress, token),
            T($"Kaydedildi: {Path.GetFileName(target)}", $"Saved: {Path.GetFileName(target)}"));
    }

    private void SaveList()
    {
        string? target = AskWhere(L_SaveList, "CSV (*.csv)|*.csv|JSON (*.json)|*.json", $"{_photo!.Name}_{T("yildizlar", "stars")}.csv");
        if (target == null) return;
        try
        {
            if (string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase)) ResultExporter.ExportToJson(_counted, Wcs, target);
            else ResultExporter.ExportToCsv(_counted, target);
            _app.StatusMessage = T($"Kaydedildi: {Path.GetFileName(target)}", $"Saved: {Path.GetFileName(target)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _app.StatusMessage = T($"Kaydedilemedi: {ex.Message}", $"Could not save: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- notifications

    private void RefreshAll()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        foreach (var s in Steps) s.Refresh();
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshMapState()
    {
        Notify(nameof(IsOnMap), nameof(CanGoOnMap), nameof(CanGiveLightToMap), nameof(PlaceNote), nameof(HasPhoto));
        foreach (var s in Steps) s.Refresh();
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshLight()
    {
        Notify(nameof(Brightness), nameof(Exposure), nameof(Contrast), nameof(BrightnessText), nameof(ExposureText), nameof(ContrastText), nameof(Vignette), nameof(Denoise), nameof(VignetteText), nameof(DenoiseText), nameof(IsShowingOriginal));
        Steps[(int)PhotoStep.Light].Refresh();
    }

    private void RefreshPlace()
    {
        Notify(nameof(IsSolved), nameof(IsNotSolved), nameof(IsSearching), nameof(PlaceStatus), nameof(PlaceNote), nameof(CenterText), nameof(FieldText),
            nameof(ScaleText), nameof(L_FindPlace), nameof(ObjectsText));
        RefreshLayers();
        RefreshMapState();
    }

    private void RefreshCount()
    {
        Notify(nameof(HasCount), nameof(IsCountStale), nameof(CountValue), nameof(CountCaption), nameof(L_Count), nameof(BrightCount), nameof(MediumCount),
            nameof(FaintCount), nameof(UnusualCount), nameof(HasUnusual), nameof(UnusualText), nameof(ReliabilityText), nameof(HasReliability),
            nameof(IsAutoSensitivity), nameof(Sensitivity));
        Steps[(int)PhotoStep.Count].Refresh();
        CommandManager.InvalidateRequerySuggested();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name!);
        return true;
    }

    private void Notify(params string[] names)
    {
        foreach (string name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
