namespace AstroCounter.Core.Library;

using AstroCounter.Core.Stacking;

/// <summary>What a file did for a stack. The names are saved with the photo: do not change them.</summary>
public enum FrameUse
{
    /// <summary>Its picture is part of the result.</summary>
    Combined,
    /// <summary>Taken with the lens covered; cleaned the others.</summary>
    Dark,
    /// <summary>Taken of an even surface; corrected dust and dark corners.</summary>
    Flat,
    /// <summary>It was there but not used.</summary>
    LeftOut,
}

/// <summary>One file a stack was made from.</summary>
/// <param name="Path">Where it was then.</param>
/// <param name="Use">What it did.</param>
/// <param name="Problem">Why it was left out.</param>
public sealed record SourceFrame(string Path, FrameUse Use, FrameProblem Problem = FrameProblem.None)
{
    /// <summary>Tells what became of every file, from the result of combining.</summary>
    /// <param name="frames">The photos that were given, with what happened to each.</param>
    /// <param name="recipe">The chosen dark and flat frames. A stack is only finished when all of them could be used.</param>
    public static IReadOnlyList<SourceFrame> From(IReadOnlyList<StackedFrame> frames, StackRecipe recipe)
    {
        var all = new List<SourceFrame>(frames.Count + recipe.Darks.Count + recipe.Flats.Count);
        foreach (var f in frames)
        {
            // Dark frames among the photos only count while none were chosen.
            var use = f.IsDark ? recipe.Darks.Count == 0 ? FrameUse.Dark : FrameUse.LeftOut
                : f.Used ? FrameUse.Combined : FrameUse.LeftOut;
            all.Add(new SourceFrame(f.Path, use, f.Reason));
        }

        all.AddRange(recipe.Darks.Select(p => new SourceFrame(p, FrameUse.Dark)));
        all.AddRange(recipe.Flats.Select(p => new SourceFrame(p, FrameUse.Flat)));
        return all;
    }
}
