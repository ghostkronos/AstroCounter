namespace AstroCounter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Astrometry;
using AstroCounter.Core.Stellarium;
using Xunit;

public class StellariumTests
{
    private const string Settings = "[main]\nversion      = 26.3\n\n[RemoteControl]\nautostart    = false\nport         = 8123\n\n[plugins_load_at_startup]\nExoplanets   = true\nRemoteControl = false\n";

    [Fact]
    public void SwitchedOn_ChangesOnlyTheTwoSwitches()
    {
        string after = StellariumSetup.SwitchedOn(Settings);
        var setup = StellariumSetup.Of(after);
        Assert.True(setup.IsReady);
        Assert.Equal(8123, setup.Port);
        var (old, now) = (Settings.Split('\n'), after.Split('\n'));
        Assert.Equal(old.Length, now.Length);
        Assert.Equal(2, old.Zip(now).Count(p => p.First != p.Second));
        Assert.Equal(after, StellariumSetup.SwitchedOn(after));
    }

    [Fact]
    public void SwitchedOn_AddsWhatIsMissing_AndKeepsLineEnds()
    {
        string after = StellariumSetup.SwitchedOn("[main]\r\nversion = 26.3\r\n");
        Assert.True(StellariumSetup.Of(after).IsReady);
        Assert.StartsWith("[main]\r\nversion = 26.3\r\n", after);
        Assert.DoesNotContain("\n", after.Replace("\r\n", ""));
    }

    [Fact]
    public void SwitchOn_KeepsTheFirstCopy()
    {
        string folder = Directory.CreateTempSubdirectory("stel").FullName, path = Path.Combine(folder, "config.ini");
        try
        {
            File.WriteAllText(path, Settings);
            StellariumSetup.SwitchOn(path);
            File.WriteAllText(path, Settings.Replace("8123", "8124"));
            StellariumSetup.SwitchOn(path);
            Assert.True(StellariumSetup.Read(path).IsReady);
            Assert.Equal(8124, StellariumSetup.Read(path).Port);
            Assert.Equal(Settings, File.ReadAllText(path + StellariumSetup.CopyEnding));
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(false, 310)]
    [InlineData(true, 0)]
    public async Task Roll_IsHowFarNorthLeansToTheRight(bool equatorial, double roll)
    {
        // Looking east at the horizon from latitude 40, north is on the left: it leans 50 degrees to the left of up.
        var client = Client(equatorial, "[0,1,0]", []);
        var status = await client.GetStatusAsync();
        Assert.True(status.IsConnected);
        Assert.Equal(roll, status.SkyRollAngleDegrees, 1);
    }

    [Fact]
    public async Task Restore_PutsBackWhatPrepareChanged()
    {
        var sent = new List<string>();
        using var client = Client(false, "[0,1,0]", sent);
        await client.PrepareAsync();
        Assert.Contains(sent, s => s.Contains("StelMovementMgr.equatorialMount") && s.Contains("true"));
        Assert.DoesNotContain(sent, s => s.Contains("StelCore.flipVert")); // was off already
        sent.Clear();
        await client.RestoreAsync();
        Assert.Contains(sent, s => s.Contains("StelMovementMgr.equatorialMount") && s.Contains("false"));
        Assert.Contains(sent, s => s.Contains("StelCore.flipHorz") && s.Contains("true"));
        Assert.Contains(sent, s => s.Contains("timerate=1.1574074074074073E-05"));
        sent.Clear();
        await client.RestoreAsync();
        Assert.Empty(sent);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(3)]
    public void CameraHeight_AndWidth_AreTheSameView(double high)
    {
        double wide = SkyCamera.Across(high, 600, 1000);
        Assert.True(wide > high);
        Assert.Equal(high, SkyCamera.Across(wide, 1000, 600), 6);
    }

    private static StellariumClient Client(bool equatorial, string altAz, List<string> sent) => new("http://127.0.0.1:1", new HttpClient(new Answers(request =>
    {
        string path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post) sent.Add(path + "?" + request.Content!.ReadAsStringAsync().Result);
        return path.EndsWith("status")
            ? "{\"location\":{\"latitude\":40},\"time\":{\"timerate\":1.1574074074074073e-05},\"view\":{\"fov\":60},\"propertyChanges\":{\"id\":1,\"changes\":{\"StelMovementMgr.equatorialMount\":" + (equatorial ? "true" : "false")
                + ",\"StelCore.flipHorz\":true,\"StelCore.flipVert\":false,\"LandscapeMgr.landscapeDisplayed\":true}}}"
            : path.EndsWith("view") ? "{\"altAz\":\"" + altAz + "\",\"j2000\":\"[1, 0, 0]\"}" : "ok";
    })));

    private sealed class Answers(Func<HttpRequestMessage, string> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer(request)) });
    }
}
