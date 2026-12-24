using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Events;

namespace DahuaSharp.Dhip
{
    public sealed partial class DhipClient
    {
        /// <summary>
        /// Subscribes to real-time DVR events over DHIP (eventManager.factory.instance + eventManager.attach).
        /// Pass ["All"] or specific event codes such as ["VideoMotion", "VideoLoss", "AlarmLocal"].
        /// </summary>
        public async Task<DhipEventSubscription> AttachEventsAsync(
            IEnumerable<string> eventCodes = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            string[] codes = eventCodes?.Where(c => !string.IsNullOrWhiteSpace(c)).ToArray();
            if (codes == null || codes.Length == 0)
            {
                codes = new[] { "All" };
            }

            var instanceResp = await SendRawAsync("eventManager.factory.instance", null, null, cancellationToken)
                .ConfigureAwait(false);

            uint objectId = ExtractResultUInt32(instanceResp, "eventManager.factory.instance");

            var attachResp = await InvokeAsync(
                "eventManager.attach",
                new Dictionary<string, object> { ["codes"] = codes },
                objectId: objectId,
                cancellationToken).ConfigureAwait(false);

            uint sid = 0;
            if (attachResp.Params.HasValue &&
                attachResp.Params.Value.TryGetProperty("SID", out JsonElement sidEl) &&
                sidEl.TryGetUInt32(out uint parsedSid))
            {
                sid = parsedSid;
            }

            return new DhipEventSubscription
            {
                ObjectId = objectId,
                SubscriptionId = sid,
                Codes = codes
            };
        }

        /// <summary>
        /// Detaches and destroys an active DHIP eventManager subscription.
        /// </summary>
        public async Task DetachEventsAsync(
            DhipEventSubscription subscription,
            CancellationToken cancellationToken = default)
        {
            if (subscription == null) throw new ArgumentNullException(nameof(subscription));
            ThrowIfDisposed();

            await InvokeAsync(
                "eventManager.detach",
                new Dictionary<string, object>
                {
                    ["SID"] = subscription.SubscriptionId,
                    ["codes"] = subscription.Codes
                },
                objectId: subscription.ObjectId,
                cancellationToken).ConfigureAwait(false);

            await InvokeAsync(
                "eventManager.destroy",
                null,
                objectId: subscription.ObjectId,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Reads incoming DHIP push notifications ("client.notifyEventStream") and yields normalized DahuaEvent entries.
        /// </summary>
        public async IAsyncEnumerable<DahuaEvent> ReadEventStreamAsync(
            DhipEventSubscription subscription = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            while (!cancellationToken.IsCancellationRequested)
            {
                DhipPacket packet;
                await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    packet = await DhipPacket.ReadFromAsync(_stream, MaxPayloadLength, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (EndOfStreamException)
                {
                    yield break;
                }
                finally
                {
                    _ioLock.Release();
                }

                if (string.IsNullOrWhiteSpace(packet.JsonPayload))
                {
                    continue;
                }

                var events = ParseEventNotifyPacket(packet.JsonPayload, subscription?.SubscriptionId);
                for (int i = 0; i < events.Count; i++)
                {
                    yield return events[i];
                }
            }
        }

        internal static List<DahuaEvent> ParseEventNotifyPacket(string jsonPayload, uint? filterSid = null)
        {
            var results = new List<DahuaEvent>();
            using var doc = JsonDocument.Parse(jsonPayload);
            JsonElement root = doc.RootElement;

            if (!root.TryGetProperty("method", out JsonElement methodEl) ||
                !string.Equals(methodEl.GetString(), "client.notifyEventStream", StringComparison.Ordinal))
            {
                return results;
            }

            if (!root.TryGetProperty("params", out JsonElement paramsEl) || paramsEl.ValueKind != JsonValueKind.Object)
            {
                return results;
            }

            if (filterSid.HasValue && filterSid.Value != 0 &&
                paramsEl.TryGetProperty("SID", out JsonElement sidEl) &&
                sidEl.TryGetUInt32(out uint pktSid) &&
                pktSid != filterSid.Value)
            {
                return results;
            }

            if (!paramsEl.TryGetProperty("eventList", out JsonElement listEl) || listEl.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (JsonElement item in listEl.EnumerateArray())
            {
                string code = item.TryGetProperty("Code", out JsonElement cEl) ? cEl.GetString() : string.Empty;
                string action = item.TryGetProperty("Action", out JsonElement aEl) ? aEl.GetString() : string.Empty;
                int index = item.TryGetProperty("Index", out JsonElement iEl) && iEl.TryGetInt32(out int idx) ? idx : 0;
                JsonElement? data = item.TryGetProperty("Data", out JsonElement dEl) && dEl.ValueKind != JsonValueKind.Null
                    ? dEl.Clone()
                    : null;

                results.Add(new DahuaEvent
                {
                    Code = code,
                    Action = action,
                    Index = index,
                    Data = data
                });
            }

            return results;
        }

        private static uint ExtractResultUInt32(DhipResponse response, string method)
        {
            using var doc = JsonDocument.Parse(response.RawJson);
            if (doc.RootElement.TryGetProperty("result", out JsonElement resEl) &&
                resEl.ValueKind == JsonValueKind.Number &&
                resEl.TryGetUInt32(out uint val) &&
                val != 0)
            {
                return val;
            }

            throw new DhipException(
                method,
                response.Error?.Code ?? -1,
                response.Error?.Message ?? "Expected non-zero numeric object handle in 'result'.");
        }
    }
}
