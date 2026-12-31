// SPDX-License-Identifier: GPL-2.0-or-later
// The Windows program's --smoke-test (src/desktop/SmokeTest.cs), for this window: the same checks wherever the
// behaviour is still there, driven through MainWindow.Test.cs. The machine runs only when the test runs it.
// Windows 版の --smoke-test（src/desktop/SmokeTest.cs）を、このウィンドウ用にしたもの。Windows 版の動作が残っている所は、
// 同じ確認を MainWindow.Test.cs を通して行う。本体は試験が動かしたときだけ動く。
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PcKey = Avalonia.Input.Key;
using KeyModifiers = Avalonia.Input.KeyModifiers;
using WindowEdge = Avalonia.Controls.WindowEdge;
namespace PokeCom;

/// <summary>
/// 自動テスト（PC-E500 --smoke-test ROM 出力先）。実際のウィンドウと ROM を動かして、
/// 起動・BASIC・キー入力・状態保存・RAM・周辺機器・各ウィンドウ・描画を確かめ、
/// 結果を出力先の smoke-result.txt に書く。失敗したら例外のメッセージを書いて終了コード 1。
/// </summary>
internal static class SmokeTest
{
    /// <summary>ウィンドウの絵（見えている大きさ、画面の実際のピクセル）。</summary>
    /// <remarks>
    /// 大きさはクライアント領域 × <see cref="TopLevel.RenderScaling"/>（1 ピクセル以上）。
    /// <see cref="ManualShots"/> の画面写真もこれを使う。UI のスレッドから呼ぶ。
    /// </remarks>
    /// <param name="w">描くウィンドウ。</param>
    /// <returns>描いた絵。呼んだ側が Dispose する。</returns>
    internal static RenderTargetBitmap Picture(TopLevel w) {
        int width = Math.Max(1, (int)(w.ClientSize.Width * w.RenderScaling));
        int height = Math.Max(1, (int)(w.ClientSize.Height * w.RenderScaling));
        var size = new PixelSize(width, height);
        var bitmap = new RenderTargetBitmap(size, new Vector(96 * w.RenderScaling, 96 * w.RenderScaling));
        bitmap.Render(w);
        return bitmap;
    }
    /// <summary>ウィンドウの絵を PNG で書く。</summary>
    /// <param name="w">描くウィンドウ。</param>
    /// <param name="path">書く PNG のパス（あれば上書きする）。</param>
    internal static void Save(TopLevel w, string path) {
        using var b = Picture(w);
        b.Save(path, PngBitmapEncoderOptions.Default);
    }
    /// <summary>絵の画素（BGRA、1行 Width×4 バイト）。</summary>
    /// <param name="b">読む絵。</param>
    /// <returns>上の行から順に並べた画素（Width×Height×4 バイト）。</returns>
    static byte[] Bytes(Bitmap b) {
        int stride = b.PixelSize.Width * 4;
        var bytes = new byte[stride * b.PixelSize.Height];
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try {
            b.CopyPixels(new PixelRect(b.PixelSize), pin.AddrOfPinnedObject(), bytes.Length, stride);
        } finally { pin.Free(); }
        return bytes;
    }
    /// <summary>ウィンドウの絵の明るさ（R+G+B）を、コントロール c の座標の点で読む関数を作る。</summary>
    /// <remarks>絵は呼んだときに 1 回だけ撮る。後でウィンドウが変わっても、返した関数の答えは変わらない。</remarks>
    /// <param name="w">絵を撮るウィンドウ。</param>
    /// <param name="c">座標の基準にするコントロール（<paramref name="w"/> の中にあるもの）。</param>
    /// <returns>
    /// <paramref name="c"/> の座標（論理単位）x・y を受け取り、その点の R+G+B（<c>0</c>〜<c>765</c>）を返す関数。
    /// 絵の外の点は端の画素で読む。
    /// </returns>
    static Func<double, double, int> Lights(Window w, Control c) {
        using var picture = Picture(w);
        var bytes = Bytes(picture);
        int width = picture.PixelSize.Width, height = picture.PixelSize.Height;
        double s = w.RenderScaling;
        return (x, y) => {
            var at = c.TranslatePoint(new Point(x, y), w) ?? new Point(x, y);
            int px = Math.Clamp((int)(at.X * s), 0, width - 1), py = Math.Clamp((int)(at.Y * s), 0, height - 1);
            int i = (py * width + px) * 4;
            return bytes[i] + bytes[i + 1] + bytes[i + 2];
        };
    }
    /// <summary>RAM の容量 kb と同じ大きさの、容量ごとに違う試験用のバイト列（i×17＋kb の下位 8 ビット）。</summary>
    /// <param name="kb">RAM の容量（KB）。</param>
    /// <returns><paramref name="kb"/>×1024 バイトのバイト列。</returns>
    static byte[] RamPattern(int kb) => Enumerable.Range(0, kb * 1024).Select(i => (byte)(i * 17 + kb)).ToArray();
    /// <summary>ウィンドウの中の文字（TextBlock の文字とボタンの文字）。</summary>
    /// <param name="w">調べるウィンドウ。</param>
    /// <returns>論理ツリーの順の文字。文字のないもの（null）は除く。</returns>
    static IEnumerable<string> Texts(Window w) =>
        w.GetLogicalDescendants()
            .Select(c => c switch {
                TextBlock t => t.Text,
                Button { Content: string s } => s,
                _ => null
            })
            .OfType<string>();
    /// <summary>ウィンドウの中のボタンの文字。</summary>
    /// <param name="w">調べるウィンドウ。</param>
    /// <returns>中身が文字列のボタンの文字（論理ツリーの順）。</returns>
    static IEnumerable<string> Buttons(Window w) =>
        w.GetLogicalDescendants().OfType<Button>().Select(b => b.Content as string).OfType<string>();

