namespace AstroCounter.Tests;

using System.Collections.Generic;
using System.Linq;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Library;
using Xunit;

public class LogbookTests
{
    private static WcsMatrix At(double ra, double dec, double degrees) =>
        new(new CelestialCoordinates(ra, dec), 500, 500, degrees * 3.6, 20, 1000, 1000);

    [Fact]
    public void APhotoOfAndromeda_ShowsWhatIsInIt()
    {
        var facts = SkyFacts.From([At(10.68, 41.27, 6)], stacks: 1, frames: 30, stars: 2000);
        Assert.Contains(31, facts.Messier);
        Assert.Contains(110, facts.Messier);
        Assert.DoesNotContain(42, facts.Messier);
        Assert.True(facts.HasNorth);
        Assert.False(facts.HasSouth);
        Assert.InRange(facts.SkyShare, 0.0005, 0.0013); // 36 of 41,253 square degrees
        var reached = Logbook.NewlyReached(facts, new HashSet<string> { "firstLight" }).Select(m => m.Id).ToList();
        Assert.Equal(["ulughBeg", "andromeda", "firstStack"], reached);
    }

    [Fact]
    public void AWidePhoto_HoldsWholeConstellations_AndIsCountedOnceWhenTakenTwice()
    {
        var once = SkyFacts.From([At(84, 0, 40)], 0, 0, 0);
        var twice = SkyFacts.From([At(84, 0, 40), At(84, 0, 40)], 0, 0, 0);
        Assert.True(once.Constellations >= 1); // Orion
        Assert.Contains(42, once.Messier);
        Assert.True(once is { HasNorth: true, HasSouth: true });
        Assert.InRange(once.SkyShare, 0.025, 0.045);
        Assert.Equal((once.SkyShare, once.Constellations), (twice.SkyShare, twice.Constellations));
    }

    [Fact]
    public void WhatWasReached_IsReadBack_AndEveryIdIsUsedOnce()
    {
        Assert.Equal(["a", "z"], Logbook.Parse(Logbook.Write(["z", "a"])).Order());
        Assert.Empty(Logbook.Parse(null));
        Assert.Equal(Logbook.All.Count, Logbook.All.Select(m => m.Id).Distinct().Count());
        Assert.Empty(Logbook.NewlyReached(SkyFacts.None, new HashSet<string>()));
        // The catalogue must be able to show all of them.
        Assert.Equal(88, SkyCatalogue.Figures.Count);
        Assert.Equal([], Enumerable.Range(1, 110).Except(SkyFacts.Messiers.Select(m => m.Number)));
    }
}
