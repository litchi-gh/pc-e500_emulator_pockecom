// SPDX-License-Identifier: GPL-2.0-or-later
// Moved from src/avalonia/PrinterWindow.cs (2026-12-13): the Linux side of the CE-126P's printer output.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
namespace PokeCom;

// The same rules as the Windows side (PrintOutput.cs): a thread of its own writes, a USB
// thermal printer gets each line at once and is fed and let go of after three
// seconds of quiet, and an ordinary printer (CUPS) gets the lines gathered
// since its last job as one job at the same pause.
/// <summary>CE-126P の印字を、USB のサーマルプリンタ（/dev/usb/lp*）か CUPS のプリンタへ送る。</summary>
internal sealed class LinePrinter : IPrintOut
{
    /// <summary>
    /// 印字が止まってから紙を送るか印刷ジョブを出すまでの時間（ミリ秒）、1つのジョブにまとめる最大の行数と、最初の行からの最大の秒数。
    /// </summary>
    const int IdleMs = 3000, JobLines = 60, JobSeconds = 30;
    /// <summary>送り出しのスレッドにさせる仕事の待ち行列。</summary>
    readonly BlockingCollection<Action> queue = new();
    /// <summary>送り出しのスレッド（<see cref="Run"/>）。</summary>
    readonly Thread worker;
    /// <summary>ウィンドウで選んだ送り先（どのスレッドからも読む）。</summary>
    volatile PrintTarget? target;
    /// <inheritdoc/>
    public PrintTarget? Target => target;
    /// <inheritdoc/>
    public string Status { get; private set; } = L.T("送り先なし", "No printer");
    /// <summary>送り出しのスレッドが使っている送り先（そのスレッドだけで使う）。</summary>
    PrintTarget? current;
    /// <summary>開いている USB プリンタ（/dev/usb/lp*）。手放している間は null。</summary>
    FileStream? device;
    /// <summary>USB プリンタに印字したあと、まだ紙を送っていないか。</summary>
    bool unfed;
    /// <summary>CUPS のプリンタへ1つの印刷ジョブとして出す、たまった行。</summary>
    readonly List<byte[]> job = [];
    /// <summary>たまった行を描くフォント。</summary>
    byte[] jobFont = [];
    /// <summary>最後に行を受けた時刻と、たまったジョブの最初の行の時刻（UTC）。</summary>
    DateTime last, jobStarted;
    /// <summary>今までに送った行数（状態の表示に使う）。</summary>
    int sent;
    /// <summary>送り出しのスレッドを始める（送り先はまだない。<see cref="Select"/> で決める）。</summary>
    internal LinePrinter() {
        worker = new Thread(Run) { IsBackground = true, Name = "PokeCom printer" };
        worker.Start();
    }
    /// <summary>今つながっている USB プリンタと、CUPS のプリンタの一覧。</summary>
    /// <remarks>USB は /dev/usb/lp*（名前は sysfs の product）、CUPS は <c>lpstat -e</c> の答え（5 秒まで待つ）。CUPS のプリンタの種類は <see cref="PrintTarget.Windows"/>。</remarks>
    /// <returns>見つかった送り先（Linux 以外や、何もなければ空）。</returns>
    internal static List<PrintTarget> Find() {
        var found = new List<PrintTarget>();
        if (!OperatingSystem.IsLinux())
            return found;
        try {
            if (Directory.Exists("/dev/usb"))
                foreach (string path in Directory.GetFiles("/dev/usb", "lp*").Order()) {
                    string name = Path.GetFileName(path);
                    try {
                        name = File.ReadAllText($"/sys/class/usbmisc/{name}/device/../product").Trim();
                    } catch (Exception) { }
                    found.Add(new(PrintTarget.Usb, path, name));
                }
        } catch (Exception) { }
        try {
            var lpstatStart = new ProcessStartInfo("lpstat", "-e") {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var lpstat = Process.Start(lpstatStart);
            if (lpstat is not null) {
                string text = lpstat.StandardOutput.ReadToEnd();
                if (lpstat.WaitForExit(5000)) {
                    var split = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
                    var names = text.Split('\n', split);
                    foreach (string name in names)
                        found.Add(new(PrintTarget.Windows, name, name));
                }
            }
        } catch (Exception) { }
        return found;
    }
    /// <summary>送り出しのスレッドに仕事を渡す。</summary>
    /// <param name="work">させる仕事。</param>
    /// <returns>渡せたか（閉じたあとなら <c>false</c>）。</returns>
    bool Post(Action work) {
        try {
            queue.Add(work);
            return true;
        } catch (InvalidOperationException) { return false; }
    }
    /// <summary>USB の送り先が別のパスで見つかったとき（Linux では探し直さないので、起きない）。</summary>
    public event Action<PrintTarget>? Moved { add { } remove { } }
    /// <summary>送り先を変える（前の送り先にたまった分は先に出す）。</summary>
    /// <param name="next">新しい送り先。null なら送るのをやめる。</param>
    public void Select(PrintTarget? next) {
        target = next;
        Post(() => {
            Settle();
            current = next;
            Status = next is null ? L.T("送り先なし", "No printer") : L.T("待機中: ", "Ready: ") + next.Label;
        });
    }
    /// <summary>印字された1行を送る（送り先がなければ何もしない）。</summary>
    /// <param name="line">PC-E500 の文字コードの1行。</param>
    /// <param name="font">ROM の文字フォント（空なら ASCII の文字で送る）。</param>
    public void Line(byte[] line, byte[] font) {
        if (target is not null)
            Post(() => Send([line], font));
    }
    /// <summary>紙の全体を今の送り先へ送る。</summary>
    /// <param name="lines">紙の行（古い順）。呼んだときに写すので、あとで変わってよい。</param>
    /// <param name="font">ROM の文字フォント。</param>
    public void Sheet(IReadOnlyList<byte[]> lines, byte[] font) {
        byte[][] copy = [.. lines];
        if (copy.Length > 0)
            Post(() => {
                Settle();
                Send(copy, font);
                Settle();
            });
    }
    /// <summary>たまった分をすぐに出し、終わるまで待つ（プログラムの終了時に使う）。</summary>
    /// <param name="timeout">待つ長さの上限（ミリ秒）。</param>
    /// <returns>出し終えたか、送り先がなければ <c>true</c>。時間切れか閉じたあとなら <c>false</c>。</returns>
    public bool Flush(int timeout) {
        if (target is null)
            return true;
        using var done = new ManualResetEventSlim();
        return Post(() => {
            Settle();
            done.Set();
        }) && done.Wait(timeout);
    }
    /// <summary>
    /// 送り出しのスレッドの本体：仕事を順にこなし、印字が止まって <see cref="IdleMs"/> たつか、
    /// たまったジョブが行数か時間の上限に達したら出し切る。
    /// </summary>
    void Run() {
        try {
            while (!queue.IsCompleted) {
                if (queue.TryTake(out var work, 200))
                    work();
                else if ((unfed || job.Count > 0) && (DateTime.UtcNow - last).TotalMilliseconds >= IdleMs)
                    Settle();
                bool jobFull = job.Count >= JobLines;
                if (jobFull || (job.Count > 0 && (DateTime.UtcNow - jobStarted).TotalSeconds >= JobSeconds))
                    Settle();
            }
        } catch (InvalidOperationException) { }
        Settle();
    }
    /// <summary>行を今の送り先へ送る：USB ならすぐ書き、CUPS ならジョブにためる。</summary>
    /// <remarks>送り出しのスレッドから呼ぶ。USB に書けなければ状態に理由を入れ、プリンタを手放す。</remarks>
    /// <param name="lines">送る行。</param>
    /// <param name="font">ROM の文字フォント（空なら ASCII の文字で送る）。</param>
    void Send(IReadOnlyList<byte[]> lines, byte[] font) {
        if (current is null)
            return;
        last = DateTime.UtcNow;
        if (current.Kind == PrintTarget.Windows) {
            if (job.Count == 0)
                jobStarted = last;
            job.AddRange(lines);
            jobFont = font;
            return;
        }
        try {
            if (device is null) {
                device = new FileStream(current.Id, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1);
                device.Write(ThermalRaster.Reset);
            }
            foreach (var line in lines) {
                device.Write(font.Length > 0 ? ThermalRaster.Line(line, font) : ThermalRaster.PlainText(line));
                device.Flush();
                sent++;
            }
            unfed = true;
            Status = L.T($"印字しました（{sent}行）: ", $"Printed ({sent} lines): ") + current.Label;
        } catch (Exception ex) {
            Fail(ex);
            unfed = false;
            Drop();
        }
    }
    /// <summary>USB プリンタを閉じる（閉じるときの失敗は無視する）。</summary>
    void Drop() {
        try {
            device?.Dispose();
        } catch (Exception) { }
        device = null;
    }
    /// <summary>USB のプリンタは紙を送って手放し、CUPS のプリンタにはたまった行を1つのジョブとして出す。</summary>
    void Settle() {
        FeedAndRelease();
        PrintJob();
    }
    /// <summary>USB プリンタに印字したあとなら紙を <see cref="ThermalRaster.FeedDots"/> ドット送り、プリンタを閉じる。</summary>
    void FeedAndRelease() {
        try {
            if (device is not null && unfed) {
                device.Write(ThermalRaster.Feed(ThermalRaster.FeedDots));
                device.Flush();
            }
        } catch (Exception ex) {
            Fail(ex);
        } finally {
            unfed = false;
            Drop();
        }
    }
    /// <summary>たまった行を PBM の絵（横 384 ドット、203 dpi）にし、<c>lp</c> で CUPS のプリンタへ1つのジョブとして出す。</summary>
    /// <remarks>lp が失敗すれば状態に理由を入れる。一時ファイルは出したあと消す。</remarks>
    void PrintJob() {
        if (job.Count == 0 || current is not { Kind: PrintTarget.Windows } printer)
            return;
        var lines = job.ToArray();
        job.Clear();
        string file = Path.Combine(Path.GetTempPath(), "pc-e500-" + Guid.NewGuid().ToString("N") + ".pbm");
        try {
            // The thermal printer's picture of the lines, at its own 203 dpi: a character is 2 mm wide.
            using (var pbm = File.Create(file)) {
                int height = lines.Length * ThermalRaster.LineDots;
                pbm.Write(Encoding.ASCII.GetBytes($"P4\n{ThermalRaster.Dots} {height}\n"));
                foreach (var line in lines)
                    pbm.Write(ThermalRaster.Rows(line, jobFont));
            }
            var start = new ProcessStartInfo("lp") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in (string[])["-d", printer.Id, "-t", "CE-126P", "-o", "ppi=203", file])
                start.ArgumentList.Add(arg);
            using var lp = Process.Start(start)!;
            string error = lp.StandardError.ReadToEnd();
            lp.WaitForExit(30000);
            if (lp.ExitCode != 0)
                throw new IOException(error.Trim());
            sent += lines.Length;
            Status = L.T($"印刷しました（{lines.Length}行）: ", $"Printed ({lines.Length} lines): ") + printer.Label;
        } catch (Exception ex) {
            Fail(ex);
        } finally {
            try {
                File.Delete(file);
            } catch (Exception) { }
        }
    }
    /// <summary>状態を「印刷できません」に理由を続けた文にする。</summary>
    /// <param name="ex">起きた例外。</param>
    void Fail(Exception ex) => Status = L.T("印刷できません: ", "Could not print: ") + ex.Message;
    /// <summary>仕事の受け付けを終え、残りを出し切るのを最大5秒待つ。</summary>
    public void Dispose() {
        queue.CompleteAdding();
        worker.Join(5000);
    }
}
