// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PcKey = Avalonia.Input.Key;
namespace PokeCom;

/// <summary>
/// Avalonia 版のメインウィンドウ。本体の絵、ツールバー、ステータスバーを持ち、画面の書き換えごとに
/// エミュレーションを進める。データのフォルダと設定ファイルは Windows 版と同じ。
/// </summary>
/// <remarks>
/// 使い方：<see cref="App"/> が起動の引数を渡して1つだけ作る。開いたあと（Opened）に <see cref="StartUp"/> が ROM を開いて
/// 動かし始める。本体は画面の書き換えごと（<see cref="NextFrame"/>）と 8 ミリ秒ごとのタイマーで進める。
/// すべて UI スレッドで動く。試験の起動で使うメンバーは MainWindow.Test.cs にある。
/// </remarks>
internal sealed partial class MainWindow : Window
{
    /// <summary>テーマのスタイルはふつうの <see cref="Window"/> のものを使う。</summary>
    protected override Type StyleKeyOverride => typeof(Window);
    /// <summary>今の本体（ROM を開いていなければ null）。</summary>
    Core? core;
    /// <summary>本体の絵（キーのクリックも受ける）。</summary>
    readonly PocketView surface = new();
    /// <summary>キーを押したままにしている元：PC のキーか、コントローラーの割り当て。</summary>
    /// <param name="Key">PC のキー（コントローラーなら <see cref="PcKey.None"/>）。</param>
    /// <param name="Binding">コントローラーの割り当て（PC のキーなら null）。</param>
    readonly record struct HoldBy(PcKey Key, string? Binding = null);
    /// <summary>本体へ送るキー入力の待ち行列。</summary>
    readonly KeyInput<HoldBy> input;
    /// <summary>「プログラム読込」と機械語エリアの確保を行うもの。</summary>
    readonly ProgramLoader loader;
    /// <summary>本体のカセット（CSAVE の音を WAV にし、入れた WAV を CLOAD に流す）。</summary>
    readonly Cassette cassette = new();
    /// <summary>CSAVE の WAV の保存先を聞いている間か（その間に終わった次のファイルは捨てる）。</summary>
    bool askingTape;
    /// <summary>録画（していなければ null）と、録画を始めているか止めている途中か。</summary>
    Recorder? recorder;
    bool recordBusy;
    /// <summary>ツールバーの録画のボタンの文字とアイコン（録画中は止めるボタンと時間にする）。</summary>
    TextBlock? recordText;
    Viewbox? recordIcon;
    /// <summary>音声の出力。</summary>
    readonly ISound audio;
    /// <summary>CE-126P の紙（印字された行をためる）。</summary>
    readonly PrinterPaper paper = new();
    /// <summary>CE-126P の行を PC のプリンターへ送るもの。</summary>
    readonly IPrintOut printOut = PrintOut.Open();
    /// <summary>RAM と状態を裏でファイルへ書くもの（自動保存）。</summary>
    readonly PersistentWriter writer = new();
    /// <summary>本体から音を受け取るバッファ（48000 サンプル＝48kHz で1秒分）。</summary>
    readonly short[] soundBuffer = new short[48000];
    /// <summary>起動からの時間（本体を進める量、お知らせの時刻、自動保存の間隔に使う）。</summary>
    readonly Stopwatch clock = Stopwatch.StartNew();
    /// <summary>画面の書き換えがないとき（最小化など）も本体を進める、8 ミリ秒ごとのタイマー。</summary>
    readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
    /// <summary>root はデータのフォルダ（rom・state・drive-x など）、programRoot はプログラムのフォルダ。</summary>
    readonly string root, programRoot;
    /// <summary>試験用（--shot・--script・--smoke-test・--manual-shots）。設定と自動保存のファイルを書かない。</summary>
    readonly bool testing;
    /// <summary>試験が本体を動かす（--smoke-test・--manual-shots。タイマーでは動かさず、質問にはウィンドウを出さずに答える）。</summary>
    readonly bool driven;
    /// <summary>今の設定（settings.json）。</summary>
    HardwareSettings settings = new();
    /// <summary>
    /// paused は一時停止中か、lastOff は前のコマで電源 OFF だったか、
    /// saveOwed は前の書き込みが終わらず自動保存を延ばしているか、fault は実行停止をもう知らせたか。
    /// </summary>
    bool paused, lastOff, saveOwed, fault;
    /// <summary>LCD を最後に読み直したときの本体と、そのサイクル数。</summary>
    Core? drawnCore;
    ulong drawnCycles;
    /// <summary>previous は前に本体を進めた時刻、lastSaved は前に自動保存した時刻、frameAt は前に描いた時刻（どれも秒）。</summary>
    double previous, lastSaved, frameAt;
    /// <summary>自動電源 OFF の残り時間を最後に初めの値へ戻したときの、本体のサイクル数。</summary>
    ulong heldAt;
    /// <summary>speedIndex は速さ（<see cref="Speeds"/> の番号。初めは 1x）、frames は描いた回数。</summary>
    int speedIndex = 1, frames;
    /// <summary>速さの名前（メニューとステータスバー）。</summary>
    static readonly string[] Speeds = ["0.5x", "1x", "2x", "4x"];
    /// <summary>速さの倍率（<see cref="Speeds"/> と同じ順）。</summary>
    static readonly double[] Rates = [0.5, 1, 2, 4];
    /// <summary>今のウィンドウの表示（通常、本体だけ、画面だけ）。</summary>
    WindowView view = WindowView.Normal;
    /// <summary>通常の表示のときの大きさ（normalPosition・normalMaximized と組で、枠のない表示から戻すときに使う）。</summary>
    Size normalSize;
    /// <summary>通常の表示のときの位置（画面のピクセル）。</summary>
    PixelPoint normalPosition;
    /// <summary>通常の表示のときに最大化していたか。</summary>
    bool normalMaximized;
    /// <summary>ツールバー、ステータスバー、本体の絵を並べる枠。</summary>
    readonly DockPanel frame = new();
    /// <summary>本体の絵を回すもの（画面設定の「画面の向き」。中の絵は回す前の向きで並べる）。</summary>
    readonly LayoutTransformControl turner = new();
    /// <summary>ツールバー。</summary>
    readonly WrapPanel bar = new() { Margin = new Thickness(10, 6, 10, 4) };
    /// <summary>ステータスバー。</summary>
    readonly StatusStrip status = new() { ShortOrder = [3, 4, 6, 5, 2, 1, 0] };
    /// <summary>開いているウィンドウ（"settings"、"display" などの名前ごとに1つ）。</summary>
    readonly Dictionary<string, Window> windows = [];
    /// <summary>ツールバーの「一時停止」の文字（「再開」と切り替える）。</summary>
    TextBlock? pauseText;
    /// <summary>ツールバーの「一時停止」のアイコン（再開の形と差し替える）。</summary>
    Viewbox? pauseIcon;
    /// <summary>ツールバーの、新しいバージョンのお知らせのボタン（新しいバージョンがなければ隠す）。</summary>
    Button? updateNotice;
    /// <summary>見つけた新しいバージョン（なければ null）。</summary>
    Release? available;
    /// <summary>ステータスバーのお知らせの文。</summary>
    string? notice;
    /// <summary>ステータスバーのお知らせを消す時刻（秒）。</summary>
    double noticeUntil;

