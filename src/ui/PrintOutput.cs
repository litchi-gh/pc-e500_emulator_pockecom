// SPDX-License-Identifier: GPL-2.0-or-later
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
namespace PokeCom;

// Moved from src/desktop (2026-12-13): the Windows side of the CE-126P's printer output (PrintOut.cs picks it).

// Where the CE-126P's lines go besides the paper in its window: a USB thermal
// printer written to directly in ESC/POS (the MPT-II needs no driver and has
// no print queue), or any Windows printer through its queue.
internal sealed partial record PrintTarget
{
    // The USB printer class's device interface (GUID_DEVINTERFACE_USBPRINT).
    static readonly Guid UsbPrint = new("28d78fad-5a12-11d1-ae5b-0000f803a8c2");
    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData
    {
        public int Size;
        public Guid Class;
        public int Flags;
        public IntPtr Reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DeviceData
    {
        public int Size;
        public Guid Class;
        public uint Instance;
        public IntPtr Reserved;
    }
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, ref DeviceData device);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr set, ref DeviceData device, uint property, out uint type, byte[] buffer, int size, out int required);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    const uint DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
    const uint SPDRP_DEVICEDESC = 0x00, SPDRP_FRIENDLYNAME = 0x0C;
    static readonly IntPtr InvalidHandle = new(-1);
    /// <summary>今つながっている USB プリンタと、Windows のプリンタの一覧。</summary>
    [SupportedOSPlatform("windows")]
    internal static List<PrintTarget> FindWindows() {
        var found = new List<PrintTarget>();
        try {
            found.AddRange(UsbPrinters());
        } catch (Exception) { }
        try {
            foreach (string name in PrinterSettings.InstalledPrinters)
                found.Add(new(Windows, name, name));
        } catch (Exception) { }
        return found;
    }
    /// <summary>USB プリンタの機器（パスと名前）。</summary>
    static IEnumerable<PrintTarget> UsbPrinters() {
        var guid = UsbPrint;
        IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == InvalidHandle)
            yield break;
        try {
            for (uint i = 0; ; i++) {
                var data = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data))
                    break;
                var device = new DeviceData { Size = Marshal.SizeOf<DeviceData>() };
                SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out int size, ref device);
                if (size <= 0)
                    continue;
                IntPtr detail = Marshal.AllocHGlobal(size);
                string path;
                try {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: its cbSize is 8 on x64, the path follows at 4.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, size, out _, ref device))
                        continue;
                    path = Marshal.PtrToStringUni(detail + 4) ?? "";
                } finally { Marshal.FreeHGlobal(detail); }
                string name = Property(set, ref device, SPDRP_FRIENDLYNAME)
                    ?? Property(set, ref device, SPDRP_DEVICEDESC)
                    ?? "USB printer";
                if (path.Length > 0)
                    yield return new(Usb, path, name);
            }
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    static string? Property(IntPtr set, ref DeviceData device, uint property) {
        var buffer = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(set, ref device, property, out _, buffer, buffer.Length, out int length))
            return null;
        if (length < 2)
            return null;
        string text = System.Text.Encoding.Unicode.GetString(buffer, 0, length).TrimEnd('\0');
        return text.Length > 0 ? text : null;
    }
    // A USB printer's path changes with the port it is plugged into: one that is
    // not there under its path is looked for under its name.
    /// <summary>保存してある送り先を、今の一覧から探す（USB はパスが変わっていれば同じ名前の機器）。</summary>
    internal static PrintTarget? Resolve(PrintTarget? saved, IReadOnlyList<PrintTarget> found) {
        if (saved is null)
            return null;
        return found.FirstOrDefault(t => t.Kind == saved.Kind && t.Id == saved.Id)
            ?? (saved.Kind == Usb ? found.FirstOrDefault(t => t.Kind == Usb && t.Name == saved.Name) : null)
            ?? saved;
    }
}

internal static partial class ThermalRaster
{
    /// <summary>絵の行（height 行 × Bytes バイト、1 が黒）を、白黒のビットマップにする。</summary>
    [SupportedOSPlatform("windows")]
    internal static Bitmap Picture(byte[] rows, int height) {
        var bitmap = new Bitmap(Dots, Math.Max(1, height), PixelFormat.Format1bppIndexed);
        var palette = bitmap.Palette;
        palette.Entries[0] = Color.White;
        palette.Entries[1] = Color.Black;
        bitmap.Palette = palette;
        var whole = new Rectangle(0, 0, Dots, bitmap.Height);
        var bits = bitmap.LockBits(whole, ImageLockMode.WriteOnly, PixelFormat.Format1bppIndexed);
        try {
            for (int y = 0; y < height && (y + 1) * Bytes <= rows.Length; y++)
                Marshal.Copy(rows, y * Bytes, bits.Scan0 + y * bits.Stride, Bytes);
        } finally { bitmap.UnlockBits(bits); }
        return bitmap;
    }
}

