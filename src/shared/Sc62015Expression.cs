// SPDX-License-Identifier: MIT
// Copied from pc-e500_tools (Assembler/src/E500Assembler.Core/Expression.cs),
// Copyright (c) 2026 litchi-gh, MIT License.
// Used here to read machine code (Sc62015Decoder) and to tell whether bytes are what an assembler writes.
using System.Globalization;
using System.Text;

namespace E500Assembler;

/// <summary>アセンブルできないときの例外（書き方の誤り、値が入りきらない、知らない命令など）。</summary>
/// <param name="message">理由（英語）。</param>
public class AssemblyException(string message) : Exception(message);
/// <summary>
/// 値が求まらないときの例外（0〜63 以外のシフト、0 での割り算、64 ビットのあふれ）。名前がそろっていない段階なら、あとで求まることがある。
/// </summary>
/// <remarks>
/// A value that does not work out (a shift of 64, a division by zero ...): in a pass that does not have all
/// the names yet, it may still come right.
/// </remarks>
/// <param name="message">理由（英語）。</param>
internal sealed class ValueException(string message) : AssemblyException(message);

/// <summary>アセンブラの式を計算する（+ - * / % &amp; | ^ &lt;&lt; &gt;&gt;、単項の + - ~、括弧、文字定数、LOW・HIGH・BANK）。</summary>
/// <remarks>使い方：式1つごとに作り、<see cref="Evaluate"/> を1回呼ぶ。</remarks>
/// <param name="text">式。</param>
/// <param name="symbol">名前（ラベル）を値にする関数。知らない名前なら例外を投げる。</param>
/// <param name="pc">今の番地（式の中の <c>$</c> と <c>*</c> の値）。</param>
internal sealed class Expression(string text, Func<string, long> symbol, long pc)
{
    /// <summary>pos：次に読む位置、depth：今の入れ子の深さ。</summary>
    private int pos, depth;
    /// <summary>式全体を計算する。</summary>
    /// <returns>式の値。</returns>
    /// <exception cref="AssemblyException">式の後ろに余分な文字がある、書き方が正しくない。</exception>
    /// <exception cref="ValueException">0 での割り算、範囲外のシフト、64 ビットのあふれ。</exception>
    public long Evaluate() {
        long value = Binary(0);
        Space();
        if (pos != text.Length)
            throw new AssemblyException($"Unexpected expression text: {text[pos..]}");
        return value;
    }
    /// <summary>空白を読み飛ばす。</summary>
    private void Space() {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
    }
    /// <summary>二項演算を、優先順位が <paramref name="minimum"/> 以上のものまで計算する（左から結合）。</summary>
    /// <remarks>優先順位：| 1、^ 2、&amp; 3、&lt;&lt; &gt;&gt; 4、+ - 5、* / % 6。</remarks>
    /// <param name="minimum">続けて読む演算子の優先順位の下限。</param>
    /// <returns>計算した値。</returns>
    /// <exception cref="ValueException">0 での割り算、範囲外のシフト、64 ビットのあふれ。</exception>
    private long Binary(int minimum) {
        long left = Atom();
        while (true) {
            Space();
            string op = NextOperator();
            int priority = op switch {
                "|" => 1,
                "^" => 2,
                "&" => 3,
                "<<" or ">>" => 4,
                "+" or "-" => 5,
                "*" or "/" or "%" => 6,
                _ => -1
            };
            if (priority < minimum)
                return left;
            pos += op.Length;
            long right = Binary(priority + 1);
            left = op switch {
                "+" or "-" or "*" => Checked(op, left, right),
                "/" or "%" when right == 0 => throw new ValueException("Division by zero"),
                "/" or "%" when right == -1 => op == "/" ? Checked("-", 0, left) : 0,
                "/" => left / right,
                "%" => left % right,
                "&" => left & right,
                "|" => left | right,
                "^" => left ^ right,
                "<<" => right is >= 0 and <= 63
                    ? left << (int)right
                    : throw new ValueException("Shift count must be 0..63"),
                ">>" => right is >= 0 and <= 63
                    ? left >> (int)right
                    : throw new ValueException("Shift count must be 0..63"),
                _ => throw new AssemblyException("Invalid operator")
            };
        }
    }
    /// <summary>pos にある演算子を返す（読み進めない）。</summary>
    /// <remarks>The operator at pos (not consumed): &lt;&lt; or &gt;&gt;, else one character; "" at the end.</remarks>
    /// <returns>&lt;&lt; か &gt;&gt;、ほかは1文字。終わりなら空文字列。</returns>
    private string NextOperator() {
        if (pos + 1 < text.Length && text.Substring(pos, 2) is "<<" or ">>")
            return text.Substring(pos, 2);
        return pos < text.Length ? text[pos].ToString() : "";
    }
    /// <summary>あふれを確かめて足し算・引き算・掛け算をする。</summary>
    /// <param name="op">演算子（+、-、それ以外は *）。</param>
    /// <param name="a">左の値。</param>
    /// <param name="b">右の値。</param>
    /// <returns>結果。</returns>
    /// <exception cref="ValueException">結果が 64 ビットに入らない。</exception>
    private static long Checked(string op, long a, long b) {
        try {
            return checked(op switch {
                "+" => a + b,
                "-" => a - b,
                _ => a * b
            });
        } catch (OverflowException) {
            throw new ValueException("The result does not fit in 64 bits");
        }
    }
    /// <summary>項を1つ読む（入れ子の深さを数える）。</summary>
    /// <returns>項の値。</returns>
    /// <exception cref="AssemblyException">入れ子が 200 を超える。</exception>
    private long Atom() {
        // Deeper than anyone writes, and well inside the stack.
        if (++depth > 200)
            throw new AssemblyException("Expression is nested too deeply");
        try {
            return Primary();
        } finally {
            depth--;
        }
    }
    /// <summary>項を読む：単項の + - ~、括弧、文字定数 '…'、今の番地（単独の $ か *）、数、名前か関数。</summary>
    /// <returns>項の値。</returns>
    /// <exception cref="AssemblyException">式がない、括弧が閉じない、文字定数が1バイトでない、使えない文字。</exception>
    private long Primary() {
        Space();
        if (pos == text.Length)
            throw new AssemblyException("Expression expected");
        char ch = text[pos++];
        if (ch is '+' or '-' or '~') {
            long operand = Atom();
            return ch == '-' ? Checked("-", 0, operand) : ch == '~' ? ~operand : operand;
        }
        if (ch == '(') {
            long inner = Binary(0);
            Space();
            if (pos >= text.Length || text[pos++] != ')')
                throw new AssemblyException("Missing ')' in expression");
            return inner;
        }
        if (ch == '\'') {
            int start = pos - 1;
            while (pos < text.Length) {
                if (text[pos++] == '\\' && pos < text.Length)
                    pos++;
                else if (text[pos - 1] == '\'')
                    break;
            }
            string s = Syntax.Bytes(text[start..pos]);
            if (s.Length != 1 || s[0] > 255)
                throw new AssemblyException("Character literal must contain one byte");
            return s[0];
        }
        if (ch == '$' && (pos == text.Length || !Uri.IsHexDigit(text[pos])))
            return pc;
        if (ch == '*')
            return pc;
        if (char.IsDigit(ch) || ch is '$' or '&')
            return Number(pos - 1);
        if (char.IsLetter(ch) || ch is '_' or '.')
            return NameOrFunction(pos - 1);
        throw new AssemblyException($"Unexpected character in expression: {ch}");
    }
    /// <summary>start からの数を読む。$・&amp;・0x・末尾の h は 16 進、0b は 2 進、ほかは 10 進（_ は区切りとして無視）。</summary>
    /// <remarks>A number from start: $, &amp;, 0x or a trailing h for hexadecimal, 0b for binary.</remarks>
    /// <param name="start">数の先頭の位置。</param>
    /// <returns>数の値。</returns>
    /// <exception cref="AssemblyException">数として読めない、64 ビットに入らない。</exception>
    private long Number(int start) {
        while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_'))
            pos++;
        string digits = text[start..pos].Replace("_", "");
        int radix = 10;
        if (digits[0] is '$' or '&') {
            digits = digits[1..];
            radix = 16;
        } else if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
            digits = digits[2..];
            radix = 16;
        } else if (digits.EndsWith('h') || digits.EndsWith('H')) {
            // before 0b: 0B8000h is hexadecimal
            digits = digits[..^1];
            radix = 16;
        } else if (digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) {
            digits = digits[2..];
            radix = 2;
        }
        // Convert takes a 0x of its own.
        if (radix == 16 && !digits.All(Uri.IsHexDigit))
            throw new AssemblyException($"Invalid number: {text[start..pos]}");
        try {
            return Convert.ToInt64(digits, radix);
        } catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) {
            throw new AssemblyException($"Invalid number: {text[start..pos]}");
        }
    }
    /// <summary>start からの名前を読み、その値を返す。後ろに ( があれば関数 LOW（下位 8 ビット）・HIGH（次の 8 ビット）・BANK（ビット 16〜19）を計算する。</summary>
    /// <remarks>A symbol from start, or a function call LOW(...), HIGH(...), BANK(...).</remarks>
    /// <param name="start">名前の先頭の位置。</param>
    /// <returns>名前の値（コンストラクターの symbol で求める）か、関数の値。</returns>
    /// <exception cref="AssemblyException">関数の括弧が閉じない、知らない関数。</exception>
    private long NameOrFunction(int start) {
        while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] is '_' or '.'))
            pos++;
        string name = text[start..pos];
        Space();
        if (pos < text.Length && text[pos] == '(') {
            pos++;
            long argument = Binary(0);
            Space();
            if (pos >= text.Length || text[pos++] != ')')
                throw new AssemblyException("Missing ')' after function");
            return name.ToUpperInvariant() switch {
                "LOW" => argument & 255,
                "HIGH" => (argument >> 8) & 255,
                "BANK" => (argument >> 16) & 15,
                _ => throw new AssemblyException($"Unknown function: {name}")
            };
        }
        return symbol(name);
    }
}

