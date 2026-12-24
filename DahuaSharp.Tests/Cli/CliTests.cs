using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Cli;
using DahuaSharp.Media;
using DahuaSharp.Ptz;
using DahuaSharp.Streaming;
using Xunit;

namespace DahuaSharp.Tests.Cli
{
    public class CliTests
    {
        [Fact]
        public void CliOptions_ParsesStreamAndPtzArguments()
        {
            var streamOpts = CliOptions.Parse(new[]
            {
                "stream", "--host", "192.168.1.100", "--port", "37777",
                "--user", "admin", "--pass", "secret123", "--login-mode", "OldDigest",
                "--channel", "2", "--substream", "1", "--seconds", "15",
                "--out", "video.h264", "--dav", "raw.dav", "--audio", "audio.raw",
                "--no-wait-keyframe"
            });

            Assert.False(streamOpts.ShowHelp);
            Assert.Equal("stream", streamOpts.Command);
            Assert.Equal("192.168.1.100", streamOpts.Host);
            Assert.Equal(37777, streamOpts.Port);
            Assert.Equal(DvripLoginMode.OldDigest, streamOpts.LoginMode);
            Assert.Equal((byte)2, streamOpts.Channel);
            Assert.Equal(DvripStreamType.SubStream1, streamOpts.StreamType);
            Assert.Equal(15, streamOpts.DurationSeconds);
            Assert.Equal("video.h264", streamOpts.OutputPath);
            Assert.Equal("raw.dav", streamOpts.DavOutputPath);
            Assert.Equal("audio.raw", streamOpts.AudioOutputPath);
            Assert.False(streamOpts.WaitForKeyFrame);

            var ptzOpts = CliOptions.Parse(new[]
            {
                "ptz", "--host", "10.0.0.5", "--cmd", "GotoPreset", "--preset", "7", "--speed", "6"
            });
            Assert.Equal(DvripPtzCommand.GotoPreset, ptzOpts.PtzCommand);
            Assert.Equal((byte)7, ptzOpts.PresetIndex);
            Assert.Equal((byte)6, ptzOpts.PtzSpeed);
        }

        [Fact]
        public void CliOptions_EmptyOrHelp_SetsShowHelp()
        {
            Assert.True(CliOptions.Parse(Array.Empty<string>()).ShowHelp);
            Assert.True(CliOptions.Parse(new[] { "--help" }).ShowHelp);
            Assert.True(CliOptions.Parse(new[] { "info", "--help" }).ShowHelp);
        }

        [Fact]
        public async Task Program_DemuxCommand_ExtractsVideoAndAudioFromDavFile()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"dahuasharp-cli-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);

            try
            {
                string davIn = Path.Combine(tempDir, "sample.dav");
                string videoOut = Path.Combine(tempDir, "video.h264");
                string audioOut = Path.Combine(tempDir, "audio.raw");

                var ts = new DateTime(2026, 12, 24, 11, 0, 0);
                byte[] idr = { 0x00, 0x00, 0x00, 0x01, 0x65, 0xde, 0xad, 0xbe, 0xef };
                byte[] audio = { 0xd5, 0x55, 0xaa, 0x11 };

                byte[] davBytes = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 1, ts, 0, idr)
                    .Concat(DhavFrame.BuildFrameBytes(DhavFrameType.Audio, 0, 2, ts, 20, audio))
                    .ToArray();

                await File.WriteAllBytesAsync(davIn, davBytes);

                var opts = CliOptions.Parse(new[] { "demux", "--in", davIn, "--out", videoOut, "--audio", audioOut });
                int exitCode = await Program.ExecuteAsync(opts, CancellationToken.None);

                Assert.Equal(0, exitCode);
                Assert.Equal(idr, await File.ReadAllBytesAsync(videoOut));
                Assert.Equal(audio, await File.ReadAllBytesAsync(audioOut));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
