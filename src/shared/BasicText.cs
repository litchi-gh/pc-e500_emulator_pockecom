// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text;
namespace PokeCom;

// The machine's saved form (tokens) back to text, as the web version does
// (pc-e500_web docs/js/basictext.js). A line is its number (2 bytes, high
// first), its length (up to 0D), its contents and 0D. In the contents a
// keyword is FE xx, a number 1D and 7 or 12 bytes, a target line 1F and 2
// bytes, a label 1C 00 00 after "*", and IF, ELSE and comments are followed
// by 1E and a length byte. A target passed while running becomes 00 and the
// line's place (2 bytes, low first). The text keeps the machine's own
// character codes, as SAVE ...,A writes them, so LOAD reads it back as it is.
// 本体が保存した形（中間コード）を、Web 版（pc-e500_web docs/js/basictext.js）と同じようにテキストに戻す。
// 行は「行番号 2 バイト（上の桁から）・長さ（0D まで）・中身・0D」。中身はキーワードが FE xx、数値が 1D と 7 か 12 バイト、
// 飛び先の行番号が 1F と 2 バイト、ラベルが「*」のあとに 1C 00 00、IF・ELSE・注釈のあとに 1E と長さ 1 バイト。
// 実行して通った飛び先は「00 と、行の位置 2 バイト（下の桁から）」に変わる。
// テキストは本体の文字コードのまま（SAVE ...,A と同じ）なので、LOAD でそのまま読み戻せる。
/// <summary>本体が保存した形の BASIC を、テキストにする。</summary>
internal static class BasicText
{
    /// <summary>命令のキーワード（後ろに空白を入れて書く）。</summary>
    static readonly Dictionary<int, string> Statements = new() {
        [0x0b] = "BTEXT$", [0x0c] = "BDATA$", [0x0d] = "MEM$", [0x10] = "RUN", [0x11] = "NEW", [0x12] = "CONT",
        [0x13] = "PASS", [0x14] = "LIST", [0x15] = "LLIST", [0x16] = "CLOAD", [0x17] = "MERGE", [0x18] = "LOAD",
        [0x19] = "RENUM", [0x1a] = "AUTO", [0x1b] = "DELETE", [0x1c] = "FILES", [0x1d] = "INIT", [0x20] = "CSAVE",
        [0x21] = "OPEN", [0x22] = "CLOSE", [0x23] = "SAVE", [0x24] = "CONSOLE", [0x25] = "RANDOMIZE",
        [0x26] = "DEGREE", [0x27] = "RADIAN", [0x28] = "GRAD", [0x29] = "BEEP", [0x2a] = "WAIT", [0x2b] = "GOTO",
        [0x2c] = "TRON", [0x2d] = "TROFF", [0x2e] = "CLEAR", [0x2f] = "USING", [0x30] = "DIM", [0x31] = "CALL",
        [0x32] = "POKE", [0x33] = "GPRINT", [0x34] = "PSET", [0x35] = "PRESET", [0x36] = "BASIC", [0x37] = "TEXT",
        [0x3a] = "ERASE", [0x3b] = "LFILES", [0x3c] = "KILL", [0x3d] = "COPY", [0x3e] = "NAME", [0x3f] = "SET",
        [0x40] = "LTEXT", [0x41] = "GRAPH", [0x42] = "LF", [0x43] = "CSIZE", [0x44] = "COLOR", [0x46] = "DEFDBL",
        [0x47] = "DEFSNG", [0x50] = "CLS", [0x51] = "LOCATE", [0x52] = "TO", [0x53] = "STEP", [0x54] = "THEN",
        [0x55] = "ON", [0x56] = "IF", [0x57] = "FOR", [0x58] = "LET", [0x59] = "REM", [0x5a] = "END", [0x5b] = "NEXT",
        [0x5c] = "STOP", [0x5d] = "READ", [0x5e] = "DATA", [0x5f] = "PAUSE", [0x60] = "PRINT", [0x61] = "INPUT",
        [0x62] = "GOSUB", [0x64] = "LPRINT", [0x65] = "RETURN", [0x66] = "RESTORE", [0x67] = "CHAIN",
        [0x68] = "GCURSOR", [0x69] = "LINE", [0x6a] = "LLINE", [0x6b] = "RLINE", [0x6c] = "GLCURSOR",
        [0x6d] = "SORGN", [0x6e] = "CROTATE", [0x6f] = "CIRCLE", [0x70] = "PAINT", [0x71] = "OUTPUT",
        [0x72] = "APPEND", [0x73] = "AS", [0x74] = "ARUN", [0x75] = "AUTOGOTO", [0x76] = "ELSE", [0x77] = "RESUME",
        [0x78] = "ERROR", [0x79] = "KEY",
    };
    /// <summary>関数と演算子のキーワード。</summary>
    static readonly Dictionary<int, string> Functions = new() {
        [0x80] = "MDF", [0x81] = "REC", [0x82] = "POL", [0x83] = "ROT", [0x84] = "DECI", [0x85] = "HEX",
        [0x86] = "TEN", [0x87] = "RCP", [0x88] = "SQU", [0x89] = "CUR", [0x8a] = "HSN", [0x8b] = "HCS",
        [0x8c] = "HTN", [0x8d] = "AHS", [0x8e] = "AHC", [0x8f] = "AHT", [0x90] = "FACT", [0x91] = "LN",
        [0x92] = "LOG", [0x93] = "EXP", [0x94] = "SQR", [0x95] = "SIN", [0x96] = "COS", [0x97] = "TAN",
        [0x98] = "INT", [0x99] = "ABS", [0x9a] = "SGN", [0x9b] = "DEG", [0x9c] = "DMS", [0x9d] = "ASN",
        [0x9e] = "ACS", [0x9f] = "ATN", [0xa0] = "RND", [0xa1] = "AND", [0xa2] = "OR", [0xa3] = "NOT",
        [0xa4] = "PEEK", [0xa5] = "XOR", [0xa7] = "EVAL", [0xad] = "POINT", [0xae] = "PI", [0xaf] = "FRE",
        [0xb0] = "EOF", [0xb1] = "DSKF", [0xb2] = "LOF", [0xb3] = "LOC", [0xb6] = "NCR", [0xb7] = "NPR",
        [0xbe] = "AER", [0xbf] = "CUB", [0xc0] = "ERN", [0xc1] = "ERL", [0xd0] = "ASC", [0xd1] = "VAL",
        [0xd2] = "LEN", [0xe8] = "OPEN$", [0xe9] = "INKEY$", [0xea] = "MID$", [0xeb] = "LEFT$", [0xec] = "RIGHT$",
        [0xf0] = "CHR$", [0xf1] = "STR$", [0xf2] = "HEX$",
    };
    /// <summary>前後に空白を入れて書く演算子（AND・OR・NOT・XOR）。</summary>
    static readonly HashSet<int> Operators = [0xa1, 0xa2, 0xa3, 0xa5];
    /// <summary>中間コードの印。Passed：これ以下なら、実行して行の位置に変わった飛び先（続く 2 バイトは下の桁から）。Skip：長さ 1 バイトが続く。</summary>
    const byte Keyword = 0xfe, NumberMark = 0x1d, LineMark = 0x1f, Label = 0x1c, Passed = 0x03, Skip = 0x1e,
        Rem = 0x59, Else = 0x76, Data = 0x5e, Quote = 0x22, Colon = 0x3a, Comment = 0x27, Star = 0x2a;
    /// <summary>保存した形の中で、最初の行がある位置。</summary>
    const int FirstLine = 0x13;
    /// <summary>「行の位置」は、保存した形の中の位置よりこれだけ大きい（区画の先頭から、行の前の 0D まで）。</summary>
    const int PassedBase = 0x21;

