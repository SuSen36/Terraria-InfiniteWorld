using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;

namespace TerrariaInfiniteWorld.Core.Systems;

// TagIO对帧平面逐个写入大端int。合并小写入，大数组直接交给压缩流。
internal sealed class WorldTagBuffer(Stream output) : Stream
{
    private const int BufferSize = 64 * 1024;
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
    private int _used;
    internal long OutputTicks { get; private set; }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => _buffer.Length != 0;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void WriteByte(byte value)
    {
        if (_used == _buffer.Length) Drain();
        _buffer[_used++] = value;
    }

    public override void Write(ReadOnlySpan<byte> data)
    {
        if (data.Length > _buffer.Length - _used) Drain();
        if (data.Length >= _buffer.Length)
        {
            long started = Stopwatch.GetTimestamp();
            output.Write(data);
            OutputTicks += Stopwatch.GetTimestamp() - started;
        }
        else
        {
            data.CopyTo(_buffer.AsSpan(_used));
            _used += data.Length;
        }
    }

    public override void Flush()
    {
        Drain();
        long started = Stopwatch.GetTimestamp();
        output.Flush();
        OutputTicks += Stopwatch.GetTimestamp() - started;
    }

    // 缓冲区满时只推送数据，避免每批都强制GZipStream刷新压缩块。
    private void Drain()
    {
        ObjectDisposedException.ThrowIf(!CanWrite, this);
        int count = _used;
        _used = 0;
        if (count != 0)
        {
            long started = Stopwatch.GetTimestamp();
            output.Write(_buffer, 0, count);
            OutputTicks += Stopwatch.GetTimestamp() - started;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && CanWrite)
        {
            try { Drain(); }
            finally
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = Array.Empty<byte>();
            }
        }
        base.Dispose(disposing);
    }
}
