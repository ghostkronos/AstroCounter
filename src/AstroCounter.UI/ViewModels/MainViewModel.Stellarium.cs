namespace AstroCounter.UI.ViewModels;

using System;
using System.Threading.Tasks;
using AstroCounter.Core.Stellarium;

/// <summary>Connecting to Stellarium: switches its plugin on, starts it, follows it, and lets go of it again.</summary>
public partial class MainViewModel
{
    private const int LostAfter = 4;
    private int _unanswered;
    private bool _isPollingStellarium, _isStellariumConnecting;
    private string? _stellariumHelp;

    /// <summary>Stellarium's sky is turned by this much, clockwise. 0 while it is not connected.</summary>
    public event Action<double>? RequestSetSkyRoll;

    /// <summary>Height of the 3D view for each unit of its width. Stellarium tells how high its view is, this app how wide.</summary>
    public double SphereShape { get; set; } = 0.75;

    /// <summary>What the user can do when the connection did not work; null when there is nothing to say.</summary>
    public string? StellariumHelp
    {
        get => _stellariumHelp;
        private set
        {
            if (SetProperty(ref _stellariumHelp, value)) OnPropertyChanged(nameof(HasStellariumHelp));
        }
    }

    public bool HasStellariumHelp => _stellariumHelp != null;

    public async Task ToggleStellariumAsync()
    {
        // Stellarium can take half a minute to start; a second click must not start it again.
        if (_isStellariumConnecting) return;
        _isStellariumConnecting = true;
        StellariumHelp = null;
        try
        {
            if (IsStellariumConnected) await LetGoOfStellariumAsync(lost: false);
            else await ConnectStellariumAsync();
        }
        finally
        {
            _isStellariumConnecting = false;
        }
    }

    private async Task ConnectStellariumAsync()
    {
        StellariumStatusText = IsTurkish ? "Bağlanıyor…" : "Connecting…";
        var setup = await Task.Run(() => StellariumSetup.Read());
        _stellariumClient.ServerUrl = $"http://127.0.0.1:{setup.Port}";
        if (!await _stellariumClient.CheckConnectionAsync() && await StartStellariumAsync(setup) is { } problem)
        {
            StellariumStatusText = IsTurkish ? "Stellarium'a bağlan" : "Connect to Stellarium";
            StellariumHelp = problem;
            StatusMessage = IsTurkish ? "Stellarium'a bağlanılamadı. Ne yapabileceğiniz Katmanlar'da yazıyor." : "Could not connect to Stellarium. Layers says what you can do.";
            return;
        }

        await _stellariumClient.PrepareAsync();
        _unanswered = 0;
        IsStellariumConnected = true;
        StellariumStatusText = IsTurkish ? "Stellarium bağlı" : "Stellarium connected";
        _stellariumPollTimer.Start();
        if (CurrentWcs != null || IsSphereModeActive) await SyncCurrentCenterToStellariumAsync();
        else if (!string.IsNullOrEmpty(SelectedImagePath)) await ExecutePlateSolveAsync();
        else if (await _stellariumClient.GetStatusAsync() is { IsConnected: true } status) ApplyStellariumSkyAngle(status.SkyRollAngleDegrees);
        Reach(AstroCounter.Core.Library.Logbook.Stellarium);
        StatusMessage = IsTurkish ? "Stellarium bağlı. İkisi birlikte hareket ediyor." : "Stellarium is connected. The two move together.";
    }

    /// <summary>Starts Stellarium with its plugin on. Null when it answers, otherwise what the user should do.</summary>
    private async Task<string?> StartStellariumAsync(StellariumSetup setup)
    {
        if (setup.AsksPassword)
        {
            return IsTurkish
                ? "Stellarium'un uzaktan kontrolüne parola konmuş. Stellarium'da F2, Eklentiler, Uzaktan Kontrol, Yapılandır yolunu izleyip parolayı kapatın, sonra yeniden bağlanın."
                : "Stellarium's remote control has a password. In Stellarium open F2, Plugins, Remote Control, configure, switch the password off and connect again.";
        }

        if (StellariumSetup.IsRunning)
        {
            return IsTurkish
                ? "Stellarium açık, ama uzaktan kontrol eklentisi kapalı. Stellarium'u kapatıp yeniden bağlanın; eklentiyi AstroCounter açar."
                : "Stellarium is open, but its remote control plugin is off. Close Stellarium and connect again; AstroCounter switches the plugin on.";
        }

        if (StellariumLauncher.FindStellariumExecutable() is not { } program)
        {
            return IsTurkish
                ? "Stellarium bu bilgisayarda bulunamadı. Ücretsizdir; stellarium.org adresinden kurabilirsiniz. Başka bir klasördeyse önce onu kendiniz açın."
                : "Stellarium was not found on this computer. It is free; you can get it at stellarium.org. If it is in another folder, open it yourself first.";
        }

        if (setup is { Exists: true, IsReady: false })
        {
            try
            {
                await Task.Run(() => StellariumSetup.SwitchOn());
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                return IsTurkish
                    ? "Stellarium'un ayar dosyası değiştirilemedi. Eklentiyi kendiniz açabilirsiniz: F2, Eklentiler, Uzaktan Kontrol, Başlangıçta yükle."
                    : "Stellarium's settings file could not be changed. You can switch the plugin on yourself: F2, Plugins, Remote Control, Load at startup.";
            }
        }

        StatusMessage = IsTurkish ? "Stellarium açılıyor. İlk açılış yarım dakika sürebilir…" : "Starting Stellarium. The first time can take half a minute…";
        bool started = await Task.Run(() => StellariumLauncher.LaunchWindowed(program));
        if (started && !setup.Exists)
        {
            return IsTurkish
                ? "Stellarium ilk kez açıldı ve ayarlarını hazırlıyor. Açılınca kapatıp yeniden bağlanın; gerisini AstroCounter ayarlar."
                : "Stellarium was opened for the first time and is preparing its settings. When it is open, close it and connect again; AstroCounter does the rest.";
        }

        for (int i = 0; started && i < 60; i++)
        {
            await Task.Delay(1000);
            if (await _stellariumClient.CheckConnectionAsync()) return null;
        }

        return IsTurkish
            ? $"Stellarium yanıt vermedi. F2, Eklentiler, Uzaktan Kontrol'de eklentinin yüklendiğine ve sunucunun {setup.Port} numaralı kapıda açık olduğuna bakın."
            : $"Stellarium did not answer. Check under F2, Plugins, Remote Control that the plugin is loaded and its server is on at port {setup.Port}.";
    }

