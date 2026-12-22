namespace AstroCounter.UI.ViewModels;

using System.Windows.Input;
using AstroCounter.Core.Library;

/// <summary>What is drawn over the sky map. The choice is kept, so the app opens with it.</summary>
public partial class MainViewModel
{
    private SkyLayers _layers = SkyLayers.Usual;
    private ICommand? _usualLayersCommand, _noLayersCommand;

    public SkyLayers Layers
    {
        get => _layers;
        set
        {
            if (_layers == value) return;
            _layers = value;
            foreach (string name in (string[])[nameof(Layers), nameof(ShownLayers), nameof(ShowConstellations), nameof(ShowConstellationNames), nameof(ShowGrid), nameof(ShowStars), nameof(ShowStarNames),
                nameof(ShowGalaxies), nameof(ShowNebulae), nameof(ShowClusters), nameof(ShowCounted), nameof(ShowCertainty), nameof(ShowCountedOnCountTab)]) OnPropertyChanged(name);
        }
    }

    /// <summary>With what the open tab adds by itself.</summary>
    public SkyLayers ShownLayers => IsSkyCountTab && IsSkyPanelOpen && _layers.HasFlag(SkyLayers.CountedOnCountTab) ? _layers | SkyLayers.Counted : _layers;

    private void Show(SkyLayers layer, bool on) => Layers = on ? _layers | layer : _layers & ~layer;

    public bool ShowConstellations { get => _layers.HasFlag(SkyLayers.Constellations); set => Show(SkyLayers.Constellations, value); }
    public bool ShowConstellationNames { get => _layers.HasFlag(SkyLayers.ConstellationNames); set => Show(SkyLayers.ConstellationNames, value); }
    public bool ShowGrid { get => _layers.HasFlag(SkyLayers.Grid); set => Show(SkyLayers.Grid, value); }
    public bool ShowStars { get => _layers.HasFlag(SkyLayers.Stars); set => Show(SkyLayers.Stars, value); }
    public bool ShowStarNames { get => _layers.HasFlag(SkyLayers.StarNames); set => Show(SkyLayers.StarNames, value); }
    public bool ShowGalaxies { get => _layers.HasFlag(SkyLayers.Galaxies); set => Show(SkyLayers.Galaxies, value); }
    public bool ShowNebulae { get => _layers.HasFlag(SkyLayers.Nebulae); set => Show(SkyLayers.Nebulae, value); }
    public bool ShowClusters { get => _layers.HasFlag(SkyLayers.Clusters); set => Show(SkyLayers.Clusters, value); }
    public bool ShowCounted { get => _layers.HasFlag(SkyLayers.Counted); set => Show(SkyLayers.Counted, value); }
    public bool ShowCertainty { get => _layers.HasFlag(SkyLayers.Certainty); set => Show(SkyLayers.Certainty, value); }
    public bool ShowCountedOnCountTab { get => _layers.HasFlag(SkyLayers.CountedOnCountTab); set => Show(SkyLayers.CountedOnCountTab, value); }

    public ICommand UsualLayersCommand => _usualLayersCommand ??= new RelayCommand(() => Layers = SkyLayers.Usual);
    public ICommand NoLayersCommand => _noLayersCommand ??= new RelayCommand(() => Layers &= SkyLayers.CountedOnCountTab);

    public string L_LayersNote => IsTurkish ? "Seçtikleriniz hatırlanır; uygulama hep böyle açılır. Haritada bir işarete tıklarsanız ne olduğunu söyler." : "Your choice is kept, and the app opens with it. Click a mark on the map to learn what it is.";
    public string L_LayersSky => IsTurkish ? "Gökyüzü" : "Sky";
    public string L_LayersStars => IsTurkish ? "Yıldızlar" : "Stars";
    public string L_LayersDeepSky => IsTurkish ? "Derin gökyüzü" : "Deep sky";
    public string L_LayersCount => IsTurkish ? "Sayılan yıldızlar" : "Counted stars";
    public string L_LayerLines => IsTurkish ? "Takımyıldızlar" : "Constellations";
    public string L_LayerLinesNames => IsTurkish ? "Adları" : "Their names";
    public string L_LayerGrid => IsTurkish ? "Koordinat ızgarası" : "Coordinate grid";
    public string L_LayerStars => IsTurkish ? "Yıldız haritası" : "Star map";
    public string L_LayerStarNames => IsTurkish ? "Yıldız adları" : "Star names";
    public string L_LayerGalaxies => IsTurkish ? "Galaksiler" : "Galaxies";
    public string L_LayerNebulae => IsTurkish ? "Bulutsular" : "Nebulae";
    public string L_LayerClusters => IsTurkish ? "Yıldız kümeleri" : "Star clusters";
    public string L_LayerCounted => IsTurkish ? "Kareyle işaretle" : "Mark with squares";
    public string L_LayerCertainty => IsTurkish ? "Eminliği yaz" : "Write the certainty";
    public string L_LayerCertaintyToolTip => IsTurkish ? "Yakınlaşınca her karenin altına, onun gerçekten yıldız olduğundan yüzde kaç emin olunduğunu yazar" : "Close up it writes under each square how certain it is that this is a star";
    public string L_LayerCountTab => IsTurkish ? "Sayım sekmesinde kendiliğinden göster" : "Show by itself on the Count tab";
    public string L_LayersUsual => IsTurkish ? "Önerilen" : "Recommended";
    public string L_LayersNone => IsTurkish ? "Hepsini gizle" : "Hide all";
}
