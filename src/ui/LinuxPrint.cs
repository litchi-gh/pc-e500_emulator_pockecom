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
    const int IdleMs = 3000, JobLines = 60, JobSeconds = 30;
    readonly BlockingCollection<Action> queue = new();
    readonly Thread worker;
    volatile PrintTarget? target;
    public PrintTarget? Target => target;
    public string Status { get; private set; } = L.T("送り先なし", "No printer");
    PrintTarget? current;
    FileStream? device;
    bool unfed;
    readonly List<byte[]> job = [];
    byte[] jobFont = [];
    DateTime last, jobStarted;
    int sent;
    internal LinePrinter() {
        worker = new Thread(Run) { IsBackground = true, Name = "PokeCom printer" };
        worker.Start();
    }
    /// <summary>今つながっている USB プリンタと、CUPS のプリンタの一覧。</summary>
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
    bool Post(Action work) {
        try {
            queue.Add(work);
            return true;
        } catch (InvalidOperationException) { return false; }
    }
    /// <summary>USB の送り先が別のパスで見つかったとき（Linux では探し直さないので、起きない）。</summary>
    public event Action<PrintTarget>? Moved { add { } remove { } }
    /// <summary>送り先を変える（前の送り先にたまった分は先に出す）。</summary>
    public void Select(PrintTarget? next) {
        target = next;
        Post(() => {
            Settle();
            current = next;
            Status = next is null ? L.T("送り先なし", "No printer") : L.T("待機中: ", "Ready: ") + next.Label;
        });
    }
    /// <summary>印字された1行を送る（送り先がなければ何もしない）。</summary>
    public void Line(byte[] line, byte[] font) {
        if (target is not null)
            Post(() => Send([line], font));
    }
    /// <summary>紙の全体を今の送り先へ送る。</summary>
    public void Sheet(IReadOnlyList<byte[]> lines, byte[] font) {
        byte[][] copy = [.. lines];
        if (copy.Length > 0)
            Post(() => {
                Settle();
                Send(copy, font);
                Settle();
            });
    }
    /// <summary>たまった分をすぐに出し、終わるまで待つ（終了のため）。</summary>
    public bool Flush(int timeout) {
        if (target is null)
            return true;
        using var done = new ManualResetEventSlim();
        return Post(() => {
            Settle();
            done.Set();
        }) && done.Wait(timeout);
    }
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
    void Drop() {
        try {
            device?.Dispose();
        } catch (Exception) { }
        device = null;
    }
    /// <summary>USB のプリンタは紙を送って手放し、CUPS のプリンタにはたまった行を1つの仕事として出す。</summary>
    void Settle() {
        FeedAndRelease();
        PrintJob();
    }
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
    void Fail(Exception ex) => Status = L.T("印刷できません: ", "Could not print: ") + ex.Message;
    public void Dispose() {
        queue.CompleteAdding();
        worker.Join(5000);
    }
}
