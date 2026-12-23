// How much of a file a CAD program is sending has arrived, for the bar behind its row in the
// transfer panel. Counted while the server reads the request, so no add-on has to report it.
//
// An item is sent as several files (the CAD file, STEP, the 3D view, a picture) and nobody says
// in advance how many, so this is the file on its way now and not the whole item. The number
// tells the panel that another file has started.
sealed class IncomingUpload(long total)
{
    private static long _lastNumber;
    private long _received;

    public long Number { get; } = Interlocked.Increment(ref _lastNumber);
    public int Percent => (int)Math.Min(100, Interlocked.Read(ref _received) * 100 / total);

    public void Add(int bytes) => Interlocked.Add(ref _received, bytes);

    // Files travel as multipart forms, and only the size declared in advance gives a percentage.
    // A browser sends Origin with every upload and the CAD programs do not: a file added by hand
    // while the CAD program is working belongs to no row of its list.
    public static bool Concerns(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && request.ContentLength > 0
        && request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true
        && !request.Headers.ContainsKey("Origin");
}

// Passes the request's body on and counts what goes through.
sealed class CountingStream(Stream inner, IncomingUpload upload) : Stream
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        upload.Add(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        upload.Add(read);
        return read;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
