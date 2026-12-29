using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.Win32.SafeHandles;

namespace Nuun.Pages.Library;

/// <summary>
/// Lets go of a file before its disk leaves, the pair of the Mac's `willUnmountNotification`: Windows asks whoever watches
/// the volume before ejecting it, and an open file is a «no». It asks here (`CM_Register_Notification` on the file's
/// folder), <c>release</c> runs on the window's thread, and the answer goes back once the file is closed. While it cannot
/// watch (a network folder), nothing else changes.
/// </summary>
sealed unsafe partial class VolumeLeaving : IDisposable
{
    // CM_NOTIFY_FILTER_TYPE and CM_NOTIFY_ACTION (cfgmgr32.h).
    const int DeviceHandleFilter = 1;
    const int QueryRemove = 2, RemovePending = 4, RemoveComplete = 5, CustomEvent = 6;

    /// <summary>GUID_IO_VOLUME_LOCK: the Explorer, or a format, wants the volume for itself.</summary>
    static readonly Guid VolumeLock = new("50708874-c9af-11d1-8fef-00a0c9a06d32");

    /// <summary>How long an eject waits for the window; then it goes on, and Windows decides.</summary>
    const int Patience = 2000;

    /// <summary>CM_NOTIFY_FILTER with its `DeviceHandle`; the union is as long as a device's id (200 characters).</summary>
    [StructLayout(LayoutKind.Explicit, Size = 416)]
    struct Filter
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(8)] public int Type;
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public nint Target;
    }

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Register_Notification(in Filter filter, nint context, nint callback, out nint notification);

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Unregister_Notification(nint notification);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    readonly string path;
    readonly DispatcherQueue queue;
    readonly Action release;
    readonly Lock gate = new();
    SafeFileHandle? folder;
    GCHandle self;
    nint notification;
    bool ended;
    int left;

    /// <param name="release">Closes the file; on the thread of <paramref name="queue"/>, once.</param>
    public VolumeLeaving(string path, DispatcherQueue queue, Action release)
    {
        this.path = path;
        this.queue = queue;
        this.release = release;
        // Opening a folder may wake a sleeping disk: never on the window's thread.
        _ = Task.Run(Watch);
    }

    void Watch()
    {
        const uint readAttributes = 0x80, shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        if (Path.GetDirectoryName(path) is not { Length: > 0 } place) return;
        lock (gate)
        {
            if (ended) return;
            var opened = CreateFileW(place, readAttributes, shareAll, 0, openExisting, backupSemantics, 0);
            if (opened.IsInvalid) { opened.Dispose(); return; }
            folder = opened;
            self = GCHandle.Alloc(this);
            var filter = new Filter { Size = (uint)sizeof(Filter), Type = DeviceHandleFilter, Target = opened.DangerousGetHandle() };
            if (CM_Register_Notification(filter, GCHandle.ToIntPtr(self), (nint)(delegate* unmanaged<nint, nint, int, nint, uint, uint>)&Notified, out notification) == 0) return;
            notification = 0;
            self.Free();
            opened.Dispose();
        }
    }

    /// <summary>
    /// Stops watching. Unregistering waits for a notice being answered, and that one may be waiting for the window's thread:
    /// it never runs there.
    /// </summary>
    public void Dispose() => _ = Task.Run(() =>
    {
        lock (gate)
        {
            if (ended) return;
            ended = true;
            if (notification != 0)
            {
                CM_Unregister_Notification(notification);
                self.Free();
            }
            folder?.Dispose();
        }
    });

    [UnmanagedCallersOnly]
    static uint Notified(nint notification, nint context, int action, nint data, uint size)
    {
        // Nothing may be thrown into Windows; 0 is «go ahead».
        try
        {
            if (GCHandle.FromIntPtr(context).Target is not VolumeLeaving watch) return 0;
            // CM_NOTIFY_EVENT_DATA: the type, a reserved number and, in a custom event, its GUID.
            var leaves = action is QueryRemove or RemovePending or RemoveComplete
                || (action == CustomEvent && data != 0 && size >= 8 + sizeof(Guid) && *(Guid*)(data + 8) == VolumeLock);
            if (leaves) watch.Leave();
        }
        catch (Exception) { }
        return 0;
    }

    void Leave()
    {
        if (Interlocked.Exchange(ref left, 1) != 0) return;
        // Its own handle on the folder would be a «no» too.
        folder?.Dispose();
        var done = new ManualResetEventSlim();
        var asked = queue.TryEnqueue(() =>
        {
            try { release(); }
            finally { done.Set(); }
        });
        if (asked && done.Wait(Patience)) WaitUntilClosed();
    }

    /// <summary>The player closes its file a moment after it is told to.</summary>
    void WaitUntilClosed()
    {
        for (var tries = 0; tries < 25; tries++)
        {
            try
            {
                using var alone = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return; }
            catch (IOException) { Thread.Sleep(40); }
        }
    }
}
