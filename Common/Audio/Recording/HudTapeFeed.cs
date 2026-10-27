using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Threading;
using NAudio.Wave;
using NLog;

namespace Ciribob.DCS.SimpleRadio.Standalone.Common.Audio.Recording;

/// <summary>
/// Feeds the 455th HUD Recorder's tape: what the pilot hears from SRS and their own processed voice, in local shared
/// memory its DLL reads. Layout and protocol: hud-recorder native/src/audio_feed.h, change both together. One writer
/// thread per ring, copy only, never waits; with no reader the rings just wrap. Made once and never unmapped, so an
/// audio thread can never write into a freed view; if the map can't be made the feed is off and SRS is unaffected.
/// </summary>
public sealed unsafe class HudTapeFeed
{
    public const string Name = @"Local\HUD_GUNCAM_AUDIO_v1";
    public const uint Magic = 0x46414748, Version = 1, Rate = 48000, Frames = 4 * Rate, Blocks = 1024;
    public const int Heard = 0, Voice = 1;
    public static readonly int[] Channels = { 2, 1 };
    public const long Size = 2353248;
    private const int HeaderSize = 32, RingHeaderSize = 32, BlockSize = 24;

    public static long RingHeaderOff(int r) => HeaderSize + r * RingHeaderSize;
    public static long BlocksOff(int r) =>
        r == 0 ? RingHeaderOff(2) : BlocksOff(r - 1) + Blocks * BlockSize + Frames * Channels[r - 1] * 4L;
    public static long SamplesOff(int r) => BlocksOff(r) + Blocks * BlockSize;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public static HudTapeFeed Instance { get; } = new(Name);

    private readonly MemoryMappedFile _map;  // held for the process's life
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _p;

    internal HudTapeFeed(string name)
    {
        try
        {
            _map = MemoryMappedFile.CreateOrOpen(name, Size);
            _view = _map.CreateViewAccessor(0, Size);
            byte* p = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            p += _view.PointerOffset;
            var h = (uint*)p;
            // a reader may still hold an earlier feed open: keep its counters going, so they never go back
            if (h[0] != Magic || h[1] != Version)
                new Span<byte>(p, (int)Size).Clear();
            h[1] = Version;
            h[2] = Rate;
            *(long*)(p + 16) = Stopwatch.Frequency;
            *(uint*)(p + 24) = (uint)Environment.ProcessId;
            Volatile.Write(ref h[0], Magic);
            _p = p;
        }
        catch (Exception e)
        {
            Logger.Warn(e, "HUD tape feed unavailable; HUD Recorder clips will have no SRS audio");
        }
    }

    /// <summary>
    /// Appends interleaved 48 kHz samples (stereo for Heard, mono for Voice) stamped with the
    /// <see cref="Stopwatch.GetTimestamp"/> at which the first one is heard or was spoken. Only one thread per ring.
    /// </summary>
    public void Write(int ring, ReadOnlySpan<float> samples, long qpc)
    {
        if (_p == null)
            return;
        var ch = Channels[ring];
        var frames = Math.Min(samples.Length / ch, (int)Rate);
        if (frames <= 0)
            return;
        var rh = (long*)(_p + RingHeaderOff(ring));
        long published = rh[0], writeFrame = rh[1];  // only this thread writes them
        var data = (float*)(_p + SamplesOff(ring));
        var at = (int)(writeFrame % Frames);
        var first = Math.Min(frames, (int)Frames - at);
        samples.Slice(0, first * ch).CopyTo(new Span<float>(data + (long)at * ch, first * ch));
        samples.Slice(first * ch, (frames - first) * ch).CopyTo(new Span<float>(data, (frames - first) * ch));
        var b = (long*)(_p + BlocksOff(ring) + published % Blocks * BlockSize);
        b[0] = qpc;
        b[1] = writeFrame;
        *(int*)(b + 2) = frames;
        Volatile.Write(ref rh[1], writeFrame + frames);
        Volatile.Write(ref rh[0], published + 1);  // last: publishes the block
    }
}

/// <summary>
/// Passes SRS's final stereo speaker mix through unchanged and copies it to the HUD tape feed, stamped with when it
/// will be heard (now + the output's buffer latency).
/// </summary>
public sealed class HudTapeHeardTap : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly HudTapeFeed _feed = HudTapeFeed.Instance;  // made here, not on the audio thread
    private readonly long _latency;

    public HudTapeHeardTap(ISampleProvider source, int latencyMs)
    {
        _source = source;
        _latency = latencyMs * Stopwatch.Frequency / 1000;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        var stamp = Stopwatch.GetTimestamp() + _latency;
        var n = _source.Read(buffer, offset, count);
        if (WaveFormat.Channels == 2)
            _feed.Write(HudTapeFeed.Heard, buffer.AsSpan(offset, n), stamp);
        return n;
    }
}
