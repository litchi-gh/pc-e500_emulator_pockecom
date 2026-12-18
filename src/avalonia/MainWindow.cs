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
internal sealed partial class MainWindow : Window
{
    protected override Type StyleKeyOverride => typeof(Window);
    Core? core;
    readonly PocketView surface = new();
    /// <summary>キーを押したままにしている元：PC のキーか、コントローラーの割り当て。</summary>
    readonly record struct HoldBy(PcKey Key, string? Binding = null);
    readonly KeyInput<HoldBy> input;
    readonly ProgramLoader loader;
    readonly ISound audio;
    readonly PrinterPaper paper = new();
    readonly IPrintOut printOut = PrintOut.Open();
    readonly PersistentWriter writer = new();
    readonly short[] soundBuffer = new short[48000];
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
    readonly string root, programRoot;
    /// <summary>試験用（--shot・--script・--smoke-test・--manual-shots）。設定と自動保存を書かない。</summary>
    readonly bool testing;
    /// <summary>試験が本体を動かす（--smoke-test・--manual-shots。タイマーでは動かさず、質問はその場で答える）。</summary>
    readonly bool driven;
    HardwareSettings settings = new();
    bool paused, settling, lastOff, saveOwed, fault;
    double previous, lastSaved, frameAt;
    ulong heldAt;
    int speedIndex = 1, frames;
    static readonly string[] Speeds = ["0.5x", "1x", "2x", "4x"];
    static readonly double[] Rates = [0.5, 1, 2, 4];
    WindowView view = WindowView.Normal;
    Size normalSize;
    PixelPoint normalPosition;
    bool normalMaximized;
    readonly DockPanel frame = new();
    readonly WrapPanel bar = new() { Margin = new Thickness(10, 6, 10, 4) };
    readonly StatusStrip status = new() { ShortOrder = [3, 4, 6, 5, 2, 1, 0] };
    readonly Dictionary<string, Window> windows = [];
    TextBlock? pauseText;
    Viewbox? pauseIcon;
    Button? updateNotice;
    Release? available;
    string? notice;
    double noticeUntil;

