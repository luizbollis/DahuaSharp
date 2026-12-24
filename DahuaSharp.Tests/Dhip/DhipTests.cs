using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Dhip;
using DahuaSharp.Protocol;
using Xunit;

namespace DahuaSharp.Tests.Dhip
{
    public class DhipTests
    {
        [Fact]
        public async Task DhipPacket_RoundTrip_WithJsonAndBinaryPayload_Fragmented()
        {
            const string json = "{\"id\":7,\"method\":\"magicBox.getSerialNo\",\"params\":null,\"session\":12345}";
            byte[] bin = { 0xde, 0xad, 0xbe, 0xef, 0x01, 0x02 };

            var packet = new DhipPacket(sessionId: 12345, requestId: 7, jsonPayload: json, binaryPayload: bin);
            byte[] wire = packet.ToBytes();

            Assert.Equal(DhipPacket.HeaderSize + json.Length + bin.Length, wire.Length);
            Assert.Equal(0x20, wire[0]);
            Assert.Equal((byte)'D', wire[4]);
            Assert.Equal((byte)'H', wire[5]);
            Assert.Equal((byte)'I', wire[6]);
            Assert.Equal((byte)'P', wire[7]);

            using var fragmented = new ChunkedStream(wire, chunkSize: 2);
            var parsed = await DhipPacket.ReadFromAsync(fragmented);

            Assert.Equal(12345u, parsed.SessionId);
            Assert.Equal(7u, parsed.RequestId);
            Assert.Equal(json, parsed.JsonPayload);
            Assert.Equal(bin, parsed.BinaryPayload);
        }

        [Fact]
        public async Task DhipPacket_FromDvripF6Frame_MatchesRealCapture()
        {
            // Real 0xf6 capture from Docs/Conversation (id=555, session=36)
            byte[] capture =
            {
                0xf6, 0x00, 0x00, 0x00, 0x5d, 0x00, 0x00, 0x00,
                0x2b, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x5d, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x24, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x7b, 0x20, 0x22, 0x69, 0x64, 0x22, 0x20, 0x3a,
                0x20, 0x35, 0x35, 0x35, 0x2c, 0x20, 0x22, 0x6d,
                0x65, 0x74, 0x68, 0x6f, 0x64, 0x22, 0x20, 0x3a,
                0x20, 0x22, 0x4c, 0x6f, 0x67, 0x69, 0x63, 0x44,
                0x65, 0x76, 0x69, 0x63, 0x65, 0x4d, 0x61, 0x6e,
                0x61, 0x67, 0x65, 0x72, 0x2e, 0x6c, 0x69, 0x73,
                0x74, 0x4d, 0x65, 0x74, 0x68, 0x6f, 0x64, 0x22,
                0x2c, 0x20, 0x22, 0x70, 0x61, 0x72, 0x61, 0x6d,
                0x73, 0x22, 0x20, 0x3a, 0x20, 0x6e, 0x75, 0x6c,
                0x6c, 0x2c, 0x20, 0x22, 0x73, 0x65, 0x73, 0x73,
                0x69, 0x6f, 0x6e, 0x22, 0x20, 0x3a, 0x20, 0x33,
                0x36, 0x20, 0x7d, 0x0a, 0x00
            };

            using var ms = new MemoryStream(capture);
            var f6 = await DvripFrame.ReadFromAsync(ms);
            var dhip = DhipPacket.FromDvripF6Frame(f6);

            Assert.Equal(36u, dhip.SessionId);
            Assert.Equal(555u, dhip.RequestId);
            Assert.Contains("LogicDeviceManager.listMethod", dhip.JsonPayload);

            var backToF6 = dhip.ToDvripF6Frame();
            Assert.Equal(DvripCommand.JsonRpc, backToF6.Command);
            Assert.Equal(555u, backToF6.GetHeaderUInt32(8));
            Assert.Equal(36u, backToF6.GetHeaderUInt32(24));
        }

        [Fact]
        public async Task DhipPacket_InvalidMagic_OrOversizedPayload_ThrowsProtocolException()
        {
            byte[] badMagic = new byte[DhipPacket.HeaderSize];
            badMagic[0] = 0x20;
            badMagic[4] = (byte)'X';
            using var ms1 = new MemoryStream(badMagic);
            await Assert.ThrowsAsync<ProtocolException>(() => DhipPacket.ReadFromAsync(ms1));

            var bigPacket = new DhipPacket(1, 1, new string('a', 200));
            using var ms2 = new MemoryStream(bigPacket.ToBytes());
            await Assert.ThrowsAsync<ProtocolException>(() => DhipPacket.ReadFromAsync(ms2, maxPayloadLength: 64));
        }

