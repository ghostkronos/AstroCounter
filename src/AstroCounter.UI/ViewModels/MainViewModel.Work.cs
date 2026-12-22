namespace AstroCounter.UI.ViewModels;

using System;
using System.ComponentModel;
using System.Windows.Threading;

/// <summary>Shows clearly that something is going on: a card over every page, or the whole page where it is empty meanwhile.</summary>
public partial class MainViewModel
{
    private DispatcherTimer? _workTimer;
    private WorkItem? _photoWork, _stackWork, _exportWork;
    private string _stackingText = "";

    /// <summary>Reading, placing and counting photos.</summary>
    public WorkItem PhotoWork => _photoWork ??= new WorkItem();
    /// <summary>Combining frames.</summary>
    public WorkItem StackWork => _stackWork ??= new WorkItem(ShowStackingCommand);
    public string ExportElapsedText => (_exportWork ??= new WorkItem()).ElapsedText;

    /// <summary>What is just done with the frames.</summary>
    public string StackingText { get => _stackingText; internal set => SetProperty(ref _stackingText, value); }

    public bool IsSkyOpening => IsPlaceholderVisible && IsLoading;
    public bool HasSkyPhotos => !IsPlaceholderVisible;
    public bool IsSkyEmpty => IsPlaceholderVisible && !IsLoading && Is2DViewActive && !IsAddListOpen;
    public string L_SkyOpening => IsTurkish ? "Gökyüzünüz açılıyor" : "Opening your sky";
    /// <summary>A panel takes the right side of the page, so what lies over the page moves beside it.</summary>
    public bool IsSidePanelShown => (IsSkyPage && IsSkyPanelOpen) || (IsPhotoPage && _photo is { IsCombineStep: false });

    public string MosaicUniqueText => IsTurkish ? $"{AstroCounter.Core.Models.Numbers.Grouped(MosaicUniqueStarsCount)} yıldız" : $"{AstroCounter.Core.Models.Numbers.Grouped(MosaicUniqueStarsCount)} stars";
    public string MosaicSharedText => IsTurkish ? $"{AstroCounter.Core.Models.Numbers.Grouped(MosaicOverlapStarsCount)} ortak" : $"{AstroCounter.Core.Models.Numbers.Grouped(MosaicOverlapStarsCount)} shared";

    private System.Collections.Generic.IReadOnlyList<AstroCounter.Core.Astrometry.MosaicPanel> _mapCards = [];
    /// <summary>The photos on the map for the list beside it. The same list while the photos are the same, so that their cards stay.</summary>
    public System.Collections.Generic.IReadOnlyList<AstroCounter.Core.Astrometry.MosaicPanel> MapCards
    {
        get
        {
            var now = MosaicProject.Panels;
            if (!System.Linq.Enumerable.SequenceEqual(_mapCards, now)) _mapCards = [.. now];
            return _mapCards;
        }
    }

    /// <summary>Called for every changed property; an empty name means the language changed.</summary>
    private void OnShownStateChanged(string? name)
    {
        if (_isDisposed) return;
        bool all = string.IsNullOrEmpty(name);
        if (name is nameof(IsPlaceholderVisible) or nameof(IsLoading) or nameof(Is2DViewActive) or nameof(IsAddListOpen))
        {
            OnPropertyChanged(nameof(IsSkyOpening));
            OnPropertyChanged(nameof(IsSkyEmpty));
            OnPropertyChanged(nameof(HasSkyPhotos));
        }

        if (name is nameof(IsSphereModeActive) or nameof(CurrentWcs) or nameof(ActiveEquirectangularProjection)) OnPropertyChanged(nameof(CenterText));
        if (name is nameof(IsSkyPage) or nameof(IsSkyPanelOpen) or nameof(IsPhotoPage)) OnPropertyChanged(nameof(IsSidePanelShown));
        if (name is nameof(MosaicPanels)) OnPropertyChanged(nameof(MapCards));
        if (name is nameof(MosaicUniqueStarsCount)) OnPropertyChanged(nameof(MosaicUniqueText));
        if (name is nameof(MosaicUniqueStarsCount) or nameof(PhotoCards) || (name is nameof(IsLoading) && !IsLoading)) OnUi(ReviewLogbookSoon);
        if (name is nameof(HasLibraryPhotos) || (name is nameof(IsLoading) && !IsLoading)) OnUi(OfferTourSoon);
        if (all) OnUi(TellTour);
        if (name is nameof(MosaicOverlapStarsCount)) OnPropertyChanged(nameof(MosaicSharedText));

        if (all || name is nameof(IsLoading) or nameof(BusyText) or nameof(StatusMessage) or nameof(ProgressValue) or nameof(HasWaiting) or nameof(IsBusyStacking)
            or nameof(StackingPercent) or nameof(StackingText) or nameof(IsExporting) or nameof(IsSkyPage) or nameof(IsPhotoPage) or nameof(IsPlaceholderVisible))
        {
            if (App.Current?.Dispatcher is { } ui && !ui.CheckAccess()) ui.BeginInvoke(UpdateWork);
            else UpdateWork();
        }
    }

    private static void OnUi(Action action)
    {
        if (App.Current?.Dispatcher is { } ui && !ui.CheckAccess()) ui.BeginInvoke(action);
        else action();
    }

    /// <summary>The photo page changed between combining frames and one of its other steps.</summary>
    internal void OnPhotoStepChanged()
    {
        OnPropertyChanged(nameof(IsSidePanelShown));
        UpdateWork();
        OfferTourSoon();
    }

    private void UpdateWork()
    {
        if (_isDisposed) return;
        string detail = HasWaiting ? $"{StatusMessage}  ({WaitingText})" : StatusMessage;
        PhotoWork.Update(IsLoading, BusyText, detail, ProgressValue, IsTurkish, isHidden: IsSkyPage && IsSkyOpening);
        StackWork.ShowText = L_ShowWork;
        StackWork.Update(IsBusyStacking, L_BusyStacking, StackingText, StackingPercent, IsTurkish, isHidden: IsPhotoPage && _photo is { IsCombineStep: true });
        var export = _exportWork ??= new WorkItem();
        export.Update(IsExporting, L_BusyExport, "", ExportProgressValue, IsTurkish);
        OnPropertyChanged(nameof(ExportElapsedText));

        if (PhotoWork.IsOver && StackWork.IsOver && export.IsOver && !IsLoading && !IsBusyStacking && !IsExporting)
        {
            _workTimer?.Stop();
            return;
        }

        if (_workTimer == null)
        {
            _workTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _workTimer.Tick += (_, _) => UpdateWork();
        }

        if (!_workTimer.IsEnabled) _workTimer.Start();
    }

    private string L_ShowWork => IsTurkish ? "Göster" : "Show";
}
