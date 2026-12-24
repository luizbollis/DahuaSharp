using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Client;
using DahuaSharp.Packets;
using DahuaSharp.Protocol;
using Xunit;

namespace DahuaSharp.Tests.Auth
{
    public class DvripAuthTests
    {
        [Fact]
        public void ComputeOldDigest_MatchesKnownDahuaVector()
        {
            Assert.Equal("6QNMIQGe", DahuaPasswordHasher.ComputeOldDigest("admin"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("123456")]
        [InlineData("Intelbras@2026!")]
        public void ComputeOldDigest_AlwaysProduces8AlphanumericChars(string password)
        {
            string digest = DahuaPasswordHasher.ComputeOldDigest(password);
            Assert.Equal(8, digest.Length);
            Assert.Matches("^[0-9A-Za-z]{8}$", digest);
        }

        [Fact]
        public void ComputeDefaultResponse_UsesUppercaseMd5DoubleHash()
        {
            // Verified against firmware web/app/libs/md5.js (.toUpperCase()) and Common.js
            string ha1 = DahuaPasswordHasher.ComputeDefaultHa1("admin", "Login to PA2HA04002996", "secret123");
            Assert.Matches("^[0-9A-F]{32}$", ha1);

            string response = DahuaPasswordHasher.ComputeDefaultResponse("admin", "Login to PA2HA04002996", "1234567890", "secret123");
            Assert.Matches("^[0-9A-F]{32}$", response);
            Assert.Equal(
                DahuaPasswordHasher.ComputeMd5UpperHex($"admin:1234567890:{ha1}"),
                response);
        }

        [Fact]
        public void BuildLegacyLoginFrame_MatchesOriginalLoginPacketBytes()
        {
            var legacyPacket = new Login("admin", "admin");
            byte[] originalBytes;
            using (var ms = new MemoryStream())
            {
                legacyPacket.Serialize(ms);
                originalBytes = ms.ToArray();
            }

            var frame = DvripAuthProtocol.BuildLegacyLoginFrame("admin", "admin", useOldDigest: false);
            Assert.Equal(originalBytes, frame.ToBytes());
        }

        [Fact]
        public void BuildExtendedLoginFrame_CarriesLongCredentialsInExtraData()
        {
            var frame = DvripAuthProtocol.BuildExtendedLoginFrame("administrator", "SuperSecretPassword#2026");

            Assert.Equal(DvripCommand.Login, frame.Command);
            Assert.Equal(0x01, frame.GetHeaderByte(28));
            Assert.Equal("administrator&&SuperSecretPassword#2026", frame.GetExtraDataString(Encoding.UTF8));
        }

        [Fact]
        public async Task ParseLoginResponse_RealCapture_FromDocsConversation()
        {
            // Real 0xb0 response from Docs/Conversation lines 5-6 (LoginId=0x24=36, Channels=8, DevType=0x42)
            byte[] capture =
            {
                0xb0, 0x00, 0x00, 0x58, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x08, 0x08, 0x08, 0x42, 0x00, 0x00, 0x00,
                0x24, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
                0x06, 0x00, 0xf9, 0x00, 0x01, 0x08, 0x64, 0x02
            };

            using var ms = new MemoryStream(capture);
            var frame = await DvripFrame.ReadFromAsync(ms);
            var result = DvripAuthProtocol.ParseLoginResponse(frame);

            Assert.True(result.IsSuccess);
            Assert.Equal(DvripLoginErrorCode.Success, result.ErrorCode);
            Assert.Equal(36, result.LoginId);
            Assert.Equal(8, result.ChannelCount);
            Assert.Equal(0x42, result.DeviceType);
            Assert.Equal(0x01, result.VideoType);
        }

        [Fact]
        public async Task ParseKeepAliveResponse_RealCapture_FromDocsConversation()
        {
            // Real 0xb1 response from Docs/Conversation lines 99-100 (LoginId=0x24=36, StatusFlags=0xff)
            byte[] capture =
            {
                0xb1, 0x00, 0x00, 0x58, 0x00, 0x00, 0x00, 0x00,
                0x00, 0xff, 0x00, 0x00, 0x00, 0xe9, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x98, 0x00, 0x00, 0x00,
                0x24, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00
            };

            using var ms = new MemoryStream(capture);
            var frame = await DvripFrame.ReadFromAsync(ms);
            var keepAlive = DvripAuthProtocol.ParseKeepAliveResponse(frame);

            Assert.Equal(36, keepAlive.LoginId);
            Assert.Equal(0xff, keepAlive.StatusFlags);
        }

        [Fact]
        public async Task DvripSession_ChallengeResponse_KeepAlive_AndLogout_EndToEnd()
        {
            const string user = "admin";
            const string pass = "MHDX3108@Pass!";
            const string realm = "Login to PA2HA04002996";
            const string random = "987654321";
            string expectedAuth = DahuaPasswordHasher.ComputeDvripChallengeResponse(user, realm, random, pass);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    // Step 1: initial 0xa0 -> respond with 0xb0 challenge (Realm + Random)
                    var step1 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.Login, step1.Command);

                    var challenge = new DvripFrame(
                        DvripCommand.LoginResponse,
                        Encoding.UTF8.GetBytes($"Realm:{realm}\r\nRandom:{random}\r\n"));
                    challenge.SetHeaderByte(3, 0x58);
                    challenge.SetHeaderByte(8, 0x01); // requires challenge
                    await challenge.WriteToAsync(stream);

                    // Step 2: client replies with "{user}&&{lowercaseHash}\0Random:{clientNonce}\r\n\r\n" and hdr[27]=0x06
                    var step2 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.Login, step2.Command);
                    Assert.Equal(0x06, step2.GetHeaderByte(27));
                    Assert.StartsWith($"{user}&&{expectedAuth}\0Random:", step2.GetExtraDataString(Encoding.UTF8));

                    var ok = new DvripFrame(
                        DvripCommand.LoginResponse,
                        Encoding.UTF8.GetBytes("DeviceClass:XVR\r\nDeviceType:XVR5108HS-X\r\n"));
                    ok.SetHeaderByte(3, 0x58);
                    ok.SetHeaderByte(8, 0x00);
                    ok.SetHeaderByte(10, 8);
                    ok.SetHeaderInt32(16, 77);
                    await ok.WriteToAsync(stream);

                    // Step 3: KeepAlive 0xa1 -> 0xb1
                    var kaReq = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.QueryWorkState, kaReq.Command);
                    Assert.Equal(77, kaReq.GetHeaderInt32(24));