// The same lines on an ordinary printer, at the size the CE-126P prints them:
// a character 2 mm wide, a line 4 mm, a glyph dot 0.375 mm (three thermal dots
// at 203 dpi), down the left of the page and on to the next one. Each line is
// drawn as the thermal printer's picture of it: a rectangle for every dot made
// the whole roll hundreds of thousands of shapes for the spooler.
// 1行はサーマルプリンタと同じ絵にして描く（ドットごとの四角では、印刷のデータが巨大になった）。
/// <summary>CE-126P の行を、ふつうのプリンタに実寸（1字 2mm、1行 4mm）で印刷する。</summary>
[SupportedOSPlatform("windows")]
internal static class PagePrint
{
    const float CellMm = 2f, LineMm = 4f, DotMm = CellMm * ThermalRaster.Scale / ThermalRaster.Cell;
    /// <summary>1/100 インチを mm にする倍率（MarginBounds と HardMargin の単位）。</summary>
    const float MmPerHundredthInch = 0.254f;
    /// <summary>印刷の文書を作る（行が尽きるまでページを続ける）。</summary>
    /// <param name="printer">プリンタの名前</param>
    /// <param name="lines">PC-E500 の文字コードの行</param>
    /// <param name="font">ROM の文字フォント（空なら、ふつうの文字で印刷する）</param>
    internal static PrintDocument Document(string printer, IReadOnlyList<byte[]> lines, byte[] font) {
        var document = new PrintDocument {
            DocumentName = "CE-126P",
            PrintController = new StandardPrintController()
        };
        document.PrinterSettings.PrinterName = printer;
        int next = 0;
        document.BeginPrint += (_, _) => next = 0;
        document.PrintPage += (_, e) => {
            var graphics = e.Graphics!;
            graphics.PageUnit = GraphicsUnit.Millimeter;
            // MarginBounds is in hundredths of an inch, from the page's corner; the
            // graphics start at the printable area, which the hard margins offset.
            float left = e.MarginBounds.Left * MmPerHundredthInch - e.PageSettings.HardMarginX * MmPerHundredthInch;
            float top = e.MarginBounds.Top * MmPerHundredthInch - e.PageSettings.HardMarginY * MmPerHundredthInch;
            int perPage = Math.Max(1, (int)(e.MarginBounds.Height * MmPerHundredthInch / LineMm));
            using var ink = new SolidBrush(Color.Black);
            using var text = new Font("Consolas", CellMm * 1.6f, GraphicsUnit.Millimeter);
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            float lineWidth = ThermalRaster.Dots * DotMm / ThermalRaster.Scale;
            for (int row = 0; row < perPage && next < lines.Count; row++, next++) {
                var line = lines[next];
                float y = top + row * LineMm;
                if (font.Length == 0) {
                    graphics.DrawString(new string([.. line.Select(PrinterPaper.ToChar)]), text, ink, left, y);
                    continue;
                }
                using var picture = ThermalRaster.Picture(ThermalRaster.Rows(line, font), ThermalRaster.LineDots);
                graphics.DrawImage(picture, new RectangleF(left, y, lineWidth, LineMm));
            }
            e.HasMorePages = next < lines.Count;
        };
        return document;
    }
}

