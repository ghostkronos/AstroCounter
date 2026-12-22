namespace AstroCounter.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using AstroCounter.Core.Library;

/// <summary>A short message over the page, with at most one thing to do about it. Goes away by itself.</summary>
public sealed class Notice(string text, string glyph, int seconds, string detail = "", string actionText = "", ICommand? action = null, bool isWarning = false)
{
    public string Text { get; } = text;
    public string Glyph { get; } = glyph;
    public string Detail { get; } = detail;
    public bool HasDetail => Detail.Length > 0;
    public string ActionText { get; } = actionText;
    public ICommand? Action { get; } = action;
    public bool HasAction => Action != null;
    public string Tint => isWarning ? "#FBBF24" : "#4ADE80";

    /// <summary>Tells whether the message is still true; without it, it always is.</summary>
    public Func<bool>? IsStillTrue { get; init; }
    public int SecondsLeft { get; set; } = seconds;
    /// <summary>Set while the mouse or the keyboard is on it, so that it does not vanish under the hand.</summary>
    public bool IsHeld { get; set; }
}

/// <summary>What the user is told while doing something else: messages over the page, and the work still running.</summary>
public partial class MainViewModel
{
    private const int MostNotices = 3;
    private DispatcherTimer? _noticeTimer;
    private Notice? _undoNotice;
    private ICommand? _closeNoticeCommand, _showStackingCommand, _showExportCommand;

    public ObservableCollection<Notice> Notices { get; } = [];
    public string L_CloseNotice => IsTurkish ? "Bildirimi kapat" : "Close this message";
    public ICommand CloseNoticeCommand => _closeNoticeCommand ??= new RelayCommand(p => Notices.Remove((Notice)p!), p => p is Notice);

    private void Show(Notice notice)
    {
        while (Notices.Count >= MostNotices) Notices.RemoveAt(0);
        Notices.Add(notice);
        if (_noticeTimer == null)
        {
            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _noticeTimer.Tick += (_, _) => CountDownNotices();
        }

        _noticeTimer.Start();
    }

    private void CountDownNotices()
    {
        foreach (var notice in Notices.ToList())
        {
            // What cannot be clicked at the moment must not run out meanwhile.
            if (notice.IsHeld || notice.Action?.CanExecute(null) == false) continue;
            if (--notice.SecondsLeft <= 0) Notices.Remove(notice);
        }

        if (Notices.Count == 0) _noticeTimer?.Stop();
    }

    /// <summary>A command for the button of a notice, which goes away once it was clicked.</summary>
    private Notice NoticeWith(string text, string glyph, int seconds, string detail, string actionText, Action action, Func<bool> isStillTrue, bool isWarning = false)
    {
        Notice? notice = null;
        notice = new Notice(text, glyph, seconds, detail, actionText, new RelayCommand(() =>
        {
            Notices.Remove(notice!);
            action();
        }), isWarning) { IsStillTrue = isStillTrue };
        return notice;
    }

    /// <summary>Only the last removal can be undone, so there is only one such notice.</summary>
    private void ShowUndoNotice(string message)
    {
        if (_undoNotice != null) Notices.Remove(_undoNotice);
        Show(_undoNotice = new Notice(message, "\uE74D", seconds: 9, actionText: L_Undo, action: UndoRemovalCommand) { IsStillTrue = () => CanUndoRemoval });
    }

    /// <summary>A message that something is on the map must not stay when it is taken off again.</summary>
    private void DropOutdatedNotices()
    {
        foreach (var notice in Notices.Where(n => n.IsStillTrue?.Invoke() == false).ToList()) Notices.Remove(notice);
    }

