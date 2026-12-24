using System;
using System.Threading;
using System.Threading.Tasks;
using DahuaSharp.Auth;
using DahuaSharp.Protocol;

namespace DahuaSharp.Client
{
    /// <summary>
    /// Modern asynchronous DVR-IP control session over TCP port 37777.
    /// Supports legacy, OldDigest, extended (> 8-char credentials), and 2-step challenge-response authentication.
    /// </summary>
    public sealed partial class DvripSession : IDisposable, IAsyncDisposable
    {
        private readonly bool _ownsTransport;
        private bool _disposed;

        public DvripSession(DvripTransport transport, bool ownsTransport = true, string host = null, int port = 37777)
        {
            Transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _ownsTransport = ownsTransport;
            Host = host;
            Port = port;
        }

        public DvripTransport Transport { get; }
        public string Host { get; }
        public int Port { get; }

        public DvripLoginResult SessionInfo { get; private set; }

        public int LoginId => SessionInfo?.LoginId ?? 0;

        public bool IsAuthenticated => SessionInfo != null && SessionInfo.IsSuccess;

        public static async Task<DvripSession> ConnectAsync(
            string host,
            int port = 37777,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var transport = await DvripTransport.ConnectAsync(host, port, timeout, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return new DvripSession(transport, ownsTransport: true, host: host, port: port);
        }

        public async Task<DvripLoginResult> LoginAsync(
            string username,
            string password,
            DvripLoginMode mode = DvripLoginMode.Auto,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(username)) throw new ArgumentException("Username cannot be empty.", nameof(username));
            if (password == null) throw new ArgumentNullException(nameof(password));
            ThrowIfDisposed();

            DvripFrame initialRequest = BuildInitialLoginFrame(username, password, mode);
            DvripFrame rawResponse = await Transport.SendAndReceiveAsync(initialRequest, cancellationToken).ConfigureAwait(false);
            DvripLoginResult result = DvripAuthProtocol.ParseLoginResponse(rawResponse);

            if (result.RequiresChallenge)
            {
                DvripFrame challengeReply = DvripAuthProtocol.BuildChallengeResponseFrame(
                    username,
                    password,
                    result.Realm,
                    result.Random);

                DvripFrame finalRaw = await Transport.SendAndReceiveAsync(challengeReply, cancellationToken).ConfigureAwait(false);
                result = DvripAuthProtocol.ParseLoginResponse(finalRaw);
            }

            if (!result.IsSuccess)
            {
                throw new LoginException(result);
            }

            SessionInfo = result;
            return result;
        }

        public async Task<DvripKeepAliveResult> KeepAliveAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var request = DvripAuthProtocol.BuildKeepAliveFrame(LoginId);
            var response = await Transport.SendAndReceiveAsync(request, cancellationToken).ConfigureAwait(false);
            return DvripAuthProtocol.ParseKeepAliveResponse(response);
        }

        public async Task LogoutAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!IsAuthenticated) return;

            var request = DvripAuthProtocol.BuildLogoutFrame(LoginId);
            await Transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            SessionInfo = null;
        }

        private static DvripFrame BuildInitialLoginFrame(string username, string password, DvripLoginMode mode)
        {
            switch (mode)
            {
                case DvripLoginMode.LegacyPlain:
                    return DvripAuthProtocol.BuildLegacyLoginFrame(username, password, useOldDigest: false);

                case DvripLoginMode.OldDigest:
                    return username.Length > 8
                        ? DvripAuthProtocol.BuildExtendedLoginFrame(username, password, useOldDigest: true)
                        : DvripAuthProtocol.BuildLegacyLoginFrame(username, password, useOldDigest: true);

                case DvripLoginMode.Extended:
                    return DvripAuthProtocol.BuildExtendedLoginFrame(username, password, useOldDigest: false);

                case DvripLoginMode.ChallengeResponse:
                    return DvripAuthProtocol.BuildChallengeInitFrame(username);

                case DvripLoginMode.Auto:
                default:
                    if (username.Length > 8 || password.Length > 8)
                    {
                        return DvripAuthProtocol.BuildExtendedLoginFrame(username, password, useOldDigest: false);
                    }
                    return DvripAuthProtocol.BuildLegacyLoginFrame(username, password, useOldDigest: false);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DvripSession));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SessionInfo = null;
            if (_ownsTransport)
            {
                Transport.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            SessionInfo = null;
            if (_ownsTransport)
            {
                await Transport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