    /// <summary>North goes back up, and Stellarium gets back the settings it had.</summary>
    private async Task LetGoOfStellariumAsync(bool lost)
    {
        _stellariumPollTimer.Stop();
        IsStellariumConnected = false;
        StellariumStatusText = IsTurkish ? "Stellarium'a bağlan" : "Connect to Stellarium";
        _userManualAngleOffset = 0;
        ApplyStellariumSkyAngle(0);
        StatusMessage = lost
            ? IsTurkish ? "Stellarium kapandı. Harita yine kuzey yukarıda." : "Stellarium was closed. The map has north up again."
            : IsTurkish ? "Stellarium bağlantısı kesildi." : "Stellarium disconnected.";
        if (!lost) await _stellariumClient.RestoreAsync();
    }

    private async void StellariumPollTimer_Tick(object? sender, EventArgs e)
    {
        // Ticks every 220 ms but a reply can take seconds: overlapping polls finish out of order and pull the view back.
        if (!IsStellariumConnected || _isPollingStellarium || Environment.TickCount64 - _lastSyncTicks < 450) return;
        _isPollingStellarium = true;
        try
        {
            var status = await _stellariumClient.GetStatusAsync();
            if (!IsStellariumConnected) return;
            if (!status.IsConnected)
            {
                if (++_unanswered >= LostAfter) await LetGoOfStellariumAsync(lost: true);
                return;
            }

            _unanswered = 0;
            // The user may have moved here while the answer was on its way.
            if (IsStellariumSyncEnabled && Environment.TickCount64 - _lastSyncTicks >= 450) FollowStellarium(status);
        }
        catch (Exception problem)
        {
            System.Diagnostics.Debug.WriteLine(problem);
        }
        finally
        {
            _isPollingStellarium = false;
        }
    }

    private void FollowStellarium(StellariumStatus status)
    {
        ApplyStellariumSkyAngle(status.SkyRollAngleDegrees);
        double high = status.CurrentFovDegrees;
        var at = status.CurrentCoordinates;
        bool zoomed = high > 0.01 && Math.Abs(high - _lastPolledStellariumFov) / Math.Max(0.05, _lastPolledStellariumFov) > 0.015;
        bool moved = at.AngularDistanceTo(_lastPolledStellariumCoords) > Math.Max(0.001, high * 0.002);
        if (!zoomed && !moved) return;

        (_lastPolledStellariumCoords, _lastPolledStellariumFov) = (at, high);
        _isSyncingFromStellarium = true;
        try
        {
            RequestSet3DCamera?.Invoke(at.RaDegrees, at.DecDegrees, high > 0.01 ? WideOf(high) : _sphereCameraFov);
            double perDegree = _activeEquirectangularProjection?.PixelsPerDegreeY ?? (CurrentWcs is { PixelScaleArcsec: > 0.01 } wcs && HasSkySolution ? 3600.0 / wcs.PixelScaleArcsec : 0);
            if (zoomed && perDegree > 0) RequestSetVisiblePixelsHeight?.Invoke(high * perDegree);

            double x = 0, y = 0;
            bool onMap = _activeEquirectangularProjection != null
                ? _activeEquirectangularProjection.EquatorialToCanvas(at.RaDegrees, at.DecDegrees, out x, out y)
                : CurrentWcs != null && HasSkySolution && CurrentWcs.EquatorialToPixel(at, out x, out y);
            double w = Math.Max(1, CanvasWidth), h = Math.Max(1, CanvasHeight);
            if (onMap && x >= -w * 1.5 && x <= w * 2.5 && y >= -h * 1.5 && y <= h * 2.5) RequestCenterOnPixel?.Invoke(x, y);
        }
        finally
        {
            _isSyncingFromStellarium = false;
        }
    }

    private double WideOf(double high) => Core.Astrometry.SkyCamera.Across(Math.Min(high, 120), SphereShape, 1);
    private double HighOf(double wide) => Core.Astrometry.SkyCamera.Across(wide, 1, SphereShape);
}