        [Fact]
        public async Task DhipClient_DefaultLogin_Invoke_KeepAlive_AndLogout_EndToEnd()
        {
            const string user = "admin";
            const string pass = "MHDX3108#Pass";
            const string realm = "Login to PA2HA04002996";
            const string random = "4455667788";
            const uint assignedSession = 0x00112233;
            string expectedHash = DahuaPasswordHasher.ComputeDefaultResponse(user, realm, random, pass);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    // 1. Step 1 login -> challenge 268632079
                    var req1 = await DhipPacket.ReadFromAsync(stream);
                    var challengeJson = JsonSerializer.Serialize(new
                    {
                        id = req1.RequestId,
                        session = assignedSession,
                        result = false,
                        error = new { code = DhipErrorCodes.LoginChallenge, message = "Component error: login challenge!" },
                        @params = new { encryption = "Default", random, realm }
                    });
                    await new DhipPacket(assignedSession, req1.RequestId, challengeJson).WriteToAsync(stream);

                    // 2. Step 2 login -> validate computed hash
                    var req2 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Equal(assignedSession, req2.SessionId);
                    using (var doc = JsonDocument.Parse(req2.JsonPayload))
                    {
                        var p = doc.RootElement.GetProperty("params");
                        Assert.Equal(expectedHash, p.GetProperty("password").GetString());
                        Assert.Equal("Default", p.GetProperty("authorityType").GetString());
                    }
                    var okJson = JsonSerializer.Serialize(new
                    {
                        id = req2.RequestId,
                        session = assignedSession,
                        result = true,
                        @params = new { keepAliveInterval = 60 }
                    });
                    await new DhipPacket(assignedSession, req2.RequestId, okJson).WriteToAsync(stream);

                    // 3. magicBox.getSerialNo
                    var req3 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("magicBox.getSerialNo", req3.JsonPayload);
                    var snJson = JsonSerializer.Serialize(new
                    {
                        id = req3.RequestId,
                        session = assignedSession,
                        result = true,
                        @params = new { sn = "PA2HA04002996" }
                    });
                    await new DhipPacket(assignedSession, req3.RequestId, snJson).WriteToAsync(stream);

                    // 4. configManager.getConfig(ChannelTitle)
                    var req4 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("configManager.getConfig", req4.JsonPayload);
                    var cfgJson = JsonSerializer.Serialize(new
                    {
                        id = req4.RequestId,
                        session = assignedSession,
                        result = true,
                        @params = new { table = new[] { new { Name = "Entrada" }, new { Name = "Garagem" } } }
                    });
                    await new DhipPacket(assignedSession, req4.RequestId, cfgJson).WriteToAsync(stream);

                    // 5. global.keepAlive
                    var req5 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("global.keepAlive", req5.JsonPayload);
                    var kaJson = JsonSerializer.Serialize(new
                    {
                        id = req5.RequestId,
                        session = assignedSession,
                        result = true,
                        @params = new { timeout = 60 }
                    });
                    await new DhipPacket(assignedSession, req5.RequestId, kaJson).WriteToAsync(stream);

                    // 6. Error call -> result=false
                    var req6 = await DhipPacket.ReadFromAsync(stream);
                    var errJson = JsonSerializer.Serialize(new
                    {
                        id = req6.RequestId,
                        session = assignedSession,
                        result = false,
                        error = new { code = 268959743, message = "Method not found" }
                    });
                    await new DhipPacket(assignedSession, req6.RequestId, errJson).WriteToAsync(stream);

                    // 7. global.logout
                    var req7 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("global.logout", req7.JsonPayload);
                    var loJson = JsonSerializer.Serialize(new
                    {
                        id = req7.RequestId,
                        session = assignedSession,
                        result = true
                    });
                    await new DhipPacket(assignedSession, req7.RequestId, loJson).WriteToAsync(stream);
                });

                await using var dhip = await DhipClient.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var loginResp = await dhip.LoginAsync(user, pass);

                Assert.True(loginResp.Result);
                Assert.True(dhip.IsAuthenticated);
                Assert.Equal(assignedSession, dhip.SessionId);
                Assert.Equal(60, dhip.KeepAliveIntervalSeconds);

                Assert.Equal("PA2HA04002996", await dhip.GetSerialNoAsync());

                var titlesTable = await dhip.GetConfigAsync("ChannelTitle");
                Assert.True(titlesTable.HasValue);
                Assert.Equal("Entrada", titlesTable.Value[0].GetProperty("Name").GetString());

                var kaResp = await dhip.KeepAliveAsync();
                Assert.True(kaResp.Result);

                var ex = await Assert.ThrowsAsync<DhipException>(() => dhip.InvokeAsync("nonexistent.method"));
                Assert.Equal(268959743, ex.ErrorCode);

                await dhip.LogoutAsync();
                Assert.False(dhip.IsAuthenticated);

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task DhipClient_OldDigestChallenge_Sends8CharOldDigest()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    var req1 = await DhipPacket.ReadFromAsync(stream);
                    var challenge = JsonSerializer.Serialize(new
                    {
                        id = req1.RequestId,
                        session = 99u,
                        result = false,
                        error = new { code = DhipErrorCodes.LoginChallenge, message = "challenge" },
                        @params = new { encryption = "OldDigest", random = "", realm = "" }
                    });
                    await new DhipPacket(99u, req1.RequestId, challenge).WriteToAsync(stream);

                    var req2 = await DhipPacket.ReadFromAsync(stream);
                    using (var doc = JsonDocument.Parse(req2.JsonPayload))
                    {
                        Assert.Equal("6QNMIQGe", doc.RootElement.GetProperty("params").GetProperty("password").GetString());
                    }

                    var ok = JsonSerializer.Serialize(new { id = req2.RequestId, session = 99u, result = true });
                    await new DhipPacket(99u, req2.RequestId, ok).WriteToAsync(stream);
                });

                await using var dhip = await DhipClient.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var resp = await dhip.LoginAsync("admin", "admin");
                Assert.True(resp.Result);
                Assert.Equal(99u, dhip.SessionId);

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }

        private sealed class ChunkedStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _chunkSize;
            private int _pos;

            public ChunkedStream(byte[] data, int chunkSize)
            {
                _data = data;
                _chunkSize = chunkSize;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _data.Length;
            public override long Position { get => _pos; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int avail = _data.Length - _pos;
                if (avail <= 0) return 0;
                int n = Math.Min(Math.Min(count, _chunkSize), avail);
                Buffer.BlockCopy(_data, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int avail = _data.Length - _pos;
                if (avail <= 0) return ValueTask.FromResult(0);
                int n = Math.Min(Math.Min(buffer.Length, _chunkSize), avail);
                _data.AsSpan(_pos, n).CopyTo(buffer.Span);
                _pos += n;
                return ValueTask.FromResult(n);
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
