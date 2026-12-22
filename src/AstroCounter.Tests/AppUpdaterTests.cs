namespace AstroCounter.Tests;

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using AstroCounter.Core.Updates;
using Xunit;

public sealed class AppUpdaterTests : IDisposable
{
    private const string Address = "https://github.com/ghostkronos/AstroCounter/releases/download/v2.1.0/AstroCounter-portable-win-x64.zip";
    private readonly string _folder = Directory.CreateTempSubdirectory("astro-update").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Answer(string tag = "v2.1.0", string address = Address, string hash = "", long size = 10, string more = "") =>
        $$"""{"tag_name":"{{tag}}",{{more}}"assets":[{"name":"notes.txt"},{"name":"AstroCounter-portable-win-x64.zip","size":{{size}},"digest":"sha256:{{(hash.Length == 0 ? new string('a', 64) : hash)}}","browser_download_url":"{{address}}"}]}""";

    private sealed class Site(string answer, byte[] package) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(answer) : new ByteArrayContent(package),
        });
    }

    private static byte[] Package(params (string Name, string Text)[] files)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        }

        return memory.ToArray();
    }

    private AppUpdater Make(byte[] package, string? hash = null, string current = "2.0.0.0") =>
        new(_folder, Version.Parse(current), new Site(Answer(hash: hash ?? Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant(), size: package.Length), package));

    [Fact]
    public void Read_TakesOnlyReleasesThatCanBeTrusted()
    {
        Assert.Equal(new Version(2, 1, 0), AppUpdater.Read(Answer())!.Version);
        Assert.Null(AppUpdater.Read(Answer(more: "\"prerelease\":true,")));
        Assert.Null(AppUpdater.Read(Answer(tag: "newest")));
        Assert.Null(AppUpdater.Read(Answer(address: "https://example.org/AstroCounter-portable-win-x64.zip")));
        Assert.Null(AppUpdater.Read(Answer(hash: "abc")));
    }

    [Theory]
    [InlineData("2.0.0.0", true)]
    [InlineData("2.1.0.0", false)]
    [InlineData("3.0.0.0", false)]
    public async Task Find_OffersOnlyNewerVersions(string current, bool isOffered)
    {
        using var updater = Make([1], current: current);
        Assert.Equal(isOffered, await updater.FindAsync() != null);
    }

    [Fact]
    public async Task FetchedVersion_IsReady_AndGoesOnceItRuns()
    {
        using var updater = Make(Package((AppUpdater.ProgramName, "new"), ("models/a.onnx", "m")));
        await updater.FetchAsync((await updater.FindAsync())!);
        Assert.Equal(new Version(2, 1, 0), updater.FindReady());

        using var next = Make([1], current: "2.1.0.0");
        Assert.Null(next.FindReady());
        next.RemoveOld(Directory.CreateDirectory(Path.Combine(_folder, "program")).FullName);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_folder, "update")));
    }

    [Fact]
    public async Task DamagedOrForeignPackage_IsNotUsed()
    {
        using var damaged = Make(Package((AppUpdater.ProgramName, "new")), hash: new string('b', 64));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await damaged.FetchAsync((await damaged.FindAsync())!));
        using var foreign = Make(Package(("something.txt", "else")));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await foreign.FetchAsync((await foreign.FindAsync())!));
        Assert.Null(damaged.FindReady());
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_folder, "update")));
    }

    private string Write(string folder, params (string Name, string Text)[] files)
    {
        string root = Path.Combine(_folder, folder);
        foreach (var (name, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, name))!);
            File.WriteAllText(Path.Combine(root, name), text);
        }

        return root;
    }

    [Fact]
    public void Install_ReplacesTheProgram_AndLeavesOtherFilesAlone()
    {
        string package = Write("package", ("a.dll", "new"), ("sub/b.dll", "new"), ("ready", ""));
        string program = Write("program", ("a.dll", "old"), ("my photo.png", "mine"));
        AppUpdater.Install(package, program);
        Assert.Equal("new", File.ReadAllText(Path.Combine(program, "a.dll")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(program, "sub", "b.dll")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(program, "my photo.png")));
        Assert.Equal(["a.dll", "my photo.png", "sub"], Directory.GetFileSystemEntries(program).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Install_PutsEverythingBack_WhenAFileCannotBeReplaced()
    {
        string package = Write("package", ("a.dll", "new"), ("b.dll", "new"), ("c.dll", "new"));
        string program = Write("program", ("a.dll", "old"), ("b.dll", "old"));
        using (File.Open(Path.Combine(program, "b.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => AppUpdater.Install(package, program));
        }

        Assert.Equal(["a.dll", "b.dll"], Directory.GetFileSystemEntries(program).Select(Path.GetFileName).Order());
        Assert.All(Directory.GetFiles(program), f => Assert.Equal("old", File.ReadAllText(f)));
    }

    [Fact]
    public void Notes_AreKept()
    {
        using var updater = Make([1]);
        Assert.True(updater.Notes.Automatic);
        updater.Notes = new(Automatic: false, Installed: new Version(2, 0, 0));
        Assert.Equal(new UpdateNotes(false, default, new Version(2, 0, 0)), updater.Notes);
    }
}
