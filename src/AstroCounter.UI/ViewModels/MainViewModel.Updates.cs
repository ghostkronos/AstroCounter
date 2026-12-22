namespace AstroCounter.UI.ViewModels;

using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AstroCounter.Core.Library;
using AstroCounter.Core.Updates;

/// <summary>New versions: looked for quietly after the start, fetched in the background and installed when the app is closed.</summary>
public partial class MainViewModel
{
    private enum UpdateState { Unknown, Looking, Latest, Fetching, Ready, NoAnswer, Damaged, Failed, CannotInstall }

    private readonly CancellationTokenSource _updateCancel = new();
    private AppUpdater? _updater;
    private UpdateState _updateState;
    private Version? _newVersion;
    private double _updatePercent;
    private bool _updatesAutomatically = true, _isInstallStarted;
    private ICommand? _checkUpdateCommand, _installUpdateCommand;

    private static string ProgramFolder => AppContext.BaseDirectory;

    /// <summary>Only a finished package brings .NET along. A program built from the source code is not replaced.</summary>
    private static bool IsPackage => File.Exists(Path.Combine(ProgramFolder, "coreclr.dll"));

    public string L_LearnUpdates => IsTurkish ? "Güncellemeler" : "Updates";
    public string L_UpdateAutomatic => IsTurkish ? "Yeni sürümleri kendiliğinden indir ve kur" : "Fetch and install new versions by itself";
    public string L_UpdateCheck => IsTurkish ? "Şimdi denetle" : "Check now";
    public string L_UpdateInstall => IsTurkish ? "Yeniden başlat ve kur" : "Restart and install";
    public string L_UpdateNote => IsTurkish
        ? "Fotoğraflarınız, haritanız, sayımlarınız ve ayarlarınız ayrı bir klasörde durur; güncelleme onlara dokunmaz. Denetlerken GitHub'a sizinle ilgili bir bilgi gönderilmez."
        : "Your photos, map, counts and settings are kept in a folder of their own; an update does not touch them. Nothing about you is sent to GitHub when checking.";
    public bool IsUpdateReady => _updateState == UpdateState.Ready;
    private string ThisVersion => AppUpdater.Plain(typeof(App).Assembly.GetName().Version!).ToString(3);

    public string UpdateText => (IsTurkish ? $"Kurulu sürüm {ThisVersion}. " : $"Installed version {ThisVersion}. ") + (_updateState, IsTurkish) switch
    {
        (UpdateState.Looking, true) => "Yeni sürüm aranıyor…",
        (UpdateState.Looking, false) => "Looking for a new version…",
        (UpdateState.Latest, true) => "En yeni sürüm bu.",
        (UpdateState.Latest, false) => "This is the latest one.",
        (UpdateState.Fetching, true) => $"{_newVersion} indiriliyor, %{_updatePercent:0}.",
        (UpdateState.Fetching, false) => $"Fetching {_newVersion}, {_updatePercent:0}%.",
        (UpdateState.Ready, true) => $"{_newVersion} hazır. Uygulamayı kapatınca kurulur.",
        (UpdateState.Ready, false) => $"{_newVersion} is ready. It is installed when you close the app.",
        (UpdateState.NoAnswer, true) => "Yeni sürüme bakılamadı. İnternet bağlantınızı denetleyin.",
        (UpdateState.NoAnswer, false) => "Could not look for a new version. Check your internet connection.",
        (UpdateState.Damaged, true) => "Yeni sürüm eksik ya da bozuk indi, kullanılmadı. Yeniden denetleyebilirsiniz.",
        (UpdateState.Damaged, false) => "The new version arrived damaged and was not used. You can check again.",
        (UpdateState.Failed, true) => $"{_newVersion} kurulamadı, eski sürüm yerinde. Yeniden denetleyip kurabilirsiniz.",
        (UpdateState.Failed, false) => $"{_newVersion} could not be installed; the old version is in place. You can check again and install it.",
        (UpdateState.CannotInstall, true) => $"Yeni sürüm var: {_newVersion}. Bu kopya kendini yenileyemiyor; aşağıdaki Kaynak kodu düğmesinden sayfaya gidip elle indirebilirsiniz.",
        (UpdateState.CannotInstall, false) => $"There is a new version: {_newVersion}. This copy cannot renew itself; you can download it by hand from the page behind Source code below.",
        _ => "",
    };

    public bool UpdatesAutomatically
    {
        get => _updatesAutomatically;
        set
        {
            if (!SetProperty(ref _updatesAutomatically, value)) return;
            NoteUpdate(n => n with { Automatic = value });
            if (value && _updateState == UpdateState.Unknown) _ = LookForUpdateAsync(byHand: false);
        }
    }

    public ICommand CheckUpdateCommand => _checkUpdateCommand ??= new RelayCommand(() => _ = LookForUpdateAsync(byHand: true),
        () => _updater != null && _updateState is not (UpdateState.Looking or UpdateState.Fetching or UpdateState.Ready));
    public ICommand InstallUpdateCommand => _installUpdateCommand ??= new RelayCommand(() =>
    {
        if (StartInstalling(startsAgain: true)) Application.Current.MainWindow?.Close();
    }, () => IsUpdateReady && !IsLoading && !IsExporting && !IsBusyStacking);

