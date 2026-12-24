using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Client;
using DahuaSharp.Dhip;
using DahuaSharp.Media;
using DahuaSharp.Protocol;
using DahuaSharp.Recordings;
using DahuaSharp.Streaming;
using Xunit;

namespace DahuaSharp.Tests.Recordings
{
    public class DvripRecordingsTests
    {
        [Fact]
        public void BinaryRecordSearch_EncodeAndParse_RoundTripsEntries()
        {
            var start1 = new DateTime(2026, 12, 24, 8, 0, 0);
            var end1 = new DateTime(2026, 12, 24, 8, 30, 0);
            var start2 = new DateTime(2026, 12, 24, 9, 0, 0);
            var end2 = new DateTime(2026, 12, 24, 9, 15, 0);

            var queryFrame = DvripRecordProtocol.BuildQueryRecordsFrame(2, start1, end2, DvripRecordType.Motion);
            Assert.Equal(DvripCommand.QueryRecord, queryFrame.Command);
            Assert.Equal(2, queryFrame.GetHeaderByte(8));
            Assert.Equal((byte)DvripRecordType.Motion, queryFrame.GetHeaderByte(9));
            Assert.Equal(start1, DahuaTimeCodec.Decode(queryFrame.GetHeaderUInt32(16)));
            Assert.Equal(end2, DahuaTimeCodec.Decode(queryFrame.GetHeaderUInt32(20)));

            var e1 = DvripRecordProtocol.EncodeBinaryRecordEntry(new DahuaRecordingInfo
            {
                Channel = 2,
                RecordType = DvripRecordType.Motion,
                DriveNo = 0,
                Partition = 1,
                LengthBytes = 1048576,
                StartTime = start1,
                EndTime = end1,
                Cluster = 4096
            });
            var e2 = DvripRecordProtocol.EncodeBinaryRecordEntry(new DahuaRecordingInfo
            {
                Channel = 2,
                RecordType = DvripRecordType.Regular,
                DriveNo = 0,
                Partition = 1,
                LengthBytes = 524288,
                StartTime = start2,
                EndTime = end2,
                Cluster = 8192
            });

            var respFrame = new DvripFrame(DvripCommand.QueryRecordResponse, e1.Concat(e2).ToArray());
            var records = DvripRecordProtocol.ParseQueryRecordsResponse(respFrame);

            Assert.Equal(2, records.Count);
            Assert.Equal(1048576, records[0].LengthBytes);
            Assert.Equal(start1, records[0].StartTime);
            Assert.Equal(end1, records[0].EndTime);
            Assert.Equal(4096, records[0].Cluster);
            Assert.Equal(DvripRecordType.Motion, records[0].RecordType);

            Assert.Equal(524288, records[1].LengthBytes);
            Assert.Equal(DvripRecordType.Regular, records[1].RecordType);
        }

        [Fact]
        public async Task DvripSession_QueryAndDownloadRecording_OverLoopbackTcp()
        {
            var start = new DateTime(2026, 12, 24, 10, 0, 0);
            var end = new DateTime(2026, 12, 24, 10, 5, 0);

            byte[] videoPayload = { 0x00, 0x00, 0x00, 0x01, 0x65, 0x10, 0x20, 0x30 };
            byte[] dhav1 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoIFrame, 1, 1, start, 0, videoPayload);
            byte[] dhav2 = DhavFrame.BuildFrameBytes(DhavFrameType.VideoPFrame, 1, 2, start.AddSeconds(1), 40, videoPayload);
            byte[] fullRecording = dhav1.Concat(dhav2).ToArray();

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    // Control connection: login + 0xa5 query
                    using var control = await listener.AcceptTcpClientAsync();
                    using var cStream = control.GetStream();

                    _ = await DvripFrame.ReadFromAsync(cStream);
                    var loginOk = new DvripFrame(DvripCommand.LoginResponse);
                    loginOk.SetHeaderByte(8, 0x00);
                    loginOk.SetHeaderInt32(16, 88);
                    await loginOk.WriteToAsync(cStream);

                    var qReq = await DvripFrame.ReadFromAsync(cStream);
                    Assert.Equal(DvripCommand.QueryRecord, qReq.Command);
                    var entry = DvripRecordProtocol.EncodeBinaryRecordEntry(new DahuaRecordingInfo
                    {
                        Channel = 1,
                        StartTime = start,
                        EndTime = end,
                        LengthBytes = fullRecording.Length,
                        RecordType = DvripRecordType.Regular
                    });
                    await new DvripFrame(DvripCommand.QueryRecordResponse, entry).WriteToAsync(cStream);

                    // Sub-connection: 0xf1 Download + 0xc2 DownloadByTime -> 0xbc chunks
                    using var media = await listener.AcceptTcpClientAsync();
                    using var mStream = media.GetStream();

                    var bind = await DvripFrame.ReadFromAsync(mStream);
                    Assert.Equal(DvripCommand.ConnectionRelationship, bind.Command);
                    Assert.Equal(88, bind.GetHeaderInt32(8));
                    Assert.Equal((byte)DvripSubConnectionType.Download, bind.GetHeaderByte(12));
                    Assert.Equal(2, bind.GetHeaderByte(13)); // channel 1 + 1

                    var pb = await DvripFrame.ReadFromAsync(mStream);
                    Assert.Equal(DvripCommand.Playback, pb.Command);
                    Assert.Equal(1, pb.GetHeaderByte(8));
                    Assert.Equal((byte)DvripPlaybackMode.DownloadByTime, pb.GetHeaderByte(9));
                    Assert.Equal(start, DahuaTimeCodec.Decode(pb.GetHeaderUInt32(16)));
                    Assert.Equal(end, DahuaTimeCodec.Decode(pb.GetHeaderUInt32(20)));