    /// <summary>行の中身の要素の種類。Text は文字列・注釈・DATA の項目（そのまま出すもの）。</summary>
    enum Kind { Keyword, Number, Line, Label, Skip, Text, Char }
    /// <summary>行の中身の要素1つ：種類、始まり、終わり（含まない）。</summary>
    readonly record struct Part(Kind Kind, int At, int End);
    /// <summary>行1つ：先頭、行番号、中身の範囲（End は 0D の位置）。</summary>
    readonly record struct Line(int At, int Number, int Start, int End);

    /// <summary>行を順に取り出す。</summary>
    /// <param name="file">保存した形の BASIC（<see cref="BasicImage.IsSaved"/> が true のもの）。</param>
    /// <returns>行の並び。</returns>
    static List<Line> Lines(byte[] file) {
        var lines = new List<Line>();
        for (int at = FirstLine; at < file.Length - 1; at += 3 + file[at + 2])
            lines.Add(new(at, file[at] << 8 | file[at + 1], at + 3, at + 2 + file[at + 2]));
        return lines;
    }
    /// <summary>行の中身を、1 つずつの要素に分ける。</summary>
    /// <param name="file">保存した形の BASIC。</param>
    /// <param name="line">分ける行。</param>
    /// <returns>要素の並び。</returns>
    static List<Part> Parts(byte[] file, Line line) {
        var parts = new List<Part>();
        int at = line.Start, end = line.End;
        void Take(Kind kind, int length) {
            int next = Math.Min(end, at + length);
            parts.Add(new(kind, at, next));
            at = next;
        }
        while (at < end) {
            byte code = file[at];
            if (code == Keyword) {
                byte word = file[at + 1];
                Take(Kind.Keyword, 2);
                if (word == Rem) {
                    if (at < end && file[at] == Skip)
                        Take(Kind.Skip, 2);
                    if (at < end)
                        Take(Kind.Text, end - at);
                } else if (word == Data) {
                    int to = at;
                    for (bool quoted = false; to < end && (quoted || file[to] != Colon); to++)
                        if (file[to] == Quote)
                            quoted = !quoted;
                    if (to > at)
                        Take(Kind.Text, to - at);
                }
            } else if (code == NumberMark)
                Take(Kind.Number, (file[at + 1] & 1) != 0 ? 13 : 8);
            else if (code == LineMark)
                Take(Kind.Line, 3);
            else if (code == Label || code <= Passed)
                Take(at > line.Start && file[at - 1] == Star ? Kind.Label : Kind.Line, 3);
            else if (code == Skip)
                Take(Kind.Skip, 2);
            else if (code == Quote) {
                int close = Array.IndexOf(file, Quote, at + 1);
                Take(Kind.Text, (close < 0 || close >= end ? end : close + 1) - at);
            } else if (code == Comment) {
                Take(Kind.Char, 1);
                if (at < end && file[at] == Skip)
                    Take(Kind.Skip, 2);
                if (at < end)
                    Take(Kind.Text, end - at);
            } else
                Take(Kind.Char, 1);
        }
        return parts;
    }
    /// <summary>実行して「行の位置」に変わった飛び先を、打ち込んだときの形（行番号とラベル）に戻す。</summary>
    /// <param name="file">保存した形の BASIC。</param>
    /// <returns>戻したもの（新しい配列）。</returns>
    internal static byte[] RestoreTargets(byte[] file) {
        var restored = (byte[])file.Clone();
        var lines = Lines(file);
        var numbers = lines.ToDictionary(l => l.At + PassedBase, l => l.Number);
        foreach (var line in lines)
            foreach (var (kind, at, _) in Parts(file, line)) {
                if (file[at] > Passed)
                    continue;
                bool known = numbers.TryGetValue(file[at] << 16 | file[at + 1] | file[at + 2] << 8, out int number);
                if (kind == Kind.Label) {
                    restored[at] = Label;
                    restored[at + 1] = restored[at + 2] = 0;
                }
                else if (kind == Kind.Line && known) {
                    restored[at] = LineMark;
                    restored[at + 1] = (byte)(number >> 8);
                    restored[at + 2] = (byte)number;
                }
            }
        return restored;
    }
    /// <summary>BASIC の数値を、打ち込める文字にする。</summary>
    /// <param name="bytes">符号（ビット 0 が倍精度、ビット 3 が負）、10 進の指数、BCD の桁（d.ddd…）。</param>
    /// <returns>数の文字。</returns>
    static string NumberText(ReadOnlySpan<byte> bytes) {
        bool dbl = (bytes[0] & 1) != 0;
        int exponent = (sbyte)bytes[1], places = dbl ? 20 : 10;
        string digits = Convert.ToHexString(bytes[2..]).TrimEnd('0');
        string sign = (bytes[0] & 8) != 0 ? "-" : "";
        // A double of 10 digits or fewer needs its #, or it reads as a single.
        string mark = dbl && digits.Length <= 10 ? "#" : "";
        if (digits.Length == 0)
            return "0" + mark;
        if (exponent >= 0 && exponent < places) {
            string fraction = digits.Length > exponent + 1 ? digits[(exponent + 1)..] : "";
            string whole = digits[..Math.Min(digits.Length, exponent + 1)].PadRight(exponent + 1, '0');
            return sign + whole + (fraction.Length > 0 ? "." + fraction : "") + mark;
        }
        if (exponent < 0 && exponent >= -5)
            return $"{sign}0.{new string('0', -exponent - 1)}{digits}{mark}";
        string rest = digits[1..];
        return $"{sign}{digits[0]}{(rest.Length > 0 ? "." + rest : "")}{(dbl ? "D" : "E")}{exponent}";
    }
    /// <summary>英字か。</summary>
    /// <param name="c">文字。</param>
    /// <returns>A〜Z か a〜z なら true。</returns>
    static bool Letter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    /// <summary>テキストの終わりが名前（英字で始まり、英数字が続く）か。</summary>
    /// <param name="text">これまでの行の文字。</param>
    /// <returns>名前で終わっていれば true。</returns>
    static bool EndsWithName(StringBuilder text) {
        for (int i = text.Length - 1; i >= 0 && (Letter(text[i]) || char.IsAsciiDigit(text[i])); i--)
            if (Letter(text[i]) && (i == 0 || !Letter(text[i - 1])))
                return true;
        return false;
    }

