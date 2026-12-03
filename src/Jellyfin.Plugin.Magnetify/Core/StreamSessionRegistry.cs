using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Magnetify.Core;

/// <summary>
/// A read-through view over one shared torrent file stream. Each HTTP request gets
/// its own logical position while all requests share the single MonoTorrent stream,
/// because a <c>TorrentManager</c> only permits one active stream at a time.
/// </summary>
public sealed class StreamSessionRegistry : IDisposable
{
    private readonly ConcurrentDictionary<Guid, EntrySessions> _sessions = new();
    private readonly ILogger<StreamSessionRegistry> _logger;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamSessionRegistry"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public StreamSessionRegistry(ILogger<StreamSessionRegistry> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Gets the number of entries with an open torrent stream.
    /// </summary>
    public int OpenEntryCount => _sessions.Count;

    /// <summary>
    /// Gets the number of connected HTTP readers.
    /// </summary>
    public int ReaderCount => _sessions.Values.Sum(s => s.ReaderCount);

    /// <summary>
    /// Opens (or reuses) the stream for one file.
    /// </summary>
    /// <param name="entryId">The magnet entry identifier.</param>
    /// <param name="fileIndex">The torrent file index.</param>
    /// <param name="openStream">Creates the underlying MonoTorrent stream on first use.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A stream that can be read concurrently by other callers on the same file.</returns>
    public Task<Stream> OpenAsync(
        Guid entryId,
        int fileIndex,
        Func<CancellationToken, Task<Stream>> openStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(openStream);

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(StreamSessionRegistry));
        }

        var sessions = _sessions.GetOrAdd(entryId, _ => new EntrySessions(_logger));
        return sessions.AcquireAsync(fileIndex, openStream, cancellationToken);
    }

    /// <summary>
    /// Gets a value indicating whether an entry currently has an open stream.
    /// </summary>
    /// <param name="entryId">The entry identifier.</param>
    /// <returns><see langword="true"/> when a stream is open.</returns>
    public bool HasOpenStream(Guid entryId) => _sessions.ContainsKey(entryId);

    /// <summary>
    /// Closes every stream that belongs to an entry.
    /// </summary>
    /// <param name="entryId">The entry identifier.</param>
    public void CloseEntry(Guid entryId)
    {
        if (_sessions.TryRemove(entryId, out var sessions))
        {
            sessions.Dispose();
        }
    }

    /// <summary>
    /// Closes every open stream. Used when the BitTorrent engine is rebuilt.
    /// </summary>
    public void CloseAll()
    {
        foreach (var key in _sessions.Keys)
        {
            CloseEntry(key);
        }
    }

    /// <summary>
    /// Closes streams that have not been read for a while.
    /// </summary>
    /// <param name="idleTimeout">The idle timeout.</param>
    /// <returns>The number of entries that were closed.</returns>
    public int CloseIdle(TimeSpan idleTimeout)
    {
        var cutoff = DateTimeOffset.UtcNow - idleTimeout;
        var closed = 0;

        foreach (var pair in _sessions)
        {
            if (pair.Value.IsIdle(cutoff) && _sessions.TryRemove(pair.Key, out var sessions))
            {
                sessions.Dispose();
                closed++;
            }
        }

        if (closed > 0)
        {
            _logger.LogDebug("Magnetify closed {Count} idle stream session(s).", closed);
        }

        return closed;
    }

    /// <summary>
    /// Takes a snapshot for the status endpoint.
    /// </summary>
    /// <returns>The currently open streams.</returns>
    public IReadOnlyList<StreamSessionInfo> Snapshot()
        => _sessions
            .Select(pair => pair.Value.ToInfo(pair.Key))
            .OrderBy(info => info.EntryId)
            .ToList();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var sessions in _sessions.Values)
        {
            sessions.Dispose();
        }

        _sessions.Clear();
    }

    private sealed class EntrySessions : IDisposable
    {
        private readonly SemaphoreSlim _switchGate = new(1, 1);
        private readonly ILogger _logger;
        private SharedStream? _current;
        private bool _disposed;

        public EntrySessions(ILogger logger)
        {
            _logger = logger;
        }

        public int ReaderCount => _current?.ReaderCount ?? 0;

        public async Task<Stream> AcquireAsync(
            int fileIndex,
            Func<CancellationToken, Task<Stream>> openStream,
            CancellationToken cancellationToken)
        {
            await _switchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_current is not null && _current.FileIndex != fileIndex)
                {
                    // A TorrentManager only allows one active stream. Wait for the
                    // previous file to be released before switching.
                    await _current.WaitForReadersAsync(cancellationToken).ConfigureAwait(false);
                    _current.Dispose();
                    _current = null;
                }

                if (_current is null)
                {
                    var stream = await openStream(cancellationToken).ConfigureAwait(false);
                    _current = new SharedStream(fileIndex, stream);
                }

                _current.AddReader();
                return new SessionReadStream(_current);
            }
            finally
            {
                _switchGate.Release();
            }
        }

        public bool IsIdle(DateTimeOffset cutoff)
        {
            var current = _current;
            return current is not null && current.ReaderCount == 0 && current.LastAccessUtc < cutoff;
        }

        public StreamSessionInfo ToInfo(Guid entryId)
        {
            var current = _current;
            return new StreamSessionInfo(
                entryId,
                current?.FileIndex ?? -1,
                current?.ReaderCount ?? 0,
                current?.LastAccessUtc ?? DateTimeOffset.UtcNow,
                current?.Length ?? 0);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _switchGate.Wait(TimeSpan.FromSeconds(5));
            }
            catch (ObjectDisposedException)
            {
                // Already shutting down.
            }

            try
            {
                _current?.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Magnetify could not dispose a stream session cleanly.");
            }

            _current = null;
            _switchGate.Dispose();
        }
    }

    private sealed class SharedStream : IDisposable
    {
        private readonly SemaphoreSlim _ioGate = new(1, 1);
        private readonly Stream _stream;
        private readonly object _readerLock = new();
        private readonly List<TaskCompletionSource> _readerWaiters = [];
        private int _readers;
        private bool _disposed;

        public SharedStream(int fileIndex, Stream stream)
        {
            FileIndex = fileIndex;
            _stream = stream;
            LastAccessUtc = DateTimeOffset.UtcNow;
        }

        public int FileIndex { get; }

        public long Length => _stream.Length;

        public int ReaderCount
        {
            get
            {
                lock (_readerLock)
                {
                    return _readers;
                }
            }
        }

        public DateTimeOffset LastAccessUtc { get; private set; }

        public void AddReader()
        {
            lock (_readerLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _readers++;
                LastAccessUtc = DateTimeOffset.UtcNow;
            }
        }

        public void RemoveReader()
        {
            List<TaskCompletionSource>? completed = null;
            lock (_readerLock)
            {
                if (_readers > 0)
                {
                    _readers--;
                }

                LastAccessUtc = DateTimeOffset.UtcNow;

                if (_readers == 0 && _readerWaiters.Count > 0)
                {
                    completed = [.. _readerWaiters];
                    _readerWaiters.Clear();
                }
            }

            if (completed is not null)
            {
                foreach (var waiter in completed)
                {
                    waiter.TrySetResult();
                }
            }
        }

        public async Task WaitForReadersAsync(CancellationToken cancellationToken)
        {
            TaskCompletionSource waiter;
            lock (_readerLock)
            {
                if (_readers == 0)
                {
                    return;
                }

                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _readerWaiters.Add(waiter);
            }

            await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _stream.Position = offset;
                var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                LastAccessUtc = DateTimeOffset.UtcNow;
                return read;
            }
            finally
            {
                _ioGate.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stream.Dispose();
            _ioGate.Dispose();
        }
    }

    private sealed class SessionReadStream : Stream
    {
        private readonly SharedStream _shared;
        private long _position;
        private bool _disposed;

        public SessionReadStream(SharedStream shared)
        {
            _shared = shared;
        }

        public override bool CanRead => !_disposed;

        public override bool CanSeek => !_disposed;

        public override bool CanWrite => false;

        public override long Length => _shared.Length;

        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_position >= Length)
            {
                return 0;
            }

            var wanted = (int)Math.Min(buffer.Length, Length - _position);
            var read = await _shared.ReadAsync(_position, buffer[..wanted], cancellationToken).ConfigureAwait(false);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };

            _position = Math.Clamp(target, 0, Length);
            return _position;
        }

        public override void Flush()
        {
            // Read-only stream.
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing)
                {
                    _shared.RemoveReader();
                }
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// Diagnostic information about an open stream.
/// </summary>
/// <param name="EntryId">The magnet entry identifier.</param>
/// <param name="FileIndex">The torrent file index.</param>
/// <param name="Readers">The number of connected readers.</param>
/// <param name="LastAccessUtc">The last read time.</param>
/// <param name="Length">The file length in bytes.</param>
public sealed record StreamSessionInfo(
    Guid EntryId,
    int FileIndex,
    int Readers,
    DateTimeOffset LastAccessUtc,
    long Length);
