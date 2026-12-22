namespace AstroCounter.UI.ViewModels;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using AstroCounter.Core.Stacking;

/// <summary>One line of the list of files a photo was combined from: a file, or the heading over some of them.</summary>
public sealed class SourceFrameRow(string text, string note = "", string? path = null, bool isWarning = false)
{
    public string Text { get; } = text;
    public string Note { get; } = note;
    public string? Path { get; } = path;
    public bool IsHeading => Path == null;
    public string NoteColor => isWarning ? "#FBBF24" : "#8395AF";

    private static string T(string tr, string en) => CataloguePlateSolver.UseTurkishLanguage ? tr : en;

    /// <summary>A few words for the card; empty when the photo was not combined in the app.</summary>
    public static string Short(PhotoItem photo) => !photo.IsStack ? ""
        : photo.Frames is { } frames
            ? frames.Count(f => f.Use == FrameUse.Combined) is var used ? T($"{used} kareden birleştirildi", $"Combined from {used} frames") : ""
            : T($"Birleştirildi ({photo.SourceFrames.Count} kare verilmişti)", $"Combined ({photo.SourceFrames.Count} frames were given)");

    /// <summary>The same with what was not used, and how many files are gone.</summary>
    public static string Summary(PhotoItem photo, int gone)
    {
        var parts = new List<string> { Short(photo) };
        if (photo.Frames is { } frames)
        {
            int left = frames.Count(f => f.Use == FrameUse.LeftOut), darks = frames.Count(f => f.Use == FrameUse.Dark), flats = frames.Count(f => f.Use == FrameUse.Flat);
            if (left > 0) parts.Add(T($"{left} kare kullanılmadı", $"{left} not used"));
            if (darks > 0) parts.Add(T($"{darks} dark kare", $"{darks} dark frame{(darks == 1 ? "" : "s")}"));
            if (flats > 0) parts.Add(T($"{flats} flat kare", $"{flats} flat frame{(flats == 1 ? "" : "s")}"));
        }

        if (gone > 0) parts.Add(T($"{gone} dosya yerinde değil", $"{gone} file{(gone == 1 ? "" : "s")} not found"));
        return string.Join("  ·  ", parts);
    }

    /// <summary>Every file the photo is known to be made from.</summary>
    public static IReadOnlyList<string> Paths(PhotoItem photo) =>
        photo.Frames?.Select(f => f.Path).ToList()
        ?? [.. photo.SourceFrames, .. photo.Recipe?.Darks ?? [], .. photo.Recipe?.Flats ?? []];

    public static IReadOnlyList<SourceFrameRow> List(PhotoItem photo, IReadOnlySet<string> gone)
    {
        var rows = new List<SourceFrameRow>();
        if (photo.Frames is { } frames)
        {
            Add(T("Birleştirilen kareler", "Combined frames"), frames.Where(f => f.Use == FrameUse.Combined));
            Add(T("Kullanılmayan kareler", "Frames that were not used"), frames.Where(f => f.Use == FrameUse.LeftOut));
            Add(T("Dark kareler (kumlanmayı ve sıcak pikselleri azaltmak için)", "Dark frames (to reduce grain and hot pixels)"), frames.Where(f => f.Use == FrameUse.Dark));
            Add(T("Flat kareler (toz ve kenar kararmasını düzeltmek için)", "Flat frames (to correct dust and dark corners)"), frames.Where(f => f.Use == FrameUse.Flat));
        }
        else
        {
            // Combined before the app noted what became of each frame. That is said, not guessed.
            Add(T("Verilen kareler (hangilerinin kullanıldığı o zaman kaydedilmemiş)", "Frames that were given (which of them were used was not noted then)"),
                photo.SourceFrames.Select(p => new SourceFrame(p, FrameUse.Combined)));
            Add(T("Seçilen dark kareler", "Chosen dark frames"), (photo.Recipe?.Darks ?? []).Select(p => new SourceFrame(p, FrameUse.Dark)));
            Add(T("Seçilen flat kareler", "Chosen flat frames"), (photo.Recipe?.Flats ?? []).Select(p => new SourceFrame(p, FrameUse.Flat)));
        }

        return rows;

        void Add(string heading, IEnumerable<SourceFrame> group)
        {
            var files = group.ToList();
            if (files.Count == 0) return;
            rows.Add(new SourceFrameRow($"{heading}: {files.Count}"));
            foreach (var f in files)
            {
                bool isGone = gone.Contains(f.Path);
                string why = f.Use == FrameUse.LeftOut ? Reason(f.Problem) : "";
                string lost = isGone ? T("Dosyası yerinde değil", "File not found") : "";
                rows.Add(new SourceFrameRow(System.IO.Path.GetFileName(f.Path), why.Length > 0 && isGone ? $"{why}. {lost}" : why + lost, f.Path, isGone));
            }
        }
    }

    private static string Reason(FrameProblem problem) => problem switch
    {
        FrameProblem.Unreadable => T("Dosya okunamadı", "The file could not be read"),
        FrameProblem.OtherSize => T("Boyutu diğerlerinden farklıydı", "Its size differed from the others"),
        FrameProblem.TooFewStars => T("Yeterince yıldız bulunamadı", "Too few stars were found"),
        FrameProblem.NoMatch => T("Yıldızları diğerleriyle eşleşmedi", "Its stars did not match the others"),
        FrameProblem.Blurred => T("Bulanık ya da yıldızları iz yapmış", "Blurred, or its stars are trailed"),
        FrameProblem.Clouded => T("Çok az yıldız var (bulut olabilir)", "Very few stars (clouds, perhaps)"),
        _ => T("Dark kare; ayrıca seçtiğiniz dark kareler kullanıldı", "A dark frame; the dark frames you chose were used instead"),
    };
}
