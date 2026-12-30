using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.CSharp.RuntimeBinder;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko.Tables;

/// <summary>Rows of a file that belong to one number, such as an invoice, and the cells to color in each. Rows and columns count from 1, as in Excel.</summary>
public sealed record ExcelPlace(string Path, string Sheet, IReadOnlyList<int> Rows, IReadOnlyList<ColoredCell> Colored, int NumberColumn, string Number);

/// <summary>The same colors as in the list of results: red is different, yellow is missing, blue is a remark.</summary>
public enum CellColor { Red, Yellow, Blue }

public readonly record struct ColoredCell(int Column, CellColor Color);

/// <summary>Goes to rows in Excel. A file that is open already is used as it is. It colors cells there, which isn't saved.</summary>
public static class ExcelRows
{
    private const int Normal = -4143, Minimized = -4140; // XlWindowState
    private static readonly int[] Busy = [unchecked((int)0x80010001), unchecked((int)0x8001010A), unchecked((int)0x800AC472)];

    /// <summary>The files that were opened here, each with its window. Files that the user opened aren't in it.</summary>
    private static readonly ConcurrentDictionary<string, nint> opened = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<uint> started = []; // Excel itself, by its process.

    public static bool HasOpened => opened.Values.Any(IsWindow);

    /// <summary>Shows one file where its window is, or two in the halves of the screen that the owner is on.</summary>
    /// <returns>Something the user should know, or an empty text.</returns>
    public static Task<string> ShowAsync(IReadOnlyList<ExcelPlace> places, nint owner) => RunAsync(() => Show(places, owner));

    /// <summary>Closes the files that were opened here, and Excel when it was started for them and has no others.</summary>
    public static Task<string> CloseAsync() => RunAsync(Close);

