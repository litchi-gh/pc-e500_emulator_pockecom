// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text;
namespace PokeCom;

// A BASIC program written on the PC, made what the ROM's LOAD takes: the machine's own character codes, CR LF,
// no empty lines (LOAD stops at one). The file may be UTF-8, or the machine's codes as they are: "Save BASIC"
// and SAVE ...,A write those, and Shift_JIS has the ASCII and the half-width katakana at the same codes. The
// same bytes may be both (the katakana C3 B7 is UTF-8 for ÷): then the reading that gives the machine's
// characters is taken, and the caller tells it (GuessNote), as it may be the wrong one.
// PC で書いた BASIC のプログラムを、ROM の LOAD が読む形（本体の文字コード、CR LF、空の行なし）にする。
// ファイルは UTF-8 か、本体の文字コードのまま（「BASIC保存」や SAVE ...,A の形。Shift_JIS も ASCII と半角カナは同じコード）。
// 同じバイトが両方に読めることがある（半角カナの C3 B7 は UTF-8 の ÷）。そのときは本体の文字になるほうを取り、
// 違うかもしれないので呼ぶ側が知らせる（GuessNote）。
/// <summary>BASIC のテキストを、LOAD が読む形にする。</summary>
internal static class BasicSource
{
    /// <summary>Unicode の文字から本体の文字コード（20h〜FFh、A0h を除く）への表。同じ文字が2つあれば小さいほうのコード。</summary>
    static readonly Dictionary<char, byte> machineCodes = Enumerable.Range(0x20, 0xe0)
        .Where(b => b != 0xa0)
        .Select(b => (b, c: LcdTextDecoder.Unicode((byte)b)))
        .Where(x => x.c is not null)
        .GroupBy(x => x.c!.Value)
        .ToDictionary(g => g.Key, g => (byte)g.First().b);
    /// <summary>1文字を本体の文字コードにする（¥ は 5Ch、¦ は 7Ch、タブは空白）。</summary>
    /// <param name="c">文字。</param>
    /// <returns>文字コード。本体にない文字なら null。</returns>
    static byte? ToMachine(char c) => c switch {
        '¥' => 0x5c,
        '¦' => 0x7c,
        '\t' => 0x20,
        _ => machineCodes.TryGetValue(c, out byte b) ? b : null
    };
    /// <summary>BASIC のテキストを、LOAD が読む形（本体の文字コード、行ごとに CR LF）にする。</summary>
    /// <remarks>先頭の BOM と、1Ah から後ろは除く。各行の前後の空白を除き、空の行は飛ばす。</remarks>
    /// <param name="file">ファイルの中身（UTF-8、Shift_JIS、本体の文字コードのどれか）。</param>
    /// <param name="guessed">UTF-8 としても読めた（本体にない文字になる）のに、Shift_JIS（本体の文字コード）として読んだか。</param>
    /// <returns>本体の文字コードのテキスト。</returns>
    /// <exception cref="ArgumentException">テキストでない、空、行番号で始まらない行がある、本体にない文字がある。</exception>
    internal static byte[] ForLoad(byte[] file, out bool guessed) {
        guessed = false;
        var body = file.AsSpan(file is [0xef, 0xbb, 0xbf, ..] ? 3 : 0);
        int end = body.IndexOf((byte)0x1a);
        if (end >= 0)
            body = body[..end];
        foreach (byte b in body)
            if (b < 0x20 && b is not (>= 9 and <= 13))
                throw new ArgumentException(L.T("中身がテキストではありません。", "The contents are not text."));
        string? text = null;
        try {
            text = new UTF8Encoding(false, true).GetString(body);
        } catch (DecoderFallbackException) { }
        // Latin-1 gives each byte as the character of the same code: bytes that are the machine's already stay as they are.
        // Latin-1 は、バイトを同じ値の文字にする（もう本体の文字コードのバイトは、そのまま通る）。
        if (text is not null && !text.All(c => c is '\r' or '\n' or '\v' or '\f' || ToMachine(c) is not null)) {
            bool katakana = true;
            foreach (byte b in body)
                katakana &= b < 0x80 || b is >= 0xa1 and <= 0xdf;
            if (katakana) {
                guessed = true;
                text = null;
            }
        }
        bool asItIs = text is null;
        text ??= Encoding.Latin1.GetString(body);
        var bytes = new List<byte>();
        int n = 0;
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) {
            n++;
            string line = raw.Trim(' ', '\t', '\v', '\f');
            if (line.Length == 0)
                continue;
            if (!char.IsAsciiDigit(line[0]))
                throw new ArgumentException(L.T($"{n} 行目に行番号がありません: {line}", $"Line {n} has no line number: {line}"));
            foreach (char c in line)
                bytes.Add(asItIs ? (byte)(c < ' ' ? ' ' : c) : ToMachine(c) ?? throw new ArgumentException(L.T(
                    $"{n} 行目に、本体にない文字 {c} があります。",
                    $"Line {n} has {c}, which the machine does not have.")));
            bytes.Add(13);
            bytes.Add(10);
        }
        if (bytes.Count == 0)
            throw new ArgumentException(L.T("プログラムが空です。", "The program is empty."));
        return bytes.ToArray();
    }
    /// <summary>UTF-8 としても読めるファイルを、Shift_JIS として読んだことの知らせ。</summary>
    internal static string GuessNote => L.T(
        "UTF-8 としても読めますが、本体の文字になる Shift_JIS として読みました（UTF-8 で書いたのなら、本体にない文字があります）。",
        "It also reads as UTF-8, but was read as Shift_JIS, which gives the machine's characters (if it was written in UTF-8, it has characters not on the machine).");
}
