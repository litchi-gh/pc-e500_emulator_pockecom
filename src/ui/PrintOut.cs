// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// One way in for the window, with the system's own part behind it: on Windows a USB
// printer written to directly and the Windows printers (PrintOutput.cs), on Linux
// /dev/usb/lp* and CUPS (LinuxPrint.cs). The rules are the same on both.
// 窓からは1つの口で使う。後ろはシステムごと：Windows は USB プリンタへの直接の書き込みと Windows のプリンタ（PrintOutput.cs）、
// Linux は /dev/usb/lp* と CUPS（LinuxPrint.cs）。決まりはどちらも同じ。
/// <summary>CE-126P の印字を、選んだプリンタへ送る役。</summary>
internal interface IPrintOut : IDisposable
{
    /// <summary>今の送り先（null なら送らない）。</summary>
    PrintTarget? Target {
        get;
    }
    /// <summary>送り出しの状態（エラーなら理由）。</summary>
    string Status {
        get;
    }
    /// <summary>USB の送り先が、別の差し込み口（別のパス）で見つかったとき（設定に残すため。送り出しのスレッドから呼ぶ）。</summary>
    event Action<PrintTarget>? Moved;
    /// <summary>送り先を変える（前の送り先にたまった分は先に出す）。</summary>
    void Select(PrintTarget? next);
    /// <summary>印字された1行を送る（送り先がなければ何もしない）。</summary>
    void Line(byte[] line, byte[] font);
    /// <summary>紙の全体を今の送り先へ送る。</summary>
    void Sheet(IReadOnlyList<byte[]> lines, byte[] font);
    /// <summary>たまった分をすぐに出し、終わるまで待つ（テストと終了のため）。</summary>
    bool Flush(int timeout);
}

/// <summary>このシステムのプリンタの送り出しと、送り先の一覧。</summary>
internal static class PrintOut
{
    /// <summary>このシステムの送り出しを始める。</summary>
    internal static IPrintOut Open() => OperatingSystem.IsWindows() ? new PrintOutput() : new LinePrinter();
    /// <summary>今つながっている送り先の一覧（このシステムで見つかるもの）。</summary>
    internal static List<PrintTarget> Find() =>
        OperatingSystem.IsWindows() ? PrintTarget.FindWindows() : LinePrinter.Find();
}
