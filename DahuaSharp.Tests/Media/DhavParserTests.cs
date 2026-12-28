using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DahuaSharp.Media;
using Xunit;

namespace DahuaSharp.Tests.Media
{
    public class DhavParserTests
    {
        [Fact]
        public void ParseVideoIFrame_ExtractsHeaderMetadataAndH264Payload()
        {
            var ts = new DateTime(2026, 12, 24, 10, 35, 45, DateTimeKind.Unspecified);
            byte[] h264SpsIdr = { 0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1f, 0x00, 0x00, 0x00, 0x01, 0x65, 0x88 };
            // Extended header: 0x80 (1280/8=160, 720/8=90) + 0x81 (gop=50, codec=0x08 H264, 25fps)
            byte[] ext = { 0x80, 0x00, 160, 90, 0x81, 50, 0x08, 25 };

            byte[] raw = DhavFrame.BuildFrameBytes(
                DhavFrameType.VideoIFrame,
                channel: 2,
                sequence: 100,
                timestamp: ts,
                timestampMs: 512,
                payload: h264SpsIdr,
                extendedHeader: ext);

            var parser = new DhavStreamParser(retainRawFrame: true);
            var frames = parser.Push(raw);

            Assert.Single(frames);
            var frame = frames[0];
            Assert.Equal(DhavFrameType.VideoIFrame, frame.FrameType);
            Assert.True(frame.IsVideo);
            Assert.True(frame.IsKeyFrame);
            Assert.True(frame.ChecksumValid);
            Assert.Equal((byte)2, frame.Channel);
            Assert.Equal(100u, frame.Sequence);
            Assert.Equal(ts, frame.Timestamp);
            Assert.Equal((ushort)512, frame.TimestampMs);
            Assert.Equal(1280, frame.Width);
            Assert.Equal(720, frame.Height);
            Assert.Equal(25, frame.FrameRate);
            Assert.Equal(DhavVideoCodec.H264, frame.VideoCodec);
            Assert.Equal(h264SpsIdr, frame.Payload);
            Assert.Equal(raw, frame.RawFrame);
        }

        [Fact]
        public void ParseHighResH265AndAudioFrames_Extracts4KAndAudioMetadata()
        {
            var ts = new DateTime(2026, 12, 24, 10, 36, 0, DateTimeKind.Unspecified);

            // 4K H.265 P-frame using 0x81 (gop=60, codec 0x0c = H.265, 30fps) + 0x82 (3840x2160 at +4/+6)
            byte[] ext4k =
            {
                0x81, 60, 0x0c, 30,
                0x82, 0x00, 0x00, 0x00, 0x00, 0x0f, 0x70, 0x08 // 3840 = 0x0F00, 2160 = 0x0870
            };
            byte[] hevcPayload = { 0x00, 0x00, 0x00, 0x01, 0x02, 0x01, 0xaa, 0xbb };
            byte[] videoRaw = DhavFrame.BuildFrameBytes(DhavFrameType.VideoPFrame, 0, 1, ts, 33, hevcPayload, ext4k);

            // Audio frame using 0x83 (1 channel, 0x0e = G.711A, index 1 = 8000 Hz)
            byte[] extAudio = { 0x83, 0x01, 0x0e, 0x01 };
            byte[] audioPayload = { 0xd5, 0xd5, 0x55, 0xaa, 0x11, 0x22 };
            byte[] audioRaw = DhavFrame.BuildFrameBytes(DhavFrameType.Audio, 0, 2, ts, 40, audioPayload, extAudio);

            var parser = new DhavStreamParser();
            var combined = videoRaw.Concat(audioRaw).ToArray();

            // Feed 1 byte at a time to stress-test incremental buffering
            var frames = new List<DhavFrame>();
            for (int i = 0; i < combined.Length; i++)
            {
                parser.Feed(combined.AsSpan(i, 1), frames.Add);
            }

            Assert.Equal(2, frames.Count);
            Assert.Equal(0, parser.BufferedBytes);

            Assert.Equal(DhavVideoCodec.H265, frames[0].VideoCodec);
            Assert.Equal(3840, frames[0].Width);
            Assert.Equal(2160, frames[0].Height);
            Assert.Equal(30, frames[0].FrameRate);
            Assert.Equal(hevcPayload, frames[0].Payload);

            Assert.True(frames[1].IsAudio);
            Assert.Equal(DhavAudioCodec.G711A, frames[1].AudioCodec);
            Assert.Equal(1, frames[1].AudioChannels);
            Assert.Equal(8000, frames[1].AudioSampleRate);
            Assert.Equal(audioPayload, frames[1].Payload);
        }

        [Fact]
        public void Parser_ResynchronizesPastGarbageAndFalseDhavSignatures()
        {
            var ts = new DateTime(2026, 12, 24, 10, 40, 0, DateTimeKind.Unspecified);
            byte[] validPayload = { 0x00, 0x00, 0x00, 0x01, 0x65, 0x01, 0x02, 0x03 };
            byte[] validFrame = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 5, ts, 0, validPayload);

            // Corrupt candidate: starts with "DHAV", claims length 40, but trailer is wrong ("XXXX")
            byte[] falseCandidate = new byte[40];
            falseCandidate[0] = (byte)'D';
            falseCandidate[1] = (byte)'H';
            falseCandidate[2] = (byte)'A';
            falseCandidate[3] = (byte)'V';
            falseCandidate[12] = 40;
            falseCandidate[32] = (byte)'X';

