using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Client;
using DahuaSharp.Media;
using DahuaSharp.Packets;
using DahuaSharp.Protocol;
using DahuaSharp.Streaming;
using Xunit;

namespace DahuaSharp.Tests.Streaming
{
    public class DvripStreamingTests
    {
        [Fact]
        public void BuildSnapshotRequestFrame_MatchesOriginalCaptureRequestBytes()
        {
            var legacy = new CaptureRequest(1);
            byte[] legacyBytes;
            using (var ms = new MemoryStream())
            {
                legacy.Serialize(ms);
                legacyBytes = ms.ToArray();
            }

            var frame = DvripMediaProtocol.BuildSnapshotRequestFrame(channel: 1);
            Assert.Equal(legacyBytes, frame.ToBytes());
        }

        [Fact]
        public void BuildSubConnectionAndRealPlayFrames_EncodeExpectedHeaders()
        {
            var bind = DvripMediaProtocol.BuildSubConnectionFrame(
                loginId: 42,
                DvripSubConnectionType.RealPlay,
                channel: 3,
                DvripStreamType.SubStream1);

            Assert.Equal(DvripCommand.ConnectionRelationship, bind.Command);
            Assert.Equal(42, bind.GetHeaderInt32(8));
            Assert.Equal((byte)DvripSubConnectionType.RealPlay, bind.GetHeaderByte(12));
            Assert.Equal(4, bind.GetHeaderByte(13)); // 1-based channel
            Assert.Equal((byte)DvripStreamType.SubStream1, bind.GetHeaderByte(14));

            var start = DvripMediaProtocol.BuildRealPlayFrame(channel: 3, start: true, DvripStreamType.SubStream1);
            Assert.Equal(DvripCommand.RealPlay, start.Command);
            Assert.Equal(0x01, start.GetHeaderByte(3));
            Assert.Equal(0x01, start.GetHeaderByte(8 + 3));
            Assert.Equal(16, start.ExtraDataLength);
            Assert.Equal((byte)DvripStreamType.SubStream1, start.ExtraData[3]);

            var stop = DvripMediaProtocol.BuildRealPlayFrame(channel: 3, start: false, DvripStreamType.SubStream1);
            Assert.Equal(0x00, stop.GetHeaderByte(8 + 3));
        }

        [Fact]
        public void BuildRealPlayFrame_Channel16OrHigher_UsesHeader26AndAsciiChannelNamePayload()
        {
            var start = DvripMediaProtocol.BuildRealPlayFrame(channel: 18, start: true, DvripStreamType.SubStream1);
            Assert.Equal(DvripCommand.RealPlay, start.Command);
            Assert.Equal(0x01, start.GetHeaderByte(3));
            Assert.Equal(0x08, start.GetHeaderByte(26));
            Assert.Equal("ChannelName:18\r\nStream:1\r\nOperate:1\r\nProtocol:tcp\r\n\r\n", start.GetExtraDataString());

            var stop = DvripMediaProtocol.BuildRealPlayFrame(channel: 18, start: false, DvripStreamType.SubStream1);
            Assert.Equal(0x08, stop.GetHeaderByte(26));
            Assert.Equal("ChannelName:18\r\nStream:1\r\nOperate:0\r\nProtocol:tcp\r\n\r\n", stop.GetExtraDataString());
        }

        [Fact]
        public async Task GetSnapshotAsync_ReassemblesMultiChunkJpeg_OverLoopbackTcp()
        {
            byte[] jpegPart1 = { 0xff, 0xd8, 0xff, 0xe0, 0x00, 0x10 };
            byte[] jpegPart2 = { 0x4a, 0x46, 0x49, 0x46, 0xff, 0xd9 };
            byte[] fullJpeg = jpegPart1.Concat(jpegPart2).ToArray();

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    var req = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.RealPlay, req.Command);
                    Assert.Equal(0x0a, req.GetHeaderByte(28));
                    Assert.Equal(2, req.ExtraData[0]);

                    await new DvripFrame(DvripCommand.MediaData, jpegPart1).WriteToAsync(stream);
                    await new DvripFrame(DvripCommand.MediaData, jpegPart2).WriteToAsync(stream);
                    await new DvripFrame(DvripCommand.MediaData).WriteToAsync(stream); // empty terminator
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                byte[] jpg = await session.GetSnapshotAsync(channel: 2);

