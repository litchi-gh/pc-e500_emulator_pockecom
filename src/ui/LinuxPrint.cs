// SPDX-License-Identifier: GPL-2.0-or-later
// Moved from src/avalonia/PrinterWindow.cs (2026-12-13): the Linux side of the CE-126P's printer output.
using System.Diagnostics;
using System.Text;
namespace PokeCom;

/// <summary>CE-126P の印字を、USB のサーマルプリンタ（/dev/usb/lp*）か CUPS のプリンタへ送る（送り方は <see cref="PrintWorker"/>）。</summary>
internal sealed class LinePrinter() : PrintWorker(
    path => new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1))
{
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
    /// <summary>行を PBM の絵（横 384 ドット、203 dpi）にし、<c>lp</c> で CUPS のプリンタへ1つのジョブとして出す。</summary>
    /// <remarks>一時ファイルは出したあと消す。</remarks>
    /// <param name="printer">送り先。</param>
    /// <param name="lines">印刷する行。</param>
    /// <param name="font">ROM の文字フォント。</param>
    /// <exception cref="IOException">lp が失敗したとき（メッセージは lp のエラー）。</exception>
    protected override void Print(PrintTarget printer, byte[][] lines, byte[] font) {
        string file = Path.Combine(Path.GetTempPath(), "pc-e500-" + Guid.NewGuid().ToString("N") + ".pbm");
        try {
            // The thermal printer's picture of the lines, at its own 203 dpi: a character is 2 mm wide.
            using (var pbm = File.Create(file)) {
                int height = lines.Length * ThermalRaster.LineDots;
                pbm.Write(Encoding.ASCII.GetBytes($"P4\n{ThermalRaster.Dots} {height}\n"));
                foreach (var line in lines)
                    pbm.Write(ThermalRaster.Rows(line, font));
            }
            var start = new ProcessStartInfo("lp") { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in (string[])["-d", printer.Id, "-t", "CE-126P", "-o", "ppi=203", file])
                start.ArgumentList.Add(arg);
            using var lp = Process.Start(start)!;
            string error = lp.StandardError.ReadToEnd();
            lp.WaitForExit(30000);
            if (lp.ExitCode != 0)
                throw new IOException(error.Trim());
        } finally {
            try {
                File.Delete(file);
            } catch (Exception) { }
        }
    }
}
