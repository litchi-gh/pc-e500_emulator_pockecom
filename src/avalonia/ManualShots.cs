// SPDX-License-Identifier: GPL-2.0-or-later
// The Windows program's --manual-shots (src/desktop/ManualShots.cs), for this window: `PC-E500 --manual-shots <rom>
// <folder> [ja|en] [Light|Dark]` renders the pictures the HTML manual (app/manual) embeds, under the same names and in
// the same states. It runs in testing mode, so the user's own state files are never read or written. The pictures are
// of the window's inside: the system draws the frame, and no picture of the window has it.
// Windows 版の --manual-shots（src/desktop/ManualShots.cs）を、このウィンドウ用にしたもの。HTML のマニュアルの画像を、同じ名前・同じ状態で撮る。
// 試験の起動なので、利用者の状態のファイルは読みも書きもしない。絵はウィンドウの中だけ（枠はシステムが描くので写らない）。
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
namespace PokeCom;

/// <summary>HTML のマニュアル（app/manual）に載せる画像を、決まった状態で撮る。</summary>
internal static class ManualShots
{
    /// <summary>画像を撮る。終わったら manual-shots.txt に OK（失敗なら理由）を書き、メインウィンドウを閉じる。</summary>
    /// <remarks>
    /// 起動の引数 --manual-shots でメインウィンドウが呼ぶ。見本のファイルは一時フォルダに作り、終わったら消す。
    /// 途中でカレントフォルダを一時フォルダに替えるので、終わったら元に戻す。失敗したら終了コードを 1 にする。
    /// </remarks>
    /// <param name="form">試験の起動のメインウィンドウ（ROM を開いたもの。言語とテーマは起動の引数のもの）</param>
    /// <param name="output">画像を書くフォルダ</param>
    /// <param name="language">表示言語（ja か en。メインウィンドウが起動のときに選んでいる）</param>
    /// <returns>撮り終えてメインウィンドウを閉じると完了するタスク（例外は外に出さず、manual-shots.txt に書く）。</returns>
    internal static async Task Run(MainWindow form, string output, string language) {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string scratch = Path.Combine(Path.GetTempPath(), "pce500-manual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        string here = Directory.GetCurrentDirectory();
        try {
            await new Shots(form, output, language, scratch).TakeAll();
            File.WriteAllText(Path.Combine(output, "manual-shots.txt"), "OK\n");
        } catch (Exception ex) {
            File.WriteAllText(Path.Combine(output, "manual-shots.txt"), ex.ToString());
            Environment.ExitCode = 1;
        } finally {
            Directory.SetCurrentDirectory(here);
            try {
                Directory.Delete(scratch, true);
            } catch (Exception) {
            }
        }
        form.Close();
    }

    /// <summary>1回の撮影：メインウィンドウとそのコア、画像を書くフォルダ、一時フォルダ。</summary>
    /// <param name="form">試験の起動のメインウィンドウ。</param>
    /// <param name="output">画像を書くフォルダ（絶対パス）。</param>
    /// <param name="language">表示言語（ja か en。設定の絵に入れる）。</param>
    /// <param name="scratch">見本のファイルを置く一時フォルダ（絶対パス）。</param>
    sealed class Shots(MainWindow form, string output, string language, string scratch)
    {
        /// <summary>
        /// メインウィンドウのコア（キーを押し、CPU を動かす）。
        /// </summary>
        readonly Core core = form.TestCore;
        /// <summary>
        /// メインウィンドウの本体の絵（LCD の場所を切り抜くのに使う）。
        /// </summary>
        readonly PocketView surface = form.TestSurface;
        /// <summary>見本のファイルを置くフォルダ（一時フォルダの中。絵には app/drive-x と写る）。</summary>
        readonly string samples = Path.Combine("app", "drive-x");

        /// <summary>マニュアルの順に、すべての画像を撮る。</summary>
        /// <remarks>
        /// メインウィンドウを 1180×725 にしてから撮る。順番に意味がある（前の場面で入れたプログラムや状態を、次の場面が使う）。
        /// </remarks>
        /// <returns>撮り終えると完了するタスク。</returns>
        /// <exception cref="Exception">撮影の途中でコマンドが失敗したか、本体が止まったとき（<c>TestFailure</c> の内容）。</exception>
        internal async Task TakeAll() {
            form.Width = 1180;
            form.Height = 725;
            await Task.Delay(400);
            await FreshMachine();
            await BasicAndLooks();
            await ContextMenu();
            await Views();
            await UpdateNotice();
            await SettingsWindows();
            await Open(new TextWindow(core.ScreenText, _ => ""), "text-transfer");
            await DiskTrace();
            await Printer();
            await Serial();
            await Debugger();
            await MachineCodeArea();
            await Controller();
            await AllReset();
            if (form.TestFailure is string failure)
                throw new Exception("A command failed or the machine stopped while taking the pictures:\n" + failure);
        }

        /// <summary>
        /// 本体のキーを1回押して離す（押して 100000 サイクル、離して 100000 サイクル動かす）。
        /// </summary>
        /// <param name="key">キーの名前（<see cref="Keyboard.Codes"/> のもの。"BASIC"、"F1" など）。</param>
        void Key(string key) {
            int code = Keyboard.Codes[key];
            core.Key(code, true);
            core.Run(100000);
            core.Key(code, false);
            core.Run(100000);
        }
        /// <summary>
        /// メインウィンドウのお知らせを消して表示を更新し、300 ミリ秒待つ。
        /// </summary>
        /// <returns>待ち終えると完了するタスク。</returns>
        async Task Settle() {
            form.TestClearNotice();
            form.TestRefresh();
            // Half a second a frame at a time, as on screen: one draw after a long run shows the average of it.
            // 画面と同じく、0.5 秒を1コマずつ描く（長く動かしたあと1回だけ描くと、そのあいだの平均の濃さになる）。
            for (int i = 0; i < 30; i++) {
                core.Run(12800);
                form.TestRefresh();
            }
            await Task.Delay(300);
        }
        /// <summary>
        /// 400 ミリ秒待ってから、ウィンドウの中を PNG に撮る。
        /// </summary>
        /// <param name="window">撮るウィンドウ（ポップアップでもよい）。</param>
        /// <param name="name">画像の名前（拡張子なし。output の中に name.png で書く）。</param>
        /// <returns>書き終えると完了するタスク。</returns>
        async Task Take(TopLevel window, string name) {
            await Task.Delay(400);
            SmokeTest.Save(window, Path.Combine(output, name + ".png"));
        }
        // A part of a window, given in the coordinates of one of its controls.
        // ウィンドウの一部（その中のコントロールの座標で）。
        /// <summary>
        /// 400 ミリ秒待ってからウィンドウを撮り、その一部を切り抜いて PNG に書く（拡大・縮小はしない）。
        /// </summary>
        /// <param name="window">撮るウィンドウ。</param>
        /// <param name="within">area の座標の元にするコントロール。</param>
        /// <param name="area">切り抜く所（<paramref name="within"/> の座標、論理ピクセル）。ウィンドウからはみ出す所は除く。</param>
        /// <param name="name">画像の名前（拡張子なし）。</param>
        /// <returns>書き終えると完了するタスク。</returns>
        /// <exception cref="InvalidOperationException">切り抜く所がウィンドウの中にないとき。</exception>
        async Task Crop(Window window, Visual within, Rect area, string name) {
            await Task.Delay(400);
            using var whole = SmokeTest.Picture(window);
            double s = window.RenderScaling;
            // 論理ピクセルの長さを、画面のピクセルにする。
            int Pixels(double length) => (int)Math.Round(length * s);
            var at = within.TranslatePoint(area.TopLeft, window) ?? area.TopLeft;
            var part = new PixelRect(Pixels(at.X), Pixels(at.Y), Pixels(area.Width), Pixels(area.Height))
                .Intersect(new PixelRect(whole.PixelSize));
            if (part.Width <= 0 || part.Height <= 0)
                throw new InvalidOperationException($"{name}: the part is not in the window.");
            using var crop = new RenderTargetBitmap(part.Size, new Vector(96 * s, 96 * s));
            var from = new Rect(part.X, part.Y, part.Width, part.Height);
            var to = new Rect(0, 0, part.Width / s, part.Height / s);
            using (var g = crop.CreateDrawingContext())
            using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
                g.DrawImage(whole, from, to);
            crop.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        /// <summary>
        /// メインウィンドウの LCD の所だけを撮る。
        /// </summary>
        /// <param name="name">画像の名前（拡張子なし）。</param>
        /// <returns>書き終えると完了するタスク。</returns>
        Task Lcd(string name) => Crop(form, surface, surface.LcdArea, name);
        // A window made smaller to a width, for pictures shown side by side.
        // 横に並べる絵のために、幅を決めて小さくしたウィンドウ。
        /// <summary>
        /// 400 ミリ秒待ってからウィンドウを撮り、幅 width ピクセルに縮めて（縦横の比は保つ）PNG に書く。
        /// </summary>
        /// <param name="window">撮るウィンドウ。</param>
        /// <param name="width">画像の幅（ピクセル）。</param>
        /// <param name="name">画像の名前（拡張子なし）。</param>
        /// <returns>書き終えると完了するタスク。</returns>
        async Task Small(Window window, int width, string name) {
            await Task.Delay(400);
            using var whole = SmokeTest.Picture(window);
            int height = (int)Math.Round(whole.PixelSize.Height * (double)width / whole.PixelSize.Width);
            var size = new PixelSize(width, height);
            using var small = new RenderTargetBitmap(size);
            var from = new Rect(0, 0, whole.PixelSize.Width, whole.PixelSize.Height);
            var to = new Rect(0, 0, size.Width, size.Height);
            var smooth = new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality };
            using (var g = small.CreateDrawingContext())
            using (g.PushRenderOptions(smooth))
                g.DrawImage(whole, from, to);
            small.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        // A window of its own, shown over the main one, taken and closed.
        // 別のウィンドウを開いて撮り、閉じる。
        /// <summary>
        /// ウィンドウをメインウィンドウの上に開いて撮り（<see cref="Take"/>）、閉じる。
        /// </summary>
        /// <param name="window">撮るウィンドウ（まだ開いていないもの）。</param>
        /// <param name="name">画像の名前（拡張子なし）。</param>
        /// <returns>閉じると完了するタスク。</returns>
        async Task Open(Window window, string name) {
            window.Show(form);
            await Take(window, name);
            window.Close();
        }

        /// <summary>
        /// 初めて起動した本体：NEW CARD の画面、PF1 で初期化した画面、BASIC で 1+2 を計算した画面、メインウィンドウとツールバーを撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task FreshMachine() {
            form.TestAppearance("PC-E500");
            await Settle();
            // Fresh machine: the NEW CARD prompt, then PF1 and BASIC as the manual tells it.
            core.Run(2048000);
            await Settle();
            await Lcd("lcd-new-card");
            Key("F1");
            core.Run(2048000);
            await Settle();
            await Lcd("lcd-initialized");
            Key("BASIC");
            core.Run(1024000);
            await Settle();
            form.TestText("1+2");
            await Settle();
            await Lcd("lcd-run");
            await Take(form, "main-e500");
            // The toolbar alone: every row of buttons (it wraps to two).
            // ツールバーだけ（ボタンの行が2段に折り返す）。
            var bar = form.TestToolbarPanel;
            var barBottom = (bar.TranslatePoint(new Point(0, bar.Bounds.Height), form) ?? new Point()).Y;
            await Crop(form, form, new Rect(0, 0, form.ClientSize.Width, barBottom + 4), "toolbar");
        }
        /// <summary>
        /// BASIC のプログラムの入力（PRO）と実行（RUN）の画面、PC-E650 の外観、リアル表示の LCD を撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク（外観は PC-E500、リアル表示は切った状態に戻す）。</returns>
        async Task BasicAndLooks() {
            Key("BASIC");
            core.Run(1024000);
            await Settle();
            form.TestText("10 PRINT 123");
            await Settle();
            await Lcd("lcd-pro");
            Key("BASIC");
            core.Run(1024000);
            form.TestText("RUN");
            await Settle();
            await Lcd("lcd-program");
            form.TestAppearance("PC-E650");
            await Settle();
            await Take(form, "main-e650");
            form.TestAppearance("PC-E500");
            form.TestDotLines(true);
            await Settle();
            await Lcd("lcd-dot-lines");
            form.TestDotLines(false);
            await Settle();
        }
        /// <summary>
        /// 本体の右クリックのメニューを開いて撮り、閉じる。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        /// <exception cref="InvalidOperationException">メニューがポップアップとして開かなかったとき。</exception>
        async Task ContextMenu() {
            // The right-click menu, opened over the case: a window of its own (a popup).
            // 右クリックのメニュー（本体の上に開く）。メインウィンドウとは別のウィンドウ（ポップアップ）になる。
            var menu = form.TestOpenMenu();
            await Task.Delay(300);
            if (TopLevel.GetTopLevel(menu) is not { } popup || popup == form)
                throw new InvalidOperationException("The right-click menu did not open in a popup.");
            await Take(popup, "context-menu");
            menu.Close();
            await Task.Delay(200);
        }
        /// <summary>
        /// 「画面」ウィンドウ、本体だけの表示、すべての外観の本体だけの絵（幅 760 に縮める）、画面だけの表示を撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク（外観は PC-E500、表示は通常に戻す）。</returns>
        async Task Views() {
            // The display window, and the window with only the case, then only the screen, left.
            var display = new DisplayWindow();
            display.Sync(false, LcdGlass.DefaultContrast, WindowView.Normal, true, false, 0);
            await Open(display, "display");
            // A new view takes the window manager a while (MainWindow.Settle).
            // 表示を変えたら、ウィンドウが落ち着くまで待つ。
            form.TestSetView(WindowView.Body);
            await Task.Delay(1000);
            await Settle();
            await Take(form, "window-body");
            // Every appearance, the case alone: case-pc-e500.png and so on (PC-E500BL(PJ) is case-pc-e500bl.png).
            // すべての外観の本体だけの絵（case-pc-e500.png など。PC-E500BL(PJ) は case-pc-e500bl.png）。
            foreach (string model in HardwareSettings.Appearances) {
                form.TestAppearance(model);
                await Task.Delay(1000);
                await Settle();
                await Small(form, 760, "case-" + model.Replace("(PJ)", "").ToLowerInvariant());
            }
            form.TestAppearance("PC-E500");
            await Task.Delay(1000);
            await Settle();
            form.TestSetView(WindowView.Screen);
            await Task.Delay(1000);
            await Settle();
            await Take(form, "window-screen");
            form.TestSetView(WindowView.Normal);
            await Task.Delay(600);
            await Settle();
        }
        /// <summary>
        /// 新しいバージョンのお知らせ（今のバージョンの次のバージョン、インストーラーで更新する形）を撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task UpdateNotice() {
            // The new-version notice, for a release one past this one, as most see it: the installed copy, with Install.
            // 新しいバージョンのお知らせ（今のバージョンの次のバージョン）。多くの人が見るインストール版の形（「インストール」あり）。
            var next = new Version(UpdateCheck.Current.Major, UpdateCheck.Current.Minor, UpdateCheck.Current.Build + 1);
            var sample = new Release(
                next,
                "v" + next,
                "PC-E500 Emulator " + next,
                UpdateCheck.Releases,
                L.T("## 変更点\r\n- （リリースの本文がここに表示されます）", "## Changes\r\n- (the release notes show here)"));
            await Open(new UpdateWindow(sample, UpdateWay.Installer), "update");
        }
        /// <summary>
        /// 設定ウィンドウ（64KB の RAM カードと CE-140F を入れたもの）と、RAM カードの容量を聞くウィンドウを撮る。
        /// </summary>
        /// <remarks>
        /// ここでカレントフォルダを一時フォルダに替える（<see cref="Run"/> が最後に戻す）。
        /// </remarks>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task SettingsWindows() {
            // Settings with a card in the slot, and the create-card prompt. The files are shown by
            // relative app/ram and app/drive-x paths, in a scratch folder: no path of this PC in the pictures.
            // カードを入れた設定と、カードを作るときの質問。ファイルは一時フォルダの中の app/ram・app/drive-x として見せる（この PC のパスを写さない）。
            Directory.SetCurrentDirectory(scratch);
            string cardFolder = Path.Combine(scratch, "app", "ram");
            Directory.CreateDirectory(cardFolder);
            Directory.CreateDirectory(samples);
            string card = Path.Combine("app", "ram", "card-64KB.ram");
            Core.CreateCardImage(card, 64);
            var shown = new HardwareSettings(
                InternalKB: 32,
                CardPath: card,
                DiskEnabled: true,
                DiskReadOnly: false,
                DiskFolder: samples,
                Muted: false,
                Volume: 50,
                LcdDotLines: false,
                Appearance: HardwareSettings.Auto,
                Language: language);
            await Open(new SettingsWindow(shown, core.StandardRamKB, cardFolder), "settings");
            await Open(SettingsWindow.SizeWindow(_ => { }), "card-size");
        }
        /// <summary>
        /// CE-140F に見本の TEST.BAS を置いて FILES "X:" を実行し、その通信の記録のウィンドウを撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク（ドライブは外し、ON/BRK を押す）。</returns>
        async Task DiskTrace() {
            // A real FILES exchange in the trace, against a scratch folder, shown as app\drive-x.
            string diskFolder = Path.Combine(scratch, "drive-x");
            Directory.CreateDirectory(diskFolder);
            byte[] program = [0xff, 0x10, 0x0d, 0x00, 0x0a, 0x00, 0x03, 0x91, 0x20, 0x31, 0x32, 0x33, 0x0d, 0xff];
            File.WriteAllBytes(Path.Combine(diskFolder, "TEST.BAS"), program);
            core.MountDisk(diskFolder, false);
            form.TestText("FILES \"X:\"");
            for (int i = 0; i < 4; i++)
                core.Run(10240000);
            await Settle();
            await Open(new DiskWindow(() => core, () => samples), "disk-trace");
            core.MountDisk(null, false);
            Key("ON/BRK");
            core.Run(1024000);
        }
        /// <summary>
        /// LPRINT と LLIST で印字した CE-126P のウィンドウを撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task Printer() {
            // The CE-126P's paper: a line, the program listed, a number.
            form.TestText("LPRINT \"PC-E500 + CE-126P\"");
            form.TestText("LLIST");
            form.TestText("LPRINT 1/3");
            await Settle();
            var printer = (PrinterWindow)form.TestWindow("printer");
            await Task.Delay(300);
            printer.TestRender();
            await Take(printer, "printer");
            printer.Close();
        }
        /// <summary>
        /// PC をつなぎ、PRINT #1 で2行送った「15ピン通信」のウィンドウを撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク（PC は外し、受け取ったものは消す）。</returns>
        async Task Serial() {
            // The 15-pin serial port: a PC plugged in, and what PRINT #1 sent to it.
            // 15 ピンのシリアル：PC をつなぎ、PRINT #1 で送ったもの。
            form.TestSio(true);
            form.TestText("OPEN \"COM:\":PRINT #1,\"HELLO, PC\":PRINT #1,\"SERIAL 1200 BPS\":CLOSE");
            form.TestRunCycles(768000);
            await Settle();
            var serial = (SioWindow)form.TestWindow("sio");
            await Task.Delay(300);
            serial.TestRefresh();
            await Take(serial, "serial");
            serial.Close();
            form.TestSio(false);
            form.TestSioReceived.Clear();
        }
        /// <summary>
        /// デバッグウィンドウ、区画の境目のメモリ表示（RAM と ROM、空のカードの差し込み口と内蔵 RAM の写し）、
        /// BIN の読込・保存のウィンドウを撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task Debugger() {
            int ramTop = 0xc0000 - core.InternalKB * 1024;
            var debugger = (DebugWindow)form.TestWindow("debug");
            await Task.Delay(500);
            debugger.Memory.Jump(ramTop + 0x10);
            debugger.Render();
            await Take(debugger, "debugger");
            // Region colours at two boundaries: RAM into ROM, and the empty card
            // slot into the internal RAM mirror.
            // at へ飛び、メモリ表示の上から 8 行を切り抜いて撮る。
            async Task Regions(int at, string name) {
                debugger.Memory.Jump(at);
                debugger.Render();
                var memory = debugger.Memory;
                await Crop(debugger, memory, new Rect(0, 0, memory.Bounds.Width, memory.LineHeight * 8 + 4), name);
            }
            await Regions(0xbffc0, "debugger-ram-rom");
            await Regions(0x7ffc0, "debugger-slot-mirror");
            // Sample files sit in a folder the reader can picture, only for the shot.
            string savem = Path.Combine(samples, "PROGRAM.BIN"), dump = Path.Combine(samples, "MEMORY.BIN");
            File.WriteAllBytes(savem, BinaryTransfer.Save(core, ramTop, 0x100, true));
            {
                var load = new BinWindow(() => core, false, ramTop);
                load.Show(form);
                load.TestSet(savem, ramTop.ToString("X5"), true);
                await Take(load, "bin-load");
                load.Close();
            }
            {
                var save = new BinWindow(() => core, true, ramTop);
                save.Show(form);
                save.TestSet(dump, ramTop.ToString("X5"), true, "100");
                await Take(save, "bin-save");
                save.Close();
            }
            debugger.Close();
        }
        /// <summary>
        /// 機械語エリアのウィンドウを、大きさを 1000h にした状態で撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task MachineCodeArea() {
            // The machine-code area window, with a size set so the map shows the change.
            var window = new MachineCodeWindow(RamLayout.Internal(core), 0, 0x6000);
            window.Show(form);
            window.TestSet(0x1000);
            await Take(window, "machine-code");
            window.Close();
        }
        /// <summary>
        /// コントローラーのウィンドウを、作り物の Xbox コントローラーで A を押した状態で撮る。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task Controller() {
            // The controller window: an Xbox pad drawn as if plugged in, with A held,
            // so the picture, the pressed line and the table's row all light.
            var pad = (PadWindow)form.TestWindow("controller");
            await Task.Delay(300);
            pad.TestShow(new PadDevice("xinput:0", L.T("Xbox コントローラー", "Xbox controller"), PadKind.XInput, 0));
            pad.TestPress(new PadAxes(), "A");
            await Take(pad, "controller");
            pad.Close();
        }
        /// <summary>
        /// オールリセットの確認の画面を撮り、N で答えて終える。
        /// </summary>
        /// <returns>撮り終えると完了するタスク。</returns>
        async Task AllReset() {
            form.TestAllReset();
            await Settle();
            await Lcd("lcd-all-reset");
            Key("N");
            core.Run(4096000);
            await Settle();
        }
    }
}
