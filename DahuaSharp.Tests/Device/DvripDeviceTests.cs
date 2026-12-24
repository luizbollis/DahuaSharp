using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using DahuaSharp.Client;
using DahuaSharp.Device;
using DahuaSharp.Protocol;
using Xunit;

namespace DahuaSharp.Tests.Device
{
    public class DvripDeviceTests
    {
        [Theory]
        [InlineData(2000, 1, 1, 0, 0, 0)]
        [InlineData(2026, 12, 24, 10, 20, 37)]
        [InlineData(2063, 12, 31, 23, 59, 59)]
        public void DahuaTimeCodec_RoundTripsValidTimestamps(int y, int mo, int d, int h, int mi, int s)
        {
            var dt = new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
            uint packed = DahuaTimeCodec.Encode(dt);
            DateTime decoded = DahuaTimeCodec.Decode(packed);

            Assert.Equal(dt, decoded);
        }

        [Fact]
        public void DahuaTimeCodec_RejectsOutOfRangeYear_AndInvalidPackedBits()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => DahuaTimeCodec.Encode(new DateTime(1999, 12, 31)));
            Assert.Throws<ArgumentOutOfRangeException>(() => DahuaTimeCodec.Encode(new DateTime(2064, 1, 1)));
            Assert.False(DahuaTimeCodec.TryDecode(0u, out _)); // month=0, day=0
        }

        [Fact]
        public async Task ParseVersionInfo_RealCapture_FromDocsConversation()
        {
            // Real 0xb4 subtype 0x01 from Docs/Conversation (build date 2012-02-17 at ExtraData[12..15] = dc 07 02 11)
            byte[] capture =
            {
                0xb4, 0x00, 0x00, 0x58, 0x20, 0x00, 0x00, 0x00,
                0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x02, 0x3c, 0x08, 0x04, 0x08, 0x03, 0x04, 0x01,
                0x02, 0x00, 0x00, 0x00, 0xdc, 0x07, 0x02, 0x11,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
            };

            using var ms = new MemoryStream(capture);
            var frame = await DvripFrame.ReadFromAsync(ms);
            var info = DvripDeviceProtocol.ParseVersionInfo(frame);

            Assert.Equal(new DateTime(2012, 2, 17), info.BuildDate);
            Assert.Equal(32, info.RawData.Length);
        }

        [Fact]
        public void ParseCapabilities_RealCapture_FromDocsConversation()
        {
            const string payload =
                "FTP:1:Record,Snap&&SMTP:1:AlarmText,AlarmSnap,HealthMail&&NTP:2:AdjustSysTime&&" +
                "AutoMaintain:1:Reboot,DeleteFiles&&DHCP:1:RequestIP&&DefaultQuery:1:DQuery&&DiskDamageLevel:1:DDLevel";

            var frame = new DvripFrame(DvripCommand.SystemInfoResponse, Encoding.ASCII.GetBytes(payload));
            frame.SetHeaderByte(3, 0x58);
            frame.SetHeaderByte(8, (byte)DvripSysInfoType.Capabilities);

            var caps = DvripDeviceProtocol.ParseCapabilities(frame);

            Assert.Equal(7, caps.Count);
            var ftp = caps.Single(c => c.Name == "FTP");
            Assert.Equal(1, ftp.Version);
            Assert.Equal(new[] { "Record", "Snap" }, ftp.Features);

            var ntp = caps.Single(c => c.Name == "NTP");
            Assert.Equal(2, ntp.Version);
            Assert.Equal(new[] { "AdjustSysTime" }, ntp.Features);
        }

        [Fact]
        public void BuildModifyChannelTitlesFrame_Enforces256ByteFirmwareLimit()
        {
            string tooLong = new string('A', 257);
            Assert.Throws<ArgumentException>(() => DvripDeviceProtocol.BuildModifyChannelTitlesFrame(new[] { tooLong }));

            var frame = DvripDeviceProtocol.BuildModifyChannelTitlesFrame(new[] { "Entrada", "Garagem" });
            Assert.Equal(DvripCommand.ModifyChannelTitle, frame.Command);
            Assert.Equal("Entrada&&Garagem&&", frame.GetExtraDataString(Encoding.UTF8));
        }

        [Fact]
        public async Task DvripSession_DeviceQueries_Time_AndReboot_EndToEnd()
        {
            var expectedTime = new DateTime(2026, 12, 24, 10, 20, 37, DateTimeKind.Unspecified);
            var newTime = new DateTime(2026, 12, 25, 8, 30, 0, DateTimeKind.Unspecified);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    // 1. Serial (0xa4 sub 0x07)
                    var req1 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.QuerySystemInfo, req1.Command);
                    Assert.Equal((byte)DvripSysInfoType.SerialNumber, req1.GetHeaderByte(8));
                    var resp1 = new DvripFrame(DvripCommand.SystemInfoResponse, Encoding.ASCII.GetBytes("PA2HA04002996\0"));
                    resp1.SetHeaderByte(8, (byte)DvripSysInfoType.SerialNumber);
                    await resp1.WriteToAsync(stream);

                    // 2. Software version (0xa4 sub 0x08)
                    var req2 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal((byte)DvripSysInfoType.SoftwareVersion, req2.GetHeaderByte(8));
                    var resp2 = new DvripFrame(DvripCommand.SystemInfoResponse, Encoding.ASCII.GetBytes("2.606.IB24.0\0"));
                    resp2.SetHeaderByte(8, (byte)DvripSysInfoType.SoftwareVersion);
                    await resp2.WriteToAsync(stream);

                    // 3. GetChannelTitles (0xa8)
                    var req3 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.QueryChannelTitles, req3.Command);
                    var resp3 = new DvripFrame(DvripCommand.ChannelTitlesResponse, Encoding.UTF8.GetBytes("Cam 1&&Cam 2&&"));
                    await resp3.WriteToAsync(stream);

                    // 4. SetChannelTitles (0xc6)
                    var req4 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.ModifyChannelTitle, req4.Command);
                    Assert.Equal("Portaria&&Fundos&&", req4.GetExtraDataString(Encoding.UTF8));
                    await new DvripFrame(DvripCommand.ModifyChannelTitle).WriteToAsync(stream);

                    // 5. GetTime (0x24 sub 0x00)
                    var req5 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.TimeManager, req5.Command);
                    Assert.Equal(0x00, req5.GetHeaderByte(8));
                    var resp5 = new DvripFrame(DvripCommand.TimeManager);
                    resp5.SetHeaderUInt32(16, DahuaTimeCodec.Encode(expectedTime));
                    await resp5.WriteToAsync(stream);

                    // 6. SetTime (0x24 sub 0x01)
                    var req6 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.TimeManager, req6.Command);
                    Assert.Equal(0x01, req6.GetHeaderByte(8));
                    Assert.Equal(newTime, DahuaTimeCodec.Decode(req6.GetHeaderUInt32(16)));
                    await new DvripFrame(DvripCommand.TimeManager).WriteToAsync(stream);

                    // 7. Reboot (0x60 sub 0x00)
                    var req7 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.ControlDevice, req7.Command);
                    Assert.Equal((byte)DvripDeviceControlAction.Reboot, req7.GetHeaderByte(8));
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);

                Assert.Equal("PA2HA04002996", await session.GetSerialNumberAsync());
                Assert.Equal("2.606.IB24.0", await session.GetSoftwareVersionAsync());
                Assert.Equal(new[] { "Cam 1", "Cam 2" }, await session.GetChannelTitlesAsync());
                await session.SetChannelTitlesAsync(new[] { "Portaria", "Fundos" });
                Assert.Equal(expectedTime, await session.GetTimeAsync());
                await session.SetTimeAsync(newTime);
                await session.RebootAsync();

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
