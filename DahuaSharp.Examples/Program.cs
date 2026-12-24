using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp;
using DahuaSharp.Auth;
using DahuaSharp.Client;
using DahuaSharp.Device;
using DahuaSharp.Dhip;
using DahuaSharp.Events;
using DahuaSharp.Media;
using DahuaSharp.Protocol;
using DahuaSharp.Ptz;
using DahuaSharp.Recordings;
using DahuaSharp.Streaming;

namespace DahuaSharp.Examples
{
    /// <summary>
    /// Complete walkthrough demonstrating every feature in DahuaSharp:
    ///   1. Modern async DVR-IP session (port 37777) with V4 challenge-response auth & keep-alive
    ///   2. System info, channel titles, clock and device control
    ///   3. Async JPEG snapshot over port 37777
    ///   4. Live DHAV streaming (0xf1 + 0x11) and H.264/H.265 + audio demuxing
    ///   5. Binary PTZ control (0x12)
    ///   6. Binary recording search (0xa5) and download/playback (0xc2)
    ///   7. DHIP JSON-RPC over TCP 37777 (config, recordings, real-time events)
    ///   8. Offline .dav demuxing and legacy clients (DvrClient / HttpDvrClient)
    ///
    /// Usage:
    ///   dotnet run --project DahuaSharp.Examples -- &lt;host&gt; &lt;user&gt; &lt;password&gt; [port=37777] [channel=0]
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            string host = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("DAHUA_HOST");
            string user = args.Length > 1 ? args[1] : Environment.GetEnvironmentVariable("DAHUA_USER") ?? "admin";
            string pass = args.Length > 2 ? args[2] : Environment.GetEnvironmentVariable("DAHUA_PASS") ?? string.Empty;
            int port = args.Length > 3 && int.TryParse(args[3], out int p) ? p : 37777;
            byte channel = args.Length > 4 && byte.TryParse(args[4], out byte ch) ? ch : (byte)0;

            if (string.IsNullOrWhiteSpace(host))
            {
                Console.WriteLine("Usage: DahuaSharp.Examples <host> <user> <password> [port=37777] [channel=0]");
                Console.WriteLine("Or set environment variables: DAHUA_HOST, DAHUA_USER, DAHUA_PASS.");
                return 0;
            }

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

            await RunDvripExamplesAsync(host, port, user, pass, channel, cts.Token);
            await RunDhipExamplesAsync(host, port, user, pass, channel, cts.Token);
            await RunOfflineUtilitiesExampleAsync(cts.Token);

