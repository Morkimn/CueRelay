using System.IO;
using System.Net;
using System.Web;
using PocketPlayer;
using Xunit;

namespace CueRelay.Tests;

public sealed class PhoneRemoteAndNetworkTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "cuerelay-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch { }
    }

    [Fact]
    public async Task PhoneRemote_QueuesCommandsAndDeduplicatesVolume()
    {
        using var identity = new Identity(tempDir);
        var token = PairDevice(identity);
        var phone = new PhoneRemote(identity);
        var trackId = Guid.NewGuid().ToString("N");

        var report = new PhoneRemote.PhoneReport("Galaxy", "ready",
            [new PhoneRemote.PhoneTrack(trackId, "Spotify", "Song", "Artist", true, true, true, true, true, 180000, 10000, 1.0, null, 3, 1)],
            PushOnly: true, Volume: 50);

        var initial = phone.Exchange(token, report);
        Assert.NotNull(initial);
        Assert.Empty(initial!);
        Assert.Equal("ready", phone.Current.Status);
        Assert.Single(phone.Current.Sources);

        Assert.True(phone.Send(trackId, "pause"));
        Assert.True(phone.SendVolume(60));
        Assert.True(phone.SendVolume(75));
        Assert.False(phone.SendVolume(150));

        var commands = await phone.ReadCommands(token, CancellationToken.None);
        Assert.NotNull(commands);
        Assert.Equal(2, commands!.Length);
        Assert.Equal("pause", commands[0].Action);
        Assert.Equal("volume", commands[1].Action);
        Assert.Equal(75, commands[1].PositionMs);
    }

    [Fact]
    public async Task PhoneMediaTarget_OptimisticPlayStateResolvesAndClears()
    {
        using var identity = new Identity(tempDir);
        var token = PairDevice(identity);
        var phone = new PhoneRemote(identity);
        var trackId = Guid.NewGuid().ToString("N");

        phone.Exchange(token, new PhoneRemote.PhoneReport("Galaxy", "ready",
            [new PhoneRemote.PhoneTrack(trackId, "Spotify", "Song", "Artist", false, true, false, false, false, 0, 0, 0, null)],
            PushOnly: true, Volume: 40));

        var target = new PhoneMediaTarget(phone);
        var state = target.ReadState();
        Assert.NotNull(state.Selected);
        Assert.False(target.ResolvePlayingState(state.Selected));

        var sent = await target.SendCommandAsync(state.Selected!, "toggle", currentlyPlaying: false);
        Assert.True(sent);
        Assert.True(target.ResolvePlayingState(state.Selected));

        target.ClearPendingState();
        Assert.False(target.ResolvePlayingState(state.Selected));
    }

    [Theory]
    [InlineData("192.168.1.42", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.5.1", true)]
    [InlineData("169.254.1.2", true)]
    [InlineData("::ffff:192.168.0.10", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("172.32.0.1", false)]
    public void Network_IsLocalV4_ValidatesAddresses(string ip, bool expected)
    {
        Assert.Equal(expected, Network.IsLocalV4(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData("not a url")]
    public void SystemHub_OpenUrl_RejectsUnsafeSchemes(string url)
    {
        Assert.False(SystemHub.OpenUrl(url));
    }

    [Fact]
    public void ThemePalette_ExtractDominantHex_ExtractsVibrantColor()
    {
        using var bmp = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(bmp)) g.Clear(System.Drawing.Color.FromArgb(220, 60, 80));
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        var hex = ThemePalette.ExtractDominantHex(ms.ToArray());
        Assert.Equal("#DC3C50", hex);
    }

    [Fact]
    public void AudioOutputs_SetDefault_RejectsUnknownDeviceId()
    {
        Assert.False(AudioOutputs.SetDefault(""));
        Assert.False(AudioOutputs.SetDefault("non-existent-device-id-12345"));
    }

    [Fact]
    public void AudioStream_ConvertToPcm16Stereo_ConvertsFloatAndMonoCleanly()
    {
        var floatStereo = new float[] { 1.0f, -1.0f, 0.5f, float.NaN };
        var inBytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(floatStereo.AsSpan());
        var outBytes = new byte[8];
        int written = AudioStream.ConvertToPcm16Stereo(inBytes, outBytes, 2, new AudioStream.FormatInfo(48000, 2, 32, true));
        Assert.Equal(8, written);
        Assert.Equal(32767, BitConverter.ToInt16(outBytes, 0));
        Assert.Equal(-32767, BitConverter.ToInt16(outBytes, 2));
        Assert.InRange(BitConverter.ToInt16(outBytes, 4), (short)16383, (short)16384);
        Assert.Equal(0, BitConverter.ToInt16(outBytes, 6));

        var floatMono = new float[] { 0.25f };
        var monoOut = new byte[4];
        AudioStream.ConvertToPcm16Stereo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(floatMono.AsSpan()), monoOut, 1, new AudioStream.FormatInfo(48000, 1, 32, true));
        Assert.Equal(BitConverter.ToInt16(monoOut, 0), BitConverter.ToInt16(monoOut, 2));
    }

    [Fact]
    public void AudioLifetime_EndsOnReplacementAndRevocation()
    {
        using var identity = new Identity(tempDir);
        var first = PairDevice(identity);
        var stream = identity.AudioLifetime(first)!.Value;
        var second = PairDevice(identity);
        Assert.True(stream.IsCancellationRequested);
        Assert.Null(identity.AudioLifetime(first));
        var current = identity.AudioLifetime(second)!.Value;
        Assert.False(current.IsCancellationRequested);
        Assert.True(identity.Forget(second));
        Assert.True(current.IsCancellationRequested);
        Assert.Null(identity.AudioLifetime(second));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void AudioStream_IntegerPcmPreservesHighBits(int bits)
    {
        int width = bits / 8;
        var input = new byte[width * 4];
        input[width - 1] = 0x40;
        input[width * 2 - 1] = 0xc0;
        input[width * 3 - 1] = 0x80;
        input[width * 4 - 2] = 0xff;
        input[width * 4 - 1] = 0x7f;
        var output = new byte[8];
        Assert.Equal(8, AudioStream.ConvertToPcm16Stereo(input, output, 2, new(48000, 2, bits, false)));
        Assert.Equal(new byte[] { 0, 64, 0, 192, 0, 128, 255, 127 }, output);
    }

    [Fact]
    public void Clipboard_EscapedTextFitsAndroidBudgetAndOversizeIsRejected()
    {
        var text = new string('я', SystemHub.ClipboardLimit - 4) + "🎧\"\n";
        Assert.Equal(SystemHub.ClipboardLimit, text.Length);
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { text });
        Assert.InRange(bytes.Length, 96 * 1024 + 1, 32768 * 6 + 1024);
        Assert.False(SystemHub.SetClipboardText(text + "x"));
    }

    private static string PairDevice(Identity identity)
    {
        var uri = new Uri(identity.OpenPairing(["192.168.1.10"], 43198));
        var code = HttpUtility.ParseQueryString(uri.Query)["code"];
        var id = Guid.NewGuid().ToString("N");
        identity.RequestPair(code, id, "Galaxy");
        identity.DecidePair(id, approve: true);
        var token = identity.PairResult(id)!.Token!;
        Assert.True(identity.Authenticate(token));
        return token;
    }
}
