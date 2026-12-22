namespace AstroCounter.Core.Models;

using System.Globalization;

/// <summary>Large numbers as they are written in the language of the app, whatever Windows is set to: 88.632 or 88,632.</summary>
public static class Numbers
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR"), English = CultureInfo.GetCultureInfo("en-US");
    public static CultureInfo Culture => Astrometry.CataloguePlateSolver.UseTurkishLanguage ? Turkish : English;
    public static string Grouped(double? number) => number?.ToString("N0", Culture) ?? "";
}