    /// <summary>Called once the window is open. A window with a map of someone else leaves updates to the user's own.</summary>
    public async Task BeginUpdatesAsync()
    {
        if (SharedMaps.Title != null) return;
        _updater = new AppUpdater(LibraryStore.DefaultFolder, typeof(App).Assembly.GetName().Version!);
        var notes = _updater.Notes;
        _updatesAutomatically = notes.Automatic;
        OnPropertyChanged(nameof(UpdatesAutomatically));
        CommandManager.InvalidateRequerySuggested();
        if (!IsPackage) return;
        try
        {
            // The start is busy enough, and the program that installed this version may still be closing.
            await Task.Delay(TimeSpan.FromSeconds(12), _updateCancel.Token);
            if (notes.Installed == _updater.Current)
            {
                NoteUpdate(n => n with { Installed = null });
                Show(new Notice(IsTurkish ? $"AstroCounter {ThisVersion} sürümüne güncellendi." : $"AstroCounter was updated to {ThisVersion}.", "\uE73E", 12,
                    IsTurkish ? "Fotoğraflarınız ve haritanız olduğu gibi duruyor." : "Your photos and your map are as they were."));
            }

            await Task.Run(() => _updater.RemoveOld(ProgramFolder));
            if (notes.Failed is { } failed && failed > _updater.Current)
            {
                _newVersion = failed;
                Tell(UpdateState.Failed);
            }
            else if (_updatesAutomatically && DateTime.UtcNow - notes.LastCheck is var since && (since > TimeSpan.FromHours(6) || since < TimeSpan.Zero || _updater.FindReady() != null))
            {
                await LookForUpdateAsync(byHand: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed meanwhile.
        }
    }

    private async Task LookForUpdateAsync(bool byHand)
    {
        if (_updater is not { } updater || _updateState is UpdateState.Looking or UpdateState.Fetching or UpdateState.Ready) return;
        if (!byHand && !IsPackage) return;
        var cancel = _updateCancel.Token;
        try
        {
            Tell(UpdateState.Looking);
            AppRelease? release = null;
            try
            {
                release = await updater.FindAsync(cancel);
                NoteUpdate(n => n with { LastCheck = DateTime.UtcNow, Failed = null });
            }
            catch (Exception e) when (e is (HttpRequestException or OperationCanceledException) && !cancel.IsCancellationRequested && IsPackage && updater.FindReady() != null)
            {
                // Without a connection the version fetched before is still good.
            }

            _newVersion = release?.Version ?? (IsPackage ? updater.FindReady() : null);
            if (_newVersion == null)
            {
                Tell(UpdateState.Latest);
                return;
            }

            if (!IsPackage || !await Task.Run(() => AppUpdater.CanWriteTo(ProgramFolder)))
            {
                Tell(UpdateState.CannotInstall);
                return;
            }

            if (release != null)
            {
                _updatePercent = 0;
                Tell(UpdateState.Fetching);
                var progress = new Progress<double>(p =>
                {
                    if (_updateState != UpdateState.Fetching || p - _updatePercent < 1) return;
                    _updatePercent = p;
                    OnPropertyChanged(nameof(UpdateText));
                });
                await Task.Run(() => updater.FetchAsync(release, progress, cancel), cancel);
            }

            Tell(UpdateState.Ready);
            Show(NoticeWith(IsTurkish ? $"AstroCounter {_newVersion} hazır." : $"AstroCounter {_newVersion} is ready.", "\uE896", 20,
                IsTurkish ? "Uygulamayı kapatınca kurulur. Fotoğraflarınız ve haritanız yerinde kalır." : "It is installed when you close the app. Your photos and your map stay.",
                L_UpdateInstall, () => InstallUpdateCommand.Execute(null), () => IsUpdateReady));
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (!cancel.IsCancellationRequested) Tell(UpdateState.NoAnswer);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Tell(UpdateState.Damaged);
        }
    }

    /// <summary>When the window is closed: the version that is ready goes in, unless Windows is shutting down.</summary>
    internal void InstallUpdateAtEnd()
    {
        if (_updatesAutomatically) StartInstalling(startsAgain: false);
    }

    private bool StartInstalling(bool startsAgain)
    {
        if (_isInstallStarted || !IsUpdateReady || _updater == null || _newVersion == null) return false;
        try
        {
            _updater.StartInstalling(_newVersion, ProgramFolder, startsAgain);
            return _isInstallStarted = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Tell(UpdateState.Failed);
            return false;
        }
    }

    private void NoteUpdate(Func<UpdateNotes, UpdateNotes> change)
    {
        try
        {
            if (_updater != null) _updater.Notes = change(_updater.Notes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is only looked for once more than needed.
        }
    }

    private void Tell(UpdateState state)
    {
        _updateState = state;
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(IsUpdateReady));
        CommandManager.InvalidateRequerySuggested();
    }
}