    /// <summary>Tells how putting photos on the map went.</summary>
    private void ShowPlaced(IReadOnlyList<PhotoItem> placed, IReadOnlyList<PhotoItem> notFound)
    {
        if (placed.Count > 0)
        {
            string text = placed.Count == 1
                ? (IsTurkish ? $"'{placed[0].Name}' gökyüzündeki yerine kondu." : $"'{placed[0].Name}' is at its place in the sky.")
                : (IsTurkish ? $"{placed.Count} fotoğraf gökyüzündeki yerine kondu." : $"{placed.Count} photos are at their place in the sky.");
            Show(NoticeWith(text, "\uE774", 10, "", IsTurkish ? "Göster" : "Show", () => ShowOnMap([.. placed]), () => placed.Any(Library.IsOnMap)));
        }

        if (notFound.Count == 0) return;
        string names = string.Join(", ", notFound.Take(3).Select(p => p.Name)) + (notFound.Count > 3 ? " …" : "");
        string lost = notFound.Count == 1
            ? (IsTurkish ? $"'{names}' haritaya konmadı: gökyüzündeki yeri bulunamadı." : $"'{names}' was not put on the map: its place in the sky was not found.")
            : (IsTurkish ? $"{notFound.Count} fotoğraf haritaya konmadı, yerleri bulunamadı: {names}" : $"{notFound.Count} photos were not put on the map, their place was not found: {names}");
        string advice = IsTurkish
            ? "Fotoğraflarım'da duruyor. Daha çok yıldız görünen bir kare ya da birkaç kareyi birleştirmek işe yarayabilir."
            : "Still in My photos. A frame with more stars, or combining several frames, may help.";
        Show(notFound.Count == 1
            ? NoticeWith(lost, "\uE783", 20, advice, IsTurkish ? "Ne yapabilirim?" : "What can I do?", () => OpenPhoto(notFound[0], PhotoStep.Place), StillLost, isWarning: true)
            : NoticeWith(lost, "\uE783", 20, advice, L_PagePhotos, () => Page = AppPage.Photos, StillLost, isWarning: true));

        bool StillLost() => notFound.Any(p => Library.Photos.Contains(p) && !Library.IsOnMap(p));
    }

    /// <summary>Tells about finished work on one photo, unless the user is looking at that photo.</summary>
    private void ShowDone(PhotoItem photo, string text, PhotoStep step, bool isWarning = false)
    {
        if (IsPhotoPage && Photo.Item == photo) return;
        Show(NoticeWith(text, isWarning ? "\uE783" : "\uE73E", 12, "", L_OpenPhoto, () => OpenPhoto(photo, step), () => Library.Photos.Contains(photo), isWarning));
    }

    /// <summary>The frames were combined while the user was somewhere else.</summary>
    internal void ShowStackDone(PhotoItem photo) => ShowDone(photo,
        IsTurkish ? $"Kareler birleştirildi: '{photo.Name}'" : $"Frames combined: '{photo.Name}'", PhotoStep.Combine);

    // ---------------------------------------------------------------- the work still running, under the menu

    private string _busyText = "";
    private double _stackingPercent;

    /// <summary>What is done with the photos at the moment, in a few words.</summary>
    public string BusyText { get => _busyText; private set => SetProperty(ref _busyText, value); }
    public string WaitingText => IsTurkish ? $"Sırada {_waiting.Count} iş daha var" : $"{_waiting.Count} more waiting";
    public bool HasWaiting => _waiting.Count > 0;
    public bool IsBusyStacking => _photo is { IsStacking: true };
    public double StackingPercent { get => _stackingPercent; internal set => SetProperty(ref _stackingPercent, value); }
    public string L_BusyStacking => IsTurkish ? "Kareler birleştiriliyor" : "Combining frames";
    public string L_BusyExport => IsTurkish ? "Harita kaydediliyor" : "Saving the map";
    public ICommand ShowStackingCommand => _showStackingCommand ??= new RelayCommand(() => OpenStacking([]));
    public ICommand ShowExportCommand => _showExportCommand ??= new RelayCommand(() =>
    {
        Page = AppPage.Sky;
        OpenSkyTab(SkyTab.Export);
    });

    private void OnWaitingChanged()
    {
        OnPropertyChanged(nameof(HasWaiting));
        OnPropertyChanged(nameof(WaitingText));
    }

    private string B_Reading => IsTurkish ? "Fotoğraflar okunuyor" : "Reading photos";
    private string B_Placing => IsTurkish ? "Gökyüzünde aranıyor" : "Searching the sky";
    private string B_Counting => IsTurkish ? "Yıldızlar sayılıyor" : "Counting stars";
}