// Writing to a printer can take its time - a USB write waits for the head, a
// print job for the spooler, and a PDF printer asks for a file name - so it is
// done on a thread of its own, never on the one that runs the machine. A USB
// printer is fed after printing has paused for three seconds, to bring the last
// line out to the cutter, and let go of until the next line. An ordinary
// printer gets the lines gathered since its last job as one job at the same
// pause, so a program's output is one printout, not a sheet per line. Lines
// printed while the target cannot be reached are dropped, as on the device.
// 印字の送り出し：専用のスレッドで送る（エミュレータを止めない）。USB は3秒止まったら紙を送って機器を放す。
// ふつうのプリンタは、3秒止まったら、それまでの行をまとめて1つの印刷にする。送れない間の行は捨てる。
/// <summary>CE-126P の印字を、選んだプリンタへ送る。</summary>
[SupportedOSPlatform("windows")]
internal sealed class PrintOutput : IPrintOut
{
    internal const int IdleMs = 3000;
    abstract record Work;
    sealed record LineWork(byte[] Line, byte[] Font) : Work;
    sealed record SheetWork(byte[][] Lines, byte[] Font) : Work;
    sealed record TargetWork(PrintTarget? Target) : Work;
    sealed record FlushWork(ManualResetEventSlim Done) : Work;
    readonly BlockingCollection<Work> queue = new();
    readonly Thread worker;
    volatile PrintTarget? target;
    /// <summary>今の送り先（null なら送らない）。</summary>
    public PrintTarget? Target => target;
    // Replaceable for the tests, which must not spend the user's paper.
    /// <summary>USB の機器を開く処理（テストでは差し替える）。</summary>
    internal Func<string, Stream> OpenUsb = OpenDevice;
    /// <summary>USB プリンタの機器を書き込み用に開く（テスト用：開けるかを確かめる）。</summary>
    internal static Stream TestOpen(string path) => OpenDevice(path);
    /// <summary>ふつうのプリンタで印刷する処理（テストでは差し替える）。</summary>
    internal Action<PrintDocument> PrintPages = document => document.Print();
    /// <summary>送り出しの状態（エラーなら理由）。</summary>
    public string Status { get; private set; } = L.T("送り先なし", "No printer");
    /// <summary>送り先へ送った行の数。</summary>
    internal int Sent {
        get; private set;
    }
    /// <summary>最後の送り出しが失敗したか。</summary>
    internal bool Failed {
        get; private set;
    }
    // Worker's own state.
    Stream? device;
    bool unfed;
    readonly List<byte[]> job = [];
    byte[] jobFont = [];
    DateTime last, jobStarted;
    PrintTarget? current;
    // A program that prints more often than the pause never paused: nothing came
    // out until it ended. A page's worth, or half a minute, prints all the same.
    // 3秒より短い間隔で印字し続けても、1ページ分（60行）か30秒で印刷する。
    const int JobLines = 60, JobSeconds = 30;
    // A USB write that the printer does not take (out of paper, cover open) gives up
    // after this, instead of holding the thread - and every later line - for good.
    /// <summary>USB の書き込みを待つ時間の上限（ミリ秒）。</summary>
    internal int WriteTimeout = 10000;
    /// <summary>送り出しのスレッドを始める。</summary>
    internal PrintOutput() {
        // STA: a printer that asks where to save (a PDF printer) shows a dialog.
        worker = new Thread(Run) { IsBackground = true, Name = "PokeCom printer" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }
    /// <summary>送り先を変える（前の送り先にたまった分は先に出す）。</summary>
    public void Select(PrintTarget? next) {
        target = next;
        Add(new TargetWork(next));
    }
    /// <summary>印字された1行を送る（送り先がなければ何もしない）。</summary>
    public void Line(byte[] line, byte[] font) {
        if (target is not null)
            Add(new LineWork(line, font));
    }
    /// <summary>紙の全体を今の送り先へ送る。</summary>
    public void Sheet(IReadOnlyList<byte[]> lines, byte[] font) {
        if (lines.Count > 0)
            Add(new SheetWork([.. lines], font));
    }
    /// <summary>たまった分をすぐに出し、終わるまで待つ（テストと終了のため）。</summary>
    public bool Flush(int timeout) {
        using var done = new ManualResetEventSlim();
        if (!Add(new FlushWork(done)))
            return false;
        return done.Wait(timeout);
    }
    bool Add(Work work) {
        try {
            queue.Add(work);
            return true;
        } catch (InvalidOperationException) { return false; }
    }
    void Run() {
        try {
            while (!queue.IsCompleted) {
                if (queue.TryTake(out var work, 200))
                    Do(work);
                else if ((unfed || job.Count > 0) && (DateTime.UtcNow - last).TotalMilliseconds >= IdleMs)
                    Settle();
                bool jobFull = job.Count >= JobLines;
                if (jobFull || (job.Count > 0 && (DateTime.UtcNow - jobStarted).TotalSeconds >= JobSeconds))
                    Settle();
            }
        } catch (InvalidOperationException) { }
        Settle();
    }
    void Do(Work work) {
        switch (work) {
            case TargetWork select:
                Settle();
                current = select.Target;
                Status = current is null ? L.T("送り先なし", "No printer") : L.T("待機中: ", "Ready: ") + current.Label;
                Failed = false;
                break;
            case LineWork line:
                Send([line.Line], line.Font);
                break;
            // Lines waiting for a job go out first: the sheet holds them too, and added
            // to the same job they printed twice.
            case SheetWork sheet:
                Settle();
                Send(sheet.Lines, sheet.Font);
                Settle();
                break;
            case FlushWork flush:
                Settle();
                flush.Done.Set();
                break;
        }
    }
    /// <summary>行を送り先へ（USB はすぐ印字、ふつうのプリンタは印刷にためる）。</summary>
    void Send(IReadOnlyList<byte[]> lines, byte[] font) {
        if (current is null)
            return;
        last = DateTime.UtcNow;
        if (current.Kind == PrintTarget.Windows) {
            if (job.Count == 0)
                jobStarted = DateTime.UtcNow;
            job.AddRange(lines);
            jobFont = font;
            return;
        }
        try {
            if (device is null) {
                device = Open(current);
                Write(ThermalRaster.Reset);
            }
            foreach (var line in lines) {
                Write(font.Length > 0 ? ThermalRaster.Line(line, font) : ThermalRaster.PlainText(line));
                Sent++;
            }
            unfed = true;
            Failed = false;
            Status = L.T($"印字しました（{Sent}行）: ", $"Printed ({Sent} lines): ") + current.Label;
        } catch (Exception ex) {
            // A device that failed is let go of: kept, every later line went to the dead handle.
            Fail(ex);
            unfed = false;
            device?.Dispose();
            device = null;
        }
    }
    // A printer moved to another USB port is there under another path: looked
    // for by its name once, and used from then on.
    /// <summary>USB の送り先を開く（開けなければ、同じ名前の機器を探して開き直す）。</summary>
    Stream Open(PrintTarget at) {
        try {
            return OpenUsb(at.Id);
        } catch (Exception) {
            var moved = PrintTarget.Resolve(at, PrintTarget.FindWindows());
            if (moved is null || moved == at || moved.Kind != PrintTarget.Usb)
                throw;
            var stream = OpenUsb(moved.Id);
            current = moved;
            target = moved;
            Moved?.Invoke(moved);
            return stream;
        }
    }
    /// <summary>USB の送り先が、別の差し込み口（別のパス）で見つかったとき（設定に残すため。送り出しのスレッドから呼ぶ）。</summary>
    public event Action<PrintTarget>? Moved;
    void Write(byte[] bytes) {
        using var cancel = new CancellationTokenSource(WriteTimeout);
        try {
            device!.WriteAsync(bytes, 0, bytes.Length, cancel.Token).GetAwaiter().GetResult();
            device.Flush();
        } catch (OperationCanceledException) {
            throw new IOException(L.T(
                "プリンタが受け付けません（紙切れ、カバーが開いている、など）。",
                "The printer is not taking data (out of paper, cover open...)."));
        }
    }
    /// <summary>止まったときの後始末：USB は紙を送って機器を放し、ふつうのプリンタはためた行を印刷する。</summary>
    void Settle() {
        FeedAndRelease();
        PrintJob();
    }
    void FeedAndRelease() {
        try {
            if (device is not null && unfed)
                Write(ThermalRaster.Feed(ThermalRaster.FeedDots));
        } catch (Exception ex) {
            Fail(ex);
        } finally {
            unfed = false;
            device?.Dispose();
            device = null;
        }
    }
    void PrintJob() {
        if (job.Count == 0 || current is not { Kind: PrintTarget.Windows } printer)
            return;
        var lines = job.ToArray();
        job.Clear();
        try {
            using var document = PagePrint.Document(printer.Id, lines, jobFont);
            PrintPages(document);
            Sent += lines.Length;
            Failed = false;
            Status = L.T($"印刷しました（{lines.Length}行）: ", $"Printed ({lines.Length} lines): ") + printer.Label;
        } catch (Exception ex) { Fail(ex); }
    }
    void Fail(Exception ex) {
        Failed = true;
        Status = L.T("印刷できません: ", "Could not print: ") + ex.Message;
    }
    // A raw write to the printer class's interface, the way the device works
    // with it: no driver, no queue. Shared, so a print queue on it is not blocked.
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    const uint OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    /// <summary>USB プリンタの機器を書き込み用に開く。</summary>
    static Stream OpenDevice(string path) {
        var handle = CreateFileW(
            path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
            OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid) {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException(L.T(
                $"プリンタを開けません（つながっていないか、ほかで使用中。エラー {error}）",
                $"Could not open the printer (not connected, or in use; error {error})"));
        }
        // Overlapped, so a write that hangs can be given up (WriteTimeout).
        return new FileStream(handle, FileAccess.Write, 1, true);
    }
    /// <summary>送り出しを止める（たまった分は出してから）。</summary>
    public void Dispose() {
        queue.CompleteAdding();
        worker.Join(5000);
    }
}
