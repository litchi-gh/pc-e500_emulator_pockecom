// SPDX-License-Identifier: GPL-2.0-or-later
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
namespace PokeCom;

// The PC end of the 15-pin serial port (COM:, src/native/serial.h): plug it in, give the machine a file
// or text to take (LOAD "COM:", INPUT # after OPEN "COM:"), and see or save what it sent (SAVE "COM:",
// PRINT #). The speed and form are the machine's own (OPEN "COM:…"): this end follows them. A COM port can
// stand in for the PC (SioComBridge), as in the PC-G850 emulator.
// 15 ピンのシリアルの PC の側：つなぎ、本体に受け取らせるファイルや文字を渡し、本体が送ったものを見る・保存する。速さと形は本体の設定に合わせる。
// PC-G850 エミュレータと同じく、PC の代わりに COM ポートをつなげる（SioComBridge）。
/// <summary>「15ピン通信」のウィンドウ。</summary>
internal sealed class SioWindow : AppWindow
{
    readonly Func<Core?> read;
    readonly Func<bool> getConnected;
    readonly Action<bool> setConnected;
    readonly Func<List<byte>> received;
    readonly CheckBox connect = new() {
        Content = Wrapped(L.T(
            "PC をつなぐ（CS・CD を上げ、本体の送るものを受け、渡したものを送る）",
            "Plug in the PC (CS and CD up; takes what the machine sends and sends what it is given)"))
    };
    readonly TextBlock settings = Ui.Note("", 600);
    readonly CheckBox asText = new() {
        IsChecked = true,
        Content = Wrapped(L.T(
            "テキストとして送る（改行を本体の行末にし、最後に EOF のコードを付ける）",
            "Send as text (newlines as the machine's end of line, its end-of-file code last)"))
    };
    readonly TextBox outgoing = new() {
        AcceptsReturn = true,
        FontFamily = Ui.Mono,
        Height = 90,
        TextWrapping = TextWrapping.NoWrap
    };
    readonly TextBlock pending = Ui.Label(""), count = Ui.Label("");
    readonly TextBox incoming = new() {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = Ui.Mono,
        Height = 150,
        TextWrapping = TextWrapping.NoWrap
    };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    /// <summary>incoming に出している、受け取ったもののバイト数（-1 なら出し直す）。</summary>
    int shownCount = -1;
    bool filling;
    readonly Func<SioComBridge?> com;
    readonly Func<string, int?, SioComBridge> openCom;
    readonly Action closeCom;
    readonly ComboBox ports = new() { Width = 160 };
    readonly Button comButton;
    readonly CheckBox paced = new() {
        Content = Wrapped(L.T(
            "1 行ごとに少し待つ（制御の線をつながずに実機へ送るとき）",
            "Wait a little after each line (sending to a real machine without the control lines)"))
    };
    readonly ComboBox speeds = new() { Width = 220 };
    /// <summary>PC 側の速さの選択肢（bps。speeds の 2 番目から）。</summary>
    static readonly int[] BaudRates = [300, 600, 1200, 2400, 4800, 9600];
    readonly TextBlock comState = Ui.Note("", 600);
    /// <param name="read">今のコア</param>
    /// <param name="getConnected">つないでいるか</param>
    /// <param name="setConnected">つなぐ・外す</param>
    /// <param name="received">本体が送ったバイト（メインウィンドウがためる）</param>
    /// <param name="com">PC の代わりにつないでいる COM ポート（なければ null）</param>
    /// <param name="openCom">COM ポートをつなぐ</param>
    /// <param name="closeCom">COM ポートを外す</param>
    internal SioWindow(Func<Core?> read, Func<bool> getConnected, Action<bool> setConnected, Func<List<byte>> received,
        Func<SioComBridge?> com, Func<string, int?, SioComBridge> openCom, Action closeCom)
        : base(L.T("15ピン通信（シリアル）", "15-pin serial"), 680) {
        this.read = read;
        this.getConnected = getConnected;
        this.setConnected = setConnected;
        this.received = received;
        this.com = com;
        this.openCom = openCom;
        this.closeCom = closeCom;
        comButton = Ui.Button(L.T("つなぐ", "Open"), () => _ = TryAsync(ToggleCom));
        speeds.Items.Add(L.T("本体の設定に合わせる", "As the machine's setting"));
        foreach (int baud in BaudRates)
            speeds.Items.Add($"{baud} bps");
        speeds.SelectedIndex = com() is { FollowsMachine: false } open ? Array.IndexOf(BaudRates, open.Baud) + 1 : 0;
        FillPorts();
        var body = new StackPanel {
            Spacing = 10,
            Children = { ConnectionCard(), ComCard(), SendCard(), ReceiveCard() }
        };
        Fill(body, Ui.Footer(null, Ui.Button(L.T("閉じる", "Close"), Close)));
        connect.IsCheckedChanged += (_, _) => {
            if (filling)
                return;
            _ = TryAsync(() => {
                if ((connect.IsChecked == true) != getConnected())
                    setConnected(connect.IsChecked == true);
                Refresh();
                return Task.CompletedTask;
            });
        };
        paced.IsCheckedChanged += (_, _) => {
            if (this.com() is { } bridge)
                bridge.Paced = paced.IsChecked == true;
        };
        speeds.SelectionChanged += (_, _) => {
            if (filling)
                return;
            if (this.com() is { } bridge && read() is { } core) {
                bridge.SetSpeed(Speed(), core);
                Refresh();
            }
        };
        timer.Tick += (_, _) => Refresh();
        Opened += (_, _) => {
            Refresh();
            timer.Start();
        };
        Closed += (_, _) => timer.Stop();
        Refresh();
    }
    /// <summary>折り返す文字（チェックボックスの長い説明に使う）。</summary>
    static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    /// <summary>「つなぎ方」の面。</summary>
    Border ConnectionCard() => Ui.CardOf(L.T("つなぎ方", "Connection"), Ui.Stack(
        connect,
        settings,
        Ui.Note(
            L.T(
                "速さ・形・行末・EOF は、本体の OPEN \"COM:…\" の設定に合わせます。本体の RR（受信可）が上がっている間だけ本体へ送ります。",
                "The speed, form, end of line and end-of-file code follow the machine's OPEN \"COM:…\". Bytes go to the machine only while its RR (ready to receive) is up."),
            600)));
    // A COM port in place of the PC: a real machine through a level converter, say (SioComBridge).
    // PC の代わりに COM ポートをつなぐ（レベル変換器の先の実機など。SioComBridge）。
    Border ComCard() => Ui.CardOf(L.T("COM ポート（実機などとつなぐ）", "COM port (to a real machine, say)"), Ui.Stack(
        Ui.Row(ports, Ui.Button(L.T("更新", "Refresh"), FillPorts), comButton),
        Ui.Row(Ui.Label(L.T("PC 側の速さ", "The PC's speed")), speeds),
        paced,
        comState,
        Ui.Note(
            L.T(
                "本体が送るものを COM ポートから出し、COM ポートに来たものを本体に渡します。ポートの速さは「PC 側の速さ」（つないだままでも変えられます）、語長・パリティ・ストップビットはつないだときの本体の設定です。どれも先の実機の設定と同じにしてください。フロー制御は RTS/CTS です。実機の 15 ピンは CMOS レベルなので、PC の RS-232C との間にはレベル変換器が要ります。",
                "What the machine sends goes out of the COM port, and what comes in goes to the machine. The port's speed is the PC's speed (it can change while open); its bits, parity and stop bits are the machine's setting when opened. Make them all the real machine's setting. The flow control is RTS/CTS. A real machine's 15 pins are CMOS level, so a level converter goes between it and a PC's RS-232C."),
            600)));
    /// <summary>「PC → 本体」の面。</summary>
    Border SendCard() => Ui.CardOf(
        L.T("PC → 本体（LOAD \"COM:\"、INPUT #）", "PC → machine (LOAD \"COM:\", INPUT #)"),
        Ui.Stack(
            asText,
            outgoing,
            Ui.Row(
                Ui.Button(L.T("ファイルを送る...", "Send a file..."), () => _ = TryAsync(SendFile)),
                Ui.Button(L.T("下の文字を送る", "Send the text below"), () => _ = TryAsync(SendText)),
                Ui.Button(L.T("送るのをやめる", "Stop sending"), StopSending),
                pending)));
    /// <summary>「本体 → PC」の面。</summary>
    Border ReceiveCard() => Ui.CardOf(
        L.T("本体 → PC（SAVE \"COM:\"、PRINT #）", "Machine → PC (SAVE \"COM:\", PRINT #)"),
        Ui.Stack(
            incoming,
            Ui.Row(
                Ui.Button(L.T("保存...", "Save..."), () => _ = TryAsync(SaveReceived)),
                Ui.Button(L.T("消す", "Clear"), ClearReceived),
                count)));
    /// <summary>選んだ PC 側の速さ（本体の設定に合わせるなら null）。</summary>
    int? Speed() => speeds.SelectedIndex > 0 ? BaudRates[speeds.SelectedIndex - 1] : null;
    /// <summary>COM ポートの一覧を読み直す（選んでいたものは残す）。</summary>
    void FillPorts() {
        string? was = ports.SelectedItem as string ?? com()?.Name;
        string[] names;
        try {
            // Shorter names first, so COM2 comes before COM10. 短い名前を先に（COM10 より COM2 が先）。
            names = System.IO.Ports.SerialPort.GetPortNames()
                .Distinct()
                .OrderBy(n => n.Length)
                .ThenBy(n => n, StringComparer.Ordinal)
                .ToArray();
        } catch (Exception) {
            names = [];
        }
        ports.Items.Clear();
        foreach (var name in names)
            ports.Items.Add(name);
        if (was is not null && names.Contains(was))
            ports.SelectedItem = was;
        else if (names.Length > 0)
            ports.SelectedIndex = 0;
    }
    /// <summary>COM ポートをつなぐ（つないでいれば外す）。</summary>
    Task ToggleCom() {
        if (com() is not null) {
            closeCom();
            Refresh();
            return Task.CompletedTask;
        }
        if (ports.SelectedItem is not string name)
            throw new InvalidOperationException(L.T("COM ポートを選んでください。", "Choose a COM port."));
        var bridge = openCom(name, Speed());
        bridge.Paced = paced.IsChecked == true;
        Refresh();
        return Task.CompletedTask;
    }
    async Task TryAsync(Func<Task> action) {
        try {
            await action();
        } catch (Exception ex) {
            await Ask.Message(this, ex.Message, Title ?? "");
        }
    }
    /// <summary>本体の線（ER・RR・RS）を読みやすく。</summary>
    static string Lines(Core core) {
        int bits = core.SioLines;
        string On(int bit, string name) => name + ((bits & bit) != 0 ? "↑" : "↓");
        return $"{On(0x40, "ER")} {On(0x20, "RR")} {On(0x10, "RS")}";
    }
    /// <summary>つなぎ方、送っていない数、受け取ったものの表示を読み直す。</summary>
    void Refresh() {
        var core = read();
        bool on = core is not null && getConnected();
        filling = true;
        try {
            if ((connect.IsChecked == true) != on)
                connect.IsChecked = on;
        } finally { filling = false; }
        connect.IsEnabled = core is not null;
        settings.Text = core is null ? "" : L.T("本体の設定: ", "The machine's setting: ") + SioText.Settings(core) + "　" + Lines(core);
        pending.Text = core is null
            ? ""
            : L.T($"送っていないもの {core.SioPending} バイト", $"{core.SioPending} bytes still to send");
        var bridge = com();
        string comText = bridge is null ? L.T("つなぐ", "Open") : L.T("外す", "Close");
        if (!Equals(comButton.Content, comText))
            comButton.Content = comText;
        ports.IsEnabled = bridge is null && core is not null;
        comButton.IsEnabled = core is not null;
        comState.Text = bridge is null
            ? L.T("COM ポートにはつないでいません。", "No COM port is open.")
            : L.T(
                $"{bridge.Name} につないでいます（{bridge.Settings}）。COM から受けた {bridge.BytesIn} バイト、COM へ出した {bridge.BytesOut} バイト（出していないもの {bridge.Waiting} バイト）。",
                $"{bridge.Name} is open ({bridge.Settings}). {bridge.BytesIn} bytes in from it, {bridge.BytesOut} out to it ({bridge.Waiting} waiting).")
                + (bridge.Error is string e ? "\n× " + e : "");
        comState.Foreground = Paint.Solid(bridge?.Error is not null ? Ui.Warn : Ui.SubText);
        var got = received();
        if (got.Count != shownCount && core is not null) {
            shownCount = got.Count;
            var (text, unknown) = SioText.FromMachine(
                got.ToArray(), SioText.EndOfFileCode(core), SioText.XonXoff(core));
            incoming.Text = text;
            incoming.CaretIndex = text.Length;
            count.Text = L.T($"{got.Count} バイト", $"{got.Count} bytes")
                + (unknown > 0 ? L.T($"（表せない {unknown} バイトは「?」）", $" ({unknown} shown as ?)") : "");
        }
    }
    /// <summary>本体へ送るバイトを渡す（つないでいなければ、つなぐ）。</summary>
    internal void Send(byte[] data, bool text) {
        var core = read() ?? throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        if (!getConnected())
            setConnected(true);
        if (text)
            data = SioText.ForMachine(core, new System.Text.UTF8Encoding(false).GetString(data));
        if (data.Length == 0)
            return;
        int queued = core.SioSend(data);
        if (queued < data.Length)
            throw new InvalidOperationException(L.T(
                $"{data.Length} バイトのうち {queued} バイトしか入れられませんでした。",
                $"Only {queued} of {data.Length} bytes could be queued."));
        Refresh();
    }
    Task SendText() {
        Send(System.Text.Encoding.UTF8.GetBytes(outgoing.Text ?? ""), asText.IsChecked == true);
        return Task.CompletedTask;
    }
    void StopSending() {
        read()?.SioClear();
        com()?.DropUntaken();
        Refresh();
    }
    void ClearReceived() {
        received().Clear();
        shownCount = -1;
        Refresh();
    }
    async Task SendFile() {
        var types = new[] {
            Ui.Type(L.T("BASIC・テキスト", "BASIC and text"), "*.bas", "*.txt"),
            Ui.Type(L.T("すべてのファイル", "All files"), "*")
        };
        if (await Ui.OpenFile(this, null, types) is not string path)
            return;
        if (new FileInfo(path).Length > 0x10000)
            throw new InvalidDataException(L.T("64KB を超えるファイルは送れません。", "Files larger than 64KB cannot be sent."));
        Send(File.ReadAllBytes(path), asText.IsChecked == true);
    }
    async Task SaveReceived() {
        var types = new[] {
            Ui.Type(L.T("テキスト", "Text"), "*.txt", "*.bas"),
            Ui.Type(L.T("そのままのバイト", "The bytes as they came"), "*.bin")
        };
        if (await Ui.SaveFile(this, null, "RECEIVED.txt", "txt", types) is not string path)
            return;
        // .txt and .bas as text in UTF-8; anything else as the bytes the machine sent.
        // .txt と .bas は UTF-8 のテキストに、ほかは本体が送ったバイトのまま。
        if (Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".bas" && read() is { } core) {
            var (text, _) = SioText.FromMachine(
                received().ToArray(), SioText.EndOfFileCode(core), SioText.XonXoff(core));
            AtomicFile.Write(path, new System.Text.UTF8Encoding(false).GetBytes(text));
            return;
        }
        AtomicFile.Write(path, received().ToArray());
    }
    /// <summary>テスト用：受け取ったものの表示。</summary>
    internal string TestReceived => incoming.Text ?? "";
    internal void TestRefresh() => Refresh();
    /// <summary>テスト用：見つかった COM ポートの数、つないでいるか、COM の状態の文。</summary>
    internal (int Ports, bool Open, string State) TestCom =>
        (ports.Items.Count, com() is not null, comState.Text ?? "");
}
