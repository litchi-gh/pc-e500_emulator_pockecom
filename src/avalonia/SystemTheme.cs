// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Styling;
namespace PokeCom;

/// <summary>
/// The desktop's light or dark, read before the first window is built.
/// On Linux, Avalonia learns it from the desktop portal only some time after
/// start-up: until then it says Light, and the window's own colours, chosen
/// once, stayed light while the theme's text turned dark-mode white.
/// デスクトップのライト・ダークを、最初のウィンドウを作る前に読む。Linux では
/// Avalonia がどちらかをポータルから知るのが起動の少しあとになり、それまではライトとして
/// 扱われる。そのため一度だけ決めるウィンドウの色はライトのまま、テーマの文字
/// だけがダークの白になっていた。
/// </summary>
/// <remarks>
/// 使い方：設定のテーマが「Light」「Dark」のどちらでもないとき、<see cref="App"/> の Initialize が
/// <see cref="Read"/> を1回だけ呼ぶ。
/// </remarks>
internal static class SystemTheme
{
    /// <summary>
    /// Dark or Light; Default (Avalonia's own guess) when nothing tells.
    /// デスクトップのテーマがダークかライトかを読む。わからなければ Default（Avalonia の判断に任せる）。
    /// </summary>
    /// <remarks>
    /// Linux だけで読む。デスクトップポータル（gdbus）の color-scheme を先に見て、答えが 1 か 2 でなければ
    /// GNOME の設定（gsettings の color-scheme、次に gtk-theme）を見る。外部コマンドをそれぞれ最大1秒待つので、
    /// 起動のときに1回だけ呼ぶ。
    /// </remarks>
    /// <returns>
    /// <see cref="ThemeVariant.Dark"/> か <see cref="ThemeVariant.Light"/>。Linux 以外のときと、ポータルも gsettings も
    /// 答えなかったときは <see cref="ThemeVariant.Default"/>。ポータルが「指定なし」と答え gsettings がないときは
    /// <see cref="ThemeVariant.Light"/>。
    /// </returns>
    internal static ThemeVariant Read() {
        if (!OperatingSystem.IsLinux())
            return ThemeVariant.Default;
        // The portal, as Avalonia asks it, so every desktop that has one answers:
        // 1 dark, 2 light, 0 no preference.
        // ポータル（Avalonia と同じ問い合わせ）：1 がダーク、2 がライト、0 は指定なし。
        string? portal = Run("gdbus", "call", "--session",
            "--dest", "org.freedesktop.portal.Desktop",
            "--object-path", "/org/freedesktop/portal/desktop",
            "--method", "org.freedesktop.portal.Settings.ReadOne",
            "org.freedesktop.appearance", "color-scheme");
        if (portal is not null && Regex.Match(portal, @"uint32 (\d)") is { Success: true } match) {
            string preference = match.Groups[1].Value;
            if (preference == "1")
                return ThemeVariant.Dark;
            if (preference == "2")
                return ThemeVariant.Light;
        }
        // GNOME's own setting, for a desktop without the portal.
        string? scheme = Run("gsettings", "get", "org.gnome.desktop.interface", "color-scheme");
        if (scheme is not null) {
            if (SaysDark(scheme))
                return ThemeVariant.Dark;
            string? gtkTheme = Run("gsettings", "get", "org.gnome.desktop.interface", "gtk-theme");
            return gtkTheme is not null && SaysDark(gtkTheme) ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        return portal is not null ? ThemeVariant.Light : ThemeVariant.Default;
    }

    /// <summary>
    /// Whether a setting's value names a dark theme (in any case).
    /// 設定の値がダークのテーマを指しているか（大文字・小文字を区別せず "dark" を含むか）を返す。
    /// </summary>
    /// <param name="value">gsettings が書き出した値。</param>
    /// <returns>"dark" を含めば <c>true</c>。</returns>
    static bool SaysDark(string value) => value.Contains("dark", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A command's output, or null when it is missing, fails or takes over a second.
    /// コマンドを実行して、標準出力を返す。コマンドがない、失敗した、1秒を過ぎたときは null。
    /// </summary>
    /// <remarks>
    /// 標準エラーは読み捨てる。1秒で終わらなければプロセスを止める。例外は外へ出さない。
    /// </remarks>
    /// <param name="file">実行するコマンド（PATH から探す）。</param>
    /// <param name="args">コマンドの引数（1つずつそのまま渡す）。</param>
    /// <returns>終了コードが 0 なら標準出力の全部。それ以外は <c>null</c>。</returns>
    static string? Run(string file, params string[] args) {
        try {
            var info = new ProcessStartInfo(file) {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args)
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(1000)) {
                try {
                    process.Kill();
                } catch (Exception) { }
                return null;
            }
            return process.ExitCode == 0 ? output.Result : null;
        } catch (Exception) { return null; }
    }
}