    /// <summary>テストを実行する。終わったらメインウィンドウを閉じる。</summary>
    /// <remarks>
    /// <c>--smoke-test ROM 出力先</c> で起動したとき、<see cref="MainWindow"/> が ROM を開いた後に呼ぶ。UI のスレッドで動き、
    /// 本体はタイマーではなくこの中から動かす。通れば出力先の smoke-result.txt に「PASS: ...」を、
    /// 失敗すれば例外の内容を書き、<see cref="Environment.ExitCode"/> を <c>1</c> にする。例外は外に投げない。
    /// 途中の画面の PNG・状態ファイル・設定ファイルも出力先に書く。利用者の自動保存は作らず、上書きもしない。
    /// </remarks>
    /// <param name="form">試験の起動のメインウィンドウ（ROM を開いたもの）</param>
    /// <param name="output">結果と画像を書くフォルダ</param>
    /// <returns>テストが終わり、メインウィンドウを閉じたら完了するタスク。</returns>
    internal static async Task Run(MainWindow form, string output) {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        try {
            form.Width = 1180;
            form.Height = 725;
            await Task.Delay(400);
            var core = form.TestCore;
            string rom = core.RomPath;
            byte[] loadedRom = File.ReadAllBytes(rom);
            string expectedRomVersion = $"{loadedRom[^16]}.{loadedRom[^15]}";
            form.TestRefresh();
            if (core.RomVersion != expectedRomVersion
                || !form.TestStatus.Contains("ROM Ver." + expectedRomVersion, StringComparison.Ordinal))
                throw new Exception("ROM trailer version was not shown in the bottom status line");
            var steps = new Steps(form, core, output);
            // Steps の入力と確認を、短い名前で呼ぶための別名。
            void Key(string key) => steps.Key(key);
            void Type(string text) => steps.Type(text);
            void Type2(string text) => steps.Type2(text);
            void ExpectThree() => steps.ExpectThree();
            void Shot(TopLevel w, string name) => steps.Shot(w, name);
            Key("F1");
            core.Run(1024000);
            Key("BASIC");
            core.Run(1024000);
            Type("1+2");
            form.TestRefresh();
            await Task.Delay(100);
            ExpectThree();
            Shot(form, "desktop.png");
            form.TestDotLines(true);
            await Task.Delay(50);
            if (!form.TestSurface.RealLcd || !form.TestSettings.LcdDotLines)
                throw new Exception("The real LCD did not reach the settings");
            Shot(form, "desktop-dot-lines.png");
            form.TestDotLines(false);
            // The title names the running version.
            if (!(form.Title ?? "").Contains("v" + UpdateCheck.Current, StringComparison.Ordinal)
                || form.Title != MainWindow.TitleOf(form.TestShown))
                throw new Exception("The window title lacks the version: " + form.Title);
            await steps.WindowViews();
            Key("ON/BRK");
            core.Run(1024000);
            Type("1+2");
            core.Save(Path.Combine(output, "roundtrip.e500state"));
            byte[] expected = core.Pixels.ToArray();
            Key("BASIC");
            core.Run(1024000);
            if ((Native.e500_symbols(core.Handle, 0) & 4) == 0)
                throw new Exception("PRO mode not selected");
            Type("10 PRINT 123");
            Key("BASIC");
            core.Run(1024000);
            Type("RUN");
            core.Refresh();
            if (core.Pixels.SequenceEqual(expected))
                throw new Exception("Program output did not change LCD");
            core.Save(Path.Combine(output, "program.e500state"));
            ExpectThree();
            form.TestRefresh();
            await Task.Delay(50);
            Shot(form, "basic-program.png");
            core.Load(Path.Combine(output, "roundtrip.e500state"));
            if (!core.Pixels.SequenceEqual(expected))
                throw new Exception("State roundtrip LCD mismatch");
            // A file from a newer build is refused as that, not as a broken one.
            {
                string json = File.ReadAllText(Path.Combine(output, "roundtrip.e500state"));
                if (!json.Contains("\"Version\":4", StringComparison.Ordinal))
                    throw new Exception("State file version is not 4: " + json[..Math.Min(40, json.Length)]);
                string newer = Path.Combine(output, "newer.e500state");
                File.WriteAllText(newer, json.Replace("\"Version\":4", "\"Version\":5", StringComparison.Ordinal));
                try {
                    core.Load(newer);
                    throw new Exception("A newer state file was loaded");
                } catch (InvalidDataException ex)
                    when (ex.Message.Contains(L.T("新しいバージョン", "newer version"), StringComparison.Ordinal)) {
                }
            }
            if (!form.TestPaste("2+3\r\n").Contains("4文字"))
                throw new Exception("Clipboard-style paste queue failed");
            if (!core.ScreenText().Contains('5'))
                throw new Exception("Pasted calculation did not reach LCD");
            Type("PRINT \"HELLO\"");
            form.TestRefresh();
            if (!core.ScreenText().Contains("HELLO"))
                throw new Exception("LCD text decoder did not recognize ROM font");
            // Every shifted character has to survive whichever phase of the 64 Hz key
            // scan it lands on, typed one at a time and pasted in one run.
            string shifted = "ABC\"DEF:GHI?JKL@MNO!PQR#STU$VWX%YZ&";
            // ON/BRK の後に send で shifted を入力し、SHIFT の付く文字まで欠けずに画面に出たか確かめる
            // （how は失敗のメッセージに入れる入力のしかた：typed・pasted）。
            void ExpectShifted(Action send, string how) {
                Key("ON/BRK");
                core.Run(1024000);
                send();
                // The line wraps at 40 columns, so join the rows before looking.
                string screen = core.ScreenText().Replace(Environment.NewLine, "");
                if (!screen.Contains(shifted, StringComparison.Ordinal))
                    throw new Exception(
                        $"Shifted keys lost their SHIFT ({how}): want [{shifted}] "
                            + $"got [{screen.Replace(Environment.NewLine, " / ")}]");
            }
            ExpectShifted(() => Type2(shifted), "typed");
            // The PC's Shift on its own holds the machine's SHIFT (a game's button), but a
            // character typed with it is the character: Shift+Q is Q, not the machine's SHIFT+Q (!).
            ExpectShifted(() => form.TestTypeWithShift(shifted), "typed with Shift held");
            await steps.ShiftAsButton();
            ExpectShifted(() => form.TestPaste(shifted), "pasted");
            // The keycaps' ¥ and ¦ type 5Ch and 7Ch, read back as \ and |.
            Key("ON/BRK");
            core.Run(1024000);
            form.TestPaste("¥¦\\|`");
            if (!core.ScreenText().Contains("\\|\\|`", StringComparison.Ordinal))
                throw new Exception("¥ and ¦ did not type 5Ch and 7Ch, or SHIFT+M not `: " + core.ScreenText());
            // "Load program": a BASIC text through the CE-140F, under a name the drive takes;
            // a BIN with the SAVE M header straight into memory; a bare BIN refused.
            await steps.LoadPrograms();
            // With the auto power off held off, the machine left alone for longer than
            // its ten minutes stays on; with it on (the default), it switches itself off.
            steps.AutoPowerOff();
            // The status bar: the state, then the machine's parts in fields; the state
            // pauses and resumes, the CE-140F and CE-126P fields open their windows,
            // and the bar is gone with the window's frame.
            await steps.StatusBar();
            // The machine-code area: sized through the ROM's own routine, back at the
            // BASIC prompt afterwards, shown in the status bar, given back with 0,
            // and a size larger than the free RAM refused.
            await steps.ReserveMachineCode();
            // The afterimage: a dot that goes off fades over a few frames, then is off.
            // Nothing is awaited in here, so no frame of the window's own comes in between.
            // ここでは待たない（ウィンドウ自身の描画が途中に入らないように）。
            steps.Afterimage();
            // Text a face has no ink for outlines to nothing, which cannot be stretched
            // to a span; it is drawn as plain text instead of an endless scale.
            using (var blank = new RenderTargetBitmap(new PixelSize(40, 20)))
            using (var g = blank.CreateDrawingContext())
                Paint.Lettering(g, "​", 2, 30, 5, 12, Colors.Black);
            // ÷ and × carry their BASIC characters as data, drawn small beside them.
            foreach (var (id, label, minor) in new[] { ("/", "÷", "/"), ("*", "×", "*") }) {
                var key = form.TestSurface.Keys.Single(k => k.Id == id);
                if (key.Label != label || key.Minor != minor)
                    throw new Exception($"Key {id} reads {key.Label} {key.Minor}");
            }
            Key("ON/BRK");
            core.Run(1024000);
            // A held key has to keep repeating - it is how a line gets rubbed out or a
            // cursor driven across one - but it must never run ahead of the machine.
            // Windows repeats 31 times a second and a keystroke costs the machine
            // 55 ms, so queueing every repeat used to build a backlog that grew for as
            // long as the key was down: two seconds of a held letter left 1.4 s of
            // typing and clicking still to come out after the key was released.
            const int TickCycles = 6144, TicksPerRepeat = 4;   // 8 ms ticks, 31 Hz repeat
            int worst = 0, typed = 0;
            // 画面の文字を行をつないで 1 行にし、末尾のカーソル（_）を除いたもの。
            string Joined() => core.ScreenText().Replace(Environment.NewLine, "").TrimEnd('_');
            // ms ミリ秒のあいだ 8 ミリ秒（TickCycles サイクル）ずつ進め、4 回に 1 回 repeat を呼び、最後に release を呼んで
            // さらに 40 回進める。待ち行列の遅れの最大（ミリ秒）を worst に、離したときの文字数を typed に入れる。
            void HoldFor(int ms, Action repeat, Action release) {
                int ticks = ms / 8;
                for (int t = 0; t < ticks + 40; t++) {
                    if (t < ticks && t % TicksPerRepeat == 0)
                        repeat();
                    if (t == ticks)
                        release();
                    form.TestRunCycles(TickCycles);
                    worst = Math.Max(worst, form.TestBacklogCycles / 768);
                    if (t == ticks)
                        typed = Joined().Length;
                }
            }
            Key("ON/BRK");
            core.Run(1024000);
            // A held PC key holds the machine's key, and the system's repeats change
            // nothing: the ROM itself decides what repeats. A letter does not (one A
            // for two seconds held, as on the machine); LEFT does, driven by the ROM
            // alone from one press, which is how a held key is told from taps.
            HoldFor(2000, () => form.TestRepeat(MainWindow.TestKey, 'A'), () => form.TestRelease(MainWindow.TestKey));
            int letters = Joined().Length - Joined().TrimEnd('A').Length;
            if (letters != 1)
                throw new Exception($"A held for 2 s typed {letters} letters; the machine's own keys type one");
            Key("ON/BRK");
            core.Run(1024000);
            Type2("ABCDEFGH");
            bool pressed = false;
            HoldFor(
                2000,
                () => {
                    if (!pressed) {
                        form.TestRepeatKey(PcKey.Left);
                        pressed = true;
                    }
                },
                () => form.TestRelease(PcKey.Left));
            Type2("Z");
            // The cell the cursor sits on reads back as neither letter, so check the
            // two ends: Z landed where A was, and CDEFGH never moved.
            string tail = Joined().Length >= 8 ? Joined()[^8..] : Joined();
            if (tail.Length != 8 || tail[0] != 'Z' || tail[2..] != "CDEFGH")
                throw new Exception($"LEFT held for 2 s did not repeat to the start of the line: [{Joined()}]");
            // The allowance is one keystroke in the machine's hand plus one queued
            // behind it: 18000+42000 cycles, or 78 ms. What matters is that it is a
            // constant - the old queue passed 1400 ms by the end of the same hold.
            if (worst > 90)
                throw new Exception(
                    $"Held keys queued {worst} ms of backlog; the cap is one keystroke behind one in hand (78 ms)");
            Key("ON/BRK");
            core.Run(1024000);
            // A controller button holds its key as a PC key does, read again on every
            // tick without pressing it again. The D-pad and the stick on one key hold
            // it once: letting go of one leaves it down until the other is up too.
            var pads = PadConfig.Defaults();
            foreach (var preset in pads.Presets)
                foreach (var (control, binding) in preset.Map)
                    if (!PadConfig.Parse(binding, out _, out _))
                        throw new Exception($"Preset {preset.Name} binds {control} to an unknown key {binding}");
            if (!PadConfig.Parse("SHIFT+A", out int padCode, out int padModifier)
                || padCode != Keyboard.Codes["A"]
                || padModifier != Keyboard.Codes["SHIFT"])
                throw new Exception("SHIFT+A did not parse to A with SHIFT");
            if (pads.Current.Map["Up"] != "8")
                throw new Exception("The default preset is not the number keys 2/4/6/8");
            // The hold is checked on LEFT, which repeats: the cursor-key preset.
            pads.Active = pads.Presets[1].Name;
            form.TestSetPadConfig(pads);
            Type2("ABCDEFGH");
            int padTicks = 0;
            HoldFor(
                2000,
                () => {
                    form.TestPad(padTicks++ < 30 ? ["Left", "LStickLeft"] : ["LStickLeft"]);
                    if (form.TestPadHeld != 1)
                        throw new Exception(
                            $"The D-pad and the stick on LEFT held {form.TestPadHeld} keys; one was expected");
                },
                () => form.TestPad());
            if (form.TestPadHeld != 0)
                throw new Exception("A controller key stayed held after every button was let go");
            Type2("Z");
            tail = Joined().Length >= 8 ? Joined()[^8..] : Joined();
            if (tail.Length != 8 || tail[0] != 'Z' || tail[2..] != "CDEFGH")
                throw new Exception(
                    $"LEFT held on the controller for 2 s did not repeat to the start of the line: [{Joined()}]");
            Key("ON/BRK");
            core.Run(1024000);
            // Settings read back: a broken binding and a second preset of one name are dropped.
            var stored = System.Text.Json.JsonSerializer.Deserialize<PadConfig>(pads.Json)!.Repair();
            if (stored.Presets.Count != pads.Presets.Count || stored.Current.Map.Count != pads.Current.Map.Count)
                throw new Exception("The controller settings did not read back as written");
            var badPads = new PadConfig {
                Active = "none",
                Presets = [new() { Name = "P", Map = new() { ["A"] = "NOKEY", ["B"] = "ENTER" } }, new() { Name = "P" }]
            }.Repair();
            if (badPads.Presets.Count != 1 || badPads.Active != "P" || badPads.Current.Map.Count != 1)
                throw new Exception("Repair kept a broken binding or a second preset of one name");
            // The presets that come with the emulator are named in the language shown, whatever language the file
            // was written in; one the user has already given that name keeps it, and the built-in one keeps its own.
            steps.PresetNames();
            // The window lists the controls a DirectInput pad has, lights a pressed one and stores a binding.
            // What this PC has plugged in, written down only (the tests pass with none).
            var padLines = new List<string>();
            var padNow = new HashSet<string>();
            var scanClock = System.Diagnostics.Stopwatch.StartNew();
            var scanned = GamePad.Scan();
            padLines.Add($"scan {scanClock.ElapsedMilliseconds} ms");
            foreach (var d in scanned)
                padLines.Add(
                    $"{d.Id}\t{d.Name}\tbuttons={d.Buttons} pov={d.Pov}\tread={GamePad.Read(d, padNow)} "
                        + $"pressed=[{string.Join(",", padNow)}]\tcontrols={string.Join(",", GamePad.Controls(d))}");
            File.WriteAllLines(Path.Combine(output, "controllers.txt"), padLines.Count > 0 ? padLines : ["(none)"]);
            // Timings of what runs on the window's thread, written down with the scan.
            var padTime = System.Diagnostics.Stopwatch.StartNew();
            var padWindow = (PadWindow)form.TestWindow("controller");
            padLines.Add($"open window {padTime.ElapsedMilliseconds} ms");
            await Task.Delay(300);
            if (scanned.Count > 0) {
                padTime.Restart();
                padWindow.TestShow(scanned[0]);
                padLines.Add($"show {scanned[0].Id} rows {padTime.ElapsedMilliseconds} ms");
                padTime.Restart();
                padWindow.TestShow(null);
                padLines.Add($"show Xbox rows {padTime.ElapsedMilliseconds} ms");
                padTime.Restart();
                for (int i = 0; i < 100; i++)
                    GamePad.Read(scanned[0], padNow, new PadAxes());
                padLines.Add($"read x100 {padTime.ElapsedMilliseconds} ms");
            }
            File.WriteAllLines(Path.Combine(output, "controllers.txt"), padLines);
            try {
                var testPad = new PadDevice(
                    "joy:1234:5678",
                    "Test pad",
                    PadKind.DirectInput,
                    15,
                    Buttons: 4,
                    Pov: true,
                    Axes: [(0, 65535), (0, 65535), null, (0, 65535), null, null]);
                padWindow.TestShow(testPad);
                // Every control the pad has is somewhere in the picture, and nothing it has not.
                var drawn = padWindow.TestView.TestDrawn.ToHashSet();
                if (!drawn.SetEquals(GamePad.Controls(testPad)))
                    throw new Exception(
                        $"The controller picture for a DirectInput pad drew [{string.Join(",", drawn)}], "
                            + "not its controls");
                // ELECOM numbers the face buttons X, Y, A, B: 1 left, 2 top, 3 bottom, 4 right.
                var elecomPad = new PadDevice("joy:056E:2010", "ELECOM", PadKind.DirectInput, 0, Buttons: 13);
                var elecom = PadConfig.Defaults().LayoutFor(elecomPad);
                if (elecom["Left"] != 1
                    || elecom["Top"] != 2
                    || elecom["Bottom"] != 3
                    || elecom["Right"] != 4
                    || elecom["LB"] != 5)
                    throw new Exception("The ELECOM face-button places are not X Y A B");
                // Matching places: asked top, right, bottom, left, then the rest (skipped here).
                padWindow.TestLearn([2, 4, 3, 1, .. Enumerable.Repeat(0, PadLayout.Positions.Length - 4)]);
                var learned = padWindow.TestConfig.Layouts.GetValueOrDefault("1234:5678");
                if (padWindow.TestLearning
                    || learned is null
                    || learned["Top"] != 2
                    || learned["Right"] != 4
                    || learned["Bottom"] != 3
                    || learned["Left"] != 1
                    || learned.Count != 4)
                    throw new Exception(
                        $"Matching button places kept [{(learned is null ? "nothing" : string.Join(",", learned))}]");
                if (padWindow.TestView.TestLabelAt("Top") != "2" || padWindow.TestView.TestLabelAt("Right") != "4")
                    throw new Exception("The picture did not move the numbers to the matched places");
                if (!padWindow.TestView.TestDrawn.ToHashSet().SetEquals(GamePad.Controls(testPad)))
                    throw new Exception("After matching, the picture lost or doubled a button");
                string[] padRows = padWindow.TestRows;
                foreach (var want in new[] { "Up", "LStickLeft", "AxisR-", "Button4" })
                    if (!padRows.Contains(want))
                        throw new Exception(
                            $"The controller window did not list {want} for a DirectInput pad: "
                                + string.Join(",", padRows));
                if (padRows.Contains("A") || padRows.Contains("Button5") || padRows.Contains("AxisZ+"))
                    throw new Exception("The controller window listed a control the pad has not");
                padWindow.TestPress("Button2");
                if (!padWindow.TestLit("Button2") || padWindow.TestLit("Button1"))
                    throw new Exception("A pressed button did not light its row alone");
                padWindow.TestPress(new PadAxes { RX = 0.7f, RY = -0.7f }, "Button2", "Up", "AxisR-");
                await Task.Delay(200);
                Shot(padWindow, "controller-di.png");
                padWindow.TestSet("Button3", "SHIFT", "A");
                if (padWindow.TestConfig.Current.Map.GetValueOrDefault("Button3") != "SHIFT+A")
                    throw new Exception("The controller window did not store SHIFT+A for Button 3");
                padWindow.TestShow(null);
                if (!padWindow.TestRows.SequenceEqual(GamePad.XInputControls))
                    throw new Exception("With no controller the window did not show the Xbox layout");
                if (!padWindow.TestView.TestDrawn.ToHashSet().SetEquals(GamePad.XInputControls))
                    throw new Exception("The Xbox picture does not draw every Xbox control once");
                // What is pressed, in words, with the key each holds, in the order of the list.
                padWindow.TestShow(new PadDevice("xinput:0", "Xbox", PadKind.XInput, 0));
                padWindow.TestPress(new PadAxes { LX = -0.9f, LY = 0.1f, RT = 0.6f }, "LStickLeft", "A");
                var shownMap = padWindow.TestConfig.Current.Map;
                string pressedLine = L.T("押しているボタン: ", "Pressed: ")
                    + string.Join(
                        L.T("、", ", "),
                        $"A → {shownMap["A"]}",
                        $"{GamePad.ControlName("LStickLeft")} → {shownMap["LStickLeft"]}");
                if (padWindow.TestPressedLine != pressedLine)
                    throw new Exception($"The pressed line read [{padWindow.TestPressedLine}]");
                await Task.Delay(200);
                Shot(padWindow, "controller.png");
            } finally { padWindow.Close(); }
            // A frame whose dots and legends are as they were asks for no repaint: the
            // LCD repaints 62 times a second, and the case is not drawn again for it.
            // ドットと表示シンボルが変わらないコマは、描き直させない。
            {
                var panel = form.TestSurface;
                core.Refresh();
                panel.UpdateLcd();
                int asked = panel.LcdRepaints;
                panel.UpdateLcd();
                panel.UpdateLcd();
                if (panel.LcdRepaints != asked)
                    throw new Exception("An unchanged LCD was repainted");
            }
            Key("ON/BRK");
            core.Run(1024000);
            form.TestRefresh();
            await Task.Delay(100);
            Shot(form, "keyboard-quotes.png");
            {
                var transfer = new TextWindow(core.ScreenText, _ => "test");
                transfer.Show(form);
                await Task.Delay(300);
                Shot(transfer, "text-transfer.png");
                transfer.Close();
            }
            {
                var surface = new PocketView();
                foreach (string model in HardwareSettings.Appearances) {
                    surface.SetModel(model);
                    if (surface.Keys.Select(k => k.Id).Distinct().Count() != Keyboard.Codes.Count + 1
                        || surface.Keys.Any(k => k.Id != "RESET" && !Keyboard.Codes.ContainsKey(k.Id))
                        || surface.Keys.Count(k => k.Id == "RESET") != 1)
                        throw new Exception("Physical keyboard mapping mismatch: " + model);
                    for (int i = 0; i < surface.Keys.Count; i++)
                        for (int j = i + 1; j < surface.Keys.Count; j++)
                            if (surface.Keys[i].Bounds.IntersectsWith(surface.Keys[j].Bounds))
                                throw new Exception("Overlapping physical keys: " + model);
                }
            }
            string banks = Path.Combine(output, "memory-roundtrip");
            foreach (int kb in HardwareSettings.Sizes) {
                int internalKB = HardwareSettings.CoerceInternal(core.StandardRamKB, kb);
                // A card is an image file: its size is the capacity, its bytes the
                // contents, and the contents go back to the same file.
                string cardImage = Path.Combine(banks, $"card-{kb}KB.ram");
                Core.CreateCardImage(cardImage, kb);
                if (new FileInfo(cardImage).Length != kb * 1024 || File.ReadAllBytes(cardImage).Any(b => b != 0xff))
                    throw new Exception($"New {kb}KB card image is not blank");
                using (var first = new Core(rom, internalKB, cardImage)) {
                    if (first.CardKB != kb || !first.HasCard || first.CardName != $"card-{kb}KB.ram")
                        throw new Exception($"Card image {kb}KB was not attached");
                    for (int slot = 0; slot < 2; slot++) {
                        int slotKB = slot == 0 ? first.InternalKB : first.CardKB;
                        byte[] pattern = RamPattern(slotKB);
                        if (Native.e500_memory(first.Handle, slot, pattern, pattern.Length, 1) == 0)
                            throw new Exception("RAM import failed");
                    }
                    first.MemoryFiles(banks, false);
                    first.SaveCard();
                }
                using var restored = new Core(rom, internalKB, cardImage);
                restored.MemoryFiles(banks, true);
                for (int slot = 0; slot < 2; slot++) {
                    int slotKB = slot == 0 ? restored.InternalKB : restored.CardKB;
                    byte[] pattern = RamPattern(slotKB);
                    var actual = new byte[pattern.Length];
                    Native.e500_memory(restored.Handle, slot, actual, actual.Length, 0);
                    if (!actual.SequenceEqual(pattern))
                        throw new Exception($"RAM file roundtrip failed: {kb}KB slot {slot}");
                }
                if (Native.e500_peek(restored.Handle, 0x40000) != (byte)kb
                    || Native.e500_peek(restored.Handle, 0x7ffff) != (byte)((kb * 1024 - 1) * 17 + kb))
                    throw new Exception($"Card image {kb}KB is not mapped at 40000 with its mirror");
            }
            string cardPath = Path.Combine(output, "memory-roundtrip", "card-64KB.ram");
            using (var noCard = new Core(rom, 64))
            using (var withCard = new Core(rom, 64, cardPath)) {
                if (noCard.CardKB != 0 || noCard.HasCard || withCard.CardKB != 64)
                    throw new Exception("Card slot state mismatch");
                if (withCard.Hash != noCard.Hash)
                    throw new Exception("A card must not change the ROM identity");
                // A snapshot resumes the CPU and internal RAM; the card stays as its file has it.
                string snapshot = Path.Combine(output, "card-snapshot.e500state");
                withCard.Run(1024000);
                withCard.Save(snapshot);
                byte[] marker = [0x11, 0x22, 0x33];
                withCard.Write(0x40000, marker);
                withCard.Load(snapshot);
                if (!withCard.Dump(0x40000, 3).SequenceEqual(marker))
                    throw new Exception("Loading a snapshot replaced the card contents");
                try {
                    noCard.Load(snapshot);
                    throw new Exception("A snapshot taken with a card was resumed without one");
                } catch (InvalidDataException) { }
                try {
                    withCard.Load(Path.Combine(output, "roundtrip.e500state"));
                    throw new Exception("A snapshot taken without a card was resumed with one");
                } catch (InvalidDataException) { }
            }
            // A raw SAVEM dump of the main ROM opens as the same ROM; an S3B-only dump is explained.
            if (loadedRom.Length == 256 * 1024) {
                string dumped = Path.Combine(output, "S3A.ROM");
                byte[] dumpFile = new byte[16 + loadedRom.Length];
                new byte[] { 0xff, 0, 6, 1, 0x10, 0, 0, 4, 0, 0, 0x0c, 0xff, 0xff, 0xff, 0, 0x0f }.CopyTo(dumpFile, 0);
                loadedRom.CopyTo(dumpFile, 16);
                File.WriteAllBytes(dumped, dumpFile);
                using (var fromDump = new Core(dumped, 32))
                    if (fromDump.RomHash != core.RomHash)
                        throw new Exception("A SAVEM-headered ROM dump did not open as the same ROM");
                string extension = Path.Combine(output, "S3B.ROM");
                byte[] extFile = new byte[16 + 128 * 1024];
                new byte[] { 0xff, 0, 6, 1, 0x10, 0, 0, 2, 0, 0, 2, 0xff, 0xff, 0xff, 0, 0x0f }.CopyTo(extFile, 0);
                File.WriteAllBytes(extension, extFile);
                try {
                    using var only = new Core(extension, 32);
                    throw new Exception("An S3B-only dump was accepted as a ROM");
                } catch (InvalidDataException ex) { if (!ex.Message.Contains("S3B")) throw; }
            }
            string badCard = Path.Combine(output, "invalid-card.ram");
            File.WriteAllBytes(badCard, new byte[48 * 1024]);
            try {
                using var invalid = new Core(rom, 64, badCard);
                throw new Exception("A 48KB card image was accepted");
            } catch (InvalidDataException) { }
            try {
                using var missing = new Core(rom, 64, Path.Combine(output, "no-such-card.ram"));
                throw new Exception("A missing card image was accepted");
            } catch (FileNotFoundException) { }
            if (core.StandardRamKB == 64) {
                foreach (int kb in HardwareSettings.InternalSizes(core.StandardRamKB)) {
                    using var expanded = new Core(rom, kb);
                    if (expanded.InternalKB != kb)
                        throw new Exception($"E650/U6000 internal RAM expansion to {kb}KB was not applied");
                }
            }
            var settings = new HardwareSettings(
                128, cardPath, true, true, Path.Combine(output, "disk"), false, 70, false, "PC-E650", L.Default);
            using (var diskCore = new Core(rom)) {
                diskCore.MountDisk(settings.DiskFolder, false);
                if ((Native.e500_disk_status(diskCore.Handle) & 1) == 0)
                    throw new Exception("Workspace/OneDrive disk mount failed");
            }
            string config = Path.Combine(output, "settings-test.json");
            settings = settings with {
                RomFile = rom
            };
            settings.Save(config);
            if (HardwareSettings.Load(config) != settings)
                throw new Exception("Hardware settings roundtrip failed");
            // The ROM last opened starts again, even from outside the rom folder (an
            // installed copy's is empty); one gone falls back to the rom folder.
            string emptyData = Path.Combine(output, "no-rom-data");
            Directory.CreateDirectory(Path.Combine(emptyData, "rom"));
            if (MainWindow.StartRom(emptyData, settings) != rom)
                throw new Exception("The ROM last opened was not opened at the start");
            if (MainWindow.StartRom(emptyData, settings with {
                RomFile = Path.Combine(output, "gone.rom")
            }) != null)
                throw new Exception("A ROM that is gone was opened at the start");
            if (MainWindow.StartRom(emptyData, HardwareSettings.Defaults) != null)
                throw new Exception("An empty rom folder gave a ROM to start");
            // A settings file from before the contrast setting reads with the default contrast.
            string withoutContrast = File.ReadAllText(config)
                .Replace("\"LcdContrast\": 50,", "")
                .Replace(",\n  \"LcdContrast\": 50", "")
                .Replace(",\r\n  \"LcdContrast\": 50", "");
            File.WriteAllText(config, withoutContrast);
            if (File.ReadAllText(config).Contains("LcdContrast", StringComparison.Ordinal)
                || HardwareSettings.Load(config).LcdContrast != LcdGlass.DefaultContrast)
                throw new Exception("Settings without a contrast do not read the default");
            // The first start (no file yet) follows the system's language; a check time in the future is dropped.
            if (HardwareSettings.Load(Path.Combine(output, "no-such-settings.json")).Language != L.Default)
                throw new Exception("The first start does not follow the system language");
            string later = Path.Combine(output, "settings-future.json");
            (new HardwareSettings { UpdateCheckedAt = DateTime.UtcNow.AddYears(3) }).Save(later);
            if (HardwareSettings.Load(later).UpdateCheckedAt != default)
                throw new Exception("A check time in the future was kept");
            // A broken settings file no longer stops the start: it is kept aside, and the defaults are used.
            // 壊れた設定ファイルは別名で残し、既定の設定で始める。
            foreach (string broken in new[] { "{ not json", "" }) {
                string folder = Path.Combine(Path.GetTempPath(), "pce500-settings-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                try {
                    string file = Path.Combine(folder, "settings.json");
                    File.WriteAllText(file, broken);
                    var read = HardwareSettings.LoadOrReset(file, out string? problem, out string? kept);
                    if (read != HardwareSettings.Defaults || problem is null)
                        throw new Exception($"A broken settings file ({broken}) did not reset to the defaults");
                    if (File.Exists(file) || kept is null || !File.Exists(kept))
                        throw new Exception("A broken settings file was not kept aside");
                } finally { Directory.Delete(folder, true); }
            }
            // One that cannot be opened now (held by another program) is left as it is and never written over;
            // a broken controller file is kept aside and told of; so is a RAM file of the wrong size.
            // 今は開けない設定ファイルは、そのまま残して上書きしない。壊れたコントローラーの設定と、大きさの違う RAM の
            // ファイルは、別名で残して知らせる。
            {
                string folder = Path.Combine(Path.GetTempPath(), "pce500-files-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                try {
                    string file = Path.Combine(folder, "settings.json"), padFile = Path.Combine(folder, "controller.json");
                    (new HardwareSettings { Volume = 7 }).Save(file);
                    HardwareSettings held;
                    using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) {
                        held = HardwareSettings.LoadOrReset(file, out string? why, out _);
                        if (!held.Unread || why is null)
                            throw new Exception("A settings file held by another program was not marked unread");
                    }
                    (held with { Volume = 9 }).Save(file);
                    if (HardwareSettings.Load(file).Volume != 7)
                        throw new Exception("Settings that could not be read were written over");
                    File.WriteAllText(padFile, "{ not json");
                    PadConfig.Load(padFile, out string? padProblem, out string? padKept);
                    if (padProblem is null || padKept is null || !File.Exists(Path.Combine(folder, padKept)))
                        throw new Exception("A broken controller file was not kept aside and told of");
                    using var machine = new Core(rom, 32);
                    File.WriteAllBytes(machine.InternalFile(folder), new byte[100]);
                    string? told = MainWindow.RestoreMemory(machine, folder);
                    if (told is null || File.Exists(machine.InternalFile(folder))
                        || Directory.GetFiles(folder, "internal-32KB.ram.bad-*").Length != 1
                        || MainWindow.RestoreMemory(machine, folder) is not null)
                        throw new Exception("A RAM file of the wrong size was not kept aside: " + told);
                } finally { Directory.Delete(folder, true); }
            }
            // A value this build does not take goes back to its default alone; the rest stays.
            string badValues = File.ReadAllText(config)
                .Replace($"\"InternalKB\": {settings.InternalKB}", "\"InternalKB\": 7")
                .Replace($"\"Appearance\": \"{settings.Appearance}\"", "\"Appearance\": \"PC-9999\"");
            File.WriteAllText(config, badValues);
            if (!File.ReadAllText(config).Contains("\"InternalKB\": 7", StringComparison.Ordinal)
                || !File.ReadAllText(config).Contains("PC-9999", StringComparison.Ordinal))
                throw new Exception("The settings test file did not take the bad values");
            var coerced = HardwareSettings.LoadOrReset(config, out string? fine, out _);
            if (fine is not null
                || coerced.InternalKB != 32
                || coerced.Appearance != HardwareSettings.Auto
                || coerced.DiskFolder != settings.DiskFolder
                || coerced.CardPath != settings.CardPath)
                throw new Exception("A settings file with one bad value was not kept with that value at its default");
            // The case follows the ROM: by its file name when that fits the ROM,
            // else by its version, else by its model code.
            // ケースは ROM に合わせる：ファイル名が ROM の中身に合えばファイル名、合わなければバージョン、知らないバージョンなら
            // 機種コードで決める。
            var looks = new[] {
                ("PC-E500PJ(6.2)", 256, 2, "6.2", "PC-E500BL(PJ)"),
                ("PC-E500BL", 256, 2, "6.2", "PC-E500BL(PJ)"),
                ("rom", 256, 2, "6.2", "PC-E500BL(PJ)"),
                ("rom", 256, 2, "7.2", "PC-E500"),
                ("PC-E500(6.2)", 256, 2, "6.2", "PC-E500"),
                ("rom", 256, 3, "7.3", "PC-E500"),
                ("PC-E500S", 256, 5, "7.5", "PC-E550"),
                ("rom", 256, 1, "2.1", "PC-1480U"),
                ("rom", 256, 4, "6.4", "PC-1490UII"),
                ("PC-1490U", 256, 4, "6.4", "PC-1490U"),
                ("PC-1490UII(6.4)", 256, 4, "6.4", "PC-1490UII"),
                ("rom", 256, 9, "9.9", "PC-E500"),
                ("rom", 384, 3, "8.3", "PC-E500S"),
                ("PC-E650", 384, 4, "8.4", "PC-U6000"),
                ("rom", 384, 5, "8.5", "PC-E650"),
                ("rom", 384, 9, "9.9", "PC-E650"),
            };
            foreach (var (file, kb, code, version, want) in looks)
                if (PocketLayout.LookOfRom(file, kb, code, version) != want)
                    throw new Exception($"The case for the ROM {file} ({version}) is not {want}");
            {
                // A settings file from before the PC-E500PJ was called PC-E500BL(PJ). PC-E500BL(PJ) という名前になる前の設定ファイル。
                string old = Path.Combine(output, "settings-e500pj.json");
                File.WriteAllText(old, "{\"Appearance\": \"PC-E500PJ\"}");
                if (HardwareSettings.Load(old).Appearance != "PC-E500BL(PJ)")
                    throw new Exception("A stored PC-E500PJ appearance did not become PC-E500BL(PJ)");
                File.Delete(old);
            }
            await steps.SettingsDialog(settings);
            short[] tone = Enumerable.Range(0, 6144).Select(i => (short)(i % 12 < 6 ? 6000 : -6000)).ToArray();
            // Windows' own audio output (waveOut); the Linux one is ALSA's, not tested here.
            // Windows の音声出力（waveOut）。Linux の ALSA はここでは試さない。
            if (OperatingSystem.IsWindows()) {
                using (var backlog = new AudioOutput { Volume = 0 }) {
                    // A stalled frame hands over its catch-up audio all at once. Anything
                    // kept beyond the cushion is delay that never drains, because the
                    // device consumes at exactly the rate the machine produces.
                    for (int i = 0; i < 300; i++)
                        backlog.Submit(tone, 384);
                    if (backlog.BufferedSamples > 4096)
                        throw new Exception(
                            $"Audio backlog grew to {backlog.BufferedSamples} samples "
                                + $"({backlog.BufferedSamples / 48}ms of delay)");
                }
            }
            steps.AudioPace();
            // The two things that made a keystroke take a second to arrive. First:
            // waveOutWrite blocks its caller - 91 ms on average here, 1.4 s at worst -
            // so it must not run on the thread that steps the CPU and reads the
            // keyboard. Second: it only blocks because the device was running dry, and
            // a device running dry also meant 94% of the audio never reached it. Feed
            // one second of 15.6 ms frames the way Tick does and check both.
            // Real time, so a busy PC (a build just done, a scan, a sync) can spoil one
            // second of it: measured up to three times, and failed only if every
            // try fails. A PC with no audio device (a remote session) skips it.
            // 実時間の計測なので、PC が忙しいと1回崩れることがある：3回まで測り直し、全部だめなら失敗。
            // 音声の機器がない PC（リモートのセッションなど）では飛ばす。
            for (int attempt = 1; OperatingSystem.IsWindows(); attempt++) {
                using var pipeline = new AudioOutput { Volume = 0 };
                if (pipeline.Error is not null) {
                    if (attempt == 1)
                        break;
                    throw new Exception(pipeline.Error);
                }
                const int Frame = 740;   // 15.6 ms at 48 kHz
                var handoff = new System.Diagnostics.Stopwatch();
                double slowest = 0;
                long sent = 0, until = Environment.TickCount64 + 1000;
                while (Environment.TickCount64 < until) {
                    handoff.Restart();
                    pipeline.Submit(tone, Frame);
                    slowest = Math.Max(slowest, handoff.Elapsed.TotalMilliseconds);
                    sent += Frame;
                    Thread.Sleep(15);
                }
                Thread.Sleep(100);
                string? problem = slowest > 25
                    ? $"Handing audio over blocked the caller for {slowest:F0} ms; "
                        + "the device must only be touched from the audio thread"
                    : pipeline.Delivered * 2 < sent
                        ? $"Only {pipeline.Delivered} of {sent} samples reached the device; "
                            + "it is starving and every write is restarting the stream"
                    : pipeline.Restarts > 2
                        ? $"The device ran dry {pipeline.Restarts} times in a second of steady frames; "
                            + "the cushion is too shallow"
                    : pipeline.Error;
                if (problem is not null) {
                    if (attempt < 3)
                        continue;
                    throw new Exception(problem + $" (in each of {attempt} tries)");
                }
                var deadline = Environment.TickCount64 + 2000;
                while (pipeline.PendingCount > 0 && Environment.TickCount64 < deadline)
                    await Task.Delay(10);
                if (pipeline.PendingCount != 0)
                    throw new Exception("Windows audio buffers did not complete");
                break;
            }
            foreach (string model in HardwareSettings.Appearances) {
                form.TestAppearance(model);
                await Task.Delay(200);
                Shot(form, "desktop-" + model + ".png");
            }
            form.TestAppearance("PC-E500");
            {
                var size = (form.Width, form.Height);
                form.Width = form.MinWidth;
                form.Height = form.MinHeight;
                await Task.Delay(400);
                Shot(form, "desktop-minimum.png");
                form.Width = size.Width;
                form.Height = size.Height;
                await Task.Delay(400);
            }
            // Space and Enter are pocket-computer keys, so no toolbar button may take
            // focus: a focused button activates itself on Space and eats the keystroke.
            int focusable = form.TestToolbarPanel.Children.OfType<Button>().Count(b => b.Focusable);
            if (focusable != 0)
                throw new Exception($"{focusable} toolbar buttons can take focus and would swallow Space");
            // One key must not occupy more emulated time than a person types in,
            // or the queue backs up and every later keystroke arrives late.
            int keyCycles = form.TestKeyCycles("5");
            if (keyCycles > 45000)
                throw new Exception($"A key costs {keyCycles} cycles ({keyCycles / 768}ms); typing would back up");
            if (form.TestKeyCycles("BASIC") > keyCycles + 204800)
                throw new Exception("Mode key settling grew past 267ms");
            // Every sub-window is modeless: reaching this line at all proves none of
            // them blocked as a dialog, and the machine must still take input.
            string[] keys = ["settings", "disk", "text", "debug", "printer", "display"];
            var opened = keys.Select(form.TestWindow).ToArray();
            await Task.Delay(500);
            for (int i = 0; i < keys.Length; i++) {
                if (!opened[i].IsVisible)
                    throw new Exception("Sub-window did not open: " + keys[i]);
                if (form.TestWindow(keys[i]) != opened[i])
                    throw new Exception("Sub-window opened a second instance: " + keys[i]);
            }
            byte[] beforeInput = core.Pixels.ToArray();
            Type("PRINT 7");
            core.Refresh();
            if (core.Pixels.SequenceEqual(beforeInput))
                throw new Exception("Main window stopped accepting input while sub-windows were open");
            await Task.Delay(300);
            Shot(opened[1], "disk-trace.png");
            // LPRINT reaches the CE-126P paper through the ROM's own printer driver.
            // No message loop runs in between: the core hands the lines over itself.
            Type("LPRINT \"SMOKE 0O\"");
            if (form.TestPaper.Count == 0 || !form.TestPaper.Text().EndsWith("SMOKE 0O\r\n", StringComparison.Ordinal))
                throw new Exception("LPRINT did not reach the CE-126P paper: " + form.TestPaper.Text());
            // The ROM sends E8h-EBh and F1h-F4h as F5h-F8h and F4h, F1h-F3h; they come
            // back as the PC-E500 codes and print with the ROM's glyphs.
            Type("LPRINT CHR$(232);CHR$(241)");
            var symbolsLine = form.TestPaper.Lines[^1];
            if (!symbolsLine.SequenceEqual(new byte[] { 0xe8, 0xf1 })
                || !form.TestPaper.Text().EndsWith("♠円\r\n", StringComparison.Ordinal))
                throw new Exception("CE-126P symbols: " + Convert.ToHexString(symbolsLine));
            {
                var symbols = new int[PrinterPaper.Width * 8];
                int lastLineY = PrinterPaper.Margin + (form.TestPaper.Count - 1) * PrinterPaper.LineHeight;
                form.TestPaper.Pixels(symbols, form.TestCore.Font, lastLineY, 8);
                for (int col = 0; col < 2; col++) {
                    bool ink = false;
                    for (int x = 0; x < PrinterPaper.CellWidth; x++)
                        for (int y = 0; y < 8; y++) {
                            int dot = y * PrinterPaper.Width + PrinterPaper.Margin + col * PrinterPaper.CellWidth + x;
                            ink |= symbols[dot] != unchecked((int)0xffffffff);
                        }
                    if (!ink)
                        throw new Exception($"CE-126P printed column {col} of the symbols blank");
                }
            }
            // 5Ch and 7Ch print as the ROM's ¥ and ¦, and the text taken from the paper says so.
            Type("LPRINT CHR$(92);CHR$(124)");
            if (!form.TestPaper.Text().EndsWith("¥¦\r\n", StringComparison.Ordinal))
                throw new Exception("CE-126P text of 5Ch and 7Ch: " + form.TestPaper.Text()[^8..]);
            if (PrinterPaper.Columns != 24
                || PrinterPaper.Width != PrinterPaper.Margin * 2 + 24 * PrinterPaper.CellWidth)
                throw new Exception("CE-126P columns not taken from the core: " + PrinterPaper.Columns);
            steps.PrinterOutput();
            var printer = (PrinterWindow)opened[4];
            printer.TestRender();
            await Task.Delay(200);
            if (!printer.TestView.AtBottom)
                throw new Exception("CE-126P view does not show the newest line");
            Shot(printer, "printer.png");
            // A full roll, and each new line costs only the rows in view.
            var roll = Enumerable.Range(0, PrinterPaper.MaxLines + 100)
                .SelectMany(i => System.Text.Encoding.ASCII.GetBytes($"LINE {i,5} 0123456789AB\n"))
                .ToArray();
            form.TestPaper.Feed(roll);
            printer.TestRender();
            await Task.Delay(200);
            if (form.TestPaper.Count != PrinterPaper.MaxLines || !printer.TestView.AtBottom)
                throw new Exception("CE-126P full roll is not shown at its newest line");
            int visibleDots = printer.TestView.TestVisibleDots;
            if (printer.TestView.RenderedDots <= 0 || printer.TestView.RenderedDots > visibleDots)
                throw new Exception(
                    $"CE-126P drew {printer.TestView.RenderedDots} dots of a full roll for {visibleDots} in view");
            Shot(printer, "printer-full-roll.png");
            // Reading back up is not interrupted by more printing, even as the full
            // roll loses its top line; at the bottom the view follows.
            printer.TestView.ScrollTo(10);
            var reading = form.TestPaper.Lines[10];
            form.TestPaper.Feed("HOLD\n"u8);
            printer.TestRender();
            if (!ReferenceEquals(form.TestPaper.Lines[printer.TestView.FirstLine], reading))
                throw new Exception(
                    $"CE-126P new line moved the text in view (now at line {printer.TestView.FirstLine})");
            printer.TestView.ScrollTo(int.MaxValue);
            form.TestPaper.Feed("FOLLOW\n"u8);
            printer.TestRender();
            if (!printer.TestView.AtBottom)
                throw new Exception("CE-126P view stopped following the newest line");
            // A message under the paper stays while more lines come in.
            var attach = printer.TestAttach;
            attach.IsChecked = false;
            string message = printer.TestResult;
            form.TestPaper.Feed("MORE\n"u8);
            printer.TestRender();
            if (printer.TestResult != message || form.TestCore.PrinterConnected)
                throw new Exception(
                    "CE-126P message was overwritten, or disconnecting did not reach the core: " + printer.TestResult);
            if (form.TestPrinterSetting)
                throw new Exception("CE-126P disconnection is not kept in the settings");
            attach.IsChecked = true;
            if (!form.TestCore.PrinterConnected || !form.TestPrinterSetting)
                throw new Exception("CE-126P did not reconnect");
            form.TestPaper.Clear();
            printer.TestRender();
            if (printer.TestView.FirstLine != 0)
                throw new Exception("CE-126P cleared paper did not return to the top");
            // The screen-text decoder keeps to its own set: a cell drawn with the
            // printer-only symbol glyphs (E8h) reads as unknown, letters still read.
            var decoder = new LcdTextDecoder(loadedRom);
            var cells = new byte[240 * 32];
            foreach (var (code, col) in new[] { (0xe8, 0), (0x41, 1) })
                for (int x = 0; x < 6; x++)
                    for (int y = 0; y < 8; y++)
                        cells[y * 240 + col * 6 + x] = (byte)(decoder.Font[(code - 0x20) * 6 + x] >> y & 1);
            if (!decoder.Decode(cells).StartsWith("□A", StringComparison.Ordinal))
                throw new Exception("LCD text decoder read a printer symbol: " + decoder.Decode(cells));
            // A ROM without a font found prints blank paper, and the window says why.
            {
                var blind = new PrinterWindow(
                    new PrinterPaper(), () => [], true, form.TestPrintOut, _ => { }, _ => { });
                blind.TestRender();
                if (blind.TestNote == printer.TestNote)
                    throw new Exception("CE-126P window did not tell that the ROM font is missing");
            }
            // Switched to a ROM whose font is found, the note follows with nothing printed.
            {
                byte[] romFont = [];
                var switching = new PrinterWindow(
                    new PrinterPaper(), () => romFont, true, form.TestPrintOut, _ => { }, _ => { });
                switching.TestRender();
                string blindNote = switching.TestNote;
                romFont = form.TestCore.Font;
                switching.TestFollow();
                if (switching.TestNote == blindNote || switching.TestNote != printer.TestNote)
                    throw new Exception("CE-126P window kept the note of the ROM before");
            }
            // A state saved in the middle of a line - paused there, say - resumes
            // the line: the printer's place goes into the snapshot.
            var lineCore = form.TestCore;
            int enter = Keyboard.Codes["ENTER"];
            const string printedLine = "ABCDEFGHIJKLMNOPQRSTUVWX\r\n";
            form.TestTypeOnly("LPRINT \"ABCDEFGHIJKLMNOPQRSTUVWX\"");
            lineCore.Key(enter, true);
            int busy = 0;
            for (int i = 0; i < 4000 && busy < 12; i++) {
                lineCore.Run(1024);
                if ((Native.e500_printer_status(lineCore.Handle) & 2) != 0)
                    busy++;
            }
            lineCore.Key(enter, false);
            if (busy < 12 || !lineCore.CanSnapshot)
                throw new Exception(
                    "CE-126P line held off a snapshot, or never started: "
                        + $"busy {busy}, can save {lineCore.CanSnapshot}, "
                        + $"paper [{form.TestPaper.Text()}], screen [{lineCore.ScreenText()}]");
            string midline = Path.Combine(output, "midline.e500state");
            lineCore.Save(midline);
            lineCore.Run(4096000);
            form.TestPaper.Clear();
            lineCore.Load(midline);
            lineCore.Run(4096000);
            if (form.TestPaper.Text() != printedLine)
                throw new Exception("CE-126P line restored from mid-line: " + form.TestPaper.Text());
            // A state in a layout this build does not know is an invalid file, not a
            // RAM card at odds with the slot.
            var future = System.Text.Json.JsonSerializer.Deserialize<SavedState>(File.ReadAllText(midline))!;
            byte[] futureData = [.. future.Data];
            "E500ST99"u8.CopyTo(futureData);
            BitConverter.GetBytes(64).CopyTo(futureData, 12);
            string futurePath = Path.Combine(output, "future.e500state");
            File.WriteAllText(futurePath, System.Text.Json.JsonSerializer.Serialize(future with {
                DataSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(futureData)),
                Data = futureData
            }));
            try {
                lineCore.Load(futurePath);
                throw new Exception("A state of an unknown layout loaded");
            } catch (InvalidDataException ex) when (!ex.Message.Contains("RAM", StringComparison.Ordinal)) { }
            foreach (var window in opened)
                window.Close();
            await Task.Delay(200);
            var debugger = (DebugWindow)form.TestWindow("debug");
            try {
                await Task.Delay(500);
                debugger.Render();
                await Task.Delay(100);
                Shot(debugger, "debugger.png");
                if (form.TestWindow("debug") != debugger)
                    throw new Exception("Debug window was opened twice");
                // The registers open at their top, not scrolled to the end as if following a trace.
                if (debugger.TestCpuTop != 0)
                    throw new Exception($"The register view opened scrolled to {debugger.TestCpuTop}");
                byte[] romBytes = core.Dump(0xc0000, 16), ram = core.Dump(0xc0000 - core.InternalKB * 1024, 16);
                for (int i = 0; i < 16; i++) {
                    if (romBytes[i] != Native.e500_peek(core.Handle, 0xc0000 + i))
                        throw new Exception("Debug dump disagrees with the bus in ROM");
                    if (ram[i] != Native.e500_peek(core.Handle, 0xc0000 - core.InternalKB * 1024 + i))
                        throw new Exception("Debug dump disagrees with the bus in internal RAM");
                }
                // The LCD command window must be read behind the controller, so a
                // dump there sees the raw bus while a bus read answers the LCD.
                if (core.Dump(0x2005, 1)[0] != 0xff || Native.e500_peek(core.Handle, 0x2005) == 0xff)
                    throw new Exception("Debug dump went through the LCD controller");
                if (core.Cycles == 0 || core.InternalMemory().Length != 256)
                    throw new Exception("Debug CPU state unavailable");
                try {
                    core.Dump(0xfffff, 2);
                    throw new Exception("Debug dump accepted a range past the address space");
                } catch (ArgumentOutOfRangeException) { }
                foreach (string entered in new[] { "B0000", " b0000 ", "&HB0000", "0xB0000", "$B0000" })
                    if (!DebugWindow.TryParse(entered, out int parsed) || parsed != 0xb0000)
                        throw new Exception("Debug address parsing failed: " + entered);
                if (DebugWindow.TryParse("zz", out _))
                    throw new Exception("Debug address parsing accepted a non-hex value");
                // Writes: RAM only, through the bus mirror, and the hex view types them in place.
                int ramTop = 0xc0000 - core.InternalKB * 1024;
                byte[] keep = core.Dump(ramTop, 32);
                core.Write(ramTop, [0xde, 0xad]);
                if (core.Dump(ramTop, 2) is not [0xde, 0xad] || Native.e500_peek(core.Handle, 0x80000) != 0xde)
                    throw new Exception("Debug write did not reach internal RAM");
                try {
                    core.Write(0xc0000, [0]);
                    throw new Exception("Debug write patched ROM");
                } catch (InvalidOperationException) { }
                try {
                    core.Write(0x10000, [0]);
                    throw new Exception("Debug write landed in unmapped space");
                } catch (InvalidOperationException) { }
                if (MemoryMap.Kind(core, 0xc0000) != MemoryKind.Rom
                    || MemoryMap.Kind(core, 0x10000) != MemoryKind.Unmapped
                    || MemoryMap.Kind(core, ramTop) != MemoryKind.Ram
                    || MemoryMap.Kind(core, 0x40000) != (core.CardKB > 0 ? MemoryKind.Ram : MemoryKind.Unmapped))
                    throw new Exception("Memory map colouring is wrong");
                var hex = debugger.Memory;
                hex.Jump(ramTop + 2);
                if (hex.Caret != ramTop + 2 || hex.Address > ramTop + 2 || hex.TestScrollValue != hex.Address / 16)
                    throw new Exception("Hex view caret/scrollbar did not follow a jump");
                // A row: two groups of eight bytes, each with its checksum (the sum's low byte).
                {
                    var row = new System.Text.RegularExpressions.Regex(
                        "^[0-9A-F]{5}  (([0-9A-F]{2} ){8}: [0-9A-F]{2})(  - ([0-9A-F]{2} ){8}: [0-9A-F]{2})?$");
                    core.Write(ramTop, [0xff, 0xff, 0x01, 0x10, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8]);
                    hex.Jump(ramTop);
                    hex.Reload();
                    string line = hex.TestRowText(0);
                    if (!row.IsMatch(line)
                        || !line.Contains(" : 0F  - ", StringComparison.Ordinal)
                        || !line.EndsWith(" : 24", StringComparison.Ordinal))
                        throw new Exception("A 16-byte row is not two groups with their checksums: " + line);
                    debugger.TestRowWidth(1);
                    hex.Reload();
                    line = hex.TestRowText(1);
                    if (hex.Columns != 8
                        || !row.IsMatch(line)
                        || line.Contains(" - ", StringComparison.Ordinal)
                        || !line.EndsWith(" : 24", StringComparison.Ordinal)
                        || hex.TestScrollValue != hex.Address / 8)
                        throw new Exception("An 8-byte row is wrong: " + line);
                    debugger.TestRowWidth(0);
                    core.Write(ramTop, keep[..16]);
                    hex.Jump(ramTop + 2);
                }
                byte unedited = core.Dump(ramTop + 2, 1)[0];
                debugger.TestType(PcKey.D5);
                if (core.Dump(ramTop + 2, 1)[0] != unedited || hex.Pending != 5)
                    throw new Exception("The high digit was written before the low one");
                foreach (var key in new[] { PcKey.A, PcKey.NumPad7, PcKey.F })
                    debugger.TestType(key);
                if (core.Dump(ramTop + 2, 2) is not [0x5a, 0x7f] || hex.Caret != ramTop + 4)
                    throw new Exception("Typing hex into the memory view did not edit RAM");
                // Ctrl+C or Ctrl+A is a shortcut, not a digit.
                hex.Jump(ramTop + 2);
                debugger.TestType(PcKey.C, KeyModifiers.Control);
                debugger.TestType(PcKey.A, KeyModifiers.Control);
                if (core.Dump(ramTop + 2, 1)[0] != 0x5a || hex.Pending >= 0)
                    throw new Exception("A shortcut typed a digit into memory");
                hex.Jump(0xc0000);
                debugger.TestType(PcKey.D0);
                if (Native.e500_peek(core.Handle, 0xc0000) != romBytes[0])
                    throw new Exception("Typing over ROM changed it");
                hex.Jump(0xfffff);
                if (hex.Address + hex.VisibleRows() * 16 != 0x100000 || hex.TestScrollValue != hex.TestScrollMax)
                    throw new Exception("Hex view cannot scroll to the end of memory");
                core.Write(ramTop, keep);
                // BIN transfer: a headerless file goes to the typed address, a SAVE M
                // file back to its own, and a dump comes out with the header it needs.
                string rawBin = Path.Combine(output, "debug-raw.bin");
                File.WriteAllBytes(rawBin, [1, 2, 3, 4, 5]);
                {
                    var transfer = new BinWindow(() => core, false, ramTop);
                    transfer.TestSet(rawBin, (ramTop + 16).ToString("X5"), false);
                    transfer.TestRun();
                    if (transfer.Done != ramTop + 16)
                        throw new Exception("BIN load reported the wrong address");
                }
                if (core.Dump(ramTop + 16, 5) is not [1, 2, 3, 4, 5])
                    throw new Exception("BIN load did not write the file");
                string headered = Path.Combine(output, "debug-savem.bin");
                {
                    var transfer = new BinWindow(() => core, true, ramTop + 16);
                    transfer.TestSet(headered, (ramTop + 16).ToString("X5"), true, "5");
                    transfer.TestRun();
                }
                byte[] savedBin = File.ReadAllBytes(headered);
                if (savedBin.Length != 21
                    || !BinaryTransfer.TryReadHeader(savedBin, out int hs, out int hl)
                    || hs != ramTop + 16
                    || hl != 5
                    || !savedBin.Skip(16).SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }))
                    throw new Exception("BIN save did not write a SAVEM file");
                // The same five bytes by their end address, with an address to run.
                string ranged = Path.Combine(output, "debug-savem-range.bin");
                {
                    var transfer = new BinWindow(() => core, true, ramTop + 16);
                    transfer.TestSet(ranged, (ramTop + 16).ToString("X5"), true,
                        last: (ramTop + 20).ToString("X5"), run: (ramTop + 17).ToString("X5"));
                    transfer.TestRun();
                }
                if (!File.ReadAllBytes(ranged).SequenceEqual(savedBin.Take(11).Concat(BitConverter.GetBytes(ramTop + 17).Take(3)).Concat(savedBin.Skip(14)))
                    || BinaryTransfer.ExecAddress(File.ReadAllBytes(ranged)) != ramTop + 17)
                    throw new Exception("BIN save by the end address did not write the same bytes with the run address");
                core.Write(ramTop + 16, new byte[5]);
                {
                    var transfer = new BinWindow(() => core, false, 0);
                    transfer.TestSet(headered, "00000", true);
                    transfer.TestRun();
                    if (transfer.Done != ramTop + 16)
                        throw new Exception("SAVEM header address was not used");
                }
                if (core.Dump(ramTop + 16, 5) is not [1, 2, 3, 4, 5])
                    throw new Exception("SAVEM BIN did not return to its own address");
                {
                    var transfer = new BinWindow(() => core, false, 0);
                    transfer.TestSet(rawBin, "C0000", false);
                    try {
                        transfer.TestRun();
                        throw new Exception("BIN load into ROM was accepted");
                    } catch (InvalidOperationException) { }
                }
                core.Write(ramTop, keep);
            } finally { debugger.Close(); }
            await Task.Delay(200);
            int capacity = core.InternalKB;
            form.TestPhysicalKey("RESET");
            if (core.InternalKB != capacity || (Native.e500_status(core.Handle) & 4) != 0)
                throw new Exception("RESET pin did not warm-reset the CPU");
            // ON+RESET hands the machine to the ROM own all-reset prompt; answering
            // N must leave it running, so the LCD has to differ from a plain reset.
            byte[] warm = core.Pixels.ToArray();
            form.TestAllReset();
            core.Refresh();
            if (core.Pixels.SequenceEqual(warm) || (Native.e500_status(core.Handle) & 4) != 0)
                throw new Exception("ON+RESET did not reach the all-reset prompt");
            await Task.Delay(100);
            Shot(form, "all-reset.png");
            Key("N");
            core.Run(4096000);
            if (core.InternalKB != capacity || (Native.e500_status(core.Handle) & 4) != 0)
                throw new Exception("Declining the all-reset did not resume the machine");
            // The cassette: CSAVE and CSAVE M come out as WAV files when their sound ends,
            // a BEEP does not, and the WAVs put back in are read by CLOAD and CLOAD M.
            await steps.Tape();
            await steps.Record();
            steps.Autosave(rom);
            if (form.TestFailure is string failure)
                throw new Exception("A command failed or the machine stopped during the test:\n" + failure);
            // Closed without saving: a test run never creates or overwrites the user's automatic save.
            File.WriteAllText(
                Path.Combine(output, "smoke-result.txt"),
                "PASS: ROM boot and trailer version display, BASIC calculation/program, "
                    + "CE-126P LPRINT paper, symbols, full-roll view and mid-line snapshot, snapshot restore, "
                    + "UI shifted input and fast multiline paste, LCD ROM-font text recognition, "
                    + "all physical key mappings/bounds, all appearances, "
                    + "case-only and screen-only views with their sizing edges, "
                    + "all six internal RAM files and card image roundtrips, card image attach/detach/snapshot rules, "
                    + "settings/dialog, Windows waveOut and its bounded backlog, focus-free toolbar, key input budget, "
                    + "modeless sub-windows, debug register/memory window with in-place hex editing, "
                    + "8- and 16-byte rows with per-8-byte checksums, BIN load/save, CSAVE/SAVE \"CAS:\"/CLOAD through WAV tapes, "
                    + "BASIC program save as text, .e500 (machine-code area and BASIC) save and load, MP4 recording, and UI renders.\n");
        } catch (Exception ex) {
            File.WriteAllText(Path.Combine(output, "smoke-result.txt"), ex.ToString());
            Environment.ExitCode = 1;
        }
        form.Close();
    }
    /// <summary>
    /// 1 回の試験で使うもの（メインウィンドウ、そのコア、結果を書くフォルダ）と、キーや文字の入力。
    /// Run の大きな段階はこのクラスのメソッドに分けてある（Run が順に呼ぶ）。
    /// </summary>
    /// <remarks>
    /// 各段階は、確認が通らなければメッセージ付きの <see cref="Exception"/> を投げる（<see cref="Run"/> が受けて
    /// smoke-result.txt に書く）。どれも UI のスレッドから呼ぶ。
    /// </remarks>
    /// <param name="form">試験のメインウィンドウ。</param>
    /// <param name="core">そのコア（試験の初めの <see cref="MainWindow.TestCore"/>）。</param>
    /// <param name="output">結果と画像を書くフォルダ（絶対パス）。</param>
    sealed class Steps(MainWindow form, Core core, string output)
    {
        /// <summary>キーを1回押して離す（ROM のキー走査に間に合う長さで）。</summary>
        /// <remarks>押して 100000 サイクル、離して 100000 サイクル本体を進める。</remarks>
        /// <param name="key">キーの名前（<see cref="Keyboard.Codes"/> のキー。<c>"BASIC"</c>・<c>"ON/BRK"</c> など）。</param>
        internal void Key(string key) {
            int code = Keyboard.Codes[key];
            core.Key(code, true);
            core.Run(100000);
            core.Key(code, false);
            core.Run(100000);
        }
        /// <summary>文字列を入力して ENTER を押す（MainWindow.TestText）。</summary>
        /// <param name="text">入力する文字列（PC のキーボードから 1 文字ずつ打つのと同じ）。</param>
        internal void Type(string text) => form.TestText(text);
        /// <summary>文字列を入力するだけで、ENTER は押さない（MainWindow.TestTypeOnly）。</summary>
        /// <param name="text">入力する文字列。</param>
        internal void Type2(string text) => form.TestTypeOnly(text);
        /// <summary>LCD に計算の答えの 3 が出ているか確かめる。</summary>
        /// <remarks>画面の文字のどこかに 3 があればよい（右端の桁かどうかは見ない）。</remarks>
        /// <exception cref="Exception">画面に 3 がないとき（ROM と RAM の容量、PC、画面の文字をメッセージに入れる）。</exception>
        internal void ExpectThree() {
            core.Refresh();
            string lcd = core.ScreenText();
            if (!lcd.Contains('3'))
                throw new Exception(
                    $"Expected result digit 3 missing from LCD (ROM {core.RomKB}KB, RAM {core.InternalKB}KB, "
                        + $"PC={Native.e500_reg(core.Handle, 9):X5}, "
                        + $"LCD={lcd.Replace(Environment.NewLine, " / ")})");
        }
        /// <summary>ウィンドウの絵を、結果のフォルダに name の PNG で書く。</summary>
        /// <param name="w">描くウィンドウ。</param>
        /// <param name="name">ファイル名（<c>"desktop.png"</c> など）。</param>
        internal void Shot(TopLevel w, string name) => Save(w, Path.Combine(output, name));
        /// <summary>
        /// 右クリックのメニュー、データのフォルダ、新しいバージョン、キーのダブルクリック、表示の切り替えと大きさ、
        /// 「画面」のウィンドウ（実機の LCD とコントラスト）、保存した表示の復元。
        /// </summary>
        /// <remarks>
        /// ウィンドウの位置を比べる確認は Windows のときだけ行う（ほかではウィンドウマネージャーが置き場所を決める）。
        /// 終わると通常の表示に戻し、ウィンドウの位置と大きさも初めと同じにする。
        /// </remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task WindowViews() {
            // The right-click menu carries every toolbar command, the speeds and the views.
            var surface = form.TestSurface;
            var menu = form.TestMenu();
            var menuTexts = menu.Items.OfType<MenuItem>().Select(i => i.Header as string ?? "").ToList();
            var missing = form.TestToolbar
                .Where(t => !t.StartsWith(L.T("速度", "Speed"), StringComparison.Ordinal) && !menuTexts.Contains(t))
                .ToList();
            if (missing.Count > 0)
                throw new Exception("Context menu lacks toolbar commands: " + string.Join(", ", missing));
            var speeds = menu.Items.OfType<MenuItem>().First(i => i.Header as string == L.T("速度", "Speed"));
            if (speeds.Items.Count != 4 || menuTexts.All(t => t != L.T("ウィンドウの表示", "Window")))
                throw new Exception("Context menu lacks the speeds or the views");
            if (form.TestMenuOwners.Any(c => c.ContextMenu is null))
                throw new Exception("Right-click does not open the menu");
            // The zip keeps its data beside the program; an installed copy (the
            // installer's marker beside it) keeps it per user, folders made up front.
            DataFolders();
            // New versions: GitHub's answer read offline, and the checks on what an update downloads.
            await NewVersions(menuTexts);
            // A double-click on a key is two keystrokes, not a change of window.
            var five = surface.Keys.First(k => k.Id == "5").Bounds;
            var fiveAt = surface.ToView(five.X + five.Width / 2, five.Y + five.Height / 2);
            Key("ON/BRK");
            core.Run(1024000);
            form.TestClickAt(fiveAt, 1);
            form.TestClickAt(fiveAt, 2);
            form.TestSettle();
            if (form.TestView != WindowView.Normal)
                throw new Exception("A double-click on a key changed the window");
            if (!core.ScreenText().Contains("55", StringComparison.Ordinal))
                throw new Exception(
                    "A double-click on a key did not type it twice: "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            Key("ON/BRK");
            core.Run(1024000);
            // Normal, case only, screen only, normal: the LCD stays where it is on the screen.
            var normalAt = form.Position;
            var normalSize = form.ClientSize;
            // Only Windows puts the window back where it was asked;
            // a window manager elsewhere may place it itself (WSLg).
            // 指定した位置にウィンドウを戻すのは Windows だけ。ほかではウィンドウマネージャーが自分で位置を決めることがある（WSLg）。
            bool At(PixelPoint want) => !OperatingSystem.IsWindows() || form.Position == want;
            // LCD の左上の、画面の上の位置（物理ピクセル）。
            PixelPoint Lcd() => surface.PointToScreen(surface.LcdArea.TopLeft);
            var lcd = Lcd();
            // 2 つの点の違いが、縦横とも 2 ピクセル以内か。
            static bool Near(PixelPoint a, PixelPoint b) => Math.Abs(a.X - b.X) <= 2 && Math.Abs(a.Y - b.Y) <= 2;
            var caseAt = surface.ToView(400, 30);
            form.TestClickAt(caseAt, 1);
            form.TestClickAt(caseAt, 2);
            await Task.Delay(1000);
            if (form.TestView != WindowView.Body
                || form.WindowDecorations != WindowDecorations.None
                || !form.TransparencyLevelHint.Contains(WindowTransparencyLevel.Transparent)
                || surface.ScreenOnly
                || !Near(Lcd(), lcd))
                throw new Exception(
                    $"Case-only window: {form.TestView} {form.WindowDecorations} LCD at {Lcd()} from {lcd}");
            if (Math.Abs(form.ClientSize.Width - (surface.ShownSize.Width * surface.Zoom + 12)) > 3)
                throw new Exception($"Case-only window {form.ClientSize} does not fit the case");
            Shot(form, "window-body.png");
            // The case's own outline is the sizing edge; inside it, and off it, is not.
            var caseArea = surface.PictureArea;
            var caseMiddle = new Point(caseArea.Left + caseArea.Width / 2, caseArea.Top + caseArea.Height / 2);
            var caseRight = new Point(caseArea.Right - 2, caseArea.Top + caseArea.Height / 2);
            if (!surface.Resizable
                || surface.EdgeAt(caseRight) != WindowEdge.East
                   || surface.EdgeAt(new Point(caseArea.Right - 2, caseArea.Bottom - 2)) != WindowEdge.SouthEast
                   || surface.EdgeAt(caseMiddle) is not null
                   || surface.EdgeAt(new Point(1, 1)) is not null)
                throw new Exception($"Case-only window sizing edges at {caseArea}");
            if (form.TestSettings.View != WindowView.Body
                || Math.Abs(form.TestSettings.ViewZoom - surface.Zoom) > 0.01
                || form.TestSettings.ViewLeft != form.Position.X)
                throw new Exception("Case-only view not kept in the settings");
            // Another case in the case-only view: the window fits it at the same zoom.
            {
                double zoom = surface.Zoom;
                // ウィンドウが、幅 width・高さ 400 のケースを同じ倍率で（縁 12 を足して）ちょうど収める大きさか。
                bool Fits(double width) =>
                    Math.Abs(form.ClientSize.Width - (width * zoom + 12)) <= 2
                    && Math.Abs(form.ClientSize.Height - (400 * zoom + 12)) <= 2
                    && Math.Abs(surface.Zoom - zoom) < 0.01;
                form.TestAppearance("PC-E650");
                await Task.Delay(1000);
                if (!Fits(809))
                    throw new Exception(
                        $"Case-only window {form.ClientSize} not refitted to the E650 case at zoom {zoom}");
                form.TestAppearance("PC-E500");
                await Task.Delay(1000);
                if (!Fits(775))
                    throw new Exception(
                        $"Case-only window {form.ClientSize} not refitted to the E500 case at zoom {zoom}");
                lcd = Lcd();
            }
            form.TestDoubleClick();
            await Task.Delay(1000);
            if (form.TestView != WindowView.Screen
                || !surface.ScreenOnly
                || form.TransparencyLevelHint.Count != 0
                || !Near(Lcd(), lcd)
                || Math.Abs(form.ClientSize.Width - surface.LcdArea.Width) > 3)
                throw new Exception(
                    $"Screen-only window: {form.TestView} {form.ClientSize} LCD at {Lcd()} from {lcd}");
            Shot(form, "window-screen.png");
            // Sizing by an edge of the picture keeps the glass's proportions,
            // and the side opposite the edge dragged.
            // 絵の端で大きさを変えても、ガラスの縦横の比と、つかんだ端の反対側は変わらない。
            // Windows only: elsewhere the window manager places the window in its own time,
            // and may not move it at all (WSLg).
            // Windows だけ：ほかではウィンドウの位置はウィンドウマネージャーが自分の都合で決め、動かさないこともある（WSLg）。
            if (OperatingSystem.IsWindows()) {
                var glass = surface.ShownSize;
                double s = form.RenderScaling;
                // ウィンドウの縦横の比がガラス（LCD）の比のままか（高さのずれが 2 以内）。
                bool Fits() =>
                    Math.Abs(form.ClientSize.Height - glass.Height * form.ClientSize.Width / glass.Width) <= 2;
                // ウィンドウの右端・下端の、画面の上の位置（物理ピクセル）。
                int Right() => form.Position.X + (int)Math.Round(form.ClientSize.Width * s);
                int Bottom() => form.Position.Y + (int)Math.Round(form.ClientSize.Height * s);
                // 絵の点 from を押し、画面の上で dx・dy（物理ピクセル）動かして離す。
                async Task Drag(Point from, int dx, int dy) {
                    var start = surface.PointToScreen(from);
                    form.TestPointerDown(from);
                    form.TestPointerMove(new PixelPoint(start.X + dx, start.Y + dy));
                    await Task.Delay(400);
                    form.TestPointerUp(new PixelPoint(start.X + dx, start.Y + dy));
                    await Task.Delay(100);
                }
                var bottomRight = new Point(surface.Bounds.Width - 2, surface.Bounds.Height - 2);
                if (surface.EdgeAt(bottomRight) != WindowEdge.SouthEast
                    || surface.EdgeAt(new Point(surface.Bounds.Width / 2, 2)) != WindowEdge.North)
                    throw new Exception("Screen-only window sizing edges");
                var b = (At: form.Position, Size: form.ClientSize);
                await Drag(new Point(surface.Bounds.Width - 2, surface.Bounds.Height / 2), (int)(180 * s), 0);
                if (!Fits()
                    || form.Position.X != b.At.X
                    || Math.Abs(form.ClientSize.Width - (b.Size.Width + 180)) > 2)
                    throw new Exception(
                        $"Screen-only sizing to the right: {form.Position} {form.ClientSize} from {b}");
                b = (form.Position, form.ClientSize);
                int bottom = Bottom();
                await Drag(new Point(surface.Bounds.Width / 2, 2), 0, (int)(-48 * s));
                if (!Fits() || Math.Abs(Bottom() - bottom) > 2 || form.ClientSize.Height < b.Size.Height + 40)
                    throw new Exception($"Screen-only sizing upwards: {form.Position} {form.ClientSize} from {b}");
                b = (form.Position, form.ClientSize);
                int right = Right();
                await Drag(new Point(2, surface.Bounds.Height / 2), (int)((b.Size.Width - 20) * s), 0);
                if (!Fits() || Math.Abs(Right() - right) > 2 || form.ClientSize.Width < glass.Width * 0.75 - 1)
                    throw new Exception(
                        $"Screen-only sizing from the left: {form.Position} {form.ClientSize} from {b}");
            }
            // The real display leaves a gap between two lit dots; packed, there is none.
            // Large, so that the gap is a whole pixel wide.
            {
                double wide = 1440;
                if (form.Screens.ScreenFromWindow(form) is { } screen)
                    wide = Math.Min(wide, Math.Floor(screen.WorkingArea.Width / screen.Scaling) - 40);
                form.Width = wide;
                form.Height = wide * 384 / 1440;
                await Task.Delay(400);
            }
            core.Refresh();
            // The first two lit dots side by side on the LCD (240x32 dots, row by row).
            // LCD（240×32 ドット、行ごと）で、横に並んで点いている最初の 2 ドット。
            int pair = Enumerable.Range(0, 240 * 32)
                .First(i => i % 240 < 239 && core.Pixels[i] != 0 && core.Pixels[i + 1] != 0);
            // 50 ミリ秒待ってウィンドウの絵を撮り、その 2 ドットの左のドットの中ほど（Center）と、右のドットとの境目（Gap）の
            // 明るさを読む。
            async Task<(int Center, int Gap)> Sample() {
                await Task.Delay(50);
                var light = Lights(form, surface);
                var dots = surface.DotArea;
                double w = dots.Width / 240, h = dots.Height / 32, y = dots.Y + (pair / 240 + 0.43) * h;
                return (light(dots.X + (pair % 240 + 0.41) * w, y), light(dots.X + (pair % 240 + 0.91) * w, y));
            }
            var display = (DisplayWindow)form.TestWindow("display");
            await Task.Delay(300);
            // What is picked is what is set, both ways. A radio button says it is picked before the other of its
            // group is let go; the contrast is left alone here, as moving it sets the LCD again.
            // どちら向きでも、選んだものになる。ラジオボタンは、同じ組のほかの選択が外れる前に選ばれたと知らせる。
            // コントラストを動かすと液晶の表示も入れ直されるので、ここでは動かさない。
            foreach (bool pick in (bool[])[false, true, false, true, false]) {
                display.TestLcd(pick);
                if (surface.RealLcd != pick || form.TestSettings.LcdDotLines != pick)
                    throw new Exception($"Display window: {(pick ? "Real" : "Standard")} was picked, but not set");
            }
            display.TestSet(false, LcdGlass.DefaultContrast);
            var packed = await Sample();
            display.TestSet(true, LcdGlass.DefaultContrast);
            var real = await Sample();
            Shot(form, "lcd-real.png");
            if (!surface.RealLcd || !form.TestSettings.LcdDotLines)
                throw new Exception("Display window did not turn the real LCD on");
            if (Math.Abs(packed.Gap - packed.Center) > 30 || real.Gap < real.Center + 100)
                throw new Exception($"LCD gap: packed {packed}, real {real}");
            // The legends that are off share the knob: faded out at the bottom, the
            // usual shade at 50, and at 100 the glass is black, off dots and all.
            // 色の明るさ（R+G+B）。
            static int Sum(System.Drawing.Color c) => c.R + c.G + c.B;
            var normalOff = LcdGlass.Colors(surface.Contrast, surface.RealLcd).Off;
            display.TestSet(false, 5);
            var fadedOff = LcdGlass.Colors(surface.Contrast, surface.RealLcd).Off;
            display.TestSet(false, 100);
            var black = LcdGlass.Colors(surface.Contrast, surface.RealLcd);
            if (surface.Contrast != 100
                || Sum(fadedOff) < Sum(normalOff) + 80
                || Sum(black.Lit) > 60
                || black.Unlit.A != 255
                || black.Off != black.Lit)
                throw new Exception(
                    $"Contrast for the legends: off {fadedOff} at 5, {normalOff} at 50; at 100 {black}");
            {
                int dark0 = Enumerable.Range(0, 240 * 32).First(i => core.Pixels[i] == 0);
                await Task.Delay(50);
                var dots = surface.DotArea;
                double darkX = dots.X + (dark0 % 240 + 0.5) * dots.Width / 240;
                double darkY = dots.Y + (dark0 / 240 + 0.5) * dots.Height / 32;
                int c = Lights(form, surface)(darkX, darkY);
                if (c > 80)
                    throw new Exception($"A dot that is off is {c} bright at contrast 100, not black");
            }
            display.TestSet(true, 100);
            var dark = await Sample();
            display.TestSet(true, 0);
            var faint = await Sample();
            if (form.TestSettings.LcdContrast != 0
                || !(dark.Center < real.Center - 20 && faint.Center > real.Center + 100))
                throw new Exception($"LCD contrast: 0 {faint}, 50 {real}, 100 {dark}");
            display.TestSet(false, LcdGlass.DefaultContrast);
            if (surface.RealLcd || form.TestSettings.LcdContrast != LcdGlass.DefaultContrast)
                throw new Exception("Display window did not go back to the default LCD");
            // Turned a quarter, the screen-only window stands upright at the same zoom, its edges
            // named as seen, and a recording's frame turns with it; turned back, it lies flat again.
            // 90 度回すと、画面だけのウィンドウは同じ倍率で縦長になり、端の向きも見たとおり、録画の絵も回る。戻すと横長に戻る。
            {
                var flat = form.ClientSize;
                var glass = surface.ShownSize;
                // ウィンドウが、絵（縦横を入れ替えたガラス）と同じ比で、画面の作業領域に入っているか。
                bool Upright() {
                    var c = form.ClientSize;
                    var area = form.Screens.ScreenFromWindow(form)?.WorkingArea;
                    double s = form.RenderScaling;
                    return Math.Abs(c.Height - c.Width * glass.Width / glass.Height) <= c.Height * 0.015 && area is { } a
                        && a.Contains(new PixelRect(form.Position, new PixelSize((int)(c.Width * s), (int)(c.Height * s))));
                }
                display.TestRotation(90);
                await Task.Delay(1000);
                if (form.TestSettings.Rotation != 90 || surface.Quarter != 1 || !Upright())
                    throw new Exception($"Turned 90 degrees, the screen-only window is {form.ClientSize} at {form.Position}, from {flat}");
                if (surface.EdgeAt(new Point(surface.Bounds.Width / 2, 2)) != WindowEdge.East)
                    throw new Exception("Turned 90 degrees, the glass's top edge is not the window's right");
                Shot(form, "window-screen-90.png");
                using (var frame = new RenderTargetBitmap(new PixelSize(320, 180))) {
                    // The legends and the dots alone (the glass fills the whole frame): they span the glass's length.
                    using (var g = frame.CreateDrawingContext())
                        surface.RenderFrame(g, new Size(320, 180), false);
                    var px = Bytes(frame);
                    var painted = Enumerable.Range(0, 320 * 180).Where(i => px[i * 4 + 3] != 0).ToArray();
                    int wide = painted.Max(i => i % 320) - painted.Min(i => i % 320) + 1;
                    int high = painted.Max(i => i / 320) - painted.Min(i => i / 320) + 1;
                    if (high < 150 || wide * 2 > high)
                        throw new Exception($"Turned 90 degrees, a recording's frame is {wide}x{high}, not upright");
                }
                display.TestRotation(0);
                await Task.Delay(1000);
                if (form.TestSettings.Rotation != 0 || surface.Quarter != 0
                    || Math.Abs(form.ClientSize.Width - form.ClientSize.Height * glass.Width / glass.Height) > form.ClientSize.Width * 0.015)
                    throw new Exception($"Turned back, the screen-only window is {form.ClientSize}, not the glass's shape");
            }
            display.TestView(WindowView.Normal);
            await Task.Delay(500);
            if (form.TestView != WindowView.Normal
                || !At(normalAt)
                || Math.Abs(form.ClientSize.Width - normalSize.Width) > 1
                || Math.Abs(form.ClientSize.Height - normalSize.Height) > 1
                || form.WindowDecorations != WindowDecorations.Full
                || surface.ScreenOnly)
                throw new Exception(
                    $"Back to normal: {form.TestView} {form.Position} {form.ClientSize} "
                        + $"from {normalAt} {normalSize}");
            if (surface.Resizable || form.TestSettings.View != WindowView.Normal)
                throw new Exception("Normal view still sized by the picture, or not kept in the settings");
            display.Close();
            // At start-up the saved view comes back at its zoom and place; a place
            // off every screen is not used, the view and zoom still are.
            var work = (form.Screens.Primary ?? form.Screens.All[0]).WorkingArea;
            await form.TestRestoreView(form.TestSettings with {
                View = WindowView.Screen,
                ViewZoom = 2,
                ViewLeft = work.X + 10,
                ViewTop = work.Y + 10
            });
            await Task.Delay(100);
            if (form.TestView != WindowView.Screen
                || Math.Abs(surface.Zoom - 2) > 0.02
                || !At(new PixelPoint(work.X + 10, work.Y + 10)))
                throw new Exception(
                    $"Saved view not restored: {form.TestView} zoom {surface.Zoom} at {form.Position}");
            await form.TestRestoreView(form.TestSettings with {
                View = WindowView.Screen,
                ViewZoom = 1.5f,
                ViewLeft = -100000,
                ViewTop = -100000
            });
            await Task.Delay(100);
            if ((OperatingSystem.IsWindows() && form.Position.X <= -100000 / 2)
                || Math.Abs(surface.Zoom - 1.5) > 0.02)
                throw new Exception($"Saved view restored off the screens: {form.Position} zoom {surface.Zoom}");
            form.TestSetView(WindowView.Normal);
            await Task.Delay(500);
            if (!At(normalAt)
                || Math.Abs(form.ClientSize.Width - normalSize.Width) > 1
                || Math.Abs(form.ClientSize.Height - normalSize.Height) > 1)
                throw new Exception("Normal window not back after a restored view");
        }
        /// <summary>データのフォルダ：zip 版はプログラムの横、インストール版は利用者ごと。</summary>
        /// <remarks>
        /// 一時フォルダの中に作った見せかけのプログラムのフォルダで <see cref="AppFolders"/> を確かめ、
        /// 最後にこのビルド自身のデータのフォルダも確かめる。一時フォルダは消す（消せなくても失敗にしない）。
        /// </remarks>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal void DataFolders() {
            // Outside the output folder, which a sync client may hold on to.
            string scratch = Path.Combine(Path.GetTempPath(), "pce500-folders-" + Guid.NewGuid().ToString("N"));
            string program = Path.Combine(scratch, "program"), local = Path.Combine(scratch, "local");
            Directory.CreateDirectory(program);
            if (AppFolders.IsInstalled(program) || AppFolders.Data(program, local) != program)
                throw new Exception("A zip copy does not keep its data beside itself");
            File.WriteAllText(Path.Combine(program, AppFolders.Marker), "");
            string data = AppFolders.Data(program, local);
            if (!AppFolders.IsInstalled(program) || data != Path.Combine(local, "PockeComE500"))
                throw new Exception("An installed copy's data is not per user: " + data);
            AppFolders.Prepare(data);
            if (!AppFolders.Folders.All(f => Directory.Exists(Path.Combine(data, f))))
                throw new Exception("The data folders were not made");
            // This build itself: run from an installed copy, its data is per user.
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dataRoot = AppFolders.Installed
                ? Path.Combine(localData, "PockeComE500")
                : AppFolders.Program();
            if (form.TestRoot != Path.TrimEndingDirectorySeparator(dataRoot))
                throw new Exception(
                    $"Data in {form.TestRoot}, not {dataRoot} (installed: {AppFolders.Installed})");
            try {
                Directory.Delete(scratch, true);
            } catch (IOException) { }
        }
        /// <summary>新しいバージョンの確認：GitHub の応答の読み取り、お知らせ、ダウンロードの確認、更新のしかた、スキップ。</summary>
        /// <remarks>
        /// ネットワークには出ない。GitHub の応答は文字列で作り、ダウンロードの代わりに <see cref="MemoryStream"/> を使う。
        /// 終わった後も、v99.1.2 をスキップしたことがメインウィンドウの設定（<see cref="MainWindow.TestSettings"/>）に残る。
        /// </remarks>
        /// <param name="menuTexts">右クリックのメニューの項目の文字（「新しいバージョンを確認...」があるか見る）。</param>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task NewVersions(List<string> menuTexts) {
            // GitHub の最新リリースの応答（JSON）を作る：タグ tag、リリースのページ url（TAG はタグに置き換える）、pre はプレリリースか。
            string Answer(
                string tag,
                string url = "https://github.com/litchi-gh/pc-e500_emulator_pockecom/releases/tag/TAG",
                bool pre = false
            ) =>
                $$"""{"tag_name":"{{tag}}","name":"PC-E500 Emulator","html_url":"{{url.Replace("TAG", tag)}}","prerelease":{{(pre ? "true" : "false")}},"draft":false,"body":"## Changes\n- one"}""";
            var newer = UpdateCheck.Parse(Answer("v99.1.2"));
            // The notes come with Windows line breaks, for the text box.
            if (newer is null
                || newer.Version != new Version(99, 1, 2)
                || !UpdateCheck.IsNewer(newer)
                || !newer.Notes.Contains("## Changes\r\n- one", StringComparison.Ordinal)
                || !newer.Url.EndsWith("/v99.1.2", StringComparison.Ordinal))
                throw new Exception("A newer release was not read: " + newer);
            var same = UpdateCheck.Parse(Answer("v" + UpdateCheck.Current));
            if (same is null
                || UpdateCheck.IsNewer(same)
                || UpdateCheck.Parse(Answer("v99.0.0", pre: true)) is not null
                || UpdateCheck.Parse(Answer("nightly")) is not null)
                throw new Exception(
                    "The running version, a prerelease or a tag that is no version was taken for an update");
            if (UpdateCheck.Parse(Answer("v99.0.0", "https://example.com/TAG"))!.Url != UpdateCheck.Releases)
                throw new Exception("A release page off this repository would be opened");
            // Dot segments are no way out of the repository either.
            string dotted = UpdateCheck.Releases + "/../../../other/repo/releases";
            if (UpdateCheck.Parse(Answer("v99.0.0", dotted))!.Url != UpdateCheck.Releases)
                throw new Exception("A page of another repository, reached through ../, would be opened");
            if (form.TestUpdateNotice.Visible)
                throw new Exception("An update is announced before any check");
            form.TestShowUpdate(newer);
            await Task.Delay(50);
            var notice = form.TestUpdateNotice;
            if (!notice.Visible || !notice.InMenu || !notice.Text.Contains("v99.1.2", StringComparison.Ordinal))
                throw new Exception($"Update not announced: {notice}");
            {
                var installed = new UpdateWindow(newer, UpdateWay.Installer);
                installed.Show(form);
                await Task.Delay(300);
                try {
                    if (OperatingSystem.IsWindows()
                        && !Texts(installed).Any(t => t.Contains("setup.exe", StringComparison.Ordinal)))
                        throw new Exception("The installed copy is told to unpack the zip");
                    if (!Buttons(installed).Contains(L.T("インストール", "Install")))
                        throw new Exception("The installed copy has no Install button");
                    Shot(installed, "update-install.png");
                } finally { installed.Close(); }
            }
            {
                var zip = new UpdateWindow(newer);
                zip.Show(form);
                await Task.Delay(300);
                try {
                    if (Buttons(zip).Contains(L.T("インストール", "Install")))
                        throw new Exception("The zip copy offers to install");
                    Shot(zip, "update.png");
                } finally { zip.Close(); }
            }
            // Release files: only this repository's downloads, with GitHub's SHA-256.
            {
                string hash = new('a', 64);
                // リリースのファイル 1 つ分の JSON（名前、ダウンロードの URL、大きさ 5 バイト、digest）。
                string Asset(string name, string url, string digest) =>
                    $$"""{"name":"{{name}}","browser_download_url":"{{url}}","size":5,"digest":"{{digest}}"}""";
                string download = UpdateCheck.Releases + "/download/";
                string withFiles = Answer("v99.1.2").TrimEnd('}') + ",\"assets\":[" + string.Join(",",
                    Asset(
                        "PC-E500-Emulator-99.1.2-win-x64-setup.exe",
                        download + "v99.1.2/PC-E500-Emulator-99.1.2-win-x64-setup.exe",
                        "sha256:" + hash.ToUpperInvariant()),
                    Asset(
                        "PC-E500-Emulator-99.1.2-linux-x64.tar.gz",
                        download + "v99.1.2/PC-E500-Emulator-99.1.2-linux-x64.tar.gz",
                        ""),
                    Asset(
                        "evil-win-x64-setup.exe",
                        "https://example.com/evil-win-x64-setup.exe",
                        "sha256:" + hash),
                    Asset(
                        "dots-win-x64-setup.exe",
                        download + "../../../../other/repo/releases/download/x/dots-win-x64-setup.exe",
                        "sha256:" + hash)) + "]}";
                var r = UpdateCheck.Parse(withFiles)!;
                if (r.Files is not { Count: 2 }
                    || r.File(UpdateCheck.WindowsSetup) is not { Sha256: var setupSha, Size: 5 }
                    || setupSha != hash
                    || r.File(UpdateCheck.LinuxArchive)?.Sha256 is not null)
                    throw new Exception(
                        "Release files were not read, or a file off this repository was kept: "
                            + string.Join(", ", r.Files?.Select(f => f.Url) ?? []));
                // A tag that is not a plain version is not taken: it also names the install.sh fetched.
                if (UpdateCheck.Parse(Answer("v1.2.3/../../main")) is not null)
                    throw new Exception("A tag with a path in it was taken");
                string sums = $"{hash} *PC-E500-Emulator-99.1.2-win-x64.zip\n"
                    + $"{new string('b', 64)} *PC-E500-Emulator-99.1.2-linux-x64.tar.gz\n";
                if (UpdateCheck.HashIn("PC-E500-Emulator-99.1.2-linux-x64.tar.gz", sums) != new string('b', 64)
                    || UpdateCheck.HashIn("other.zip", sums) is not null)
                    throw new Exception("The SHA-256 list was not read");
                // A download is kept only when its size and SHA-256 match.
                string folder = Path.Combine(Path.GetTempPath(), $"pce500-update-test-{Environment.ProcessId}");
                Directory.CreateDirectory(folder);
                try {
                    byte[] content = "hello"u8.ToArray();
                    byte[] contentSha = System.Security.Cryptography.SHA256.HashData(content);
                    string good = Convert.ToHexString(contentSha).ToLowerInvariant();
                    string target = Path.Combine(folder, "x.bin");
                    await UpdateCheck.SaveVerified(
                        new MemoryStream(content), content.Length, good, target, null, CancellationToken.None);
                    if (!File.Exists(target) || !File.ReadAllBytes(target).SequenceEqual(content))
                        throw new Exception("A matching download was not kept");
                    foreach (var (size, sha) in new[] { (5L, new string('0', 64)), (6L, good) }) {
                        string bad = Path.Combine(folder, "bad.bin");
                        try {
                            await UpdateCheck.SaveVerified(
                                new MemoryStream(content), size, sha, bad, null, CancellationToken.None);
                            throw new Exception("A download that does not match was kept");
                        } catch (InvalidDataException) { }
                        if (File.Exists(bad) || File.Exists(bad + ".part"))
                            throw new Exception("A download that does not match was left on disk");
                    }
                    // Installer only for the installed copy that is this program;
                    // a source build never updates itself.
                    string program = Path.Combine(folder, "program");
                    Directory.CreateDirectory(program);
                    if (UpdateCheck.Way(r, program, program) != UpdateWay.Page)
                        throw new Exception("The zip copy would be updated in place");
                    File.WriteAllText(Path.Combine(program, AppFolders.Marker), "");
                    if (OperatingSystem.IsWindows()
                        && (UpdateCheck.Way(r, program, program) != UpdateWay.Installer
                            || UpdateCheck.Way(r, program, folder) != UpdateWay.Page
                            || UpdateCheck.Way(newer, program, program) != UpdateWay.Page))
                        throw new Exception("The way to update is wrong");
                } finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
            }
            // Skipped, it stays quiet on the next automatic check.
            form.TestSkipUpdate();
            if (form.TestUpdateNotice.Visible
                || form.TestUpdateNotice.InMenu
                || form.TestSettings.SkippedUpdate != "v99.1.2")
                throw new Exception("Skipped update still announced");
            form.TestShowUpdate(newer);
            if (form.TestUpdateNotice.Visible)
                throw new Exception("A skipped version was announced again");
            if (!menuTexts.Contains(L.T("新しいバージョンを確認...", "Check for a new version...")))
                throw new Exception("No way to check for a new version from the menu");
        }
        /// <summary>「プログラム読込」：CE-140F を通す BASIC のテキスト、直接 RAM に入れる BASIC、BIN。</summary>
        /// <remarks>
        /// CE-140F のフォルダを出力先の load-drive にし、中のファイルを消してから使う。途中で <see cref="SerialPort"/>、
        /// <see cref="DirectLoadMatchesRom"/>、<see cref="CallAddress"/> を呼ぶ。終わると CE-140F はつないだままにし、
        /// ON/BRK を押しておく。
        /// </remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task LoadPrograms() {
            var driveNames = new[] {
                ("my prog.bas", "MYPROG.BAS"),
                ("長い名前.txt", "LOAD.TXT"),
                ("con.bas", "_CON.BAS"),
                ("abcdefghijk.basic", "ABCDEFGH.BAS"),
                ("game", "GAME.BAS"),
            };
            foreach (var (pc, drive) in driveNames)
                if (ProgramLoader.DriveName(pc) != drive)
                    throw new Exception($"{pc} became {ProgramLoader.DriveName(pc)} on the CE-140F, not {drive}");
            string drivePath = Path.Combine(output, "load-drive");
            // Emptied, not removed: OneDrive can hold the folder itself for a while.
            Directory.CreateDirectory(drivePath);
            foreach (var file in Directory.GetFiles(drivePath))
                File.Delete(file);
            form.TestApplyHardware(form.TestSettings with {
                DiskEnabled = true,
                DiskReadOnly = false,
                DiskFolder = drivePath
            });
            string source = Path.Combine(output, "my prog.bas");
            File.WriteAllText(source, "10 PRINT 4321*2\r\n");
            Key("ON/BRK");
            core.Run(1024000);
            Type2("JUNK");
            // A text goes straight into RAM, made into the machine's form out of sight; nothing is put in the drive's
            // folder. A second load meanwhile is refused.
            // テキストは見えない本体で変換して RAM に直接入れ、CE-140F のフォルダには何も置かない。その間の別の読み込みは断る。
            var first = form.TestLoadFile(source, true);
            try {
                await form.TestLoadFile(source);
                throw new Exception("A second load began before the first had ended");
            } catch (InvalidOperationException) { }
            string said = await first;
            core.Run(768000);
            if (!said.Contains(L.T("直接", "straight"), StringComparison.Ordinal) || Directory.GetFiles(drivePath).Length > 0)
                throw new Exception("The BAS file did not go straight into RAM: " + said);
            // Byte for byte what the same machine's own LOAD gives. 同じ本体の LOAD と、1 バイトも違わない。
            byte[] direct = BasicImage.Saved(core) ?? [];
            File.Copy(source, Path.Combine(drivePath, "MYPROG.BAS"));
            Type("LOAD \"X:MYPROG.BAS\"");
            core.Run(768000 * 3);
            if (direct.Length == 0 || !direct.AsSpan().SequenceEqual(BasicImage.Saved(core)))
                throw new Exception("A text made into tokens out of sight differs from LOAD");
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("8642", StringComparison.Ordinal))
                throw new Exception(
                    "The loaded BASIC program did not run: "
                        + said
                        + " / "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            await SaveProgram();
            // The file window's check box: Windows' dialog takes it and gives it back as set.
            if (OperatingSystem.IsWindows()
                && (!FileDialogs.TestPrepare(drivePath, true) || FileDialogs.TestPrepare(drivePath, false)))
                throw new Exception("The file window's check box did not read back as it was set");
            // "Run after loading" types RUN itself.
            string runSource = Path.Combine(output, "run me.bas");
            File.WriteAllText(runSource, "10 PRINT 1357*3\r\n");
            said = await form.TestLoadFile(runSource, true);
            core.Run(768000 * 4);
            if (!said.Contains(L.T("実行します", "running"), StringComparison.Ordinal)
                || !core.ScreenText().Contains("4071", StringComparison.Ordinal))
                throw new Exception(
                    "Load and run did not run the program: "
                        + said
                        + " / "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            // The 15-pin serial port (COM:): what PRINT #1 sends reaches the PC with the end of line and
            // the end-of-file code, the window shows it, and a program sent from the PC goes in with LOAD "COM:".
            // 15 ピンのシリアル：PRINT #1 が行末と EOF 付きで PC に届き、ウィンドウに出る。PC から送ったプログラムを LOAD "COM:" で読める。
            await SerialPort(runSource);
            // A program the machine saved goes straight into RAM: with the CE-140F
            // taken away and the machine at its menu, nothing typed, it is the
            // program RUN finds. The one in memory before (8642) is replaced.
            Type("SAVE \"X:SAVED.BAS\"");
            core.Run(768000 * 4);
            string saved = Path.Combine(drivePath, "SAVED.BAS");
            if (!File.Exists(saved) || !BasicImage.IsSaved(File.ReadAllBytes(saved)))
                throw new Exception("SAVE did not give a file in the machine's own form");
            await form.TestLoadFile(source);
            core.Run(768000 * 3);
            // Byte for byte what LOAD typed at the prompt gives: the blocks and the pointer in internal RAM.
            DirectLoadMatchesRom(saved);
            form.TestApplyHardware(form.TestSettings with {
                DiskEnabled = false
            });
            Key("MENU");
            core.Run(1024000);
            said = await form.TestLoadFile(saved);
            if (!said.Contains(L.T("直接", "straight"), StringComparison.Ordinal))
                throw new Exception("A saved program did not go straight into RAM: " + said);
            Key("BASIC");
            core.Run(1024000);
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("4071", StringComparison.Ordinal))
                throw new Exception(
                    "The program put straight into RAM did not run: "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            // Run after loading types RUN itself.
            Type("CLS");
            said = await form.TestLoadFile(saved, true);
            core.Run(768000 * 2);
            if (!core.ScreenText().Contains("4071", StringComparison.Ordinal))
                throw new Exception(
                    "Loading straight into RAM with run did not run it: "
                        + said
                        + " / "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            // A .e500 holds the BASIC program and the machine-code area: taken out, read back the same, and
            // loaded with the area given back, it widens the area again, writes the code and RUNs the program.
            // .e500 は BASIC のプログラムと機械語エリア：取り出して読み直すと同じ。エリアを返してから読み込むと、エリアを広げ直し、機械語を書いて RUN する。
            {
                byte[] code = [0x9a, 0x01, 0x02];
                form.TestReserveMachineCode(0x100);
                core.Write(0xbfb00, [.. code, .. new byte[0xfd]]);
                var taken = ProgramPackage.Take(core);
                var back = ProgramPackage.Parse(taken.ToBytes());
                if (back.AreaSize != 0x100 || !back.Code.SequenceEqual(code)
                    || !back.Basic.SequenceEqual(BasicImage.Saved(core) ?? []) || back.Basic.Length == 0)
                    throw new Exception(".e500 did not hold the machine-code area and the BASIC program");
                string package = Path.Combine(output, "package.e500");
                File.WriteAllBytes(package, taken.ToBytes());
                form.TestReserveMachineCode(0);
                core.Write(0xbfb00, new byte[3]);
                Type("CLS");
                said = await form.TestLoadFile(package, true);
                form.TestSettle();
                core.Run(768000 * 2);
                if (MachineCodeArea.Read(core) is not { Size: 0x100 } || !core.Dump(0xbfb00, 3).SequenceEqual(code)
                    || !core.ScreenText().Contains("4071", StringComparison.Ordinal))
                    throw new Exception(
                        ".e500 did not widen the area, write the code and run the program: "
                            + said
                            + " / "
                            + core.ScreenText().Replace(Environment.NewLine, " / "));
                // Loaded again into the area as it is, the 00h left out at the end clear what was there.
                // 今の大きさのエリアにもう一度読み込むと、省いてある終わりの 00h で、そこにあったバイトが消える。
                core.Write(0xbfb00, Enumerable.Repeat((byte)0xff, 0x100).ToArray());
                said = await form.TestLoadFile(package, false);
                form.TestSettle();
                if (!core.Dump(0xbfb00, 0x100).SequenceEqual([.. code, .. new byte[0xfd]]))
                    throw new Exception(".e500 left old bytes in the machine-code area: " + said);
                // package.e500 stays for the browser version's test (tests/loader.test.mjs).
                string broken = Path.Combine(output, "broken.e500");
                File.WriteAllBytes(broken, taken.ToBytes()[..^1]);
                try {
                    await form.TestLoadFile(broken);
                    throw new Exception("A cut .e500 was loaded");
                } catch (InvalidDataException) { }
                form.TestReserveMachineCode(0);
            }
            // A text needs no CE-140F; one with an error is refused with the ROM's message, and the program stays.
            // テキストは CE-140F がなくても読める。エラーのあるものは ROM のメッセージで断り、プログラムはそのまま。
            await form.TestLoadFile(source);
            byte[] stays = BasicImage.Saved(core) ?? [];
            string tooLong = Path.Combine(output, "too long.bas");
            File.WriteAllText(tooLong, "10 PRINT \"" + new string('X', 300) + "\"\r\n");
            try {
                await form.TestLoadFile(tooLong);
                throw new Exception("A line too long was loaded");
            } catch (InvalidOperationException ex) when (ex.Message.Contains("overflow", StringComparison.Ordinal)) { }
            if (stays.Length == 0 || !stays.AsSpan().SequenceEqual(BasicImage.Saved(core)))
                throw new Exception("A program that could not be loaded changed the one in memory");
            // A kind of file that cannot be loaded is refused. 読み込めない種類のファイルは断る。
            string picture = Path.Combine(output, "picture.png");
            File.WriteAllBytes(picture, [0x89, 0x50, 0x4e, 0x47, 0, 1, 2, 3]);
            try {
                await form.TestLoadFile(picture);
                throw new Exception("A picture was loaded as a program");
            } catch (InvalidDataException) { }
            form.TestApplyHardware(form.TestSettings with {
                DiskEnabled = true
            });
            int ramTop = 0xc0000 - core.InternalKB * 1024;
            string bin = Path.Combine(output, "poke.bin");
            // A BIN with the SAVE M header: four bytes DE AD BE EF to address to, with no run address.
            // SAVE M のヘッダー付きの BIN：アドレス to に DE AD BE EF の 4 バイト、実行アドレスなし。
            void Bin(int to) => File.WriteAllBytes(bin, [
                0xff, 0x00, 0x06, 0x01, 0x10, 4, 0, 0, (byte)to, (byte)(to >> 8), (byte)(to >> 16),
                0xff, 0xff, 0xff, 0x00, 0x0f, 0xde, 0xad, 0xbe, 0xef
            ]);
            // Over the slot header and the variables (in use): refused, nothing written.
            int used = ramTop + 0x80;
            byte[] untouched = core.Dump(used, 4);
            Bin(used);
            try {
                await form.TestLoadFile(bin);
                throw new Exception("A BIN over the BASIC blocks in use was written");
            } catch (InvalidDataException) { }
            if (!core.Dump(used, 4).AsSpan().SequenceEqual(untouched))
                throw new Exception("A refused BIN changed the RAM");
            // Below the RAM there is (a mirror of it): refused.
            if (core.InternalKB < 256) {
                Bin(ramTop - 0x100);
                try {
                    await form.TestLoadFile(bin);
                    throw new Exception("A BIN below the RAM was written onto its mirror");
                } catch (InvalidDataException) { }
            }
            // Into the free space: written (the question answered "load as it is").
            var gap = RamLayout.Internal(core).First(r => r.Kind == RegionKind.Free && r.Size >= 0x100);
            int at = gap.Start + 0x40;
            byte[] keep = core.Dump(at, 4);
            Bin(at);
            said = await form.TestLoadFile(bin);
            if (core.Dump(at, 4) is not [0xde, 0xad, 0xbe, 0xef])
                throw new Exception("A BIN with the SAVE M header was not written to its address: " + said);
            core.Write(at, keep);
            // Where to CALL a BIN. The code: a data byte, then MV A,5Ah / MV [data],A /
            // RC / RETF, entered one byte in. With "run after loading", the run address
            // in the header is CALLed at once; with none, a guess from the bytes is asked
            // about first (Yes in a test) and CALLed; without it, only said. The one
            // CALL &H... into it in the BASIC program is taken as sure.
            await CallAddress(at, bin);
            // A BIN without a header: its address is asked for, first the one its name gives; an Intel HEX says its own.
            // ヘッダーのない BIN は番地を聞く（名前が番地なら、それが初めの値）。Intel HEX は中に番地がある。
            string bare = Path.Combine(output, $"{at:X5}.bin"), hexFile = Path.Combine(output, "code.ihx");
            File.WriteAllBytes(bare, [1, 2, 3, 4]);
            said = await form.TestLoadFile(bare);
            if (core.Dump(at, 4) is not [1, 2, 3, 4])
                throw new Exception("A BIN without a header was not written to the address given: " + said);
            File.WriteAllBytes(hexFile, IntelHex.Write(at, [5, 6, 7, 8]));
            said = await form.TestLoadFile(hexFile);
            if (core.Dump(at, 4) is not [5, 6, 7, 8])
                throw new Exception("An Intel HEX was not written to its address: " + said);
            // A state loaded while a question waits: what was asked about is not done to the machine as it is then.
            // 質問に答えるあいだに状態を読み込んだら、前の本体について聞いたことはしない。
            string before = Path.Combine(output, "before-question.e500state");
            core.Write(at, keep);
            core.Save(before);
            form.AskMachineCode = _ => {
                form.Drop(before).GetAwaiter().GetResult();
                return ProgramLoader.Answer.No;
            };
            try {
                await form.TestLoadFile(hexFile);
                throw new Exception("A load went on into another machine");
            } catch (OperationCanceledException) { } finally { form.AskMachineCode = null; }
            if (!core.Dump(at, 4).AsSpan().SequenceEqual(keep))
                throw new Exception("A cancelled load wrote to the machine");
            // Settings changed elsewhere close the settings window, whose copy would undo them.
            // ほかの所で設定を変えたら、設定のウィンドウ（古い写しを持つ）は閉じる。
            form.TestWindow("settings");
            foreach (bool on in new[] { !form.TestSettings.TopMost, form.TestSettings.TopMost }) {
                form.TestMenu().Items.OfType<MenuItem>().First(i => i.Header as string == L.T("常に手前に表示", "Always on top"))
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                if (form.TestSettings.TopMost != on || form.TestHasWindow("settings"))
                    throw new Exception("The settings window stayed open with an old copy of the settings");
            }
            Key("ON/BRK");
            core.Run(1024000);
        }
        /// <summary>BASIC の RUN（bit 2）か PRO（bit 4）の表示になるまで BASIC キーを押す。</summary>
        /// <param name="bit">e500_symbols(0) のビット。</param>
        /// <exception cref="Exception">4 回押してもならないとき。</exception>
        void BasicMode(int bit) {
            for (int i = 0; i < 4 && (Native.e500_symbols(core.Handle, 0) & bit) == 0; i++) {
                Key("BASIC");
                core.Run(512000);
            }
            if ((Native.e500_symbols(core.Handle, 0) & bit) == 0)
                throw new Exception("Tape: BASIC did not reach the mode " + bit);
        }
        /// <summary>WAV を、実物のテープの録音のようにする：角を丸め、雑音を足し、上下を反転し、16 ビットのステレオにする。</summary>
        /// <param name="wav">8 ビット・モノラルの WAV（<see cref="TapeWav.Write"/> が書いたもの）。</param>
        /// <returns>16 ビット・ステレオの WAV。</returns>
        static byte[] RoughCopy(byte[] wav) {
            int count = wav.Length - 44;
            var file = new byte[44 + count * 4];
            wav.AsSpan(0, 44).CopyTo(file);
            BitConverter.TryWriteBytes(file.AsSpan(4), 36 + count * 4);
            BitConverter.TryWriteBytes(file.AsSpan(22), (short)2);
            BitConverter.TryWriteBytes(file.AsSpan(28), 44100 * 4);
            BitConverter.TryWriteBytes(file.AsSpan(32), (short)4);
            BitConverter.TryWriteBytes(file.AsSpan(34), (short)16);
            BitConverter.TryWriteBytes(file.AsSpan(40), count * 4);
            var noise = new Random(1);
            double level = 0;
            for (int i = 0; i < count; i++) {
                // About a 50 us time constant, as a recorder's top end rolls off.
                level += ((wav[44 + i] - 128) / 128.0 - level) * 0.37;
                double s = -0.4 * level + 0.05 + (noise.NextDouble() - 0.5) * 0.06;
                BitConverter.TryWriteBytes(file.AsSpan(44 + i * 4), (short)(s * 32767));
                BitConverter.TryWriteBytes(file.AsSpan(46 + i * 4), (short)(s * 0.8 * 32767));
            }
            return file;
        }
        /// <summary>カセットを動かしながら、本体を最長 seconds 秒（0.1 秒ずつ）進める。</summary>
        /// <param name="seconds">進める長さの上限（エミュレータの秒）。</param>
        /// <param name="until">これが true になったら止める。</param>
        /// <returns>録音から見つけたファイル（なければ null）。</returns>
        TapeFile? RunTape(double seconds, Func<bool>? until = null) {
            TapeFile? found = null;
            for (int i = 0; i < seconds * 10 && until?.Invoke() != true; i++) {
                core.Run(76800);
                found ??= form.TestCassette.Tick(core, _ => { });
                if (found is not null && until is null)
                    break;
            }
            return found;
        }
        /// <summary>
        /// カセット：CSAVE、SAVE "CAS:"、OPEN "CAS:"、CSAVE M が音の終わりで WAV のファイルになり、BEEP はならないこと。その WAV を
        /// 「プログラム読込」でテープとして入れると、CLOAD、LOAD "CAS:"、CLOAD M が読み戻すこと（実物の録音のような WAV も）。
        /// データのファイルは、テープを入れるだけで LOAD を打たないこと。
        /// </summary>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task Tape() {
            var cassette = form.TestCassette;
            Key("ON/BRK");
            core.Run(512000);
            BasicMode(2);
            Type("BEEP 3");
            if (RunTape(3) is not null)
                throw new Exception("Tape: a BEEP came out as a tape file");
            BasicMode(4);
            Type("NEW");
            Type("10 PRINT 6*7");
            Type("20 END");
            BasicMode(2);
            Type("CSAVE \"TT\"");
            var basic = RunTape(40) ?? throw new Exception("Tape: CSAVE did not come out as a file");
            if (basic.Kind != 2 || basic.Name != "TT")
                throw new Exception($"Tape: CSAVE came out as kind {basic.Kind}, name {basic.Name}");
            string basicWav = Path.Combine(output, "tape-basic.wav");
            File.WriteAllBytes(basicWav, TapeWav.Write(basic.Pulses));
            RunTape(6);
            BasicMode(4);
            Type("NEW");
            BasicMode(2);
            string said = await form.TestLoadFile(basicWav);
            if (cassette.TapeName != "tape-basic.wav" || !said.Contains("CLOAD", StringComparison.Ordinal))
                throw new Exception("Tape: the WAV was not put in with CLOAD typed: " + said);
            RunTape(60, () => cassette.TapeName is null);
            if (cassette.TapeName is not null)
                throw new Exception("Tape: the tape did not play to its end");
            RunTape(1);
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("42", StringComparison.Ordinal))
                throw new Exception("Tape: CLOAD did not bring the program back: " + core.ScreenText().Replace(Environment.NewLine, " / "));
            // A recording of a real tape: rounded edges, noise, upside down, 16-bit stereo.
            string roughWav = Path.Combine(output, "tape-rough.wav");
            File.WriteAllBytes(roughWav, RoughCopy(File.ReadAllBytes(basicWav)));
            BasicMode(4);
            Type("NEW");
            BasicMode(2);
            await form.TestLoadFile(roughWav);
            RunTape(60, () => cassette.TapeName is null);
            RunTape(1);
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("42", StringComparison.Ordinal))
                throw new Exception("Tape: a rough recording did not CLOAD: " + core.ScreenText().Replace(Environment.NewLine, " / "));
            // SAVE "CAS:" writes 256-byte blocks; LOAD "CAS:" reads them back.
            Type("SAVE \"CAS:TX\"");
            var text = RunTape(60) ?? throw new Exception("Tape: SAVE \"CAS:\" did not come out as a file");
            if (text.Kind != 4 || text.Name != "TX")
                throw new Exception($"Tape: SAVE \"CAS:\" came out as kind {text.Kind}, name {text.Name}");
            string textWav = Path.Combine(output, "tape-text.wav");
            File.WriteAllBytes(textWav, TapeWav.Write(text.Pulses));
            RunTape(6);
            BasicMode(4);
            Type("NEW");
            BasicMode(2);
            said = await form.TestLoadFile(textWav);
            if (!said.Contains("LOAD \"CAS:TX\"", StringComparison.Ordinal))
                throw new Exception("Tape: LOAD \"CAS:\" was not typed: " + said);
            RunTape(60, () => cassette.TapeName is null);
            RunTape(1);
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("42", StringComparison.Ordinal))
                throw new Exception("Tape: LOAD \"CAS:\" did not bring the program back: " + core.ScreenText().Replace(Environment.NewLine, " / "));
            // A data file (OPEN ... FOR OUTPUT) is only put in: LOAD would never find it.
            BasicMode(4);
            Type("NEW");
            Type("10 OPEN \"CAS:DT\" FOR OUTPUT AS #2");
            Type("20 PRINT #2,\"X\"");
            Type("30 CLOSE");
            BasicMode(2);
            Type("RUN");
            var data = RunTape(60) ?? throw new Exception("Tape: OPEN \"CAS:\" did not come out as a file");
            string dataWav = Path.Combine(output, "tape-data.wav");
            File.WriteAllBytes(dataWav, TapeWav.Write(data.Pulses));
            RunTape(6);
            said = await form.TestLoadFile(dataWav);
            if (data.Kind != 4 || !said.Contains("FOR INPUT", StringComparison.Ordinal) || said.Contains("LOAD", StringComparison.Ordinal))
                throw new Exception($"Tape: a data file (kind {data.Kind}) was not just put in: " + said);
            form.TestCassette.Eject(core);
            // CSAVE M from a free stretch of RAM, which is then wiped and read back by CLOAD M.
            var free = RamLayout.Internal(core).First(r => r.Kind == RegionKind.Free && r.End - r.Start >= 0x400);
            int at = free.Start + 0x200;
            byte[] bytes = [.. Enumerable.Range(0, 16).Select(i => (byte)(0xa5 ^ i * 17))];
            core.Write(at, bytes);
            Type($"CSAVE M \"MM\",&H{at:X5},&H{at + 15:X5}");
            var memory = RunTape(40) ?? throw new Exception("Tape: CSAVE M did not come out as a file");
            if (memory.Kind != 1 || memory.Name != "MM")
                throw new Exception($"Tape: CSAVE M came out as kind {memory.Kind}, name {memory.Name}");
            string memoryWav = Path.Combine(output, "tape-memory.wav");
            File.WriteAllBytes(memoryWav, TapeWav.Write(memory.Pulses));
            RunTape(6);
            core.Write(at, new byte[16]);
            said = await form.TestLoadFile(memoryWav);
            if (!said.Contains("CLOAD M", StringComparison.Ordinal))
                throw new Exception("Tape: CLOAD M was not typed: " + said);
            RunTape(60, () => cassette.TapeName is null);
            RunTape(1);
            if (!core.Dump(at, 16).SequenceEqual(bytes))
                throw new Exception("Tape: CLOAD M did not bring the bytes back: " + Convert.ToHexString(core.Dump(at, 16)));
        }
        /// <summary>「BASIC保存」：RAM のプログラムをテキストにし、CE-140F で読み直すと同じ中間コードに戻る。</summary>
        /// <remarks><see cref="LoadPrograms"/> から、CE-140F をつないだ状態で呼ぶ。終わるとプログラムは消える。</remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        async Task SaveProgram() {
            string source = Path.Combine(output, "save me.bas");
            File.WriteAllText(source,
                "10 *ST:A$=\"HI\":REM X\r\n20 IF A$=\"HI\" THEN GOTO *ST\r\n30 GOSUB 10:PRINT USING \"##\";5\r\n");
            await form.TestLoadFile(source);
            core.Run(768000 * 3);
            byte[] program = BasicImage.Saved(core) ?? throw new Exception("Save BASIC: no program found");
            var (text, lost) = BasicText.Text(program);
            string shown = System.Text.Encoding.Latin1.GetString(text);
            if (lost != 0 || !shown.StartsWith("10 *ST:", StringComparison.Ordinal) || !shown.Contains("GOTO *ST", StringComparison.Ordinal))
                throw new Exception($"Save BASIC: wrong text ({lost} lost): " + shown.Replace("\r\n", " / "));
            string saved = Path.Combine(output, "saved program.bas");
            File.WriteAllBytes(saved, text);
            Type("NEW");
            await form.TestLoadFile(saved);
            core.Run(768000 * 3);
            if (BasicImage.Saved(core) is not { } again || !again.SequenceEqual(program))
                throw new Exception("Save BASIC: the saved text did not load back to the same program: " + shown.Replace("\r\n", " / "));
            Type("NEW");
        }
        /// <summary>
        /// SHIFT をゲームのボタンとして押す：PC の Shift だけを押している間は本体の SHIFT も押したまま、
        /// 画面の SHIFT はキーを押したままのときと長押しでは、ボタンを離すと離れる（短いクリックだけなら次のキーまで）。
        /// </summary>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task ShiftAsButton() {
            form.TestPcShift(true);
            form.TestRunCycles(76800);
            if (!form.TestPcShiftHeld)
                throw new Exception("The PC's Shift alone did not hold the machine's SHIFT");
            // A cursor key under the held Shift leaves SHIFT down when it comes up.
            form.TestRepeatKey(PcKey.Left);
            form.TestRunCycles(76800);
            form.TestRelease(PcKey.Left);
            form.TestRunCycles(76800);
            if (!form.TestPcShiftHeld)
                throw new Exception("SHIFT held by the PC's Shift came up with a cursor key");
            form.TestPcShift(false);
            form.TestSettle();
            if (form.TestPcShiftHeld)
                throw new Exception("The machine's SHIFT stayed down after the PC's Shift came up");
            form.TestPhysicalKey("SHIFT");
            if (!form.TestClickedHeld("SHIFT"))
                throw new Exception("A short click on SHIFT did not keep it down for the next key");
            form.TestPhysicalKey("SHIFT");
            form.TestRepeat(MainWindow.TestKey, 'A');
            form.TestPhysicalKey("SHIFT");
            bool stuck = form.TestClickedHeld("SHIFT");
            form.TestRelease(MainWindow.TestKey);
            if (stuck)
                throw new Exception("SHIFT clicked while a key was held stayed down after the button came up");
            await form.TestPressPhysicalKey("SHIFT", 600);
            if (form.TestClickedHeld("SHIFT"))
                throw new Exception("SHIFT held down with the mouse stayed down after the button came up");
            form.TestSettle();
            Key("ON/BRK");
            core.Run(1024000);
        }
        /// <summary>「録画」：本体を 2 秒動かして録り、MP4 のファイルになる。</summary>
        /// <remarks>Windows 以外で ffmpeg がなければ飛ばす。</remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task Record() {
            if (!VideoEncoder.Available())
                return;
            string video = Path.Combine(output, "record.mp4");
            Type("BEEP 3");
            await form.TestRecord(2, video);
            byte[] head = File.ReadAllBytes(video)[..12];
            long size = new FileInfo(video).Length;
            if (System.Text.Encoding.ASCII.GetString(head, 4, 4) != "ftyp" || size < 10000)
                throw new Exception($"Record: no MP4 came out ({size} bytes)");
        }
        /// <summary>15 ピンのシリアル（COM:）：PC への送信、ウィンドウの表示、PC からの LOAD "COM:"。</summary>
        /// <remarks>
        /// <see cref="LoadPrograms"/> から呼ぶ。PC をつないで確かめ、外してから、<paramref name="runSource"/> を
        /// 「読み込んだら実行する」で読み直す（後の確認が前提にするプログラムに戻すため）。
        /// </remarks>
        /// <param name="runSource">最後に読み直す BASIC のテキストのファイル（1357*3 を表示するもの）。</param>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task SerialPort(string runSource) {
            form.TestSio(true);
            if (!core.SioConnected)
                throw new Exception("Serial: the PC did not plug in");
            Type("OPEN \"COM:\":PRINT #1,\"HELLO SERIAL\";CHR$(182);CHR$(92):CLOSE");
            form.TestRunCycles(768000);
            string sent = System.Text.Encoding.Latin1.GetString(form.TestSioReceived.ToArray());
            if (!sent.Contains("HELLO SERIAL\xb6\x5c\r\x1a", StringComparison.Ordinal))
                throw new Exception("Serial: PRINT #1 did not reach the PC: " + sent.Replace("\r", "\\r"));
            var sio = (SioWindow)form.TestWindow("sio");
            await Task.Delay(300);
            try {
                sio.TestRefresh();
                if (!sio.TestReceived.Contains("HELLO SERIALｶ¥", StringComparison.Ordinal))
                    throw new Exception("Serial: the window does not show what came: " + sio.TestReceived);
            } finally { sio.Close(); }
            if (core.SioSend(SioText.ForMachine(core, "10 PRINT 2468*2\n20 END\n")) == 0)
                throw new Exception("Serial: nothing queued for the machine");
            Type("LOAD \"COM:\"");
            form.TestRunCycles(768000 * 2);
            if (core.SioPending != 0)
                throw new Exception($"Serial: LOAD \"COM:\" left {core.SioPending} bytes untaken");
            Type("RUN");
            core.Run(768000);
            if (!core.ScreenText().Contains("4936", StringComparison.Ordinal))
                throw new Exception(
                    "Serial: the program sent with LOAD \"COM:\" did not run: "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            string serialItem = L.T("15ピン通信（シリアル）...", "15-pin serial...");
            if (form.TestMenu().Items.OfType<MenuItem>().All(i => i.Header as string != serialItem))
                throw new Exception("Serial: the menu lacks the 15-pin serial window");
            form.TestSio(false);
            form.TestSioReceived.Clear();
            if (core.SioConnected)
                throw new Exception("Serial: the PC did not unplug");
            // Back to the program the steps below expect (4071).
            // 下のテストが前提にするプログラム（4071）に戻す。
            await form.TestLoadFile(runSource, true);
            core.Run(768000 * 4);
        }
        /// <summary>直接 RAM に入れたプログラムが ROM の LOAD と同じになるか確かめる。</summary>
        /// <remarks>
        /// 状態を before-direct.e500state に保存し、BASIC で LOAD "X:SAVED.BAS" した結果と、
        /// <see cref="BasicImage.Load"/> で入れた結果を <see cref="BasicImage.TestImage"/> で比べる。最後に保存した状態に戻す。
        /// CE-140F のフォルダに SAVED.BAS があることが前提。
        /// </remarks>
        /// <param name="saved">本体が SAVE した BASIC のファイル（CE-140F のフォルダの SAVED.BAS）。</param>
        /// <exception cref="Exception">直接入れられないか、ブロックやプログラムのポインタが LOAD と違うとき。</exception>
        internal void DirectLoadMatchesRom(string saved) {
            string pre = Path.Combine(output, "before-direct.e500state");
            core.Save(pre);
            Type("LOAD \"X:SAVED.BAS\"");
            core.Run(768000 * 4);
            byte[] viaRom = BasicImage.TestImage(core);
            core.Load(pre);
            if (!BasicImage.Load(core, File.ReadAllBytes(saved)))
                throw new Exception("The saved program was not put straight into RAM");
            if (!BasicImage.TestImage(core).AsSpan().SequenceEqual(viaRom))
                throw new Exception("Straight into RAM differs from LOAD in the blocks or the program pointer");
            core.Load(pre);
        }
        /// <summary>BIN を CALL する番地：ヘッダーの実行アドレス、推定、BASIC のプログラムの CALL。</summary>
        /// <remarks>
        /// <paramref name="at"/> から 9 バイトのコード（データ 1 バイトと MV A,5Ah / MV [at],A / RC / RETF）を置いて確かめ、
        /// 最後にその 9 バイトを元に戻す。<see cref="LoadPrograms"/> から呼ぶ。RAM には caller.bas のプログラムが残る。
        /// </remarks>
        /// <param name="at">コードを置く番地（RAM の空いているところ）。CALL する番地は <c>at + 1</c>。</param>
        /// <param name="bin">BIN を書くファイルのパス（何度も書き直す）。</param>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task CallAddress(int at, string bin) {
            string said;
            int code = at, entry = code + 1;
            byte[] keepCode = core.Dump(code, 9);
            byte[] body = [
                0x00, 0x08, 0x5a, 0xa8, (byte)code, (byte)(code >> 8), (byte)(code >> 16), 0x9f, 0x07
            ];
            // The code as a BIN with the SAVE M header and the run address exec.
            // コードを、SAVE M のヘッダーと実行アドレス exec を付けた BIN にする。
            void Ml(int exec) => File.WriteAllBytes(bin, [
                0xff, 0x00, 0x06, 0x01, 0x10, (byte)body.Length, 0, 0,
                (byte)code, (byte)(code >> 8), (byte)(code >> 16),
                    (byte)exec, (byte)(exec >> 8), (byte)(exec >> 16), 0x00, 0x0f, .. body
                ]);
            string call = $"CALL &H{entry:X5}";
            Ml(entry);
            Type("CLS");
            said = await form.TestLoadFile(bin, true);
            core.Run(768000 * 2);
            if (core.Dump(code, 1)[0] != 0x5a || !said.Contains(call, StringComparison.Ordinal))
                throw new Exception(
                    "The run address in the header was not CALLed: "
                        + said
                        + " / "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            Ml(0xffffff);
            said = await form.TestLoadFile(bin);
            core.Run(768000);
            if (core.Dump(code, 1)[0] != 0 || !said.Contains($"{entry:X5}h", StringComparison.Ordinal))
                throw new Exception(
                    "Without run after loading, a BIN was run, or where to CALL it was not said: " + said);
            said = await form.TestLoadFile(bin, true);
            core.Run(768000 * 2);
            if (core.Dump(code, 1)[0] != 0x5a || !said.Contains(call, StringComparison.Ordinal))
                throw new Exception("The guessed entry was not CALLed: " + said);
            string caller = Path.Combine(output, "caller.bas");
            File.WriteAllText(caller, $"10 POKE &HBFE03,0:{call}\r\n");
            await form.TestLoadFile(caller);
            core.Run(768000 * 3);
            if (!BasicImage.CallAddresses(core).Contains(entry))
                throw new Exception("CALL &H... was not found in the BASIC program");
            said = await form.TestLoadFile(bin);
            string fromProgram = L.T("（BASIC のプログラムの CALL）", " (the CALL in the BASIC program)");
            if (!said.Contains(call + fromProgram, StringComparison.Ordinal))
                throw new Exception("The CALL in the BASIC program was not taken: " + said);
            core.Write(code, keepCode);
        }
        /// <summary>自動電源 OFF：止めていれば電源が切れず、有効なら自動で切れる。</summary>
        /// <remarks>
        /// 本体の時間で最大 700 秒ずつ、2 回動かす（1 秒は 768000 サイクル）。最後は ON/BRK で電源を入れ直し、
        /// 自動電源 OFF は有効のまま残す。
        /// </remarks>
        /// <exception cref="Exception">止めていたのに電源が切れたとき、有効なのに切れないとき、ON で電源が入らないとき。</exception>
        internal void AutoPowerOff() {
            // 本体の電源が切れているか（e500_status の bit0）。
            bool Off() => (Native.e500_status(core.Handle) & 1) != 0;
            // 本体の時間で 1 秒ずつ、最大 limit 秒動かし、電源が切れた秒数を返す（切れなければ -1）。
            int SecondsToOff(int limit) {
                for (int s = 1; s <= limit; s++) {
                    form.TestRunCycles(768000);
                    form.TestKeepPowerOn();
                    if (Off())
                        return s;
                }
                return -1;
            }
            form.TestApplyHardware(form.TestSettings with {
                AutoPowerOff = false
            });
            Key("ON/BRK");
            core.Run(1024000);
            if (SecondsToOff(700) is int held and >= 0)
                throw new Exception($"The machine switched off after {held} s with the auto power off held off");
            form.TestApplyHardware(form.TestSettings with {
                AutoPowerOff = true
            });
            if (SecondsToOff(700) is int gone and < 0)
                throw new Exception("The machine never switched itself off with the auto power off on");
            Key("ON/BRK");
            core.Run(1024000);
            if (Off())
                throw new Exception("ON did not wake the machine after its auto power off");
            Key("ON/BRK");
            core.Run(1024000);
        }
        /// <summary>ステータスバー：状態、各部の欄、速度、常に手前、表示の切り替え。</summary>
        /// <remarks>終わると速度は 1x、常に手前は切、表示は通常に戻っている。</remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task StatusBar() {
            var bar = form.TestStatusBar;
            form.TestRefresh();
            var fields = bar.TestParts.ToList();
            string[] wanted = [L.T("実行中", "Running"), "ROM Ver.", "CE-140F", "CE-126P"];
            foreach (var w in wanted)
                if (!fields.Any(f => f.Text.Contains(w, StringComparison.Ordinal)))
                    throw new Exception($"The status bar has no field with {w}: " + bar.Text);
            if (fields.First(f => f.Text.Contains("CE-140F", StringComparison.Ordinal)).Click is null)
                throw new Exception("The CE-140F field does nothing when clicked");
            bar.TestClick(L.T("実行中", "Running"));
            form.TestRefresh();
            if (!form.TestPaused || !bar.Text.Contains(L.T("一時停止", "Paused"), StringComparison.Ordinal))
                throw new Exception("Clicking the state did not pause: " + bar.Text);
            bar.TestClick(L.T("一時停止", "Paused"));
            form.TestRefresh();
            if (form.TestPaused)
                throw new Exception("Clicking the paused state did not resume");
            foreach (var (field, key) in new[] { ("CE-140F", "disk"), ("CE-126P", "printer") }) {
                bar.TestClick(field);
                if (!form.TestHasWindow(key))
                    throw new Exception($"Clicking {field} in the status bar did not open its window");
                await Task.Delay(200);
                form.TestWindow(key).Close();
            }
            // The speed lives in the status bar now: clicked, it goes round 0.5x, 1x, 2x, 4x.
            // ステータスバーを描き直し、速度の欄の文字（「速度 1x」など。欄がなければ空文字列）を返す。
            string Speed() {
                form.TestRefresh();
                return bar.TestParts.Select(f => f.Text)
                    .FirstOrDefault(t => t.StartsWith(L.T("速度", "Speed"), StringComparison.Ordinal)) ?? "";
            }
            if (Speed() != L.T("速度 1x", "Speed 1x"))
                throw new Exception("The status bar does not show the speed: " + bar.Text);
            if (form.TestToolbar.Any(t => t.StartsWith(L.T("速度", "Speed"), StringComparison.Ordinal)))
                throw new Exception("The speed is still on the toolbar");
            bar.TestClick(L.T("速度", "Speed"));
            if (Speed() != L.T("速度 2x", "Speed 2x"))
                throw new Exception("Clicking the speed did not go to 2x: " + Speed());
            bar.TestClick(L.T("速度", "Speed"));
            Speed();
            bar.TestClick(L.T("速度", "Speed"));
            Speed();
            bar.TestClick(L.T("速度", "Speed"));
            if (Speed() != L.T("速度 1x", "Speed 1x"))
                throw new Exception("Four clicks did not bring the speed back to 1x: " + Speed());
            // Always on top follows the setting at once.
            form.TestApplyHardware(form.TestSettings with {
                TopMost = true
            });
            if (!form.Topmost)
                throw new Exception("Always on top was not applied");
            form.TestApplyHardware(form.TestSettings with {
                TopMost = false
            });
            if (form.Topmost)
                throw new Exception("Always on top stayed after it was cleared");
            form.TestSetView(WindowView.Screen);
            if (bar.IsVisible)
                throw new Exception("The status bar stayed in the screen-only view");
            await Task.Delay(800);
            form.TestSetView(WindowView.Normal);
            if (!bar.IsVisible)
                throw new Exception("The status bar did not come back with the normal view");
            await Task.Delay(500);
        }
        /// <summary>機械語エリア：確保、表示、解放、BIN を読むときの問い合わせ。</summary>
        /// <remarks>
        /// 初めに機械語エリアがないこと（大きさ 0）が前提。BIN を読むときの問い合わせには
        /// <see cref="MainWindow.AskMachineCode"/> で答え、最後に null に戻す。終わると機械語エリアは大きさ 0 に戻っている。
        /// </remarks>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき（初めから機械語エリアが確保されているときも）。</exception>
        internal async Task ReserveMachineCode() {
            Key("ON/BRK");
            core.Run(1024000);
            if ((Native.e500_symbols(core.Handle, 0) & 6) == 0) {
                Key("BASIC");
                core.Run(1024000);
            }
            if (MachineCodeArea.Read(core) is not { Size: 0 })
                throw new Exception("A machine-code area was reserved before the test");
            // Its window shows the map and closes with its Close button (it once stayed open).
            {
                var mlWindow = new MachineCodeWindow(RamLayout.Internal(core), 0, 0x1000);
                mlWindow.Show(form);
                await Task.Delay(200);
                var closeButton = mlWindow.GetLogicalDescendants()
                        .OfType<Button>()
                        .FirstOrDefault(b => b.Content as string == L.T("閉じる", "Close"))
                    ?? throw new Exception("The machine-code area window has no Close button");
                closeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(100);
                if (mlWindow.IsVisible)
                    throw new Exception("The machine-code area window did not close with its Close button");
            }
            string said = form.TestReserveMachineCode(0x1000);
            if (MachineCodeArea.Read(core) is not { Start: 0xbec00, Size: 0x1000 })
                throw new Exception(
                    "The machine-code area did not become 1000h bytes: "
                        + said
                        + " / "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            if ((Native.e500_symbols(core.Handle, 0) & 6) == 0)
                throw new Exception(
                    "Not back at BASIC after reserving the machine-code area: "
                        + core.ScreenText().Replace(Environment.NewLine, " / "));
            form.TestRefresh();
            if (!form.TestStatus.Contains(L.T("機械語 4KB", "ML 4KB"), StringComparison.Ordinal))
                throw new Exception("The status bar does not show the machine-code area: " + form.TestStatus);
            Type("1+2");
            ExpectThree();
            form.TestReserveMachineCode(0);
            if (MachineCodeArea.Read(core) is not { Size: 0 })
                throw new Exception("Size 0 did not give the machine-code area back");
            try {
                form.TestReserveMachineCode(0x7ffff);
                throw new Exception("A machine-code area larger than the RAM was accepted");
            } catch (InvalidOperationException) { }
            // A machine-code BIN outside the area: asked; Yes reserves from its start
            // up and writes it once that is done, No writes it as it is, Cancel writes
            // nothing; inside the area, nothing is asked.
            {
                const int at = 0xbec00;
                byte[] payload = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];
                string mlBin = Path.Combine(output, "ml-offer.bin");
                File.WriteAllBytes(mlBin, [
                    0xff, 0x00, 0x06, 0x01, 0x10, 8, 0, 0, at & 0xff, (at >> 8) & 0xff, at >> 16,
                    0xff, 0xff, 0xff, 0x00, 0x0f, .. payload
                ]);
                string? asked = null;
                var answer = ProgramLoader.Answer.Cancel;
                form.AskMachineCode = q => { asked = q; return answer; };
                core.Write(at, new byte[8]);
                try {
                    await form.TestLoadFile(mlBin);
                    throw new Exception("Cancel still loaded the BIN");
                } catch (OperationCanceledException) { }
                if (asked is null || core.Dump(at, 8).Any(v => v != 0))
                    throw new Exception(
                        "A BIN outside the machine-code area was written without asking, or after Cancel");
                asked = null;
                answer = ProgramLoader.Answer.Yes;
                string said2 = await form.TestLoadFile(mlBin);
                if (asked is null
                    || MachineCodeArea.Read(core) is not { Start: at, Size: 0x1000 }
                    || !core.Dump(at, 8).SequenceEqual(payload))
                    throw new Exception(
                        "Yes did not reserve the area and then load the BIN: " + said2 + " / " + form.TestStatus);
                if ((Native.e500_symbols(core.Handle, 0) & 6) == 0)
                    throw new Exception("Not back at BASIC after reserving for a BIN");
                asked = null;
                core.Write(at, new byte[8]);
                await form.TestLoadFile(mlBin);
                if (asked is not null || !core.Dump(at, 8).SequenceEqual(payload))
                    throw new Exception("A BIN inside the machine-code area asked, or was not written");
                form.TestReserveMachineCode(0);
                asked = null;
                answer = ProgramLoader.Answer.No;
                core.Write(at, new byte[8]);
                await form.TestLoadFile(mlBin);
                if (asked is null
                    || MachineCodeArea.Read(core) is not { Size: 0 }
                    || !core.Dump(at, 8).SequenceEqual(payload))
                    throw new Exception("No did not load the BIN as it is");
                core.Write(at, new byte[8]);
                form.AskMachineCode = null;
            }
            Key("ON/BRK");
            core.Run(1024000);
        }
        /// <summary>残像：消えたドットが薄れていくこと、ドットの動き、実機に近い残像。</summary>
        /// <remarks>
        /// 時刻（秒）を <see cref="PocketView.UpdateLcd(double)"/> に渡して進めるので、実時間は待たない。
        /// 状態を afterimage.e500state に保存して何度も戻す。終わると残像を切る。
        /// </remarks>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal void Afterimage() {
            var lcd = form.TestSurface;
            string blankState = Path.Combine(output, "afterimage.e500state");
            Key("ON/BRK");
            core.Run(1024000);
            core.Save(blankState);
            Type2("8888");
            core.Refresh();
            lcd.SetAfterimage(true);
            lcd.UpdateLcd(1000);
            core.Load(blankState);
            core.Refresh();
            lcd.UpdateLcd(1000.016);
            int fading = -1;
            for (int i = 0; i < 240 * 32; i++)
                if (core.Pixels[i] == 0 && lcd.TestShade(i) is > 0 and < 255) {
                    fading = i;
                    break;
                }
            if (fading < 0)
                throw new Exception("No dot was on its way off one frame after it went off");
            lcd.UpdateLcd(1001);
            for (int i = 0; i < 240 * 32; i++)
                if (lcd.TestShade(i) != (core.Pixels[i] != 0 ? 255 : 0))
                    throw new Exception($"Dot {i} still between on and off a second later");
            // Motion: a dot stepping left beside letters that stay put, and a band
            // of every other dot stepping a dot, slide over as long as the last step took.
            // (The surface draws the share of time each dot was on, Core.Duty.)
            var dots = core.Duty;
            // core.Duty を消して試験の絵を描く：x 96 の縦線（行 8〜15）、行 12 の x star の点、
            // 行 28 の x 0〜159 に 1 ドットおきの帯（band が奇数なら 1 ドットずらす）。
            void Picture(int star, int band) {
                Array.Clear(dots);
                for (int y = 8; y < 16; y++)
                    dots[y * 240 + 96] = 255;
                dots[12 * 240 + star] = 255;
                for (int x = 0; x < 160; x++)
                    if ((x + band) % 2 == 0)
                        dots[28 * 240 + x] = 255;
            }
            Picture(100, 0);
            lcd.UpdateLcd(2000);
            lcd.UpdateLcd(2001);
            Picture(99, 1);
            lcd.UpdateLcd(2001.2);
            if (lcd.TestSliding != 0)
                throw new Exception($"{lcd.TestSliding} dots slid on the first step after a still");
            Picture(98, 0);
            if (!lcd.UpdateLcd(2001.4))
                throw new Exception("Nothing on its way after a step");
            int sliding = lcd.TestSliding;
            if (sliding < 80)
                throw new Exception($"Only {sliding} dots slid on the second step (star and band of 80)");
            lcd.UpdateLcd(2001.5);
            if (lcd.TestSliding != sliding)
                throw new Exception("Dots stopped sliding half way through the step");
            lcd.UpdateLcd(2001.61);
            if (lcd.TestSliding != 0)
                throw new Exception($"{lcd.TestSliding} dots still sliding after the step's time");
            // A whole line of text at once is not a move.
            Array.Clear(dots);
            for (int x = 0; x < 60; x++)
                dots[2 * 240 + x] = 255;
            lcd.UpdateLcd(2001.7);
            if (lcd.TestSliding != 0)
                throw new Exception("Text slid");
            core.Refresh();
            lcd.UpdateLcd(2002);
            // The real-like afterimage: the dots the LCD's scan took on fade out as
            // the filmed glass does, still part way a frame after, gone a second after.
            // 実機に近い残像：走査が点けたドットは、1 フレーム後はまだ途中、1 秒後には消えている。
            lcd.SetAfterimage(true, true);
            core.Load(blankState);
            Type2("8888");
            core.Refresh();
            core.Run(100000);
            core.Refresh();
            lcd.UpdateLcd(3000);
            var lit = Enumerable.Range(0, 240 * 32).Where(i => core.Scan[i] == 255).ToArray();
            if (lit.Length == 0 || lit.Any(i => lcd.TestShade(i) != 255))
                throw new Exception("The real-like afterimage did not start from the dots on");
            core.Load(blankState);
            core.Refresh();
            lcd.UpdateLcd(3000.016);
            var gone = lit.Where(i => core.Pixels[i] == 0).ToArray();
            if (!gone.Any(i => lcd.TestShade(i) is > 0 and < 255))
                throw new Exception("No dot was on its way off one frame after it went off (real-like)");
            core.Refresh();
            lcd.UpdateLcd(3001);
            core.Refresh();
            lcd.UpdateLcd(3002);
            var settled = Enumerable.Range(0, 240 * 32).Select(i => lcd.TestShade(i)).ToArray();
            lcd.SetAfterimage(false);
            lcd.SetAfterimage(true, true);
            core.Refresh();
            lcd.UpdateLcd(3003);
            for (int i = 0; i < 240 * 32; i++)
                if (settled[i] != lcd.TestShade(i))
                    throw new Exception($"Dot {i} still fading two seconds later (real-like)");
            lcd.SetAfterimage(false);
            form.TestRefresh();
        }
        /// <summary>コントローラーの組み込みのプリセットの名前が、表示の言語に従うこと。</summary>
        /// <remarks>表示の言語を <see cref="L.Set"/> で切り替えて確かめ、最後は日本語（ja）に戻す。</remarks>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal void PresetNames() {
            var names = PadConfig.BuiltinNames;
            try {
                L.Set("en");
                var english = PadConfig.Defaults();
                L.Set("ja");
                english.NameBuiltins();
                if (english.Presets[0].Name != names[0].Ja
                    || english.Presets[1].Name != names[1].Ja
                    || english.Active != names[0].Ja)
                    throw new Exception(
                        "English preset names not shown in Japanese: "
                            + $"{string.Join(", ", english.Presets.Select(p => p.Name))}, active {english.Active}");
                var mine = PadConfig.Defaults();
                mine.Presets.Add(new() {
                    Name = names[1].En, Map = new() {
                        ["A"] = "SPACE"
                    }
                });
                L.Set("en");
                mine.NameBuiltins();
                if (mine.Presets[0].Name != names[0].En
                    || mine.Active != names[0].En
                    || mine.Presets[1].Name != names[1].Ja
                    || mine.Presets[2].Map.Count != 1)
                    throw new Exception(
                        "Japanese preset names not shown in English: "
                            + $"{string.Join(", ", mine.Presets.Select(p => p.Name))}, active {mine.Active}");
            } finally { L.Set("ja"); }
        }
        /// <summary>設定のウィンドウ：そこに出さない設定が適用後もそのまま残ること、開けないフォルダの拒否、LCD の見た目。</summary>
        /// <remarks>
        /// 設定のウィンドウを開いて確かめ、hardware-settings.png を撮って閉じる。CE-140F は出力先の apply-disk に
        /// つないでから確かめ、最後に外す。
        /// </remarks>
        /// <param name="settings">ウィンドウに見せる設定（Run が組み立てたもの）。</param>
        /// <returns>確認が終わると完了するタスク。</returns>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal async Task SettingsDialog(HardwareSettings settings) {
            var dialog = new SettingsWindow(settings, core.StandardRamKB, Path.Combine(output, "memory-roundtrip"));
            dialog.Show(form);
            await Task.Delay(300);
            try {
                if (dialog.TestOver(settings) != settings)
                    throw new Exception("Hardware dialog values mismatch");
                // Settings the dialog does not show come through an apply as they are.
                if (dialog.TestOver(settings with {
                    PrinterConnected = false
                }).PrinterConnected)
                    throw new Exception("Hardware dialog reset the CE-126P connection");
                // A folder that cannot be opened refuses the settings and leaves the
                // drive on the folder it had.
                {
                    string good = Path.Combine(output, "apply-disk"), bad = Path.Combine(output, "apply-disk.txt");
                    Directory.CreateDirectory(good);
                    File.WriteAllText(bad, "not a folder");
                    core.MountDisk(good, false);
                    try {
                        form.TestApplyHardware(form.TestSettings with {
                            DiskEnabled = true,
                            DiskFolder = bad
                        });
                        throw new Exception("Settings with a file as the CE-140F folder were applied");
                    } catch (IOException) { }
                    if ((Native.e500_disk_status(core.Handle) & 1) == 0 || form.TestSettings.DiskFolder == bad)
                        throw new Exception("A refused CE-140F folder unmounted the drive or was kept");
                    // The same with a new memory layout: refused before anything is switched.
                    int internalKB = form.TestSettings.InternalKB;
                    try {
                        form.TestApplyHardware(form.TestSettings with {
                            InternalKB = internalKB == 64 ? 32 : 64,
                            DiskEnabled = true,
                            DiskFolder = bad
                        });
                        throw new Exception("A new RAM size with a file as the CE-140F folder was applied");
                    } catch (IOException) { }
                    if ((Native.e500_disk_status(core.Handle) & 1) == 0
                        || form.TestSettings.DiskFolder == bad
                        || form.TestSettings.InternalKB != internalKB
                        || form.TestCore != core)
                        throw new Exception("A refused CE-140F folder with a new RAM size changed the machine");
                    core.MountDisk(null, false);
                }
                // The LCD's look belongs to the display window now.
                var look = dialog.TestOver(settings with {
                    LcdDotLines = true,
                    LcdContrast = 80
                });
                if (!look.LcdDotLines || look.LcdContrast != 80)
                    throw new Exception("Hardware dialog reset the LCD display settings");
                Shot(dialog, "hardware-settings.png");
            } finally { dialog.Close(); }
        }
        /// <summary>音の待ち行列：コマの長さがぶれても目標の量に戻り、上限に近づかないこと。</summary>
        /// <remarks>
        /// 音声の機器は使わず、<see cref="PokeCom.AudioPace"/> だけを計算で確かめる。1 コマ 750 サンプル、
        /// 64 コマを 1 秒として 30 秒分、待ち行列 4096 サンプルから始める。
        /// </remarks>
        /// <exception cref="Exception">待ち行列が目標（2560 サンプル）に戻らないか、速さを 2% より大きく変えたとき。</exception>
        internal void AudioPace() {
            // A queue left full by a start stayed full, because the machine makes
            // sound exactly as fast as the device plays it, and every frame a
            // little long then cut samples - a click in any tone that went on.
            // The pace has to bring it back to its target and keep it there,
            // with frames that wobble, without going near the cap again.
            // 起動で満杯になった待ち行列が、コマの長さがぶれても目標に戻り、上限に近づかないこと。
            // A frame that runs long hands over more, and the next one less.
            var pace = new AudioPace();
            double level = 4096, highest = 0, late = 0;
            var wobble = new Random(1);
            for (int frame = 0; frame < 64 * 30; frame++) {
                double now = wobble.Next(-300, 301), made = 750 * pace.Rate((int)level, 2560) + now - late;
                late = now;
                level = Math.Max(0, level + made - 750);
                if (frame >= 64 * 3)
                    highest = Math.Max(highest, level);
            }
            if (Math.Abs(level - 2560) > 400 || highest > 3600)
                throw new Exception(
                    $"The audio pace left {level:F0} samples queued (highest {highest:F0} after 3 s); "
                        + "it should hold about 2560, well under the 4096 cap");
            if (new AudioPace().Rate(100000, 2560) < 0.98 || new AudioPace().Rate(0, 2560) > 1.02)
                throw new Exception("The audio pace moved the machine by more than 2%");
        }
        /// <summary>プリンタへの送り出し：サーマルプリンタのラスター、紙の見本、USB と Windows のプリンタ。</summary>
        /// <remarks>
        /// 紙の見本を thermal-preview.png に書く。Windows では <see cref="Printers"/> も呼ぶ。本物のプリンタには
        /// 何も出さない（書き込みは <see cref="MemoryStream"/> で受ける）。CE-126P の紙に 2 行以上あることが前提。
        /// </remarks>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal void PrinterOutput() {
            // The lines go on to a printer as well: a USB thermal printer in ESC/POS,
            // or a Windows printer. Never the user's paper here - the writes are caught.
            // 印字はプリンタへも送る（USB のサーマルプリンタか Windows のプリンタ）。テストでは書き込みを横取りする。
            byte[] font = form.TestCore.Font;
            // 文字列を 1 文字 1 バイトの文字コードにする（下位 8 ビット）。
            byte[] Codes(string s) => [.. s.Select(c => (byte)c)];
            // The raster is the ESP32-S3 build's: GS v 0, 48 bytes by 32 rows, the glyph at three times.
            var raster = ThermalRaster.Line(Codes("A"), font);
            if (raster.Length != 8 + 32 * 48
                || !raster.AsSpan(0, 8).SequenceEqual(new byte[] { 0x1d, 0x76, 0x30, 0, 48, 0, 32, 0 })
                || raster.Skip(8).All(b => b == 0))
                throw new Exception("The thermal raster of a line is wrong");
            var sample = new[] { "PC-E500 + CE-126P", "10 PRINT \"HELLO\"", "0123456789ABCDEFGHIJKLMN" }
                .Select(Codes)
                .Append(form.TestPaper.Lines[^2])
                .ToArray();
            // The thermal paper as the printer would make it, to look at.
            // サーマルプリンタの紙の見本（目で見る用）。
            {
                int height = sample.Length * ThermalRaster.LineDots;
                using var preview = new WriteableBitmap(
                    new PixelSize(ThermalRaster.Dots, height),
                    new Vector(96, 96),
                    PixelFormat.Bgra8888,
                    AlphaFormat.Opaque);
                using (var frame = preview.Lock()) {
                    var row = new int[ThermalRaster.Dots];
                    for (int line = 0; line < sample.Length; line++) {
                        byte[] rows = ThermalRaster.Rows(sample[line], font);
                        for (int y = 0; y < ThermalRaster.LineDots; y++) {
                            for (int x = 0; x < ThermalRaster.Dots; x++) {
                                bool blackDot = (rows[y * ThermalRaster.Bytes + x / 8] & (0x80 >> (x & 7))) != 0;
                                row[x] = blackDot ? unchecked((int)0xff000000) : unchecked((int)0xffffffff);
                            }
                            var rowAddress = frame.Address + (line * ThermalRaster.LineDots + y) * frame.RowBytes;
                            Marshal.Copy(row, 0, rowAddress, ThermalRaster.Dots);
                        }
                    }
                }
                preview.Save(Path.Combine(output, "thermal-preview.png"), PngBitmapEncoderOptions.Default);
            }
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
                Printers(font, sample, output);
            // The chosen printer is kept in the settings.
            string kept = Path.Combine(output, "settings-print.json");
            var withPrinter = new HardwareSettings {
                PrintTo = new PrintTarget(PrintTarget.Usb, @"\\?\usb#test", "YICHIP -Printer demo")
            };
            withPrinter.Save(kept);
            if (HardwareSettings.Load(kept).PrintTo != withPrinter.PrintTo)
                throw new Exception("The chosen printer did not survive the settings file");
            // A USB printer found under another path keeps its place by name.
            var moved = new PrintTarget(PrintTarget.Usb, @"\\?\usb#other", "YICHIP -Printer demo");
            if (PrintTarget.Resolve(withPrinter.PrintTo, [moved]) != moved)
                throw new Exception("A USB printer on another port was not found by its name");
            // LPRINT on the machine reaches the chosen printer.
            if (OperatingSystem.IsWindows() && form.TestPrintOut is PrintOutput machineOut) {
                var machine = new MemoryStream();
                machineOut.OpenUsb = _ => machine;
                machineOut.Select(new PrintTarget(PrintTarget.Usb, @"\\?\test", "Test"));
                try {
                    Type("LPRINT \"TO THE PRINTER\"");
                    machineOut.Flush(5000);
                    if (machine.ToArray().AsSpan().IndexOf(ThermalRaster.Line(Codes("TO THE PRINTER"), font)) < 0)
                        throw new Exception("LPRINT did not reach the chosen printer");
                } finally { machineOut.Select(null); machineOut.Flush(5000); }
            }
        }
        /// <summary>自動保存：裏で書いたファイルの中身、変わらない RAM を書き直さないこと、書けないときの報告。</summary>
        /// <remarks>
        /// <see cref="PersistentWriter"/> で一時フォルダに書いて確かめ、最後にフォルダを消す。利用者の自動保存には触れない。
        /// </remarks>
        /// <param name="rom">試験の ROM のパス（書いた状態ファイルを、別のコアで読めるか確かめる）。</param>
        /// <exception cref="Exception">確認が通らないとき。</exception>
        internal void Autosave(string rom) {
            // The autosave writes off the UI thread: the files come out as a save on
            // the spot would write them, an unchanged RAM file is not rewritten, and a
            // file that cannot be written is reported, not thrown into the tick.
            // 自動保存：裏で書いたファイルはその場で書いたものと同じになり、変わらない RAM は書き直さず、書けなければ報告する。
            string folder = Path.Combine(Path.GetTempPath(), "pce500-autosave-" + Guid.NewGuid().ToString("N"));
            try {
                var writer = new PersistentWriter();
                string ram = Path.Combine(folder, "internal.ram"), state = Path.Combine(folder, "auto.e500state");
                byte[] image = core.InternalImage(), snapshot = core.Snapshot();
                if (!writer.Start([new(ram, image), new(state, snapshot, core.Hash)]))
                    throw new Exception("The autosave did not start");
                writer.Wait();
                if (writer.Failure is not null)
                    throw new Exception("The background autosave failed: " + writer.Failure.Message);
                if (!File.ReadAllBytes(ram).AsSpan().SequenceEqual(image))
                    throw new Exception("The background autosave wrote other RAM bytes");
                using (var check = new Core(rom, core.InternalKB, null))
                    check.Load(state);
                var stamp = File.GetLastWriteTimeUtc(ram);
                writer.WriteNow([new(ram, image)]);
                if (File.GetLastWriteTimeUtc(ram) != stamp
                    || Directory.GetFiles(folder, "internal.ram.*.tmp").Length != 0)
                    throw new Exception("An unchanged RAM file was written again");
                // Written by something else in between, it is written again even with the same bytes.
                File.WriteAllBytes(ram, new byte[image.Length]);
                writer.WriteNow([new(ram, image)]);
                if (!File.ReadAllBytes(ram).AsSpan().SequenceEqual(image))
                    throw new Exception("A RAM file changed by something else was not written again");
                // A folder where the file should be: the write fails, the failure is kept,
                // and a later good one clears it.
                string blocked = Path.Combine(folder, "blocked.ram");
                Directory.CreateDirectory(blocked);
                writer.Start([new(blocked, image)]);
                writer.Wait();
                if (writer.Failure is null)
                    throw new Exception("A failed autosave was not reported");
                writer.Start([new(Path.Combine(folder, "other.ram"), image)]);
                writer.Wait();
                if (writer.Failure is not null)
                    throw new Exception("A good autosave did not clear the failure");
            } finally { try { Directory.Delete(folder, true); } catch { } }
        }
    }

    // The Windows side of the printer output (PrintOutput.cs): a USB thermal printer, and the Windows printers.
    // プリンタへの送り出しの Windows 側（PrintOutput.cs）：USB のサーマルプリンタと、Windows のプリンタ。
    /// <summary>Windows のプリンタへの送り出しを確かめる（書き込みは横取りし、本物のプリンタには何も出さない）。</summary>
    /// <remarks>
    /// <see cref="Steps.PrinterOutput"/> から Windows のときだけ呼ぶ。Windows のプリンタは、入っていれば最初の 1 台を
    /// 印刷プレビューで使う（紙には出ない）。この PC のプリンタの一覧を出力先の print-targets.txt に書く。
    /// </remarks>
    /// <param name="font">ROM の文字のフォント（<see cref="Core.Font"/>）。</param>
    /// <param name="sample">印字する行の見本（1 行は PC-E500 の文字コードの並び。2 行以上）。</param>
    /// <param name="output">結果を書くフォルダ。</param>
    /// <exception cref="Exception">確認が通らないとき。</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    static void Printers(byte[] font, byte[][] sample, string output) {
        // 文字列を 1 文字 1 バイトの文字コードにする（下位 8 ビット）。
        static byte[] Codes(string s) => [.. s.Select(c => (byte)c)];
        // A USB printer: reset, the lines, and after the pause the feed, then let go of.
        var caught = new MemoryStream();
        var usb = new PrintOutput { OpenUsb = _ => caught };
        try {
            usb.Select(new PrintTarget(PrintTarget.Usb, @"\\?\test", "Test"));
            usb.Line(sample[0], font);
            usb.Line(sample[1], font);
            if (!usb.Flush(5000))
                throw new Exception("The printer output did not flush");
            byte[] sent = [
                .. ThermalRaster.Reset,
                .. ThermalRaster.Line(sample[0], font),
                .. ThermalRaster.Line(sample[1], font),
                .. ThermalRaster.Feed(ThermalRaster.FeedDots),
            ];
            if (!caught.ToArray().SequenceEqual(sent) || usb.Sent != 2 || usb.Failed)
                throw new Exception("The USB thermal printer was not sent reset, lines and feed: " + usb.Status);
            // A printer that cannot be opened is reported; the machine goes on.
            usb.OpenUsb = _ => throw new IOException("unplugged");
            usb.Line(sample[0], font);
            usb.Flush(5000);
            if (!usb.Failed || !usb.Status.Contains("unplugged", StringComparison.Ordinal))
                throw new Exception("A printer that could not be opened was not reported");
            // A write that fails lets go of the device: the next line opens it again.
            int opens = 0;
            usb.OpenUsb = _ => { opens++; return opens == 1 ? new FailingStream() : new MemoryStream(); };
            usb.Line(sample[0], font);
            usb.Line(sample[1], font);
            usb.Flush(5000);
            if (opens != 2 || usb.Failed)
                throw new Exception($"A device that failed a write was used again ({opens} opens): " + usb.Status);
            // A write the printer never takes (out of paper) gives up, and says why.
            // The lines after it are dropped at once, without opening the printer again
            // (on Linux each reopen left one more write hanging).
            usb.WriteTimeout = 300;
            int hangs = 0;
            usb.OpenUsb = _ => { hangs++; return new HangingStream(); };
            var waited = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 5; i++)
                usb.Line(sample[i % sample.Length], font);
            if (!usb.Flush(10000) || !usb.Failed)
                throw new Exception("A write the printer never took held the printer thread");
            if (hangs != 1 || waited.ElapsedMilliseconds > 3000)
                throw new Exception($"A printer that did not take a write was opened {hangs} times ({waited.ElapsedMilliseconds} ms)");
            // Selecting it again shows "Ready", but its old write still hangs: the next line says so.
            usb.Select(new PrintTarget(PrintTarget.Usb, @"\\?\test", "Test"));
            usb.Line(sample[0], font);
            usb.Flush(5000);
            if (!usb.Failed || hangs != 1)
                throw new Exception($"A line dropped behind a hanging write was not reported ({hangs} opens): " + usb.Status);
            // Another printer and back: the old write is not forgotten, the printer is not opened again.
            usb.Select(new PrintTarget(PrintTarget.Usb, @"\\?\other", "Other"));
            usb.Select(new PrintTarget(PrintTarget.Usb, @"\\?\test", "Test"));
            usb.Line(sample[0], font);
            usb.Flush(5000);
            if (hangs != 1)
                throw new Exception($"A printer with a hanging write was opened again after another was selected ({hangs} opens)");
        } finally { usb.Dispose(); }
        // A Windows printer: the lines gathered into one job, page after page at 4 mm a line.
        string? queue = System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().FirstOrDefault();
        if (queue is not null) {
            int pages = 0, jobs = 0;
            var page = new PrintOutput {
                PrintPages = document => {
                    var preview = new System.Drawing.Printing.PreviewPrintController();
                    document.PrintController = preview;
                    document.Print();
                    pages = preview.GetPreviewPageInfo().Length;
                    jobs++;
                }
            };
            try {
                page.Select(new PrintTarget(PrintTarget.Windows, queue, queue));
                // Lines that never pause still print, a page's worth (60) at a time.
                for (int i = 0; i < 150; i++)
                    page.Line(Codes($"LINE {i}"), font);
                page.Flush(30000);
                if (page.Failed || jobs != 3 || page.Sent != 150)
                    throw new Exception($"150 unpaused lines did not print as 3 jobs ({jobs} jobs): " + page.Status);
                // The whole paper at once runs on over the pages.
                page.Sheet([.. Enumerable.Range(0, 150).Select(i => Codes($"SHEET {i}"))], font);
                page.Flush(30000);
                if (page.Failed || pages < 2 || jobs != 4)
                    throw new Exception(
                        $"A Windows printer did not print 150 lines over pages ({pages} pages): " + page.Status);
                // Lines waiting for a job print before the paper does, not inside it again.
                int sentBefore = page.Sent;
                for (int i = 0; i < 5; i++)
                    page.Line(Codes($"WAIT {i}"), font);
                page.Sheet([.. Enumerable.Range(0, 5).Select(i => Codes($"PAPER {i}"))], font);
                page.Flush(30000);
                if (jobs != 6 || page.Sent != sentBefore + 10)
                    throw new Exception(
                        "Lines waiting were printed again with the paper "
                            + $"({jobs} jobs, {page.Sent - sentBefore} lines)");
            } finally { page.Dispose(); }
        }
        // What this machine has: every printer found, and whether a USB one opens
        // for writing (opened and closed at once - nothing is written to it).
        // この PC のプリンタの一覧と、USB のものが書き込み用に開けるか（開いてすぐ閉じる。何も書かない）。
        var found = PrintOut.Find();
        var installedPrinters = System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>();
        if (installedPrinters.Any(q => !found.Any(t => t.Kind == PrintTarget.Windows && t.Id == q)))
            throw new Exception("A Windows printer is missing from the list");
        File.WriteAllLines(Path.Combine(output, "print-targets.txt"), found.Select(t => {
            if (t.Kind != PrintTarget.Usb)
                return t.Label;
            try {
                using (PrintOutput.TestOpen(t.Id)) {
                }
                return t.Label + "  [opens]  " + t.Id;
            } catch (Exception ex) { return t.Label + "  [does not open: " + ex.Message + "]  " + t.Id; }
        }));
    }
}

