using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using DahuaSharp.Protocol;
using Xunit;

namespace DahuaSharp.Tests.Protocol
{
    public class DvripTransportTests
    {
        [Fact]
        public async Task ConnectAndSendReceiveAsync_OverLoopbackTcp_WorksEndToEnd()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var serverClient = await listener.AcceptTcpClientAsync();
                    using var serverStream = serverClient.GetStream();

                    var req = await DvripFrame.ReadFromAsync(serverStream);
                    Assert.Equal(DvripCommand.QuerySystemInfo, req.Command);
                    Assert.Equal(0x07, req.GetHeaderByte(8));

                    var resp = new DvripFrame(
                        DvripCommand.SystemInfoResponse,
                        Encoding.ASCII.GetBytes("PA2HA04002996\0"));
                    resp.SetHeaderByte(3, 0x58);
                    resp.SetHeaderByte(8, 0x07);

                    await resp.WriteToAsync(serverStream);
                });

                await using var transport = await DvripTransport.ConnectAsync(
                    IPAddress.Loopback.ToString(),
                    port,
                    TimeSpan.FromSeconds(5));

                Assert.True(transport.IsConnected);

                var query = new DvripFrame(DvripCommand.QuerySystemInfo);
                query.SetHeaderByte(8, 0x07);

                var reply = await transport.SendAndReceiveAsync(query);
                await serverTask;

                Assert.Equal(DvripCommand.SystemInfoResponse, reply.Command);
                Assert.Equal(0x07, reply.GetHeaderByte(8));
                Assert.Equal("PA2HA04002996", reply.GetExtraDataString(Encoding.ASCII));
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
