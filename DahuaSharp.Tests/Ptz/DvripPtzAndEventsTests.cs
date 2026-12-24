using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Client;
using DahuaSharp.Dhip;
using DahuaSharp.Events;
using DahuaSharp.Protocol;
using DahuaSharp.Ptz;
using Xunit;

namespace DahuaSharp.Tests.Ptz
{
    public class DvripPtzAndEventsTests
    {
        [Fact]
        public void BuildMoveAndPresetFrames_ValidateArgumentsAndEncodeHeaders()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => DvripPtzProtocol.BuildMoveFrame(0, DvripPtzCommand.Up, speed: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => DvripPtzProtocol.BuildMoveFrame(0, DvripPtzCommand.Up, speed: 9));
            Assert.Throws<ArgumentOutOfRangeException>(() => DvripPtzProtocol.BuildPresetFrame(0, DvripPtzCommand.GotoPreset, presetIndex: 0));
            Assert.Throws<ArgumentException>(() => DvripPtzProtocol.BuildPresetFrame(0, DvripPtzCommand.Up, presetIndex: 1));

            var moveStart = DvripPtzProtocol.BuildMoveFrame(channel: 2, DvripPtzCommand.RightUp, speed: 6, stop: false);
            Assert.Equal(DvripCommand.PtzControl, moveStart.Command);
            Assert.Equal(2, moveStart.GetHeaderByte(8));
            Assert.Equal((byte)DvripPtzCommand.RightUp, moveStart.GetHeaderByte(9));
            Assert.Equal(6, moveStart.GetHeaderByte(10));
            Assert.Equal(6, moveStart.GetHeaderByte(11));
            Assert.Equal(0x00, moveStart.GetHeaderByte(16));

            var moveStop = DvripPtzProtocol.BuildMoveFrame(channel: 2, DvripPtzCommand.RightUp, speed: 6, stop: true);
            Assert.Equal(0x01, moveStop.GetHeaderByte(16));

            var preset = DvripPtzProtocol.BuildPresetFrame(channel: 1, DvripPtzCommand.GotoPreset, presetIndex: 5);
            Assert.Equal((byte)DvripPtzCommand.GotoPreset, preset.GetHeaderByte(9));
            Assert.Equal(5, preset.GetHeaderByte(11));
        }

        [Fact]
        public async Task DvripSession_PtzCommands_SentOverLoopbackTcp()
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

                    var f1 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal(DvripCommand.PtzControl, f1.Command);
                    Assert.Equal((byte)DvripPtzCommand.ZoomTele, f1.GetHeaderByte(9));
                    Assert.Equal(0x00, f1.GetHeaderByte(16));

                    var f2 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal((byte)DvripPtzCommand.ZoomTele, f2.GetHeaderByte(9));
                    Assert.Equal(0x01, f2.GetHeaderByte(16));

