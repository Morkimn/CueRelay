using System.Runtime.InteropServices;

namespace PocketPlayer;

/// <summary>
/// Snapshot of a media target's current playback state for the UI.
/// </summary>
internal sealed record TargetState(long Revision, Source[] Sources, Source? Selected, int? Volume, string Status);

/// <summary>
/// Strategy interface abstracting controllable media targets (local PC vs paired phone).
/// </summary>
internal interface IMediaTarget
{
    bool IsRemote { get; }
    string IconName { get; }
    string SwitchActionLabel { get; }
    string StatusLabel { get; }
    string? SelectedSourceId { get; set; }

    TargetState ReadState();
    byte[]? ReadArtwork(string artKey);
    Task<bool> SendCommandAsync(Source source, string action, bool currentlyPlaying);
    Task<bool> SeekAsync(Source source, long positionMs);
    Task<bool> SetVolumeAsync(int level);
    bool ResolvePlayingState(Source? source);
    long ResolveTimelinePosition(Source source, TrackTimeline track);
    bool ExpirePendingState();
    void ClearPendingState();
}

internal sealed class PcMediaTarget(Media media) : IMediaTarget
{
    public bool IsRemote => false;
    public string IconName => "ic_monitor";
    public string SwitchActionLabel => UiText.Text("Переключиться на телефон");
    public string StatusLabel => UiText.Text("ПК");
    public string? SelectedSourceId { get; set; }

    public TargetState ReadState()
    {
        var state = media.Current;
        var selected = state.Sources.FirstOrDefault(s => s.Id == SelectedSourceId)
            ?? state.Sources.FirstOrDefault(s => s.Id == state.Current)
            ?? state.Sources.FirstOrDefault();
        return new(state.Revision, state.Sources, selected, state.Volume, "ready");
    }

    public byte[]? ReadArtwork(string artKey) => media.Artwork(artKey);

    public async Task<bool> SendCommandAsync(Source source, string action, bool currentlyPlaying)
    {
        try { return await media.SendLocal(source.Id, action); }
        catch (COMException) { return false; }
    }

    public async Task<bool> SeekAsync(Source source, long positionMs)
    {
        try { return await media.SendLocal(source.Id, "seek", positionMs); }
        catch (COMException) { return false; }
    }

    public async Task<bool> SetVolumeAsync(int level)
    {
        try { return await media.SetVolume(level, static () => true, CancellationToken.None); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or COMException) { return false; }
    }

    public bool ResolvePlayingState(Source? source) => source?.Playing == true;
    public long ResolveTimelinePosition(Source source, TrackTimeline track) => track.PositionNow;
    public bool ExpirePendingState() => false;
    public void ClearPendingState() { }
}

internal sealed class PhoneMediaTarget(PhoneRemote phone) : IMediaTarget
{
    private (string Id, bool Playing, long Expires)? pendingPlay;
    private (string Id, string Title, long Position, long Expires)? pendingSeek;
    private PhoneRemote.PhoneView? lastView;

    public bool IsRemote => true;
    public string IconName => "ic_phone";
    public string SwitchActionLabel => UiText.Text("Переключиться на ПК");
    public string StatusLabel => UiText.Text("Телефон");
    public string? SelectedSourceId { get; set; }

    public TargetState ReadState()
    {
        var remote = phone.Current;
        lastView = remote;
        var selected = remote.Sources.FirstOrDefault(s => s.Id == SelectedSourceId)
            ?? remote.Sources.FirstOrDefault();
        return new(remote.Revision, remote.Sources, selected, remote.Volume, remote.Status);
    }

    public byte[]? ReadArtwork(string artKey) => (lastView ?? phone.Current).Covers.GetValueOrDefault(artKey);

    public Task<bool> SendCommandAsync(Source source, string action, bool currentlyPlaying)
    {
        bool desired = !currentlyPlaying;
        string verb = action == "toggle" ? (desired ? "play" : "pause") : action;
        bool sent = phone.Send(source.Id, verb);
        if (sent && action == "toggle")
            pendingPlay = (source.Id, desired, Environment.TickCount64 + 1100);
        return Task.FromResult(sent);
    }

    public Task<bool> SeekAsync(Source source, long positionMs)
    {
        bool sent = phone.Send(source.Id, "seek", positionMs);
        if (sent) pendingSeek = (source.Id, source.Title, positionMs, Environment.TickCount64 + 1100);
        return Task.FromResult(sent);
    }

    public Task<bool> SetVolumeAsync(int level) => Task.FromResult(phone.SendVolume(level));

    public bool ResolvePlayingState(Source? source)
    {
        bool nextPlaying = source?.Playing == true;
        if (pendingPlay is { } pending)
        {
            if (source?.Id != pending.Id || nextPlaying == pending.Playing) pendingPlay = null;
            else nextPlaying = pending.Playing;
        }
        return nextPlaying;
    }

    public long ResolveTimelinePosition(Source source, TrackTimeline track)
    {
        long position = track.PositionNow;
        if (pendingSeek is { } pending)
        {
            if (source.Id != pending.Id || source.Title != pending.Title ||
                Environment.TickCount64 >= pending.Expires || Math.Abs(position - pending.Position) < 800)
                pendingSeek = null;
            else
                position = Math.Clamp(pending.Position, 0, track.DurationMs);
        }
        return position;
    }

    public bool ExpirePendingState()
    {
        if (pendingPlay is { } pending && Environment.TickCount64 >= pending.Expires)
        {
            pendingPlay = null;
            return true;
        }
        return false;
    }

    public void ClearPendingState()
    {
        pendingPlay = null;
        pendingSeek = null;
    }
}