    /// <summary>テキストの BASIC にする（本体の文字コードのまま。行末は CR LF）。</summary>
    /// <param name="file">保存した形の BASIC。</param>
    /// <returns>Text：テキストのバイト列。Lost：知らないキーワードで「?」にした数。</returns>
    internal static (byte[] Text, int Lost) Text(byte[] file) {
        var source = RestoreTargets(file);
        int lost = 0;
        var text = new StringBuilder();
        foreach (var line in Lines(source)) {
            var output = new StringBuilder();
            // A name or a number right before would run into what follows, so a space goes between.
            // 前が名前や数などのとき、続けて書くとつながって読まれるので、空白を入れる。
            void Separate() {
                if (output.Length > 0 && (Letter(output[^1]) || char.IsAsciiDigit(output[^1]) || output[^1] is '$' or '#' or ')' or '"'))
                    output.Append(' ');
            }
            var parts = Parts(source, line);
            for (int i = 0; i < parts.Count; i++) {
                var (kind, at, end) = parts[i];
                Part? next = null;
                for (int j = i + 1; j < parts.Count && next is null; j++)
                    if (parts[j].Kind != Kind.Skip)
                        next = parts[j];
                switch (kind) {
                    case Kind.Line:
                        Separate();
                        output.Append(source[at + 1] << 8 | source[at + 2]);
                        break;
                    case Kind.Number:
                        if (EndsWithName(output) && output[^1] != ' ')
                            Separate();
                        output.Append(NumberText(source.AsSpan(at + 1, end - at - 1)));
                        break;
                    case Kind.Text:
                    case Kind.Char:
                        // The ":" before ELSE and ' is the machine's own, not typed.
                        // ELSE と ' の前の「:」は本体が足したもので、打つときは要らない。
                        byte? follows = next is { } n ? source[n.At] : null;
                        bool added = follows == Comment || (follows == Keyword && source[next!.Value.At + 1] == Else);
                        if (kind == Kind.Char && source[at] == Colon && added)
                            break;
                        for (int k = at; k < end; k++)
                            output.Append((char)source[k]);
                        break;
                    case Kind.Keyword: {
                        int code = source[at + 1];
                        string? word = Statements.GetValueOrDefault(code) ?? Functions.GetValueOrDefault(code);
                        if (word is null)
                            lost++;
                        // Part of a label's name (the TO of *TOP).
                        bool label = output.Length > 0 && output[^1] == '*' && Statements.ContainsKey(code);
                        if (!label)
                            Separate();
                        output.Append(word ?? "?");
                        if (next is not { } after || label || source[after.At] == Colon)
                            break;
                        char first = (char)source[after.At];
                        if (Statements.ContainsKey(code) || Operators.Contains(code)
                            || (first != '(' && (Letter(first) || first is '&' or '.')))
                            output.Append(' ');
                        else if (after.Kind == Kind.Number)
                            output.Append(' ');
                        break;
                    }
                }
            }
            text.Append(line.Number).Append(' ').Append(output.ToString().TrimEnd(' ')).Append("\r\n");
        }
        return (Encoding.Latin1.GetBytes(text.ToString()), lost);
    }
}