                    var f3 = await DvripFrame.ReadFromAsync(stream);
                    Assert.Equal((byte)DvripPtzCommand.GotoPreset, f3.GetHeaderByte(9));
                    Assert.Equal(3, f3.GetHeaderByte(11));
                });

                await using var session = await DvripSession.ConnectAsync(IPAddress.Loopback.ToString(), port);
                await session.StartPtzMoveAsync(channel: 0, DvripPtzCommand.ZoomTele, speed: 5);
                await session.StopPtzMoveAsync(channel: 0, DvripPtzCommand.ZoomTele, speed: 5);
                await session.GotoPresetAsync(channel: 0, presetIndex: 3);

                await serverTask;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public void ParseAlarmNotification_DecodesChannelBitmask()
        {
            var alarmFrame = new DvripFrame(DvripCommand.AlarmNotify);
            alarmFrame.SetHeaderByte(8, (byte)DvripAlarmType.VideoMotion);
            alarmFrame.SetHeaderUInt32(16, (1u << 0) | (1u << 3) | (1u << 7));

            var parsed = DvripAlarmProtocol.ParseAlarmNotification(alarmFrame);

            Assert.Equal(DvripAlarmType.VideoMotion, parsed.AlarmType);
            Assert.Equal(new[] { 0, 3, 7 }, parsed.ActiveChannels);
        }

        [Fact]
        public async Task DhipClient_AttachReadAndDetachEvents_OverLoopbackTcp()
        {
            const uint sid = 5001;
            const uint objId = 9001;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                var serverTask = Task.Run(async () =>
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();

                    // 1. eventManager.factory.instance
                    var r1 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("eventManager.factory.instance", r1.JsonPayload);
                    await new DhipPacket(0, r1.RequestId, JsonSerializer.Serialize(new { id = r1.RequestId, result = objId, session = 0 })).WriteToAsync(stream);

                    // 2. eventManager.attach
                    var r2 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("eventManager.attach", r2.JsonPayload);
                    await new DhipPacket(0, r2.RequestId, JsonSerializer.Serialize(new
                    {
                        id = r2.RequestId,
                        result = true,
                        @params = new { SID = sid },
                        session = 0
                    })).WriteToAsync(stream);

                    // 3. Push two client.notifyEventStream notifications (3 total events)
                    var push1 = JsonSerializer.Serialize(new
                    {
                        method = "client.notifyEventStream",
                        @params = new
                        {
                            SID = sid,
                            eventList = new object[]
                            {
                                new { Code = "VideoMotion", Action = "Start", Index = 0, Data = new { RegionName = "Gate" } },
                                new { Code = "CrossLineDetection", Action = "Pulse", Index = 2 }
                            }
                        }
                    });
                    await new DhipPacket(0, 0, push1).WriteToAsync(stream);

                    var push2 = JsonSerializer.Serialize(new
                    {
                        method = "client.notifyEventStream",
                        @params = new
                        {
                            SID = sid,
                            eventList = new object[]
                            {
                                new { Code = "VideoMotion", Action = "Stop", Index = 0 }
                            }
                        }
                    });
                    await new DhipPacket(0, 0, push2).WriteToAsync(stream);

                    // 4. eventManager.detach + eventManager.destroy
                    var r3 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("eventManager.detach", r3.JsonPayload);
                    await new DhipPacket(0, r3.RequestId, JsonSerializer.Serialize(new { id = r3.RequestId, result = true })).WriteToAsync(stream);

                    var r4 = await DhipPacket.ReadFromAsync(stream);
                    Assert.Contains("eventManager.destroy", r4.JsonPayload);
                    await new DhipPacket(0, r4.RequestId, JsonSerializer.Serialize(new { id = r4.RequestId, result = true })).WriteToAsync(stream);
                });

                await using var dhip = await DhipClient.ConnectAsync(IPAddress.Loopback.ToString(), port);
                var sub = await dhip.AttachEventsAsync(new[] { "VideoMotion", "CrossLineDetection" });

                Assert.Equal(objId, sub.ObjectId);
                Assert.Equal(sid, sub.SubscriptionId);

                var events = new List<DahuaEvent>();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await foreach (var ev in dhip.ReadEventStreamAsync(sub, cts.Token))
                {
                    events.Add(ev);
                    if (events.Count == 3) break;
                }

                await dhip.DetachEventsAsync(sub);
                await serverTask;

                Assert.Equal(3, events.Count);
                Assert.Equal("VideoMotion", events[0].Code);
                Assert.Equal("Start", events[0].Action);
                Assert.Equal(0, events[0].Index);
                Assert.Equal("Gate", events[0].Data.Value.GetProperty("RegionName").GetString());

                Assert.Equal("CrossLineDetection", events[1].Code);
                Assert.Equal("Pulse", events[1].Action);
                Assert.Equal(2, events[1].Index);

                Assert.Equal("VideoMotion", events[2].Code);
                Assert.Equal("Stop", events[2].Action);
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