            return 0;
        }

        private static async Task RunDvripExamplesAsync(
            string host, int port, string user, string pass, byte channel, CancellationToken ct)
        {
            Console.WriteLine("=== 1. DVR-IP Session & Authentication (Port 37777) ===");
            await using var session = await DvripSession.ConnectAsync(host, port, TimeSpan.FromSeconds(10), ct);
            DvripLoginResult login = await session.LoginAsync(user, pass, DvripLoginMode.Auto, ct);

            Console.WriteLine($"Logged in! LoginId={login.LoginId}, Channels={login.ChannelCount}, MAC={login.MacAddress}");

            // Keep-alive (0xa1 / 0xb1)
            DvripKeepAliveResult keepAlive = await session.KeepAliveAsync(ct);
            Console.WriteLine($"KeepAlive OK (LoginId={keepAlive.LoginId}, Flags=0x{keepAlive.StatusFlags:X2})");

            Console.WriteLine("\n=== 2. Device Info, Channels & Clock (0xa4, 0xa8, 0xc6, 0x24, 0x60, 0xf6) ===");
            string model = await session.GetDeviceTypeViaJsonRpcAsync(ct);
            string serial = await session.GetSerialNumberAsync(ct);
            string version = await session.GetSoftwareVersionAsync(ct);
            DvripVersionInfo buildInfo = await session.GetVersionInfoAsync(ct);
            var capabilities = await session.GetCapabilitiesAsync(ct);
            DateTime dvrClock = await session.GetTimeAsync(ct);

            Console.WriteLine($"Model    : {model}");
            Console.WriteLine($"Serial   : {serial}");
            Console.WriteLine($"Version  : {version} (Build: {buildInfo.BuildDate:yyyy-MM-dd})");
            Console.WriteLine($"Clock    : {dvrClock:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"Caps     : {string.Join(", ", capabilities.Select(c => $"{c.Name} v{c.Version}"))}");

            string[] titles = await session.GetChannelTitlesAsync(ct);
            for (int i = 0; i < titles.Length; i++)
            {
                Console.WriteLine($"  Channel {i}: {titles[i]}");
            }

            // Optional write operations (commented to avoid mutating live DVR state unexpectedly):
            // await session.SetChannelTitlesAsync(new[] { "Front Door", "Garage" }, ct);
            // await session.SetTimeAsync(DateTime.Now, ct);
            // await session.RebootAsync(ct);

            Console.WriteLine("\n=== 3. Async Snapshot (0x11 -> 0xbc) ===");
            try
            {
                byte[] jpg = await session.GetSnapshotAsync(channel, ct);
                string snapPath = $"snapshot_ch{channel}.jpg";
                await File.WriteAllBytesAsync(snapPath, jpg, ct);
                Console.WriteLine($"Saved {jpg.Length:N0} bytes -> {snapPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Snapshot skipped/failed: {ex.Message}");
            }

            Console.WriteLine("\n=== 4. Live DHAV Streaming & Demuxing (0xf1 + 0x11 -> 0xbc) ===");
            try
            {
                using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                streamCts.CancelAfter(TimeSpan.FromSeconds(5));

                await using var live = await session.OpenLiveStreamAsync(channel, DvripStreamType.SubStream1, cancellationToken: streamCts.Token);
                await using var videoFile = File.Create($"live_ch{channel}.h264");
                await using var audioFile = File.Create($"live_ch{channel}.raw");
                await using var davFile = File.Create($"live_ch{channel}.dav");

                var demuxer = new DhavDemuxer(videoFile, audioFile, davFile, waitForKeyFrame: true);
                try
                {
                    await foreach (DhavFrame frame in live.ReadDhavFramesAsync(retainRawFrame: true, cancellationToken: streamCts.Token))
                    {
                        if (frame.IsKeyFrame && demuxer.Stats.KeyFrames == 0)
                        {
                            Console.WriteLine($"First keyframe: {frame.VideoCodec} {frame.Width}x{frame.Height} @ {frame.FrameRate}fps");
                        }
                        await demuxer.ProcessFrameAsync(frame, streamCts.Token);
                    }
                }
                catch (OperationCanceledException) { }

                await live.StopAsync(CancellationToken.None);
                Console.WriteLine($"Captured {demuxer.Stats.VideoFrames} video frames ({demuxer.Stats.VideoBytes:N0} B), {demuxer.Stats.AudioFrames} audio frames.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Live stream skipped/failed: {ex.Message}");
            }

            Console.WriteLine("\n=== 5. Binary PTZ Control (0x12) ===");
            // Uncomment on a PTZ-enabled channel:
            // await session.StartPtzMoveAsync(channel, DvripPtzCommand.Right, speed: 4, ct);
            // await Task.Delay(400, ct);
            // await session.StopPtzMoveAsync(channel, DvripPtzCommand.Right, speed: 4, ct);
            // await session.GotoPresetAsync(channel, presetIndex: 1, ct);
            Console.WriteLine("PTZ helpers ready (StartPtzMoveAsync / StopPtzMoveAsync / GotoPresetAsync / SetPresetAsync / ClearPresetAsync).");

            Console.WriteLine("\n=== 6. Recording Search (0xf6 mediaFileFind / 0xa5) & Download (0xc2) ===");
            try
            {
                DateTime from = DateTime.Today;
                DateTime to = DateTime.Now;
                var records = await session.FindRecordingsViaJsonRpcAsync(new DahuaRecordQuery
                {
                    Channel = channel,
                    StartTime = from,
                    EndTime = to
                }, pageSize: 50, cancellationToken: ct);
                Console.WriteLine($"Found {records.Count} recording segment(s) today on ch{channel}.");

                if (records.Count > 0)
                {
                    var first = records[0];
                    Console.WriteLine($"  First: {first.StartTime:HH:mm:ss}..{first.EndTime:HH:mm:ss} ({first.LengthBytes:N0} B) {first.FilePath}");

                    // Example download of first 15 seconds:
                    // await using var recOut = File.Create($"rec_ch{channel}.dav");
                    // var progress = new Progress<long>(b => Console.Write($"\rDownloaded {b:N0} B"));
                    // await session.DownloadRecordingAsync(channel, first.StartTime, first.StartTime.AddSeconds(15), recOut, progress, cancellationToken: ct);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Recordings query skipped/failed: {ex.Message}");
            }

            await session.LogoutAsync(ct);
            Console.WriteLine("DVR-IP session logged out cleanly.");
        }

        private static async Task RunDhipExamplesAsync(
            string host, int port, string user, string pass, byte channel, CancellationToken ct)
        {
            Console.WriteLine("\n=== 7. DHIP JSON-RPC over TCP 37777 ===");
            try
            {
                using var dhipCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dhipCts.CancelAfter(TimeSpan.FromSeconds(10));

                await using var dhip = await DhipClient.ConnectAsync(host, port, TimeSpan.FromSeconds(5), cancellationToken: dhipCts.Token);
                await dhip.LoginAsync(user, pass, cancellationToken: dhipCts.Token);

                Console.WriteLine($"DHIP SessionId : {dhip.SessionId}");
                Console.WriteLine($"Serial         : {await dhip.GetSerialNoAsync(dhipCts.Token)}");
                Console.WriteLine($"DeviceType     : {await dhip.GetDeviceTypeAsync(dhipCts.Token)}");

                // Read any of the 105 firmware config tables via configManager.getConfig
                var channelTitleConfig = await dhip.GetConfigAsync("ChannelTitle", cancellationToken: dhipCts.Token);
                Console.WriteLine($"ChannelTitle JSON length: {channelTitleConfig?.GetRawText().Length ?? 0} chars");

                // Paginated recording search via mediaFileFind.*
                var recs = await dhip.FindRecordingsAsync(new DahuaRecordQuery
                {
                    Channel = channel,
                    StartTime = DateTime.Today,
                    EndTime = DateTime.Now
                }, pageSize: 20, cancellationToken: dhipCts.Token);
                Console.WriteLine($"DHIP mediaFileFind found {recs.Count} file(s).");

                // Real-time event subscription (eventManager.attach -> client.notifyEventStream)
                DhipEventSubscription sub = await dhip.AttachEventsAsync(new[] { "VideoMotion", "VideoLoss" }, dhipCts.Token);
                Console.WriteLine($"Attached to events (SID={sub.SubscriptionId}), listening for 3s...");
                try
                {
                    using var evCts = CancellationTokenSource.CreateLinkedTokenSource(dhipCts.Token);
                    evCts.CancelAfter(TimeSpan.FromSeconds(3));
                    await foreach (DahuaEvent ev in dhip.ReadEventStreamAsync(sub, evCts.Token))
                    {
                        Console.WriteLine($"  Event: Code={ev.Code} Action={ev.Action} Index={ev.Index}");
                    }
                }
                catch (OperationCanceledException) { }

                await dhip.DetachEventsAsync(sub, CancellationToken.None);
                await dhip.LogoutAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"DHIP skipped/not enabled on this device: {ex.Message}");
            }
        }

        private static async Task RunOfflineUtilitiesExampleAsync(CancellationToken ct)
        {
            Console.WriteLine("\n=== 8. Offline Utilities (DahuaTimeCodec, PasswordHasher, DHAV Demuxer) ===");

            uint packed = DahuaTimeCodec.Encode(new DateTime(2026, 12, 24, 11, 0, 0));
            Console.WriteLine($"Packed DH_TIME: 0x{packed:X8} -> {DahuaTimeCodec.Decode(packed):yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"OldDigest(\"admin\") = {DahuaPasswordHasher.ComputeOldDigest("admin")}");

            // Build and demux an in-memory synthetic DHAV stream
            byte[] sampleFrame = DhavFrame.BuildFrameBytes(
                DhavFrameType.VideoIFrame,
                channel: 0,
                sequence: 1,
                timestamp: DateTime.Now,
                timestampMs: 0,
                payload: new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0x88, 0x84 },
                extendedHeader: new byte[] { 0x80, 0x02, 160, 90, 0x81, 0x02, 25, 0x00 });

            using var input = new MemoryStream(sampleFrame);
            using var videoOut = new MemoryStream();
            var demuxer = new DhavDemuxer(videoOut, waitForKeyFrame: true);
            var stats = await demuxer.DemuxAsync(input, cancellationToken: ct);
            Console.WriteLine($"Offline DHAV demux: {stats.VideoFrames} frame(s), {stats.VideoBytes} video bytes.");

            // Legacy clients remain available:
            // using var legacy = new DvrClient("192.168.13.37");
            // using var http = new HttpDvrClient("192.168.13.37", 80, "admin", "admin");
        }
    }
}
