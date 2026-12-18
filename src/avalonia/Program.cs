// SPDX-License-Identifier: GPL-2.0-or-later
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
namespace PokeCom;

/// <summary>Avalonia 版（Windows・Ubuntu 向け）のエントリーポイント。</summary>
internal static class Program
{
    /// <summary>
    /// 起動の引数（ROM、--shot ファイル、--script ファイル、--smoke-test ROM 出力先、
    /// --manual-shots ROM 出力先 [ja|en] [Light|Dark]、--open-folder [rom]）。
    /// </summary>
    internal static string[] Args = [];
    // As the WinForms program did: the tests and --shot draw in the light theme, the manual's pictures in the
    // one given (light when left out). --script keeps the one saved.
    // WinForms 版と同じく、試験と --shot はライト、マニュアルの画像は指定したテーマ（省けばライト）で描く。--script は保存したテーマのまま。
    /// <summary>試験の起動のテーマ（"Light" か "Dark"。試験でなければ null）。</summary>
    /// <remarks>
    /// <see cref="App"/> の Initialize が、保存したテーマより先にこの値を見る。<c>--manual-shots</c> は5番目の引数が
    /// Dark（大文字・小文字を区別しない）なら "Dark"、ほかは "Light"。<c>--smoke-test</c> と <c>--shot</c> は "Light"。
    /// <c>--script</c> は保存したテーマのままにするので null。
    /// </remarks>
    /// <returns>"Light"、"Dark"、または <c>null</c>（保存したテーマを使う）。</returns>
    internal static string? TestTheme() {
        bool hasJob = Args.Length > 2;
        if (hasJob && Args[0] == "--manual-shots")
            return Args.Length > 4 && Args[4].Equals("Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
        if (hasJob && Args[0] == "--smoke-test" || Given("--shot"))
            return "Light";
        return null;
    }
    // As MainWindow reads them: --shot and --script count only with the file after them.
    // MainWindow と同じ読み方：--shot と --script は、後ろにファイルがあるときだけ有効とみなす。
    /// <summary>name の後ろに値が続くか。</summary>
    /// <param name="name">探すオプション（<c>--shot</c> など）。</param>
    /// <returns><see cref="Args"/> に <paramref name="name"/> があり、その後ろにもう1つ引数があれば <c>true</c>。</returns>
    static bool Given(string name) {
        int i = Array.IndexOf(Args, name);
        return i >= 0 && i + 1 < Args.Length;
    }
    /// <summary>試験の起動か（--shot・--script・--smoke-test・--manual-shots。設定と自動保存のファイルを書かない）。</summary>
    internal static bool Testing =>
        Given("--shot") || Given("--script") || Args.Length > 2 && Args[0] is "--smoke-test" or "--manual-shots";
    /// <summary>データのフォルダを使う権利（同じフォルダでもう動いているエミュレータがあれば null。試験の起動では取らない）。</summary>
    internal static IDisposable? Hold;
    /// <summary>ほかのエミュレータが同じデータのフォルダで動いている。</summary>
    internal static bool Busy;
    /// <summary>アプリケーションを動かす前に起きた失敗の理由（ウィンドウで見せる。なければ null）。</summary>
    internal static string? Failure;
    /// <summary>
    /// プログラムのエントリーポイント。データのフォルダを押さえ、Avalonia のアプリケーションを動かす。
    /// </summary>
    /// <remarks>
    /// <c>--open-folder</c> ならデータのフォルダを開くだけで終わる（開けなければ <see cref="Failure"/> に理由を入れて
    /// ウィンドウで見せる）。試験の起動でなければ <see cref="AppFolders.Hold"/> でデータのフォルダを押さえ、ほかのエミュレータが
    /// 使っていれば <see cref="Busy"/> にする。押さえた権利は終わるときに手放す。
    /// </remarks>
    /// <param name="args">起動の引数（<see cref="Args"/> に入れる）。</param>
    /// <returns>終了コード（0 は正常。起動できなかったときや試験の失敗は 0 以外）。</returns>
    [STAThread]
    static int Main(string[] args) {
        Args = args;
        try {
            // The Start menu's "data folder" and the installer's last page open a folder, and nothing else.
            // スタートメニューの「データフォルダ」とインストーラーの最後のページは、フォルダを開くだけ。
            if (args.Length > 0 && args[0] == "--open-folder") {
                try {
                    AppFolders.Open(args.Length > 1 ? args[1] : "");
                    return 0;
                } catch (Exception ex) {
                    // The window that tells it is shown by App, below.
                    // 知らせるウィンドウは、このあと App が出す。
                    L.Set(L.Default);
                    Failure = L.T(
                        "データのフォルダを開けませんでした。\n",
                        "The data folder could not be opened.\n") + ex.Message;
                    Console.Error.WriteLine(ex);
                    Environment.ExitCode = 1;
                }
            } else if (!Testing) {
                Hold = AppFolders.Hold(AppFolders.Data(AppFolders.Program()));
                Busy = Hold is null;
            }
            return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        } finally { Hold?.Dispose(); }
    }
}

/// <summary>アプリケーション：テーマを決め、メインウィンドウを開く。</summary>
internal sealed class App : Application
{
    /// <summary>
    /// 名前、Fluent テーマ、日本語の書体、ライト・ダークを決める。
    /// </summary>
    /// <remarks>
    /// テーマは <see cref="Program.TestTheme"/>、なければ <see cref="MainWindow.SavedTheme"/> の順で決め、
    /// どちらも "Light"・"Dark" でなければ <see cref="SystemTheme.Read"/> でデスクトップに合わせる。
    /// </remarks>
    public override void Initialize() {
        Name = "PC-E500";
        Styles.Add(new FluentTheme());
        // Menus and dialogs too: their own default has no Japanese face on Ubuntu.
        Resources["ContentControlThemeFontFamily"] = Paint.Ui;
        RequestedThemeVariant = (Program.TestTheme() ?? MainWindow.SavedTheme()) switch {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => SystemTheme.Read()
        };
    }
    /// <summary>
    /// メインウィンドウを開く。起動できないとき（データのフォルダを開けない、ほかのエミュレータが動いている、
    /// メインウィンドウを作れない）は、理由だけを見せるウィンドウを開く。
    /// </summary>
    /// <remarks>
    /// UI スレッドで受け止められなかった例外は、試験でなければ知らせて動かし続ける（知らせは一度に1つ）。
    /// 試験の起動で起動できなかったときは、終了コード 1 ですぐ終える。終わるときは
    /// <see cref="Environment.ExitCode"/> をアプリケーションの終了コードに引き継ぐ。
    /// </remarks>
    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            string? notice = Program.Failure ?? (Program.Busy ? AppFolders.AlreadyRunning : null);
            // An error no command caught is shown, and the emulator goes on, as the WinForms program's dialog let it;
            // a test stops on it. One message at a time: an error that keeps coming back is not stacked up.
            // どのコマンドも受け止めなかった例外は見せて、そのまま動かし続ける（WinForms 版のダイアログと同じ）。試験はそこで止める。
            // 知らせは一度に1つ（くり返し起きる例外でウィンドウを積み上げない）。
            bool telling = false;
            Dispatcher.UIThread.UnhandledException += async (_, e) => {
                Console.Error.WriteLine(e.Exception);
                if (Program.Testing)
                    return;
                e.Handled = true;
                if (telling || desktop.MainWindow is not { IsVisible: true } owner)
                    return;
                telling = true;
                try {
                    string text = L.T("思いがけないエラーが起きました。\n", "An unexpected error occurred.\n");
                    await Ask.Message(owner, text + e.Exception.Message);
                } catch (Exception) { } finally { telling = false; }
            };
            Avalonia.Controls.Window? main = null;
            if (notice is null)
                // Anything that stops the start is shown: a program built as a window has no console to print it on.
                // 起動できないときは理由を見せる（ウィンドウのプログラムには、書き出すコンソールがない）。
                try {
                    main = new MainWindow(Program.Args);
                } catch (Exception ex) {
                    L.Set(L.Default);
                    notice = L.T("起動できませんでした。\n", "The emulator could not start.\n") + ex.Message;
                    Console.Error.WriteLine(ex);
                    Environment.ExitCode = 1;
                }
            // The lifetime sets Environment.ExitCode to its own code (0) on the way out: a test's failure is passed on.
            // ライフタイムは終わるときに Environment.ExitCode を自分のコード（0）にする。試験の失敗はここで引き継ぐ。
            desktop.Exit += (_, e) => {
                if (e.ApplicationExitCode == 0)
                    e.ApplicationExitCode = Environment.ExitCode;
            };
            // A test run that could not start ends at once, as failed: nobody is there to close the notice.
            // 起動できなかった試験はすぐ失敗で終える（知らせを閉じる人がいない）。
            if (main is null && Program.Testing)
                Dispatcher.UIThread.Post(() => desktop.Shutdown(1));
            desktop.MainWindow = main ?? NoticeWindow(notice);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>メインウィンドウの代わりに、起動できない理由だけを見せるウィンドウ。</summary>
    /// <param name="notice">見せる文（null なら何も書かない）。</param>
    /// <returns>作ったウィンドウ（まだ開いていない）。</returns>
    static Avalonia.Controls.Window NoticeWindow(string? notice) => new() {
        Title = "PC-E500",
        SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight,
        CanResize = false,
        Content = new Avalonia.Controls.TextBlock {
            Text = notice,
            Margin = new Thickness(24),
            MaxWidth = 460,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        }
    };
}
