using System.Text;
using System.Threading.Channels;
using Legacy.Server.Configuration;

namespace Legacy.Server.Diagnostics;

/// <summary>
/// <see cref="LogSinkTestingRule.Queued"/>: the console writer is replaced by one that turns every line into a queue entry.
/// </summary>
public static class QueuedConsoleSink
{
    public const int Capacity = 65_536;

    private static readonly object Gate = new();
    private static TextWriter? _original;
    private static QueueWriter? _installed;

    public static LogSinkTestingRule Rule { get; private set; } = LogSinkTestingRule.Console;

    public static long Dropped => _installed?.Dropped ?? 0;

    /// <summary>Lines the writer could not write (counted under <see cref="LastChanceTestingRule.Log"/> only).</summary>
    public static long Failed => _installed?.Failed ?? 0;

    /// <summary>Whether the calling thread is the writer of the queue (it cannot wait for its own drain).</summary>
    public static bool OnWriterThread => _installed?.IsWriter ?? false;

    public static void Use(LogSinkTestingRule rule) => Use(rule, null);

    /// <summary><paramref name="output"/> replaces the standard output; null writes to the real one.</summary>
    internal static void Use(LogSinkTestingRule rule, Stream? output)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.logSink has an unknown value ({(int)rule}).");
        lock (Gate)
        {
            if (rule == LogSinkTestingRule.Queued && _installed is null)
            {
                _original = Console.Out;
                var writer = new StreamWriter(output ?? Console.OpenStandardOutput(), new UTF8Encoding(false), 65_536) { AutoFlush = false };
                _installed = new QueueWriter(writer);
                Console.SetOut(_installed);
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Drain();
            }
            else if (rule == LogSinkTestingRule.Console && _installed is not null)
            {
                Drain();
                Console.SetOut(_original!);
                _installed = null;
            }
            Rule = rule;
        }
    }

    /// <summary>Writes every queued line out and waits for it (at exit, or before switching back).</summary>
    public static void Drain() => _installed?.Drain();

    private sealed class QueueWriter : TextWriter
    {
        private readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite,
        });
        private readonly StringBuilder _pending = new();
        private readonly StreamWriter _output;
        private readonly Thread _writer;
        private readonly ManualResetEventSlim _idle = new(true);
        private long _dropped;
        private long _reportedDropped;
        private readonly LineGate _failureLines = new(TimeSpan.FromSeconds(1));
        private long _failed;
        private long _reportedFailed;
        private int _failuresInARow;
        private string _lastFailure = "";

        public QueueWriter(StreamWriter output)
        {
            _output = output;
            _writer = new Thread(Pump) { IsBackground = true, Name = "log writer" };
            _writer.Start();
        }

        public long Dropped => Interlocked.Read(ref _dropped);

        public long Failed => Interlocked.Read(ref _failed);

        public bool IsWriter => Thread.CurrentThread == _writer;

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_pending)
            {
                if (value == '\n')
                    Enqueue();
                else if (value != '\r')
                    _pending.Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            lock (_pending)
            {
                var start = 0;
                for (var index = value.IndexOf('\n'); index >= 0; index = value.IndexOf('\n', start))
                {
                    _pending.Append(value, start, index - start);
                    Enqueue();
                    start = index + 1;
                }
                _pending.Append(value, start, value.Length - start);
                if (_pending.Length > 0 && _pending[^1] == '\r')
                    _pending.Length--;
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_pending)
            {
                if (value is not null)
                    _pending.Append(value);
                Enqueue();
            }
        }

        public override void WriteLine() => WriteLine((string?)null);

        public override void Flush()
        {
        }

        public void Drain()
        {
            lock (_pending)
                if (_pending.Length > 0)
                    Enqueue();
            // The writer thread signals idle when the queue is empty and the output flushed.
            for (var attempt = 0; attempt < 50 && (_lines.Reader.Count > 0 || !_idle.IsSet); attempt++)
                _idle.Wait(100);
        }

        private void Enqueue()
        {
            var line = _pending.ToString().TrimEnd('\r');
            _pending.Clear();
            _idle.Reset();
            if (!_lines.Writer.TryWrite(line))
                Interlocked.Increment(ref _dropped);
        }

        private void Pump()
        {
            var reader = _lines.Reader;
            while (true)
            {
                try
                {
                    if (!reader.TryRead(out var line))
                    {
                        FlushOutput();
                        reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult();
                        continue;
                    }
                    _output.Write(line);
                    _output.Write('\n');
                    // A warning or a failure is written out at once; the rest when the queue runs empty.
                    if (line.Contains("[WARN]", StringComparison.Ordinal) || line.Contains("[FAIL]", StringComparison.Ordinal))
                        _output.Flush();
                    _failuresInARow = 0;
                }
                catch (Exception exception) when (LastChance.Active && exception is not OutOfMemoryException)
                {
                    WriteFailed(exception);
                }
                catch (IOException)
                {
                    // The output went away (the log file was closed); keep draining so nothing blocks.
                }
            }
        }

        /// <summary>
        /// Under <see cref="LastChanceTestingRule.Log"/>: a write or a flush that failed (the lines in it are lost) is counted.
        /// </summary>
        private void WriteFailed(Exception exception)
        {
            var failed = Interlocked.Increment(ref _failed);
            _lastFailure = $"{exception.GetType().Name}: {exception.Message}";
            if (_failureLines.TryPass(out var hidden))
            {
                try
                {
                    Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] [WARN] log: a write to the output failed " +
                        $"({_lastFailure}); {failed} in all" + (hidden > 0 ? $", {hidden} since the last line" : "") + ".");
                }
                catch (Exception standardError) when (standardError is not OutOfMemoryException)
                {
                    // The standard error failed as well; the count stays in Failed and goes to the log once it writes.
                }
            }
            if (++_failuresInARow >= 2)
                Thread.Sleep(Math.Min(1000, 10 << Math.Min(_failuresInARow - 2, 7)));
        }

        private void FlushOutput()
        {
            var failed = Interlocked.Read(ref _failed);
            if (failed != _reportedFailed)
                _output.Write($"[{DateTimeOffset.Now:HH:mm:ss}] [WARN] log: {failed - _reportedFailed} failed write(s) to the " +
                    $"output, their lines lost (last: {_lastFailure}).\n");
            var dropped = Interlocked.Read(ref _dropped);
            if (dropped != _reportedDropped)
            {
                _output.Write($"[{DateTimeOffset.Now:HH:mm:ss}] [WARN] log: {dropped - _reportedDropped} lines dropped (queue full).\n");
                _reportedDropped = dropped;
            }
            try { _output.Flush(); } catch (IOException) when (!LastChance.Active) { }
            _reportedFailed = failed;
            if (_lines.Reader.Count == 0)
                _idle.Set();
        }
    }
}
