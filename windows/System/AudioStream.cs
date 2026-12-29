using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;

namespace PocketPlayer;

/// <summary>
/// Captures Windows default audio output via WASAPI Loopback and streams 16-bit stereo PCM
/// to an authenticated LAN client over HTTPS.
/// </summary>
internal static class AudioStream
{
    private const uint AudclntStreamFlagsLoopback = 0x00020000;
    private const uint AudclntBufferFlagsSilent = 0x00000002;
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatIeeeFloat = 3;
    private const ushort WaveFormatExtensible = 0xFFFE;

    private static readonly Guid ClsidDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioClient = typeof(IAudioClient).GUID;
    private static readonly Guid IidAudioCaptureClient = typeof(IAudioCaptureClient).GUID;
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");

    private static int activeStreams;
    public static int ActiveListeners => Volatile.Read(ref activeStreams);

    public sealed record FormatInfo(int SampleRate, int Channels, int BitsPerSample, bool IsFloat);

    public static async Task StreamToAsync(HttpContext context, CancellationToken stop)
    {
        if (Interlocked.Increment(ref activeStreams) > 2)
        {
            Interlocked.Decrement(ref activeStreams);
            context.Response.StatusCode = 429;
            return;
        }

        try
        {
            var initial = ProbeDefaultFormat();
            if (initial is null || initial.SampleRate is < 8000 or > 192000)
            {
                context.Response.StatusCode = 503;
                return;
            }

            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/octet-stream";
            context.Response.Headers["X-Audio-Sample-Rate"] = initial.SampleRate.ToString();
            context.Response.Headers["X-Audio-Channels"] = "2";
            context.Response.Headers["X-Audio-Bits"] = "16";
            context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            await context.Response.StartAsync(stop);

            var channel = System.Threading.Channels.Channel.CreateBounded<byte[]>(
                new System.Threading.Channels.BoundedChannelOptions(8)
                {
                    SingleWriter = true,
                    SingleReader = true,
                    FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest
                });

            using var captureStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var captureTask = Task.Run(() => CaptureLoop(initial.SampleRate, channel.Writer, captureStop.Token), CancellationToken.None);

            try
            {
                await foreach (var chunk in channel.Reader.ReadAllAsync(stop))
                {
                    await context.Response.Body.WriteAsync(chunk, stop);
                    await context.Response.Body.FlushAsync(stop);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally
            {
                captureStop.Cancel();
                try { await captureTask; } catch { }
            }
        }
        finally
        {
            Interlocked.Decrement(ref activeStreams);
        }
    }

    internal static FormatInfo? ProbeDefaultFormat()
    {
        IDeviceEnumerator? enumerator = null;
        IDevice? device = null;
        object? clientObj = null;
        IntPtr formatPtr = IntPtr.Zero;
        try
        {
            enumerator = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidDeviceEnumerator, true)!)!;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) < 0 || device is null) return null;
            var iid = IidAudioClient;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out clientObj) < 0 || clientObj is not IAudioClient client) return null;
            if (client.GetMixFormat(out formatPtr) < 0 || formatPtr == IntPtr.Zero) return null;
            return ParseWaveFormat(formatPtr);
        }
        catch { return null; }
        finally
        {
            if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
            if (clientObj is not null) Marshal.ReleaseComObject(clientObj);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static void CaptureLoop(int targetSampleRate, System.Threading.Channels.ChannelWriter<byte[]> writer, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var status = RunSingleDeviceSession(targetSampleRate, writer, stop);
                if (status != AudclntEDeviceInvalidated || stop.IsCancellationRequested) break;
                Thread.Sleep(120);
            }
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private static int RunSingleDeviceSession(int expectedSampleRate, System.Threading.Channels.ChannelWriter<byte[]> writer, CancellationToken stop)
    {
        IDeviceEnumerator? enumerator = null;
        IDevice? device = null;
        object? clientObj = null;
        object? captureObj = null;
        IntPtr formatPtr = IntPtr.Zero;
        bool started = false;
        try
        {
            enumerator = (IDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidDeviceEnumerator, true)!)!;
            int hr = enumerator.GetDefaultAudioEndpoint(0, 1, out device);
            if (hr < 0 || device is null) return hr;

            var iidClient = IidAudioClient;
            hr = device.Activate(ref iidClient, 23, IntPtr.Zero, out clientObj);
            if (hr < 0 || clientObj is not IAudioClient client) return hr;

            hr = client.GetMixFormat(out formatPtr);
            if (hr < 0 || formatPtr == IntPtr.Zero) return hr;
            var fmt = ParseWaveFormat(formatPtr);
            if (fmt is null || fmt.SampleRate != expectedSampleRate) return -1;

            // 30ms buffer duration in 100-ns units
            hr = client.Initialize(0, AudclntStreamFlagsLoopback, 300_000, 0, formatPtr, IntPtr.Zero);
            if (hr < 0) return hr;

            var iidCapture = IidAudioCaptureClient;
            hr = client.GetService(ref iidCapture, out captureObj);
            if (hr < 0 || captureObj is not IAudioCaptureClient capture) return hr;

            hr = client.Start();
            if (hr < 0) return hr;
            started = true;

            int bytesPerFrame = fmt.Channels * (fmt.BitsPerSample / 8);
            int silenceChunkBytes = Math.Max(4, (expectedSampleRate / 50) * 4); // 20ms stereo 16-bit
            byte[] rawScratch = Array.Empty<byte>();
            long lastPacketTick = Environment.TickCount64;

            while (!stop.IsCancellationRequested)
            {
                hr = capture.GetNextPacketSize(out uint packetFrames);
                if (hr < 0) return hr;

                if (packetFrames == 0)
                {
                    if (Environment.TickCount64 - lastPacketTick >= 60)
                    {
                        writer.TryWrite(new byte[silenceChunkBytes]);
                        lastPacketTick = Environment.TickCount64;
                    }
                    Thread.Sleep(8);
                    continue;
                }

                while (packetFrames > 0 && !stop.IsCancellationRequested)
                {
                    hr = capture.GetBuffer(out IntPtr dataPtr, out uint framesRead, out uint flags, out _, out _);
                    if (hr < 0) return hr;
                    try
                    {
                        if (framesRead > 0)
                        {
                            int outBytes = checked((int)framesRead * 4);
                            var pcm = new byte[outBytes];
                            bool silent = (flags & AudclntBufferFlagsSilent) != 0 || dataPtr == IntPtr.Zero;
                            if (!silent)
                            {
                                int inBytes = checked((int)framesRead * bytesPerFrame);
                                if (rawScratch.Length < inBytes) rawScratch = new byte[inBytes];
                                Marshal.Copy(dataPtr, rawScratch, 0, inBytes);
                                ConvertToPcm16Stereo(rawScratch.AsSpan(0, inBytes), pcm, (int)framesRead, fmt);
                            }
                            writer.TryWrite(pcm);
                            lastPacketTick = Environment.TickCount64;
                        }
                    }
                    finally
                    {
                        capture.ReleaseBuffer(framesRead);
                    }

                    hr = capture.GetNextPacketSize(out packetFrames);
                    if (hr < 0) return hr;
                }
            }
            return 0;
        }
        catch (COMException ex)
        {
            return ex.ErrorCode;
        }
        finally
        {
            if (started && clientObj is IAudioClient c)
            {
                try { c.Stop(); } catch { }
            }
            if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
            if (captureObj is not null) Marshal.ReleaseComObject(captureObj);
            if (clientObj is not null) Marshal.ReleaseComObject(clientObj);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    internal static FormatInfo? ParseWaveFormat(IntPtr ptr)
    {
        ushort tag = (ushort)Marshal.ReadInt16(ptr, 0);
        int channels = (ushort)Marshal.ReadInt16(ptr, 2);
        int sampleRate = Marshal.ReadInt32(ptr, 4);
        int bits = (ushort)Marshal.ReadInt16(ptr, 14);
        int cbSize = (ushort)Marshal.ReadInt16(ptr, 16);

        bool isFloat = tag == WaveFormatIeeeFloat;
        bool isPcm = tag == WaveFormatPcm;
        if (tag == WaveFormatExtensible && cbSize >= 22)
        {
            byte[] guidBytes = new byte[16];
            Marshal.Copy(IntPtr.Add(ptr, 24), guidBytes, 0, 16);
            var sub = new Guid(guidBytes);
            isFloat = sub == SubtypeIeeeFloat;
            isPcm = sub == SubtypePcm;
        }
        if (!(isFloat && bits == 32 || isPcm && bits is 16 or 24 or 32) ||
            channels <= 0 || sampleRate <= 0) return null;
        return new FormatInfo(sampleRate, channels, bits, isFloat);
    }

    internal static int ConvertToPcm16Stereo(ReadOnlySpan<byte> input, Span<byte> output, int frames, FormatInfo format)
    {
        int channels = format.Channels;
        int outPos = 0;

        if (format.IsFloat && format.BitsPerSample == 32)
        {
            var floats = MemoryMarshal.Cast<byte, float>(input);
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * channels;
                float left = floats[baseIdx];
                float right = channels > 1 ? floats[baseIdx + 1] : left;
                short l16 = FloatToPcm16(left);
                short r16 = FloatToPcm16(right);
                output[outPos++] = (byte)(l16 & 0xFF);
                output[outPos++] = (byte)((l16 >> 8) & 0xFF);
                output[outPos++] = (byte)(r16 & 0xFF);
                output[outPos++] = (byte)((r16 >> 8) & 0xFF);
            }
            return outPos;
        }

        if (!format.IsFloat && format.BitsPerSample is 16 or 24 or 32)
        {
            // WASAPI integer samples are little endian, with valid bits left aligned.
            int width = format.BitsPerSample / 8;
            for (int f = 0; f < frames; f++)
            {
                int left = f * channels * width + width - 2;
                int right = channels > 1 ? left + width : left;
                output[outPos++] = input[left];
                output[outPos++] = input[left + 1];
                output[outPos++] = input[right];
                output[outPos++] = input[right + 1];
            }
            return outPos;
        }

        throw new NotSupportedException("Unsupported capture format");
    }

    private static short FloatToPcm16(float value)
    {
        if (float.IsNaN(value)) return 0;
        float clamped = Math.Clamp(value, -1f, 1f);
        return (short)Math.Round(clamped * 32767f);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IntPtr collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr activation, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }
}