    private static Task<string> RunAsync(Func<string> work)
    {
        // Excel wants to be used from a thread of this kind, and it can take seconds to start.
        var done = new TaskCompletionSource<string>();
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (COMException error) when (Busy.Contains(error.HResult)) { done.SetResult(T("Excel is busy. Finish what is open there, such as a cell that is being edited, and try again.")); }
            catch (Exception error) { done.SetResult(F($"Excel reports a problem. {error.Message}")); }
            // Excel only ends when nobody holds on to it.
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }) { IsBackground = true, Name = "Excel" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Waits up to five seconds while Excel does something else.</summary>
    private static T Patiently<T>(Func<T> action)
    {
        for (var tries = 0; ; tries++)
        {
            try { return action(); }
            catch (COMException error) when (tries < 20 && Busy.Contains(error.HResult)) { Thread.Sleep(250); }
        }
    }

    private static string Show(IReadOnlyList<ExcelPlace> places, nint owner)
    {
        if (places.FirstOrDefault(p => !File.Exists(p.Path)) is { } gone) return F($"{Path.GetFileName(gone.Path)} isn't there any more.");
        if (Type.GetTypeFromProgID("Excel.Application") is not { } excel)
        {
            foreach (var place in places) AppInfo.Open(place.Path);
            return T("This PC doesn't have Excel, so the files were opened without going to the row.");
        }
        var halves = places.Count == 2 ? Halves(WorkArea(owner)) : [];
        var (remarks, windows) = (new List<string>(), new List<(nint Handle, Action Paint)>());
        for (var i = 0; i < places.Count; i++)
        {
            var (place, area) = (places[i], halves.Length > 0 ? halves[i] : (Area?)null);
            var (window, paint, remark) = Patiently(() => GoTo(excel, place, area));
            windows.Add((window, paint));
            if (remark.Length > 0) remarks.Add($"{Path.GetFileName(place.Path)}: {remark}");
        }
        // The first one is in front at the end. In the other one Excel doesn't show the chosen row until something moves.
        foreach (var (window, _) in windows.AsEnumerable().Reverse()) SetForegroundWindow(window);
        if (windows.Count == 2)
        {
            Thread.Sleep(150);
            try { windows[1].Paint(); }
            catch (COMException error) when (Busy.Contains(error.HResult)) { }
        }
        return string.Join("  ·  ", remarks);
    }

    private static (nint Window, Action Paint, string Remark) GoTo(Type excel, ExcelPlace place, Area? area)
    {
        var open = FindOpen(place.Path);
        dynamic book = open ?? Open(excel, place.Path);
        // What the user changed still has to be saved, but not what happens here.
        var isSaved = open is null || (bool)book.Saved;
        if (!(bool)book.Application.Visible) book.Application.Visible = true;
        dynamic window = book.Windows[1];
        if ((int)window.WindowState == Minimized || area is not null) window.WindowState = Normal;
        var handle = (nint)(int)window.Hwnd;
        if (opened.TryGetValue(place.Path, out var known) && known == 0) opened[place.Path] = handle;
        if (area is { } half) Put(handle, half);

        dynamic sheet = place.Sheet.Length > 0 ? book.Worksheets[place.Sheet] : book.Worksheets[1];
        dynamic used = sheet.UsedRange;
        var end = Math.Max(2, (int)used.Row + (int)used.Rows.Count - 1); // One cell alone wouldn't be a list.
        object?[,] numbers = sheet.Range[sheet.Cells[1, place.NumberColumn], sheet.Cells[end, place.NumberColumn]].Value2;
        var rows = Find([.. numbers.Cast<object?>()], place.Rows, place.Number);
        Mark(book, sheet, rows, place.Colored);
        if (isSaved) book.Saved = true;
        book.Activate();
        sheet.Activate();
        if (rows.Count == 0)
            return (handle, () => { }, F($"{place.Number} is no longer in row {place.Rows[0]}. If you changed the file, save it and read the files again."));
        var first = rows.Min();
        // The whole row is chosen, and in it the first cell with a color.
        sheet.Range[string.Join(",", rows.Select(r => $"{r}:{r}"))].Select();
        sheet.Cells[first, place.Colored.Count > 0 ? place.Colored[0].Column : place.NumberColumn].Activate();
        var top = Math.Max(1, first - 5);
        window.ScrollRow = top;

        return (handle, () => { window.ScrollRow = top + 1; window.ScrollRow = top; }, (bool)sheet.Rows[first].Hidden ? F($"row {first} is hidden by a filter.") : "");
    }

    /// <summary>A condition that is always true. It has no function, because Excel wants their names in the language of the PC.</summary>
    private const string Always = "=\"Tooliko\"=\"Tooliko\"";

    /// <summary>Colors cells, and turns the ones of the last time back. A condition does this without touching the colors that a cell has itself.</summary>
    private static void Mark(dynamic book, dynamic sheet, IReadOnlyList<int> rows, IReadOnlyList<ColoredCell> cells)
    {
        try
        {
            Unmark(sheet);
            if (IsSavedByItself(book)) return;
            foreach (var row in rows)
                foreach (var (column, color) in cells)
                {
                    dynamic mark = sheet.Cells[row, column].FormatConditions.Add(Expression, Type.Missing, Always);
                    mark.SetFirstPriority();
                    mark.Interior.Color = color switch { CellColor.Yellow => 0x15CCFA, CellColor.Blue => 0xEB6325, _ => 0x2626DC }; // Blue, green, red.
                    mark.Font.Color = color == CellColor.Yellow ? 0x000000 : 0xFFFFFF;
                    mark.Font.Bold = true;
                }
        }
        // A protected sheet can't be colored, but it can be shown.
        catch (COMException error) when (!Busy.Contains(error.HResult)) { }
    }

    private const int Expression = 2; // XlFormatConditionType

    private static void Unmark(dynamic sheet)
    {
        dynamic all = sheet.Cells.FormatConditions;
        for (var i = (int)all.Count; i > 0; i--)
            if ((int)all[i].Type == Expression && (string)all[i].Formula1 == Always) all[i].Delete();
    }

    /// <summary>Files in OneDrive can be saved all the time, and the colors would be saved too.</summary>
    private static bool IsSavedByItself(dynamic book)
    {
        try { return (bool)book.AutoSaveOn; }
        catch (Exception error) when (error is RuntimeBinderException or COMException) { return false; } // An older Excel.
    }

    /// <summary>The rows of a number now. The file may have been sorted or changed since it was read.</summary>
    /// <param name="column">The cells of the column from row 1 on.</param>
    /// <returns>Nothing when it can't be told for sure.</returns>
    internal static IReadOnlyList<int> Find(IReadOnlyList<object?> column, IReadOnlyList<int> rows, string number)
    {
        if (rows.All(r => r <= column.Count && IsNumber(column[r - 1], number))) return rows;
        var found = Enumerable.Range(1, column.Count).Where(r => IsNumber(column[r - 1], number)).ToList();
        // One supplier can use both 77 and 0077.
        if (found.Count > rows.Count) found.RemoveAll(r => TextOf(column[r - 1]) != number);
        return found.Count == rows.Count ? found : [];
    }

    private static string TextOf(object? cell) => cell is double value && Math.Abs(value) < 1e20 ? Values.Text((decimal)value) : cell?.ToString()?.Trim() ?? "";

    internal static bool IsNumber(object? cell, string number) => Values.Key(TextOf(cell)) == Values.Key(number);

    private static string Close()
    {
        var programs = new List<object>();
        foreach (var (path, window) in opened)
        {
            var isClosed = Patiently(() =>
            {
                // The user may have closed it, and opened it again.
                if (!IsWindow(window) || FindOpen(path) is not { } found || (nint)(int)((dynamic)found).Windows[1].Hwnd != window) return true;
                dynamic book = found;
                programs.Add((object)book.Application);
                var isSaved = (bool)book.Saved;
                // What the user changed can be saved, but without the colors.
                for (var i = 1; i <= (int)book.Worksheets.Count; i++)
                {
                    try { Unmark(book.Worksheets[i]); }
                    catch (COMException error) when (!Busy.Contains(error.HResult)) { } // Protected, so it has none.
                }
                if (isSaved) book.Close(false);
                else
                {
                    // Excel asks whether to save.
                    SetForegroundWindow(window);
                    book.Close();
                }
                return FindOpen(path) is null;
            });
            if (isClosed) opened.TryRemove(path, out _);
        }
        if (Type.GetTypeFromProgID("Excel.Application") is { } excel && Patiently(() => Running(excel)) is { } running) programs.Add(running);
        foreach (dynamic program in programs)
            Patiently(() =>
            {
                // Asks a program only once, because it is gone after this.
                if (started.Count == 0 || (int)program.Workbooks.Count > 0 || !started.Remove(ProcessOf((nint)(int)program.Hwnd))) return false;
                program.Quit();
                return true;
            });
        return "";
    }

    /// <summary>The Excel that the user sees. A hidden one belongs to another program.</summary>
    private static object? Running(Type excel)
    {
        try
        {
            GetActiveObject(excel.GUID, 0, out var active);
            return (bool)((dynamic)active).Visible ? active : null;
        }
        catch (COMException error) when (!Busy.Contains(error.HResult)) { return null; }
    }

    private static uint ProcessOf(nint window) => GetWindowThreadProcessId(window, out var process) == 0 ? 0 : process;

    private static object Open(Type excel, string path)
    {
        if (Running(excel) is { } running) return OpenIn(running);
        dynamic program = Activator.CreateInstance(excel)!;
        try
        {
            program.Visible = true;
            program.UserControl = true; // It stays open when this app lets go of it.
            started.Add(ProcessOf((nint)(int)program.Hwnd));
            return OpenIn(program);
        }
        catch
        {
            program.Quit();
            throw;
        }

        // A CSV file is split as in Excel itself, with the separator of this PC.
        object OpenIn(dynamic app)
        {
            object book = app.Workbooks.Open(path, Local: true);
            opened[path] = 0; // Its window follows.
            return book;
        }
    }

    /// <summary>Windows keeps a list of the documents that programs have open.</summary>
    private static object? FindOpen(string path)
    {
        GetRunningObjectTable(0, out var table);
        CreateBindCtx(0, out var context);
        table.EnumRunning(out var all);
        var one = new IMoniker[1];
        while (all.Next(1, one, 0) == 0)
        {
            string name;
            try { one[0].GetDisplayName(context, null, out name); }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException or NotImplementedException) { continue; }
            if (name.Equals(path, StringComparison.OrdinalIgnoreCase) && table.GetObject(one[0], out var found) == 0) return found;
        }
        return null;
    }

    // ---- Windows

    internal readonly record struct Area(int Left, int Top, int Right, int Bottom);

    /// <summary>The left and the right half.</summary>
    internal static Area[] Halves(Area screen)
    {
        var middle = screen.Left + (screen.Right - screen.Left) / 2;
        return [screen with { Right = middle }, screen with { Left = middle }];
    }

    private static Area WorkArea(nint window)
    {
        var screen = new Screen { Size = Marshal.SizeOf<Screen>() };
        return GetMonitorInfo(MonitorFromWindow(window, 2), ref screen) ? screen.Work : new(0, 0, 1280, 720);
    }

    private static void Put(nint window, Area area)
    {
        Move(area);
        // A window is a bit larger than it looks, which would leave a gap between the two.
        if (DwmGetWindowAttribute(window, 9, out var seen, Marshal.SizeOf<Area>()) != 0 || !GetWindowRect(window, out var real)) return;
        Move(new(area.Left - (seen.Left - real.Left), area.Top - (seen.Top - real.Top), area.Right + (real.Right - seen.Right), area.Bottom + (real.Bottom - seen.Bottom)));
        void Move(Area to) => SetWindowPos(window, 0, to.Left, to.Top, to.Right - to.Left, to.Bottom - to.Top, 0x0014); // Not in front yet.
    }

    [StructLayout(LayoutKind.Sequential)] private struct Screen { public int Size; public Area Whole, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Area area);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref Screen info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out Area value, int size);
    [DllImport("ole32.dll", PreserveSig = false)] private static extern void GetRunningObjectTable(int reserved, out IRunningObjectTable table);
    [DllImport("ole32.dll", PreserveSig = false)] private static extern void CreateBindCtx(int reserved, out IBindCtx context);
    [DllImport("oleaut32.dll", PreserveSig = false)] private static extern void GetActiveObject(in Guid program, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] out object found);
}
