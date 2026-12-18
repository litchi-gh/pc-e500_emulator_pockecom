// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text;
namespace PokeCom;

// Text over the 15-pin serial port as OPEN "COM:…", SAVE "COM:", LOAD "COM:", PRINT # and INPUT #
// take and send it (pc-e500_tools docs/analysis/07_PORT_15PIN.md §7.2, §7.4, §7.7): the machine's own
// character codes (ASCII, ¥ at 5Ch, the half-width katakana at A1h-DFh), the end of line BFD3Bh sets
// (01h CR, 02h LF, 03h CR LF), the end-of-file code at BFD3Ch (1Ah at first), and, with 7 data bits and
// shift (S), a code from 80h up sent as SO (0Eh), its low 7 bits, SI (0Fh). The settings are the work
// area OPEN copies to the UART: BFD33h (speed, parity, bits, stop bits) and BFD34h (bit 7 open,
// bits 2 and 1 XON/XOFF, bit 0 shift).
// 15 ピンのシリアルでやり取りする文字（解析資料 7 章 §7.2・§7.4・§7.7）：本体の文字コード（ASCII、¥ は 5Ch、半角カナは A1h〜DFh）、
// BFD3Bh の行末（01h CR、02h LF、03h CR LF）、BFD3Ch の EOF（初めは 1Ah）、語長 7 ビットでシフト（S）なら 80h 以上を SO・下位 7 ビット・SI で送る。
// 設定は OPEN が UART に写す作業域：BFD33h（速さ、パリティ、語長、ストップ）、BFD34h（ビット 7 開いている、2・1 XON/XOFF、0 シフト）。
/// <summary>シリアルで送受信する文字の変換。</summary>
internal static class SioText
{
    const int Form = 0xbfd33, Mode = 0xbfd34, Delimiter = 0xbfd3b, EndOfFile = 0xbfd3c;
    static readonly int[] Bauds = [0, 300, 600, 1200, 2400, 4800, 9600, 0];
    /// <summary>本体の設定の行末（CR、LF、CR LF）。</summary>
    internal static byte[] LineEnd(Core core) => (core.Dump(Delimiter, 1)[0] & 3) switch { 2 => [0x0a], 3 => [0x0d, 0x0a], _ => [0x0d] };
    /// <summary>本体の設定の EOF のコード。</summary>
    internal static byte EndOfFileCode(Core core) => core.Dump(EndOfFile, 1)[0];
    /// <summary>語長 7 ビットでシフト（S）を指定しているか（80h 以上を SO・SI で包む）。</summary>
    internal static bool Shifted(Core core) {
        var b = core.Dump(Form, 2);
        return (b[0] & 2) != 0 && (b[1] & 1) != 0;
    }
    /// <summary>XON/XOFF を使う設定か（受信・送信のどちらか）。</summary>
    internal static bool XonXoff(Core core) => (core.Dump(Mode, 1)[0] & 6) != 0;
    /// <summary>本体の設定の速さ（0 は「なし」）、語長、パリティ（0 なし、1 奇数、2 偶数）、ストップビット（BFD33h）。</summary>
    internal static (int Baud, int DataBits, int Parity, int StopBits) PortForm(Core core) {
        byte f = core.Dump(Form, 1)[0];
        int parity = (f >> 2 & 3) switch {
            0 => 2,
            1 => 1,
            _ => 0
        };
        return (Bauds[f >> 4 & 7], (f & 2) != 0 ? 7 : 8, parity, (f & 1) != 0 ? 2 : 1);
    }
    /// <summary>本体の設定（速さ、形、行末、EOF、XON、シフト、開いているか）を読みやすく。</summary>
    internal static string Settings(Core core) {
        var (baud, bits, parity, stop) = PortForm(core);
        byte mode = core.Dump(Mode, 1)[0];
        string p = parity == 0 ? "N" : parity == 2 ? "E" : "O";
        string eol = (core.Dump(Delimiter, 1)[0] & 3) switch {
            2 => "LF",
            3 => "CR LF",
            _ => "CR"
        };
        string open = (mode & 0x80) != 0 ? L.T("（開いています）", " (open)") : L.T("（閉じています）", " (closed)");
        return $"{(baud > 0 ? baud.ToString() : "?")},{p},{bits},{stop}  " + L.T($"行末 {eol}、EOF {EndOfFileCode(core):X2}h", $"end of line {eol}, end of file {EndOfFileCode(core):X2}h")
            + ((mode & 6) != 0 ? ", XON" : "") + (Shifted(core) ? L.T("、シフト", ", shift") : "") + open;
    }
    // The machine's 5Ch is ¥ and 7Ch is ¦ (as the CE-126P paper shows them, PrinterPaper.ToChar); a PC's
    // backslash and bar are taken for them. The other codes are those the LCD reader knows (LcdTextDecoder).
    // 本体の 5Ch は ¥、7Ch は ¦（CE-126P の紙と同じ）。PC の \ と | もそれにする。ほかは液晶の読み取りと同じ文字。
    static readonly Dictionary<char, byte> Codes = Enumerable.Range(0x20, 0xe0).Select(i => (Code: (byte)i, Char: Unicode((byte)i)))
        .Where(x => x.Char is not null).GroupBy(x => x.Char!.Value).ToDictionary(g => g.Key, g => g.First().Code);
    /// <summary>本体の文字コードの文字（ないものは null）。</summary>
    static char? Unicode(byte b) => b switch { 0x5c => '¥', 0x7c => '¦', 0xa0 => null, _ => LcdTextDecoder.Unicode(b) };
    /// <summary>1 文字を本体の文字コードにする（ないものは null）。</summary>
    static byte? Code(char c) => c switch { '\\' => 0x5c, '|' => 0x7c, '\t' => 0x09, _ => Codes.TryGetValue(c, out byte b) ? b : null };
    /// <summary>テキストを本体の文字コードにする。改行は本体の設定の行末にし、シフトの設定なら 80h 以上を SO・SI で包む。</summary>
    /// <exception cref="InvalidDataException">本体にない文字がある</exception>
    internal static byte[] ToMachine(string text, byte[] lineEnd, bool shifted = false) {
        var o = new List<byte>();
        var bad = new HashSet<char>();
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select((l, i) => (l, i))) {
            if (line.i > 0)
                o.AddRange(lineEnd);
            foreach (char c in line.l) {
                if (Code(c) is not byte b) {
                    bad.Add(c);
                    continue;
                }
                if (shifted && b >= 0x80)
                    o.AddRange([0x0e, (byte)(b & 0x7f), 0x0f]);
                else
                    o.Add(b);
            }
        }
        if (bad.Count > 0)
            throw new InvalidDataException(L.T($"本体にない文字があります: {new string(bad.Take(20).ToArray())}", $"Characters not on the machine: {new string(bad.Take(20).ToArray())}"));
        return o.ToArray();
    }
    /// <summary>本体へ送るテキスト：本体の設定の行末で区切り、最後に行末と EOF のコードを付ける。</summary>
    internal static byte[] ForMachine(Core core, string text) {
        string body = text.TrimStart('﻿').TrimEnd('\x1a').TrimEnd('\r', '\n');
        var lineEnd = LineEnd(core);
        return [.. ToMachine(body, lineEnd, Shifted(core)), .. lineEnd, EndOfFileCode(core)];
    }
    /// <summary>本体が送ったバイトをテキストにする（CR LF・CR・LF は改行、SO〜SI の間は 80h 以上、表せないバイトは「?」）。</summary>
    /// <param name="data">受けたバイト</param>
    /// <param name="endOfFile">最後に付く EOF のコード（文字にしない）</param>
    /// <param name="xonXoff">XON（11h）・XOFF（13h）を文字にしない</param>
    /// <returns>テキストと、「?」にしたバイトの数</returns>
    internal static (string Text, int Unknown) FromMachine(ReadOnlySpan<byte> data, byte endOfFile = 0x1a, bool xonXoff = false) {
        // The end-of-file code CLOSE sends last is not text.
        // CLOSE が最後に送る EOF のコードは文字にしない。
        while (data.Length > 0 && data[^1] == endOfFile)
            data = data[..^1];
        var b = new StringBuilder();
        int unknown = 0;
        bool shift = false;
        for (int i = 0; i < data.Length; i++) {
            byte x = data[i];
            if (x == 0x0e) {
                shift = true;
                continue;
            }
            if (x == 0x0f) {
                shift = false;
                continue;
            }
            if (xonXoff && x is 0x11 or 0x13)
                continue;
            if (shift && x is >= 0x20 and < 0x80)
                x |= 0x80;
            if (x == 0x0d) {
                b.Append('\n');
                if (i + 1 < data.Length && data[i + 1] == 0x0a)
                    i++;
            } else if (x == 0x0a)
                b.Append('\n');
            else if (x == 0x09)
                b.Append('\t');
            else if (Unicode(x) is char c)
                b.Append(c);
            else {
                b.Append('?');
                unknown++;
            }
        }
        return (b.ToString(), unknown);
    }
}
