using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DahuaSharp.Protocol
{
    internal static class StreamExtensions
    {
        public static async Task ReadExactAsync(
            this Stream stream,
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));

            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.Slice(totalRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    if (totalRead == 0)
                    {
                        throw new EndOfStreamException("Connection closed by remote peer before any bytes were received.");
                    }

                    throw new ProtocolException(
                        $"Unexpected end of stream: received {totalRead} of {buffer.Length} expected bytes.");
                }

                totalRead += read;
            }
        }
    }
}