/// <summary>アセンブラの行を読むための小さな関数（注釈の除去、オペランドの分割、文字列）。</summary>
internal static class Syntax
{
    /// <summary>行から ; 以降の注釈を除く（' や " で囲んだ中の ; は残す）。</summary>
    /// <param name="s">行。</param>
    /// <returns>注釈を除いた行（後ろの空白はそのまま）。</returns>
    /// <exception cref="AssemblyException">文字列が閉じていない。</exception>
    public static string StripComment(string s) {
        char quote = '\0';
        for (int i = 0; i < s.Length; i++) {
            if (quote != '\0') {
                if (s[i] == '\\')
                    i++;
                else if (s[i] == quote)
                    quote = '\0';
            } else if (s[i] is '\'' or '"')
                quote = s[i];
            else if (s[i] == ';')
                return s[..i];
        }
        if (quote != '\0')
            throw new AssemblyException("Unterminated string");
        return s;
    }
    /// <summary>オペランドの並びを、括弧と引用符の外の , で分ける。</summary>
    /// <param name="s">オペランドの並び。</param>
    /// <returns>前後の空白を除いたオペランド。空か空白だけなら長さ 0。</returns>
    /// <exception cref="AssemblyException">括弧が合わない、文字列か括弧が閉じない、空のオペランドがある。</exception>
    public static string[] Split(string s) {
        if (string.IsNullOrWhiteSpace(s))
            return [];
        var parts = new List<string>();
        int start = 0;
        var brackets = new Stack<char>();
        char quote = '\0';
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (quote != '\0') {
                if (c == '\\')
                    i++;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c is '\'' or '"')
                quote = c;
            else if (c is '(' or '[')
                brackets.Push(c);
            else if (c is ')' or ']') {
                if (brackets.Count == 0 || brackets.Pop() != (c == ')' ? '(' : '['))
                    throw new AssemblyException("Unbalanced brackets");
            } else if (c == ',' && brackets.Count == 0) {
                parts.Add(s[start..i].Trim());
                start = i + 1;
            }
        }
        if (quote != '\0' || brackets.Count != 0)
            throw new AssemblyException("Unterminated string or bracket");
        parts.Add(s[start..].Trim());
        if (parts.Any(p => p.Length == 0))
            throw new AssemblyException("Empty operand");
        return parts.ToArray();
    }
    /// <summary>
    /// DB の文字列か文字定数を、バイトの並び（1文字＝1バイト）にする。そのまま書ける文字は 7 ビットのものだけで、ほかは \xNN で書く。
    /// </summary>
    /// <remarks>
    /// A string for DB or a character constant: the characters as written are 7-bit, others come as \xNN.
    /// Anything else would be taken for a code the PC-E500 shows as something else.
    /// </remarks>
    /// <param name="s">引用符で囲んだ文字列。</param>
    /// <returns>エスケープを解いた文字列（各文字が 00h〜FFh）。</returns>
    /// <exception cref="AssemblyException">7Fh を超える文字がある、または <see cref="String"/> が例外を投げる書き方の誤り。</exception>
    public static string Bytes(string s) {
        if (s.FirstOrDefault(c => c > 0x7f) is char bad && bad != '\0')
            throw new AssemblyException(
                $"'{bad}' is not a character of the PC-E500 as it is; write its code as a number or \\xNN");
        return String(s);
    }
    /// <summary>引用符で囲んだ文字列のエスケープ（\n \r \t \0 \\ \' \" \xNN）を解く。</summary>
    /// <param name="s">' か " で囲んだ文字列。</param>
    /// <returns>中身の文字列。</returns>
    /// <exception cref="AssemblyException">引用符で囲まれていない、中に囲みと同じ引用符がある、知らないエスケープ、\x の後ろが 16 進 2 桁でない。</exception>
    public static string String(string s) {
        if (s.Length < 2 || s[0] is not ('"' or '\'') || s[^1] != s[0])
            throw new AssemblyException("Quoted string expected");
        var result = new StringBuilder();
        for (int i = 1; i < s.Length - 1; i++) {
            char c = s[i];
            if (c == s[0])
                throw new AssemblyException("Unexpected quote in string");
            if (c == '\\') {
                if (++i >= s.Length - 1)
                    throw new AssemblyException("Incomplete escape");
                c = s[i] switch {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '0' => '\0',
                    '\\' => '\\',
                    '\'' => '\'',
                    '"' => '"',
                    'x' => '\0',
                    _ => throw new AssemblyException("Unknown string escape")
                };
                if (s[i] == 'x') {
                    if (i + 2 >= s.Length - 1)
                        throw new AssemblyException("\\x needs two hex digits");
                    string hex = s.Substring(i + 1, 2);
                    if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                        throw new AssemblyException("\\x needs two hex digits");
                    c = (char)b;
                    i += 2;
                }
            }
            result.Append(c);
        }
        return result.ToString();
    }
}
