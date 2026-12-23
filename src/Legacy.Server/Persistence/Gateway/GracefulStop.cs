using System.Globalization;
using System.Runtime.Versioning;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>The graceful stop of a server on Windows.</summary>
internal sealed class GracefulStop : IDisposable
{
    public const string Prefix = @"Local\Legacy-Stop-";

    /// <summary>The name of the thread that waits on the event.</summary>
    public const string ThreadName = "graceful stop";

    private readonly EventWaitHandle _event;
    private readonly ManualResetEvent _quit = new(false);
    private readonly Thread _thread;
    private readonly Func<(int Drained, int Left)> _drain;
    private readonly Action<int> _exit;
    private int _fired;
    private int _disposed;

    [SupportedOSPlatform("windows")]
    private GracefulStop(string name, Func<(int Drained, int Left)> drain, Action<int> exit)
    {
        Name = name;
        _drain = drain;
        _exit = exit;
        _event = new EventWaitHandle(false, EventResetMode.ManualReset, name, out var created);
        if (!created)
        {
            Shared = true;
            _event.Reset();
        }
        _thread = new Thread(Watch) { IsBackground = true, Name = ThreadName };
        _thread.Start();
    }

    public string Name { get; }

    /// <summary>Whether another process held the event when it was made.</summary>
    public bool Shared { get; }

    /// <summary>Whether the event was set (the drain ran, then the exit).</summary>
    public bool Fired => Volatile.Read(ref _fired) != 0;

    public static string EventName(int gamePort) => Prefix + gamePort.ToString(CultureInfo.InvariantCulture);

    /// <summary>Makes the event <paramref name="name"/> and starts its thread.</summary>
    [SupportedOSPlatform("windows")]
    public static GracefulStop Start(string name, Func<(int Drained, int Left)> drain, Action<int> exit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(drain);
        ArgumentNullException.ThrowIfNull(exit);
        return new GracefulStop(name, drain, exit);
    }

    /// <summary>The game port of this process when it is a server.</summary>
    public static int? ServePort(string[] commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        var at = Array.FindIndex(commandLine, 0, Math.Min(commandLine.Length, 2),
            item => string.Equals(item, "serve", StringComparison.OrdinalIgnoreCase));
        if (at < 0)
            return null;
        try
        {
            return ServerOptions.Load(commandLine[(at + 1)..]).Game.Port;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or
                                              ArgumentException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private void Watch()
    {
        if (WaitHandle.WaitAny([_event, _quit]) != 0)
            return;
        Interlocked.Exchange(ref _fired, 1);
        ConsoleLog.Info($"Storage: the stop event {Name} is set: the battle results are drained, then the server ends.");
        try
        {
            _drain();
        }
        catch (Exception exception)
        {
            ConsoleLog.Error($"Storage: the drain of the stop event failed ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); the server ends anyway.");
        }
        ConsoleLog.Info("Storage: the server ends after its stop event (exit code 0).");
        _exit(0);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _quit.Set();
        if (_thread != Thread.CurrentThread)
            _thread.Join();
        _event.Dispose();
        _quit.Dispose();
    }
}
