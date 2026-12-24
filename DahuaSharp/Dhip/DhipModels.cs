using System;
using System.Text.Json;

namespace DahuaSharp.Dhip
{
    /// <summary>
    /// Well-known Dahua JSON-RPC / DHIP error codes (verified against firmware web/app/jsCore/RPC.js).
    /// </summary>
    public static class DhipErrorCodes
    {
        public const int LoginChallenge = 268632079;
        public const int InvalidPasswordOrUser = 268632071;
        public const int AccountLocked = 268632081;
        public const int MaxConnections = 268632075;
        public const int SessionExpired = 287637504;
    }

    public sealed class DhipError
    {
        public int Code { get; init; }
        public string Message { get; init; }
    }

    /// <summary>
    /// Parsed JSON-RPC response received over DHIP (TCP port 37777).
    /// </summary>
    public sealed class DhipResponse
    {
        public uint RequestId { get; init; }
        public uint SessionId { get; init; }
        public bool Result { get; init; }
        public JsonElement? Params { get; init; }
        public DhipError Error { get; init; }
        public byte[] BinaryData { get; init; } = Array.Empty<byte>();
        public string RawJson { get; init; }

        public T GetParams<T>(JsonSerializerOptions options = null)
        {
            if (!Params.HasValue || Params.Value.ValueKind == JsonValueKind.Null)
            {
                return default;
            }
            return Params.Value.Deserialize<T>(options);
        }

        public bool TryGetParamString(string propertyName, out string value)
        {
            value = null;
            if (!Params.HasValue || Params.Value.ValueKind != JsonValueKind.Object) return false;
            if (!Params.Value.TryGetProperty(propertyName, out JsonElement prop)) return false;
            if (prop.ValueKind == JsonValueKind.String)
            {
                value = prop.GetString();
                return true;
            }
            value = prop.ToString();
            return true;
        }

        public static DhipResponse Parse(DhipPacket packet)
        {
            if (packet == null) throw new ArgumentNullException(nameof(packet));
            if (string.IsNullOrWhiteSpace(packet.JsonPayload))
            {
                throw new ProtocolException("DHIP packet contained an empty JSON payload.");
            }

            using var doc = JsonDocument.Parse(packet.JsonPayload);
            JsonElement root = doc.RootElement;

            uint reqId = packet.RequestId;
            if (root.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetUInt32(out uint parsedId))
            {
                reqId = parsedId;
            }

            uint sessionId = packet.SessionId;
            if (root.TryGetProperty("session", out JsonElement sessEl))
            {
                if (sessEl.ValueKind == JsonValueKind.Number && sessEl.TryGetUInt32(out uint parsedSess))
                {
                    sessionId = parsedSess;
                }
                else if (sessEl.ValueKind == JsonValueKind.String && uint.TryParse(sessEl.GetString(), out uint strSess))
                {
                    sessionId = strSess;
                }
            }

            bool result = false;
            if (root.TryGetProperty("result", out JsonElement resEl))
            {
                if (resEl.ValueKind == JsonValueKind.True) result = true;
                else if (resEl.ValueKind == JsonValueKind.Number && resEl.GetInt64() != 0) result = true;
            }

            JsonElement? paramsClone = null;
            if (root.TryGetProperty("params", out JsonElement paramsEl) && paramsEl.ValueKind != JsonValueKind.Null)
            {
                paramsClone = paramsEl.Clone();
            }

            DhipError error = null;
            if (root.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.Object)
            {
                int code = errEl.TryGetProperty("code", out JsonElement codeEl) && codeEl.TryGetInt32(out int c) ? c : 0;
                string message = errEl.TryGetProperty("message", out JsonElement msgEl) ? msgEl.GetString() : null;
                error = new DhipError { Code = code, Message = message };
            }

            return new DhipResponse
            {
                RequestId = reqId,
                SessionId = sessionId,
                Result = result,
                Params = paramsClone,
                Error = error,
                BinaryData = packet.BinaryPayload,
                RawJson = packet.JsonPayload
            };
        }
    }

    public sealed class DhipException : Exception
    {
        public string Method { get; }
        public int ErrorCode { get; }

        public DhipException(string method, int errorCode, string message)
            : base($"DHIP call '{method}' failed (code {errorCode}): {message}")
        {
            Method = method;
            ErrorCode = errorCode;
        }
    }
}
