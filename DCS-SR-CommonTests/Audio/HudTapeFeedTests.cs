using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Ciribob.DCS.SimpleRadio.Standalone.Common.Audio.Recording;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace Ciribob.DCS.SimpleRadio.Standalone.Common.Tests.Audio;

[TestClass]
public class HudTapeFeedTests
{
    [TestMethod]
    public void Layout_MatchesTheHudRecorder()
    {
        // the same numbers as hud-recorder native/src/audio_feed.h
        Assert.AreEqual(@"Local\HUD_GUNCAM_AUDIO_v1", HudTapeFeed.Name);
        Assert.AreEqual(96L, HudTapeFeed.BlocksOff(0));
        Assert.AreEqual(HudTapeFeed.Size, HudTapeFeed.SamplesOff(1) + HudTapeFeed.Frames * 4);
    }

    [TestMethod]
    public void Write_PublishesBlocksAndWrapsTheRing()
    {
        var name = @"Local\HUD_GUNCAM_AUDIO_test_" + Guid.NewGuid().ToString("N");
        var feed = new HudTapeFeed(name);
        using var map = MemoryMappedFile.OpenExisting(name);
        using var v = map.CreateViewAccessor(0, HudTapeFeed.Size, MemoryMappedFileAccess.Read);
        Assert.AreEqual(HudTapeFeed.Magic, v.ReadUInt32(0));
        Assert.AreEqual(HudTapeFeed.Version, v.ReadUInt32(4));
        Assert.AreEqual(HudTapeFeed.Rate, v.ReadUInt32(8));
        Assert.AreEqual(Stopwatch.Frequency, v.ReadInt64(16));

        // stereo blocks of 1 s each until the ring (4 s) wraps inside the fifth
        var frames = (int)HudTapeFeed.Rate;
        var block = new float[frames * 2];
        for (var k = 0; k < 5; k++)
        {
            Array.Fill(block, k + 1f);
            block[^1] = -(k + 1f);
            feed.Write(HudTapeFeed.Heard, block, 1000 + k);
        }
        var ring = HudTapeFeed.RingHeaderOff(HudTapeFeed.Heard);
        Assert.AreEqual(5L, v.ReadInt64(ring));
        Assert.AreEqual(5L * frames, v.ReadInt64(ring + 8));
        var b4 = HudTapeFeed.BlocksOff(HudTapeFeed.Heard) + 4 * 24;
        Assert.AreEqual(1004L, v.ReadInt64(b4));
        Assert.AreEqual(4L * frames, v.ReadInt64(b4 + 8));
        Assert.AreEqual(frames, v.ReadInt32(b4 + 16));
        // block 4 starts at frame 4 s = ring frame 0 again: it overwrote block 0
        var samples = HudTapeFeed.SamplesOff(HudTapeFeed.Heard);
        Assert.AreEqual(5f, v.ReadSingle(samples));
        Assert.AreEqual(-5f, v.ReadSingle(samples + (frames * 2 - 1) * 4L));
        Assert.AreEqual(2f, v.ReadSingle(samples + frames * 2 * 4L));

        // voice is its own mono ring; an oversize block is cut to 1 s
        feed.Write(HudTapeFeed.Voice, new float[frames * 2], 2000);
        var voice = HudTapeFeed.RingHeaderOff(HudTapeFeed.Voice);
        Assert.AreEqual(1L, v.ReadInt64(voice));
        Assert.AreEqual((long)frames, v.ReadInt64(voice + 8));
    }

    [TestMethod]
    public void HeardTap_PassesAudioThroughUnchanged()
    {
        var source = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)) { ReadFully = true };
        source.AddSamples(BitConverter.GetBytes(0.5f), 0, 4);
        var tap = new HudTapeHeardTap(source.ToSampleProvider(), 40);
        var buffer = new float[4];
        Assert.AreEqual(4, tap.Read(buffer, 0, 4));
        CollectionAssert.AreEqual(new[] { 0.5f, 0f, 0f, 0f }, buffer);
    }
}