            byte[] leadingJunk = { 0x99, 0x88, 0x77, 0x66, 0x55 };
            byte[] streamBytes = leadingJunk.Concat(falseCandidate).Concat(validFrame).ToArray();

            var parser = new DhavStreamParser();
            var frames = new List<DhavFrame>();

            // Feed in 7-byte chunks
            for (int i = 0; i < streamBytes.Length; i += 7)
            {
                int len = Math.Min(7, streamBytes.Length - i);
                parser.Feed(streamBytes.AsSpan(i, len), frames.Add);
            }

            Assert.Single(frames);
            Assert.Equal(5u, frames[0].Sequence);
            Assert.Equal(validPayload, frames[0].Payload);
            Assert.True(parser.ResyncEvents >= 2);
            Assert.Equal(leadingJunk.Length + falseCandidate.Length, parser.DiscardedBytes);
        }

        [Fact]
        public async Task Demuxer_WaitForKeyFrame_SkipsLeadingPFramesAndSeparatesVideoAudioAndDav()
        {
            var ts = new DateTime(2026, 12, 24, 10, 45, 0, DateTimeKind.Unspecified);
            byte[] p0 = { 0x00, 0x00, 0x00, 0x01, 0x41, 0x00 };
            byte[] i1 = { 0x00, 0x00, 0x00, 0x01, 0x65, 0x11, 0x22 };
            byte[] p2 = { 0x00, 0x00, 0x00, 0x01, 0x41, 0x33, 0x44 };
            byte[] a1 = { 0xd5, 0xaa, 0x55 };

            byte[] f0 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoPFrame, 0, 1, ts, 0, p0);
            byte[] f1 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 2, ts, 40, i1);
            byte[] f2 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoPFrame, 0, 3, ts, 80, p2);
            byte[] f3 = DhavFrame.BuildFrameBytes(DhavFrameType.Audio, 0, 4, ts, 90, a1);

            byte[] all = f0.Concat(f1).Concat(f2).Concat(f3).ToArray();

            using var input = new MemoryStream(all);
            using var videoOut = new MemoryStream();
            using var audioOut = new MemoryStream();
            using var davOut = new MemoryStream();

            var demuxer = new DhavDemuxer(videoOut, audioOut, davOut, waitForKeyFrame: true);
            var stats = await demuxer.DemuxAsync(input);

            Assert.Equal(1, stats.SkippedVideoFramesBeforeKeyFrame);
            Assert.Equal(1, stats.KeyFrames);
            Assert.Equal(2, stats.VideoFrames);
            Assert.Equal(1, stats.AudioFrames);
            Assert.Equal(i1.Concat(p2).ToArray(), videoOut.ToArray());
            Assert.Equal(a1, audioOut.ToArray());
            Assert.Equal(all, davOut.ToArray());
        }

        [Fact]
        public void ParseVideoIFrame_RealDevice0x80_0x81_0x88_0x94ExtendedHeader_ExtractsH264AndFps()
        {
            var ts = new DateTime(2026, 12, 24, 11, 37, 0, DateTimeKind.Unspecified);
            // Extended header layout from real V4 DVR sub-stream (704x480, H.264, 7fps)
            byte[] ext =
            {
                0x80, 0x00, 0x58, 0x3c,
                0x81, 0x0e, 0x08, 0x07,
                0x88, 0x8f, 0xb5, 0x76, 0x05, 0x00, 0x00, 0x00,
                0x94, 0x02, 0x00, 0x00
            };
            byte[] payload = { 0x00, 0x00, 0x00, 0x01, 0x67, 0x64, 0x00, 0x1e };
            byte[] raw = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 1, ts, 0, payload, ext);

            var parser = new DhavStreamParser();
            var frames = parser.Push(raw);

            Assert.Single(frames);
            Assert.Equal(DhavVideoCodec.H264, frames[0].VideoCodec);
            Assert.Equal(704, frames[0].Width);
            Assert.Equal(480, frames[0].Height);
            Assert.Equal(7, frames[0].FrameRate);
        }

        [Fact]
        public void ParseVideoIFrame_RealNvr0x82HighResH265Header_Extracts2560x1440AndHevc()
        {
            var ts = new DateTime(2026, 12, 28, 8, 19, 0, DateTimeKind.Unspecified);
            // Extended header layout from real 4MP H.265 NVR stream (2560x1440, H.265, 30fps)
            byte[] ext =
            {
                0x82, 0x00, 0x00, 0x00, 0x00, 0x0a, 0xa0, 0x05,
                0x81, 0x3c, 0x0c, 0x1e,
                0x88, 0xb7, 0x20, 0x38, 0xe5, 0x00, 0x00, 0x00
            };
            byte[] payload = { 0x00, 0x00, 0x00, 0x01, 0x40, 0x01, 0x0c, 0x01 };
            byte[] raw = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 1, ts, 0, payload, ext);

            var parser = new DhavStreamParser();
            var frames = parser.Push(raw);

            Assert.Single(frames);
            Assert.Equal(DhavVideoCodec.H265, frames[0].VideoCodec);
            Assert.Equal(2560, frames[0].Width);
            Assert.Equal(1440, frames[0].Height);
            Assert.Equal(30, frames[0].FrameRate);
        }
    }
}
