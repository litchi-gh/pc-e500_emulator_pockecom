// SPDX-License-Identifier: GPL-2.0-or-later
// The hooks the Windows program gave its --smoke-test and --manual-shots (src/desktop/Program.cs, MainForm's Test...
// members), for this window: SmokeTest.cs and ManualShots.cs (this folder) use them. In those runs the machine is run
// from here, not by the timer, and nothing saves settings or state.
// Windows 版が --smoke-test・--manual-shots に用意していたメンバー（src/desktop/Program.cs の MainForm の Test...）を、
// このウィンドウ用にした。
// このフォルダの SmokeTest.cs・ManualShots.cs が使う。その試験のあいだは、本体をタイマーではなくここから動かし、設定や状態は保存しない。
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
    // 試験では質問を出さない（質問が隠れたまま答えを待ち続けないように）。CE-140F のファイルは上書きし、
    // 機械語エリアの確保は AskMachineCode に聞くか、確保せずにそのまま読み込む。
    /// <summary>
    /// 試験で、機械語エリアについての質問に答える処理（null なら、取り消せる質問は「いいえ」、ほかは「はい」）。
    /// </summary>
    internal Func<string, ProgramLoader.Answer>? AskMachineCode;
    /// <summary>試験の起動で、<see cref="ProgramLoader"/> の質問にウィンドウを出さずに答える。</summary>
    /// <param name="title">質問のタイトル（<see cref="ProgramLoader.MachineCodeTitle"/> なら機械語エリアについての質問）。</param>
    /// <param name="question">質問の文。</param>
    /// <param name="cancel">「キャンセル」も選べる質問か。</param>
    /// <returns>
    /// 機械語エリアの質問で <see cref="AskMachineCode"/> があれば、その答え。なければ、取り消せる機械語エリアの質問は
    /// <see cref="ProgramLoader.Answer.No"/>、ほかは <see cref="ProgramLoader.Answer.Yes"/>。
    /// </returns>
    ProgramLoader.Answer TestAnswer(string title, string question, bool cancel) {
        bool aboutMachineCode = title == ProgramLoader.MachineCodeTitle;
        if (aboutMachineCode && AskMachineCode is not null)
            return AskMachineCode(question);
        return aboutMachineCode && cancel ? ProgramLoader.Answer.No : ProgramLoader.Answer.Yes;
    }
    /// <summary>試験用：今の本体。</summary>
    /// <exception cref="InvalidOperationException">ROM を開いていない。</exception>
    internal Core TestCore => core ?? throw new InvalidOperationException("ROM not loaded");
    // A command's error, or a stop, is shown in a message and the run goes on: a test run keeps the first,
    // and the test fails on it at the end (TestFailure).
    // コマンドのエラーや実行停止はメッセージで見せて先へ進む。試験の起動では最初の1つを残し、それがあれば最後に試験を失敗にする。
    /// <summary>試験の起動で、最初にメッセージで見せたエラーか実行停止（なければ null）。</summary>
    internal string? TestFailure {
        get; private set;
    }
    /// <summary>試験が本体を動かしているとき（<c>--smoke-test</c>・<c>--manual-shots</c>）、最初の例外を <see cref="TestFailure"/> に残す。</summary>
    /// <param name="ex">メッセージで見せた例外。</param>
    void TestNote(Exception ex) {
        if (driven)
            TestFailure ??= ex.ToString();
    }
    // A job's task is watched: an error outside its own catch (the output folder, the result file) still ends
    // the run as failed.
    // 試験の Task を監視する。試験自身の catch の外で起きた例外（出力先のフォルダや結果のファイルのもの）でも、失敗として終わらせる。
    /// <summary>試験を走らせ、外へ出た例外は終了コード 1 にしてウィンドウを閉じる。</summary>
    /// <remarks>終わったら（成功でも）ウィンドウを閉じる。例外は標準エラーに書く。</remarks>
    /// <param name="run">試験（SmokeTest.Run か ManualShots.Run）。</param>
    /// <returns>試験が終わり、ウィンドウを閉じると完了するタスク。</returns>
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
    /// <summary>試験用：本体の絵。</summary>
    internal PocketView TestSurface => surface;
    /// <summary>試験用：今の設定。</summary>
    internal HardwareSettings TestSettings => settings;
    /// <summary>試験用：今のウィンドウの表示（通常、本体だけ、画面だけ）。</summary>
    internal WindowView TestView => view;
    /// <summary>試験用：ステータスバーの文字。</summary>
    internal string TestStatus => status.Text;
    /// <summary>試験用：ステータスバー。</summary>
    internal StatusStrip TestStatusBar => status;
    /// <summary>試験用：一時停止しているか。</summary>
    internal bool TestPaused => paused;
    /// <summary>試験用：CE-126P の紙。</summary>
    internal PrinterPaper TestPaper => paper;
    /// <summary>試験用：印刷先（PC のプリンター）。</summary>
    internal IPrintOut TestPrintOut => printOut;
    /// <summary>試験用：設定で CE-126P をつないでいるか。</summary>
    internal bool TestPrinterSetting => settings.PrinterConnected;
    /// <summary>試験用：15 ピンのシリアルで本体が送ったバイト（ためたもの）。</summary>
    internal List<byte> TestSioReceived => sioReceived;
    /// <summary>試験用：キー入力の待ち行列を送り終えるまでのサイクル数。</summary>
    internal int TestBacklogCycles => input.Backlog;
    /// <summary>試験用：コントローラーの割り当てで押したままにしているキーの数。</summary>
    internal int TestPadHeld => input.Holding.Keys.Count(h => h.Binding is not null);
    /// <summary>試験用：PC の左 Shift で本体の SHIFT を押したままにしているか。</summary>
    internal bool TestPcShiftHeld => PcShiftHeld;
    /// <summary>試験用：画面でクリックした SHIFT・CTRL が押したままか。</summary>
    /// <param name="name">"SHIFT" か "CTRL"。</param>
    internal bool TestClickedHeld(string name) => input.Held.Contains(Keyboard.Codes[name]);
    /// <summary>試験用：ツールバー（新しいバージョンのお知らせを含む）。</summary>
    internal WrapPanel TestToolbarPanel => bar;
    /// <summary>試験用：本体のカセット。</summary>
    internal Cassette TestCassette => cassette;
    /// <summary>試験用：ツールバーの見えているボタンの文字。</summary>
    internal List<string> TestToolbar => [
        .. bar.Children.Where(c => c.IsVisible).OfType<Button>().Select(b => b.Content is StackPanel row
            ? row.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? ""
            : "")];
    /// <summary>試験用：右クリックのメニューを持つもの（本体の絵、ツールバー、ステータスバー）。</summary>
    internal Control[] TestMenuOwners => [surface, bar, status];
    /// <summary>試験用：LCD とステータスバーを読み直して描く（<see cref="Draw"/>）。</summary>
    internal void TestRefresh() => Draw();
    /// <summary>試験用：リアル表示（ドットのすき間）を切り替える。コントラストは今のまま。</summary>
    /// <param name="show">リアル表示にするか。</param>
    internal void TestDotLines(bool show) => SetLcd(show, surface.Contrast);
    /// <summary>試験用：ウィンドウの表示を変える（<see cref="SetView"/>）。</summary>
    /// <param name="next">新しい表示。</param>
    internal void TestSetView(WindowView next) => SetView(next);
    /// <summary>試験用：本体の絵のダブルクリックと同じく、ウィンドウの表示を次へ回す。</summary>
    internal void TestDoubleClick() => CycleView();
    /// <summary>試験用：本体の外観を変える（設定には残さない）。</summary>
    /// <param name="model">外観の型番（"PC-E500" など）。</param>
    internal void TestAppearance(string model) => SetAppearance(model);
    /// <summary>試験用：設定と ROM から決まる外観の型番（<see cref="Shown"/>）。</summary>
    internal string TestShown => Shown;
    /// <summary>試験用：キーを離してから、設定を適用する（<see cref="ApplySettings"/>）。</summary>
    /// <param name="next">新しい設定。</param>
    internal void TestApplyHardware(HardwareSettings next) {
        ReleaseKeys();
        ApplySettings(next);
    }
    /// <summary>試験用：ステータスバーのお知らせを消して、描き直す。</summary>
    internal void TestClearNotice() {
        notice = null;
        statusKey = default;
        ShowStatus();
    }
    /// <summary>試験用：オールリセット（<see cref="AllReset"/>）。</summary>
    internal void TestAllReset() => AllReset();
    /// <summary>試験用：15 ピンに PC をつなぐか外す（<see cref="SetSio"/>）。</summary>
    /// <param name="on">つなぐなら <c>true</c>。</param>
    internal void TestSio(bool on) => SetSio(on);
    /// <summary>試験用：キー入力の待ち行列を進めながら、CPU を動かす（<see cref="RunCycles"/>）。</summary>
    /// <param name="cycles">実行するサイクル数。</param>
    internal void TestRunCycles(int cycles) => RunCycles(cycles);
    /// <summary>試験用：録画を始め、本体を動かして音と絵を録り、止めたファイルを移す（保存先は聞かない）。</summary>
    /// <param name="seconds">録る長さ（本体の秒）。</param>
    /// <param name="path">移す先。</param>
    /// <returns>移し終えると完了するタスク。</returns>
    internal async Task TestRecord(double seconds, string path) {
        // The sound made before the start is not part of the recording.
        Native.e500_audio(core!.Handle, soundBuffer, soundBuffer.Length);
        var r = await Recorder.Start();
        recorder = r;
        try {
            for (int i = 0; i < seconds * Recorder.Fps; i++) {
                RunCycles(KeyInput<HoldBy>.CpuHz / Recorder.Fps);
                r.Audio(soundBuffer, Native.e500_audio(core!.Handle, soundBuffer, soundBuffer.Length));
                Draw();
            }
        } finally { recorder = null; }
        File.Move(await r.Stop(), path, true);
    }
    /// <summary>試験用：自動電源 OFF を止める処理を1回行う（<see cref="KeepPowerOn"/>）。</summary>
    internal void TestKeepPowerOn() => KeepPowerOn();
    /// <summary>試験用：コントローラーの設定を差し替える（ファイルには書かない）。</summary>
    /// <param name="c">使う設定。</param>
    internal void TestSetPadConfig(PadConfig c) => padConfig = c;
    /// <summary>試験用：コントローラーの操作が押されたことにする（<see cref="PressPad"/>）。</summary>
    /// <param name="controls">押されている操作の名前（ここにないものは離す）。</param>
    internal void TestPad(params string[] controls) => PressPad(controls);
    /// <summary>試験用：保存してある表示に戻す（起動のときと同じ）。</summary>
    /// <param name="s">使う設定（今の設定と差し替える）。</param>
    /// <returns>戻し終えると完了するタスク。</returns>
    internal Task TestRestoreView(HardwareSettings s) {
        settings = s;
        return RestoreView();
    }
    /// <summary>試験用：その名前のウィンドウが開いているか。</summary>
    /// <param name="key">ウィンドウの名前（"settings"、"display" など）。</param>
    /// <returns>開いていれば <c>true</c>。</returns>
    internal bool TestHasWindow(string key) => windows.ContainsKey(key);
    /// <summary>試験用：ウィンドウを開いて返す（開いていれば、そのもの）。</summary>
    /// <param name="key">
    /// ウィンドウの名前：debug、display、settings、disk、printer、text、sio、controller、machine-code。
    /// </param>
    /// <returns>開いたウィンドウ。</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> が上のどれでもない。</exception>
    /// <exception cref="InvalidOperationException">machine-code で、ROM を開いていないか機械語エリアを読めない。</exception>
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
    /// <returns>今の状態で項目を入れた、新しいメニュー（開かない）。</returns>
    internal ContextMenu TestMenu() {
        var menu = new ContextMenu();
        FillMenu(menu, Commands());
        return menu;
    }
    // Open from code, a menu gets no Opening (only a right-click raises it), so it is filled here first.
    // コードから開いたメニューには Opening が来ない（右クリックのときだけ）ので、ここで先に項目を入れる。
    /// <summary>試験用：右クリックのメニューを本体の絵の上に開く（マニュアルの画像用）。</summary>
    /// <returns>開いたメニュー。</returns>
    internal ContextMenu TestOpenMenu() {
        var menu = surface.ContextMenu!;
        FillMenu(menu, Commands());
        menu.Open(surface);
        return menu;
    }
    // The new version as an automatic check finds it (CheckForUpdate without the network): a skipped one is
    // passed over.
    // 自動の確認で見つけた新しいバージョンとして知らせる（CheckForUpdate のネットにつながない部分）。
    // 通知しないことにしたバージョンは知らせない。
    /// <summary>試験用：新しいバージョンをツールバーとメニューで知らせる。</summary>
    /// <param name="release">知らせるバージョン（通知しないことにしたバージョンなら何もしない）。</param>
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
    /// <param name="size">機械語エリアの大きさ（バイト）。</param>
    /// <returns><see cref="ProgramLoader.Reserve"/> の結果のメッセージ。</returns>
    internal string TestReserveMachineCode(int size) {
        string said = loader.Reserve(size);
        TestSettle();
        return said;
    }
    /// <summary>試験用：「プログラム読込」（ProgramLoader）で読み込み、打ち終わるまで動かす。</summary>
    /// <param name="path">読み込むファイル（.BAS、.BIN、.TXT）。</param>
    /// <param name="run">読み込んだあと実行するか（BAS は RUN、BIN は CALL）。</param>
    /// <returns><see cref="ProgramLoader.Load"/> の結果のメッセージ。</returns>
    internal async Task<string> TestLoadFile(string path, bool run = false) {
        string said = await loader.Load(path, run);
        TestSettle();
        return said;
    }
    /// <summary>試験用：文字列をキー入力として貼り付け、打ち終わるまで動かす。</summary>
    /// <param name="text">貼り付ける文字列（改行は ENTER）。</param>
    /// <returns><see cref="KeyInput{TBy}.Paste"/> の結果のメッセージ。</returns>
    internal string TestPaste(string text) {
        string said = input.Paste(text);
        TestSettle();
        return said;
    }
    /// <summary>試験用：そのキー1つの入力にかかるサイクル数（待ち行列に入れて数え、取り消す）。</summary>
    /// <param name="key">本体のキーの名前（<see cref="Keyboard.Codes"/> のキー）。</param>
    /// <returns>待ち行列を送り終えるまでのサイクル数。</returns>
    /// <exception cref="KeyNotFoundException"><paramref name="key"/> が本体のキーの名前でない。</exception>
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
    /// <summary>試験で文字を打つときに押す PC のキー（どの文字もこのキーで打つ）。</summary>
    internal const PcKey TestKey = PcKey.A;
    /// <summary>KeyDown のイベントの引数を作る。</summary>
    /// <param name="key">押す PC のキー。</param>
    /// <returns>修飾キーのない KeyDown の引数。</returns>
    static KeyEventArgs KeyArgs(PcKey key) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key };
    /// <summary>試験用：PC のキーを押す（押したまま。Windows の自動リピートなら、もう一度呼ぶ）。</summary>
    /// <param name="key">押す PC のキー。</param>
    internal void TestRepeatKey(PcKey key) => OnPcKeyDown(this, KeyArgs(key));
    /// <summary>試験用：文字のキーを押す（もう一度呼べば自動リピート）。</summary>
    /// <param name="key">押す PC のキー。</param>
    /// <param name="ch">そのキーで入る文字（TextInput で送る）。</param>
    internal void TestRepeat(PcKey key, char ch) {
        OnPcKeyDown(this, KeyArgs(key));
        OnPcText(this, new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = ch.ToString() });
    }
    /// <summary>試験用：PC の左 Shift を押す・離す。</summary>
    /// <param name="down">押すなら <c>true</c>。</param>
    internal void TestPcShift(bool down) {
        if (down)
            OnPcKeyDown(this, new KeyEventArgs {
                RoutedEvent = InputElement.KeyDownEvent, Key = PcKey.LeftShift, KeyModifiers = KeyModifiers.Shift
            });
        else
            TestRelease(PcKey.LeftShift);
    }
    /// <summary>試験用：PC の Shift を押したまま、文字を1つずつ打つ（人が大文字や記号を打つときと同じ）。</summary>
    /// <param name="text">打つ文字列。</param>
    internal void TestTypeWithShift(string text) {
        foreach (char ch in text) {
            TestPcShift(true);
            TestRepeat(TestKey, ch);
            TestRelease(TestKey);
            TestPcShift(false);
            TestSettle();
        }
    }
    /// <summary>試験用：PC のキーを離す。</summary>
    /// <param name="key">離す PC のキー。</param>
    internal void TestRelease(PcKey key) =>
        OnPcKeyUp(this, new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key });
    /// <summary>試験用：入力の待ち行列が空になるまで動かし、少し進めて描く。</summary>
    /// <remarks>空になるまで 1,024,000 サイクルずつ動かし、そのあと 1,024,000 サイクル進める。ROM を開いてから呼ぶ。</remarks>
    internal void TestSettle() {
        while (!input.Idle)
            RunCycles(1024000);
        core!.Run(1024000);
        Draw();
    }
    /// <summary>試験用：文字を1つずつ打つ（Enter は打たない）。</summary>
    /// <param name="text">打つ文字列（1文字ごとに打ち終わるまで動かす）。</param>
    internal void TestTypeOnly(string text) {
        foreach (char ch in text) {
            TestRepeat(TestKey, ch);
            TestRelease(TestKey);
            TestSettle();
        }
    }
    /// <summary>試験用：文字を1つずつ打って、Enter を押す。</summary>
    /// <param name="text">打つ文字列。</param>
    internal void TestText(string text) {
        TestTypeOnly(text);
        TestRepeatKey(PcKey.Enter);
        TestRelease(PcKey.Enter);
        TestSettle();
    }

    // The mouse on the case, as the system sends it: pressed (clicks of a double-click counted), moved, released.
    // 本体の絵の上のマウス（システムが送るのと同じ）：押す（ダブルクリックは回数を数える）、動かす、離す。
    /// <summary>試験のマウスの操作に使うポインター。</summary>
    readonly Pointer testPointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true);
    /// <summary>本体の絵の座標の点を、ウィンドウの座標にする。</summary>
    /// <param name="onSurface">本体の絵（コントロール）の座標の点。</param>
    /// <returns>ウィンドウの座標の点（変換できなければ、そのまま）。</returns>
    Point TestRootPoint(Point onSurface) => surface.TranslatePoint(onSurface, this) ?? onSurface;
    /// <summary>試験用：本体の絵の点（コントロールの座標）で左ボタンを押す。</summary>
    /// <param name="at">押す点（本体の絵のコントロールの座標）。</param>
    /// <param name="clicks">続けてクリックした回数（ダブルクリックなら 2）。</param>
    internal void TestPointerDown(Point at, int clicks = 1) {
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        surface.RaiseEvent(new PointerPressedEventArgs(
            surface, testPointer, this, TestRootPoint(at), 0, pressed, KeyModifiers.None, clicks));
    }
    /// <summary>試験用：左ボタンを押したまま、マウスを画面の点 to へ動かす。</summary>
    /// <param name="to">動かす先（画面のピクセル）。</param>
    internal void TestPointerMove(PixelPoint to) {
        var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        surface.RaiseEvent(new PointerEventArgs(
            InputElement.PointerMovedEvent, surface, testPointer, this, this.PointToClient(to), 0, held, KeyModifiers.None));
    }
    /// <summary>試験用：左ボタンを離す（画面の点 at で）。</summary>
    /// <param name="at">離す点（画面のピクセル）。</param>
    internal void TestPointerUp(PixelPoint at) {
        var released = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        surface.RaiseEvent(new PointerReleasedEventArgs(
            surface, testPointer, this, this.PointToClient(at), 0, released, KeyModifiers.None, MouseButton.Left));
    }
    /// <summary>試験用：本体の絵の点で、左ボタンを押して離す（clicks はダブルクリックなら 2）。</summary>
    /// <param name="at">クリックする点（本体の絵のコントロールの座標）。</param>
    /// <param name="clicks">続けてクリックした回数。</param>
    internal void TestClickAt(Point at, int clicks = 1) {
        TestPointerDown(at, clicks);
        TestPointerUp(surface.PointToScreen(at));
    }
    /// <summary>試験用：キー（RESET 穴も）を画面でクリックする。</summary>
    /// <param name="id">キーの Id（<see cref="PocketLayout.Key"/> の Id）。</param>
    /// <exception cref="ArgumentException">今の外観にその Id のキーがない。</exception>
    internal void TestPhysicalKey(string id) => TestClickAt(TestKeyPoint(id));
    /// <summary>試験用：キーを画面で ms ミリ秒押してから離す。</summary>
    /// <param name="id">キーの Id。</param>
    /// <param name="ms">押している時間（ミリ秒）。</param>
    /// <returns>離すと完了するタスク。</returns>
    internal async Task TestPressPhysicalKey(string id, int ms) {
        var at = TestKeyPoint(id);
        TestPointerDown(at);
        await Task.Delay(ms);
        TestPointerUp(surface.PointToScreen(at));
    }
    /// <summary>キーの真ん中の点（本体の絵のコントロールの座標）。</summary>
    /// <param name="id">キーの Id。</param>
    /// <returns>キーの真ん中。</returns>
    /// <exception cref="ArgumentException">今の外観にその Id のキーがない。</exception>
    Point TestKeyPoint(string id) {
        if (!surface.Keys.Any(k => k.Id == id))
            throw new ArgumentException("Unknown surface key: " + id);
        var k = surface.Keys.First(k => k.Id == id);
        return surface.ToView(k.Bounds.X + k.Bounds.Width / 2, k.Bounds.Y + k.Bounds.Height / 2);
    }
}
