namespace AstroCounter.UI.ViewModels;

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using AstroCounter.Core.Library;
using Microsoft.Win32;

/// <summary>Giving the map to others as one file, and opening theirs.</summary>
public partial class MainViewModel
{
    private ICommand? _saveMapFileCommand, _openMapFileCommand;

    public ICommand SaveMapFileCommand => _saveMapFileCommand ??= new RelayCommand(async () => await ChooseAndSaveMapAsync(), () => MosaicProject.Panels.Any(p => p.IsSolved) && !IsExporting && !IsLoading);
    public ICommand OpenMapFileCommand => _openMapFileCommand ??= new RelayCommand(async () => await ChooseAndOpenMapAsync());

    public string L_ShareMap => IsTurkish ? "Haritayı paylaş" : "Share the map";
    public string L_ShareMapNote => IsTurkish
        ? "Fotoğraflarınız, yerleri ve sayılan yıldızlar tek dosyada. Alan kişi AstroCounter ile açıp içinde gezebilir. Klasör adlarınız ve fotoğrafların çekildiği konum dosyaya girmez."
        : "Your photos, their places and the counted stars in one file. Others can open it in AstroCounter and look around. The names of your folders and where the photos were taken stay out of it.";
    public string L_SaveMapFile => IsTurkish ? "Harita dosyası yap…" : "Make a map file…";
    public string L_OpenMapFile => IsTurkish ? "Harita dosyası aç" : "Open a map file";
    public string L_OpenMapFileDesc => IsTurkish ? "Başkasının paylaştığı gökyüzünde gezin. Kendi haritanız değişmez." : "Look around in a sky that someone shared. Your own map does not change.";
    private string MapFileFilter => (IsTurkish ? "AstroCounter haritası" : "AstroCounter map") + $" (*{MapFile.Extension})|*{MapFile.Extension}";

    private async Task ChooseAndSaveMapAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = L_ShareMap, Filter = MapFileFilter, DefaultExt = MapFile.Extension,
            FileName = SharedMaps.Title ?? (IsTurkish ? "Gökyüzüm" : "My sky"),
        };
        if (dialog.ShowDialog() == true) await SaveMapFileAsync(dialog.FileName);
    }

    public async Task SaveMapFileAsync(string path)
    {
        var counts = CaptureCounts().ToDictionary(c => c.PhotoId);
        var photos = CaptureLibrary().Photos
            .Where(p => Library.Photos.FirstOrDefault(q => q.Id == p.Id) is { IsMissing: false, HasOtherSize: false } photo && Library.IsOnMap(photo) && p.Wcs != null)
            .Select(p => new MapFile.Photo(p, counts.GetValueOrDefault(p.Id), Library.Photos.First(q => q.Id == p.Id).Thumbnail)).ToList();
        if (photos.Count == 0) return;
        var settings = CaptureLibrary().Settings;
        string name = Path.GetFileNameWithoutExtension(path);
        await RunImageExportAsync("", IsTurkish ? $"{photos.Count} fotoğraf" : $"{photos.Count} photos",
            (progress, cancel) => MapFile.Save(path, name, photos, settings, progress, cancel),
            IsTurkish ? $"Haritanız kaydedildi: {Path.GetFileName(path)}" : $"Your map was saved: {Path.GetFileName(path)}");
        if (File.Exists(path)) Reach(Logbook.Shared);
    }

    private async Task ChooseAndOpenMapAsync()
    {
        var dialog = new OpenFileDialog { Title = L_OpenMapFile, Filter = MapFileFilter };
        if (dialog.ShowDialog() == true) await OpenMapFileAsync(dialog.FileName);
    }

    public async Task OpenMapFileAsync(string path)
    {
        StatusMessage = IsTurkish ? "Harita açılıyor…" : "Opening the map…";
        try
        {
            string title = await Task.Run(() => SharedMaps.OpenBeside(path));
            StatusMessage = IsTurkish ? $"'{title}' kendi penceresinde açılıyor. Sizin haritanız burada duruyor." : $"'{title}' opens in its own window. Your map stays here.";
        }
        catch (MapFile.UnreadableException e)
        {
            StatusMessage = e.IsTooNew
                ? IsTurkish ? "Bu harita daha yeni bir AstroCounter ile yapılmış. Açmak için uygulamayı güncelleyin." : "This map was made with a newer AstroCounter. Update the app to open it."
                : IsTurkish ? "Bu dosya bir AstroCounter haritası değil ya da bozulmuş." : "This file is not an AstroCounter map, or it is damaged.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusMessage = IsTurkish ? $"Harita açılamadı: {e.Message}" : $"The map could not be opened: {e.Message}";
        }
    }
}
