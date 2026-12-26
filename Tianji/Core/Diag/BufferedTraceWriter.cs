using System.Text;

namespace Tianji.Core.Diag;

/// <summary>
/// Best-effort local text trace. Producers only enqueue already timestamped text;
/// one background thread batches disk writes and rotation. Never export this raw log.
/// </summary>
internal sealed class BufferedTraceWriter : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly object _gate = new();
    private readonly Queue<string> _pending = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _worker;
    private readonly string _path;
    private readonly int _maxPending, _maxChars, _intervalMs;
    private readonly long _maxFileBytes;
    private readonly Action<IReadOnlyList<string>> _writeBatch;
    private int _pendingChars;
    private long _version, _attemptedVersion, _pendingDropped, _dropped, _failedBatches;
    private DateTime _dropTime;
    private bool _stopping, _lastWriteSucceeded = true;
    private int _wakeDisposed;

    internal BufferedTraceWriter(string path, int maxPending = 1024, int maxPendingChars = 512 * 1024,
        long maxFileBytes = 8 * 1024 * 1024, int intervalMs = 250,
        Action<IReadOnlyList<string>>? writeBatch = null)
    {
        if (maxPending < 1 || maxPendingChars < 1 || maxFileBytes < 1 || intervalMs < 1)
            throw new ArgumentOutOfRangeException(nameof(maxPending));
        _path = path;
        _maxPending = maxPending;
        _maxChars = maxPendingChars;
        _maxFileBytes = maxFileBytes;
        _intervalMs = Math.Min(intervalMs, 60_000);
        _writeBatch = writeBatch ?? WriteFileBatch;
        _worker = new Thread(Run) { IsBackground = true, Name = "tianji-trace-writer" };
        _worker.Start();
    }

    public long DroppedLines { get { lock (_gate) return _dropped; } }
    public long FailedBatches { get { lock (_gate) return _failedBatches; } }
    public int PendingLines { get { lock (_gate) return _pending.Count; } }

    /// <summary>Preserves text exactly. Overflow drops new entries rather than blocking gameplay.</summary>
    public bool Enqueue(string text)
    {
        lock (_gate)
        {
            if (_stopping) return false;
            _version++;
            if (_pending.Count == _maxPending || text.Length > Math.Min(_maxChars, 16 * 1024)
                || text.Length > _maxChars - _pendingChars)
            {
                _pendingDropped++;
                _dropped++;
                _dropTime = DateTime.Now;
                return false;
            }
            _pending.Enqueue(text);
            _pendingChars += text.Length;
            return true;
        }
    }

    /// <summary>Bounded wait for entries present at the call to be attempted. Call off the UI thread.</summary>
    public bool Flush(TimeSpan timeout)
    {
        long end = Environment.TickCount64 + WaitMs(timeout);
        lock (_gate)
        {
            long target = _version;
            Signal();
            while (_attemptedVersion < target)
            {
                int remaining = (int)Math.Max(0, end - Environment.TickCount64);
                if (remaining == 0 || !_worker.IsAlive) return false;
                Monitor.Wait(_gate, remaining);
            }
            return _lastWriteSucceeded;
        }
    }

    /// <summary>No new entries after this call; a slow or blocked disk cannot hold process exit open.</summary>
    public bool Stop(TimeSpan timeout)
    {
        lock (_gate) _stopping = true;
        Signal();
        bool joined = _worker.Join(WaitMs(timeout));
        if (joined && Interlocked.Exchange(ref _wakeDisposed, 1) == 0) _wake.Dispose();
        return joined;
    }

    public void Dispose() => Stop(TimeSpan.FromMilliseconds(200));

    private static int WaitMs(TimeSpan timeout) => (int)Math.Clamp(timeout.TotalMilliseconds, 0, 5000);
    private void Signal()
    {
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    private void Run()
    {
        while (true)
        {
            _wake.WaitOne(_intervalMs);
            string[] entries;
            long version, lost;
            DateTime dropTime;
            bool stopping;
            lock (_gate)
            {
                entries = _pending.ToArray();
                _pending.Clear();
                _pendingChars = 0;
                lost = _pendingDropped;
                dropTime = _dropTime;
                _pendingDropped = 0;
                version = _version;
                stopping = _stopping;
            }
            if (entries.Length != 0 || lost != 0)
            {
                bool success = false;
                try
                {
                    IReadOnlyList<string> batch = entries;
                    if (lost != 0)
                        batch = [.. entries, dropTime.ToString("HH:mm:ss.fff") + " trace-gap dropped=" + lost + Environment.NewLine];
                    _writeBatch(batch);
                    success = true;
                }
                catch { /* Logging cannot interrupt the game or crash the worker. */ }
                lock (_gate)
                {
                    if (!success)
                    {
                        _failedBatches++;
                        _dropped += entries.Length;
                        _pendingDropped += lost + entries.Length;
                        _dropTime = DateTime.Now;
                        _version++;
                    }
                    _lastWriteSucceeded = success;
                    _attemptedVersion = version;
                    Monitor.PulseAll(_gate);
                }
            }
            if (stopping) return;
        }
    }

    private void WriteFileBatch(IReadOnlyList<string> entries)
    {
        // The community trace lives in an isolated subdirectory; create it on the worker, not the UI thread.
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        // All filesystem work is confined to the worker, including metadata and rotation.
        var info = new FileInfo(_path);
        long length = info.Exists ? info.Length : 0;
        var payload = new StringBuilder();
        long bytes = 0;
        foreach (string entry in entries)
        {
            int entryBytes = Utf8.GetByteCount(entry);
            if (length + bytes > 0 && length + bytes + entryBytes > _maxFileBytes)
            {
                if (payload.Length != 0) File.AppendAllText(_path, payload.ToString(), Utf8);
                if (File.Exists(_path)) File.Move(_path, _path + ".1", true);
                payload.Clear();
                length = bytes = 0;
            }
            payload.Append(entry);
            bytes += entryBytes;
        }
        if (payload.Length != 0) File.AppendAllText(_path, payload.ToString(), Utf8);
    }
}
