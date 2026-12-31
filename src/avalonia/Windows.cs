// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
namespace PokeCom;

/// <summary>「設定」ウィンドウ（内蔵 RAM・RAM カード・CE-140F・音声・外観・言語）。</summary>
internal sealed class SettingsWindow : AppWindow
{
    /// <summary>行の左の見出しの幅。</summary>
    const double LabelWidth = 150;
    /// <summary>
    /// 内蔵 RAM の容量（KB）の選択。選べる値は <see cref="SetRom"/> が機種に合わせて入れる。
    /// </summary>
    readonly ComboBox internalRam = new() { Width = 170 };
    /// <summary>
    /// 本体の外観の選択（0 番は「自動（ROM に合わせる）」、続けて <see cref="HardwareSettings.Appearances"/> の順）。
    /// </summary>
    readonly ComboBox appearance = new() { Width = 220 };
    /// <summary>
    /// 表示言語の選択（<see cref="L.Codes"/> の順）。
    /// </summary>
    readonly ComboBox language = new() { Width = 170 };
    /// <summary>
    /// テーマの選択（<see cref="HardwareSettings.Themes"/> の順）。
    /// </summary>
    readonly ComboBox theme = new() { Width = 220 };
    /// <summary>
    /// 装着する RAM カードのイメージファイルのパス（空なら未装着）。手では書けず、ボタンで変える。
    /// </summary>
    readonly TextBox cardPath = new() { Width = 380, IsReadOnly = true };
    /// <summary>
    /// CE-140F の保存フォルダ。
    /// </summary>
    readonly TextBox folder = new() { Width = 470 };
    readonly CheckBox disk = new() { Content = L.T("CE-140Fを接続 (X:)", "Connect CE-140F (X:)") };
    readonly CheckBox protect = new() { Content = L.T("ディスクを書込み禁止にする", "Write-protect the disk") };
    readonly CheckBox muted = new() { Content = L.T("消音", "Mute") };
    readonly CheckBox autoOff = new() { Content = L.T("自動電源OFF（実機と同じ）", "Auto power off (as the real one)") };
    readonly CheckBox topMost = new() { Content = L.T("常に手前に表示", "Always on top") };
    /// <summary>
    /// 「プログラム読込」で WAV を選んだら CLOAD を打つか。
    // On Windows the same check box is in the file window; elsewhere "Load program" asks after the file is chosen.
    // Windows では、ファイルを選ぶウィンドウに同じチェックがある。ほかのシステムでは、選んだあとに聞く。
    /// <summary>読み込んだら実行するか（<see cref="HardwareSettings.LoadRun"/>）。</summary>
    readonly CheckBox loadRun = new() {
        Content = OperatingSystem.IsWindows()
            ? L.T(
                "読み込んだら実行する（ファイルを選ぶウィンドウのチェックと同じ）",
                "Run after loading (the same as the check box in the file window)")
            : L.T(
                "読み込んだら実行する（「プログラム読込」では、ファイルを選んだあとに聞きます）",
                "Run after loading (\"Load program\" asks after the file is chosen)")
    };
    /// <summary>実行するときの種類ごとの動作（<see cref="HardwareSettings.LoadKinds"/>）。</summary>
    readonly CheckBox runBasic = new() { Content = L.T("BASIC は RUN する", "RUN BASIC"), Margin = new(20, 0, 0, 0) },
        callCode = new() { Content = L.T("機械語は CALL する", "CALL machine code"), Margin = new(20, 0, 0, 0) },
        askCall = new() {
            Content = L.T(
                "CALL する番地が中身からの推定のときは、先に聞く",
                "Ask first when the address to CALL is a guess from the bytes"),
            Margin = new(40, 0, 0, 0)
        };
    /// </summary>
    readonly CheckBox tapeAuto = new() {
        Content = L.T("WAV を読み込んだら CLOAD（CLOAD M）を打つ", "Type CLOAD (CLOAD M) after loading a WAV")
    };
    /// <summary>
    /// 「起動時に新しいバージョンを確認する」。
    /// </summary>
    readonly CheckBox checkUpdates = new() {
        Content = L.T("起動時に新しいバージョンを確認する（1日に1回）", "Check for a new version at start-up (once a day)")
    };
    /// <summary>
    /// 音量（0〜100%、5 ずつ）。
    /// </summary>
    readonly NumericUpDown volume = new() {
        Minimum = 0,
        Maximum = 100,
        Width = 130,
        FormatString = "0",
        Increment = 5
    };
    /// <summary>
    /// 内蔵 RAM の容量の説明（<see cref="SetRom"/> が機種に合わせて書く）。
    /// </summary>
    readonly TextBlock ramNote = Ui.Note("", 560);
    /// <summary>「適用」で呼ぶ処理。引数は今の設定にウィンドウの値を重ねる関数。false を返すとウィンドウを閉じない。</summary>
    /// <remarks>
    /// メインウィンドウが入れる。null なら「適用」はウィンドウを閉じるだけ。
    /// </remarks>
    internal Func<Func<HardwareSettings, HardwareSettings>, Task<bool>>? Apply;
    /// <summary>今、本体に装着しているカードのファイル（そのファイルには新しいカードを作らせない）。</summary>
    /// <remarks>
    /// メインウィンドウが入れる。この関数が null か、null を返すときは確かめない。
    /// </remarks>
    internal Func<string?>? InUse;
    /// <summary>本体の ROM が変わったときに、選べる内蔵 RAM の容量と説明を、その機種に合わせ直す。</summary>
    /// <remarks>
    /// コンストラクタと、ウィンドウを開いたまま ROM を開き直したときにメインウィンドウが呼ぶ。
    /// </remarks>
    /// <param name="standardKB">その機種の標準の内蔵 RAM（KB）。64 なら増設改造の説明を出す。</param>
    /// <param name="internalKB">選んでおく容量（KB）。選べる値になければ一覧の最初を選ぶ。</param>
    internal void SetRom(int standardKB, int internalKB) {
        int[] sizes = HardwareSettings.InternalSizes(standardKB);
        internalRam.ItemsSource = sizes;
        internalRam.SelectedItem = sizes.Contains(internalKB) ? internalKB : sizes[0];
        ramNote.Text = standardKB == 64
            ? L.T(
                "実機は 64KB。128・256KB は増設改造に合わせた値です。容量ごとに内容を残し、変えると再起動します。",
                "The machine has 64KB; 128 and 256KB match the expansion mod. Kept per capacity; a change restarts.")
            : L.T(
                "容量ごとに内容を残し、変えると再起動します。8・16KB では BASIC の空きが少なくなります。",
                "Kept per capacity; a change restarts. 8 and 16KB leave little room for BASIC.");
    }
    /// <summary>テスト用：今の設定にウィンドウの値を重ねたもの（「適用」で渡すもの）。</summary>
    /// <param name="current">もとにする設定。</param>
    /// <returns><see cref="Over"/> の結果。</returns>
    internal HardwareSettings TestOver(HardwareSettings current) => Over(current);
    /// <summary>
    /// 設定に、このウィンドウで選んでいる値を重ねる（<see cref="Apply"/> に渡す関数）。
    /// </summary>
    /// <remarks>
    /// このウィンドウにない項目は <paramref name="current"/> のまま。音量が空なら 50 にする。
    /// </remarks>
    /// <param name="current">もとにする設定（「適用」のときの今の設定）。</param>
    /// <returns>ウィンドウの値を重ねた新しい設定。</returns>
    HardwareSettings Over(HardwareSettings current) => current with {
        InternalKB = (int)internalRam.SelectedItem!,
        CardPath = (cardPath.Text ?? "").Trim(),
        DiskEnabled = disk.IsChecked == true,
        DiskReadOnly = protect.IsChecked == true,
        DiskFolder = folder.Text ?? "",
        Muted = muted.IsChecked == true,
        Volume = (int)(volume.Value ?? 50),
        CheckUpdates = checkUpdates.IsChecked == true,
        AutoPowerOff = autoOff.IsChecked == true,
        TopMost = topMost.IsChecked == true,
        TapeAutoLoad = tapeAuto.IsChecked == true,
        LoadRun = loadRun.IsChecked == true,
        LoadRunBasic = runBasic.IsChecked == true,
        LoadCallCode = callCode.IsChecked == true,
        LoadAskCall = askCall.IsChecked == true,
        Appearance = appearance.SelectedIndex <= 0
            ? HardwareSettings.Auto
            : HardwareSettings.Appearances[appearance.SelectedIndex - 1],
        Language = L.Codes[Math.Max(0, language.SelectedIndex)],
        Theme = HardwareSettings.Themes[Math.Max(0, theme.SelectedIndex)]
    };
    /// <summary>
    /// 今の設定を入れたウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 開いたあと、<see cref="Apply"/> と <see cref="InUse"/> をメインウィンドウが入れる。
    /// </remarks>
    /// <param name="settings">今の設定（欄のはじめの値）。</param>
    /// <param name="standardKB">本体の機種の標準の内蔵 RAM（KB。<see cref="SetRom"/> に渡す）。</param>
    /// <param name="cardFolder">RAM カードのイメージを作る・選ぶときに、はじめに開くフォルダ。</param>
    internal SettingsWindow(HardwareSettings settings, int standardKB, string cardFolder)
        : base(L.T("ハードウェア・外観設定", "Hardware and Appearance"), 680, 780) {
        MinWidth = 560;
        MinHeight = 360;
        // First the choice that follows the ROM, then the models. 先頭は ROM に合わせる選択、続けて型番。
        appearance.ItemsSource = (string[])[
            L.T("自動（ROM に合わせる）", "Auto (from the ROM)"),
            .. HardwareSettings.Appearances
        ];
        appearance.SelectedIndex = Array.IndexOf(HardwareSettings.Appearances, settings.Appearance) + 1;
        language.ItemsSource = (string[])["日本語", "English"];
        string languageCode = L.Codes.Contains(settings.Language) ? settings.Language : L.Default;
        language.SelectedIndex = Math.Max(0, Array.IndexOf(L.Codes, languageCode));
        theme.ItemsSource = (string[])[L.T("システムに合わせる", "As the system"), L.T("ライト", "Light"), L.T("ダーク", "Dark")];
        theme.SelectedIndex = Math.Max(0, Array.IndexOf(HardwareSettings.Themes, settings.Theme));
        SetRom(standardKB, settings.InternalKB);
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(DisplayCard());
        cardPath.Text = settings.CardPath;
        body.Children.Add(MachineCard(cardFolder));
        disk.IsChecked = settings.DiskEnabled;
        protect.IsChecked = settings.DiskReadOnly;
        muted.IsChecked = settings.Muted;
        checkUpdates.IsChecked = settings.CheckUpdates;
        autoOff.IsChecked = settings.AutoPowerOff;
        topMost.IsChecked = settings.TopMost;
        tapeAuto.IsChecked = settings.TapeAutoLoad;
        volume.Value = settings.Volume;
        folder.Text = settings.DiskFolder;
        body.Children.Add(DiskCard());
        body.Children.Add(LoadCard(settings));
        body.Children.Add(Ui.CardOf(L.T("カセット", "Cassette"), Ui.Stack(
            tapeAuto,
            Ui.Note(
                L.T(
                    "WAV は「プログラム読込」でテープとして入れます。チェックしないときは入れるだけで、自分で CLOAD を打つと読み込みます。CSAVE の音が終わると、WAV の保存先を聞きます。",
                    "Load program puts a WAV in as a tape. Unticked, it is only put in, and is read when you type CLOAD. When a CSAVE ends, you are asked where to save it as a WAV."),
                560))));
        body.Children.Add(SoundAndPowerCard());
        var ok = Ui.Button(L.T("適用", "Apply"), async () => {
            if (Apply is null || await Apply(Over))
                Close();
        }, true);
        ok.IsDefault = true;
        Fill(body, Ui.Footer(null, ok, Ui.Button(L.T("閉じる", "Close"), Close)), true);
    }
    /// <summary>「表示」の面：言語とテーマ。</summary>
    /// <returns>作った面。</returns>
    Border DisplayCard() => Ui.CardOf(L.T("表示", "Display"), Ui.Stack(
        Ui.Row(Ui.Label(L.T("言語 / Language", "Language / 言語"), LabelWidth), language),
        Ui.Row(Ui.Label(L.T("テーマ", "Theme"), LabelWidth), theme),
        Ui.Note(
            L.T(
                "言語・テーマは、適用するとエミュレータを再起動します（状態は保存）。",
                "A new language or theme restarts the emulator when applied (the state is saved)."),
            560)));
    /// <summary>「本体」の面：外観、内蔵 RAM、RAM カード（作成・装着・取り外し）。</summary>
    /// <remarks>
    /// 装着・取り外しはカードの欄を書き換えるだけで、本体に反映するのは「適用」のとき。
    /// </remarks>
    /// <param name="cardFolder">カードのイメージを作る・選ぶときに、はじめに開くフォルダ。</param>
    /// <returns>作った面。</returns>
    Border MachineCard(string cardFolder) {
        var cardInfo = Ui.Note("", 560);
        // カードの欄のファイルの状態（未装着、見つからない、大きさ）を、説明の文に書く。
        void Describe() {
            string path = (cardPath.Text ?? "").Trim();
            string state = path.Length == 0 ? L.T("未装着", "not attached")
                : !File.Exists(path) ? L.T("ファイルが見つかりません", "file not found")
                : $"{new FileInfo(path).Length / 1024}KB";
            cardInfo.Text = L.T(
                $"今: {state}。イメージファイル（8〜256KB）を装着し、5 秒ごと・OFF 時・終了時に書き込みます。装着・取り外しは適用時に再起動します。",
                $"Now: {state}. An image file (8-256KB), written every 5 s, at power off and at exit. Attaching or detaching restarts when applied.");
        }
        cardPath.TextChanged += (_, _) => Describe();
        Describe();
        var ramCards = Ui.Type(L.T("RAMカードイメージ", "RAM card image"), "*.ram", "*.bin");
        var create = Ui.Button(L.T("作成...", "Create..."), async () => await CreateCard(cardFolder, ramCards));
        var attach = Ui.Button(L.T("装着...", "Attach..."), async () => {
            if (await Ui.OpenFile(this, cardFolder, ramCards) is string path)
                cardPath.Text = path;
        });
        var detach = Ui.Button(L.T("取り外す", "Detach"), () => cardPath.Text = "");
        var cardButtons = Ui.Row(create, attach, detach);
        cardButtons.Margin = new Thickness(LabelWidth + 8, 0, 0, 0);
        return Ui.CardOf(L.T("本体", "Machine"), Ui.Stack(
            Ui.Row(Ui.Label(L.T("本体の外観", "Appearance"), LabelWidth), appearance),
            Ui.Row(Ui.Label(L.T("内蔵RAM (KB)", "Internal RAM (KB)"), LabelWidth), internalRam),
            ramNote,
            Ui.Row(Ui.Label(L.T("RAMカード", "RAM card"), LabelWidth), cardPath),
            cardButtons,
            cardInfo));
    }
    /// <summary>新しい RAM カードを作って、カードの欄に入れる（装着は「適用」のとき）。</summary>
    /// <remarks>
    /// 容量（<see cref="AskSize"/>）と保存先を聞き、<see cref="Core.CreateCardImage"/> でファイルを作る。
    /// 保存先が本体に装着しているカードのファイル（<see cref="InUse"/>）なら作らずに知らせる。作れなかったときは理由を見せる。
    /// </remarks>
    /// <param name="cardFolder">保存先を選ぶときに、はじめに開くフォルダ。</param>
    /// <param name="ramCards">保存先を選ぶ画面に出すファイルの種類。</param>
    /// <returns>終わると完了するタスク（途中でやめても完了する）。</returns>
    async Task CreateCard(string cardFolder, FilePickerFileType ramCards) {
        if (await AskSize() is not int kb)
            return;
        if (await Ui.SaveFile(this, cardFolder, $"card-{kb}KB.ram", "ram", ramCards) is not string path)
            return;
        if (InUse?.Invoke() is string used
            && string.Equals(Path.GetFullPath(used), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) {
            await Ask.Message(
                this,
                L.T(
                    "本体に装着しているカードのファイルには、新しいカードを作れません。別の名前にするか、先に取り外して適用してください。",
                    "A new card cannot be made over the card in the machine. Choose another name, or detach it and apply first."),
                L.T("RAMカード作成", "Create RAM card"));
            return;
        }
        try {
            Core.CreateCardImage(path, kb);
            cardPath.Text = path;
        } catch (Exception ex) {
            await Ask.Message(this, ex.Message, L.T("RAMカード作成", "Create RAM card"));
        }
    }
    /// <summary>「プログラム読込」のカードを作る。</summary>
    /// <param name="settings">今の設定。</param>
    /// <returns>カード。</returns>
    Border LoadCard(HardwareSettings settings) {
        loadRun.IsChecked = settings.LoadRun;
        runBasic.IsChecked = settings.LoadRunBasic;
        callCode.IsChecked = settings.LoadCallCode;
        askCall.IsChecked = settings.LoadAskCall;
        void Enable() {
            runBasic.IsEnabled = callCode.IsEnabled = loadRun.IsChecked == true;
            askCall.IsEnabled = loadRun.IsChecked == true && callCode.IsChecked == true;
        }
        loadRun.IsCheckedChanged += (_, _) => Enable();
        callCode.IsCheckedChanged += (_, _) => Enable();
        Enable();
        return Ui.CardOf(L.T("プログラム読込", "Load program"), Ui.Stack(
            loadRun,
            runBasic,
            callCode,
            askCall,
            Ui.Note(
                L.T("ウィンドウにファイルを落としたときも同じです。", "The same for a file dropped on the window."),
                560)));
    }
    /// <summary>「CE-140F」の面：接続、書込み禁止、保存フォルダ。</summary>
    /// <returns>作った面。</returns>
    Border DiskCard() {
        var browse = Ui.Button(L.T("参照", "Browse"), async () => {
            string title = L.T("CE-140F専用の保存フォルダを選択", "Select a folder dedicated to the CE-140F");
            if (await Ui.OpenFolder(this, title) is string path)
                folder.Text = path;
        });
        return Ui.CardOf("CE-140F", Ui.Stack(disk, protect, Ui.Row(folder, browse)));
    }
    /// <summary>「音・電源・その他」の面。</summary>
    /// <remarks>
    /// 音量と消音、自動電源 OFF、常に手前に表示、起動時の新しいバージョンの確認。
    /// </remarks>
    /// <returns>作った面。</returns>
    Border SoundAndPowerCard() {
        var offNote = Ui.Note(
            L.T(
                "キーを押さずに約10分で電源が切れます（外すと切れません）。",
                "Switches off after about 10 minutes without a key (cleared, it stays on)."),
            540);
        offNote.Margin = new Thickness(28, 0, 0, 4);
        return Ui.CardOf(L.T("音・電源・その他", "Sound, power and more"), Ui.Stack(
            Ui.Row(Ui.Label(L.T("音量 (%)", "Volume (%)"), LabelWidth), volume, muted),
            autoOff,
            offNote,
            topMost,
            checkUpdates));
    }
    /// <summary>新しい RAM カードの容量を聞く（やめたら null）。</summary>
    /// <remarks>
    /// <see cref="SizeWindow"/> をこのウィンドウのモーダルのダイアログとして開き、閉じるまで待つ。
    /// </remarks>
    /// <returns>選んだ容量（KB）。キャンセルしたか閉じたときは null。</returns>
    async Task<int?> AskSize() {
        int? answer = null;
        var window = SizeWindow(kb => answer = kb);
        await window.ShowDialog(this);
        return answer;
    }
    /// <summary>新しい RAM カードの容量を聞くウィンドウ（OK で chosen に容量を渡して閉じる。マニュアルの画像にも使う）。</summary>
    /// <remarks>
    /// 作るだけで開かない。選べる容量は <see cref="HardwareSettings.Sizes"/>、はじめは 64KB。
    /// </remarks>
    /// <param name="chosen">「OK」で呼ぶ処理（選んだ容量、KB）。キャンセルや閉じたときは呼ばない。</param>
    /// <returns>作ったウィンドウ。</returns>
    internal static AppWindow SizeWindow(Action<int> chosen) {
        var window = new AppWindow(L.T("RAMカード作成", "Create RAM card"), 430);
        var size = new ComboBox { Width = 120, ItemsSource = HardwareSettings.Sizes, SelectedItem = 64 };
        var ok = Ui.Button("OK", () => { chosen((int)size.SelectedItem!); window.Close(); }, true);
        ok.IsDefault = true;
        var dock = new DockPanel();
        var footer = Ui.Footer(null, ok, Ui.Button(L.T("キャンセル", "Cancel"), window.Close));
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(new StackPanel {
            Margin = new Thickness(18, 16),
            Spacing = 8,
            Children = {
                Ui.Row(Ui.Label(L.T("容量 (KB)", "Capacity (KB)"), 100), size),
                Ui.Note(L.T(
                    "全バイト FF の空カードを作ります。装着後、最初の PF1 で初期化されます。",
                    "A blank card of FF bytes. The first PF1 after attaching formats it."))
            }
        });
        window.Content = dock;
        return window;
    }
}

/// <summary>「画面」ウィンドウ（LCD のリアル表示・残像・コントラスト・ウィンドウの表示）。変更はすぐに反映する。</summary>
internal sealed class DisplayWindow : AppWindow
{
    /// <summary>
    /// 液晶の表示の選択：標準とリアル（どちらかを選ぶ組）。
    /// </summary>
    readonly RadioButton packed = new() {
        Content = L.T("標準（ドットを詰めて表示）", "Standard (dots packed together)"),
        GroupName = "lcd"
    };
    readonly RadioButton real = new() {
        Content = L.T("リアル（実機の液晶のようにドットの間をあける）", "Real (dots apart, as on the real LCD)"),
        GroupName = "lcd"
    };
    /// <summary>
    /// 残像の選択：なし、見やすい残像、実機に近い残像（どれかを選ぶ組）。
    /// </summary>
    readonly RadioButton noAfterimage = new() {
        Content = L.T("残像なし", "No afterimage"),
        GroupName = "afterimage"
    };
    readonly RadioButton smoothAfterimage = new() {
        Content = L.T("見やすい残像（フレーム補完）", "Easy-to-read afterimage (frame interpolation)"),
        GroupName = "afterimage"
    };
    readonly RadioButton realAfterimage = new() {
        Content = L.T("実機に近い残像", "Afterimage like the real LCD"),
        GroupName = "afterimage"
    };
    /// <summary>
    /// 液晶のコントラストのつまみ（0〜100）。
    /// </summary>
    readonly Slider contrast = new() {
        Minimum = 0,
        Maximum = 100,
        Width = 250,
        TickFrequency = 10,
        SmallChange = 1,
        LargeChange = 10,
        IsSnapToTickEnabled = false
    };
    /// <summary>
    /// コントラストの値の表示（つまみの右）。
    /// </summary>
    readonly TextBlock contrastText = Ui.Label("", 30);
    /// <summary>ウィンドウの表示の選択（WindowView の順）。</summary>
    readonly RadioButton[] views = [
        ViewChoice(L.T("通常（タイトル・ボタンを表示）", "Normal (title and buttons)")),
        ViewChoice(L.T("本体だけ", "Case only")),
        ViewChoice(L.T("画面だけ", "Screen only"))
    ];
    /// <summary>画面の向きの選択（0・90・180・270 度の順）。</summary>
    readonly RadioButton[] rotations = [.. new[] { 0, 90, 180, 270 }.Select(d => new RadioButton {
        Content = d == 0 ? L.T("回さない", "Upright") : L.T($"{d} 度", $"{d}°"),
        GroupName = "rotation"
    })];
    /// <summary>
    /// <see cref="Sync"/> で欄を合わせている間 <c>true</c>（その間の変更は知らせない）。
    /// </summary>
    bool syncing;
    /// <summary>画面の向きを変えたときに呼ぶ処理（右へ回す角度）。メインウィンドウが入れる。</summary>
    internal Action<int>? RotationChanged;
    /// <summary>
    /// 液晶の表示かコントラストを変えたときに呼ぶ処理（リアル表示か、コントラスト 0〜100）。メインウィンドウが入れる。
    /// </summary>
    internal Action<bool, int>? LcdChanged;
    /// <summary>残像を変えたときに呼ぶ処理（使うか、実機に近いものか）。</summary>
    internal Action<bool, bool>? AfterimageChanged;
    /// <summary>
    /// ウィンドウの表示を変えたときに呼ぶ処理。メインウィンドウが入れる。
    /// </summary>
    internal Action<WindowView>? ViewChanged;
    /// <summary>
    /// ウィンドウの表示の選択肢を1つ作る（3つは同じ組）。
    /// </summary>
    /// <param name="text">選択肢の文字。</param>
    /// <returns>作ったラジオボタン。</returns>
    static RadioButton ViewChoice(string text) => new() { Content = text, GroupName = "view" };
    /// <summary>
    /// ウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 欄は空のまま。作ったあと、メインウィンドウが <see cref="LcdChanged"/>・<see cref="AfterimageChanged"/>・<see cref="ViewChanged"/> を入れ、
    /// <see cref="Sync"/> で今の値に合わせる。選んだものはすぐにそれぞれの処理に知らせる。
    /// </remarks>
    internal DisplayWindow() : base(L.T("画面設定", "Display"), 540) {
        var motionNote = Ui.Note(
            L.T(
                "1ドットずつ動くものをなめらかに滑らせ、ちらつきも抑えます。",
                "Things moving a dot at a time slide smoothly, without flicker."),
            440);
        motionNote.Margin = new Thickness(28, 0, 0, 0);
        var realNote = Ui.Note(
            L.T(
                "実機の液晶を撮って測った速さと濃さで表示します。動くものは尾を引き、点滅は実機と同じ濃さの灰色や、ゆっくりした明暗のうねりになります。PC-E650・PC-E500S・PC-U6000 の ROM では PC-E650 の液晶、ほかの ROM では PC-E500 の液晶の値を使います。",
                "Shown as fast and as dark as the real LCD, as filmed: moving things leave a trail, and blinking gives the same greys, or a slow swell of light and dark, as on the real glass. PC-E650, PC-E500S and PC-U6000 ROMs use the PC-E650's LCD; other ROMs the PC-E500's."),
            440);
        realNote.Margin = new Thickness(28, 0, 0, 0);
        var contrastNote = Ui.Note(
            L.T(
                "ドットと表示シンボルの濃さが一緒に変わります（実機のつまみと同じ）。",
                "The dots and legends darken together, as with the real dial."),
            440);
        var viewNote = Ui.Note(
            L.T(
                "本体のキーのない所をダブルクリックしても切り替わります。右クリックでメニュー。",
                "A double-click on the case off the keys switches too. Right-click for the menu."),
            440);
        var rotationNote = Ui.Note(
            L.T(
                "本体の絵を右へ回します。縦長の画面のゲームに使います。",
                "Turns the picture clockwise, for games with an upright screen."),
            440);
        var defaultContrast = Ui.Button(L.T("標準に戻す", "Default"), () => contrast.Value = LcdGlass.DefaultContrast);
        var body = new StackPanel {
            Spacing = 10,
            Children = {
                Ui.CardOf(L.T("液晶の表示", "LCD"), Ui.Stack(packed, real)),
                Ui.CardOf(
                    L.T("液晶の残像", "LCD afterimage"),
                    Ui.Stack(noAfterimage, smoothAfterimage, motionNote, realAfterimage, realNote)),
                Ui.CardOf(
                    L.T("液晶のコントラスト", "LCD contrast"),
                    Ui.Stack(Ui.Row(contrast, contrastText, defaultContrast), contrastNote)),
                Ui.CardOf(L.T("ウィンドウの表示", "Window"), Ui.Stack([.. views, viewNote])),
                Ui.CardOf(L.T("画面の向き", "Rotation"), Ui.Stack(Ui.Row(rotations), rotationNote))
            }
        };
        Fill(body, Ui.Footer(null, Ui.Button(L.T("閉じる", "Close"), Close)));
        // コントラストの数字を書き直し、合わせている最中でなければ液晶の表示（dots ならリアル）とコントラストを知らせる。
        // Each choice says what it is: when one is picked, the other of the group is still checked.
        // どちらを選んだかは、選ばれた本人が伝える（選ばれたと知らせる時点では、同じ組のほかの選択はまだ外れていない）。
        void Lcd(bool dots) {
            contrastText.Text = ((int)contrast.Value).ToString();
            if (!syncing)
                LcdChanged?.Invoke(dots, (int)contrast.Value);
        }
        packed.IsCheckedChanged += (_, _) => {
            if (packed.IsChecked == true)
                Lcd(false);
        };
        real.IsCheckedChanged += (_, _) => {
            if (real.IsChecked == true)
                Lcd(true);
        };
        contrast.ValueChanged += (_, _) => Lcd(real.IsChecked == true);
        foreach (var choice in (RadioButton[])[noAfterimage, smoothAfterimage, realAfterimage])
            choice.IsCheckedChanged += (_, _) => {
                if (!syncing && choice.IsChecked == true)
                    AfterimageChanged?.Invoke(choice != noAfterimage, choice == realAfterimage);
            };
        for (int i = 0; i < rotations.Length; i++) {
            int degrees = i * 90;
            var choice = rotations[i];
            choice.IsCheckedChanged += (_, _) => {
                if (!syncing && choice.IsChecked == true)
                    RotationChanged?.Invoke(degrees);
            };
        }
        for (int i = 0; i < views.Length; i++) {
            var view = (WindowView)i;
            var choice = views[i];
            choice.IsCheckedChanged += (_, _) => {
                if (!syncing && choice.IsChecked == true)
                    ViewChanged?.Invoke(view);
            };
        }
    }
    /// <summary>テスト用：液晶の表示とコントラストを選ぶ（押したときと同じに知らせる）。</summary>
    /// <param name="realLcd"><c>true</c> ならリアル、<c>false</c> なら標準。</param>
    /// <param name="lcdContrast">コントラスト（0〜100）。</param>
    internal void TestSet(bool realLcd, int lcdContrast) {
        (realLcd ? real : packed).IsChecked = true;
        contrast.Value = lcdContrast;
    }
    /// <summary>テスト用：液晶の表示だけを選ぶ（コントラストは動かさない）。</summary>
    /// <param name="realLcd"><c>true</c> ならリアル、<c>false</c> なら標準。</param>
    internal void TestLcd(bool realLcd) => (realLcd ? real : packed).IsChecked = true;
    /// <summary>テスト用：ウィンドウの表示を選ぶ。</summary>
    /// <param name="view">選ぶ表示（押したときと同じに <see cref="ViewChanged"/> へ知らせる）。</param>
    internal void TestView(WindowView view) => views[(int)view].IsChecked = true;
    /// <summary>テスト用：画面の向きを選ぶ（押したときと同じに <see cref="RotationChanged"/> へ知らせる）。</summary>
    /// <param name="degrees">0・90・180・270。</param>
    internal void TestRotation(int degrees) => rotations[degrees / 90].IsChecked = true;
    /// <summary>表示を今の値に合わせる（メインウィンドウ側で変わったとき）。変更は知らせない。</summary>
    /// <remarks>
    /// ウィンドウを開いたときと、メインウィンドウの側でウィンドウの表示が変わったときにメインウィンドウが呼ぶ。
    /// </remarks>
    /// <param name="realLcd"><c>true</c> ならリアル表示。</param>
    /// <param name="lcdContrast">コントラスト（0〜100）。</param>
    /// <param name="view">ウィンドウの表示。</param>
    /// <param name="lcdAfterimage">残像を使うか（<c>false</c> なら「残像なし」）。</param>
    /// <param name="realLike">実機に近い残像か（<paramref name="lcdAfterimage"/> が <c>true</c> のときだけ使う）。</param>
    /// <param name="rotation">画面の向き（右へ回す角度）。</param>
    internal void Sync(bool realLcd, int lcdContrast, WindowView view, bool lcdAfterimage, bool realLike, int rotation) {
        syncing = true;
        try {
            (realLcd ? real : packed).IsChecked = true;
            (!lcdAfterimage ? noAfterimage : realLike ? realAfterimage : smoothAfterimage).IsChecked = true;
            contrast.Value = lcdContrast;
            contrastText.Text = lcdContrast.ToString();
            views[(int)view].IsChecked = true;
            rotations[rotation / 90 % 4].IsChecked = true;
        } finally { syncing = false; }
    }
}

/// <summary>CE-140F のトレース（コマンドとエラーの記録）のウィンドウ。</summary>
internal sealed class DiskWindow : AppWindow
{
    /// <summary>
    /// 保存先と通信の記録の表示（読むだけ。選んでコピーできる）。
    /// </summary>
    readonly TextBox text = new() {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = Ui.Mono,
        FontSize = 12,
        BorderThickness = new Thickness(0),
        TextWrapping = TextWrapping.NoWrap
    };
    /// <summary>
    /// 「自動更新」（入っていれば 500 ミリ秒ごとに記録を読み直す）。
    /// </summary>
    readonly CheckBox live = new() { Content = L.T("自動更新", "Auto refresh"), IsChecked = true };
    /// <summary>
    /// 自動更新のタイマー（開いている間だけ動く）。
    /// </summary>
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>
    /// 今のコアを返す（ROM がなければ null）。
    /// </summary>
    readonly Func<Core?> read;
    /// <summary>
    /// CE-140F の保存フォルダを返す。
    /// </summary>
    readonly Func<string> folder;
    /// <summary>
    /// ウィンドウを作る。開くと記録を読み、自動更新を始める（閉じると止める）。
    /// </summary>
    /// <param name="read">今のコアを返す（ROM がなければ null）。</param>
    /// <param name="folder">CE-140F の保存フォルダを返す（設定が変わっても今のものを読むため関数で渡す）。</param>
    internal DiskWindow(Func<Core?> read, Func<string> folder) : base("CE-140F / X:", 760, 500) {
        this.read = read;
        this.folder = folder;
        MinWidth = 460;
        MinHeight = 300;
        var openFolder = Ui.Button(L.T("保存フォルダを開く", "Open folder"), async () => {
            try {
                Directory.CreateDirectory(folder());
                Ui.Launch(folder());
            } catch (Exception ex) {
                await Ask.Message(this, ex.Message);
            }
        });
        Fill(
            Ui.CardOf(L.T("通信の記録", "Exchange log"), text),
            Ui.Footer(
                live,
                openFolder,
                Ui.Button(L.T("更新", "Refresh"), Render),
                Ui.Button(L.T("閉じる", "Close"), Close)));
        timer.Tick += (_, _) => {
            if (live.IsChecked == true)
                Render();
        };
        Opened += (_, _) => {
            Render();
            timer.Start();
        };
        Closed += (_, _) => timer.Stop();
    }
    /// <summary>
    /// 保存先とコアの通信の記録（<see cref="Core.DiskTrace"/>）を読み直して表示する。
    /// </summary>
    /// <remarks>
    /// 中身が同じとき、またはコピーのために文字を選んでいる間は書き換えない。書き換えたらカーソルを最後に置く。
    /// </remarks>
    void Render() {
        string header = L.T("保存先: ", "Folder: ") + folder();
        string now = header + "\n\n" + (read()?.DiskTrace() ?? L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        // A selection being made (to copy) is not swept away.
        if (text.Text == now || text.SelectionStart != text.SelectionEnd)
            return;
        text.Text = now;
        text.CaretIndex = now.Length;
    }
}

/// <summary>LCD 文字のコピー・貼り付けのウィンドウ。</summary>
internal sealed class TextWindow : AppWindow
{
    /// <summary>
    /// 読み取った LCD の文字（読むだけ。選んでコピーできる）。
    /// </summary>
    readonly TextBox text = new() {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = Ui.Mono,
        FontSize = 17,
        TextWrapping = TextWrapping.NoWrap,
        MinHeight = 120,
        BorderThickness = new Thickness(0)
    };
    /// <summary>
    /// 操作の結果の文（下の帯の左）。
    /// </summary>
    readonly TextBlock result = new() {
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Paint.Solid(Ui.SubText)
    };
    /// <summary>
    /// ウィンドウを作る。開くと画面を読み取る。
    /// </summary>
    /// <param name="read">LCD の文字（40 桁 × 4 行）を返す。ROM がなければ空の文字を返す。</param>
    /// <param name="paste">文字をキー入力として本体へ送り、結果の文を返す（<see cref="IKeyInput.Paste"/> など）。</param>
    internal TextWindow(Func<string> read, Func<string, string> paste)
        : base(L.T("LCD文字のコピー・貼り付け", "LCD text copy and paste"), 760, 400) {
        MinWidth = 600;
        MinHeight = 320;
        // LCD の文字を読み直して欄に入れる。
        void Refresh() {
            text.Text = read();
            result.Text = L.T("画面を読み取りました。", "Screen read.");
        }
        var tools = Ui.Row(
            Ui.Button(L.T("画面を更新", "Refresh"), Refresh),
            Ui.Button(L.T("全選択", "Select all"), () => {
                text.Focus();
                text.SelectAll();
            }),
            Ui.Button(L.T("選択範囲をコピー", "Copy selection"), async () => await CopySelection()),
            Ui.Button(L.T("クリップボードから貼り付け", "Paste from clipboard"), async () => await PasteClipboard(paste)));
        tools.Margin = new Thickness(0, 0, 0, 8);
        var card = new DockPanel();
        DockPanel.SetDock(tools, Dock.Top);
        card.Children.AddRange([tools, text]);
        var note = Ui.Note(L.T(
            "LCD を 40 桁 × 4 行の文字で読み取ります。貼り付けは ASCII と改行をキー入力として送ります。",
            "Reads the LCD as 40 × 4 characters. Paste types ASCII and line breaks as keys."));
        note.Margin = new Thickness(0, 0, 0, 8);
        var body = new DockPanel();
        DockPanel.SetDock(note, Dock.Top);
        body.Children.AddRange([note, Ui.CardOf(L.T("LCD の文字", "LCD text"), card)]);
        Fill(body, Ui.Footer(result, Ui.Button(L.T("閉じる", "Close"), Close)));
        Opened += (_, _) => Refresh();
    }
    /// <summary>選んだ文字（選んでいなければ全部）をクリップボードに写す。</summary>
    /// <remarks>
    /// 結果（コピーした文字数、写す文字がない、できなかった理由）を下の帯に書く。
    /// </remarks>
    /// <returns>終わると完了するタスク（例外は外に出さない）。</returns>
    async Task CopySelection() {
        string value = text.SelectedText is { Length: > 0 } selected ? selected : text.Text ?? "";
        if (value.Length == 0) {
            result.Text = L.T("コピーする文字がありません。", "Nothing to copy.");
            return;
        }
        try {
            if (Clipboard is not null)
                await Clipboard.SetTextAsync(value);
            result.Text = L.T($"{value.Length}文字をコピーしました。", $"Copied {value.Length} characters.");
        } catch (Exception ex) {
            result.Text = L.T("コピーできません: ", "Could not copy: ") + ex.Message;
        }
    }
    /// <summary>クリップボードの文字を paste（キー入力として送る）に渡し、その答えを下の帯に出す。</summary>
    /// <param name="paste">文字を送り、結果の文を返す処理（コンストラクタで受け取ったもの）。</param>
    /// <returns>終わると完了するタスク（例外は外に出さず、理由を下の帯に書く）。</returns>
    async Task PasteClipboard(Func<string, string> paste) {
        try {
            string? value = Clipboard is null ? null : await Clipboard.TryGetTextAsync();
            result.Text = string.IsNullOrEmpty(value)
                ? L.T("クリップボードに文字列がありません。", "The clipboard has no text.")
                : paste(value);
        } catch (Exception ex) {
            result.Text = L.T("貼り付けできません: ", "Could not paste: ") + ex.Message;
        }
    }
}

/// <summary>機械語エリアの大きさを決めるウィンドウ。</summary>
internal sealed class MachineCodeWindow : AppWindow
{
    /// <summary>機械語エリアの終わりの次の番地（エリアは BFBFF から下に取る）。</summary>
    const int AreaEnd = 0xbfc00;
    /// <summary>「適用」で呼ぶ処理（新しい大きさ）。false ならウィンドウを閉じない。</summary>
    internal Func<int, Task<bool>>? Apply;
    /// <summary>
    /// 大きさの欄（バイト数を16進で）。
    /// </summary>
    readonly TextBox size = new() { Width = 100, FontFamily = Ui.Mono };
    /// <summary>テスト用：大きさの欄を value（16進で表示）にする。</summary>
    /// <param name="value">大きさ（バイト）。</param>
    internal void TestSet(int value) => size.Text = value.ToString("X");
    /// <summary>
    /// ウィンドウを作る。今の内蔵 RAM の並びと、入力した大きさにしたあとの並びを2本の帯で見せる。
    /// </summary>
    /// <remarks>
    /// 作ったあと、メインウィンドウが <see cref="Apply"/> を入れる。入力した大きさは 0 から
    /// <paramref name="current"/> と <paramref name="largest"/> の大きいほうまでに収める。
    /// </remarks>
    /// <param name="layout">今の内蔵 RAM の並び（<see cref="RamLayout.Internal"/>）。</param>
    /// <param name="current">今の機械語エリアの大きさ（バイト）。欄のはじめの値。</param>
    /// <param name="largest">取れる最大の大きさ（バイト）。</param>
    internal MachineCodeWindow(List<Region> layout, int current, int largest)
        : base(L.T("機械語エリア", "Machine-code area"), 640) {
        var now = new MemoryBar { Emphasis = RegionKind.MachineCode, Legend = false };
        var after = new MemoryBar { Emphasis = RegionKind.MachineCode };
        var title = Ui.Heading("");
        var bytes = Ui.Label("");
        size.Text = current.ToString("X");
        // The size typed in, kept within what can be taken; the current size when it is not hex.
        // 入力した大きさ（取れる範囲に収める）。16進でなければ今の大きさ。
        int Entered() => int.TryParse(size.Text, NumberStyles.HexNumber, null, out int typed)
            ? Math.Clamp(typed, 0, Math.Max(current, largest))
            : current;
        // 入力した大きさのバイト数、適用後の題と並びを書き直す。
        void Show() {
            int value = Entered();
            bytes.Text = L.T(
                $"= {value:N0} バイト（{RamLayout.Size(value)}）",
                $"= {value:N0} bytes ({RamLayout.Size(value)})");
            title.Text = value == current ? L.T("適用後（変わりません）", "After (no change)")
                : value == 0 ? L.T("適用後（機械語エリアなし）", "After (no machine-code area)")
                : L.T($"適用後（機械語エリア {AreaEnd - value:X5}〜BFBFF）", $"After (machine code {AreaEnd - value:X5}-BFBFF)");
            after.SetRegions(RamLayout.WithMachineCode(layout, value));
        }
        // The buttons step by 100h and land on a whole 100h.
        // ボタンは 100h ずつ動かし、100h の切りのよい値にする。
        void Step(int by) {
            size.Text = Math.Clamp((Entered() + by) / 0x100 * 0x100, 0, Math.Max(current, largest)).ToString("X");
        }
        size.TextChanged += (_, _) => Show();
        now.SetRegions(layout);
        Show();
        var body = new StackPanel {
            Spacing = 12,
            Children = {
                Ui.CardOf(
                    L.T("内蔵 RAM の並び", "Internal RAM"),
                    Ui.Stack(Ui.Heading(L.T("今", "Now")), now, title, after)),
                Ui.Row(
                    Ui.Label(L.T("大きさ（16進）", "Size (hex)")),
                    size,
                    Ui.Button("−100", () => Step(-0x100)),
                    Ui.Button("+100", () => Step(0x100)),
                    bytes),
                Ui.Note(L.T(
                    $"BFBFF から下に取ります。0 で返します（最大 {largest:X}h）。BASIC の RUN・PRO の表示で使います。プログラムと変数は残ります。",
                    $"Taken below BFBFF; 0 gives it back (at most {largest:X}h). Use it at BASIC's RUN or PRO prompt; the program and variables stay."))
            }
        };
        var ok = Ui.Button(L.T("適用", "Apply"), async () => {
            if (Apply is null || await Apply(Entered()))
                Close();
        }, true);
        ok.IsDefault = true;
        Fill(body, Ui.Footer(null, ok, Ui.Button(L.T("閉じる", "Close"), Close)));
    }
}

/// <summary>
/// 新しいバージョンのお知らせ（変更点、ダウンロードのページ。install.sh かインストーラーで入れたものはここから更新でき、
/// .deb で入れたものには更新のコマンドを見せる）。
/// </summary>
internal sealed class UpdateWindow : AppWindow
{
    /// <summary>「このバージョンは通知しない」を押したか。</summary>
    internal bool Skip {
        get; private set;
    }
    /// <summary>新しいバージョンを入れ終えたか（エミュレータを起動し直す）。</summary>
    internal bool Updated {
        get; private set;
    }
    /// <summary>新しいインストーラーを起動したか（Windows。エミュレータは状態を保存して終わる）。</summary>
    internal bool Started {
        get; private set;
    }
    /// <summary>
    /// ダウンロードを止めるために使う（ダウンロードしていなければ null）。ウィンドウを閉じると止める。
    /// </summary>
    CancellationTokenSource? download;
    /// <summary>
    /// 「インストール」の処理の最中か（二度押しを防ぐ）と、install.sh で入れている最中か（その間は閉じさせない）。
    /// </summary>
    bool busy, installing;
    /// <summary>ウィンドウを作る。</summary>
    /// <remarks>
    /// 閉じたあと、呼んだ側が <see cref="Skip"/>・<see cref="Updated"/>・<see cref="Started"/> を見て次を決める。
    /// <paramref name="way"/> が <see cref="UpdateWay.Script"/>・<see cref="UpdateWay.Installer"/> なら「インストール」、
    /// <see cref="UpdateWay.DebCommand"/> なら「コマンドをコピー」のボタンを足す。
    /// </remarks>
    /// <param name="release">新しいバージョン</param>
    /// <param name="way">更新のしかた</param>
    /// <param name="programFolder">プログラムのフォルダ（Script のときに上書きする所）</param>
    internal UpdateWindow(Release release, UpdateWay way = UpdateWay.Page, string programFolder = "")
        : base(L.T("新しいバージョンのお知らせ", "New version"), way == UpdateWay.Page ? 620 : 700, 480) {
        var heading = Ui.Heading(L.T(
            $"新しいバージョン {release.Tag} が公開されています（今のバージョンは {UpdateCheck.Current}）。",
            $"Version {release.Tag} is out (this is {UpdateCheck.Current})."));
        heading.Margin = new Thickness(0, 0, 0, 10);
        var notes = new TextBox {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Text = (release.Notes.Length > 0 ? release.Notes : release.Name).Replace("\r\n", "\n")
        };
        var how = Ui.Note(HowToUpdate(way));
        how.Margin = new Thickness(0, 8, 0, 0);
        var bottom = new StackPanel { Spacing = 6 };
        bottom.Children.Add(how);
        if (way == UpdateWay.DebCommand)
            bottom.Children.Add(new SelectableTextBlock {
                Text = UpdateCheck.DebCommand,
                FontFamily = Ui.Mono,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
        var result = Ui.Note("");
        var body = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.AddRange([heading, bottom, Ui.CardOf(L.T("変更点", "Changes"), notes)]);
        var open = Ui.Button(L.T("ダウンロードのページを開く", "Open the download page"), async () => {
            try {
                UpdateCheck.Open(release.Url);
                Close();
            } catch (Exception ex) {
                await Ask.Message(this, ex.Message);
            }
        }, way == UpdateWay.Page);
        var skip = Ui.Button(L.T("このバージョンは通知しない", "Skip this version"), () => {
            Skip = true;
            Close();
        });
        var close = Ui.Button(L.T("閉じる", "Close"), Close);
        Button? main = way switch {
            UpdateWay.Script => ScriptButton(release, programFolder, open, skip),
            UpdateWay.Installer => InstallerButton(release, open, skip),
            UpdateWay.DebCommand => CopyCommandButton(result),
            _ => null
        };
        (main ?? open).IsDefault = true;
        Fill(body, main is null ? Ui.Footer(result, open, skip, close) : Ui.Footer(result, main, open, skip, close));
        // Closed while downloading, the download stops; once install.sh runs, it is let finish.
        Closing += (_, e) => {
            if (installing)
                e.Cancel = true;
            else
                download?.Cancel();
        };
    }
    /// <summary>更新のしかたの説明。</summary>
    /// <param name="way">更新のしかた。<see cref="UpdateWay.Script"/>・<see cref="UpdateWay.Installer"/> 以外は、Windows なら zip を展開する説明になる。</param>
    /// <returns>表示言語での説明の文。</returns>
    static string HowToUpdate(UpdateWay way) => way switch {
        UpdateWay.Script => L.T(
            "「インストール」を押すと、新しいバージョンをダウンロードして、リリースのものと同じか（SHA-256）を確かめ、install.sh で今のフォルダに上書きしてから起動し直します。ROM・RAM・設定はそのまま残ります。",
            "Install downloads the new version, checks that it is the release's own (SHA-256), puts it over this folder with install.sh and starts the emulator again. ROMs, RAM and settings stay."),
        // The installed copy on Windows updates by running the new installer, the zip copy by unpacking over itself.
        UpdateWay.Installer => L.T(
            "「インストール」を押すと、新しいインストーラー（-setup.exe）をダウンロードして、リリースのものと同じか（SHA-256）を確かめてから起動します。エミュレータは状態を保存して終わります。ROM・RAM・設定はそのまま残ります。",
            "Install downloads the new installer (-setup.exe), checks that it is the release's own (SHA-256) and starts it. The emulator saves its state and quits. ROMs, RAM and settings stay."),
        _ when OperatingSystem.IsWindows() => L.T(
            "更新：エミュレータを終了して、ダウンロードした zip を今の PC-E500.exe のフォルダに上書きで展開します。ROM・RAM・設定はそのまま残ります。インストーラー版（-setup.exe）なら、次からはこの画面から更新できます。",
            "To update: quit the emulator and unpack the downloaded zip over the folder of PC-E500.exe. ROMs, RAM and settings stay. With the installer version (-setup.exe), updates can be started from here."),
        UpdateWay.DebCommand => L.T(
            "更新：エミュレータを終了して、端末で次のコマンドを実行します（.deb で入れたときのもの）。ROM・RAM・設定はそのまま残ります。",
            "To update: quit the emulator and run this command in a terminal (for a copy put in with the .deb). ROMs, RAM and settings stay."),
        _ => L.T(
            "更新：エミュレータを終了して、ダウンロードしたものを今のフォルダに上書きで展開します。ROM・RAM・設定はそのまま残ります。",
            "To update: quit the emulator and unpack the download over its folder. ROMs, RAM and settings stay.")
    };
    /// <summary>「インストール」（ダウンロードして install.sh で今のフォルダに上書きし、起動し直す）。</summary>
    /// <remarks>
    /// 押すと <see cref="UpdateCheck.RunInstallScriptAsync"/> を呼ぶ。その間はボタンに進み具合（%、入れている間は「入れています…」）を出し、
    /// ほかのボタンを押せなくする。終われば <see cref="Updated"/> を <c>true</c> にして閉じる。
    /// 失敗したら理由を見せ、途中でやめたら何も表示せず、どちらのときもボタンを元に戻す。
    /// </remarks>
    /// <param name="release">入れるバージョン。</param>
    /// <param name="programFolder">上書きするプログラムのフォルダ。</param>
    /// <param name="open">「ダウンロードのページを開く」（処理の間は押せなくする）。</param>
    /// <param name="skip">「このバージョンは通知しない」（処理の間は押せなくする）。</param>
    /// <returns>作ったボタン（強調の色）。</returns>
    Button ScriptButton(Release release, string programFolder, Button open, Button skip) {
        string label = L.T("インストール", "Install");
        Button main = null!;
        main = Ui.Button(label, async () => {
            if (busy)
                return;
            busy = true;
            main.IsEnabled = open.IsEnabled = skip.IsEnabled = false;
            download = new CancellationTokenSource();
            // The button shows how far the download is, then that it is putting it in.
            var progress = new Progress<double>(p => {
                installing = p >= 1;
                main.Content = installing ? L.T("入れています…", "Installing…") : $"{p:P0}";
            });
            try {
                await UpdateCheck.RunInstallScriptAsync(release, programFolder, progress, download.Token);
                Updated = true;
                busy = installing = false;
                Close();
            } catch (OperationCanceledException) {
            } catch (Exception ex) {
                await Ask.Message(this, ex.Message);
            } finally {
                download.Dispose();
                download = null;
                busy = installing = false;
                if (!Updated) {
                    main.Content = label;
                    main.IsEnabled = open.IsEnabled = skip.IsEnabled = true;
                }
            }
        }, true);
        return main;
    }
    /// <summary>「インストール」（Windows。新しいインストーラーをダウンロードして起動する）。</summary>
    /// <remarks>
    /// 押すと <see cref="UpdateCheck.StartInstallerAsync"/> を呼ぶ。その間はボタンにダウンロードの進み具合（%）を出し、
    /// ほかのボタンを押せなくする。起動できれば <see cref="Started"/> を <c>true</c> にして閉じる。
    /// 失敗したら理由を見せ、途中でやめたら何も表示せず、どちらのときもボタンを元に戻す。
    /// </remarks>
    /// <param name="release">入れるバージョン。</param>
    /// <param name="open">「ダウンロードのページを開く」（処理の間は押せなくする）。</param>
    /// <param name="skip">「このバージョンは通知しない」（処理の間は押せなくする）。</param>
    /// <returns>作ったボタン（強調の色）。</returns>
    Button InstallerButton(Release release, Button open, Button skip) {
        string label = L.T("インストール", "Install");
        Button main = null!;
        main = Ui.Button(label, async () => {
            if (busy)
                return;
            busy = true;
            main.IsEnabled = open.IsEnabled = skip.IsEnabled = false;
            download = new CancellationTokenSource();
            // The button shows how far the download is.
            var progress = new Progress<double>(p => main.Content = $"{p:P0}");
            try {
                await UpdateCheck.StartInstallerAsync(release, progress, download.Token);
                Started = true;
                busy = false;
                Close();
            } catch (OperationCanceledException) {
            } catch (Exception ex) {
                await Ask.Message(this, ex.Message);
            } finally {
                download.Dispose();
                download = null;
                busy = false;
                if (!Started) {
                    main.Content = label;
                    main.IsEnabled = open.IsEnabled = skip.IsEnabled = true;
                }
            }
        }, true);
        return main;
    }
    /// <summary>「コマンドをコピー」（.deb の更新のコマンド。結果は result に出す）。</summary>
    /// <param name="result">結果（「コピーしました。」か、できなかった理由）を書く文字。</param>
    /// <returns>作ったボタン（強調の色）。</returns>
    Button CopyCommandButton(TextBlock result) => Ui.Button(L.T("コマンドをコピー", "Copy the command"), async () => {
        try {
            if (Clipboard is not null)
                await Clipboard.SetTextAsync(UpdateCheck.DebCommand);
            result.Text = L.T("コピーしました。", "Copied.");
        } catch (Exception ex) {
            result.Text = ex.Message;
        }
    }, true);
}

/// <summary>RAM のスロット1つを横の帯で描く（左が低い番地）。押すとその区画を知らせる。</summary>
internal sealed class MemoryBar : Control
{
    /// <summary>
    /// 文字の1行の高さと、帯の高さ（論理ピクセル）。
    /// </summary>
    const double Line = 17, BarHeight = 30;
    /// <summary>
    /// 描く区画（番地の低い順）。
    /// </summary>
    IReadOnlyList<Region> regions = [];
    /// <summary>描いた区画とその場所（押した所を探すのに使う）。</summary>
    readonly List<(Rect Area, Region Region)> laid = [];
    /// <summary>
    /// マウスを重ねている区画（なければ null）。明るく描く。
    /// </summary>
    Region? hover;
    /// <summary>
    /// <see cref="Marker"/> の値。
    /// </summary>
    int marker = -1;
    /// <summary>
    /// <see cref="BarTitle"/> の値。
    /// </summary>
    string title = "";
    /// <summary>
    /// 帯の上に書く題（空なら書かず、その分の高さも取らない）。
    /// </summary>
    internal string BarTitle {
        get => title;
        set {
            if (title == value)
                return;
            title = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }
    /// <summary>
    /// 目立たせる区画の種類（null ならすべて同じ）。ほかの種類は空き以外を薄く描く。作ったときに決める。
    /// </summary>
    internal RegionKind? Emphasis;
    /// <summary>
    /// 帯の下に区画の種類の凡例を描くか（作ったときに決める）。
    /// </summary>
    internal bool Legend = true;
    /// <summary>帯の下に印を付ける番地（-1 なら付けない）。</summary>
    internal int Marker {
        get => marker;
        set {
            if (marker != value) {
                marker = value;
                InvalidateVisual();
            }
        }
    }
    /// <summary>
    /// 区画を左クリックしたときに、その区画を知らせる（デバッガはその番地へ飛ぶ）。
    /// </summary>
    /// <remarks>
    /// 受け取る処理があれば、区画の上でカーソルが手の形になる。
    /// </remarks>
    internal event Action<Region>? RegionClicked;
    /// <summary>
    /// 描く区画を入れ替える（前と同じ並びなら何もしない）。
    /// </summary>
    /// <param name="value">区画（番地の低い順。空なら何も描かない）。</param>
    internal void SetRegions(IReadOnlyList<Region> value) {
        if (regions.SequenceEqual(value))
            return;
        regions = value;
        InvalidateMeasure();
        InvalidateVisual();
    }
    /// <summary>
    /// 描く文字を作る（UI の書体、12 ポイント）。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="color">文字の色。</param>
    /// <param name="bold"><c>true</c> ならやや太字。</param>
    /// <returns>描ける形にした文字。</returns>
    static FormattedText Form(string text, Color color, bool bold = false) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(Paint.Ui, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal),
        12,
        Paint.Solid(color));
    /// <summary>
    /// 今の区画にある種類（重なりなし、<see cref="RegionKind"/> の順）。凡例に並べる。
    /// </summary>
    /// <returns>種類の並び。</returns>
    IEnumerable<RegionKind> Kinds() => regions.Select(r => r.Kind).Distinct().OrderBy(k => k);
    /// <summary>
    /// 凡例の1項目の幅（色の四角と間の 28 と、名前の幅）。
    /// </summary>
    /// <param name="kind">区画の種類。</param>
    /// <returns>幅（論理ピクセル）。</returns>
    static double LegendWidth(RegionKind kind) => 28 + Form(RamLayout.KindName(kind), Colors.Black).Width;
    /// <summary>
    /// 凡例を幅 width で折り返したときの行数を数える（<see cref="DrawLegend"/> と同じ折り返し）。
    /// </summary>
    /// <param name="width">使える幅（論理ピクセル）。</param>
    /// <returns>行数（1 以上）。</returns>
    int LegendLines(double width) {
        int lines = 1;
        double x = 0;
        foreach (var kind in Kinds()) {
            double w = LegendWidth(kind);
            if (x > 0 && x + w > width) {
                lines++;
                x = 0;
            }
            x += w;
        }
        return lines;
    }
    /// <summary>
    /// 欲しい大きさを決める：幅は使える幅いっぱい、高さは題・帯・番地・凡例の分。
    /// </summary>
    /// <param name="available">使える大きさ（幅が無限なら 560 とする）。</param>
    /// <returns>欲しい大きさ。</returns>
    protected override Size MeasureOverride(Size available) {
        double width = double.IsInfinity(available.Width) ? 560 : available.Width;
        double titleHeight = title.Length > 0 ? Line + 4 : 0;
        double legendHeight = Legend ? LegendLines(width) * (Line + 3) : 0;
        return new Size(width, titleHeight + BarHeight + 10 + Line + 6 + legendHeight);
    }
    /// <summary>
    /// 題、区画の帯、両端の番地（先頭と最後の番地、16進5桁）、印、凡例を描く。
    /// </summary>
    /// <param name="g">描く先。</param>
    public override void Render(DrawingContext g) {
        laid.Clear();
        g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (regions.Count == 0)
            return;
        double y = 0;
        if (title.Length > 0) {
            g.DrawText(Form(title, Ui.Text, true), new Point(0, 0));
            y = Line + 4;
        }
        var bar = new Rect(0, y, Math.Max(10, Bounds.Width - 1), BarHeight);
        DrawRegions(g, bar);
        g.DrawRectangle(null, Paint.Pen(Ui.Border, 1), new RoundedRect(bar.Deflate(0.5), 6));
        y = bar.Bottom + 10;
        g.DrawText(Form($"{regions[0].Start:X5}", Ui.SubText), new Point(0, y));
        var end = Form($"{regions[^1].End - 1:X5}", Ui.SubText);
        g.DrawText(end, new Point(Bounds.Width - end.Width - 2, y));
        DrawMarker(g, bar);
        if (!Legend)
            return;
        DrawLegend(g, y + Line + 6);
    }
    /// <summary>帯の中の区画（色、名前と大きさ）を描き、その場所を laid に入れる。</summary>
    /// <remarks>
    /// 区画の幅は <see cref="RamLayout.Widths"/> で決める（小さな区画にも最低 6 の幅）。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="bar">帯の場所。</param>
    void DrawRegions(DrawingContext g, Rect bar) {
        var widths = RamLayout.Widths(regions, (int)bar.Width, 6);
        using (g.PushClip(new RoundedRect(bar, 6))) {
            double x = 0;
            for (int i = 0; i < regions.Count; i++) {
                var r = regions[i];
                var area = new Rect(x, bar.Y, widths[i], BarHeight);
                x += widths[i];
                laid.Add((area, r));
                var color = Paint.Of(RamLayout.Color(r.Kind, Ui.Dark));
                if (Emphasis is RegionKind em && r.Kind != em && r.Kind != RegionKind.Free)
                    color = Ui.Mix(color, Ui.Card, 0.45);
                g.FillRectangle(Paint.Solid(color), area);
                if (r == hover)
                    g.FillRectangle(Paint.Solid(Color.FromArgb(50, 255, 255, 255)), area);
                g.DrawLine(Paint.Pen(Ui.Card, 1), area.TopRight, area.BottomRight);
                // The name and size, or the name alone, or nothing, whichever fits.
                // 名前と大きさ、入らなければ名前だけ、それも入らなければ書かない。
                var ink = r.Kind == RegionKind.Free ? Ui.SubText : Colors.White;
                var text = Form(r.Name + "  " + RamLayout.Size(r.Size), ink);
                if (text.Width + 8 > area.Width)
                    text = Form(r.Name, ink);
                var centred = new Point(area.X + (area.Width - text.Width) / 2, area.Y + (BarHeight - text.Height) / 2);
                if (text.Width + 8 <= area.Width)
                    g.DrawText(text, centred);
            }
        }
    }
    /// <summary>帯の下に、Marker の番地を指す三角を描く。</summary>
    /// <remarks>
    /// Marker が負か、どの区画にもない番地なら描かない。区画の中の位置は番地の割合で決める。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="bar">帯の場所。</param>
    void DrawMarker(DrawingContext g, Rect bar) {
        if (marker < 0)
            return;
        var hit = laid.FirstOrDefault(l => marker >= l.Region.Start && marker < l.Region.End);
        if (hit.Region is null)
            return;
        double mx = hit.Area.X + hit.Area.Width * (marker - hit.Region.Start) / Math.Max(1, hit.Region.Size);
        var arrow = new StreamGeometry();
        using (var c = arrow.Open()) {
            c.BeginFigure(new Point(mx, bar.Bottom + 1), true);
            c.LineTo(new Point(mx - 5, bar.Bottom + 8));
            c.LineTo(new Point(mx + 5, bar.Bottom + 8));
            c.EndFigure(true);
        }
        g.DrawGeometry(Paint.Solid(Ui.Text), null, arrow);
    }
    /// <summary>区画の種類の凡例を top から描く（幅に入らなければ折り返す）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="top">1行目の上端の y 座標。</param>
    void DrawLegend(DrawingContext g, double top) {
        double x = 0, y = top;
        foreach (var kind in Kinds()) {
            double w = LegendWidth(kind);
            if (x > 0 && x + w > Bounds.Width) {
                x = 0;
                y += Line + 3;
            }
            var swatch = new RoundedRect(new Rect(x, y + 3, 10, 10), 2);
            g.DrawRectangle(Paint.Solid(Paint.Of(RamLayout.Color(kind, Ui.Dark))), null, swatch);
            g.DrawText(Form(RamLayout.KindName(kind), Ui.SubText), new Point(x + 14, y));
            x += w;
        }
    }
    /// <summary>
    /// 点 p にある区画を探す（最後に描いたときの場所で）。
    /// </summary>
    /// <param name="p">このコントロールの座標の点。</param>
    /// <returns>その区画。帯の外なら null。</returns>
    Region? At(Point p) => laid.FirstOrDefault(l => l.Area.Contains(p)).Region;
    /// <summary>
    /// マウスの下の区画を明るくし、その名前と番地の範囲・大きさをヒントに出す。
    /// </summary>
    /// <param name="e">マウスの動き。</param>
    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        var now = At(e.GetPosition(this));
        if (now == hover)
            return;
        hover = now;
        InvalidateVisual();
        Cursor = now is not null && RegionClicked is not null ? new Cursor(StandardCursorType.Hand) : null;
        string? tip = now is null
            ? null
            : $"{now.Name}\n{now.Start:X5}〜{now.End - 1:X5}  ({now.Size:X}h = {now.Size:N0} {L.T("バイト", "bytes")})";
        ToolTip.SetTip(this, tip);
    }
    /// <summary>
    /// マウスがこのコントロールの外へ出たら、明るくしていた区画を元に戻す。
    /// </summary>
    /// <param name="e">マウスの出入り。</param>
    protected override void OnPointerExited(PointerEventArgs e) {
        base.OnPointerExited(e);
        hover = null;
        InvalidateVisual();
    }
    /// <summary>
    /// 左ボタンを区画の上で離したら、<see cref="RegionClicked"/> でその区画を知らせる。
    /// </summary>
    /// <param name="e">マウスのボタンを離したイベント。</param>
    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left && At(e.GetPosition(this)) is { } r)
            RegionClicked?.Invoke(r);
    }
}
