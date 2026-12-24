using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Dhip;
using DahuaSharp.Protocol;
using DahuaSharp.Recordings;

namespace DahuaSharp.Client
{
    public sealed partial class DvripSession
    {
        private int _nextF6RequestId;

        /// <summary>
        /// Invokes a JSON-RPC method over the authenticated DVR-IP session using opcode 0xf6
        /// (verified live on Intelbras MHDX 1116 V4.000.00IB000.0).
        /// </summary>
        public async Task<DhipResponse> InvokeJsonRpcAsync(
            string method,
            object parameters = null,
            uint? objectId = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("Method cannot be empty.", nameof(method));
            ThrowIfDisposed();

            var response = await SendRawJsonRpcAsync(method, parameters, objectId, cancellationToken).ConfigureAwait(false);
            if (!response.Result)
            {
                throw new DhipException(
                    method,
                    response.Error?.Code ?? -1,
                    response.Error?.Message ?? "0xf6 JSON-RPC call returned result=false.");
            }

            return response;
        }

        public async Task<string> GetDeviceTypeViaJsonRpcAsync(CancellationToken cancellationToken = default)
        {
            var resp = await InvokeJsonRpcAsync("magicBox.getDeviceType", cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return resp.TryGetParamString("type", out string type) ? type : string.Empty;
        }

        /// <summary>
        /// Searches recorded segments via 0xf6 JSON-RPC (mediaFileFind.factory.create / findFile / findNextFile / close / destroy).
        /// Works natively on Dahua/Intelbras XVR/MHDX V4.x over port 37777.
        /// </summary>
        public async Task<IReadOnlyList<DahuaRecordingInfo>> FindRecordingsViaJsonRpcAsync(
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

            var createResp = await SendRawJsonRpcAsync("mediaFileFind.factory.create", null, null, cancellationToken)
                .ConfigureAwait(false);

            uint finderObj;
            using (var doc = JsonDocument.Parse(createResp.RawJson))
            {
                if (!doc.RootElement.TryGetProperty("result", out var resEl) ||
                    resEl.ValueKind != JsonValueKind.Number ||
                    !resEl.TryGetUInt32(out finderObj) ||
                    finderObj == 0)
                {
                    throw new DhipException("mediaFileFind.factory.create", createResp.Error?.Code ?? -1,
                        createResp.Error?.Message ?? "Failed to create mediaFileFind instance.");
                }
            }

            var results = new List<DahuaRecordingInfo>();
            try
            {
                const string fmt = "yyyy-MM-dd HH:mm:ss";
                var condition = new Dictionary<string, object>
                {
                    ["Channel"] = query.Channel,
                    ["StartTime"] = query.StartTime.ToString(fmt, CultureInfo.InvariantCulture),
                    ["EndTime"] = query.EndTime.ToString(fmt, CultureInfo.InvariantCulture)
                };
                if (!string.IsNullOrWhiteSpace(query.VideoStream)) condition["VideoStream"] = query.VideoStream;
                if (query.Types != null && query.Types.Length > 0) condition["Types"] = query.Types;
                if (query.Flags != null && query.Flags.Length > 0) condition["Flags"] = query.Flags;
                if (query.Events != null && query.Events.Length > 0) condition["Events"] = query.Events;

                await InvokeJsonRpcAsync(
                    "mediaFileFind.findFile",
                    new Dictionary<string, object> { ["condition"] = condition },
                    objectId: finderObj,
                    cancellationToken).ConfigureAwait(false);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var pageResp = await InvokeJsonRpcAsync(
                        "mediaFileFind.findNextFile",
                        new Dictionary<string, object> { ["count"] = pageSize },
                        objectId: finderObj,
                        cancellationToken).ConfigureAwait(false);

                    int found = 0;
                    if (pageResp.Params.HasValue && pageResp.Params.Value.ValueKind == JsonValueKind.Object)
                    {
                        var p = pageResp.Params.Value;
                        if (p.TryGetProperty("found", out var foundEl) && foundEl.TryGetInt32(out int f)) found = f;

                        if (p.TryGetProperty("infos", out var infosEl) && infosEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in infosEl.EnumerateArray())
                            {
                                results.Add(ParseRecordingItem(item));
                            }
                        }
                    }

                    if (found < pageSize) break;
                }
            }
            finally
            {
                try { await SendRawJsonRpcAsync("mediaFileFind.close", null, finderObj, CancellationToken.None).ConfigureAwait(false); } catch { }
                try { await SendRawJsonRpcAsync("mediaFileFind.destroy", null, finderObj, CancellationToken.None).ConfigureAwait(false); } catch { }
            }

            return results;
        }

        private async Task<DhipResponse> SendRawJsonRpcAsync(
            string method,
            object parameters,
            uint? objectId,
            CancellationToken cancellationToken)
        {
            uint reqId = (uint)Interlocked.Increment(ref _nextF6RequestId);
            uint session = unchecked((uint)LoginId);

            var body = new Dictionary<string, object>
            {
                ["id"] = reqId,
                ["method"] = method,
                ["params"] = parameters,
                ["session"] = session
            };
            if (objectId.HasValue)
            {
                body["object"] = objectId.Value;
            }

            string json = JsonSerializer.Serialize(body) + "\n\0";
            var pkt = new DhipPacket(session, reqId, json);
            DvripFrame f6Request = pkt.ToDvripF6Frame();

            DvripFrame f6Response = await Transport.SendAndReceiveAsync(f6Request, cancellationToken).ConfigureAwait(false);
            var parsedPacket = DhipPacket.FromDvripF6Frame(f6Response);
            return DhipResponse.Parse(parsedPacket);
        }

        private static DahuaRecordingInfo ParseRecordingItem(JsonElement item)
        {
            const string fmt = "yyyy-MM-dd HH:mm:ss";
            int channel = item.TryGetProperty("Channel", out var chEl) && chEl.TryGetInt32(out int ch) ? ch : 0;
            long length = item.TryGetProperty("Length", out var lenEl) && lenEl.TryGetInt64(out long l) ? l : 0;
            int driveNo = item.TryGetProperty("DriveNo", out var dnEl) && dnEl.TryGetInt32(out int dn) ? dn : 0;
            int cluster = item.TryGetProperty("Cluster", out var clEl) && clEl.TryGetInt32(out int cl) ? cl : 0;
            int partition = item.TryGetProperty("Partition", out var ptEl) && ptEl.TryGetInt32(out int pt) ? pt : 0;
            string filePath = item.TryGetProperty("FilePath", out var fpEl) ? fpEl.GetString() : null;
            string fileType = item.TryGetProperty("Type", out var ftEl) ? ftEl.GetString() : null;
            string videoStream = item.TryGetProperty("VideoStream", out var vsEl) ? vsEl.GetString() : null;

            DateTime ParseDt(string prop)
            {
                if (item.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    string raw = el.GetString();
                    if (DateTime.TryParseExact(raw, fmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ||
                        DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        return dt;
                    }
                }
                return default;
            }

            return new DahuaRecordingInfo
            {
                Channel = channel,
                StartTime = ParseDt("StartTime"),
                EndTime = ParseDt("EndTime"),
                LengthBytes = length,
                FilePath = filePath,
                FileType = fileType,
                VideoStream = videoStream,
                DriveNo = driveNo,
                Cluster = cluster,
                Partition = partition
            };
        }
    }
}
