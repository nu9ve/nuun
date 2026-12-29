namespace Nuun.Core.Suite;

/// <summary>
/// Says when something changes under a folder, once for a burst, and without a clock. A folder that does not exist yet
/// is watched from the nearest one above it that does, so it is noticed when it appears.
/// </summary>
/// <param name="changed">Called from another thread.</param>
public sealed class FolderWatch(string folder, Action changed) : IDisposable
{
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(150);

    readonly object gate = new();
    FileSystemWatcher? watcher;
    string? watched;
    Timer? settle;
    bool disposed;

    /// <summary>Starts, or starts again when the folder that has to be watched is another one.</summary>
    public void Start()
    {
        lock (gate)
        {
            if (disposed) return;
            var target = Nearest(folder);
            if (watcher is not null && target == watched) return;
            watcher?.Dispose();
            watcher = null;
            watched = null;
            if (target is null) return;
            try
            {
                var next = new FileSystemWatcher(target)
                {
                    IncludeSubdirectories = target == folder,
                    // Above the folder only its appearance matters: what other programs write there does not.
                    NotifyFilter = target == folder
                        ? NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                        : NotifyFilters.DirectoryName,
                };
                next.Created += (_, _) => Touched();
                next.Changed += (_, _) => Touched();
                next.Deleted += (_, _) => Touched();
                next.Renamed += (_, _) => Touched();
                next.Error += (_, _) => Lost(next);
                next.EnableRaisingEvents = true;
                watcher = next;
                watched = target;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    static string? Nearest(string folder)
    {
        for (var path = folder; path is not null; path = Path.GetDirectoryName(path))
            if (Directory.Exists(path)) return path;
        return null;
    }

    void Touched()
    {
        lock (gate)
        {
            if (disposed) return;
            settle ??= new Timer(_ => Settled());
            settle.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    void Lost(FileSystemWatcher which)
    {
        lock (gate)
        {
            // The folder was removed, or too much changed at once: look again from the start.
            if (watcher == which) watched = null;
        }
        Touched();
    }

    void Settled()
    {
        Start();
        lock (gate) { if (disposed) return; }
        changed();
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            watcher?.Dispose();
            settle?.Dispose();
            watcher = null;
            settle = null;
        }
    }
}