                Assert.Equal(fullJpeg, jpg);
                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task OpenLiveStreamAsync_BindsSubConnection_StreamsFragmentedDhavFrames_AndStops()
        {
            var ts = new DateTime(2026, 12, 24, 10, 42, 0, DateTimeKind.Unspecified);
            byte[] idrPayload = { 0x00, 0x00, 0x00, 0x01, 0x65, 0xaa, 0xbb, 0xcc };
            byte[] pPayload = { 0x00, 0x00, 0x00, 0x01, 0x41, 0x11, 0x22, 0x33 };
            byte[] audioPayload = { 0xd5, 0x55, 0xaa, 0x00 };

            byte[] extVideo = { 0x80, 0x02, 160, 90, 0x81, 0x02, 25, 0x00 };
            byte[] dhav1 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 0, 1, ts, 0, idrPayload, extVideo);
            byte[] dhav2 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoPFrame, 0, 2, ts, 40, pPayload);
            byte[] dhav3 = DhavFrame.BuildFrameBytes(DhavFrameType.Audio, 0, 3, ts, 50, audioPayload);
            byte[] fullDhavStream = dhav1.Concat(dhav2).Concat(dhav3).ToArray();

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    // Connection 1: Control session login
                    using var controlClient = await listener.AcceptTcpClientAsync();
                    using var controlStream = controlClient.GetStream();

                    var loginReq = await DvripFrame.ReadFromAsync(controlStream);
                    Assert.Equal(DvripCommand.Login, loginReq.Command);

                    var loginResp = new DvripFrame(DvripCommand.LoginResponse);
                    loginResp.SetHeaderByte(8, 0x00);
                    loginResp.SetHeaderByte(10, 8);
                    loginResp.SetHeaderInt32(16, 123);
                    await loginResp.WriteToAsync(controlStream);

                    // Connection 2: Media sub-connection (0xf1 + ACK -> receives 0xbc DHAV chunks)
                    using var mediaClient = await listener.AcceptTcpClientAsync();
                    using var mediaStream = mediaClient.GetStream();

                    var bindReq = await DvripFrame.ReadFromAsync(mediaStream);
                    Assert.Equal(DvripCommand.ConnectionRelationship, bindReq.Command);
                    Assert.Equal(123, bindReq.GetHeaderInt32(8));
                    Assert.Equal((byte)DvripSubConnectionType.RealPlay, bindReq.GetHeaderByte(12));
                    Assert.Equal(1, bindReq.GetHeaderByte(13)); // channel 0 + 1
                    Assert.Equal((byte)DvripStreamType.SubStream1, bindReq.GetHeaderByte(14));

                    // Reply with 0xf1 ACK on media socket
                    var bindAck = new DvripFrame(DvripCommand.ConnectionRelationship);
                    bindAck.SetHeaderInt32(8, 123);
                    await bindAck.WriteToAsync(mediaStream);

                    // 0x11 RealPlay START arrives on CONTROL socket!
                    var startReq = await DvripFrame.ReadFromAsync(controlStream);
                    Assert.Equal(DvripCommand.RealPlay, startReq.Command);
                    Assert.Equal(0x01, startReq.GetHeaderByte(3));
                    Assert.Equal(0x01, startReq.GetHeaderByte(8));
                    Assert.Equal((byte)DvripStreamType.SubStream1, startReq.ExtraData[0]);

                    // Split DHAV stream across arbitrary 19-byte 0xbc media packets on MEDIA socket
                    for (int offset = 0; offset < fullDhavStream.Length; offset += 19)
                    {
                        int len = Math.Min(19, fullDhavStream.Length - offset);
                        var chunk = new byte[len];
                        Buffer.BlockCopy(fullDhavStream, offset, chunk, 0, len);
                        await new DvripFrame(DvripCommand.MediaData, chunk).WriteToAsync(mediaStream);
                    }

                    // Signal end of stream
                    await new DvripFrame(DvripCommand.MediaData).WriteToAsync(mediaStream);

                    // Expect RealPlay STOP on CONTROL socket
                    var stopReq = await DvripFrame.ReadFromAsync(controlStream);
                    Assert.Equal(DvripCommand.RealPlay, stopReq.Command);
                    Assert.Equal(0x00, stopReq.GetHeaderByte(8));
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                await session.LoginAsync("admin", "admin", DvripLoginMode.LegacyPlain);

                await using var live = await session.OpenLiveStreamAsync(channel: 0, DvripStreamType.SubStream1);
                var received = new List<DhavFrame>();
                await foreach (var frame in live.ReadDhavFramesAsync())
                {
                    received.Add(frame);
                }

                await live.StopAsync();
                await serverTask;

                Assert.Equal(3, received.Count);
                Assert.True(received[0].IsKeyFrame);
                Assert.Equal(1280, received[0].Width);
                Assert.Equal(720, received[0].Height);
                Assert.Equal(idrPayload, received[0].Payload);
                Assert.Equal(DhavFrameType.VideoPFrame, received[1].FrameType);
                Assert.Equal(pPayload, received[1].Payload);
                Assert.True(received[2].IsAudio);
                Assert.Equal(audioPayload, received[2].Payload);
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
