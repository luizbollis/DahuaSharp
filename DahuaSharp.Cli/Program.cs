using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Client;
using DahuaSharp.Dhip;
using DahuaSharp.Media;
using DahuaSharp.Ptz;
using DahuaSharp.Recordings;

namespace DahuaSharp.Cli
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            CliOptions opts;
            try
            {
                opts = CliOptions.Parse(args);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Argument error: {ex.Message}");
                return 2;
            }

            if (opts.ShowHelp)
            {
                PrintUsage();
                return 0;
            }

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            if (opts.DurationSeconds.HasValue && opts.DurationSeconds.Value > 0)
            {
                cts.CancelAfter(TimeSpan.FromSeconds(opts.DurationSeconds.Value));
            }

            try
            {
                return await ExecuteAsync(opts, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Operation stopped.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 1;
            }
        }

        public static async Task<int> ExecuteAsync(CliOptions opts, CancellationToken ct)
        {
            switch (opts.Command)
            {
                case "demux":
                    return await RunDemuxAsync(opts, ct).ConfigureAwait(false);
                case "info":
                    return await RunInfoAsync(opts, ct).ConfigureAwait(false);
                case "channels":
                    return await RunChannelsAsync(opts, ct).ConfigureAwait(false);
                case "snapshot":
                    return await RunSnapshotAsync(opts, ct).ConfigureAwait(false);
                case "stream":
                    return await RunStreamAsync(opts, ct).ConfigureAwait(false);
                case "ptz":
                    return await RunPtzAsync(opts, ct).ConfigureAwait(false);
                case "events":
                    return await RunEventsAsync(opts, ct).ConfigureAwait(false);
                case "records":
                    return await RunRecordsAsync(opts, ct).ConfigureAwait(false);
                case "download":
                    return await RunDownloadAsync(opts, ct).ConfigureAwait(false);
                default:
                    Console.Error.WriteLine($"Unknown command '{opts.Command}'.");
                    PrintUsage();
                    return 2;
            }
        }

        private static async Task<int> RunDemuxAsync(CliOptions opts, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(opts.InputPath))
            {
                throw new ArgumentException("demux requires --in <file.dav>.");
            }

            await using var input = File.OpenRead(opts.InputPath);
            await using FileStream videoOut = !string.IsNullOrWhiteSpace(opts.OutputPath) ? File.Create(opts.OutputPath) : null;
            await using FileStream audioOut = !string.IsNullOrWhiteSpace(opts.AudioOutputPath) ? File.Create(opts.AudioOutputPath) : null;
            await using FileStream davOut = !string.IsNullOrWhiteSpace(opts.DavOutputPath) ? File.Create(opts.DavOutputPath) : null;

            var demuxer = new DhavDemuxer(videoOut, audioOut, davOut, opts.WaitForKeyFrame);
            var stats = await demuxer.DemuxAsync(input, cancellationToken: ct).ConfigureAwait(false);

            Console.WriteLine(
                $"Demux complete: videoFrames={stats.VideoFrames} (keyFrames={stats.KeyFrames}, skipped={stats.SkippedVideoFramesBeforeKeyFrame}), " +
                $"audioFrames={stats.AudioFrames}, videoBytes={stats.VideoBytes}, audioBytes={stats.AudioBytes}, resyncs={stats.ResyncEvents}");
            return 0;
        }

        private static async Task<int> RunInfoAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            if (opts.UseDhip)
            {
                await using var dhip = await DhipClient.ConnectAsync(opts.Host, opts.Port, cancellationToken: ct).ConfigureAwait(false);
                await dhip.LoginAsync(opts.User, opts.Password, cancellationToken: ct).ConfigureAwait(false);
                Console.WriteLine($"SessionId : {dhip.SessionId}");
                Console.WriteLine($"Serial    : {await dhip.GetSerialNoAsync(ct).ConfigureAwait(false)}");
                Console.WriteLine($"DeviceType: {await dhip.GetDeviceTypeAsync(ct).ConfigureAwait(false)}");
                await dhip.LogoutAsync(ct).ConfigureAwait(false);
                return 0;
            }

            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);
            Console.WriteLine($"LoginId   : {session.LoginId}");
            Console.WriteLine($"Channels  : {session.SessionInfo.ChannelCount}");
            if (!string.IsNullOrEmpty(session.SessionInfo.MacAddress))
            {
                Console.WriteLine($"MAC       : {session.SessionInfo.MacAddress}");
            }
            try
            {
                string model = await session.GetDeviceTypeViaJsonRpcAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(model)) Console.WriteLine($"Model     : {model}");
            }
            catch { }
            Console.WriteLine($"Serial    : {await session.GetSerialNumberAsync(ct).ConfigureAwait(false)}");
            Console.WriteLine($"Software  : {await session.GetSoftwareVersionAsync(ct).ConfigureAwait(false)}");
            Console.WriteLine($"Clock     : {await session.GetTimeAsync(ct).ConfigureAwait(false):yyyy-MM-dd HH:mm:ss}");
            var caps = await session.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            Console.WriteLine($"Caps ({caps.Count}) : {string.Join(", ", System.Linq.Enumerable.Select(caps, c => c.Name))}");
            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunChannelsAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);

            if (opts.SetTitles != null && opts.SetTitles.Length > 0)
            {
                await session.SetChannelTitlesAsync(opts.SetTitles, ct).ConfigureAwait(false);
                Console.WriteLine($"Updated {opts.SetTitles.Length} channel title(s).");
            }
            else
            {
                string[] titles = await session.GetChannelTitlesAsync(ct).ConfigureAwait(false);
                for (int i = 0; i < titles.Length; i++)
                {
                    Console.WriteLine($"[{i}] {titles[i]}");
                }
            }

            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunSnapshotAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            string outFile = string.IsNullOrWhiteSpace(opts.OutputPath) ? $"ch{opts.Channel}.jpg" : opts.OutputPath;

            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);
            byte[] jpg = await session.GetSnapshotAsync(opts.Channel, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(outFile, jpg, ct).ConfigureAwait(false);
            Console.WriteLine($"Saved snapshot ({jpg.Length} bytes) -> {outFile}");
            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunStreamAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);
            await using var live = await session.OpenLiveStreamAsync(opts.Channel, opts.StreamType, cancellationToken: ct).ConfigureAwait(false);

            await using FileStream videoOut = !string.IsNullOrWhiteSpace(opts.OutputPath) ? File.Create(opts.OutputPath) : null;
            await using FileStream audioOut = !string.IsNullOrWhiteSpace(opts.AudioOutputPath) ? File.Create(opts.AudioOutputPath) : null;
            await using FileStream davOut = !string.IsNullOrWhiteSpace(opts.DavOutputPath) ? File.Create(opts.DavOutputPath) : null;

            var demuxer = new DhavDemuxer(videoOut, audioOut, davOut, opts.WaitForKeyFrame);
            try
            {
                await foreach (var frame in live.ReadDhavFramesAsync(retainRawFrame: davOut != null, cancellationToken: ct).ConfigureAwait(false))
                {
                    await demuxer.ProcessFrameAsync(frame, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on --seconds or Ctrl+C
            }

            await live.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await session.LogoutAsync(CancellationToken.None).ConfigureAwait(false);

            var s = demuxer.Stats;
            Console.WriteLine(
                $"Stream finished: videoFrames={s.VideoFrames} (keyFrames={s.KeyFrames}), audioFrames={s.AudioFrames}, " +
                $"videoBytes={s.VideoBytes}, audioBytes={s.AudioBytes}");
            return 0;
        }

        private static async Task<int> RunPtzAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);

            if (opts.PtzCommand == DvripPtzCommand.GotoPreset)
            {
                await session.GotoPresetAsync(opts.Channel, opts.PresetIndex, ct).ConfigureAwait(false);
                Console.WriteLine($"PTZ ch{opts.Channel}: GotoPreset #{opts.PresetIndex}");
            }
            else if (opts.PtzCommand == DvripPtzCommand.SetPreset)
            {
                await session.SetPresetAsync(opts.Channel, opts.PresetIndex, ct).ConfigureAwait(false);
                Console.WriteLine($"PTZ ch{opts.Channel}: SetPreset #{opts.PresetIndex}");
            }
            else if (opts.PtzCommand == DvripPtzCommand.ClearPreset)
            {
                await session.ClearPresetAsync(opts.Channel, opts.PresetIndex, ct).ConfigureAwait(false);
                Console.WriteLine($"PTZ ch{opts.Channel}: ClearPreset #{opts.PresetIndex}");
            }
            else
            {
                await session.StartPtzMoveAsync(opts.Channel, opts.PtzCommand, opts.PtzSpeed, ct).ConfigureAwait(false);
                await Task.Delay(Math.Max(50, opts.PtzDurationMs), ct).ConfigureAwait(false);
                await session.StopPtzMoveAsync(opts.Channel, opts.PtzCommand, opts.PtzSpeed, ct).ConfigureAwait(false);
                Console.WriteLine($"PTZ ch{opts.Channel}: {opts.PtzCommand} (speed={opts.PtzSpeed}, {opts.PtzDurationMs}ms)");
            }

            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunEventsAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            await using var dhip = await DhipClient.ConnectAsync(opts.Host, opts.Port, cancellationToken: ct).ConfigureAwait(false);
            await dhip.LoginAsync(opts.User, opts.Password, cancellationToken: ct).ConfigureAwait(false);

            var sub = await dhip.AttachEventsAsync(opts.EventCodes, ct).ConfigureAwait(false);
            Console.WriteLine($"Subscribed (SID={sub.SubscriptionId}) to [{string.Join(", ", sub.Codes)}]. Press Ctrl+C to stop.");

            try
            {
                await foreach (var ev in dhip.ReadEventStreamAsync(sub, ct).ConfigureAwait(false))
                {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Code={ev.Code} Action={ev.Action} Index={ev.Index}");
                }
            }
            catch (OperationCanceledException)
            {
            }

            await dhip.DetachEventsAsync(sub, CancellationToken.None).ConfigureAwait(false);
            await dhip.LogoutAsync(CancellationToken.None).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunRecordsAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            DateTime from = opts.From ?? DateTime.Today;
            DateTime to = opts.To ?? DateTime.Now;

            if (opts.UseDhip)
            {
                await using var dhip = await DhipClient.ConnectAsync(opts.Host, opts.Port, cancellationToken: ct).ConfigureAwait(false);
                await dhip.LoginAsync(opts.User, opts.Password, cancellationToken: ct).ConfigureAwait(false);
                var list = await dhip.FindRecordingsAsync(new DahuaRecordQuery
                {
                    Channel = opts.Channel,
                    StartTime = from,
                    EndTime = to
                }, cancellationToken: ct).ConfigureAwait(false);

                foreach (var r in list)
                {
                    Console.WriteLine($"ch{r.Channel} {r.StartTime:yyyy-MM-dd HH:mm:ss}..{r.EndTime:HH:mm:ss} {r.LengthBytes}B {r.FilePath}");
                }
                await dhip.LogoutAsync(ct).ConfigureAwait(false);
                return 0;
            }

            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);
            var recs = await session.FindRecordingsViaJsonRpcAsync(new DahuaRecordQuery
            {
                Channel = opts.Channel,
                StartTime = from,
                EndTime = to
            }, cancellationToken: ct).ConfigureAwait(false);
            Console.WriteLine($"Found {recs.Count} recording(s) on ch{opts.Channel}:");
            foreach (var r in recs)
            {
                Console.WriteLine($"  ch{r.Channel} {r.StartTime:yyyy-MM-dd HH:mm:ss}..{r.EndTime:HH:mm:ss} {r.LengthBytes:N0}B {r.FilePath}");
            }
            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<int> RunDownloadAsync(CliOptions opts, CancellationToken ct)
        {
            RequireHost(opts);
            DateTime from = opts.From ?? throw new ArgumentException("download requires --from \"yyyy-MM-dd HH:mm:ss\".");
            DateTime to = opts.To ?? throw new ArgumentException("download requires --to \"yyyy-MM-dd HH:mm:ss\".");
            string outFile = string.IsNullOrWhiteSpace(opts.OutputPath) ? $"ch{opts.Channel}_{from:yyyyMMdd_HHmmss}.dav" : opts.OutputPath;

            await using var session = await ConnectAndLoginDvripAsync(opts, ct).ConfigureAwait(false);
            await using var fs = File.Create(outFile);
            var progress = new Progress<long>(bytes => Console.Write($"\rDownloaded {bytes:N0} bytes..."));

            long total = await session.DownloadRecordingAsync(opts.Channel, from, to, fs, progress, cancellationToken: ct).ConfigureAwait(false);
            Console.WriteLine($"\nSaved {total:N0} bytes -> {outFile}");
            await session.LogoutAsync(ct).ConfigureAwait(false);
            return 0;
        }

        private static async Task<DvripSession> ConnectAndLoginDvripAsync(CliOptions opts, CancellationToken ct)
        {
            var session = await DvripSession.ConnectAsync(opts.Host, opts.Port, cancellationToken: ct).ConfigureAwait(false);
            await session.LoginAsync(opts.User, opts.Password, opts.LoginMode, ct).ConfigureAwait(false);
            return session;
        }

        private static void RequireHost(CliOptions opts)
        {
            if (string.IsNullOrWhiteSpace(opts.Host))
            {
                throw new ArgumentException($"Command '{opts.Command}' requires --host <ip>.");
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("DahuaSharp.Cli — DVR-IP / DHIP / DHAV command-line utility (port 37777)");
            Console.WriteLine();
            Console.WriteLine("Commands:");
            Console.WriteLine("  info      --host <ip> --user <u> --pass <p> [--port 37777] [--dhip]");
            Console.WriteLine("  channels  --host <ip> --user <u> --pass <p> [--set \"Cam1,Cam2\"]");
            Console.WriteLine("  snapshot  --host <ip> --user <u> --pass <p> [--channel 0] [--out snap.jpg]");
            Console.WriteLine("  stream    --host <ip> --user <u> --pass <p> [--channel 0] [--substream 0|1] [--seconds 10] [--out v.h264] [--dav r.dav] [--audio a.raw]");
            Console.WriteLine("  ptz       --host <ip> --user <u> --pass <p> [--channel 0] --cmd Up|Down|Left|Right|ZoomTele|GotoPreset [--speed 4] [--preset 1]");
            Console.WriteLine("  events    --host <ip> --user <u> --pass <p> [--codes All|VideoMotion,VideoLoss] [--seconds 30]");
            Console.WriteLine("  records   --host <ip> --user <u> --pass <p> [--channel 0] [--from \"yyyy-MM-dd HH:mm:ss\"] [--to \"yyyy-MM-dd HH:mm:ss\"] [--dhip]");
            Console.WriteLine("  download  --host <ip> --user <u> --pass <p> --channel 0 --from \"...\" --to \"...\" [--out rec.dav]");
            Console.WriteLine("  demux     --in <file.dav> [--out video.h264] [--audio audio.raw] [--no-wait-keyframe]");
        }
    }
}