    /// <summary>設定ファイルのテーマ（読めなければシステムに合わせる）。</summary>
    /// <remarks>ウィンドウを作る前に、<see cref="App"/> の Initialize が呼ぶ。</remarks>
    /// <returns>設定の Theme（"System"、"Light"、"Dark"）。読めなければ "System"。</returns>
    internal static string SavedTheme() {
        try {
            string file = Path.Combine(AppFolders.Data(AppFolders.Program()), "state", "settings.json");
            return HardwareSettings.Load(file).Theme;
        } catch (Exception) { return "System"; }
    }
    /// <summary>
    /// 設定を読み、音声・本体の絵・ツールバー・ステータスバーを用意し、イベントをつなぐ。ROM はウィンドウを開いたあとで開く。
    /// </summary>
    /// <remarks>
    /// 試験の起動（<c>--shot</c>・<c>--script</c>・<c>--smoke-test</c>・<c>--manual-shots</c>）では設定ファイルを読まず、
    /// 既定の設定で動く。データのフォルダを作れないときなどは例外を出す（<see cref="App"/> が起動できない理由として見せる）。
    /// </remarks>
    /// <param name="args">起動の引数（ROM のファイル、試験のオプション）。</param>
    internal MainWindow(string[] args) {
        programRoot = AppFolders.Program();
        root = AppFolders.Data(programRoot);
        // 引数 name の次の値（name がないか、後ろに値がなければ null）。
        string? Option(string name) {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        string? shot = Option("--shot"), script = Option("--script");
        // --smoke-test ROM folder and --manual-shots ROM folder [ja|en] [Light|Dark]: run by SmokeTest.cs and
        // ManualShots.cs once open.
        // --smoke-test と --manual-shots は、ウィンドウを開いたあとで SmokeTest.cs・ManualShots.cs が行う。
        string? job = args.Length > 2 && args[0] is "--smoke-test" or "--manual-shots" ? args[0] : null;
        driven = job is not null;
        testing = shot is not null || script is not null || driven;
        input = new(() => core, () => paused, surface.SetPressed);
        loader = new(() => core, input, () => paused, () => settings.DiskFolder, Notify, Draw, AnswerLoader, AnswerText,
            cassette, () => settings.TapeAutoLoad);
        string? problem = null, kept = null, padProblem = null, padKept = null;
        if (AppFolders.IsInstalled(programRoot))
            AppFolders.Prepare(root);
        else
            Directory.CreateDirectory(Path.Combine(root, "rom"));
        if (!testing) {
            string file = Path.Combine(root, "state", "settings.json");
            settings = HardwareSettings.LoadOrReset(file, out problem, out kept);
            padConfig = PadConfig.Load(PadConfigPath, out padProblem, out padKept);
        }
        // The smoke test reads the Japanese words, whatever the system's language; the manual's pictures are in
        // the one asked for.
        // スモークテストは日本語の表示を読むので、システムの言語によらず日本語にする。マニュアルの画像は指定の言語で撮る。
        if (job == "--smoke-test")
            settings = settings with {
                Language = "ja"
            };
        else if (job == "--manual-shots")
            settings = settings with {
                Language = args.Length > 3 ? args[3] : "ja"
            };
        L.Set(settings.Language.Length > 0 ? settings.Language : L.Default);
        padConfig.NameBuiltins();
        if (string.IsNullOrWhiteSpace(settings.DiskFolder))
            settings = settings with {
                DiskFolder = Path.Combine(root, "drive-x")
            };
        audio = ISound.Open();
        audio.Muted = settings.Muted;
        audio.Volume = settings.Volume / 100f;
        surface.SetModel(Shown);
        surface.SetLcd(settings.LcdDotLines, settings.LcdContrast);
        surface.SetAfterimage(settings.LcdAfterimage, settings.LcdAfterimageReal);
        Turn(settings.Rotation);
        Title = TitleOf(Shown);
        FontFamily = Paint.Ui;
        FontSize = 13;
        Background = Paint.Solid(Ui.Window);
        if (typeof(MainWindow).Assembly.GetManifestResourceStream("pc-e500.png") is { } icon)
            using (icon)
                Icon = new WindowIcon(icon);
        SetStartSize();
        var commands = Commands();
        BuildLayout(commands);
        HookSurface();
        HookFileDrop();
        KeyDown += OnPcKeyDown;
        KeyUp += OnPcKeyUp;
        TextInput += OnPcText;
        Deactivated += (_, _) => {
            input.UnholdAll();
            downKeys.Clear();
        };
        Closing += OnClosing;
        // A frameless view moved by its case keeps its place, written once the moving has stopped.
        // 枠のない表示のウィンドウを動かしたら、止まってから位置を設定に書く。
        moved.Tick += (_, _) => {
            moved.Stop();
            if (view != WindowView.Normal) {
                RememberView();
                SaveSettings();
            }
        };
        PositionChanged += (_, _) => {
            if (view == WindowView.Normal || testing)
                return;
            moved.Stop();
            moved.Start();
        };
        HookWindowsMessages();
        Closed += (_, _) => CleanUpAfterClose();
        paper.LineAdded += line => printOut.Line(line, core?.Font ?? []);
        // A USB printer found on another port keeps its new path in the settings.
        printOut.Moved += to => Dispatcher.UIThread.Post(() => {
            settings = settings with {
                PrintTo = to
            };
            SaveSettings();
        });
        if (!testing && settings.PrintTo is not null)
            printOut.Select(settings.PrintTo);
        // The machine runs between frames too, for the keys and the sound.
        // Avalonia drops an exception thrown in a timer's tick and the timer never ticks again: it is caught here.
        // Avalonia はタイマーの Tick で起きた例外を捨て、そのタイマーを二度と動かさない。そのため、例外はここで受け止める。
        timer.Tick += (_, _) => Guard(() => {
            Advance();
            if (clock.Elapsed.TotalSeconds - frameAt > 0.1)
                Draw();
        });
        Opened += async (_, _) => await StartUp(
            args, shot, script, job,
            problem is null ? null : HardwareSettings.StartNote(problem, kept, settings.Unread),
            padProblem is null ? null : PadNote(padProblem, padKept));
    }
    /// <summary>ProgramLoader が 1 行を聞く（試験では、初めの値を答えにする）。</summary>
    /// <param name="title">質問のタイトル。</param>
    /// <param name="question">質問の文。</param>
    /// <param name="value">初めの値。</param>
    /// <returns>入力した文字。やめたら null。</returns>
    async Task<string?> AnswerText(string title, string question, string value) =>
        driven ? value : await Ask.Name(this, title, value, question);
    /// <summary>コントローラーの設定を読めなかったことを、起動時に知らせる文。</summary>
    /// <param name="problem">理由。</param>
    /// <param name="kept">ファイルを残した名前（別名にできなければ null）。</param>
    /// <returns>知らせる文（表示中の言語）。</returns>
    static string PadNote(string problem, string? kept) => L.T(
        "コントローラーの設定（state/controller.json）を読めなかったため、既定のプリセットで起動します。\n",
        "The controller settings (state/controller.json) could not be read, so the emulator starts with the preset defaults.\n")
        + problem + "\n\n"
        + (kept is not null
            ? L.T("元のファイルは別名で残しました: ", "The file was kept under another name: ") + kept
            : L.T(
                "元のファイルを別名にできなかったため、上書きしないよう、コントローラーの設定は保存しません。",
                "The file could not be renamed, so the controller settings are not saved, not to write over it."));
    /// <summary>ProgramLoader の質問に答える（試験では TestAnswer が答え、ふだんはウィンドウで聞く）。</summary>
    /// <param name="title">質問のタイトル。</param>
    /// <param name="question">質問の文。</param>
    /// <param name="cancel">「キャンセル」も選べる質問か。</param>
    /// <returns>選んだ答え。</returns>
    async Task<ProgramLoader.Answer> AnswerLoader(string title, string question, bool cancel) {
        if (driven)
            return TestAnswer(title, question, cancel);
        if (cancel)
            return await Ask.YesNoCancel(this, question, title);
        return await Ask.YesNo(this, question, title) ? ProgramLoader.Answer.Yes : ProgramLoader.Answer.No;
    }
    /// <summary>開いたときの大きさを決める（画面に収まるように縮める）。</summary>
    void SetStartSize() {
        Width = 1180;
        Height = 725;
        MinWidth = 640;
        MinHeight = 420;
        // GNOME maximises a window that opens over most of the screen.
        // GNOME は、画面の大半を占めて開くウィンドウを最大化してしまう。
        if (Screens.Primary is { } screen) {
            Width = Math.Min(Width, Math.Floor(screen.WorkingArea.Width / screen.Scaling * 0.86));
            Height = Math.Min(Height, Math.Floor(screen.WorkingArea.Height / screen.Scaling * 0.86));
        }
    }
    /// <summary>ツールバー、ステータスバー、本体の絵を並べ、右クリックのメニューを付ける。</summary>
    /// <param name="commands">ツールバーとメニューに並べるコマンド（<see cref="Commands"/>）。</param>
    void BuildLayout(Command[] commands) {
        BuildToolbar(commands);
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        turner.Child = surface;
        frame.Children.AddRange([bar, status, turner]);
        Content = frame;
        // Built afresh each time, so its checks and its pause item say what is so now.
        // On the toolbar and the status bar too, as the Windows program had it.
        // 右クリックのメニューはツールバーとステータスバーでも開く（Windows 版と同じ）。
        foreach (var on in (Control[])[surface, bar, status]) {
            var menu = new ContextMenu();
            menu.Opening += (_, _) => FillMenu(menu, commands);
            on.ContextMenu = menu;
        }
    }
    /// <summary>画面の SHIFT・CTRL をこれより長く押したら、ボタンを離したときに離す（ミリ秒）。</summary>
    const long LongPressMs = 400;
    /// <summary>本体の絵のクリック、ダブルクリック、ドラッグを受ける。</summary>
    void HookSurface() {
        surface.KeyClicked += (name, modifiers) => {
            if (core is null || paused)
                return;
            if (name == "RESET") {
                Try(ResetPin);
                return;
            }
            input.Click(name, modifiers.HasFlag(KeyModifiers.Control));
        };
        surface.KeyReleased += (name, ms) => {
            if (name is "SHIFT" or "CTRL")
                input.ClickUp(name, ms >= LongPressMs);
        };
        surface.BackgroundDoubleClicked += CycleView;
        surface.BackgroundDragged += e => {
            if (view != WindowView.Normal)
                BeginMoveDrag(e);
        };
        surface.EdgeDragged += StartSizing;
    }
    // A .BAS or .BIN dropped on the window loads as "Load program" does.
    /// <summary>ウィンドウにファイルをドロップできるようにする。ドロップしたファイルは「プログラム読込」と同じく読み込む。</summary>
    /// <remarks>読み込んだあと実行するかは、設定の LoadRun に従う。複数をドロップしたときは最初の1つだけ読み込む。</remarks>
    void HookFileDrop() {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.DataTransfer.TryGetFiles() is not null ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) => {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is string path) {
                Activate();
                _ = Drop(path);
            }
        });
    }
    // Windows' messages the window has no event for: a device plugged in or out (a controller is looked
    // for again), and the session ending (log off, shut down), when the machine is saved as at closing.
    // Windows のメッセージ：機器の抜き差し（コントローラーを探し直す）と、ログオフ・シャットダウン（閉じるときと同じに保存する）。
    /// <summary>Windows のときだけ、ウィンドウのメッセージを受ける処理を付ける。</summary>
    /// <remarks>
    /// WM_DEVICECHANGE で 0.5 秒後にコントローラーを探し直す。WM_QUERYENDSESSION で保存し、WM_ENDSESSION
    /// （セッションが終わるとき）でも保存して閉じる。
    /// </remarks>
    void HookWindowsMessages() {
        if (!OperatingSystem.IsWindows())
            return;
        Win32Properties.AddWndProcHookCallback(this, (IntPtr _, uint message, IntPtr wParam, IntPtr _, ref bool _) => {
            const uint WM_DEVICECHANGE = 0x219, WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16;
            if (message == WM_DEVICECHANGE)
                padRescanAt = clock.Elapsed.TotalSeconds + 0.5;
            else if (message == WM_QUERYENDSESSION)
                SaveAtEnd();
            else if (message == WM_ENDSESSION && wParam != IntPtr.Zero) {
                SaveAtEnd();
                closing = true;
                Close();
            }
            return IntPtr.Zero;
        });
    }
    /// <summary>閉じたあとの片付け：ウィンドウ、COM ポート、音声、プリンター、本体を閉じ、startAfterClose があればそのプログラムを起動する。</summary>
    void CleanUpAfterClose() {
        // Each step on its own: one that fails does not skip the rest, nor the restart.
        // 1つずつ行う（どれかが失敗しても、残りと再起動は飛ばさない）。
        static void Quietly(Action step) {
            try {
                step();
            } catch (Exception ex) { Console.Error.WriteLine(ex); }
        }
        string? romInUse = core?.RomPath;
        timer.Stop();
        moved.Stop();
        foreach (var w in windows.Values.ToArray())
            Quietly(w.Close);
        Quietly(CloseCom);
        Quietly(audio.Dispose);
        Quietly(printOut.Dispose);
        Quietly(() => core?.Dispose());
        // The new one starts once this one has saved and let go of the machine's files, with the ROM in use:
        // not the one given at the start (it may have been changed since), nor only the one in the settings
        // (a ROM given at the start is not written there).
        // 新しいプログラムは、このプログラムが保存してファイルを手放してから、今使っている ROM で起動する（ROM は起動後に
        // 替えたかもしれず、起動時に渡した ROM は設定に書かれていないため）。
        if (startAfterClose is string program)
            try {
                var start = new ProcessStartInfo(program) { UseShellExecute = false };
                if (romInUse is not null)
                    start.ArgumentList.Add(romInUse);
                start.Environment[AppFolders.Restarted] = "1";
                Process.Start(start);
            } catch (Exception) { }
    }
    /// <summary>
    /// 開いたあとの起動：ROM を開き、動かし始め、保存してある表示に戻す。試験の起動なら試験を走らせる。
    /// </summary>
    /// <remarks>
    /// ROM は、引数のうちオプションでない最初のもの、なければ <see cref="StartRom()"/>。どれもなければ、ROM の置き場所を
    /// ステータスバーで知らせる。1日に1回まで、裏で新しいバージョンを確かめる（設定でオフにできる）。
    /// </remarks>
    /// <param name="args">起動の引数。</param>
    /// <param name="shot"><c>--shot</c> のファイル（なければ null）。</param>
    /// <param name="script"><c>--script</c> のファイル（なければ null）。</param>
    /// <param name="job">"--smoke-test" か "--manual-shots"（ほかは null）。</param>
    /// <param name="notes">先に知らせる文（設定ファイルを読めなかったことなど。null は飛ばす）。</param>
    /// <returns>起動の処理が終わると完了するタスク（試験はその後も裏で走る）。</returns>
    async Task StartUp(string[] args, string? shot, string? script, string? job, params string?[] notes) {
        surface.Focus();
        string? rom = args.FirstOrDefault(a => !a.StartsWith('-') && a != shot && a != script) ?? StartRom();
        foreach (string? note in notes)
            if (note is not null)
                await Ask.Message(this, note);
        if (rom is not null)
            Try(() => SwitchRom(rom, !testing));
        else {
            string romFolder = Path.Combine(root, "rom");
            Notify(L.T(
                $"ROM を {romFolder} に置くか、「ROMを開く」で選んでください。",
                $"Put a ROM in {romFolder}, or choose one with Open ROM."));
        }
        Topmost = settings.TopMost && !testing;
        timer.Start();
        NextFrame();
        if (!testing)
            await RestoreView();
        // Once a day at most, in the background; nothing is said if it fails.
        if (!testing && settings.CheckUpdates && DateTime.UtcNow - settings.UpdateCheckedAt >= TimeSpan.FromDays(1))
            _ = CheckForUpdate(false);
        if (job is not null) {
            _ = RunJob(() => job == "--smoke-test"
                ? SmokeTest.Run(this, args[2])
                : ManualShots.Run(this, args[2], args.Length > 3 ? args[3] : "ja"));
            return;
        }
        if (testing)
            _ = RunScript(shot, script);
    }
    /// <summary>ウィンドウのタイトルを作る。</summary>
    /// <param name="model">外観の型番。</param>
    /// <returns>「型番 Emulator vバージョン | PokeComE500」。</returns>
    internal static string TitleOf(string model) => $"{model} Emulator v{UpdateCheck.Current} | PokeComE500";

    // --- Commands ----------------------------------------------------------------
    /// <summary>ツールバーと右クリックのメニューに並べるコマンド1つ。</summary>
    /// <param name="Text">ボタンと項目の文字。</param>
    /// <param name="Icon">アイコンの名前（<see cref="Icons"/>）。</param>
    /// <param name="Action">押したときの処理。</param>
    /// <param name="Pause">一時停止のコマンドか（文字とアイコンを「再開」と切り替える）。</param>
    /// <param name="Record">録画のコマンドか（録画中は文字とアイコンを「停止」と時間にする）。</param>
    sealed record Command(string Text, string Icon, Action Action, bool Pause = false, bool Record = false);
    /// <summary>ツールバーと右クリックのメニューに並べるコマンド（並べる順）。</summary>
    /// <returns>今の言語で作ったコマンド。</returns>
    Command[] Commands() => [
        new(L.T("ROMを開く", "Open ROM"), Icons.OpenFolder, () => _ = OpenRom()),
        new(L.T("プログラム読込", "Load program"), Icons.Import, () => _ = LoadFile()),
        new(L.T("BASIC保存", "Save BASIC"), Icons.Export, () => _ = SaveProgram()),
        new(L.T("一時停止", "Pause"), Icons.Pause, TogglePause, true),
        new(L.T("録画", "Record"), Icons.Record, () => _ = ToggleRecord(), Record: true),
        new(L.T("ステータス保存", "Save state"), Icons.Save, () => _ = SaveState()),
        new(L.T("ステータス読込", "Load state"), Icons.Load, () => _ = LoadState()),
        new(L.T("設定", "Settings"), Icons.Settings, ShowSettings),
        new(L.T("画面", "Display"), Icons.Display, ShowDisplay),
        new(L.T("文字入出力", "Text I/O"), Icons.Text, ShowText),
        new(L.T("オールリセット", "All Reset"), Icons.Reset, () => Try(AllReset)),
        new(L.T("デバッグ", "Debug"), Icons.Bug, ShowDebugger),
        new(L.T("使い方", "Help"), Icons.Help, () => Try(Help))];
    /// <summary>ツールバーのボタンを1つ作る（アイコンと文字。フォーカスは取らない）。</summary>
    /// <param name="text">ボタンの文字。</param>
    /// <param name="icon">アイコンの名前。</param>
    /// <param name="action">押したときの処理。</param>
    /// <param name="label">作った文字（あとで書き換えるため）。</param>
    /// <param name="picture">作ったアイコン（あとで差し替えるため）。</param>
    /// <returns>作ったボタン。</returns>
    Button Tool(string text, string icon, Action action, out TextBlock label, out Viewbox picture) {
        label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        picture = (Viewbox)Ui.Icon(icon, 16, Ui.Accent);
        var button = new Button {
            Content = Ui.Row(picture, label),
            Focusable = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 6),
            Margin = new Thickness(0, 0, 2, 0)
        };
        button.Click += (_, _) => action();
        return button;
    }
    /// <summary>コマンドをツールバーに並べ、最後に新しいバージョンのお知らせのボタン（初めは隠す）を置く。</summary>
    /// <param name="commands">並べるコマンド。</param>
    void BuildToolbar(Command[] commands) {
        foreach (var c in commands) {
            bar.Children.Add(Tool(c.Text, c.Icon, c.Action, out var label, out var picture));
            if (c.Pause) {
                pauseText = label;
                pauseIcon = picture;
            }
            if (c.Record) {
                recordText = label;
                recordIcon = picture;
            }
        }
        updateNotice = Tool("", Icons.Download, () => _ = OpenUpdate(), out _, out _);
        updateNotice.IsVisible = false;
        bar.Children.Add(updateNotice);
    }
    /// <summary>ツールバーの一時停止のボタンを、今押すと何をするか（一時停止か再開か）に合わせる。</summary>
    void ShowPause() {
        if (pauseText is null || pauseIcon is null)
            return;
        pauseText.Text = paused ? L.T("再開", "Resume") : L.T("一時停止", "Pause");
        SetIcon(pauseIcon, paused ? Icons.Play : Icons.Pause);
    }
    /// <summary>ツールバーのボタンのアイコンを差し替える。</summary>
    /// <param name="picture">ボタンのアイコン。</param>
    /// <param name="icon">新しいアイコンの名前。</param>
    static void SetIcon(Viewbox picture, string icon) {
        var now = (Viewbox)Ui.Icon(icon, 16, Ui.Accent);
        var child = now.Child;
        now.Child = null;
        picture.Child = child;
    }
    /// <summary>
    /// 右クリックのメニューの項目を、今の状態で作り直す（新しいバージョン、コマンド、機械語エリア、15ピン通信、速度、
    /// ウィンドウの表示、常に手前に表示、最小化、終了）。
    /// </summary>
    /// <remarks>メニューを開くたびに呼ぶ（Opening）。</remarks>
    /// <param name="menu">項目を入れるメニュー（前の項目は消す）。</param>
    /// <param name="commands">並べるコマンド。</param>
    void FillMenu(ContextMenu menu, Command[] commands) {
        // メニューの項目を1つ作る（isChecked を渡せばチェックの付く項目）。
        MenuItem Item(string text, string? icon, Action action, bool? isChecked = null) {
            var item = new MenuItem { Header = text };
            if (icon is not null)
                item.Icon = Ui.Icon(icon, 15);
            if (isChecked is bool on) {
                item.ToggleType = MenuItemToggleType.CheckBox;
                item.IsChecked = on;
            }
            item.Click += (_, _) => action();
            return item;
        }
        // items を子に持つメニューの項目を作る。
        MenuItem Sub(string text, string icon, IEnumerable<MenuItem> items) {
            var m = new MenuItem { Header = text, Icon = Ui.Icon(icon, 15) };
            foreach (var i in items)
                m.Items.Add(i);
            return m;
        }
        menu.Items.Clear();
        if (available is not null) {
            string newVersion = L.T($"新しいバージョン {available.Tag}", $"New version {available.Tag}");
            menu.Items.Add(Item(newVersion, Icons.Download, () => _ = OpenUpdate()));
        }
        foreach (var c in commands) {
            // The pause item says what it does now.
            // 一時停止の項目は、今押すと何をするかを示す。
            if (c.Pause && paused)
                menu.Items.Add(Item(L.T("再開", "Resume"), Icons.Play, c.Action));
            else
                menu.Items.Add(Item(c.Text, c.Icon, c.Action));
        }
        if (core is not null && cassette.TapeName is { } tape)
            menu.Items.Add(Item(L.T($"テープを取り出す（{tape}）", $"Take out the tape ({tape})"), Icons.Close,
                () => EjectTape()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("新しいバージョンを確認...", "Check for a new version..."), Icons.Download,
            () => _ = CheckForUpdate(true)));
        menu.Items.Add(Item(L.T("機械語エリア...", "Machine-code area..."), Icons.Code, () => Try(ShowMachineCode)));
        menu.Items.Add(Item(L.T("15ピン通信（シリアル）...", "15-pin serial..."), Icons.Serial, () => Try(ShowSio)));
        // Off the toolbar, as the status bar opens them; the controller's field goes when it is turned off.
        // ツールバーにはない（ステータスバーから開ける）。コントローラーの欄は使わない設定で消えるので、ここにも置く。
        menu.Items.Add(Item("CE-140F...", Icons.Drive, ShowDisk));
        menu.Items.Add(Item("CE-126P...", Icons.Print, ShowPrinter));
        menu.Items.Add(Item(L.T("コントローラー...", "Controller..."), Icons.Game, ShowPad));
        menu.Items.Add(Item(L.T("データフォルダを開く", "Open the data folder"), Icons.Folder,
            () => Try(() => Ui.Launch(root))));
        var speeds = Speeds.Select((s, i) => Item(s, null, () => SetSpeed(i), speedIndex == i));
        menu.Items.Add(Sub(L.T("速度", "Speed"), Icons.Speed, speeds));
        WindowView[] views = [WindowView.Normal, WindowView.Body, WindowView.Screen];
        var viewItems = views.Select(v => Item(ViewName(v), null, () => SetView(v), view == v));
        menu.Items.Add(Sub(L.T("ウィンドウの表示", "Window"), Icons.View, viewItems));
        menu.Items.Add(Item(L.T("常に手前に表示", "Always on top"), null, ToggleTopmost, Topmost));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("最小化", "Minimize"), Icons.Minimize, () => WindowState = WindowState.Minimized));
        menu.Items.Add(Item(L.T("終了", "Exit"), Icons.Close, Close));
    }
    /// <summary>メニューの「ウィンドウの表示」の項目の名前。</summary>
    /// <param name="v">ウィンドウの表示。</param>
    /// <returns>今の言語の名前。</returns>
    static string ViewName(WindowView v) => v switch {
        WindowView.Normal => L.T("通常", "Normal"),
        WindowView.Body => L.T("本体だけ", "Case only"),
        _ => L.T("画面だけ", "Screen only")
    };
    /// <summary>「常に手前に表示」を切り替えて、設定に残す。</summary>
    void ToggleTopmost() {
        CloseSettings();
        Topmost = !Topmost;
        settings = settings with {
            TopMost = Topmost
        };
        SaveSettings();
    }
    /// <summary>コマンドを実行し、例外はメッセージで見せる（取り消しはステータスバーで知らせる）。</summary>
    /// <remarks>
    /// <see cref="OperationCanceledException"/> はステータスバーのお知らせで、ほかの例外はウィンドウで見せる。
    /// 試験が本体を動かしているときは、見せた例外を <see cref="TestFailure"/> にも残す。例外は外へ出さない。
    /// </remarks>
    /// <param name="action">実行する処理。</param>
    async void Try(Action action) {
        try {
            action();
        } catch (OperationCanceledException ex) {
            Notify(ex.Message);
        } catch (Exception ex) {
            TestNote(ex);
            await Ask.Message(this, ex.Message);
        }
    }
    /// <summary>非同期のコマンドを実行し、例外はメッセージで見せる（<see cref="Try(Action)"/> と同じ扱い）。</summary>
    /// <param name="action">実行する処理。</param>
    /// <returns>処理が終わり、例外を見せ終えると完了するタスク（例外があっても失敗にはならない）。</returns>
    async Task Try(Func<Task> action) {
        try {
            await action();
        } catch (OperationCanceledException ex) {
            Notify(ex.Message);
        } catch (Exception ex) {
            TestNote(ex);
            await Ask.Message(this, ex.Message);
        }
    }
    /// <summary>設定を settings.json に書く（試験の起動では書かない）。書けなければステータスバーで知らせる。</summary>
    void SaveSettings() {
        if (testing)
            return;
        try {
            settings.Save(Path.Combine(root, "state", "settings.json"));
        } catch (Exception ex) { Notify(ex.Message); }
    }
    /// <summary>ステータスバーにお知らせを 5 秒出す。</summary>
    /// <param name="text">お知らせの文。</param>
    void Notify(string text) {
        notice = text;
        noticeUntil = clock.Elapsed.TotalSeconds + 5;
        statusKey = default;
        ShowStatus();
    }
    /// <summary>速さを変える（たまった音は捨てる）。設定には残さない。</summary>
    /// <param name="index"><see cref="Speeds"/> の番号（0〜3）。</param>
    void SetSpeed(int index) {
        speedIndex = index;
        audio.Flush();
        statusKey = default;
    }
    // Going on again may meet the fault again: that one is told too.
    // 再開すると、同じ実行停止がまた起きることがある。そのときも知らせる。
    /// <summary>一時停止と再開を切り替える。キーを離し、たまった音を捨てて描き直す。</summary>
    /// <remarks>再開したときは、実行停止を知らせたことを示すフラグも戻す（また止まれば、また知らせる）。</remarks>
    void TogglePause() {
        paused = !paused;
        if (!paused)
            fault = false;
        ShowPause();
        ReleaseKeys();
        audio.Flush();
        Draw();
    }
    /// <summary>
    /// 押しているキーを全部離し、入力の待ち行列を空にする。機械語エリアの確保を待っている BIN の読み込みもやめる。
    /// </summary>
    /// <remarks>貼り付けの残りや BIN の読み込みを取り消したときは、ステータスバーで知らせる。</remarks>
    void ReleaseKeys() {
        downKeys.Clear();
        charRepeats = false;
        if (input.Queue.Count > 0)
            Notify(L.T(
                "入力の残り（貼り付けの途中など）を取り消しました。",
                "The keys still to be typed (a paste) were dropped."));
        input.Clear();
        surface.ReleaseKeys();
        if (loader.Drop() is { } name)
            Notify(L.T(
                $"{name} の読み込みをやめました（機械語エリアの確保が終わる前に中断しました）。",
                $"{name} was not loaded (stopped before the machine-code area was reserved)."));
    }
    /// <summary>RESET 穴：RAM を保存してから CPU を再起動する（RAM は消さない）。</summary>
    void ResetPin() {
        if (core is null)
            return;
        ReleaseKeys();
        SavePersistent();
        core.Reset();
        audio.Flush();
        core.Run(1024000);
        fault = false;
        Draw();
    }
    /// <summary>オールリセット（実機の ON＋RESET）：状態を残してからリセットし、ROM の確認画面を出す。</summary>
    /// <remarks>
    /// RAM を保存し、試験でなければ state フォルダに before-reset-日時.e500state を残す。ON/BRK を押したまま
    /// リセットして 2,048,000 サイクル動かし、離してさらに 1,024,000 サイクル動かす。一時停止も解く。
    /// ROM を開いていなければ何もしない。
    /// </remarks>
    /// <exception cref="InvalidOperationException">今は状態を保存できない（<see cref="Core.CanSnapshot"/> が false。実行停止中は除く）。</exception>
    void AllReset() {
        if (core is null)
            return;
        if (!core.CanSnapshot && !core.Faulted)
            throw new InvalidOperationException(
                L.T("リセットの前に状態を保存します。", "All Reset saves the state first. ") + Core.DiskBusy);
        ReleaseKeys();
        SavePersistent();
        if (!testing && core.CanSnapshot) {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            core.Save(Path.Combine(root, "state", "before-reset-" + stamp + ".e500state"));
        }
        int on = Keyboard.Codes["ON/BRK"];
        core.Reset();
        core.Key(on, true);
        core.Run(2048000);
        core.Key(on, false);
        audio.Flush();
        core.Run(1024000);
        paused = fault = false;
        ShowPause();
        Draw();
        Notify(L.T(
            "オールリセット: 画面のY／Nで、全データを消去するか選んでください。",
            "All reset: answer Y/N on the screen to choose whether to erase all data."));
    }
    /// <summary>使い方（マニュアル）を開く。プログラムのフォルダにマニュアルがなければ、GitHub のページを開く。</summary>
    void Help() {
        string manual = Path.Combine(programRoot, "manual", L.En ? "index_en.html" : "index.html");
        if (File.Exists(manual))
            Ui.Launch(manual);
        else
            Ui.Launch("https://github.com/litchi-gh/pc-e500_emulator_pockecom");
    }
    /// <summary>ROM を選んで開き、設定に残す（「ROMを開く」）。</summary>
    /// <remarks>今の本体の RAM を保存してから替える。試験でなければ、新しい ROM 用に保存してある RAM と状態を戻す。</remarks>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task OpenRom() => Try(async () => {
        if (await Ui.OpenFile(this, Path.Combine(root, "rom"), Ui.Type("ROM", "*.rom", "*.bin")) is not string path)
            return;
        OpenRomFile(path);
    });
    /// <summary>ROM を開き、次に起動したときの ROM として覚える。</summary>
    /// <param name="path">ROM のファイル。</param>
    void OpenRomFile(string path) {
        SwitchRom(path, !testing);
        settings = settings with {
            RomFile = core!.RomPath
        };
        SaveSettings();
    }
    /// <summary>ウィンドウに落としたファイルを開く：状態（.e500state）は読み込み、ROM（.rom）は開き、ほかは「プログラム読込」へ。</summary>
    /// <param name="path">落としたファイル。</param>
    /// <returns>終わったら完了する。</returns>
    internal Task Drop(string path) {
        string name = Path.GetFileName(path);
        return Path.GetExtension(path).ToLowerInvariant() switch {
            ".e500state" => Try(() => {
                LoadStateFile(path);
                Notify(L.T("状態を読み込みました: ", "Loaded the state ") + name);
                return Task.CompletedTask;
            }),
            ".rom" => Try(() => {
                OpenRomFile(path);
                Notify(L.T("ROM を開きました: ", "Opened the ROM ") + name);
                return Task.CompletedTask;
            }),
            _ => Load(path, settings.LoadRun)
        };
    }
    /// <summary>「プログラム読込」で初めに見せるフォルダ：最後に開いたフォルダ（なければ CE-140F のフォルダ）。</summary>
    string LoadFolder => Directory.Exists(settings.LoadFolder) ? settings.LoadFolder : settings.DiskFolder;
    /// <summary>BASIC か機械語のファイルを選んで読み込む（「プログラム読込」）。</summary>
    /// <remarks>
    /// Windows ではファイルを選ぶウィンドウに「読み込んだら実行する」のチェックボックスを置き、ほかのシステムではファイルを選んだ
    /// あとに聞く。答えは設定に残す。ROM を開いていなければ、メッセージで知らせる。
    /// </remarks>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task LoadFile() => Try(async () => {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        // Windows' own file window takes the check box, below the list (FileDialogs).
        // Windows のファイルを選ぶウィンドウには、チェックボックスを置ける（FileDialogs）。
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } handle) {
            bool check = settings.LoadRun;
            (string Name, string Pattern)[] filters = [
                (L.T("BASIC・機械語・テープ (*.bas;*.bin;*.txt;*.hex;*.ihx;*.e500;*.wav)", "BASIC, machine code and tapes (*.bas;*.bin;*.txt;*.hex;*.ihx;*.e500;*.wav)"),
                    "*.bas;*.bin;*.txt;*.hex;*.ihx;*.e500;*.wav"),
                (L.T("すべてのファイル", "All files"), "*.*")];
            string checkText = L.T(
                "読み込んだら実行する（BASIC は RUN、機械語は CALL。「設定」で選べます）",
                "Run after loading (RUN for BASIC, CALL for machine code; see Settings)");
            string? picked = FileDialogs.OpenWithCheck(handle.Handle, filters, LoadFolder, checkText, ref check);
            RememberLoad(check, picked);
            if (picked is not null)
                await Load(picked, check);
            return;
        }
        var programs = Ui.Type(L.T("BASIC・機械語・テープ", "BASIC, machine code and tapes"), "*.bas", "*.bin", "*.txt", "*.hex", "*.ihx", "*.e500", "*.wav");
        if (await Ui.OpenFile(this, LoadFolder, programs) is not string path)
            return;
        // Elsewhere the system's own file window has no room for the check box, so it is asked about after
        // (a BAS is RUN, a BIN is CALLed where ProgramLoader finds it, as in the Windows program).
        string name = Path.GetFileName(path);
        string question = L.T($"{name} を読み込んだあと、実行しますか？", $"Run {name} after loading it?");
        bool run = await Ask.YesNo(this, question, L.T("プログラム読込", "Load program"));
        RememberLoad(run, path);
        await Load(path, run);
    });
    /// <summary>RAM にある BASIC のプログラムを、テキストのファイルに保存する（「BASIC保存」）。</summary>
    /// <remarks>
    /// LIST で見えるプログラムを、本体の文字コードのまま SAVE ...,A と同じ形で書く（「プログラム読込」で読み戻せる）。
    /// プログラムがないとき、パスワードが付いているときは、メッセージで知らせる。
    /// </remarks>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task SaveProgram() => Try(async () => {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        if (BasicImage.Saved(core) is not { } saved) {
            string why = BasicImage.Unreadable(core);
            throw new InvalidOperationException(why.Length > 0
                ? L.T($"プログラムを保存できません（{why}）。", $"The program cannot be saved ({why}).")
                : L.T("保存する BASIC のプログラムがありません。", "There is no BASIC program to save."));
        }
        var (text, lost) = BasicText.Text(saved);
        var type = Ui.Type(L.T("BASIC のテキスト", "BASIC text"), "*.bas", "*.txt");
        if (await Ui.SaveFile(this, settings.DiskFolder, "PROGRAM.BAS", "bas", type) is not string path)
            return;
        File.WriteAllBytes(path, text);
        Notify(lost == 0
            ? L.T($"プログラムを保存しました（{text.Length}バイト）: {path}", $"Saved the program ({text.Length} bytes): {path}")
            : L.T(
                $"プログラムを保存しました: {path}。知らないキーワード {lost} 個を「?」にしました。",
                $"Saved the program: {path}. {lost} unknown keywords became \"?\"."));
    });
    /// <summary>「読み込んだら実行する」の選択と、開いたフォルダが変わっていれば、設定に残す。</summary>
    /// <param name="run">読み込んだあと実行するか。</param>
    /// <param name="path">選んだファイル（選ばなかったら null）。</param>
    void RememberLoad(bool run, string? path) {
        string folder = path is null ? settings.LoadFolder : Path.GetDirectoryName(path) ?? "";
        if (run == settings.LoadRun && folder == settings.LoadFolder)
            return;
        CloseSettings();
        settings = settings with {
            LoadRun = run,
            LoadFolder = folder
        };
        SaveSettings();
    }
    /// <summary>ファイルを <see cref="ProgramLoader"/> で読み込み、結果をステータスバーで知らせる。</summary>
    /// <param name="path">読み込むファイル。</param>
    /// <param name="run">読み込んだあと実行するか（BAS は RUN、BIN は CALL）。</param>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task Load(string path, bool run) => Try(async () => {
        loader.Kinds = settings.LoadKinds;
        Notify(await loader.Load(path, run));
    });
    /// <summary>ファイルを選ぶウィンドウに出す状態ファイルの種類（*.e500state）。</summary>
    static FilePickerFileType StateType => Ui.Type(L.T("PC-E500シリーズ state", "PC-E500 series state"), "*.e500state");
    /// <summary>ファイルを選ぶウィンドウに出す、機械語と BASIC のファイルの種類（*.e500。<see cref="ProgramPackage"/>）。</summary>
    static FilePickerFileType PackageType => Ui.Type(L.T("機械語と BASIC (.e500)", "Machine code and BASIC (.e500)"), "*.e500");
    /// <summary>名前が .e500（機械語と BASIC）か。</summary>
    /// <param name="path">ファイルのパス。</param>
    /// <returns>.e500 なら <c>true</c>（ほかは本体の状態）。</returns>
    static bool IsPackage(string path) => Path.GetExtension(path).Equals(".e500", StringComparison.OrdinalIgnoreCase);
    // .e500 first, as the PC-G850 emulator's .g850: the machine-code area and the BASIC program alone
    // (ProgramPackage), to hand to another emulator such as the browser version; a name ending in
    // .e500state saves the whole state. "Load state" reads a .e500 back as "Load program" does.
    // 初めは .e500（PC-G850 のエミュレータの .g850 と同じ）：機械語エリアと BASIC のプログラムだけを保存する（ProgramPackage。
    // ブラウザ版などほかのエミュレータに渡すもの）。名前が .e500state なら、本体の状態を全部保存する。
    // 「ステータス読込」は .e500 を「プログラム読込」と同じく読み込む（本体の状態はそのまま）。
    /// <summary>本体の状態（.e500state）か、機械語エリアと BASIC（.e500）をファイルに保存する（「ステータス保存」）。ROM を開いていなければ何もしない。</summary>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task SaveState() => Try(async () => {
        if (core is null)
            return;
        ReleaseKeys();
        if (await Ui.SaveFile(this, null, Shown + ".e500", "e500", PackageType, StateType) is not string path)
            return;
        if (!IsPackage(path)) {
            core.Save(path);
            Notify(L.T("保存しました: ", "Saved: ") + path);
            return;
        }
        var package = ProgramPackage.Take(core);
        AtomicFile.Write(path, package.ToBytes());
        Notify(L.T(
            $"{Path.GetFileName(path)} に保存しました（BASIC {package.Basic.Length} バイト、機械語エリア {package.AreaSize} バイト）。",
            $"Saved {Path.GetFileName(path)} (BASIC {package.Basic.Length} bytes, machine-code area {package.AreaSize} bytes)."));
    });
    /// <summary>本体の状態をファイルから読み込む（「ステータス読込」）。ROM を開いていなければ何もしない。</summary>
    /// <remarks>
    /// 読み込む前に今の RAM を保存する。内蔵 RAM の大きさが設定と違えば、状態に合わせて設定を書き換える。
    /// 今は読み込めないとき（<see cref="Core.CanLoad"/> が false）は、メッセージで知らせる。
    /// </remarks>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task LoadState() => Try(async () => {
        if (core is null)
            return;
        ReleaseKeys();
        CheckCanLoad(core);
        if (await Ui.OpenFile(this, null, Ui.Type(L.T("状態・.e500", "States and .e500"), "*.e500state", "*.e500"),
                StateType, PackageType) is not string path)
            return;
        if (IsPackage(path)) {
            await Load(path, settings.LoadRun);
            return;
        }
        LoadStateFile(path);
    });
    // A tape being played holds a load off; it is taken out once a file is chosen.
    // 流しているテープは読み込みを止めるので、ファイルを選んだあとで取り出す。
    /// <summary>今、状態を読み込めるか確かめる（流しているテープは、読み込むときに取り出すので数えない）。</summary>
    /// <param name="core">本体。</param>
    /// <exception cref="InvalidOperationException">読み込めないとき。</exception>
    void CheckCanLoad(Core core) {
        if (!core.CanLoad && !cassette.TapePlaying)
            throw new InvalidOperationException(Core.CannotLoad);
    }
    /// <summary>状態のファイル（.e500state）を読み込む。</summary>
    /// <param name="path">状態のファイル。</param>
    /// <exception cref="InvalidOperationException">ROM がないか、今は読み込めないとき。</exception>
    void LoadStateFile(string path) {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        ReleaseKeys();
        CheckCanLoad(core);
        cassette.Eject(core);
        SavePersistent();
        core.Load(path);
        fault = false;
        if (settings.InternalKB != core.InternalKB) {
            CloseSettings();
            settings = settings with {
                InternalKB = core.InternalKB
            };
            SaveSettings();
        }
        audio.Flush();
        drawnCore = null;
        surface.Redraw();
        Draw();
    }

    // --- Windows -------------------------------------------------------------------
    // Modeless, one of each: opened again, it comes to the front.
    /// <summary>名前 key のウィンドウを開く。もう開いていれば、最小化を戻して前に出す。</summary>
    /// <remarks>ウィンドウはモードレスで、名前ごとに1つ。閉じたら <see cref="windows"/> から外す。</remarks>
    /// <typeparam name="T">ウィンドウの型。</typeparam>
    /// <param name="key">ウィンドウの名前（"settings" など）。</param>
    /// <param name="create">開いていないときにウィンドウを作る処理。</param>
    /// <returns>開いたウィンドウ、または開いていたウィンドウ。</returns>
    T ShowWindow<T>(string key, Func<T> create) where T : Window {
        if (windows.TryGetValue(key, out var open)) {
            if (open.WindowState == WindowState.Minimized)
                open.WindowState = WindowState.Normal;
            open.Activate();
            return (T)open;
        }
        var window = create();
        windows[key] = window;
        window.Closed += (_, _) => windows.Remove(key);
        // Not owned by the case-only and screen-only windows, or they would hide with it.
        window.Show(this);
        return window;
    }
    /// <summary>「設定」のウィンドウを開き、適用したら <see cref="ApplySettings"/> で設定を変える。</summary>
    /// <remarks>適用に失敗したときは、そのウィンドウの上でメッセージを見せ、Apply が false を返す（ウィンドウは閉じない）。</remarks>
    // The settings window holds a copy of the settings, and "Apply" writes the whole of it back: one changed
    // elsewhere (mute, always on top, "Run after loading", the RAM of a loaded state) closes it, so that a
    // stale copy is never applied.
    // 設定のウィンドウは開いたときの写しを持ち、「適用」で全部を書き戻す。ほかの所で設定を変えたとき（消音、手前に表示、
    // 「読み込んだら実行する」、読み込んだ状態の RAM の容量）は閉じる（古い写しを適用しない）。
    /// <summary>設定のウィンドウが開いていれば閉じる。</summary>
    void CloseSettings() {
        if (windows.TryGetValue("settings", out var open))
            open.Close();
    }
    void ShowSettings() {
        string ramFolder = Path.Combine(root, "ram");
        Directory.CreateDirectory(ramFolder);
        var w = ShowWindow("settings", () =>
            new SettingsWindow(settings, core?.StandardRamKB ?? 32, ramFolder) { InUse = () => core?.CardPath });
        w.Apply = async edit => {
            try {
                ReleaseKeys();
                ApplySettings(edit(settings));
                return true;
            } catch (Exception ex) {
                await Ask.Message(w, ex.Message);
                return false;
            }
        };
    }
    /// <summary>「画面」のウィンドウを開き、リアル表示・コントラスト・ウィンドウの表示・残像を今の値に合わせる。</summary>
    /// <remarks>リアル表示とコントラストは、「画面」のウィンドウを閉じたときに設定ファイルへ書く。</remarks>
    void ShowDisplay() {
        // The real LCD and the contrast go to the file when the window closes, as the WinForms program did;
        // a slider's every step is not written.
        // リアル表示とコントラストは、WinForms 版と同じくウィンドウを閉じたときにファイルへ書く（つまみを動かすたびには書かない）。
        var w = ShowWindow("display", () => {
            var d = new DisplayWindow();
            d.Closed += (_, _) => SaveSettings();
            return d;
        });
        w.LcdChanged = SetLcd;
        w.ViewChanged = SetView;
        w.AfterimageChanged = SetAfterimage;
        w.RotationChanged = SetRotation;
        w.Sync(surface.RealLcd, surface.Contrast, view, settings.LcdAfterimage, settings.LcdAfterimageReal, settings.Rotation);
    }
    /// <summary>本体の絵を degrees 度、右へ回す（設定には残さない）。</summary>
    /// <param name="degrees">0・90・180・270。</param>
    void Turn(int degrees) {
        surface.Quarter = degrees / 90 % 4;
        turner.LayoutTransform = degrees == 0 ? null : new RotateTransform(degrees);
    }
    /// <summary>画面の向きを変えて、設定に残す。枠のない表示なら、ウィンドウを回した絵に合わせる。</summary>
    /// <remarks>枠のない表示では拡大率を保つが、回した絵が画面に入らなければ入るまで小さくし、ウィンドウを画面の中に置く。</remarks>
    /// <param name="degrees">右へ回す角度（0・90・180・270）。</param>
    void SetRotation(int degrees) {
        if (degrees == settings.Rotation)
            return;
        double zoom = surface.Zoom;
        Turn(degrees);
        settings = settings with {
            Rotation = degrees
        };
        if (view == WindowView.Normal) {
            SaveSettings();
            return;
        }
        // An upright screen at the old zoom can be taller than the screen.
        if (Screens.ScreenFromWindow(this) is { } screen) {
            var area = screen.WorkingArea;
            var shown = surface.ShownSize;
            double room = Math.Min((area.Width / screen.Scaling - surface.Border) / shown.Width,
                (area.Height / screen.Scaling - surface.Border) / shown.Height);
            zoom = Math.Min(zoom, room * 0.95);
        }
        _ = TurnWindow(zoom);
    }
    /// <summary>ウィンドウを回した絵の大きさにし、はみ出していれば画面の中へ動かして、表示を設定に残す。</summary>
    /// <param name="zoom">倍率。</param>
    /// <returns>終わると完了するタスク。</returns>
    async Task TurnWindow(double zoom) {
        await Settle(zoom, null);
        if (view == WindowView.Normal || Screens.ScreenFromWindow(this) is not { } screen)
            return;
        var area = screen.WorkingArea;
        int w = (int)Math.Ceiling(ClientSize.Width * RenderScaling), h = (int)Math.Ceiling(ClientSize.Height * RenderScaling);
        var at = new PixelPoint(Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - w)),
            Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - h)));
        if (at == Position)
            return;
        Position = at;
        RememberView();
        SaveSettings();
    }
    /// <summary>LCD の残像を変えて、設定に残す（切ったときは、実機に近い残像かどうかの選択を残しておく）。</summary>
    /// <param name="on">残像を使うか。</param>
    /// <param name="real">実機に近い残像にするか。</param>
    void SetAfterimage(bool on, bool real) {
        surface.SetAfterimage(on, real);
        settings = settings with {
            LcdAfterimage = on,
            LcdAfterimageReal = on ? real : settings.LcdAfterimageReal
        };
        SaveSettings();
    }
    /// <summary>リアル表示とコントラストを変える。設定は書き換えるが、ファイルには書かない（「画面」のウィンドウを閉じたときに書く）。</summary>
    /// <param name="real">リアル表示にするか。</param>
    /// <param name="contrast">コントラスト（0〜100）。</param>
    void SetLcd(bool real, int contrast) {
        surface.SetLcd(real, contrast);
        settings = settings with {
            LcdDotLines = surface.RealLcd,
            LcdContrast = surface.Contrast
        };
    }
    /// <summary>「CE-140F」のウィンドウを開く。</summary>
    void ShowDisk() => ShowWindow("disk", () => new DiskWindow(() => core, () => settings.DiskFolder));
    /// <summary>「文字入出力」のウィンドウを開く（LCD の文字を読む、文字列を貼り付ける）。</summary>
    void ShowText() => ShowWindow("text", () => new TextWindow(() => core?.ScreenText() ?? "", input.Paste));
    /// <summary>「デバッグ」のウィンドウを開く。</summary>
    void ShowDebugger() => ShowWindow("debug", () => new DebugWindow(() => core));
    // The 15-pin serial port's PC end (SioWindow): plugged in by the user, not kept in the settings.
    // What the machine sends is kept here until cleared.
    // 15 ピンのシリアルの PC 側（SioWindow）。PC をつないだことは設定に残さない。本体が送ったものはここにためる。
    /// <summary>15 ピンに PC をつないでいるか（ROM を替えてもつないだまま）。</summary>
    bool sioWanted;
    /// <summary>15 ピンで本体が送ったバイト（「15ピン通信」のウィンドウで消すまでためる）。</summary>
    readonly List<byte> sioReceived = new();
    /// <summary>15 ピンに PC をつなぐか外す。外したときは COM ポートも閉じる。ROM を開いていなければ何もしない。</summary>
    /// <param name="on">つなぐなら <c>true</c>。</param>
    void SetSio(bool on) {
        if (core is null)
            return;
        core.SioConnected = on;
        sioWanted = on;
        if (!on)
            CloseCom();
        statusKey = default;
        ShowStatus();
    }
    /// <summary>「15ピン通信」のウィンドウを開く。</summary>
    void ShowSio() => ShowWindow("sio", () => new SioWindow(
        () => core, () => core?.SioConnected ?? false, SetSio, () => sioReceived, () => com, OpenCom, CloseCom));
    // A COM port can stand in for the PC (a real machine through a level converter): opening it plugs the PC in.
    // PC の代わりに COM ポートをつなげる（レベル変換器の先の実機など）。開くと PC をつないだことにする。
    /// <summary>PC の代わりにつないだ COM ポート（なければ null）。</summary>
    SioComBridge? com;
    /// <summary>COM ポートを開いて、PC の代わりに 15 ピンにつなぐ（開いていた COM ポートは閉じる）。</summary>
    /// <param name="name">COM ポートの名前（"COM3"、"/dev/ttyUSB0" など）。</param>
    /// <param name="speed">PC 側の速さ（bps。null なら本体の設定の速さ）。</param>
    /// <returns>開いた COM ポート。</returns>
    /// <exception cref="InvalidOperationException">ROM を開いていない。</exception>
    SioComBridge OpenCom(string name, int? speed) {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        CloseCom();
        if (!sioWanted)
            SetSio(true);
        com = new SioComBridge(name, core, speed);
        statusKey = default;
        ShowStatus();
        return com;
    }
    /// <summary>COM ポートを閉じる（15 ピンの PC はつないだまま）。</summary>
    void CloseCom() {
        var c = com;
        com = null;
        c?.Dispose();
        statusKey = default;
    }
    /// <summary>「CE-126P」のウィンドウを開く。</summary>
    void ShowPrinter() => ShowWindow("printer", () => new PrinterWindow(
        paper, () => core?.Font ?? [], settings.PrinterConnected, printOut, ChoosePrinter, ConnectPrinter));
    /// <summary>印刷先を変えて、設定に残す。</summary>
    /// <param name="to">印刷先（null なら PC のプリンターへは送らない）。</param>
    void ChoosePrinter(PrintTarget? to) {
        printOut.Select(to);
        settings = settings with {
            PrintTo = to
        };
        SaveSettings();
    }
    /// <summary>CE-126P をつなぐか外して、設定に残す。</summary>
    /// <param name="on">つなぐなら <c>true</c>。</param>
    void ConnectPrinter(bool on) {
        settings = settings with {
            PrinterConnected = on
        };
        if (core is not null)
            core.PrinterConnected = on;
        Draw();
        SaveSettings();
    }
    /// <summary>「機械語エリア」のウィンドウを開き、適用したら機械語エリアの大きさを変える。</summary>
    /// <exception cref="InvalidOperationException">ROM を開いていない。または今の RAM から機械語エリアを読めない（初期化の前など）。</exception>
    void ShowMachineCode() {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        var area = MachineCodeArea.Read(core);
        int free = BasicImage.FreeBytes(core);
        if (area is not { } a || free < 0)
            throw new InvalidOperationException(L.T(
                "今の RAM からは機械語エリアを読めません（初期化の前など）。",
                "The machine-code area cannot be read from the RAM now (before it is set up, say)."));
        var w = ShowWindow("machine-code", () =>
            new MachineCodeWindow(RamLayout.Internal(core), a.Size, MachineCodeArea.Largest(a.Size, free)));
        w.Apply = async size => {
            try {
                Notify(loader.Reserve(size));
                return true;
            } catch (Exception ex) {
                await Ask.Message(w, ex.Message, ProgramLoader.MachineCodeTitle);
                return false;
            }
        };
    }
    /// <summary>設定を適用する。RAM の構成が変われば ROM を開き直し、言語・テーマが変われば再起動する。</summary>
    /// <remarks>
    /// 内蔵 RAM の大きさか RAM カードが変わるときは、先に試し用の本体を作って CE-140F のフォルダとカードを開き、
    /// 開けなければ何も変えずに例外を出す。言語かテーマが変わるときは、設定を書いてからウィンドウを閉じ、
    /// 閉じ終わったらプログラムを起動し直す（試験の起動では起動し直さない）。
    /// </remarks>
    /// <param name="next">新しい設定。</param>
    /// <exception cref="InvalidDataException">CE-140F をつなぐのに、保存先のフォルダがない。</exception>
    /// <exception cref="InvalidOperationException">今は状態を保存できない（<see cref="Core.CanSnapshot"/> が false。実行停止中は除く）。</exception>
    void ApplySettings(HardwareSettings next) {
        if (next.DiskEnabled && string.IsNullOrWhiteSpace(next.DiskFolder))
            throw new InvalidDataException(L.T("CE-140Fの保存先を指定してください。", "Specify the CE-140F folder."));
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool memory = next.InternalKB != settings.InternalKB || !string.Equals(next.CardPath, settings.CardPath, pathComparison);
        if (core is not null && !core.CanSnapshot && !core.Faulted)
            throw new InvalidOperationException(
                L.T("設定を変える前に状態を保存します。", "Settings save the state first. ") + Core.DiskBusy);
        // A folder or a card that cannot be opened refuses the settings and leaves the machine as it was.
        if (memory && core is not null)
            using (var trial = new Core(core.RomPath, next.InternalKB, next.CardPath))
                Mount(trial, next);
        if (!memory)
            SavePersistent();
        if (core is not null && !memory)
            Mount(core, next);
        bool restart = next.Language != settings.Language || next.Theme != settings.Theme;
        var before = settings;
        settings = next;
        if (restart && !testing) {
            SaveSettings();
            // One flag, not a handler per request: a close called off (the state could
            // not be saved) must not leave starts behind for a later close.
            // 再起動の予定は変数1つで持つ（閉じるのを取り消したら、あとで閉じたときには起動し直さないように）。
            startAfterClose = Environment.ProcessPath;
            Close();
            return;
        }
        if (memory && core is not null)
            try {
                SwitchRom(core.RomPath, !testing);
            } catch { settings = before; throw; }
        SaveSettings();
        SetAppearance(Shown);
        Topmost = settings.TopMost;
        audio.Muted = settings.Muted;
        audio.Volume = settings.Volume / 100f;
        statusKey = default;
        previous = clock.Elapsed.TotalSeconds;
        Draw();
    }
    /// <summary>設定のとおりに CE-140F をつなぐか外す。</summary>
    /// <param name="target">つなぐ本体。</param>
    /// <param name="s">設定（DiskEnabled、DiskFolder、DiskReadOnly）。</param>
    static void Mount(Core target, HardwareSettings s) =>
        target.MountDisk(s.DiskEnabled ? s.DiskFolder : null, s.DiskReadOnly);
    /// <summary>表示する外観：設定の型番、自動なら開いている ROM に合うもの（ROM がまだなければ PC-E500）。</summary>
    string Shown => settings.Appearance != HardwareSettings.Auto ? settings.Appearance
        : core is null ? "PC-E500"
        : PocketLayout.LookOfRom(
            Path.GetFileNameWithoutExtension(core.RomPath), core.RomKB, core.RomModel, core.RomVersion);
    /// <summary>今の外観（SetAppearance で変えたもの）。</summary>
    string? shown;
    /// <summary>本体の外観を変える。枠のない表示なら、ウィンドウを新しいケースの大きさに合わせ直す（拡大率は保つ）。</summary>
    /// <param name="model">外観の型番。</param>
    void SetAppearance(string model) {
        bool body = view != WindowView.Normal;
        double zoom = surface.Zoom;
        shown = model;
        surface.SetModel(model);
        Title = TitleOf(model);
        if (body)
            _ = Settle(zoom, null);
    }

    // --- A new version ---------------------------------------------------------------
    /// <summary>GitHub で新しいバージョンを確かめ、あればツールバーとメニューで知らせる。</summary>
    /// <remarks>
    /// 確かめた日時を設定に残す。自動の確認（<paramref name="manual"/> が false）では、失敗や最新のときは何も知らせず、
    /// 通知しないことにしたバージョンも知らせない。
    /// </remarks>
    /// <param name="manual">メニューから選んだ確認か（そうなら結果をウィンドウで見せ、新しいバージョンがあれば更新のウィンドウを開く）。</param>
    /// <returns>確認が終わると完了するタスク。</returns>
    async Task CheckForUpdate(bool manual) {
        Release? release;
        try {
            release = await UpdateCheck.FetchAsync();
        } catch (Exception ex) {
            if (manual)
                await Ask.Message(this,
                    L.T("新しいバージョンを確認できませんでした。\n", "Could not check for a new version.\n") + ex.Message);
            return;
        }
        settings = settings with {
            UpdateCheckedAt = DateTime.UtcNow
        };
        SaveSettings();
        if (release is null || !UpdateCheck.IsNewer(release)) {
            if (manual)
                await Ask.Message(this, L.T(
                    $"最新のバージョンです（{UpdateCheck.Current}）。",
                    $"This is the latest version ({UpdateCheck.Current})."));
            return;
        }
        if (!manual && release.Tag == settings.SkippedUpdate)
            return;
        ShowUpdateNotice(release);
        if (manual)
            await OpenUpdate();
    }
    /// <summary>新しいバージョンを覚えて、ツールバーのお知らせに出す（右クリックのメニューにも出る）。</summary>
    /// <param name="release">新しいバージョン。</param>
    void ShowUpdateNotice(Release release) {
        available = release;
        if (updateNotice?.Content is StackPanel row && row.Children[1] is TextBlock label) {
            label.Text = L.T($"新しいバージョン {release.Tag}", $"New version {release.Tag}");
            updateNotice.IsVisible = true;
        }
    }
    /// <summary>新しいバージョンのウィンドウを開き、そこで選んだことを行う。</summary>
    /// <remarks>
    /// インストーラーを起動したら、メインウィンドウを閉じる。プログラムを置き換えたら、閉じたあとで新しいプログラムを起動する。
    /// 「このバージョンは通知しない」なら設定に残し、お知らせを消す。新しいバージョンがなければ何もしない。
    /// </remarks>
    /// <returns>開いたウィンドウが閉じ、選んだことを済ませると完了するタスク。</returns>
    async Task OpenUpdate() {
        if (available is null)
            return;
        var w = new UpdateWindow(available, UpdateCheck.Way(available, programRoot), programRoot);
        await w.ShowDialog(this);
        // The new installer is up: this copy saves its state and gets out of its way.
        if (w.Started) {
            Close();
            return;
        }
        if (w.Updated) {
            // The new program is in place: this one saves its state, then starts it.
            startAfterClose = Path.Combine(programRoot, "PC-E500");
            Close();
            return;
        }
        if (!w.Skip)
            return;
        settings = settings with {
            SkippedUpdate = available.Tag
        };
        SaveSettings();
        available = null;
        updateNotice!.IsVisible = false;
    }

    // --- The machine ---------------------------------------------------------------
    /// <summary>本体の自動保存の状態ファイルのパス（state フォルダ）。</summary>
    /// <param name="of">本体。</param>
    /// <returns>パス。</returns>
    string AutoSavePath(Core of) => Path.Combine(root, "state", of.AutoSaveName);
    /// <summary>閉じ終わったら起動するプログラム（言語・テーマの変更や更新のあと。なければ null）。</summary>
    string? startAfterClose;
    /// <summary>本体の RAM を保存するフォルダ（state/memory/ROM のハッシュ）。</summary>
    /// <param name="of">本体。</param>
    /// <returns>フォルダのパス。</returns>
    string MemoryDirectory(Core of) => Path.Combine(root, "state", "memory", of.RomHash);
    /// <summary>起動時に開く ROM を、今のデータのフォルダと設定で探す。</summary>
    /// <returns>ROM のパス（なければ null）。</returns>
    string? StartRom() => StartRom(root, settings);
    /// <summary>起動時に開く ROM：最後に開いたもの、なければ rom フォルダから外観に合うもの。</summary>
    /// <remarks>
    /// rom フォルダの .rom のうち、型番の名前と大きさ（PC-E500 の形は 256KB、PC-E650 の形は 384KB）が合うものを探す。
    /// 256KB より 16 バイト大きいファイルは 256KB として扱う。どれも合わず .rom が1つだけなら、それを返す。
    /// </remarks>
    /// <param name="root">データのフォルダ（その rom フォルダから探す）</param>
    /// <param name="settings">設定（最後に開いた ROM と外観）</param>
    /// <returns>ROM のパス。見つからなければ <c>null</c>。</returns>
    /// <exception cref="DirectoryNotFoundException">rom フォルダがない。</exception>
    internal static string? StartRom(string root, HardwareSettings settings) {
        if (settings.RomFile.Length > 0 && File.Exists(settings.RomFile))
            return settings.RomFile;
        string folder = Path.Combine(root, "rom");
        // ファイルの大きさ（バイト）。256KB より 16 バイト大きければ 256KB とする。
        static long Bytes(string f) {
            long n = new FileInfo(f).Length;
            return n == 256 * 1024 + 16 ? 256 * 1024 : n;
        }
        var all = Directory.GetFiles(folder)
            .Where(f => Path.GetExtension(f).Equals(".rom", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        // The appearance's own model first (PC-1490U is not PC-1490UII), then one of the same ROM size.
        // With the appearance taken from the ROM, any model: the PC-E500 case's first.
        // 外観と同じ型番の ROM を先に（PC-1490U と PC-1490UII は別）、なければ同じ大きさの ROM の機種から探す。
        // 外観を ROM に合わせる設定なら、どの機種でもよい（PC-E500 の形のケースの機種から）。
        string[] narrow = ["E500", "E550", "1480U", "1490U", "1490UII", "E500BL", "E500PJ"];
        string[] wideNames = ["E650", "U6000", "E500S"];
        (string Name, long Size)[] wanted;
        if (settings.Appearance == HardwareSettings.Auto)
            wanted = [.. narrow.Select(n => (n, 256L * 1024)), .. wideNames.Select(n => (n, 384L * 1024))];
        else {
            bool wide = PocketLayout.LookOf(settings.Appearance).Wide;
            long size = wide ? 384 * 1024 : 256 * 1024;
            wanted = [
                .. PocketLayout.FileNamesOf(settings.Appearance).Select(n => (n, size)),
                .. (wide ? wideNames : narrow).Select(n => (n, size))];
        }
        // The first name that has a file wins; of its files, the last by name.
        // 名前を順に見て、ファイルのある最初のものを選ぶ（そのファイルが複数なら、名前の順で最後のもの）。
        foreach (var (name, size) in wanted) {
            string? found = all
                .Where(f => Bytes(f) == size && PocketLayout.Names(Path.GetFileNameWithoutExtension(f), name))
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (found is not null)
                return found;
        }
        return all.Length == 1 ? all[0] : null;
    }
    /// <summary>保存するもの：内蔵 RAM、RAM カード（あれば）、状態（今保存できれば）。</summary>
    /// <remarks>ROM を開いてから呼ぶ。</remarks>
    /// <returns>書き込むものの並び。</returns>
    List<PersistentWriter.Item> PersistentItems() {
        var items = new List<PersistentWriter.Item> { core!.InternalItem(MemoryDirectory(core)) };
        if (core.CardItem() is { } card)
            items.Add(card);
        // Not in the middle of a CSAVE: the state would come back with the tape lost.
        // CSAVE の途中では保存しない（戻すと、テープの続きがない）。
        if (core.CanSnapshot && !cassette.Saving)
            items.Add(new(AutoSavePath(core), core.Snapshot(), core.Hash));
        return items;
    }
    /// <summary>RAM と状態を、その場でファイルに書く（裏の書き込みが終わるのを待つ）。ROM がないときと試験の起動では書かない。</summary>
    /// <remarks>書けなければ、<see cref="PersistentWriter.WriteNow"/> の例外をそのまま出す。</remarks>
    void SavePersistent() {
        if (core is not null && !testing)
            writer.WriteNow(PersistentItems());
    }
    /// <summary>読めないファイルを別名（.bad-日時）にする。</summary>
    /// <param name="file">ファイル。</param>
    /// <returns>残した名前を知らせる文（先頭に改行）。別名にできなければ ""。</returns>
    static string SetAside(string file) {
        string aside = file + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        try {
            File.Move(file, aside, true);
        } catch (Exception) { return ""; }
        return L.T(
            $"\n元のファイルは {Path.GetFileName(aside)} として残しました。",
            $"\nThe file was kept as {Path.GetFileName(aside)}.");
    }
    // Left in place, a RAM file that cannot be read would stop this ROM from opening at every start; the machine
    // starts without it. If it cannot be moved, nothing changes: the autosave would write over it.
    // 読めない RAM のファイルをそのままにすると、この ROM が毎回開けない。別名で残し、それなしで起動する。
    // 別名にできなければ開かない（自動保存が上書きするため）。
    /// <summary>保存した内蔵 RAM を本体に読む。読めないファイルは別名で残す。</summary>
    /// <param name="next">読み込む先の本体（まだ使っていないもの）。</param>
    /// <param name="directory">RAM のファイルのフォルダ。</param>
    /// <returns>知らせる文（読めたら null）。</returns>
    /// <exception cref="IOException">読めず、別名にもできないとき（<see cref="Core.MemoryFiles"/> の例外のまま）。</exception>
    internal static string? RestoreMemory(Core next, string directory) {
        try {
            next.MemoryFiles(directory, true);
            return null;
        } catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) {
            string kept = SetAside(next.InternalFile(directory));
            if (kept.Length == 0)
                throw;
            return L.T(
                "保存RAMを読めなかったため、RAMを初期化して起動します。\n",
                "Could not read the saved RAM, starting with a cleared RAM.\n") + ex.Message + kept;
        }
    }
    /// <summary>ROM を開いて本体を作り直す。今の本体があれば、その RAM と状態を先に保存する。</summary>
    /// <remarks>
    /// 新しい本体を作れないとき（ROM が読めないなど）は例外を出し、今の本体はそのまま。そのほか、CE-140F をつなげない
    /// ときや状態を戻せないときは、メッセージを見せて続ける。外観を ROM に合わせる設定なら、ケースも変える。
    /// </remarks>
    /// <param name="path">ROM のファイル。</param>
    /// <param name="restore">保存してある RAM と自動保存の状態から戻すか（試験の起動では <c>false</c>）。</param>
    void SwitchRom(string path, bool restore) {
        // Saved before the new machine reads the card image, or it would hold the card
        // as at the last autosave and write that back over newer contents.
        // 新しいコアがカードを読む前に今のコアを保存する（後に保存すると、新しいコアが読んだ古いカードの内容で上書きしてしまう）。
        if (core is not null) {
            ReleaseKeys();
            SavePersistent();
            cassette.Eject(core);
        }
        Core next = new(path, settings.InternalKB, settings.CardPath.Length > 0 ? settings.CardPath : null);
        var problems = new List<string>();
        try {
            if (restore && RestoreMemory(next, MemoryDirectory(next)) is { } broken)
                problems.Add(broken);
        } catch { next.Dispose(); throw; }
        core?.Dispose();
        core = next;
        surface.Core = core;
        audio.Flush();
        core.PrinterConnected = settings.PrinterConnected;
        core.Paper = paper;
        // The PC stays plugged into the new machine. PC はつないだまま。
        if (sioWanted)
            core.SioConnected = true;
        if (settings.InternalKB != core.InternalKB) {
            settings = settings with {
                InternalKB = core.InternalKB
            };
            SaveSettings();
        }
        if (windows.TryGetValue("settings", out var open) && open is SettingsWindow s)
            s.SetRom(core.StandardRamKB, settings.InternalKB);
        paused = fault = false;
        ShowPause();
        statusKey = default;
        // The drive goes in before the snapshot, which may hold its place in a device code.
        Exception? mount = null;
        if (!testing)
            try {
                Mount(core, settings);
            } catch (Exception ex) { mount = ex; }
        if (restore) {
            string snapshot = AutoSavePath(core);
            if (!File.Exists(snapshot) && core.HasCard)
                snapshot = Path.Combine(root, "state", core.LegacyAutoSaveName);
            // The snapshot is used only when no saved RAM is newer than it.
            // 保存した RAM のほうが新しければ、スナップショットは使わない。
            string?[] banks = [core.InternalFile(MemoryDirectory(core)), core.CardPath];
            var newest = banks.Where(File.Exists)
                .Select(f => File.GetLastWriteTimeUtc(f!))
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();
            if (File.Exists(snapshot) && File.GetLastWriteTimeUtc(snapshot) >= newest)
                try {
                    core.Load(snapshot, sameCard: true);
                } catch (Exception ex) {
                    // Kept under another name first: the autosave would write over it within seconds.
                    // 先に別名で残す（自動保存が数秒で上書きする）。
                    problems.Add(L.T(
                        "状態を復元できなかったため、保存RAMから起動します。\n",
                        "Could not restore the snapshot, starting from the saved RAM.\n") + ex.Message + SetAside(snapshot));
                }
        }
        core.Run(1024000);
        // The case follows the ROM when the appearance is set to.
        // 外観を ROM に合わせる設定なら、ケースを変える。
        if (Shown != shown)
            SetAppearance(Shown);
        Native.e500_audio(core.Handle, soundBuffer, soundBuffer.Length);
        previous = clock.Elapsed.TotalSeconds;
        surface.Redraw();
        Draw();
        if (mount is not null) {
            string unplugged = L.T(
                "CE-140Fを接続できないため、外した状態で続けます。\n",
                "The CE-140F could not be connected, and stays disconnected.\n");
            problems.Add(unplugged + mount.Message);
        }
        if (problems.Count > 0)
            _ = Ask.Message(this, string.Join("\n\n", problems));
    }
    /// <summary>画面の書き換えごとに本体を進めて描く（ウィンドウが見えている間、続ける）。</summary>
    /// <remarks>ウィンドウが見えなくなったら止まる。<see cref="StartUp"/> が1回呼ぶ。</remarks>
    void NextFrame() => RequestAnimationFrame(_ => {
        if (!IsVisible)
            return;
        try {
            Guard(() => {
                Advance();
                Draw();
            });
        } finally { NextFrame(); }
    });
    /// <summary>1コマ分の仕事をする（例外は Halt で本体を止めて知らせる。タイマーとコマの繰り返しは続ける）。</summary>
    /// <param name="frame">1コマ分の仕事。</param>
    void Guard(Action frame) {
        try {
            frame();
        } catch (Exception ex) { Halt(ex); }
    }
    /// <summary>例外で本体を止め、知らせは一度だけ出す（コマごとには出さない）。</summary>
    /// <param name="ex">止めた例外（標準エラーにも書く）。</param>
    void Halt(Exception ex) {
        Console.Error.WriteLine(ex);
        TestNote(ex);
        paused = true;
        // Showing the pause can fail too (the status bar may be what threw): the message still comes.
        // 一時停止の表示も失敗することがある（例外のもとがステータスバーのこともある）。それでも知らせは出す。
        try {
            ShowPause();
            ReleaseKeys();
        } catch (Exception again) { Console.Error.WriteLine(again); }
        if (!fault) {
            fault = true;
            _ = Tell(ex.Message);
        }
        // 実行停止をウィンドウで知らせる。ウィンドウを出せなければ、次の例外でまた知らせられるよう fault を戻す。
        async Task Tell(string text) {
            try {
                await Ask.Message(this, text, L.T("実行停止", "Execution stopped"));
            } catch (Exception again) { Console.Error.WriteLine(again); fault = false; }
        }
    }
    /// <summary>経過時間の分だけ本体を進め、音声と自動保存を行う。</summary>
    /// <remarks>
    /// 1回に進めるのは 0.1 秒分まで。速さ 1x のときは音声のたまり具合に合わせて少し速さを変える。
    /// 自動保存は 5 秒ごとと、電源が OFF になったとき。ROM がないとき、一時停止中、試験が本体を動かしているときは進めない。
    /// </remarks>
    void Advance() {
        double now = clock.Elapsed.TotalSeconds, elapsed = Math.Clamp(now - previous, 0, 0.1);
        previous = now;
        // A test runs the machine itself (MainWindow.Test.cs), as the Windows program's did with no timer.
        // 試験では本体を試験の側が動かす（MainWindow.Test.cs）。Windows 版がタイマーなしで動かしたのと同じ。
        if (core is null || paused || driven)
            return;
        try {
            PollPad(now);
            // At 1x the pace follows the sound, so nothing buffered for it is ever cut (AudioPace).
            double rate = Rates[speedIndex];
            if (rate == 1)
                rate = audio.Pace();
            RunCycles((int)(elapsed * KeyInput<HoldBy>.CpuHz * rate));
            TickTape();
            int sound = Native.e500_audio(core.Handle, soundBuffer, soundBuffer.Length);
            audio.Submit(soundBuffer, sound);
            recorder?.Audio(soundBuffer, sound);
            bool off = (Native.e500_status(core.Handle) & 1) != 0;
            // A round that finds the last write still going is owed, and tried again on the next tick.
            if (!testing && (saveOwed || now - lastSaved >= 5 || (off && !lastOff))) {
                saveOwed = writer.Busy || !writer.Start(PersistentItems());
                if (!saveOwed)
                    lastSaved = now;
            }
            lastOff = off;
            KeepPowerOn();
        } catch (Exception ex) {
            // A fault stops the machine with one message, not one a frame.
            Halt(ex);
        }
    }
    /// <summary>カセットを進める：CSAVE が終わっていれば保存先を聞き、テープを流し終えたら知らせる。</summary>
    void TickTape() {
        if (core is null)
            return;
        var file = cassette.Tick(core, name => Notify(L.T($"テープ {name} を最後まで流しました。", $"Tape {name} played to its end.")));
        if (file is null)
            return;
        string name = file.Name.Length > 0 ? file.Name : "TAPE";
        if (askingTape)
            Notify(L.T(
                $"保存先を聞いている間に録音したテープ（{name}）は保存しませんでした。",
                $"The tape recorded while asking where to save ({name}) was not saved."));
        else
            _ = SaveTape(file);
    }
    /// <summary>CSAVE などで録音したファイルを、保存先を聞いて WAV にする。</summary>
    /// <param name="file">録音から見つけたファイル。</param>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task SaveTape(TapeFile file) => Try(async () => {
        askingTape = true;
        try {
            string name = file.Name.Length > 0 ? file.Name : "TAPE";
            var type = Ui.Type(L.T("テープ (WAV)", "Tape (WAV)"), "*.wav");
            if (await Ui.SaveFile(this, settings.DiskFolder, name + ".wav", "wav", type) is not string path) {
                Notify(L.T("テープの音を保存しませんでした。", "The tape sound was not saved."));
                return;
            }
            File.WriteAllBytes(path, TapeWav.Write(file.Pulses));
            Notify(L.T("テープの音を保存しました: ", "Saved the tape sound: ") + path);
        } finally { askingTape = false; }
    });
    /// <summary>入れたテープを取り出す（右クリックのメニュー）。</summary>
    void EjectTape() {
        if (core is null || cassette.TapeName is not { } name)
            return;
        cassette.Eject(core);
        Notify(L.T($"テープ {name} を取り出しました。", $"Took out the tape {name}."));
    }
    /// <summary>キー入力の待ち行列を進めながら、CPU を cycles サイクル実行する（読み込みの続きと 15 ピンのやりとりも）。</summary>
    /// <param name="cycles">実行するサイクル数。</param>
    void RunCycles(int cycles) {
        if (core is null)
            return;
        input.Run(cycles);
        loader.Finish();
        if (sioWanted) {
            var got = core.SioReceive();
            sioReceived.AddRange(got);
            // A COM port in place of the PC passes the bytes on both ways.
            // Bytes the machine's queue has no room for wait in the bridge for a later round.
            if (com is not null) {
                com.Follow(core);
                com.Send(got);
                var came = com.Take();
                if (came.Length > 0)
                    com.Untaken(came, core.SioSend(came));
            }
        }
    }
    /// <summary>自動電源 OFF を止める設定なら、本体の時間で1秒ごとに残り時間を初めの値に戻す。</summary>
    void KeepPowerOn() {
        if (core is null || settings.AutoPowerOff)
            return;
        if (core.Cycles - heldAt >= KeyInput<HoldBy>.CpuHz) {
            heldAt = core.Cycles;
            core.HoldPower();
        }
    }
    /// <summary>LCD とステータスバーを、変わっていれば描き直す。</summary>
    void Draw() {
        frameAt = clock.Elapsed.TotalSeconds;
        frames++;
        // Read again only when the machine has run since (not while paused, or by Apply in Settings): with nothing
        // run, a grey made by blinking would read as solid.
        // 前に読んでから本体が進んだときだけ読み直す（一時停止中や設定の適用では読まない。何も動いていないと、点滅の灰色が点か消になる）。
        if (core is not null && (core != drawnCore || core.Cycles != drawnCycles)) {
            drawnCore = core;
            drawnCycles = core.Cycles;
            core.Refresh();
            surface.UpdateLcd();
        }
        if (recorder is not null && !recordBusy)
            Record(recorder);
        ShowStatus();
    }
    /// <summary>録画の1コマを描き、ボタンの時間を進める。上限の長さか失敗で止める。</summary>
    /// <param name="r">している録画。</param>
    void Record(Recorder r) {
        r.Capture(surface);
        ShowRecord();
        if (r.Full || r.Failed)
            _ = ToggleRecord();
    }
    /// <summary>ツールバーの録画のボタンを、録画しているか（しているなら時間）に合わせる。</summary>
    void ShowRecord() {
        if (recordText is null || recordIcon is null)
            return;
        int s = (int)(recorder?.Seconds ?? 0);
        string text = recorder is null ? L.T("録画", "Record") : L.T($"停止 {s / 60}:{s % 60:00}", $"Stop {s / 60}:{s % 60:00}");
        if (recordText.Text == text)
            return;
        recordText.Text = text;
        SetIcon(recordIcon, recorder is null ? Icons.Record : Icons.Stop);
    }
    /// <summary>録画を始める。録画中なら止め、保存先を聞いて MP4 を移す（「録画」）。</summary>
    /// <remarks>
    /// Windows は OS の機能で、ほかの OS は ffmpeg で書く。ffmpeg がなければ入れ方を知らせる。
    /// 始めたり止めたりしている途中に押しても何もしない。
    /// </remarks>
    /// <returns>処理が終わると完了するタスク（失敗はメッセージで見せる）。</returns>
    Task ToggleRecord() => Try(async () => {
        // Stopping needs no machine: a closing window must always get the recording out.
        if (recordBusy || (core is null && recorder is null))
            return;
        recordBusy = true;
        try {
            if (recorder is null) {
                if (!VideoEncoder.Available())
                    throw new InvalidOperationException(L.T(
                        "録画には ffmpeg が要ります。Ubuntu なら端末で「sudo apt install ffmpeg」を実行してから、もう一度押してください。",
                        "Recording needs ffmpeg. On Ubuntu, run \"sudo apt install ffmpeg\" in a terminal, then press Record again."));
                recorder = await Recorder.Start();
                Notify(L.T($"録画を始めました（最長 {Recorder.MaxSeconds / 60} 分）。", $"Recording started (up to {Recorder.MaxSeconds / 60} minutes)."));
                return;
            }
            var r = recorder;
            recorder = null;
            ShowRecord();
            string made = await r.Stop();
            int s = (int)r.Seconds;
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var type = Ui.Type(L.T("動画 (MP4)", "Video (MP4)"), "*.mp4");
            string name = $"PC-E500_{DateTime.Now:yyyyMMdd_HHmmss}.mp4";
            if (await Ui.SaveFile(this, folder.Length > 0 ? folder : null, name, "mp4", type) is not string path) {
                File.Delete(made);
                Notify(L.T("録画を保存しませんでした。", "The recording was not saved."));
                return;
            }
            File.Move(made, path, true);
            Notify(L.T($"録画を保存しました（{s / 60}:{s % 60:00}）: {path}", $"Saved the recording ({s / 60}:{s % 60:00}): {path}"));
        } finally {
            recordBusy = false;
            ShowRecord();
        }
    });
    /// <summary>ステータスバーに出すもの全部。前と同じなら描き直さない。</summary>
    /// <param name="Core">本体。</param>
    /// <param name="Status">e500_status の値（ビット 0 は電源 OFF）。</param>
    /// <param name="Speed">速さの番号。</param>
    /// <param name="MachineCode">機械語エリアの始まりの番地（読めなければ -1）。</param>
    /// <param name="Paused">一時停止中か。</param>
    /// <param name="Disk">e500_disk_status の値。</param>
    /// <param name="Printer">CE-126P をつないでいるか。</param>
    /// <param name="Audio">音声のエラー。</param>
    /// <param name="Muted">消音か。</param>
    /// <param name="Saving">自動保存の失敗。</param>
    /// <param name="Notice">お知らせ。</param>
    /// <param name="InternalKB">内蔵 RAM の大きさ（KB）。</param>
    /// <param name="Card">RAM カードのファイル。</param>
    /// <param name="Pad">コントローラーの欄の文字（コントローラーを使わなければ null）。</param>
    /// <param name="Sio">15 ピンに PC をつないでいるか。</param>
    readonly record struct StatusKey(
        Core? Core, int Status, int Speed, int MachineCode, bool Paused, int Disk, bool Printer, string? Audio,
        bool Muted, Exception? Saving, string? Notice, int InternalKB, string? Card, string? Pad, bool Sio);
    /// <summary>前に描いたステータスバーの中身（<c>default</c> にすると、次は必ず描き直す）。</summary>
    StatusKey statusKey;
    /// <summary>バイト数を、1024 で割り切れれば「nKB」、ほかは「nB」と書く。</summary>
    /// <param name="n">バイト数。</param>
    /// <returns>書いた文字。</returns>
    static string Bytes(int n) => n % 1024 == 0 ? $"{n / 1024}KB" : $"{n}B";
    // The bits of e500_disk_status (Ce140f::status in src/native/ce140f.h).
    // e500_disk_status のビット（src/native/ce140f.h の Ce140f::status）。
    /// <summary>e500_disk_status のビット：つないでいる、読取専用、通信中、エラー。</summary>
    const int DiskOnBit = 1, DiskReadOnlyBit = 2, DiskBusyBit = 4, DiskErrorBit = 8;
    /// <summary>ステータスバーを今の状態に合わせる（前と同じなら何もしない）。時間の過ぎたお知らせは消す。</summary>
    void ShowStatus() {
        if (notice is not null && clock.Elapsed.TotalSeconds >= noticeUntil)
            notice = null;
        var machineCode = core is null ? null : MachineCodeArea.Read(core);
        string? pad = !padConfig.Enabled ? null
            : padDevice is not null ? L.T("コントローラー 接続中", "Pad connected")
            : L.T("コントローラー 未接続", "Pad not connected");
        var key = new StatusKey(core, core is null ? 0 : Native.e500_status(core.Handle), speedIndex,
            machineCode?.Start ?? -1, paused, core is null ? 0 : Native.e500_disk_status(core.Handle),
            core?.PrinterConnected == true, audio.Error, settings.Muted, writer.Failure, notice, core?.InternalKB ?? 0,
            core?.CardPath, pad, sioWanted);
        if (key == statusKey)
            return;
        statusKey = key;
        bool off = (key.Status & 1) != 0;
        var state = StatePart(off);
        var message = notice is not null ? new StatusStrip.Part(Icons.Info, notice)
            : writer.Failure is { } failed
                ? new StatusStrip.Part(Icons.Warning,
                    L.T("自動保存できません: ", "Autosave failed: ") + failed.Message, Warn: true)
            : null;
        if (core is null) {
            status.SetParts(state, message, []);
            return;
        }
        status.ShortOrder = pad is null ? [3, 4, 5, 7, 6, 2, 1, 0] : [3, 4, 5, 7, 8, 6, 2, 1, 0];
        status.SetParts(state, message, StatusFields(core, key, machineCode, pad));
    }
    /// <summary>ステータスバーの左端：ROM なし、電源 OFF、一時停止、実行中のどれか。</summary>
    /// <param name="off">電源 OFF か。</param>
    /// <returns>左端の欄（一時停止・実行中は、押すと切り替わる）。</returns>
    StatusStrip.Part StatePart(bool off) {
        if (core is null)
            return new("", L.T("ROMなし", "No ROM"));
        if (off)
            return new("", L.T("電源OFF（EscでON）", "Power OFF (Esc turns ON)"), Color.FromRgb(140, 140, 140));
        if (paused)
            return new("", L.T("一時停止", "Paused"), Color.FromRgb(232, 160, 0), TogglePause,
                L.T("押すと再開します", "Click to resume"));
        return new("", L.T("実行中", "Running"), Color.FromRgb(16, 160, 60), TogglePause,
            L.T("押すと一時停止します", "Click to pause"));
    }
    /// <summary>CE-140F の状態の言葉（つないでいない、エラー、通信中、読取専用、接続の順に見る）。</summary>
    /// <param name="disk">e500_disk_status の値。</param>
    /// <returns>今の言語の言葉。</returns>
    static string DiskText(int disk) {
        if ((disk & DiskOnBit) == 0)
            return L.T("未接続", "off");
        if ((disk & DiskErrorBit) != 0)
            return L.T("エラー", "error");
        if ((disk & DiskBusyBit) != 0)
            return L.T("通信中", "busy");
        if ((disk & DiskReadOnlyBit) != 0)
            return L.T("読取専用", "read-only");
        return L.T("接続", "on");
    }
    /// <summary>
    /// ステータスバーの右の欄：ROM、RAM、機械語、CE-140F、CE-126P、シリアル、音声、（コントローラー、）速度。
    /// </summary>
    /// <param name="core">本体。</param>
    /// <param name="key">ステータスバーに出すもの。</param>
    /// <param name="machineCode">機械語エリアの始まりと大きさ（読めなければ null）。</param>
    /// <param name="pad">コントローラーの欄の文字（null なら欄を出さない）。</param>
    /// <returns>左から並べる欄。</returns>
    List<StatusStrip.Part> StatusFields(Core core, StatusKey key, (int Start, int Size)? machineCode, string? pad) {
        string card = core.HasCard ? $"+{core.CardKB}KB" : "";
        string family = core.IsE500S ? "E500S" : core.IsE650Family ? "E650" : "E500";
        int d = key.Disk;
        string disk = DiskText(d);
        string on = L.T("接続", "on"), none = L.T("未接続", "off");
        var rom = new StatusStrip.Part(Icons.Chip, $"ROM Ver.{core.RomVersion} ({family})",
            Tip: $"{core.RomKB}KB ({family})\n{core.RomPath}", Short: $"Ver.{core.RomVersion}");
        string ramTip = L.T($"内蔵RAM {core.InternalKB}KB / ", $"Internal RAM {core.InternalKB}KB / ")
            + (core.HasCard
                ? L.T($"RAMカード {core.CardKB}KB ({core.CardName})", $"RAM card {core.CardKB}KB ({core.CardName})")
                : L.T("RAMカードなし", "no RAM card"))
            + L.T("\n押すと「設定」を開きます", "\nClick to open Settings");
        var ram = new StatusStrip.Part(Icons.Memory, $"RAM {core.InternalKB}KB{card}", Click: ShowSettings, Tip: ramTip,
            Short: $"{core.InternalKB}KB{card}");
        string codeText = machineCode is not { Size: > 0 } m
            ? L.T("機械語 なし", "ML none")
            : L.T($"機械語 {Bytes(m.Size)}", $"ML {Bytes(m.Size)}");
        string codeShort = machineCode is not { Size: > 0 } s0 ? L.T("なし", "none") : Bytes(s0.Size);
        var code = new StatusStrip.Part(Icons.Code, codeText, Click: () => Try(ShowMachineCode),
            Tip: L.T("押すと大きさを変えられます", "Click to change its size"), Short: codeShort);
        var drive = new StatusStrip.Part(Icons.Drive, $"CE-140F {disk}", Click: ShowDisk,
            Tip: L.T("押すと「CE-140F」を開きます", "Click to open the CE-140F window"),
            Warn: (d & DiskOnBit) != 0 && (d & DiskErrorBit) != 0, Short: disk);
        var printer = new StatusStrip.Part(Icons.Print, $"CE-126P {(core.PrinterConnected ? on : none)}",
            Click: ShowPrinter, Tip: L.T("押すと「CE-126P」を開きます", "Click to open the CE-126P window"),
            Short: core.PrinterConnected ? on : none);
        string serialTip = (key.Sio
                ? L.T("15 ピンに PC をつないでいます", "A PC is on the 15 pins")
                : L.T("15 ピンには何もつないでいません", "Nothing is on the 15 pins"))
            + L.T("\n押すと「15ピン通信」を開きます", "\nClick to open the 15-pin serial window");
        var serial = new StatusStrip.Part(Icons.Serial, L.T("シリアル ", "Serial ") + (key.Sio ? com?.Name ?? on : none),
            Click: () => Try(ShowSio), Tip: serialTip, Short: key.Sio ? on : none);
        var sound = new StatusStrip.Part(settings.Muted || audio.Error is not null ? Icons.Mute : Icons.Volume,
            audio.Error ?? (settings.Muted ? L.T("消音", "Muted") : L.T("音声ON", "Sound on")),
            Click: ToggleMute,
            Tip: settings.Muted ? L.T("押すと音を出します", "Click to unmute") : L.T("押すと消音します", "Click to mute"),
            Warn: audio.Error is not null,
            Short: audio.Error is null && !settings.Muted ? "ON" : null);
        var fields = new List<StatusStrip.Part> { rom, ram, code, drive, printer, serial, sound };
        if (pad is not null) {
            string padTip = (padDevice is not null
                    ? padDevice.Name + L.T($"\nプリセット: {padConfig.Current.Name}", $"\nPreset: {padConfig.Current.Name}")
                    : GamePad.Denied ? L.T("コントローラーを読む権限がありません", "No permission to read the controller")
                    : L.T("コントローラーが見つかりません", "No controller found"))
                + L.T("\n押すと「コントローラー」を開きます", "\nClick to open the Controller window");
            fields.Add(new(Icons.Game, pad, Click: ShowPad, Tip: padTip,
                Short: padDevice is not null ? L.T("接続中", "on") : none));
        }
        fields.Add(new(Icons.Speed, L.T("速度 ", "Speed ") + Speeds[speedIndex],
            Click: () => SetSpeed((speedIndex + 1) % Speeds.Length),
            Tip: L.T("押すと速度を切り替えます（0.5x → 1x → 2x → 4x）", "Click for the next speed (0.5x → 1x → 2x → 4x)"),
            Short: Speeds[speedIndex]));
        return fields;
    }
    /// <summary>消音を切り替えて、設定に残す。</summary>
    void ToggleMute() {
        CloseSettings();
        settings = settings with {
            Muted = !settings.Muted
        };
        audio.Muted = settings.Muted;
        SaveSettings();
    }
    /// <summary>保存せずに閉じてよいか（保存できなかったが終了を選んだ、セッションが終わる）。</summary>
    bool closing;
    /// <summary>終わるときの保存：キーを離し、RAM と状態、枠のない表示の位置、設定を書く。</summary>
    /// <remarks>書けなければ例外を出す（呼ぶ側が受け止める）。</remarks>
    void SaveForExit() {
        ReleaseKeys();
        SavePersistent();
        if (view != WindowView.Normal)
            RememberView();
        settings.Save(Path.Combine(root, "state", "settings.json"));
    }
    // Windows ending the session may not wait for a question: what can be saved is saved, without one.
    // Windows はセッションを終えるとき、質問の答えを待たないことがあるので、保存できるものを質問せずに保存する。
    /// <summary>Windows のセッションの終わりに、保存できるものを質問せずに保存する（失敗しても知らせない）。</summary>
    void SaveAtEnd() {
        if (core is null || testing)
            return;
        try {
            SaveForExit();
        } catch (Exception) { }
    }
    /// <summary>閉じる前に保存し、印刷の残りを送り終える（15 秒まで待つ）。</summary>
    /// <remarks>
    /// 録画中なら、先に録画を止めて保存先を聞いてから閉じ直す。保存できなければ閉じるのをやめ、それでも終了するかを聞く。
    /// ROM がないときと試験の起動では、録画のほかは何もしない。
    /// </remarks>
    /// <param name="sender">このウィンドウ。</param>
    /// <param name="e">閉じるのをやめるときは Cancel を true にする。</param>
    async void OnClosing(object? sender, WindowClosingEventArgs e) {
        // A recording still going is stopped and offered for saving first, as the Record button does.
        // 録画中なら、閉じる前に止めて保存先を聞く（「録画」のボタンと同じ）。
        if (recorder is not null) {
            e.Cancel = true;
            await ToggleRecord();
            Close();
            return;
        }
        if (core is null || testing || closing)
            return;
        try {
            SaveForExit();
            printOut.Flush(15000);
        } catch (Exception ex) {
            e.Cancel = true;
            string question = L.T("状態を保存できませんでした。終了しますか？\n", "Could not save the state. Quit anyway?\n");
            if (await Ask.YesNo(this, question + ex.Message, "PC-E500")) {
                closing = true;
                Close();
            }
            // Staying: no new copy is to start when the window closes later.
            // 閉じないなら、あとで閉じたときに起動し直す予定も取り消す。
            else
                startAfterClose = null;
        }
    }

    // --- The controller --------------------------------------------------------------
    /// <summary>コントローラーの設定（controller.json）。</summary>
    PadConfig padConfig = PadConfig.Defaults();
    /// <summary>使っているコントローラー（見つかっていなければ null）。</summary>
    PadDevice? padDevice;
    /// <summary>次にコントローラーを探す時刻（秒）。</summary>
    double padScanAt;
    /// <summary>機器の抜き差しのあとに探し直す時刻（秒。なければ 0）。</summary>
    double padRescanAt;
    /// <summary>裏で探している途中のタスク（探していなければ null）。</summary>
    Task<List<PadDevice>>? padScan;
    /// <summary>padPressed は押されている操作の名前、padWanted は押したままにする割り当て（どちらも作業用）。</summary>
    readonly HashSet<string> padPressed = [], padWanted = [];
    /// <summary>コントローラーの設定ファイルのパス（state/controller.json）。</summary>
    string PadConfigPath => Path.Combine(root, "state", "controller.json");
    /// <summary>「コントローラー」のウィンドウを開き、適用したら設定をファイルに書いて使い始める。</summary>
    /// <remarks>起動時に controller.json を読めなかったときは、上書きせずにメッセージを見せる。</remarks>
    void ShowPad() {
        var w = ShowWindow("controller", () => new PadWindow(padConfig));
        w.Apply = async next => {
            try {
                if (padConfig.Unread && File.Exists(PadConfigPath)) {
                    string kept = L.T(
                        "起動時に controller.json を読めなかったため、上書きせずに残しています。"
                            + "読めるようになってからエミュレータを起動し直してください。",
                        "controller.json could not be read at start, so it is kept as it is. "
                            + "Start the emulator again once it can be read.");
                    await Ask.Message(w, kept, w.Title!);
                    return false;
                }
                if (!testing)
                    next.Save(PadConfigPath);
                ReleasePad();
                padConfig = next;
                padDevice = null;
                padScanAt = 0;
                statusKey = default;
                return true;
            } catch (Exception ex) { await Ask.Message(w, ex.Message, w.Title!); return false; }
        };
    }
    // Looked for every three seconds while none is found, off this thread; read on every tick while the window
    // has the focus.
    /// <summary>コントローラーを探し、押されている操作を本体のキーにする（コマごとに呼ぶ）。</summary>
    /// <remarks>
    /// 見つかるまでは 3 秒ごとに、機器の抜き差しのあとは 0.5 秒後に、裏で探す。読めなくなったら 1 秒後に探し直す。
    /// ウィンドウにフォーカスがないときは、割り当てたキーを全部離す。試験の起動では何もしない。
    /// </remarks>
    /// <param name="now">今の時刻（秒）。</param>
    void PollPad(double now) {
        if (testing)
            return;
        if (!padConfig.Enabled) {
            ReleasePad();
            return;
        }
        if (padScan is { IsCompleted: true }) {
            var found = GamePad.Pick(padScan.IsCompletedSuccessfully ? padScan.Result : [], padConfig.Device);
            padScan = null;
            padScanAt = now + 3;
            if (found?.Id != padDevice?.Id || found?.Index != padDevice?.Index) {
                ReleasePad();
                padDevice = found;
                statusKey = default;
            }
        }
        bool rescanDue = padRescanAt > 0 && now >= padRescanAt;
        if (padScan is null && (rescanDue || padDevice is null && now >= padScanAt)) {
            padRescanAt = 0;
            padScan = Task.Run(GamePad.Scan);
        }
        if (padDevice is null)
            return;
        if (!GamePad.Read(padDevice, padPressed)) {
            padDevice = null;
            padScanAt = now + 1;
            ReleasePad();
            statusKey = default;
            return;
        }
        if (!IsActive) {
            ReleasePad();
            return;
        }
        PressPad(padPressed);
    }
    /// <summary>押されている操作の割り当てを押したままにし、もう押されていない割り当てを離す。</summary>
    /// <param name="controls">押されている操作の名前（今のプリセットに割り当てのないものは無視する）。</param>
    void PressPad(IEnumerable<string> controls) {
        padWanted.Clear();
        foreach (var c in controls)
            if (padConfig.Current.Map.TryGetValue(c, out string? b))
                padWanted.Add(b);
        var letGo = input.Holding.Keys.Where(h => h.Binding is not null && !padWanted.Contains(h.Binding)).ToArray();
        foreach (var by in letGo)
            input.Unhold(by);
        foreach (var b in padWanted)
            if (PadConfig.Parse(b, out int code, out int modifier))
                input.Hold(new(PcKey.None, b), code, modifier);
    }
    /// <summary>コントローラーの割り当てで押したままにしているキーを、全部離す。</summary>
    void ReleasePad() {
        foreach (var by in input.Holding.Keys.Where(h => h.Binding is not null).ToArray())
            input.Unhold(by);
    }

    // --- The PC's keyboard -----------------------------------------------------------
    /// <summary>文字を打たない PC のキーと、それに当たる本体のキーの名前（Esc は ON/BRK、F6〜F8 は MENU・BASIC・2ndF）。</summary>
    static readonly Dictionary<PcKey, string> Special = new() {
        [PcKey.Enter] = "ENTER", [PcKey.Back] = "BS", [PcKey.Delete] = "DEL", [PcKey.Insert] = "INS",
        [PcKey.Left] = "LEFT", [PcKey.Right] = "RIGHT", [PcKey.Up] = "UP", [PcKey.Down] = "DOWN",
        [PcKey.Escape] = "ON/BRK", [PcKey.F1] = "F1", [PcKey.F2] = "F2", [PcKey.F3] = "F3", [PcKey.F4] = "F4", [PcKey.F5] = "F5",
        [PcKey.F6] = "MENU", [PcKey.F7] = "BASIC", [PcKey.F8] = "2ndF"
    };
    /// <summary>押されている PC のキー。</summary>
    readonly HashSet<PcKey> downKeys = [];
    /// <summary>最後に押した PC のキー（そのキーで入る文字を、キーを離すまで押したままにする）。</summary>
    PcKey lastDown;
    /// <summary>今の KeyDown が押したままのキーの自動リピートか。</summary>
    bool charRepeats;
    /// <summary>PC のキーを押したとき：Ctrl+V・C・D のショートカット、文字を打たないキー、Ctrl+英字を本体へ送る。</summary>
    /// <remarks>
    /// Ctrl+V は貼り付け、Ctrl+C は「文字入出力」、Ctrl+D は「デバッグ」を開く。Alt や Meta と一緒のときは何もしない。
    /// 文字のキーは <see cref="OnPcText"/> で扱う。自動リピートでは新しく押さない。
    /// </remarks>
    /// <param name="sender">イベントの送り手。</param>
    /// <param name="e">押したキー。扱ったら Handled にする。</param>
    void OnPcKeyDown(object? sender, KeyEventArgs e) {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
            return;
        charRepeats = !downKeys.Add(e.Key);
        if (!charRepeats)
            lastDown = e.Key;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && (e.Key is PcKey.V or PcKey.C or PcKey.D)) {
            e.Handled = true;
            if (charRepeats)
                return;
            ReleasePcShift();
            if (e.Key == PcKey.V)
                _ = PasteClipboard();
            else if (e.Key == PcKey.C)
                ShowText();
            else
                ShowDebugger();
            return;
        }
        // The PC's Shift on its own holds the machine's SHIFT, for games that read it
        // as a button; a character typed with it lets it go first (see OnPcText).
        if (e.Key is PcKey.LeftShift or PcKey.RightShift) {
            if (!ctrl)
                input.Hold(new(e.Key), Keyboard.Codes["SHIFT"], -1);
            return;
        }
        if (Special.TryGetValue(e.Key, out string? name)) {
            e.Handled = true;
            if (!charRepeats) {
                int code = Keyboard.Codes[name];
                int modifier = ctrl ? Keyboard.Codes["CTRL"]
                    : e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !PcShiftHeld ? Keyboard.Codes["SHIFT"]
                    : -1;
                input.Hold(new(e.Key), code, modifier);
            }
            return;
        }
        // Ctrl with a letter gives no text: the letter, with CTRL.
        if (ctrl && e.Key >= PcKey.A && e.Key <= PcKey.Z) {
            e.Handled = true;
            if (!charRepeats) {
                string letter = ((char)('A' + (e.Key - PcKey.A))).ToString();
                input.Hold(new(e.Key), Keyboard.Codes[letter], Keyboard.Codes["CTRL"]);
            }
        }
    }
    /// <summary>PC の Shift だけで本体の SHIFT を押したままにしているか。</summary>
    bool PcShiftHeld => input.Holding.ContainsKey(new(PcKey.LeftShift)) || input.Holding.ContainsKey(new(PcKey.RightShift));
    /// <summary>PC の Shift だけで押したままにしている本体の SHIFT を離す（文字や貼り付けの前）。</summary>
    void ReleasePcShift() {
        if (!PcShiftHeld)
            return;
        input.Unhold(new(PcKey.LeftShift));
        input.Unhold(new(PcKey.RightShift));
    }
    /// <summary>PC のキーを離したとき：そのキーで押したままにしていた本体のキーを離す。</summary>
    /// <param name="sender">イベントの送り手。</param>
    /// <param name="e">離したキー。</param>
    void OnPcKeyUp(object? sender, KeyEventArgs e) {
        downKeys.Remove(e.Key);
        input.Unhold(new(e.Key));
    }
    /// <summary>PC で文字が入ったとき：その文字に当たる本体のキーを押す。</summary>
    /// <remarks>
    /// 最後に押したキーの1文字なら、そのキーを離すまで本体のキーを押したままにする（自動リピートは使わない）。
    /// 入力メソッドなどで複数の文字が来たときは、1文字ずつ打つ。本体のキーにない文字はステータスバーで知らせる。
    /// </remarks>
    /// <param name="sender">イベントの送り手。</param>
    /// <param name="e">入った文字。</param>
    void OnPcText(object? sender, TextInputEventArgs e) {
        if (e.Text is not { Length: > 0 } text)
            return;
        e.Handled = true;
        // The character already says whether it is shifted (Shift+Q is Q, not the machine's SHIFT+Q, !).
        ReleasePcShift();
        if (text.Length == 1 && downKeys.Contains(lastDown)) {
            // The key last pressed holds its character until it comes up; its repeats are not used.
            if (charRepeats || char.IsControl(text[0]))
                return;
            if (KeyInput<HoldBy>.CharacterKey(text[0], out int code, out int modifier))
                input.Hold(new(lastDown), code, modifier);
            else
                Unsupported(text);
            return;
        }
        foreach (char c in text)
            if (!char.IsControl(c) && !input.Character(c))
                Unsupported(c.ToString());
    }
    /// <summary>本体のキーで打てない文字だったことを、ステータスバーで知らせる。</summary>
    /// <param name="text">打てなかった文字。</param>
    void Unsupported(string text) => Notify(L.T(
        $"未対応のPC文字: {text}（画面のSHIFTとポケコンのキーで入力してください）",
        $"Unsupported PC character: {text} (use the on-screen SHIFT and pocket computer keys)"));
    /// <summary>クリップボードの文字列をキー入力として貼り付け、結果をステータスバーで知らせる。</summary>
    /// <returns>貼り付けを待ち行列に入れると完了するタスク（例外は外へ出さない）。</returns>
    async Task PasteClipboard() {
        try {
            string? text = Clipboard is null ? null : await Clipboard.TryGetTextAsync();
            Notify(string.IsNullOrEmpty(text)
                ? L.T("クリップボードに文字列がありません。", "The clipboard has no text.")
                : input.Paste(text));
        } catch (Exception ex) { Notify(ex.Message); }
    }

    // --- The views -------------------------------------------------------------------
    /// <summary>枠のない表示の倍率の下限と上限（仮想の座標 1 あたりのコントロールの座標）。</summary>
    const double MinZoom = 0.75, MaxZoom = 8;
    /// <summary>枠のない表示で、その倍率の絵が入るウィンドウの大きさ（余白を含む）。</summary>
    /// <param name="zoom">倍率（<see cref="MinZoom"/>〜<see cref="MaxZoom"/> に収める）。</param>
    /// <returns>ウィンドウの中の大きさ。</returns>
    Size ViewSize(double zoom) {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var shownSize = surface.ShownSize;
        return new Size(
            Math.Ceiling(shownSize.Width * zoom) + surface.Border,
            Math.Ceiling(shownSize.Height * zoom) + surface.Border);
    }
    /// <summary>ウィンドウの表示を、通常 → 本体だけ → 画面だけ → 通常の順に変える（本体の絵のダブルクリック）。</summary>
    void CycleView() => SetView(view switch {
        WindowView.Normal => WindowView.Body,
        WindowView.Body => WindowView.Screen,
        _ => WindowView.Normal
    });
    /// <summary>ウィンドウの表示を変える。絵の大きさと、画面上の LCD の位置は変えず、ウィンドウをそれに合わせる。</summary>
    /// <remarks>
    /// 通常の表示から出るときは、その大きさ・位置・最大化を覚えておき、戻るときに戻す。本体だけの表示では、
    /// ケースの角を透かす。
    /// </remarks>
    /// <param name="next">新しい表示（今と同じなら何もしない）。</param>
    void SetView(WindowView next) {
        if (next == view)
            return;
        var anchor = surface.PointToScreen(surface.LcdArea.TopLeft);
        double zoom = surface.Zoom;
        if (view == WindowView.Normal) {
            normalMaximized = WindowState == WindowState.Maximized;
            if (normalMaximized)
                WindowState = WindowState.Normal;
            normalSize = ClientSize;
            normalPosition = Position;
        }
        view = next;
        bool normal = next == WindowView.Normal;
        surface.SetScreenOnly(next == WindowView.Screen);
        surface.Resizable = !normal;
        bar.IsVisible = status.IsVisible = normal;
        // The case's corners are see-through, by the compositor rather than a colour.
        TransparencyLevelHint = next == WindowView.Body ? [WindowTransparencyLevel.Transparent] : [];
        Background = next == WindowView.Body ? Brushes.Transparent : Paint.Solid(Ui.Window);
        WindowDecorations = normal ? WindowDecorations.Full : WindowDecorations.None;
        MinWidth = normal ? 640 : 0;
        MinHeight = normal ? 420 : 0;
        if (normal) {
            Width = normalSize.Width;
            Height = normalSize.Height;
            Position = normalPosition;
            if (normalMaximized)
                WindowState = WindowState.Maximized;
            RememberView();
            SaveSettings();
        } else
            _ = Settle(zoom, anchor);
        if (windows.TryGetValue("display", out var open) && open is DisplayWindow d)
            d.Sync(surface.RealLcd, surface.Contrast, view, settings.LcdAfterimage, settings.LcdAfterimageReal, settings.Rotation);
        // Without or with its frame the window is a new one to the window manager, which may put it behind.
        Activate();
        surface.Focus();
    }
    // The window manager takes the frame off and moves the window in its own
    // time, so where the LCD came out is looked at again until it stays.
    /// <summary>枠のない表示の大きさにして、LCD を画面の元の位置に置く（ウィンドウの変更が落ち着くまで、何度か合わせ直す）。</summary>
    /// <remarks>新しく呼ばれたら、前の呼び出しは途中でやめる。通常の表示に戻っても、やめる。終わったら表示を設定に残す。</remarks>
    /// <param name="zoom">倍率。</param>
    /// <param name="anchor">LCD の左上を置く画面の位置（null なら位置は変えない）</param>
    /// <returns>合わせ終えると（またはやめると）完了するタスク。</returns>
    async Task Settle(double zoom, PixelPoint? anchor) {
        int mine = ++settleNumber;
        foreach (int wait in (int[])[0, 60, 120, 200, 300]) {
            if (wait > 0)
                await Task.Delay(wait);
            if (mine != settleNumber || view == WindowView.Normal)
                return;
            if (WindowState != WindowState.Normal)
                WindowState = WindowState.Normal;
            var size = ViewSize(zoom);
            if (ClientSize != size) {
                Width = size.Width;
                Height = size.Height;
                continue;
            }
            var now = surface.PointToScreen(surface.LcdArea.TopLeft);
            if (anchor is { } to && now != to)
                Position = new PixelPoint(Position.X + to.X - now.X, Position.Y + to.Y - now.Y);
        }
        RememberView();
        SaveSettings();
    }
    /// <summary><see cref="Settle"/> を呼んだ回数（新しい呼び出しが来たかを見る）。</summary>
    int settleNumber;
    /// <summary>枠のない表示を動かしたあと、止まって 0.5 秒たったら位置を書くタイマー。</summary>
    readonly DispatcherTimer moved = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>今の表示を設定に入れる（枠のない表示なら、倍率と位置も）。ファイルには書かない。</summary>
    void RememberView() {
        settings = view == WindowView.Normal ? settings with {
            View = view
        } : settings with {
            View = view,
            ViewZoom = (float)surface.Zoom,
            ViewLeft = Position.X,
            ViewTop = Position.Y
        };
    }
    /// <summary>保存してあるウィンドウの表示に戻す（位置がどの画面にも入らなければ、位置だけは戻さない）。</summary>
    async Task RestoreView() {
        var s = settings;
        if (s.View == WindowView.Normal)
            return;
        // The window is on the screen, and where the window manager puts it, only a while after it opens.
        await Task.Delay(200);
        SetView(s.View);
        await Settle(s.ViewZoom > 0 ? s.ViewZoom : surface.Zoom, null);
        var at = new PixelPoint(s.ViewLeft, s.ViewTop);
        var inside = new PixelPoint(at.X + 40, at.Y + 40);
        if (view == s.View && Screens.All.Any(screen => screen.WorkingArea.Contains(inside))) {
            Position = at;
            settings = settings with {
                ViewLeft = at.X,
                ViewTop = at.Y
            };
            SaveSettings();
        }
    }
    // The system's own sizing would stretch the window to any shape; here the
    // edge dragged sets the zoom and the other side stays where it is.
    /// <summary>枠のない表示で、絵の端をつかんで大きさを変える（縦横の比を保つ）。</summary>
    /// <remarks>ボタンを離すまでポインターをつかみ、離したら表示を設定に残す。</remarks>
    /// <param name="edge">つかんだ端。</param>
    /// <param name="e">押したときの引数。</param>
    void StartSizing(WindowEdge edge, PointerPressedEventArgs e) {
        var from = surface.PointToScreen(e.GetPosition(surface));
        var startSize = ClientSize;
        var startAt = Position;
        double scaling = RenderScaling;
        e.Pointer.Capture(surface);
        // ポインターが動くたびに、つかんだ辺から倍率を決め、ウィンドウの大きさと位置を合わせる。
        void Move(object? sender, PointerEventArgs m) {
            var now = surface.PointToScreen(m.GetPosition(surface));
            double dx = (now.X - from.X) / scaling, dy = (now.Y - from.Y) / scaling;
            bool west = edge is WindowEdge.West or WindowEdge.NorthWest or WindowEdge.SouthWest;
            bool north = edge is WindowEdge.North or WindowEdge.NorthWest or WindowEdge.NorthEast;
            var shownSize = surface.ShownSize;
            double border = surface.Border;
            // The top and bottom edges size by the height, every other edge and corner by the width.
            // 上下の辺は高さで、ほかの辺と角は幅で大きさを決める。
            double zoom = edge is WindowEdge.North or WindowEdge.South
                ? (startSize.Height + (north ? -dy : dy) - border) / shownSize.Height
                : (startSize.Width + (west ? -dx : dx) - border) / shownSize.Width;
            var size = ViewSize(zoom);
            Width = size.Width;
            Height = size.Height;
            // Dragged on the west or north, the window grows that way: the east and south sides stay.
            // 左や上をつかんだときは、右と下の辺を動かさない。
            int left = west ? startAt.X + (int)Math.Round((startSize.Width - size.Width) * scaling) : startAt.X;
            int top = north ? startAt.Y + (int)Math.Round((startSize.Height - size.Height) * scaling) : startAt.Y;
            Position = new PixelPoint(left, top);
        }
        // ボタンを離したら、ポインターを放して表示を設定に残す。
        void End(object? sender, PointerReleasedEventArgs r) {
            surface.PointerMoved -= Move;
            surface.PointerReleased -= End;
            e.Pointer.Capture(null);
            RememberView();
            SaveSettings();
        }
        surface.PointerMoved += Move;
        surface.PointerReleased += End;
    }

    // --- Trying it out -----------------------------------------------------------------
    // One command a line: wait 秒, key NAME, type text, enter, view normal|body|screen,
    // real, afterimage off|smooth|real, open ウィンドウ, shot file, where, top, info, load file.
    // Used to look at the program on a machine with no hands at it.
    /// <summary>試験用：スクリプトを1行ずつ実行して終わる（スクリプトがなければ3秒後の絵を保存する）。</summary>
    /// <remarks>
    /// 終わったら LCD の文字を標準出力に書き、ウィンドウを閉じる。例外は標準エラーに書き、終了コードを 1 にする。
    /// 知らない命令の行は飛ばす。
    /// </remarks>
    /// <param name="shot"><c>--shot</c> のファイル（スクリプトがないときに保存する先）。</param>
    /// <param name="script"><c>--script</c> のファイル（null なら <paramref name="shot"/> を撮るだけ）。</param>
    /// <returns>実行が終わってウィンドウを閉じると完了するタスク。</returns>
    async Task RunScript(string? shot, string? script) {
        string[] lines = script is null ? ["wait 3", $"shot {shot}"] : File.ReadAllLines(script);
        try {
            foreach (string line in lines) {
                string[] part = line.Trim().Split(' ', 2);
                string rest = part.Length > 1 ? part[1] : "";
                switch (part[0]) {
                    case "wait":
                        await Task.Delay(TimeSpan.FromSeconds(double.Parse(rest, CultureInfo.InvariantCulture)));
                        break;
                    case "key":
                        input.Tap(Keyboard.Codes[rest]);
                        break;
                    case "type":
                        input.Paste(rest);
                        break;
                    case "enter":
                        input.Tap(Keyboard.Codes["ENTER"]);
                        break;
                    case "view":
                        SetView(Enum.Parse<WindowView>(rest, true));
                        break;
                    case "real":
                        SetLcd(!surface.RealLcd, surface.Contrast);
                        break;
                    // "afterimage off|smooth|real": the LCD's afterimage.
                    // 液晶の残像（なし、見やすい残像、実機に近い残像）。
                    case "afterimage":
                        surface.SetAfterimage(rest != "off", rest == "real");
                        break;
                    case "model":
                        surface.SetModel(rest);
                        break;
                    // "rotate 0|90|180|270": the screen's turn, as the Display window sets it.
                    case "rotate":
                        SetRotation(int.Parse(rest, CultureInfo.InvariantCulture));
                        break;
                    case "top":
                        Topmost = !Topmost;
                        break;
                    case "press":
                        surface.SetPressed(rest, true);
                        break;
                    case "disk":
                        core?.MountDisk(rest, false);
                        settings = settings with {
                            DiskFolder = rest
                        };
                        break;
                    case "load":
                        Console.WriteLine(await loader.Load(rest, false));
                        break;
                    case "run":
                        Console.WriteLine(await loader.Load(rest, true));
                        break;
                    case "reserve":
                        Console.WriteLine(loader.Reserve(int.Parse(rest, NumberStyles.HexNumber)));
                        break;
                    case "sio":
                        SetSio(rest == "on");
                        break;
                    case "reset":
                        AllReset();
                        break;
                    case "pause":
                        TogglePause();
                        break;
                    case "save":
                        core?.Save(rest);
                        break;
                    case "restore":
                        core?.Load(rest);
                        break;
                    case "open":
                        ScriptOpen(rest);
                        break;
                    // "shot file [window] [xN]": the main window, or one opened, as drawn; xN draws it N times larger.
                    case "shot":
                        ScriptShot(rest);
                        break;
                    // "where": the case's place in the window (pixels from the window's corner, and pixels per unit),
                    // to cut it out of a shot.
                    // 本体の絵がウィンドウのどこにあるか（ウィンドウの左上からのピクセルと、仮想の座標1あたりのピクセル）。
                    // 撮った絵から切り出すのに使う。
                    case "where": {
                            var at = surface.TranslatePoint(surface.ToView(0, 0), this) ?? default;
                            double s = RenderScaling;
                            Console.WriteLine(FormattableString.Invariant(
                                $"case x={at.X * s:F2} y={at.Y * s:F2} scale={surface.Zoom * s:F4}"));
                            break;
                        }
                    case "info":
                        ScriptInfo();
                        break;
                    case "pads":
                        foreach (var d in GamePad.Scan()) {
                            GamePad.Read(d, padPressed);
                            Console.WriteLine($"{d.Id} {d.Name} {d.Kind} pressed={string.Join(",", padPressed)}");
                        }
                        break;
                    case "printed":
                        Console.WriteLine(paper.Text());
                        break;
                }
            }
            if (core is not null)
                Console.WriteLine(core.ScreenText());
        } catch (Exception ex) {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        Close();
    }
    /// <summary>スクリプトの open：名前 name のウィンドウを開く（update は試験用の新しいバージョンを見せる）。</summary>
    /// <param name="name">settings、display、disk、printer、text、pad、debug、code、sio、update のどれか（ほかは何もしない）。</param>
    void ScriptOpen(string name) {
        switch (name) {
            case "settings":
                ShowSettings();
                break;
            case "display":
                ShowDisplay();
                break;
            case "disk":
                ShowDisk();
                break;
            case "printer":
                ShowPrinter();
                break;
            case "text":
                ShowText();
                break;
            case "pad":
                ShowPad();
                break;
            case "debug":
                ShowDebugger();
                break;
            case "code":
                ShowMachineCode();
                break;
            case "sio":
                ShowSio();
                break;
            case "update":
                var release = new Release(new Version(9, 9), "v9.9", "Test", UpdateCheck.Releases, "- A\n- B");
                windows["update"] = new UpdateWindow(release);
                windows["update"].Show(this);
                break;
        }
    }
    /// <summary>スクリプトの shot：「shot ファイル [ウィンドウ] [xN]」で、メインウィンドウか開いたウィンドウの絵を PNG に保存する。</summary>
    /// <param name="rest">shot の後ろ（ファイル、ウィンドウの名前、倍率 xN）。</param>
    /// <exception cref="KeyNotFoundException">その名前のウィンドウが開いていない。</exception>
    void ScriptShot(string rest) {
        var parts = rest.Split(' ').ToList();
        double times = 1;
        if (parts.Count > 1 && parts[^1].StartsWith('x')
            && double.TryParse(parts[^1][1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var given)) {
            times = given;
            parts.RemoveAt(parts.Count - 1);
        }
        Window w = parts.Count > 1 ? windows[parts[1]] : this;
        double scale = w.RenderScaling * times;
        var size = new PixelSize((int)(w.ClientSize.Width * scale), (int)(w.ClientSize.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(w);
        bitmap.Save(parts[0], PngBitmapEncoderOptions.Default);
    }
    /// <summary>スクリプトの info：ウィンドウ、描いた回数、音声、ステータスバーの様子を書き出す。</summary>
    void ScriptInfo() {
        string alsa = audio is AlsaSound a ? $"delivered={a.Delivered} underruns={a.Underruns}" : "";
        Console.WriteLine($"view={view} position={Position} size={ClientSize} scaling={RenderScaling} topmost={Topmost} "
            + $"transparency={ActualTransparencyLevel} frames={frames} at {clock.Elapsed.TotalSeconds:F1}s "
            + $"lcd={surface.LcdRepaints} sound={audio.Error ?? "ok"} {alsa}");
        Console.WriteLine("status: " + status.Text);
    }
}