                    for (int off = 0; off < fullRecording.Length; off += 25)
                    {
                        int n = Math.Min(25, fullRecording.Length - off);
                        var chunk = new byte[n];
                        Buffer.BlockCopy(fullRecording, off, chunk, 0, n);
                        await new DvripFrame(DvripCommand.MediaData, chunk).WriteToAsync(mStream);
                    }
                    await new DvripFrame(DvripCommand.MediaData).WriteToAsync(mStream);
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                await session.LoginAsync("admin", "admin", DvripLoginMode.LegacyPlain);

                var found = await session.QueryRecordsAsync(1, start, end);
                Assert.Single(found);
                Assert.Equal(fullRecording.Length, found[0].LengthBytes);

                var progressReports = new List<long>();
                var progress = new SyncProgress<long>(progressReports.Add);
                using var dest = new MemoryStream();

                long total = await session.DownloadRecordingAsync(1, start, end, dest, progress);
                await serverTask;

                Assert.Equal(fullRecording.Length, total);
                Assert.Equal(fullRecording, dest.ToArray());
                Assert.True(progressReports.Count >= 2);
                Assert.Equal(fullRecording.Length, progressReports[^1]);

                // Verify downloaded bytes parse cleanly as DHAV frames
                var parser = new DhavStreamParser();
                var frames = parser.Push(dest.ToArray());
                Assert.Equal(2, frames.Count);
                Assert.True(frames[0].IsKeyFrame);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task DhipClient_FindRecordingsAsync_PaginatesAndClosesHandle()
        {
            const uint finderObj = 7701;
            var start = new DateTime(2026, 12, 24, 0, 0, 0);
            var end = new DateTime(2026, 12, 24, 23, 59, 59);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    // 1. factory.create
                    var r1 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("mediaFileFind.factory.create", r1.JsonPayload);
                    await new DhipPacket(0, r1.RequestId, JsonSerializer.Serialize(new { id = r1.RequestId, result = finderObj })).WriteToAsync(stream);

                    // 2. findFile
                    var r2 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("mediaFileFind.findFile", r2.JsonPayload);
                    await new DhipPacket(0, r2.RequestId, JsonSerializer.Serialize(new { id = r2.RequestId, result = true })).WriteToAsync(stream);

                    // 3. findNextFile page 1 (found=2 == pageSize)
                    var r3 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("mediaFileFind.findNextFile", r3.JsonPayload);
                    var page1 = JsonSerializer.Serialize(new
                    {
                        id = r3.RequestId,
                        result = true,
                        @params = new
                        {
                            found = 2,
                            infos = new[]
                            {
                                new { Channel = 0, StartTime = "2026-12-24 08:00:00", EndTime = "2026-12-24 08:10:00", Length = 10000L, FilePath = "/mnt/dvr/001.dav", Type = "dav", VideoStream = "Main", DriveNo = 0, Cluster = 10, Partition = 1, Flags = new[] { "Timing" }, Events = new[] { "All" } },
                                new { Channel = 0, StartTime = "2026-12-24 08:10:00", EndTime = "2026-12-24 08:20:00", Length = 20000L, FilePath = "/mnt/dvr/002.dav", Type = "dav", VideoStream = "Main", DriveNo = 0, Cluster = 20, Partition = 1, Flags = new[] { "Event" }, Events = new[] { "VideoMotion" } }
                            }
                        }
                    });
                    await new DhipPacket(0, r3.RequestId, page1).WriteToAsync(stream);

                    // 4. findNextFile page 2 (found=1 < pageSize -> stops loop)
                    var r4 = await DhipPacket.ReadFromAsync(stream);
                    var page2 = JsonSerializer.Serialize(new
                    {
                        id = r4.RequestId,
                        result = true,
                        @params = new
                        {
                            found = 1,
                            infos = new[]
                            {
                                new { Channel = 0, StartTime = "2026-12-24 08:20:00", EndTime = "2026-12-24 08:30:00", Length = 30000L, FilePath = "/mnt/dvr/003.dav", Type = "dav", VideoStream = "Main", DriveNo = 0, Cluster = 30, Partition = 1, Flags = new[] { "Timing" }, Events = new[] { "All" } }
                            }
                        }
                    });
                    await new DhipPacket(0, r4.RequestId, page2).WriteToAsync(stream);

                    // 5. close & destroy
                    var r5 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("mediaFileFind.close", r5.JsonPayload);
                    await new DhipPacket(0, r5.RequestId, JsonSerializer.Serialize(new { id = r5.RequestId, result = true })).WriteToAsync(stream);

                    var r6 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("mediaFileFind.destroy", r6.JsonPayload);
                    await new DhipPacket(0, r6.RequestId, JsonSerializer.Serialize(new { id = r6.RequestId, result = true })).WriteToAsync(stream);
                });

                await using var dhip = await DhipClient.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var recs = await dhip.FindRecordingsAsync(new DahuaRecordQuery
                {
                    Channel = 0,
                    StartTime = start,
                    EndTime = end
                }, pageSize: 2);

                await serverTask;

                Assert.Equal(3, recs.Count);
                Assert.Equal("/mnt/dvr/001.dav", recs[0].FilePath);
                Assert.Equal(20000L, recs[1].LengthBytes);
                Assert.Equal(new[] { "VideoMotion" }, recs[1].Events);
                Assert.Equal(new DateTime(2026, 12, 24, 8, 30, 0), recs[2].EndTime);
            }
            finally
            {
                listener.Stop();
            }
        }

        private sealed class SyncProgress<T> : IProgress<T>
        {
            private readonly Action<T> _callback;
            public SyncProgress(Action<T> callback) => _callback = callback;
            public void Report(T value) => _callback(value);
        }
    }
}
