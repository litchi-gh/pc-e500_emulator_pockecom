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
    /// <summary>
    /// Form：速さ・パリティ・語長・ストップビット、Mode：開いているか・XON/XOFF・シフト、Delimiter：行末、EndOfFile：EOF のコード。
    /// OPEN が UART に写す作業域の番地。
    /// </summary>
    const int Form = 0xbfd33, Mode = 0xbfd34, Delimiter = 0xbfd3b, EndOfFile = 0xbfd3c;
    /// <summary>BFD33h のビット 4〜6 の値ごとの速さ（ボー。0 はなし）。</summary>
    static readonly int[] Bauds = [0, 300, 600, 1200, 2400, 4800, 9600, 0];
    /// <summary>本体の設定の行末（CR、LF、CR LF）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>BFD3Bh の下位2ビットが 2 なら 0Ah、3 なら 0Dh 0Ah、ほかは 0Dh。</returns>
    internal static byte[] LineEnd(Core core) => (core.Dump(Delimiter, 1)[0] & 3) switch {
        2 => [0x0a],
        3 => [0x0d, 0x0a],
        _ => [0x0d]
    };
    /// <summary>本体の設定の EOF のコード。</summary>
    /// <param name="core">本体。</param>
    /// <returns>BFD3Ch の値。</returns>
    internal static byte EndOfFileCode(Core core) => core.Dump(EndOfFile, 1)[0];
    /// <summary>語長 7 ビットでシフト（S）を指定しているか（80h 以上を SO・SI で包む）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>BFD33h のビット 1（語長 7）と BFD34h のビット 0（シフト）がどちらも立っていれば true。</returns>
    internal static bool Shifted(Core core) {
        var settings = core.Dump(Form, 2);
        return (settings[0] & 2) != 0 && (settings[1] & 1) != 0;
    }
    /// <summary>XON/XOFF を使う設定か（受信・送信のどちらか）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>BFD34h のビット 2 か 1 が立っていれば true。</returns>
    internal static bool XonXoff(Core core) => (core.Dump(Mode, 1)[0] & 6) != 0;
    /// <summary>
    /// 本体の設定の速さ（0 は「なし」）、語長、パリティ（0 なし、1 奇数、2 偶数）、ストップビット（BFD33h）。
    /// </summary>
    /// <param name="core">本体。</param>
    /// <returns>速さ（ボー。0 はなし）、語長（7 か 8）、パリティ（0 なし、1 奇数、2 偶数）、ストップビット（1 か 2）。</returns>
    internal static (int Baud, int DataBits, int Parity, int StopBits) PortForm(Core core) {
        byte form = core.Dump(Form, 1)[0];
        int parity = (form >> 2 & 3) switch {
            0 => 2,
            1 => 1,
            _ => 0
        };
        return (Bauds[form >> 4 & 7], (form & 2) != 0 ? 7 : 8, parity, (form & 1) != 0 ? 2 : 1);
    }
    /// <summary>本体の設定（速さ、形、行末、EOF、XON、シフト、開いているか）を読みやすい文字列にする。</summary>
    /// <param name="core">本体。</param>
    /// <returns>例：<c>9600,N,8,1  行末 CR、EOF 1Ah（閉じています）</c>（今の言語。速さが「なし」なら ?）。</returns>
    internal static string Settings(Core core) {
        var (baud, bits, parity, stop) = PortForm(core);
        byte mode = core.Dump(Mode, 1)[0];
        string parityLetter = parity == 0 ? "N" : parity == 2 ? "E" : "O";
        string eol = (core.Dump(Delimiter, 1)[0] & 3) switch {
            2 => "LF",
            3 => "CR LF",
            _ => "CR"
        };
        string open = (mode & 0x80) != 0 ? L.T("（開いています）", " (open)") : L.T("（閉じています）", " (closed)");
        string speed = baud > 0 ? baud.ToString() : "?";
        byte endOfFile = EndOfFileCode(core);
        string ends = L.T($"行末 {eol}、EOF {endOfFile:X2}h", $"end of line {eol}, end of file {endOfFile:X2}h");
        string xon = (mode & 6) != 0 ? ", XON" : "";
        string shift = Shifted(core) ? L.T("、シフト", ", shift") : "";
        return $"{speed},{parityLetter},{bits},{stop}  " + ends + xon + shift + open;
    }
    // The machine's 5Ch is ¥ and 7Ch is ¦ (as the CE-126P paper shows them, PrinterPaper.ToChar); a PC's
    // backslash and bar are taken for them. The other codes are those the LCD reader knows (LcdTextDecoder).
    // 本体の 5Ch は ¥、7Ch は ¦（CE-126P の紙と同じ）。PC の \ は 5Ch、| は 7Ch にする。ほかは液晶の読み取りと同じ文字。
    /// <summary>文字から本体の文字コードを引く表（20h〜FFh のうち文字のあるもの。同じ文字は小さいコード）。</summary>
    static readonly Dictionary<char, byte> Codes = Enumerable.Range(0x20, 0xe0)
        .Select(i => (Code: (byte)i, Char: Unicode((byte)i)))
        .Where(x => x.Char is not null)
        .GroupBy(x => x.Char!.Value)
        .ToDictionary(g => g.Key, g => g.First().Code);
    /// <summary>本体の文字コードの文字（ないものは null）。</summary>
    /// <param name="b">本体の文字コード。</param>
    /// <returns>5Ch は ¥、7Ch は ¦、A0h は null、ほかは <see cref="LcdTextDecoder.Unicode"/> と同じ。</returns>
    static char? Unicode(byte b) => b switch {
        0x5c => '¥',
        0x7c => '¦',
        0xa0 => null,
        _ => LcdTextDecoder.Unicode(b)
    };
    /// <summary>1 文字を本体の文字コードにする（ないものは null）。</summary>
    /// <param name="c">文字。</param>
    /// <returns>文字コード。\ は 5Ch、| は 7Ch、タブは 09h。</returns>
    static byte? Code(char c) => c switch {
        '\\' => 0x5c,
        '|' => 0x7c,
        '\t' => 0x09,
        _ => Codes.TryGetValue(c, out byte b) ? b : null
    };
    /// <summary>
    /// テキストを本体の文字コードにする。改行は本体の設定の行末にし、シフトの設定なら 80h 以上を SO・SI で包む。
    /// </summary>
    /// <exception cref="InvalidDataException">本体にない文字がある</exception>
    /// <param name="text">テキスト（改行は CR LF・CR・LF のどれでもよい）。</param>
    /// <param name="lineEnd">改行の代わりに入れる行末（<see cref="LineEnd"/>）。</param>
    /// <param name="shifted">true なら 80h 以上のコードを SO（0Eh）・下位 7 ビット・SI（0Fh）にする。</param>
    /// <returns>本体の文字コードの並び（最後の行のあとには行末を付けない）。</returns>
    internal static byte[] ToMachine(string text, byte[] lineEnd, bool shifted = false) {
        var output = new List<byte>();
        var bad = new HashSet<char>();
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int index = 0; index < lines.Length; index++) {
            if (index > 0)
                output.AddRange(lineEnd);
            foreach (char c in lines[index]) {
                if (Code(c) is not byte b) {
                    bad.Add(c);
                    continue;
                }
                if (shifted && b >= 0x80)
                    output.AddRange([0x0e, (byte)(b & 0x7f), 0x0f]);
                else
                    output.Add(b);
            }
        }
        if (bad.Count > 0) {
            string shown = new string(bad.Take(20).ToArray());
            throw new InvalidDataException(L.T(
                $"本体にない文字があります: {shown}",
                $"Characters not on the machine: {shown}"));
        }
        return output.ToArray();
    }
    /// <summary>本体へ送るテキスト：本体の設定の行末で区切り、最後に行末と EOF のコードを付ける。</summary>
    /// <remarks>
    /// 先頭の BOM、末尾の 1Ah と改行は除いてから変換する。行末・EOF・シフトは本体の今の設定を読む。
    /// 本体にない文字があれば <see cref="ToMachine"/> の例外がそのまま出る。
    /// </remarks>
    /// <param name="core">本体（設定を読む）。</param>
    /// <param name="text">送るテキスト。</param>
    /// <returns><see cref="Core.SioSend"/> に渡すバイト。</returns>
    internal static byte[] ForMachine(Core core, string text) {
        string body = text.TrimStart('﻿').TrimEnd('\x1a').TrimEnd('\r', '\n');
        var lineEnd = LineEnd(core);
        return [.. ToMachine(body, lineEnd, Shifted(core)), .. lineEnd, EndOfFileCode(core)];
    }
    /// <summary>
    /// 本体が送ったバイトをテキストにする（CR LF・CR・LF は改行、SO〜SI の間のバイトは 80h 以上のコード、表せないバイトは「?」）。
    /// </summary>
    /// <param name="data">受けたバイト</param>
    /// <param name="endOfFile">最後に付く EOF のコード（文字にしない）</param>
    /// <param name="xonXoff">XON（11h）・XOFF（13h）を文字にしない</param>
    /// <returns>テキストと、「?」にしたバイトの数</returns>
    internal static (string Text, int Unknown) FromMachine(
        ReadOnlySpan<byte> data, byte endOfFile = 0x1a, bool xonXoff = false) {
        // The end-of-file code CLOSE sends last is not text.
        // CLOSE が最後に送る EOF のコードは文字にしない。
        while (data.Length > 0 && data[^1] == endOfFile)
            data = data[..^1];
        var text = new StringBuilder();
        int unknown = 0;
        bool shift = false;
        for (int i = 0; i < data.Length; i++) {
            byte code = data[i];
            if (code == 0x0e) {
                shift = true;
                continue;
            }
            if (code == 0x0f) {
                shift = false;
                continue;
            }
            if (xonXoff && code is 0x11 or 0x13)
                continue;
            if (shift && code is >= 0x20 and < 0x80)
                code |= 0x80;
            if (code == 0x0d) {
                text.Append('\n');
                if (i + 1 < data.Length && data[i + 1] == 0x0a)
                    i++;
            } else if (code == 0x0a)
                text.Append('\n');
            else if (code == 0x09)
                text.Append('\t');
            else if (Unicode(code) is char c)
                text.Append(c);
            else {
                text.Append('?');
                unknown++;
            }
        }
        return (text.ToString(), unknown);
    }
}
