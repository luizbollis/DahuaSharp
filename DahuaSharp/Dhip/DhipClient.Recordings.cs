using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Recordings;

namespace DahuaSharp.Dhip
{
    public sealed partial class DhipClient
    {
        private const string DahuaDateTimeFormat = "yyyy-MM-dd HH:mm:ss";

        /// <summary>
        /// Searches recorded files over DHIP using mediaFileFind.factory.create / findFile / findNextFile / close / destroy
        /// (verified against firmware web/app/jsCore/RPC.js).
        /// </summary>
        public async Task<IReadOnlyList<DahuaRecordingInfo>> FindRecordingsAsync(
            DahuaRecordQuery query,
            int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize));
            if (query.EndTime < query.StartTime)
            {
                throw new ArgumentException("EndTime must be greater than or equal to StartTime.", nameof(query));
            }
            ThrowIfDisposed();

            var createResp = await SendRawAsync("mediaFileFind.factory.create", null, null, cancellationToken)
                .ConfigureAwait(false);
            uint finderObj = ExtractResultUInt32(createResp, "mediaFileFind.factory.create");

            var results = new List<DahuaRecordingInfo>();
            try
            {
                var condition = new Dictionary<string, object>
                {
                    ["Channel"] = query.Channel,
                    ["StartTime"] = query.StartTime.ToString(DahuaDateTimeFormat, CultureInfo.InvariantCulture),
                    ["EndTime"] = query.EndTime.ToString(DahuaDateTimeFormat, CultureInfo.InvariantCulture)
                };

                if (!string.IsNullOrWhiteSpace(query.VideoStream))
                {
                    condition["VideoStream"] = query.VideoStream;
                }
                if (query.Types != null && query.Types.Length > 0)
                {
                    condition["Types"] = query.Types;
                }
                if (query.Flags != null && query.Flags.Length > 0)
                {
                    condition["Flags"] = query.Flags;
                }
                if (query.Events != null && query.Events.Length > 0)
                {
                    condition["Events"] = query.Events;
                }

                await InvokeAsync(
                    "mediaFileFind.findFile",
                    new Dictionary<string, object> { ["condition"] = condition },
                    objectId: finderObj,
                    cancellationToken).ConfigureAwait(false);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var pageResp = await InvokeAsync(
                        "mediaFileFind.findNextFile",
                        new Dictionary<string, object> { ["count"] = pageSize },
                        objectId: finderObj,
                        cancellationToken).ConfigureAwait(false);

                    int found = 0;
                    if (pageResp.Params.HasValue && pageResp.Params.Value.ValueKind == JsonValueKind.Object)
                    {
                        var p = pageResp.Params.Value;
                        if (p.TryGetProperty("found", out JsonElement foundEl) && foundEl.TryGetInt32(out int f))
                        {
                            found = f;
                        }

                        if (p.TryGetProperty("infos", out JsonElement infosEl) && infosEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in infosEl.EnumerateArray())
                            {
                                results.Add(ParseDhipRecordingInfo(item));
                            }
                        }
                    }

                    if (found < pageSize)
                    {
                        break;
                    }
                }
            }
            finally
            {
                try
                {
                    await SendRawAsync("mediaFileFind.close", null, finderObj, CancellationToken.None).ConfigureAwait(false);
                }
                catch { }

                try
                {
                    await SendRawAsync("mediaFileFind.destroy", null, finderObj, CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }

            return results;
        }

        private static DahuaRecordingInfo ParseDhipRecordingInfo(JsonElement item)
        {
            int channel = item.TryGetProperty("Channel", out var chEl) && chEl.TryGetInt32(out int ch) ? ch : 0;
            long length = item.TryGetProperty("Length", out var lenEl) && lenEl.TryGetInt64(out long l) ? l : 0;
            int driveNo = item.TryGetProperty("DriveNo", out var dnEl) && dnEl.TryGetInt32(out int dn) ? dn : 0;
            int cluster = item.TryGetProperty("Cluster", out var clEl) && clEl.TryGetInt32(out int cl) ? cl : 0;
            int partition = item.TryGetProperty("Partition", out var ptEl) && ptEl.TryGetInt32(out int pt) ? pt : 0;

            string filePath = item.TryGetProperty("FilePath", out var fpEl) ? fpEl.GetString() : null;
            string fileType = item.TryGetProperty("Type", out var ftEl) ? ftEl.GetString() : null;
            string videoStream = item.TryGetProperty("VideoStream", out var vsEl) ? vsEl.GetString() : null;

            DateTime start = ParseDateTime(item, "StartTime");
            DateTime end = ParseDateTime(item, "EndTime");

            return new DahuaRecordingInfo
            {
                Channel = channel,
                StartTime = start,
                EndTime = end,
                LengthBytes = length,
                FilePath = filePath,
                FileType = fileType,
                VideoStream = videoStream,
                DriveNo = driveNo,
                Cluster = cluster,
                Partition = partition,
                Flags = ParseStringArray(item, "Flags"),
                Events = ParseStringArray(item, "Events")
            };
        }

        private static DateTime ParseDateTime(JsonElement obj, string propName)
        {
            if (obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String)
            {
                string raw = el.GetString();
                if (DateTime.TryParseExact(raw, DahuaDateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed) ||
                    DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                {
                    return parsed;
                }
            }
            return default;
        }

        private static string[] ParseStringArray(JsonElement obj, string propName)
        {
            if (!obj.TryGetProperty(propName, out var el) || el.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    list.Add(item.GetString());
                }
            }
            return list.ToArray();
        }
    }
}
