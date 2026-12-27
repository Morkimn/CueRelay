using System.IO;
using System.Web;
using PocketPlayer;
using Xunit;

namespace CueRelay.Tests;

public sealed class IdentityTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "cuerelay-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch { }
    }

    [Fact]
    public void PairingFlow_ApprovesAndActivatesToken()
    {
        using var identity = new Identity(tempDir, clock);
        Assert.False(identity.Paired);

        var uri = new Uri(identity.OpenPairing(["192.168.1.10"], 43198));
        var query = HttpUtility.ParseQueryString(uri.Query);
        var code = query["code"];
        Assert.NotNull(code);
        Assert.Equal(identity.Fingerprint, query["key"]);

        var attemptId = Guid.NewGuid().ToString("N");
        var pending = identity.RequestPair(code, attemptId, "Pixel 9");
        Assert.NotNull(pending);
        Assert.Equal("pending", pending!.Status);
        Assert.Equal(6, pending.Check.Length);

        identity.DecidePair(attemptId, approve: true);
        var approved = identity.PairResult(attemptId);
        Assert.NotNull(approved);
        Assert.Equal("approved", approved!.Status);
        Assert.NotNull(approved.Token);

        Assert.True(identity.Authenticate(approved.Token));
        Assert.True(identity.Paired);
        Assert.Equal("Pixel 9", identity.PhoneName);
        Assert.False(identity.Pairing);

        Assert.True(identity.Forget(approved.Token));
        Assert.False(identity.Paired);
        Assert.False(identity.Authenticate(approved.Token));
    }

    [Fact]
    public void PairingFlow_ExpiresAfterWindow()
    {
        using var identity = new Identity(tempDir, clock);
        var uri = new Uri(identity.OpenPairing(["192.168.1.10"], 43198));
        var code = HttpUtility.ParseQueryString(uri.Query)["code"];

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.False(identity.Pairing);
        Assert.Null(identity.RequestPair(code, Guid.NewGuid().ToString("N"), "Phone"));
    }

    [Fact]
    public void CorruptPreferencesFile_RecoversWithDefaults()
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, "preferences.json"), "{ invalid json !!!");

        using var identity = new Identity(tempDir, clock);
        Assert.False(identity.Paired);
        Assert.Equal("system", identity.Theme);
        Assert.Equal("green", identity.Accent);
    }

    [Fact]
    public void AppearanceSettings_ValidateAndRespectSyncFlag()
    {
        using var identity = new Identity(tempDir, clock);
        Assert.True(identity.SetTheme("dark"));
        Assert.False(identity.SetTheme("neon"));
        Assert.True(identity.SetAccent("#1a2b3c"));
        Assert.Equal("#1A2B3C", identity.Accent);
        Assert.False(identity.SetAccent("#ZZZZZZ"));

        var token = PairDevice(identity);
        identity.SetSyncAppearance(false);
        Assert.False(identity.SetTheme("light", token));
        identity.SetSyncAppearance(true);
        Assert.True(identity.SetTheme("light", token));
        Assert.Equal("light", identity.Theme);
    }

    private string PairDevice(Identity identity)
    {
        var uri = new Uri(identity.OpenPairing(["192.168.1.10"], 43198));
        var code = HttpUtility.ParseQueryString(uri.Query)["code"];
        var id = Guid.NewGuid().ToString("N");
        identity.RequestPair(code, id, "TestPhone");
        identity.DecidePair(id, approve: true);
        var token = identity.PairResult(id)!.Token!;
        Assert.True(identity.Authenticate(token));
        return token;
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan delta) => now += delta;
    }
}
