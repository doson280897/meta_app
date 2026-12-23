using System.IO;
using System.Runtime.InteropServices;

namespace MetaApp.Core;

/// <summary>Moves a folder to the Recycle Bin as a whole: about a second for 5,000 files, where one file after the other
/// takes a minute, and it can be restored as a whole too.</summary>
public static class RecycleBin
{
    private const uint Silent = 0x4, NoQuestions = 0x10, KeepForUndo = 0x40, NoErrorWindows = 0x400,
        AskBeforeDestroying = 0x4000, UseRecycleBin = 0x80000;

    /// <param name="progress">Gets a part from 0 to 1, from another thread. Within a folder it only moves where there is no Recycle Bin and
    /// the files are really deleted. Otherwise Windows gives nothing between the start and the end.</param>
    /// <returns>Whether the folder is gone.</returns>
    public static Task<bool> MoveAsync(string folder, Action<double> progress)
    {
        var done = new TaskCompletionSource<bool>();
        // The Windows shell needs a thread of this kind.
        var thread = new Thread(() =>
        {
            try { done.SetResult(Move(folder, progress)); }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException) { done.SetResult(!Directory.Exists(folder)); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static bool Move(string folder, Action<double> progress)
    {
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
        try
        {
            // Where there is no Recycle Bin, such as on a network drive, Windows asks before it deletes for good.
            operation.SetOperationFlags(Silent | NoQuestions | KeepForUndo | NoErrorWindows | AskBeforeDestroying | UseRecycleBin);
            operation.Advise(new Sink(progress), out var cookie);
            var id = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(Path.GetFullPath(folder), 0, ref id, out var item);
            operation.DeleteItem(item, null);
            operation.PerformOperations();
            operation.Unadvise(cookie);
        }
        finally { Marshal.FinalReleaseComObject(operation); }
        return !Directory.Exists(folder);
    }

    private sealed class Sink(Action<double> progress) : IFileOperationProgressSink
    {
        private long shown;

        public void UpdateProgress(uint total, uint done)
        {
            if (total == 0 || Environment.TickCount64 - shown < 40) return;
            shown = Environment.TickCount64;
            progress(Math.Min(1, (double)done / total));
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, nint item, nint name) { }
        public void PostRenameItem(uint flags, nint item, nint name, int result, nint created) { }
        public void PreMoveItem(uint flags, nint item, nint target, nint name) { }
        public void PostMoveItem(uint flags, nint item, nint target, nint name, int result, nint created) { }
        public void PreCopyItem(uint flags, nint item, nint target, nint name) { }
        public void PostCopyItem(uint flags, nint item, nint target, nint name, int result, nint created) { }
        public void PreDeleteItem(uint flags, nint item) { }
        public void PostDeleteItem(uint flags, nint item, int result, nint created) { }
        public void PreNewItem(uint flags, nint target, nint name) { }
        public void PostNewItem(uint flags, nint target, nint name, nint template, uint attributes, int result, nint created) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem;

    // The order of the methods is fixed by Windows, so the unused ones have to be here too.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint changes);
        void SetOwnerWindow(nint window);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void MoveItems(nint items, IShellItem target);
        void CopyItem(IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, nint sink);
        void CopyItems(nint items, IShellItem target);
        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
        void DeleteItems(nint items);
        void NewItem(IShellItem target, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, nint sink);
        void PerformOperations();
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, nint item, nint name);
        void PostRenameItem(uint flags, nint item, nint name, int result, nint created);
        void PreMoveItem(uint flags, nint item, nint target, nint name);
        void PostMoveItem(uint flags, nint item, nint target, nint name, int result, nint created);
        void PreCopyItem(uint flags, nint item, nint target, nint name);
        void PostCopyItem(uint flags, nint item, nint target, nint name, int result, nint created);
        void PreDeleteItem(uint flags, nint item);
        void PostDeleteItem(uint flags, nint item, int result, nint created);
        void PreNewItem(uint flags, nint target, nint name);
        void PostNewItem(uint flags, nint target, nint name, nint template, uint attributes, int result, nint created);
        void UpdateProgress(uint total, uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }
}
