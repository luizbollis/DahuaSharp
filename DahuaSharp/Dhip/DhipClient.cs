using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Auth;

namespace DahuaSharp.Dhip
{
    /// <summary>
    /// Asynchronous DHIP (JSON-RPC over TCP port 37777) client for modern Dahua and Intelbras DVRs.
    /// Supports 2-step challenge-response authentication (Default double-MD5 / OldDigest / Basic),
    /// global.keepAlive, global.logout, and arbitrary JSON-RPC method invocation.
    /// </summary>
    public sealed partial class DhipClient : IDisposable, IAsyncDisposable
    {
        private readonly Stream _stream;
        private readonly TcpClient _tcpClient;
        private readonly bool _ownsStream;
        private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);
        private int _nextRequestId;
        private bool _disposed;

        public DhipClient(Stream stream, bool ownsStream = false, int maxPayloadLength = DhipPacket.DefaultMaxPayloadLength)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _ownsStream = ownsStream;
            MaxPayloadLength = maxPayloadLength;
        }

        private DhipClient(TcpClient tcpClient, Stream stream, int maxPayloadLength)
        {
            _tcpClient = tcpClient;
            _stream = stream;
            _ownsStream = true;
            MaxPayloadLength = maxPayloadLength;
        }

        public int MaxPayloadLength { get; }
        public uint SessionId { get; private set; }
        public bool IsAuthenticated { get; private set; }
        public int KeepAliveIntervalSeconds { get; private set; } = 60;

        public static async Task<DhipClient> ConnectAsync(
            string host,
            int port = 37777,
            TimeSpan? timeout = null,
            int maxPayloadLength = DhipPacket.DefaultMaxPayloadLength,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host cannot be empty.", nameof(host));
            if (port <= 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));

            var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(30);
            var tcpClient = new TcpClient { NoDelay = true };

            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(effectiveTimeout);
                    await tcpClient.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
                }

                var stream = tcpClient.GetStream();
                stream.ReadTimeout = (int)effectiveTimeout.TotalMilliseconds;
                stream.WriteTimeout = (int)effectiveTimeout.TotalMilliseconds;
                return new DhipClient(tcpClient, stream, maxPayloadLength);
            }
            catch
            {
                tcpClient.Dispose();
                throw;
            }
        }

        public async Task<DhipResponse> LoginAsync(
            string username,
            string password,
            string clientType = "DahuaSharp",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));
            if (password == null) throw new ArgumentNullException(nameof(password));
            ThrowIfDisposed();

            SessionId = 0;
            IsAuthenticated = false;

            // Step 1: request challenge (realm, random, encryption)
            var step1 = await SendRawAsync(
                "global.login",
                new Dictionary<string, object>
                {
                    ["userName"] = username,
                    ["password"] = string.Empty,
                    ["clientType"] = clientType
                },
                objectId: null,
                cancellationToken).ConfigureAwait(false);

            SessionId = step1.SessionId;

            if (step1.Result)
            {
                ApplyLoginSuccess(step1);
                return step1;
            }

            if (step1.Error == null || step1.Error.Code != DhipErrorCodes.LoginChallenge)
            {
                throw new DhipException(
                    "global.login",
                    step1.Error?.Code ?? -1,
                    step1.Error?.Message ?? "Unexpected login failure during step 1.");
            }

            string encryption = step1.TryGetParamString("encryption", out string enc) ? enc : "Default";
            step1.TryGetParamString("random", out string random);
            step1.TryGetParamString("realm", out string realm);

            string computedPassword = ComputePassword(username, password, encryption, realm, random);

            // Step 2: submit computed digest with session from step 1
            var step2 = await SendRawAsync(
                "global.login",
                new Dictionary<string, object>
                {
                    ["userName"] = username,
                    ["password"] = computedPassword,
                    ["clientType"] = clientType,
                    ["authorityType"] = encryption,
                    ["passwordType"] = encryption
                },
                objectId: null,
                cancellationToken).ConfigureAwait(false);

            if (!step2.Result)
            {
                SessionId = 0;
                throw new DhipException(
                    "global.login",
                    step2.Error?.Code ?? -1,
                    step2.Error?.Message ?? "Authentication failed.");
            }

            ApplyLoginSuccess(step2);
            return step2;
        }

        public async Task<DhipResponse> KeepAliveAsync(
            int timeoutSeconds = 60,
            bool active = true,
            CancellationToken cancellationToken = default)
        {
            return await InvokeAsync(
                "global.keepAlive",
                new Dictionary<string, object>
                {
                    ["timeout"] = timeoutSeconds,
                    ["active"] = active
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task LogoutAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!IsAuthenticated) return;

            try
            {
                await SendRawAsync("global.logout", null, null, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                IsAuthenticated = false;
                SessionId = 0;
            }
        }

        public async Task<DhipResponse> InvokeAsync(
            string method,
            object parameters = null,
            uint? objectId = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("Method cannot be empty.", nameof(method));
            ThrowIfDisposed();

            var response = await SendRawAsync(method, parameters, objectId, cancellationToken).ConfigureAwait(false);
            if (!response.Result)
            {
                throw new DhipException(
                    method,
                    response.Error?.Code ?? -1,
                    response.Error?.Message ?? "RPC call returned result=false.");
            }
            return response;
        }

        public async Task<string> GetSerialNoAsync(CancellationToken cancellationToken = default)
        {
            var resp = await InvokeAsync("magicBox.getSerialNo", cancellationToken: cancellationToken).ConfigureAwait(false);
            return resp.TryGetParamString("sn", out string sn) ? sn : string.Empty;
        }

        public async Task<string> GetDeviceTypeAsync(CancellationToken cancellationToken = default)
        {
            var resp = await InvokeAsync("magicBox.getDeviceType", cancellationToken: cancellationToken).ConfigureAwait(false);
            return resp.TryGetParamString("type", out string type) ? type : string.Empty;
        }

        public async Task<JsonElement?> GetConfigAsync(string configName, int? channel = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(configName)) throw new ArgumentException("Config name cannot be empty.", nameof(configName));

            var parameters = new Dictionary<string, object> { ["name"] = configName };
            if (channel.HasValue)
            {
                parameters["channel"] = channel.Value;
            }

            var resp = await InvokeAsync("configManager.getConfig", parameters, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (resp.Params.HasValue && resp.Params.Value.TryGetProperty("table", out JsonElement table))
            {
                return table.Clone();
            }
            return resp.Params;
        }

        private async Task<DhipResponse> SendRawAsync(
            string method,
            object parameters,
            uint? objectId,
            CancellationToken cancellationToken)
        {
            uint reqId = (uint)Interlocked.Increment(ref _nextRequestId);

            var body = new Dictionary<string, object>
            {
                ["method"] = method,
                ["params"] = parameters,
                ["id"] = reqId,
                ["session"] = SessionId
            };
            if (objectId.HasValue)
            {
                body["object"] = objectId.Value;
            }

            string json = JsonSerializer.Serialize(body);
            var requestPacket = new DhipPacket(SessionId, reqId, json);

            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await requestPacket.WriteToAsync(_stream, cancellationToken).ConfigureAwait(false);
                var responsePacket = await DhipPacket.ReadFromAsync(_stream, MaxPayloadLength, cancellationToken).ConfigureAwait(false);
                return DhipResponse.Parse(responsePacket);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private void ApplyLoginSuccess(DhipResponse response)
        {
            SessionId = response.SessionId;
            IsAuthenticated = true;
            if (response.Params.HasValue &&
                response.Params.Value.TryGetProperty("keepAliveInterval", out JsonElement kaEl) &&
                kaEl.TryGetInt32(out int interval) &&
                interval > 0)
            {
                KeepAliveIntervalSeconds = interval;
            }
        }

        private static string ComputePassword(string username, string password, string encryption, string realm, string random)
        {
            if (string.Equals(encryption, "Default", StringComparison.OrdinalIgnoreCase))
            {
                return DahuaPasswordHasher.ComputeDefaultResponse(username, realm ?? string.Empty, random ?? string.Empty, password);
            }

            if (string.Equals(encryption, "OldDigest", StringComparison.OrdinalIgnoreCase))
            {
                return DahuaPasswordHasher.ComputeOldDigest(password);
            }

            if (string.Equals(encryption, "Basic", StringComparison.OrdinalIgnoreCase))
            {
                return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
            }

            return password;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DhipClient));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsAuthenticated = false;
            if (_ownsStream) _stream.Dispose();
            _tcpClient?.Dispose();
            _ioLock.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            IsAuthenticated = false;
            if (_ownsStream) await _stream.DisposeAsync().ConfigureAwait(false);
            _tcpClient?.Dispose();
            _ioLock.Dispose();
        }
    }
}
