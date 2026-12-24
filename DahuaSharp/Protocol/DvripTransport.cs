using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace DahuaSharp.Protocol
{
    /// <summary>
    /// Asynchronous framed transport for the DVR-IP binary protocol over a TCP stream (default port 37777).
    /// </summary>
    public sealed class DvripTransport : IDisposable, IAsyncDisposable
    {
        private readonly Stream _stream;
        private readonly TcpClient _tcpClient;
        private readonly bool _ownsStream;
        private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);
        private bool _disposed;

        public DvripTransport(Stream stream, bool ownsStream = false, int maxExtraDataLength = DvripFrame.DefaultMaxExtraDataLength)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _ownsStream = ownsStream;
            MaxExtraDataLength = maxExtraDataLength;
        }

        private DvripTransport(TcpClient tcpClient, Stream stream, int maxExtraDataLength)
        {
            _tcpClient = tcpClient;
            _stream = stream;
            _ownsStream = true;
            MaxExtraDataLength = maxExtraDataLength;
        }

        public int MaxExtraDataLength { get; }

        public bool IsConnected => !_disposed && (_tcpClient == null || _tcpClient.Connected);

        public static async Task<DvripTransport> ConnectAsync(
            string host,
            int port = 37777,
            TimeSpan? timeout = null,
            int maxExtraDataLength = DvripFrame.DefaultMaxExtraDataLength,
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
                return new DvripTransport(tcpClient, stream, maxExtraDataLength);
            }
            catch
            {
                tcpClient.Dispose();
                throw;
            }
        }

        public async Task SendAsync(DvripFrame frame, CancellationToken cancellationToken = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            ThrowIfDisposed();

            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await frame.WriteToAsync(_stream, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task<DvripFrame> ReceiveAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await DvripFrame.ReadFromAsync(_stream, MaxExtraDataLength, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        public async Task<DvripFrame> SendAndReceiveAsync(DvripFrame request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            ThrowIfDisposed();

            await _ioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await request.WriteToAsync(_stream, cancellationToken).ConfigureAwait(false);
                return await DvripFrame.ReadFromAsync(_stream, MaxExtraDataLength, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ioLock.Release();
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DvripTransport));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_ownsStream)
            {
                _stream.Dispose();
            }
            _tcpClient?.Dispose();
            _ioLock.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            if (_ownsStream)
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
            _tcpClient?.Dispose();
            _ioLock.Dispose();
        }
    }
}
