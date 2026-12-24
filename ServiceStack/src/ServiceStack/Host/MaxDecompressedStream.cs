#nullable enable
using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace ServiceStack.Host;

/// <summary>
/// Limits how many bytes can be read from a decompressed Request Body, as Web Server limits only apply to its compressed size
/// </summary>
internal sealed class MaxDecompressedStream(Stream stream, long maxBytes) : Stream
{
    private long totalBytes;

    // Read at most 1 byte past the limit, which is enough to know that it's been exceeded
    private int MaxCount(int count) => (int)Math.Min(count, Math.Max(maxBytes - totalBytes, 0) + 1);

    private int AssertLimit(int bytesRead)
    {
        totalBytes += bytesRead;
        if (totalBytes > maxBytes)
            throw new RequestBodyTooLargeException(maxBytes);
        return bytesRead;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        AssertLimit(stream.Read(buffer, offset, MaxCount(count)));

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        AssertLimit(await stream.ReadAsync(buffer, offset, MaxCount(count), cancellationToken).ConfigureAwait(false));

#if NET6_0_OR_GREATER
    public override int Read(Span<byte> buffer) =>
        AssertLimit(stream.Read(buffer[..MaxCount(buffer.Length)]));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        AssertLimit(await stream.ReadAsync(buffer[..MaxCount(buffer.Length)], cancellationToken).ConfigureAwait(false));

    public override ValueTask DisposeAsync() => stream.DisposeAsync();
#endif

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            stream.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => stream.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }
    public override void Flush() {}
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class RequestBodyTooLargeException(long maxBytes) : HttpError(HttpStatusCode.RequestEntityTooLarge,
    $"Decompressed Request Body exceeds the maximum size of {maxBytes} bytes")
{
    /// <summary>
    /// Deserializers can wrap Exceptions thrown when reading from the Request Body
    /// </summary>
    public static RequestBodyTooLargeException? Find(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex is RequestBodyTooLargeException tooLarge)
                return tooLarge;
        }
        return null;
    }
}
