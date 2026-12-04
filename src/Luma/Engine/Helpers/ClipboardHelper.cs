namespace KeyboardWtf.Helpers;

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Windows.Forms;

[SupportedOSPlatform("windows")]
internal static class ClipboardHelper
{
    public sealed class Snapshot
    {
        internal DataObject Data { get; init; }
        internal bool WasEmpty { get; init; }
    }

    public static string GetText()
    {
        string result = null;
        var thread = new Thread(() => result = GetClipboardText());
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return result ?? "";
    }

    public static bool SetText(string text)
    {
        bool success = false;
        var thread = new Thread(() => success = RetryClipboardOperation(
            () => SetClipboardText(text, IntPtr.Zero, null)));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return success;
    }

    public static uint GetSequenceNumber() => GetClipboardSequenceNumber();

    internal static uint? StageTextIfCurrent(string text, uint expectedSequence)
    {
        var owner = new NativeWindow();
        try
        {
            owner.CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            var staged = RetryClipboardOperation(() => SetClipboardText(text, owner.Handle, expectedSequence),
                () => GetSequenceNumber() == expectedSequence);
            if (!staged) return null;
            // Windows can synthesize additional formats on CloseClipboard. Read the
            // post-close generation while this unique owner window is still alive.
            var sequence = GetSequenceNumber();
            return sequence != expectedSequence && GetClipboardOwner() == owner.Handle ? sequence : null;
        }
        finally { owner.DestroyHandle(); }
    }

    // Jarvis temporary clipboard operations use OLE's owner window instead
    // of the legacy NULL-owner setter used by unrelated destination owners.
    public static bool SetOwnedText(string text)
    {
        var success = false;
        var thread = new Thread(() => success = RetryClipboardOperation(() =>
        {
            var data = new DataObject(DataFormats.UnicodeText, text);
            Clipboard.SetDataObject(data, true, 0, 0);
            return true;
        }));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return success;
    }

    public static bool IsCurrentProcessOwner()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        GetWindowThreadProcessId(owner, out var processId);
        return processId == Environment.ProcessId;
    }

    public static Snapshot Capture()
    {
        Snapshot snapshot = null;
        var thread = new Thread(() =>
        {
            for (var attempt = 0; attempt < 5 && snapshot is null; attempt++)
            {
                try
                {
                    var source = Clipboard.GetDataObject();
                    if (source == null)
                    {
                        snapshot = new Snapshot { WasEmpty = true };
                        return;
                    }
                    var copy = new DataObject();
                    foreach (var format in source.GetFormats())
                    {
                        try
                        {
                            var value = source.GetData(format);
                            if (value != null)
                                copy.SetData(format, value);
                        }
                        catch { }
                    }
                    snapshot = new Snapshot { Data = copy, WasEmpty = false };
                }
                catch
                {
                    if (attempt < 4)
                        Thread.Sleep(20 * (attempt + 1));
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(3000);
        return snapshot;
    }

    public static bool Restore(Snapshot snapshot)
    {
        var operation = RestoreAsync(snapshot, null);
        return operation.Wait(3000) && operation.Result;
    }

    internal static Task<bool> RestoreIfCurrentAsync(Snapshot snapshot, uint expectedSequence) =>
        RestoreAsync(snapshot, expectedSequence);

    private static Task<bool> RestoreAsync(Snapshot snapshot, uint? expectedSequence)
    {
        if (snapshot == null) return Task.FromResult(false);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => done.SetResult(RetryClipboardOperation(() =>
            RestoreOnce(snapshot, expectedSequence)))) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static bool RestoreOnce(Snapshot snapshot, uint? expectedSequence)
    {
        if (expectedSequence.HasValue && GetSequenceNumber() != expectedSequence.Value)
            return true;
        if (snapshot.WasEmpty && expectedSequence.HasValue)
        {
            if (!OpenClipboard(IntPtr.Zero)) return false;
            try { return GetSequenceNumber() != expectedSequence.Value || EmptyClipboard(); }
            finally { CloseClipboard(); }
        }
        if (snapshot.WasEmpty)
            Clipboard.Clear();
        else if (snapshot.Data == null)
            return false;
        else if (expectedSequence.HasValue)
            Clipboard.SetDataObject(snapshot.Data, true, 0, 0);
        else
            Clipboard.SetDataObject(snapshot.Data, true);
        return true;
    }

    private static bool RetryClipboardOperation(Func<bool> operation, Func<bool> stillCurrent = null)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (stillCurrent != null && !stillCurrent()) return false;
            try
            {
                if (operation())
                    return true;
            }
            catch { }
            if (attempt < 4)
                Thread.Sleep(20 * (attempt + 1));
        }
        return false;
    }

    private static string GetClipboardText()
    {
        if (!OpenClipboard(IntPtr.Zero))
            return "";
        try
        {
            var handle = GetClipboardData(13);
            if (handle == IntPtr.Zero)
                return "";
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return "";
            try { return Marshal.PtrToStringUni(pointer) ?? ""; }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    private static bool SetClipboardText(string text, IntPtr owner, uint? expectedSequence)
    {
        if (!OpenClipboard(owner)) return false;
        IntPtr memory = IntPtr.Zero;
        try
        {
            if (expectedSequence.HasValue && GetSequenceNumber() != expectedSequence.Value)
                return false;
            var bytes = checked((text.Length + 1) * 2);
            memory = GlobalAlloc(0x0002, (UIntPtr)bytes);
            if (memory == IntPtr.Zero) return false;
            var locked = GlobalLock(memory);
            if (locked == IntPtr.Zero) return false;
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, locked, text.Length);
                Marshal.WriteInt16(locked, text.Length * 2, 0);
            }
            finally { GlobalUnlock(memory); }
            if (!EmptyClipboard() || SetClipboardData(13, memory) == IntPtr.Zero) return false;
            memory = IntPtr.Zero; // Windows now owns the allocation.
            return true;
        }
        finally
        {
            if (memory != IntPtr.Zero) GlobalFree(memory);
            CloseClipboard();
        }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint f);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint f, IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint f, UIntPtr n);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr h);
}