// Streams for the printer tests: one whose writes fail, and one whose writes never finish.
/// <summary>書き込みが必ず失敗するストリーム（テスト用）。</summary>
sealed class FailingStream : MemoryStream
{
    /// <summary>書かずに、必ず <see cref="IOException"/> を投げる。</summary>
    /// <param name="buffer">書くはずのバイト（使わない）。</param>
    /// <param name="offset">buffer の中の始まり（使わない）。</param>
    /// <param name="count">書くはずのバイト数（使わない）。</param>
    /// <exception cref="IOException">いつも（メッセージは write failed）。</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new IOException("write failed");
    /// <summary>書かずに、<see cref="IOException"/> で失敗したタスクを返す。</summary>
    /// <param name="buffer">書くはずのバイト（使わない）。</param>
    /// <param name="offset">buffer の中の始まり（使わない）。</param>
    /// <param name="count">書くはずのバイト数（使わない）。</param>
    /// <param name="token">取り消し（使わない）。</param>
    /// <returns>IOException（write failed）で失敗したタスク。</returns>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        Task.FromException(new IOException("write failed"));
}
/// <summary>書き込みが終わらないストリーム（テスト用。Linux の /dev/usb/lp* のように、取り消しても終わらない）。</summary>
sealed class HangingStream : MemoryStream
{
    /// <summary>書かずに、終わらないタスクを返す。</summary>
    /// <param name="buffer">書くはずのバイト（使わない）。</param>
    /// <param name="offset">buffer の中の始まり（使わない）。</param>
    /// <param name="count">書くはずのバイト数（使わない）。</param>
    /// <param name="token">取り消し（使わない）。</param>
    /// <returns>終わらないタスク。</returns>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        Task.Delay(Timeout.Infinite, CancellationToken.None);
}