                    var kaResp = new DvripFrame(DvripCommand.WorkStateResponse);
                    kaResp.SetHeaderByte(3, 0x58);
                    kaResp.SetHeaderByte(9, 0xff);
                    kaResp.SetHeaderInt32(24, 77);
                    await kaResp.WriteToAsync(stream);

                    // Step 4: Logout 0x0a
                    var logoutReq = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.Logout, logoutReq.Command);
                    Assert.Equal(77, logoutReq.GetHeaderInt32(8));
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var login = await session.LoginAsync(user, pass, DvripLoginMode.Auto);

                Assert.True(session.IsAuthenticated);
                Assert.Equal(77, session.LoginId);
                Assert.Equal(8, login.ChannelCount);
                Assert.Equal("XVR", login.DeviceClass);
                Assert.Equal("XVR5108HS-X", login.DeviceTypeName);

                var ka = await session.KeepAliveAsync();
                Assert.Equal(77, ka.LoginId);

                await session.LogoutAsync();
                Assert.False(session.IsAuthenticated);

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task DvripSession_LockedAccount_ThrowsRichLoginException()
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

                    _ = await DvripFrame.ReadFromAsync(stream);

                    var locked = new DvripFrame(
                        DvripCommand.LoginResponse,
                        Encoding.UTF8.GetBytes("LockLeftTime:300\r\nleftTimes:0\r\n"));
                    locked.SetHeaderByte(8, 0x01);
                    locked.SetHeaderByte(9, (byte)DvripLoginErrorCode.AccountLocked);
                    await locked.WriteToAsync(stream);
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var ex = await Assert.ThrowsAsync<LoginException>(() =>
                    session.LoginAsync("admin", "wrong", DvripLoginMode.LegacyPlain));

                Assert.Equal(DvripLoginErrorCode.AccountLocked, ex.ErrorCode);
                Assert.Equal(300, ex.LockLeftTimeSeconds);
                Assert.Equal(0, ex.RemainingAttempts);
                Assert.False(session.IsAuthenticated);

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