    /// <summary>設定ファイルのテーマ（読めなければシステムに合わせる）。</summary>
    internal static string SavedTheme() {
        try {
            string file = Path.Combine(AppFolders.Data(AppFolders.Program()), "state", "settings.json");
            return HardwareSettings.Load(file).Theme;
        } catch (Exception) { return "System"; }
    }
    internal MainWindow(string[] args) {
        programRoot = AppFolders.Program();
        root = AppFolders.Data(programRoot);
        string? Option(string name) {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        string? shot = Option("--shot"), script = Option("--script");
        // --smoke-test ROM folder and --manual-shots ROM folder [ja|en] [Light|Dark]: run by SmokeTest.cs and
        // ManualShots.cs once open.
        // --smoke-test と --manual-shots は、開いたあとで SmokeTest.cs・ManualShots.cs が行う。
        string? job = args.Length > 2 && args[0] is "--smoke-test" or "--manual-shots" ? args[0] : null;
        driven = job is not null;
        testing = shot is not null || script is not null || driven;
        input = new(() => core, () => paused, surface.SetPressed);
        loader = new(() => core, input, () => paused, () => settings.DiskFolder, Notify, Draw, AnswerLoader);
        string? problem = null, kept = null;
        if (AppFolders.IsInstalled(programRoot))
            AppFolders.Prepare(root);
        else
            Directory.CreateDirectory(Path.Combine(root, "rom"));
        if (!testing) {
            string file = Path.Combine(root, "state", "settings.json");
            settings = HardwareSettings.LoadOrReset(file, out problem, out kept);
            padConfig = PadConfig.Load(PadConfigPath);
        }
        // The smoke test reads the Japanese words, whatever the system's language; the manual's pictures are in
        // the one asked for.
        // スモークテストはシステムの言語によらず日本語の文字を読む。マニュアルの画像は指定の言語で撮る。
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
        // 枠のない表示を動かしたら、止まってから位置を書く。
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
        // Avalonia はタイマーの Tick で起きた例外を捨て、そのタイマーは二度と動かない。ここで受け止める。
        timer.Tick += (_, _) => Guard(() => {
            Advance();
            if (clock.Elapsed.TotalSeconds - frameAt > 0.1)
                Draw();
        });
        Opened += async (_, _) => await StartUp(args, shot, script, job, problem, kept);
    }
    /// <summary>ProgramLoader の質問に答える（試験では TestAnswer、ふだんは窓で聞く）。</summary>
    async Task<ProgramLoader.Answer> AnswerLoader(string title, string question, bool cancel) {
        if (driven)
            return TestAnswer(title, question, cancel);
        if (cancel)
            return await Ask.YesNoCancel(this, question, title);
        return await Ask.YesNo(this, question, title) ? ProgramLoader.Answer.Yes : ProgramLoader.Answer.No;
    }
    /// <summary>開いたときの大きさ（画面に収まるように縮める）。</summary>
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
    void BuildLayout(Command[] commands) {
        BuildToolbar(commands);
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        frame.Children.AddRange([bar, status, surface]);
        Content = frame;
        // Built afresh each time, so its checks and its pause item say what is so now.
        // On the toolbar and the status bar too, as the Windows program had it.
        // ツールバーとステータスバーでも開く（Windows 版と同じ）。
        foreach (var on in (Control[])[surface, bar, status]) {
            var menu = new ContextMenu();
            menu.Opening += (_, _) => FillMenu(menu, commands);
            on.ContextMenu = menu;
        }
    }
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
        surface.BackgroundDoubleClicked += CycleView;
        surface.BackgroundDragged += e => {
            if (view != WindowView.Normal)
                BeginMoveDrag(e);
        };
        surface.EdgeDragged += StartSizing;
    }
    // A .BAS or .BIN dropped on the window loads as "Load program" does.
    void HookFileDrop() {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.DataTransfer.TryGetFiles() is not null ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) => {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is string path) {
                Activate();
                _ = Load(path, settings.LoadRun);
            }
        });
    }
    // Windows' messages the window has no event for: a device plugged in or out (a controller is looked
    // for again), and the session ending (log off, shut down), when the machine is saved as at closing.
    // Windows のメッセージ：機器の抜き差し（コントローラーを探し直す）と、ログオフ・シャットダウン（閉じるときと同じに保存する）。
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
    /// <summary>閉じたあとの片付け：窓、COM ポート、音声、プリンター、本体を閉じ、頼まれていれば起動し直す。</summary>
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
        // 新しいものは、これが保存してファイルを手放してから、今使っている ROM で起動する（起動時に渡した ROM は
        // その後替えたかもしれず、設定の ROM には起動時に渡したものが書かれていないため）。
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
    async Task StartUp(string[] args, string? shot, string? script, string? job, string? problem, string? kept) {
        surface.Focus();
        string? rom = args.FirstOrDefault(a => !a.StartsWith('-') && a != shot && a != script) ?? StartRom();
        if (problem is not null) {
            string reset = L.T(
                "設定ファイルを読めなかったため、既定の設定で起動します。\n",
                "The settings file could not be read, so the emulator starts with the default settings.\n");
            await Ask.Message(this, reset + problem + (kept is null ? "" : "\n" + kept));
        }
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
    internal static string TitleOf(string model) => $"{model} Emulator v{UpdateCheck.Current} | PokeComE500";

    // --- Commands ----------------------------------------------------------------
    sealed record Command(string Text, string Icon, Action Action, Func<bool>? Checked = null, bool Pause = false);
    /// <summary>ツールバーと右クリックのメニューに並べるコマンド（並べる順）。</summary>
    Command[] Commands() => [
        new(L.T("ROMを開く", "Open ROM"), Icons.OpenFolder, () => _ = OpenRom()),
        new(L.T("プログラム読込", "Load program"), Icons.Import, () => _ = LoadFile()),
        new(L.T("一時停止", "Pause"), Icons.Pause, TogglePause, null, true),
        new(L.T("ステータス保存", "Save state"), Icons.Save, () => _ = SaveState()),
        new(L.T("ステータス読込", "Load state"), Icons.Load, () => _ = LoadState()),
        new(L.T("設定", "Settings"), Icons.Settings, ShowSettings),
        new(L.T("画面", "Display"), Icons.Display, ShowDisplay),
        new("CE-140F", Icons.Drive, ShowDisk),
        new("CE-126P", Icons.Print, ShowPrinter),
        new(L.T("文字入出力", "Text I/O"), Icons.Text, ShowText),
        new(L.T("コントローラー", "Controller"), Icons.Game, ShowPad),
        new(L.T("オールリセット", "All Reset"), Icons.Reset, () => Try(AllReset)),
        new(L.T("デバッグ", "Debug"), Icons.Bug, ShowDebugger),
        new(L.T("使い方", "Help"), Icons.Help, () => Try(Help))];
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
    void BuildToolbar(Command[] commands) {
        foreach (var c in commands) {
            bar.Children.Add(Tool(c.Text, c.Icon, c.Action, out var label, out var picture));
            if (c.Pause) {
                pauseText = label;
                pauseIcon = picture;
            }
        }
        updateNotice = Tool("", Icons.Download, () => _ = OpenUpdate(), out _, out _);
        updateNotice.IsVisible = false;
        bar.Children.Add(updateNotice);
    }
    void ShowPause() {
        if (pauseText is null || pauseIcon is null)
            return;
        pauseText.Text = paused ? L.T("再開", "Resume") : L.T("一時停止", "Pause");
        var now = (Viewbox)Ui.Icon(paused ? Icons.Play : Icons.Pause, 16, Ui.Accent);
        var child = now.Child;
        now.Child = null;
        pauseIcon.Child = child;
    }
    void FillMenu(ContextMenu menu, Command[] commands) {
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
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(L.T("新しいバージョンを確認...", "Check for a new version..."), Icons.Download,
            () => _ = CheckForUpdate(true)));
        menu.Items.Add(Item(L.T("機械語エリア...", "Machine-code area..."), Icons.Code, () => Try(ShowMachineCode)));
        menu.Items.Add(Item(L.T("15ピン通信（シリアル）...", "15-pin serial..."), Icons.Serial, () => Try(ShowSio)));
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
    static string ViewName(WindowView v) => v switch {
        WindowView.Normal => L.T("通常", "Normal"),
        WindowView.Body => L.T("本体だけ", "Case only"),
        _ => L.T("画面だけ", "Screen only")
    };
    void ToggleTopmost() {
        Topmost = !Topmost;
        settings = settings with {
            TopMost = Topmost
        };
        SaveSettings();
    }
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
    void SaveSettings() {
        if (testing)
            return;
        try {
            settings.Save(Path.Combine(root, "state", "settings.json"));
        } catch (Exception ex) { Notify(ex.Message); }
    }
    void Notify(string text) {
        notice = text;
        noticeUntil = clock.Elapsed.TotalSeconds + 5;
        statusKey = default;
        ShowStatus();
    }
    void SetSpeed(int index) {
        speedIndex = index;
        audio.Flush();
        statusKey = default;
    }
    // Going on again may meet the fault again: that one is told too.
    // 再開すると同じ停止にまた当たることがある。そのときも知らせる。
    void TogglePause() {
        paused = !paused;
        if (!paused)
            fault = false;
        ShowPause();
        ReleaseKeys();
        audio.Flush();
        Draw();
    }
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
        Native.e500_reset(core.Handle, 0);
        audio.Flush();
        core.Run(1024000);
        fault = false;
        Draw();
    }
    /// <summary>オールリセット（実機の ON＋RESET）：状態を残してからリセットし、ROM の確認画面を出す。</summary>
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
        Native.e500_reset(core.Handle, 0);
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
    void Help() {
        string manual = Path.Combine(programRoot, "manual", L.En ? "index_en.html" : "index.html");
        if (File.Exists(manual))
            Ui.Launch(manual);
        else
            Ui.Launch("https://github.com/litchi-gh/pc-e500_emulator_pockecom");
    }
    Task OpenRom() => Try(async () => {
        if (await Ui.OpenFile(this, Path.Combine(root, "rom"), Ui.Type("ROM", "*.rom", "*.bin")) is not string path)
            return;
        SwitchRom(path, !testing);
        settings = settings with {
            RomFile = core!.RomPath
        };
        SaveSettings();
    });
    Task LoadFile() => Try(async () => {
        if (core is null)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        // Windows' own file window takes the check box, below the list (FileDialogs).
        // Windows のファイルの窓には、チェックボックスを置ける（FileDialogs）。
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } handle) {
            bool check = settings.LoadRun;
            (string Name, string Pattern)[] filters = [
                (L.T("BASIC・機械語 (*.bas;*.bin;*.txt)", "BASIC and machine code (*.bas;*.bin;*.txt)"), "*.bas;*.bin;*.txt"),
                (L.T("すべてのファイル", "All files"), "*.*")];
            string checkText = L.T(
                "読み込んだら実行する（BAS は RUN、BIN は CALL）",
                "Run after loading (RUN for a BAS, CALL for a BIN)");
            string? picked = FileDialogs.OpenWithCheck(handle.Handle, filters, settings.DiskFolder, checkText, ref check);
            RememberLoadRun(check);
            if (picked is not null)
                await Load(picked, check);
            return;
        }
        var programs = Ui.Type(L.T("BASIC・機械語", "BASIC and machine code"), "*.bas", "*.bin", "*.txt");
        if (await Ui.OpenFile(this, settings.DiskFolder, programs) is not string path)
            return;
        // Elsewhere the system's own file window has no room for the check box, so it is asked about after
        // (a BAS is RUN, a BIN is CALLed where ProgramLoader finds it, as in the Windows program).
        string name = Path.GetFileName(path);
        string question = L.T($"{name} を読み込んだあと、実行しますか？", $"Run {name} after loading it?");
        bool run = await Ask.YesNo(this, question, L.T("プログラム読込", "Load program"));
        RememberLoadRun(run);
        await Load(path, run);
    });
    /// <summary>「読み込んだら実行する」の選択が変わっていれば、設定に残す。</summary>
    void RememberLoadRun(bool run) {
        if (run == settings.LoadRun)
            return;
        settings = settings with {
            LoadRun = run
        };
        SaveSettings();
    }
    Task Load(string path, bool run) => Try(async () => Notify(await loader.Load(path, run)));
    static FilePickerFileType StateType => Ui.Type(L.T("PC-E500シリーズ state", "PC-E500 series state"), "*.e500state");
    Task SaveState() => Try(async () => {
        if (core is null)
            return;
        ReleaseKeys();
        if (await Ui.SaveFile(this, null, Shown + ".e500state", "e500state", StateType) is string path) {
            core.Save(path);
            Notify(L.T("保存しました: ", "Saved: ") + path);
        }
    });
    Task LoadState() => Try(async () => {
        if (core is null)
            return;
        ReleaseKeys();
        if (!core.CanLoad)
            throw new InvalidOperationException(Core.CannotLoad);
        if (await Ui.OpenFile(this, null, StateType) is not string path)
            return;
        SavePersistent();
        core.Load(path);
        fault = false;
        if (settings.InternalKB != core.InternalKB) {
            settings = settings with {
                InternalKB = core.InternalKB
            };
            SaveSettings();
        }
        audio.Flush();
        surface.Redraw();
        Draw();
    });

    // --- Windows -------------------------------------------------------------------
    // Modeless, one of each: opened again, it comes to the front.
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
    void ShowDisplay() {
        // The real LCD and the contrast go to the file when the window closes, as the WinForms program did;
        // a slider's every step is not written.
        // リアル表示とコントラストは、WinForms 版と同じく窓を閉じたときにファイルへ書く（つまみを動かすたびには書かない）。
        var w = ShowWindow("display", () => {
            var d = new DisplayWindow();
            d.Closed += (_, _) => SaveSettings();
            return d;
        });
        w.LcdChanged = SetLcd;
        w.ViewChanged = SetView;
        w.AfterimageChanged = SetAfterimage;
        w.Sync(surface.RealLcd, surface.Contrast, view, settings.LcdAfterimage, settings.LcdAfterimageReal);
    }
    /// <summary>LCD の残像を変えて、設定に残す（切ったときは、実機に近い残像かどうかの選択を残しておく）。</summary>
    void SetAfterimage(bool on, bool real) {
        surface.SetAfterimage(on, real);
        settings = settings with {
            LcdAfterimage = on,
            LcdAfterimageReal = on ? real : settings.LcdAfterimageReal
        };
        SaveSettings();
    }
    void SetLcd(bool real, int contrast) {
        surface.SetLcd(real, contrast);
        settings = settings with {
            LcdDotLines = surface.RealLcd,
            LcdContrast = surface.Contrast
        };
    }
    void ShowDisk() => ShowWindow("disk", () => new DiskWindow(() => core, () => settings.DiskFolder));
    void ShowText() => ShowWindow("text", () => new TextWindow(() => core?.ScreenText() ?? "", input.Paste));
    void ShowDebugger() => ShowWindow("debug", () => new DebugWindow(() => core));
    // The 15-pin serial port's PC end (SioWindow): plugged in by the user, not kept in the settings.
    // What the machine sends is kept here until cleared.
    // 15 ピンのシリアルの PC の側（SioWindow）。設定には残さない。本体が送ったものはここにためる。
    bool sioWanted;
    readonly List<byte> sioReceived = new();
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
    void ShowSio() => ShowWindow("sio", () => new SioWindow(
        () => core, () => core?.SioConnected ?? false, SetSio, () => sioReceived, () => com, OpenCom, CloseCom));
    // A COM port can stand in for the PC (a real machine through a level converter): opening it plugs the PC in.
    // PC の代わりに COM ポートをつなげる（レベル変換器の先の実機など）。開くと PC をつないだことにする。
    SioComBridge? com;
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
    void CloseCom() {
        var c = com;
        com = null;
        c?.Dispose();
        statusKey = default;
    }
    void ShowPrinter() => ShowWindow("printer", () => new PrinterWindow(
        paper, () => core?.Font ?? [], settings.PrinterConnected, printOut, ChoosePrinter, ConnectPrinter));
    /// <summary>印刷先を変えて、設定に残す。</summary>
    void ChoosePrinter(PrintTarget? to) {
        printOut.Select(to);
        settings = settings with {
            PrintTo = to
        };
        SaveSettings();
    }
    /// <summary>CE-126P をつなぐか外して、設定に残す。</summary>
    void ConnectPrinter(bool on) {
        settings = settings with {
            PrinterConnected = on
        };
        if (core is not null)
            core.PrinterConnected = on;
        Draw();
        SaveSettings();
    }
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
            // 再起動は旗1つで持つ（閉じるのを取り消したあと、あとで閉じたときに起動しないように）。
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
    /// <summary>新しい版を覚えて、ツールバーのお知らせに出す（右クリックのメニューにも出る）。</summary>
    void ShowUpdateNotice(Release release) {
        available = release;
        if (updateNotice?.Content is StackPanel row && row.Children[1] is TextBlock label) {
            label.Text = L.T($"新しいバージョン {release.Tag}", $"New version {release.Tag}");
            updateNotice.IsVisible = true;
        }
    }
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
    string AutoSavePath(Core of) => Path.Combine(root, "state", of.AutoSaveName);
    /// <summary>閉じ終わったら起動するプログラム（言語・テーマの変更や更新のあと。なければ null）。</summary>
    string? startAfterClose;
    string MemoryDirectory(Core of) => Path.Combine(root, "state", "memory", of.RomHash);
    string? StartRom() => StartRom(root, settings);
    /// <summary>起動時に開く ROM：最後に開いたもの、なければ rom フォルダから外観に合うもの。</summary>
    /// <param name="root">データのフォルダ（その rom フォルダから探す）</param>
    /// <param name="settings">設定（最後に開いた ROM と外観）</param>
    internal static string? StartRom(string root, HardwareSettings settings) {
        if (settings.RomFile.Length > 0 && File.Exists(settings.RomFile))
            return settings.RomFile;
        string folder = Path.Combine(root, "rom");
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
    List<PersistentWriter.Item> PersistentItems() {
        var items = new List<PersistentWriter.Item> { core!.InternalItem(MemoryDirectory(core)) };
        if (core.CardItem() is { } card)
            items.Add(card);
        if (core.CanSnapshot)
            items.Add(new(AutoSavePath(core), core.Snapshot(), core.Hash));
        return items;
    }
    void SavePersistent() {
        if (core is not null && !testing)
            writer.WriteNow(PersistentItems());
    }
    void SwitchRom(string path, bool restore) {
        // Saved before the new machine reads the card image, or it would hold the card
        // as at the last autosave and write that back over newer contents.
        // 新しいコアがカードを読む前に今のコアを保存する（後だと古いカードで上書きしていた）。
        if (core is not null) {
            ReleaseKeys();
            SavePersistent();
        }
        Core next = new(path, settings.InternalKB, settings.CardPath.Length > 0 ? settings.CardPath : null);
        try {
            if (restore)
                next.MemoryFiles(MemoryDirectory(next), true);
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
                    string fallback = L.T(
                        "状態を復元できなかったため、保存RAMから起動します。\n",
                        "Could not restore the snapshot, starting from the saved RAM.\n");
                    _ = Ask.Message(this, fallback + ex.Message);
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
            _ = Ask.Message(this, unplugged + mount.Message);
        }
    }
    /// <summary>画面の書き換えごとに本体を進めて描く（ウィンドウが見えている間、続ける）。</summary>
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
    void Guard(Action frame) {
        try {
            frame();
        } catch (Exception ex) { Halt(ex); }
    }
    /// <summary>例外で本体を止め、知らせは一度だけ出す（コマごとには出さない）。</summary>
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
        async Task Tell(string text) {
            try {
                await Ask.Message(this, text, L.T("実行停止", "Execution stopped"));
            } catch (Exception again) { Console.Error.WriteLine(again); fault = false; }
        }
    }
    /// <summary>経過時間の分だけ本体を進め、音声と自動保存を行う。</summary>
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
            audio.Submit(soundBuffer, Native.e500_audio(core.Handle, soundBuffer, soundBuffer.Length));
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
    /// <summary>キー入力の待ち行列を進めながら、CPU を cycles サイクル実行する（読み込みの続きと 15 ピンのやりとりも）。</summary>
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
        if (core is not null) {
            core.Refresh();
            settling = surface.UpdateLcd();
        }
        ShowStatus();
    }
    /// <summary>ステータスバーに出すもの全部。前と同じなら描き直さない。</summary>
    readonly record struct StatusKey(
        Core? Core, int Status, int Speed, int MachineCode, bool Paused, int Disk, bool Printer, string? Audio,
        bool Muted, Exception? Saving, string? Notice, int InternalKB, string? Card, string? Pad, bool Sio);
    StatusKey statusKey;
    static string Bytes(int n) => n % 1024 == 0 ? $"{n / 1024}KB" : $"{n}B";
    // The bits of e500_disk_status (Ce140f::status in src/native/ce140f.h).
    // e500_disk_status のビット（src/native/ce140f.h の Ce140f::status）。
    const int DiskOnBit = 1, DiskReadOnlyBit = 2, DiskBusyBit = 4, DiskErrorBit = 8;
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
    void ToggleMute() {
        settings = settings with {
            Muted = !settings.Muted
        };
        audio.Muted = settings.Muted;
        SaveSettings();
    }
    bool closing;
    void SaveForExit() {
        ReleaseKeys();
        SavePersistent();
        if (view != WindowView.Normal)
            RememberView();
        settings.Save(Path.Combine(root, "state", "settings.json"));
    }
    // Windows ending the session may not wait for a question: what can be saved is saved, without one.
    // セッションの終わりは質問を待たないことがあるので、保存できるものを黙って保存する。
    void SaveAtEnd() {
        if (core is null || testing)
            return;
        try {
            SaveForExit();
        } catch (Exception) { }
    }
    async void OnClosing(object? sender, WindowClosingEventArgs e) {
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
    PadConfig padConfig = PadConfig.Defaults();
    PadDevice? padDevice;
    double padScanAt;
    /// <summary>機器の抜き差しのあとに探し直す時刻（秒。なければ 0）。</summary>
    double padRescanAt;
    Task<List<PadDevice>>? padScan;
    readonly HashSet<string> padPressed = [], padWanted = [];
    string PadConfigPath => Path.Combine(root, "state", "controller.json");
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
    void ReleasePad() {
        foreach (var by in input.Holding.Keys.Where(h => h.Binding is not null).ToArray())
            input.Unhold(by);
    }

    // --- The PC's keyboard -----------------------------------------------------------
    static readonly Dictionary<PcKey, string> Special = new() {
        [PcKey.Enter] = "ENTER", [PcKey.Back] = "BS", [PcKey.Delete] = "DEL", [PcKey.Insert] = "INS",
        [PcKey.Left] = "LEFT", [PcKey.Right] = "RIGHT", [PcKey.Up] = "UP", [PcKey.Down] = "DOWN",
        [PcKey.Escape] = "ON/BRK", [PcKey.F1] = "F1", [PcKey.F2] = "F2", [PcKey.F3] = "F3", [PcKey.F4] = "F4", [PcKey.F5] = "F5",
        [PcKey.F6] = "MENU", [PcKey.F7] = "BASIC", [PcKey.F8] = "2ndF"
    };
    readonly HashSet<PcKey> downKeys = [];
    PcKey lastDown;
    bool charRepeats;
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
            if (e.Key == PcKey.V)
                _ = PasteClipboard();
            else if (e.Key == PcKey.C)
                ShowText();
            else
                ShowDebugger();
            return;
        }
        if (Special.TryGetValue(e.Key, out string? name)) {
            e.Handled = true;
            if (!charRepeats) {
                int code = Keyboard.Codes[name];
                int modifier = ctrl ? Keyboard.Codes["CTRL"]
                    : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Keyboard.Codes["SHIFT"]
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
    void OnPcKeyUp(object? sender, KeyEventArgs e) {
        downKeys.Remove(e.Key);
        input.Unhold(new(e.Key));
    }
    void OnPcText(object? sender, TextInputEventArgs e) {
        if (e.Text is not { Length: > 0 } text)
            return;
        e.Handled = true;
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
    void Unsupported(string text) => Notify(L.T(
        $"未対応のPC文字: {text}（画面のSHIFTとポケコンのキーで入力してください）",
        $"Unsupported PC character: {text} (use the on-screen SHIFT and pocket computer keys)"));
    async Task PasteClipboard() {
        try {
            string? text = Clipboard is null ? null : await Clipboard.TryGetTextAsync();
            Notify(string.IsNullOrEmpty(text)
                ? L.T("クリップボードに文字列がありません。", "The clipboard has no text.")
                : input.Paste(text));
        } catch (Exception ex) { Notify(ex.Message); }
    }

    // --- The views -------------------------------------------------------------------
    const double MinZoom = 0.75, MaxZoom = 8;
    Size ViewSize(double zoom) {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var shownSize = surface.ShownSize;
        return new Size(
            Math.Ceiling(shownSize.Width * zoom) + surface.Border,
            Math.Ceiling(shownSize.Height * zoom) + surface.Border);
    }
    void CycleView() => SetView(view switch {
        WindowView.Normal => WindowView.Body,
        WindowView.Body => WindowView.Screen,
        _ => WindowView.Normal
    });
    /// <summary>ウィンドウの表示を変える。絵の大きさと、画面上の LCD の位置は変えず、ウィンドウがそれを囲む。</summary>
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
            d.Sync(surface.RealLcd, surface.Contrast, view, settings.LcdAfterimage, settings.LcdAfterimageReal);
        // Without or with its frame the window is a new one to the window manager, which may put it behind.
        Activate();
        surface.Focus();
    }
    // The window manager takes the frame off and moves the window in its own
    // time, so where the LCD came out is looked at again until it stays.
    /// <summary>枠のない表示の大きさにして、LCD を画面の元の位置に置く（ウィンドウの変更が落ち着くまで、何度か合わせ直す）。</summary>
    /// <param name="anchor">LCD の左上を置く画面の位置（null なら位置は変えない）</param>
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
    int settleNumber;
    readonly DispatcherTimer moved = new() { Interval = TimeSpan.FromMilliseconds(500) };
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
    void StartSizing(WindowEdge edge, PointerPressedEventArgs e) {
        var from = surface.PointToScreen(e.GetPosition(surface));
        var startSize = ClientSize;
        var startAt = Position;
        double scaling = RenderScaling;
        e.Pointer.Capture(surface);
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
    // real, afterimage off|smooth|real, open 窓, shot file, where, top, info, load file.
    // Used to look at the program on a machine with no hands at it.
    /// <summary>試験用：スクリプトを1行ずつ実行して終わる（スクリプトがなければ3秒後の絵を保存する）。</summary>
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
    /// <summary>スクリプトの open：名前の窓を開く（update は試験用の新しい版を見せる）。</summary>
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
    /// <summary>スクリプトの shot：「shot ファイル [窓] [xN]」で、メインか開いた窓の絵を PNG に保存する。</summary>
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
