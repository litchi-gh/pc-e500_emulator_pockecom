// SPDX-License-Identifier: GPL-2.0-or-later
// The hooks the Windows program gave its --smoke-test and --manual-shots (src/desktop/Program.cs, MainForm's Test...
// members), for this window: SmokeTest.cs and ManualShots.cs (this folder) use them. In those runs the machine is run
// from here, not by the timer, and nothing saves settings or state.
// Windows 版が --smoke-test・--manual-shots に用意していたもの（src/desktop/Program.cs の MainForm の Test...）を、
// このウィンドウ用にした。
// このフォルダの SmokeTest.cs・ManualShots.cs が使う。そのときの本体はタイマーではなくここから動かし、設定や状態は保存しない。
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using PcKey = Avalonia.Input.Key;
namespace PokeCom;

internal sealed partial class MainWindow
{
    // A test run shows no question: hidden and waited on by build.ps1 and test.ps1, one would hold the build up
    // for ever. The CE-140F's file is written over, a reservation is asked of AskMachineCode or taken as it is.
    // 試験では質問を出さない（隠れたまま待ち続けないように）。CE-140F のファイルは上書きし、
    // 確保は AskMachineCode に聞くか、そのまま読み込む。
    /// <summary>
    /// 試験で、機械語エリアについての質問に答える処理（null なら、取り消せる質問は「いいえ」、ほかは「はい」）。
    /// </summary>
    internal Func<string, ProgramLoader.Answer>? AskMachineCode;
    ProgramLoader.Answer TestAnswer(string title, string question, bool cancel) {
        bool aboutMachineCode = title == ProgramLoader.MachineCodeTitle;
        if (aboutMachineCode && AskMachineCode is not null)
            return AskMachineCode(question);
        return aboutMachineCode && cancel ? ProgramLoader.Answer.No : ProgramLoader.Answer.Yes;
    }
    internal Core TestCore => core ?? throw new InvalidOperationException("ROM not loaded");
    // A command's error, or a stop, is shown in a message and the run goes on: a test run keeps the first,
    // and the test fails on it at the end (TestFailure).
    // コマンドのエラーや実行停止はメッセージで見せて先へ進む。試験の起動では最初の1つを残し、最後にそれで失敗にする。
    /// <summary>試験の起動で、メッセージで見せたエラーや実行停止の最初のもの（なければ null）。</summary>
    internal string? TestFailure {
        get; private set;
    }
    void TestNote(Exception ex) {
        if (driven)
            TestFailure ??= ex.ToString();
    }
    // A job's task is watched: an error outside its own catch (the output folder, the result file) still ends
    // the run as failed.
    // 試験の Task を見張る。試験自身の catch の外の例外（出力先、結果のファイル）でも、失敗として終わらせる。
    /// <summary>試験を走らせ、外へ出た例外は終了コード 1 にしてウィンドウを閉じる。</summary>
    async Task RunJob(Func<Task> run) {
        try {
            await run();
        } catch (Exception ex) {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        if (IsVisible)
            Close();
    }
    /// <summary>試験用：データのフォルダ（最後の区切りなし）。</summary>
    internal string TestRoot => Path.TrimEndingDirectorySeparator(root);
    internal PocketView TestSurface => surface;
    internal HardwareSettings TestSettings => settings;
    internal WindowView TestView => view;
    internal string TestStatus => status.Text;
    internal StatusStrip TestStatusBar => status;
    internal bool TestPaused => paused;
    internal PrinterPaper TestPaper => paper;
    internal IPrintOut TestPrintOut => printOut;
    internal bool TestPrinterSetting => settings.PrinterConnected;
    internal List<byte> TestSioReceived => sioReceived;
    internal int TestBacklogCycles => input.Backlog;
    internal int TestPadHeld => input.Holding.Keys.Count(h => h.Binding is not null);
    /// <summary>試験用：ツールバー（新しい版のお知らせを含む）。</summary>
    internal WrapPanel TestToolbarPanel => bar;
    /// <summary>試験用：ツールバーの見えているボタンの文字。</summary>
    internal List<string> TestToolbar => [
        .. bar.Children.Where(c => c.IsVisible).OfType<Button>().Select(b => b.Content is StackPanel row
            ? row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? ""
            : "")];
    /// <summary>試験用：右クリックのメニューを持つもの（本体の絵、ツールバー、ステータスバー）。</summary>
    internal Control[] TestMenuOwners => [surface, bar, status];
    internal void TestRefresh() => Draw();
    internal void TestDotLines(bool show) => SetLcd(show, surface.Contrast);
    internal void TestSetView(WindowView next) => SetView(next);
    internal void TestDoubleClick() => CycleView();
    internal void TestAppearance(string model) => SetAppearance(model);
    internal string TestShown => Shown;
    internal void TestApplyHardware(HardwareSettings next) {
        ReleaseKeys();
        ApplySettings(next);
    }
    internal void TestClearNotice() {
        notice = null;
        statusKey = default;
        ShowStatus();
    }
    internal void TestAllReset() => AllReset();
    internal void TestSio(bool on) => SetSio(on);
    internal void TestRunCycles(int cycles) => RunCycles(cycles);
    internal void TestKeepPowerOn() => KeepPowerOn();
    internal void TestSetPadConfig(PadConfig c) => padConfig = c;
    internal void TestPad(params string[] controls) => PressPad(controls);
    /// <summary>試験用：保存してある表示に戻す（起動のときと同じ）。</summary>
    internal Task TestRestoreView(HardwareSettings s) {
        settings = s;
        return RestoreView();
    }
    internal bool TestHasWindow(string key) => windows.ContainsKey(key);
    /// <summary>試験用：ウィンドウを開いて返す（開いていれば、そのもの）。</summary>
    internal Window TestWindow(string key) {
        (key switch {
            "debug" => (Action)ShowDebugger,
            "display" => ShowDisplay,
            "settings" => ShowSettings,
            "disk" => ShowDisk,
            "printer" => ShowPrinter,
            "text" => ShowText,
            "sio" => ShowSio,
            "controller" => ShowPad,
            "machine-code" => ShowMachineCode,
            _ => throw new ArgumentException(key)
        })();
        return windows[key];
    }
    /// <summary>試験用：右クリックのメニューの項目（作り直したもの）。</summary>
    internal ContextMenu TestMenu() {
        var menu = new ContextMenu();
        FillMenu(menu, Commands());
        return menu;
    }
    // Open from code, a menu gets no Opening (only a right-click raises it), so it is filled here first.
    // コードから開いたメニューには Opening が来ない（右クリックのときだけ）ので、ここで先に項目を入れる。
    /// <summary>試験用：右クリックのメニューを本体の絵の上に開く（マニュアルの画像用）。</summary>
    internal ContextMenu TestOpenMenu() {
        var menu = surface.ContextMenu!;
        FillMenu(menu, Commands());
        menu.Open(surface);
        return menu;
    }
    // The new version as an automatic check finds it (CheckForUpdate without the network): a skipped one is
    // passed over.
    // 自動の確認で見つけた新しい版として知らせる（CheckForUpdate のネットにつながない部分）。
    // 通知しないことにした版は知らせない。
    /// <summary>試験用：新しい版をツールバーとメニューに知らせる。</summary>
    internal void TestShowUpdate(Release release) {
        if (release.Tag == settings.SkippedUpdate)
            return;
        ShowUpdateNotice(release);
    }
    /// <summary>試験用：お知らせの「このバージョンは通知しない」（OpenUpdate の Skip のあとと同じ）。</summary>
    internal void TestSkipUpdate() {
        if (available is null)
            return;
        settings = settings with {
            SkippedUpdate = available.Tag
        };
        SaveSettings();
        available = null;
        if (updateNotice is not null)
            updateNotice.IsVisible = false;
    }
    /// <summary>試験用：ツールバーのお知らせが見えているか、その文字、右クリックのメニューにあるか。</summary>
    internal (bool Visible, string Text, bool InMenu) TestUpdateNotice => (
        updateNotice?.IsVisible == true,
        updateNotice?.Content is StackPanel row && row.Children[1] is TextBlock label ? label.Text ?? "" : "",
        available is { } a && TestMenu().Items.OfType<MenuItem>()
            .Any(i => i.Header as string == L.T($"新しいバージョン {a.Tag}", $"New version {a.Tag}")));
    /// <summary>試験用：機械語エリアを size バイトにして、打ち終わるまで動かす。</summary>
    internal string TestReserveMachineCode(int size) {
        string said = loader.Reserve(size);
        TestSettle();
        return said;
    }
    /// <summary>試験用：「プログラム読込」（ProgramLoader）で読み込み、打ち終わるまで動かす。</summary>
    internal async Task<string> TestLoadFile(string path, bool run = false) {
        string said = await loader.Load(path, run);
        TestSettle();
        return said;
    }
    internal string TestPaste(string text) {
        string said = input.Paste(text);
        TestSettle();
        return said;
    }
    /// <summary>試験用：そのキー1つの入力にかかるサイクル数（待ち行列に入れて数え、取り消す）。</summary>
    internal int TestKeyCycles(string key) {
        ReleaseKeys();
        input.Tap(Keyboard.Codes[key]);
        int total = input.Backlog;
        ReleaseKeys();
        return total;
    }

    // A keystroke the way the window gets it: KeyDown, TextInput, then KeyUp. Every tap is let go before the next,
    // so one letter key serves for every character.
    // ウィンドウが受け取るのと同じ1打鍵：KeyDown、TextInput、KeyUp。毎回離すので、文字はどれも1つのキーで打てる。
    internal const PcKey TestKey = PcKey.A;
    static KeyEventArgs KeyArgs(PcKey key) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key };
    /// <summary>試験用：PC のキーを押す（押したまま。Windows の自動リピートなら、もう一度呼ぶ）。</summary>
    internal void TestRepeatKey(PcKey key) => OnPcKeyDown(this, KeyArgs(key));
    /// <summary>試験用：文字のキーを押す（もう一度呼べば自動リピート）。</summary>
    internal void TestRepeat(PcKey key, char ch) {
        OnPcKeyDown(this, KeyArgs(key));
        OnPcText(this, new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = ch.ToString() });
    }
    internal void TestRelease(PcKey key) =>
        OnPcKeyUp(this, new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
    /// <summary>試験用：入力の待ち行列が空になるまで動かし、少し進めて描く。</summary>
    internal void TestSettle() {
        while (!input.Idle)
            RunCycles(1024000);
        core!.Run(1024000);
        Draw();
    }
    /// <summary>試験用：文字を1つずつ打つ（Enter は打たない）。</summary>
    internal void TestTypeOnly(string text) {
        foreach (char ch in text) {
            TestRepeat(TestKey, ch);
            TestRelease(TestKey);
            TestSettle();
        }
    }
    /// <summary>試験用：文字を1つずつ打って、Enter を押す。</summary>
    internal void TestText(string text) {
        TestTypeOnly(text);
        TestRepeatKey(PcKey.Enter);
        TestRelease(PcKey.Enter);
        TestSettle();
    }

    // The mouse on the case, as the system sends it: pressed (clicks of a double-click counted), moved, released.
    // 本体の絵の上のマウス（システムが送るのと同じ）：押す（ダブルクリックは回数を数える）、動かす、離す。
    readonly Pointer testPointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
    Point TestRootPoint(Point onSurface) => surface.TranslatePoint(onSurface, this) ?? onSurface;
    /// <summary>試験用：本体の絵の点（コントロールの座標）で左ボタンを押す。</summary>
    internal void TestPointerDown(Point at, int clicks = 1) {
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        surface.RaiseEvent(new PointerPressedEventArgs(
            surface, testPointer, this, TestRootPoint(at), 0, pressed, KeyModifiers.None, clicks));
    }
    /// <summary>試験用：左ボタンを押したまま、画面の点 to へ動かす。</summary>
    internal void TestPointerMove(PixelPoint to) {
        var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        surface.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent, surface, testPointer, this, this.PointToClient(to), 0, held, KeyModifiers.None));
    }
    /// <summary>試験用：左ボタンを離す（画面の点 at で）。</summary>
    internal void TestPointerUp(PixelPoint at) {
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        surface.RaiseEvent(new PointerReleasedEventArgs(
            surface, testPointer, this, this.PointToClient(at), 0, released, KeyModifiers.None, MouseButton.Left));
    }
    /// <summary>試験用：本体の絵の点で、左ボタンを押して離す（clicks はダブルクリックなら 2）。</summary>
    internal void TestClickAt(Point at, int clicks = 1) {
        TestPointerDown(at, clicks);
        TestPointerUp(surface.PointToScreen(at));
    }
    /// <summary>試験用：キー（RESET 穴も）を画面でクリックする。</summary>
    internal void TestPhysicalKey(string id) {
        if (!surface.Keys.Any(k => k.Id == id))
            throw new ArgumentException("Unknown surface key: " + id);
        var k = surface.Keys.First(k => k.Id == id);
        TestClickAt(surface.ToView(k.Bounds.X + k.Bounds.Width / 2, k.Bounds.Y + k.Bounds.Height / 2));
    }
}
