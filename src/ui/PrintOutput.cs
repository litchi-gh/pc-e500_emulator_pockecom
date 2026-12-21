// SPDX-License-Identifier: GPL-2.0-or-later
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
// PrintTarget の続き（HardwareSettings.cs）：Windows で送り先を探す部分。
internal sealed partial record PrintTarget
{
    // The USB printer class's device interface (GUID_DEVINTERFACE_USBPRINT).
    /// <summary>USB プリンタのクラスのデバイスインターフェイス（GUID_DEVINTERFACE_USBPRINT）。</summary>
    static readonly Guid UsbPrint = new("28d78fad-5a12-11d1-ae5b-0000f803a8c2");
    /// <summary>デバイスインターフェイス1つ（SP_DEVICE_INTERFACE_DATA）。Size に構造体の大きさを入れて渡す。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData
    {
        /// <summary>構造体の大きさ（バイト）。</summary>
        public int Size;
        /// <summary>インターフェイスのクラス。</summary>
        public Guid Class;
        /// <summary>SPINT_ のフラグ。</summary>
        public int Flags;
        /// <summary>Windows が使う。</summary>
        public IntPtr Reserved;
    }
    /// <summary>機器1つ（SP_DEVINFO_DATA）。Size に構造体の大きさを入れて渡す。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct DeviceData
    {
        /// <summary>構造体の大きさ（バイト）。</summary>
        public int Size;
        /// <summary>機器のセットアップクラス。</summary>
        public Guid Class;
        /// <summary>機器のインスタンスのハンドル。</summary>
        public uint Instance;
        /// <summary>Windows が使う。</summary>
        public IntPtr Reserved;
    }
    /// <summary>クラスの機器の一覧を作る（setupapi の SetupDiGetClassDevsW）。</summary>
    /// <param name="guid">クラス（ここでは <see cref="UsbPrint"/>）。</param>
    /// <param name="enumerator">列挙子（使わないので <see cref="IntPtr.Zero"/>）。</param>
    /// <param name="parent">親のウィンドウ（<see cref="IntPtr.Zero"/>）。</param>
    /// <param name="flags">DIGCF_ のフラグ。</param>
    /// <returns>一覧のハンドル。失敗なら <see cref="InvalidHandle"/>。使い終わったら <see cref="SetupDiDestroyDeviceInfoList"/> で放す。</returns>
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, IntPtr enumerator, IntPtr parent, uint flags);
    /// <summary>一覧の index 番目のデバイスインターフェイスを読む。</summary>
    /// <param name="set">一覧のハンドル。</param>
    /// <param name="device">機器を限るなら、その機器（限らないので <see cref="IntPtr.Zero"/>）。</param>
    /// <param name="guid">インターフェイスのクラス。</param>
    /// <param name="index">番号（0 から）。</param>
    /// <param name="data">読んだインターフェイス（Size を入れて渡す）。</param>
    /// <returns>読めたか（番号が尽きれば <c>false</c>）。</returns>
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
    /// <summary>デバイスインターフェイスのパスを読む（SP_DEVICE_INTERFACE_DETAIL_DATA_W）。</summary>
    /// <param name="set">一覧のハンドル。</param>
    /// <param name="data">インターフェイス。</param>
    /// <param name="detail">入れ先（<see cref="IntPtr.Zero"/> なら要る大きさだけを返す）。</param>
    /// <param name="size">入れ先の大きさ（バイト）。</param>
    /// <param name="required">要る大きさ（バイト）。</param>
    /// <param name="device">そのインターフェイスの機器（Size を入れて渡す）。</param>
    /// <returns>読めたか。</returns>
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, ref DeviceData device);
    /// <summary>機器のレジストリの値（名前など）を読む。</summary>
    /// <param name="set">一覧のハンドル。</param>
    /// <param name="device">機器。</param>
    /// <param name="property">読む値（SPDRP_ の値）。</param>
    /// <param name="type">値のレジストリの型。</param>
    /// <param name="buffer">入れ先。</param>
    /// <param name="size">入れ先の大きさ（バイト）。</param>
    /// <param name="required">値の大きさ（バイト）。</param>
    /// <returns>読めたか。</returns>
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr set, ref DeviceData device, uint property, out uint type, byte[] buffer, int size, out int required);
    /// <summary>機器の一覧を放す。</summary>
    /// <param name="set">一覧のハンドル。</param>
    /// <returns>放せたか。</returns>
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    /// <summary>SetupDiGetClassDevsW のフラグ：つながっている機器だけ、デバイスインターフェイスで探す。</summary>
    const uint DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
    /// <summary>SetupDiGetDeviceRegistryPropertyW で読む値：機器の説明、表示名。</summary>
    const uint SPDRP_DEVICEDESC = 0x00, SPDRP_FRIENDLYNAME = 0x0C;
    /// <summary>失敗を表すハンドル（INVALID_HANDLE_VALUE）。</summary>
    static readonly IntPtr InvalidHandle = new(-1);
    /// <summary>今つながっている USB プリンタと、Windows のプリンタの一覧。</summary>
    /// <remarks>USB プリンタが先。どちらかが読めなくても、読めた分を返す。</remarks>
    /// <returns>見つかった送り先。なければ空のリスト。</returns>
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
    /// <returns>つながっている USB プリンタ（名前は表示名、なければ説明、なければ "USB printer"）。</returns>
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
    /// <summary>機器のレジストリの文字の値を読む。</summary>
    /// <param name="set">一覧のハンドル。</param>
    /// <param name="device">機器。</param>
    /// <param name="property">読む値（SPDRP_ の値）。</param>
    /// <returns>値の文字。読めないか空なら null。</returns>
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
    /// <param name="saved">設定に残した送り先（null なら null を返す）。</param>
    /// <param name="found">今の一覧。</param>
    /// <returns>一覧の中の同じ送り先。見つからなければ <paramref name="saved"/> のまま。</returns>
    internal static PrintTarget? Resolve(PrintTarget? saved, IReadOnlyList<PrintTarget> found) {
        if (saved is null)
            return null;
        return found.FirstOrDefault(t => t.Kind == saved.Kind && t.Id == saved.Id)
            ?? (saved.Kind == Usb ? found.FirstOrDefault(t => t.Kind == Usb && t.Name == saved.Name) : null)
            ?? saved;
    }
}

