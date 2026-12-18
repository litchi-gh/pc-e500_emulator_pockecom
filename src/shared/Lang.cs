// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
namespace PokeCom;

// UI language. Every user-visible string is written at its point of use as
// L.T(japanese, english); the setting picks which one is shown. The default
// follows the Windows display language the first time the program runs.
/// <summary>表示言語（日本語・英語）の切り替えと、文字列の選択。</summary>
internal static class L
{
    /// <summary>英語で表示するか。</summary>
    internal static bool En {
        get; private set;
    }
    /// <summary>今の言語のコード（ja か en）と、選べる言語。</summary>
    internal static string Code => En ? "en" : "ja";
    /// <summary>選べる言語のコード（ja、en の順）。</summary>
    internal static readonly string[] Codes = ["ja", "en"];
    /// <summary>Windows の表示言語から決める既定の言語。</summary>
    /// <value>表示言語が日本語なら <c>ja</c>、ほかは <c>en</c>。</value>
    internal static string Default => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "ja" : "en";
    /// <summary>言語を設定する（en なら英語、それ以外は日本語）。</summary>
    /// <remarks>使い方：起動時に設定の言語で呼ぶ。以後の <see cref="T"/> の結果が変わる。</remarks>
    /// <param name="code">言語のコード（<c>en</c> か <c>ja</c>）。</param>
    internal static void Set(string code) => En = code == "en";
    /// <summary>今の言語の文字列を選ぶ。</summary>
    /// <remarks>使い方：画面に出す文字列は、使う場所で <c>L.T("日本語", "English")</c> と書く。</remarks>
    /// <param name="ja">日本語</param>
    /// <param name="en">英語</param>
    /// <returns><see cref="En"/> なら <paramref name="en"/>、そうでなければ <paramref name="ja"/>。</returns>
    internal static string T(string ja, string en) => En ? en : ja;
}
