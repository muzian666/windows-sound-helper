namespace SoundHelper.Core.Engine;

/// <summary>
/// Thread-safe bounded byte ring used to bridge a capture thread (writer) and one
/// WASAPI render thread (reader). When the reader under-runs it receives silence;
/// when the writer over-runs the oldest data is dropped (keeps latency bounded).
/// </summary>
public sealed class AudioPipe
{
    private readonly byte[] _ring;
    private readonly object _lock = new();
    private long _writePos; // total bytes ever written
    private long _readPos;  // total bytes ever read

    public int Capacity { get; }
    public long TotalWritten => _writePos;
    public long TotalRead => _readPos;
    public long TotalUnderruns { get; private set; }
    public long TotalDropped { get; private set; }

    public AudioPipe(int capacityBytes)
    {
        Capacity = capacityBytes;
        _ring = new byte[capacityBytes];
    }

    public int BufferedBytes
    {
        get { lock (_lock) { return (int)(_writePos - _readPos); } }
    }

    public void Write(byte[] data, int offset, int count)
    {
        lock (_lock)
        {
            var buffered = (int)(_writePos - _readPos);
            if (buffered + count > Capacity)
            {
                var drop = buffered + count - Capacity;
                _readPos += drop;
                TotalDropped += drop;
            }
            for (int i = 0; i < count; i++)
            {
                _ring[(int)(_writePos % Capacity)] = data[offset + i];
                _writePos++;
            }
        }
    }

    /// <summary>Reads up to count bytes; any shortfall is zero-filled (reported via return value).</summary>
    public int ReadFill(byte[] dest, int offset, int count)
    {
        lock (_lock)
        {
            var available = (int)(_writePos - _readPos);
            var actual = Math.Min(available, count);
            if (actual < count) TotalUnderruns++;
            for (int i = 0; i < actual; i++)
            {
                dest[offset + i] = _ring[(int)(_readPos % Capacity)];
                _readPos++;
            }
            Array.Clear(dest, offset + actual, count - actual);
            return actual;
        }
    }

    /// <summary>Trims buffered data down to at most maxBytes (drops oldest excess).</summary>
    public void TrimTo(int maxBytes)
    {
        lock (_lock)
        {
            var buffered = (int)(_writePos - _readPos);
            if (buffered > maxBytes)
            {
                var drop = buffered - maxBytes;
                _readPos += drop;
                TotalDropped += drop;
            }
        }
    }

    public void Clear()
    {
        lock (_lock) { _readPos = _writePos; }
    }
}