// ThermalRaster の続き（ThermalRaster.cs）：Windows で絵をビットマップにする部分。
internal static partial class ThermalRaster
{
    /// <summary>絵の行（height 行 × Bytes バイト、1 が黒）を、白黒のビットマップにする。</summary>
    /// <param name="rows">絵（<see cref="Rows"/> の形）。</param>
    /// <param name="height">行の数（0 なら高さ 1 の白いビットマップ）。</param>
    /// <returns>横 <see cref="Dots"/> ドットの 1 ビットのビットマップ。呼んだ側が Dispose する。</returns>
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
    /// <summary>1字の幅、1行の高さ、字の1ドット（mm）。</summary>
    const float CellMm = 2f, LineMm = 4f, DotMm = CellMm * ThermalRaster.Scale / ThermalRaster.Cell;
    /// <summary>1/100 インチを mm にする倍率（MarginBounds と HardMargin の単位）。</summary>
    const float MmPerHundredthInch = 0.254f;
    /// <summary>印刷の文書を作る（行が尽きるまでページを続ける）。</summary>
    /// <param name="printer">プリンタの名前</param>
    /// <param name="lines">PC-E500 の文字コードの行</param>
    /// <param name="font">ROM の文字フォント（空なら、ふつうの文字で印刷する）</param>
    /// <returns>印刷の文書。呼んだ側が Print し、Dispose する。</returns>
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

/// <summary>CE-126P の印字を、USB のサーマルプリンタか Windows のプリンタへ送る（送り方は <see cref="PrintWorker"/>）。</summary>
[SupportedOSPlatform("windows")]
internal sealed class PrintOutput() : PrintWorker(OpenDevice)
{
    /// <summary>USB プリンタの機器を書き込み用に開く（テスト用：開けるかを確かめる）。</summary>
    /// <param name="path">機器のパス（<see cref="PrintTarget.Id"/>）。</param>
    /// <returns>書き込み用のストリーム。呼んだ側が Dispose する。</returns>
    /// <exception cref="IOException">開けないとき（つながっていない、ほかで使用中）。</exception>
    internal static Stream TestOpen(string path) => OpenDevice(path);
    // Replaceable for the tests, which must not spend the user's paper.
    /// <summary>ふつうのプリンタで印刷する処理（テストでは差し替える）。</summary>
    internal Action<PrintDocument> PrintPages = document => document.Print();
    // A printer moved to another USB port is there under another path: looked
    // for by its name once, and used from then on.
    /// <summary>USB の送り先を開く（開けなければ、同じ名前の機器を探して開き直す）。</summary>
    /// <remarks>別のパスで見つかれば、それを今の送り先にする（<see cref="PrintWorker.MoveTo"/>）。</remarks>
    /// <param name="at">送り先。</param>
    /// <returns>書き込み用のストリーム。</returns>
    /// <exception cref="IOException">どちらのパスでも開けないとき（<see cref="PrintWorker.OpenUsb"/> の例外がそのまま出る）。</exception>
    protected override Stream Open(PrintTarget at) {
        try {
            return OpenUsb(at.Id);
        } catch (Exception) {
            var moved = PrintTarget.Resolve(at, PrintTarget.FindWindows());
            if (moved is null || moved == at || moved.Kind != PrintTarget.Usb)
                throw;
            var stream = OpenUsb(moved.Id);
            MoveTo(moved);
            return stream;
        }
    }
    /// <inheritdoc/>
    protected override void Print(PrintTarget printer, byte[][] lines, byte[] font) {
        using var document = PagePrint.Document(printer.Id, lines, font);
        PrintPages(document);
    }
    // A raw write to the printer class's interface, the way the device works
    // with it: no driver, no queue. Shared, so a print queue on it is not blocked.
    /// <summary>ファイルや機器を開く（kernel32 の CreateFileW）。</summary>
    /// <param name="name">パス。</param>
    /// <param name="access">GENERIC_ のアクセス。</param>
    /// <param name="share">FILE_SHARE_ の共有。</param>
    /// <param name="security">セキュリティ属性（<see cref="IntPtr.Zero"/>）。</param>
    /// <param name="creation">開き方（<see cref="OPEN_EXISTING"/>）。</param>
    /// <param name="flags">FILE_FLAG_ のフラグ。</param>
    /// <param name="template">テンプレート（<see cref="IntPtr.Zero"/>）。</param>
    /// <returns>ハンドル。失敗なら IsInvalid のハンドル。</returns>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    /// <summary>CreateFileW の値：書き込み、読み・書きの共有を許す。</summary>
    const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    /// <summary>CreateFileW の値：実在するものだけ開く、非同期（書き込みをあきらめられるように）。</summary>
    const uint OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    /// <summary>USB プリンタの機器を書き込み用に開く。</summary>
    /// <param name="path">機器のパス。</param>
    /// <returns>非同期の書き込み用のストリーム。</returns>
    /// <exception cref="IOException">開けないとき（つながっていない、ほかで使用中）。</exception>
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
}
