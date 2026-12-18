// SPDX-License-Identifier: GPL-2.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
namespace PokeCom;

/// <summary>紙を3倍に拡大して表示する。行単位でスクロールし、見えている行だけを描く。</summary>
internal sealed class PaperView : Panel
{
    /// <summary>
    /// 紙の 1 ドットを何ピクセル（論理ピクセル）で描くか。
    /// </summary>
    internal const int Zoom = 3;
    /// <summary>
    /// 紙の周りの余白（論理ピクセル）。
    /// </summary>
    const int Gap = 12;
    /// <summary>
    /// 表示する紙。
    /// </summary>
    readonly PrinterPaper paper;
    /// <summary>
    /// ROM の文字フォントを返す（20h から、1文字6バイト。見つからなければ空）。
    /// </summary>
    readonly Func<byte[]> font;
    /// <summary>
    /// 右の縦のスクロールバー（1 目盛りが紙の 1 行）。
    /// </summary>
    readonly ScrollBar scroll = new() {
        Orientation = Orientation.Vertical,
        HorizontalAlignment = HorizontalAlignment.Right,
        SmallChange = 1,
        AllowAutoHide = false
    };
    /// <summary>
    /// 見えている所の紙の絵（拡大はぼかさない）。
    /// </summary>
    readonly Image sheet = new() {
        Stretch = Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top
    };
    /// <summary>スクロールの最後の行（最新の行が見える位置）。</summary>
    int last;
    /// <summary>前に見たときまでに、紙の上から捨てられた行の数。</summary>
    long dropped;
    /// <summary>
    /// 紙の表示を作る（暗い灰色の地の上に紙を描く）。大きさが変わるたびに、スクロールの範囲と位置を直す。
    /// </summary>
    /// <param name="paper">表示する紙。</param>
    /// <param name="font">ROM の文字フォントを返す（ROM を替えても今のものを読むため関数で渡す）。</param>
    internal PaperView(PrinterPaper paper, Func<byte[]> font) {
        this.paper = paper;
        this.font = font;
        Background = Paint.Solid(70, 74, 80);
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(sheet, BitmapInterpolationMode.None);
        Children.AddRange([sheet, scroll]);
        scroll.ValueChanged += (_, _) => Draw();
        SizeChanged += (_, _) => PaperChanged();
    }
    /// <summary>
    /// 見える紙の高さ（紙のドット。1 以上）。
    /// </summary>
    int VisibleDots => Math.Max(1, ((int)Bounds.Height - Gap * 2) / Zoom);
    /// <summary>テスト用：見えている先頭の行。</summary>
    internal int FirstLine => (int)scroll.Value;
    /// <summary>
    /// 最新の行が見える位置までスクロールしているか（このときは新しい行に追従する）。
    /// </summary>
    internal bool AtBottom => scroll.Value >= last;
    /// <summary>
    /// テスト用：見える紙の高さ（ドット）。
    /// </summary>
    internal int TestVisibleDots => VisibleDots;
    /// <summary>
    /// 最後に描いた紙の高さ（ドット。描くものがなければ 0）。
    /// </summary>
    internal int RenderedDots {
        get; private set;
    }
    /// <summary>テスト用：line 行目が先頭に来るようにスクロールする。</summary>
    /// <param name="line">紙の行（0 から。スクロールできる範囲に収める）。</param>
    internal void ScrollTo(int line) => scroll.Value = Math.Clamp(line, 0, last);
    /// <summary>紙か大きさが変わったときに、スクロールの範囲と位置を直す（最新の行を見ていたら追従する）。</summary>
    /// <remarks>
    /// 前に見てから紙の上端で捨てられた行があれば、その分だけ見ている位置を上へずらし、同じ行を見せ続ける。
    /// 印字ウィンドウが紙の変化を見つけたときと、この表示の大きさが変わったときに呼ぶ。
    /// </remarks>
    internal void PaperChanged() {
        bool follow = scroll.Value >= last;
        // Lines dropped off the top since the last look move what is shown up by as many.
        // 前に見てから紙の上端で捨てられた行の数だけ、見ている位置を上へずらす。
        int droppedSince = (int)Math.Min(int.MaxValue, paper.Dropped - dropped);
        dropped = paper.Dropped;
        last = Math.Max(0, (paper.Height - VisibleDots + PrinterPaper.LineHeight - 1) / PrinterPaper.LineHeight);
        int page = Math.Max(1, VisibleDots / PrinterPaper.LineHeight);
        scroll.LargeChange = page;
        scroll.ViewportSize = page;
        scroll.Maximum = last;
        scroll.Value = follow ? last : Math.Clamp((int)scroll.Value - droppedSince, 0, last);
        Draw();
    }
    /// <summary>
    /// スクロールの位置から見える所の紙を絵にして、横の真ん中（狭ければ左の余白）に置く。
    /// </summary>
    /// <remarks>
    /// 見えている行だけを描く。描く高さがなければ絵を外す。
    /// </remarks>
    void Draw() {
        int top = (int)scroll.Value * PrinterPaper.LineHeight;
        int height = Math.Min(VisibleDots, paper.Height - top);
        RenderedDots = Math.Max(0, height);
        if (height <= 0) {
            sheet.Source = null;
            return;
        }
        sheet.Source = Picture(paper, font(), top, height);
        sheet.Width = PrinterPaper.Width * Zoom;
        sheet.Height = height * Zoom;
        sheet.Margin = new Thickness(Math.Max(Gap, (Bounds.Width - 18 - sheet.Width) / 2), Gap, 0, 0);
    }
    /// <summary>紙の一部を絵にする。</summary>
    /// <remarks>
    /// 1 ドットを 1 ピクセルにした 96 dpi の絵（拡大はしない）。「画像で保存」は紙の全体で呼ぶ。呼んだ側が Dispose する。
    /// </remarks>
    /// <param name="paper">紙。</param>
    /// <param name="font">ROM の文字フォント（20h から、1文字6バイト。空なら文字を描かない）。</param>
    /// <param name="top">描き始める位置（紙の上からのドット）。</param>
    /// <param name="height">描く高さ（ドット。1 以上）。</param>
    /// <returns>幅 <see cref="PrinterPaper.Width"/>、高さ <paramref name="height"/> の絵。</returns>
    internal static WriteableBitmap Picture(PrinterPaper paper, byte[] font, int top, int height) {
        var pixels = new int[PrinterPaper.Width * height];
        paper.Pixels(pixels, font, top, height);
        var bitmap = new WriteableBitmap(
            new PixelSize(PrinterPaper.Width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var frame = bitmap.Lock();
        for (int y = 0; y < height; y++)
            Marshal.Copy(pixels, y * PrinterPaper.Width, frame.Address + y * frame.RowBytes, PrinterPaper.Width);
        return bitmap;
    }
    /// <summary>
    /// ホイール1目盛りで紙を3行ずつ動かす。
    /// </summary>
    /// <param name="e">ホイールの動き。</param>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {
        base.OnPointerWheelChanged(e);
        scroll.Value = Math.Clamp(scroll.Value - Math.Round(e.Delta.Y * 3), 0, last);
    }
}

/// <summary>CE-126P のウィンドウ。紙の表示と、接続・紙を切る・コピー・保存・印刷の操作。</summary>
internal sealed class PrinterWindow : AppWindow
{
    /// <summary>
    /// CE-126P の紙（メインウィンドウのもの。ウィンドウを閉じても残る）。
    /// </summary>
    readonly PrinterPaper paper;
    /// <summary>
    /// 紙の表示。
    /// </summary>
    readonly PaperView view;
    /// <summary>
    /// ROM の文字フォントを返す（見つからなければ空）。
    /// </summary>
    readonly Func<byte[]> font;
    /// <summary>
    /// 印刷先へ送り出すもの（メインウィンドウのもの）。
    /// </summary>
    readonly IPrintOut output;
    /// <summary>
    /// 紙の上の説明（フォントがなければその旨）。
    /// </summary>
    readonly TextBlock note = Ui.Note("");
    /// <summary>
    /// 操作の結果と、送り出しの状態（下の帯）。
    /// </summary>
    readonly TextBlock result = new() {
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = Paint.Solid(Ui.SubText),
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(10, 0)
    };
    /// <summary>
    /// 紙とフォントの変化、送り出しの状態を見るタイマー（250 ミリ秒ごと。開いている間だけ動く）。
    /// </summary>
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    /// <summary>印刷先の選択（先頭は「なし」）。</summary>
    readonly ComboBox targets = new() { Width = 270 };
    /// <summary>描いたときの紙の番号（<see cref="PrinterPaper.Version"/>。紙が変わるたびに増える。まだ描いていなければ -1）。</summary>
    int shownVersion = -1;
    /// <summary>
    /// 描いたときの文字フォント（同じ配列かどうかで、ROM が替わったかを判断する）。
    /// </summary>
    byte[]? shownFont;
    /// <summary>
    /// 印刷先の一覧を入れている最中か（その間の選択の変化は知らせない）。
    /// </summary>
    bool fillingTargets;
    /// <summary>
    /// ROM の文字フォントがないときの説明。
    /// </summary>
    static string NoFont => L.T(
        "このROMの文字フォントが見つからないため、紙に文字を描けません。文字のコピーとテキスト保存は使えます。",
        "The character font of this ROM was not found, so the paper stays blank. Copying and saving the text still work.");
    /// <summary>
    /// 印刷先の一覧の先頭の「なし」の文字。
    /// </summary>
    static string NoTarget => L.T("なし（このウィンドウだけ）", "None (this window only)");
    /// <summary>
    /// 紙に何もないときの結果の文。
    /// </summary>
    static string NothingPrinted => L.T("印字がありません。", "Nothing printed.");
    /// <summary>
    /// 「接続」（CE-126P を本体につなぐか。下の帯の左）。
    /// </summary>
    readonly CheckBox attach;
    /// <summary>テスト用：紙の表示。</summary>
    internal PaperView TestView => view;
    /// <summary>
    /// テスト用：「接続」のチェックボックス。
    /// </summary>
    internal CheckBox TestAttach => attach;
    /// <summary>
    /// テスト用：下の帯の結果の文。
    /// </summary>
    internal string TestResult => result.Text ?? "";
    /// <summary>
    /// テスト用：紙の上の説明。
    /// </summary>
    internal string TestNote => note.Text ?? "";
    /// <summary>
    /// テスト用：紙を描き直す（<see cref="Render"/>）。
    /// </summary>
    internal void TestRender() => Render();
    /// <summary>
    /// テスト用：変わっていれば描き直す（<see cref="Follow"/>）。
    /// </summary>
    internal void TestFollow() => Follow();
    /// <summary>
    /// ウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 開くと紙を描き、印刷先を探し、250 ミリ秒ごとに紙の変化と送り出しの状態を見る（閉じると止める）。
    /// </remarks>
    /// <param name="paper">CE-126P の紙。</param>
    /// <param name="font">ROM の文字フォントを返す（20h から、1文字6バイト。見つからなければ空）。</param>
    /// <param name="connected">CE-126P を本体につないでいるか（「接続」のはじめの値）。</param>
    /// <param name="output">印刷先へ送り出すもの。</param>
    /// <param name="choose">印刷先を選んだときに呼ぶ処理（「なし」なら null）。</param>
    /// <param name="connect">「接続」を変えたときに呼ぶ処理（つなぐなら <c>true</c>）。</param>
    internal PrinterWindow(PrinterPaper paper, Func<byte[]> font, bool connected, IPrintOut output,
        Action<PrintTarget?> choose, Action<bool> connect) : base("CE-126P", 640, 720) {
        this.paper = paper;
        this.font = font;
        this.output = output;
        view = new PaperView(paper, font);
        MinWidth = 600;
        MinHeight = 420;
        attach = new CheckBox { Content = L.T("接続", "Connected"), IsChecked = connected };
        attach.IsCheckedChanged += (_, _) => {
            bool on = attach.IsChecked == true;
            connect(on);
            result.Text = on
                ? L.T("接続しました。", "Connected.")
                : L.T("外しました。LPRINT は印字されません。", "Disconnected. LPRINT prints nothing.");
        };
        var tools = ToolsRow();
        targets.SelectionChanged += (_, _) => {
            if (!fillingTargets)
                choose(targets.SelectedItem as PrintTarget);
        };
        FillTargets([]);
        var send = Ui.Row(
            Ui.Label(L.T("印刷先", "Print to")),
            targets,
            Ui.Button(L.T("更新", "Refresh"), RefreshTargets),
            Ui.Button(L.T("紙を印刷", "Print paper"), PrintPaper));
        var controls = Ui.CardOf(L.T("操作", "Controls"), Ui.Stack(tools, send));
        controls.Margin = new Thickness(0, 10, 0, 0);
        note.Margin = new Thickness(0, 0, 0, 8);
        var body = new DockPanel();
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(controls, Dock.Bottom);
        body.Children.AddRange([note, controls, Ui.CardOf(L.T("紙", "Paper"), view)]);
        var left = new DockPanel();
        DockPanel.SetDock(attach, Dock.Left);
        left.Children.AddRange([attach, result]);
        Fill(body, Ui.Footer(left, Ui.Button(L.T("閉じる", "Close"), Close)));
        string? shownStatus = null;
        timer.Tick += (_, _) => {
            Follow();
            if (output.Status != shownStatus) {
                if (shownStatus is not null)
                    result.Text = output.Status;
                shownStatus = output.Status;
            }
        };
        Opened += (_, _) => {
            Render();
            timer.Start();
            RefreshTargets();
        };
        Closed += (_, _) => timer.Stop();
    }
    /// <summary>紙の操作の行：紙を切る、文字のコピー、テキスト・画像で保存。</summary>
    /// <remarks>
    /// 「紙を切る」は紙の行をすべて消す。テキストは UTF-8（BOM なし）で保存する。
    /// </remarks>
    /// <returns>ボタンを並べた行。</returns>
    StackPanel ToolsRow() => Ui.Row(
        Ui.Button(L.T("紙を切る", "Clear"), () => {
            paper.Clear();
            Render();
        }),
        Ui.Button(L.T("文字をコピー", "Copy text"), async () => await CopyText()),
        Ui.Button(L.T("テキストで保存", "Save text"), () => Save(
            "txt",
            Ui.Type(L.T("テキスト", "Text"), "*.txt"),
            path => File.WriteAllText(path, paper.Text(), new UTF8Encoding(false)))),
        Ui.Button(L.T("画像で保存", "Save image"), SaveImage));
    /// <summary>
    /// 「文字をコピー」：紙の文字（<see cref="PrinterPaper.Text"/>）をクリップボードに写し、結果を下の帯に書く。
    /// </summary>
    /// <returns>終わると完了するタスク（例外は外に出さない）。</returns>
    async Task CopyText() {
        if (paper.Count == 0) {
            result.Text = NothingPrinted;
            return;
        }
        try {
            if (Clipboard is not null)
                await Clipboard.SetTextAsync(paper.Text());
            result.Text = L.T($"{paper.Count}行をコピーしました。", $"Copied {paper.Count} lines.");
        } catch (Exception ex) {
            result.Text = L.T("コピーできません: ", "Could not copy: ") + ex.Message;
        }
    }
    /// <summary>
    /// 「画像で保存」：紙の全体を 1 ドット 1 ピクセルの PNG で保存する（フォントがなければ保存せずに知らせる）。
    /// </summary>
    void SaveImage() {
        if (font().Length == 0) {
            result.Text = NoFont;
            return;
        }
        Save("png", Ui.Type("PNG", "*.png"), path => {
            using var bitmap = PaperView.Picture(paper, font(), 0, paper.Height);
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
        });
    }
    /// <summary>印刷先の一覧を作り直す（found と、今の印刷先。今の選択は残す）。</summary>
    /// <remarks>
    /// 先頭は「なし」。今の印刷先が見つからなくても一覧の最後に残す。作り直す間の選択の変化は知らせない。
    /// </remarks>
    /// <param name="found">見つかった印刷先。</param>
    void FillTargets(List<PrintTarget> found) {
        fillingTargets = true;
        var list = new List<object> { NoTarget };
        list.AddRange(found);
        if (output.Target is { } now && !found.Contains(now))
            list.Add(now);
        targets.ItemsSource = list;
        targets.SelectedItem = output.Target as object ?? NoTarget;
        fillingTargets = false;
    }
    /// <summary>
    /// 印刷先を別のスレッドで探し（<see cref="PrintOut.Find"/>）、一覧を作り直す。
    /// </summary>
    /// <remarks>
    /// 開いたときと「更新」で呼ぶ。待たずに戻る（async void）。
    /// </remarks>
    async void RefreshTargets() => FillTargets(await Task.Run(PrintOut.Find));
    /// <summary>
    /// 「紙を印刷」：紙の全体を今の印刷先へ送る（<see cref="IPrintOut.Sheet"/>）。
    /// </summary>
    /// <remarks>
    /// 紙に何もないとき、印刷先を選んでいないときは送らずに知らせる。送り出しの結果はあとで状態として下の帯に出る。
    /// </remarks>
    void PrintPaper() {
        if (paper.Count == 0) {
            result.Text = NothingPrinted;
            return;
        }
        if (output.Target is null) {
            result.Text = L.T("印刷先を選んでください。", "Choose a printer first.");
            return;
        }
        output.Sheet(paper.Lines.ToArray(), font());
        result.Text = L.T($"{paper.Count}行を送りました。", $"Sent {paper.Count} lines.");
    }
    /// <summary>
    /// 保存先を選んで紙を保存し、結果を下の帯に書く。
    /// </summary>
    /// <remarks>
    /// はじめのファイル名は「CE-126P-年月日-時分秒.拡張子」。紙に何もなければ保存しない。待たずに戻る（async void）。書けないときは理由を書く。
    /// </remarks>
    /// <param name="extension">拡張子（点なし。<c>"txt"</c>・<c>"png"</c>）。</param>
    /// <param name="type">選ぶ画面に出すファイルの種類。</param>
    /// <param name="write">選んだパスに書く処理。</param>
    async void Save(string extension, FilePickerFileType type, Action<string> write) {
        if (paper.Count == 0) {
            result.Text = NothingPrinted;
            return;
        }
        string name = "CE-126P-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "." + extension;
        if (await Ui.SaveFile(this, null, name, extension, type) is not string path)
            return;
        try {
            write(path);
            result.Text = L.T("保存しました: ", "Saved: ") + path;
        } catch (Exception ex) {
            result.Text = L.T("保存できません: ", "Could not save: ") + ex.Message;
        }
    }
    /// <summary>紙か ROM の文字フォントが変わっていれば、描き直す。</summary>
    void Follow() {
        if (shownVersion != paper.Version || !ReferenceEquals(shownFont, font()))
            Render();
    }
    /// <summary>
    /// 紙の説明を書き直し、紙の表示を直し（<see cref="PaperView.PaperChanged"/>）、題に行数を出す。
    /// </summary>
    void Render() {
        shownFont = font();
        note.Text = shownFont.Length == 0
            ? NoFont
            : L.T("LPRINT・LLIST の印字（24桁）。", "Output of LPRINT and LLIST (24 columns).");
        shownVersion = paper.Version;
        view.PaperChanged();
        Title = L.T($"CE-126P（{paper.Count}行）", $"CE-126P ({paper.Count} lines)");
    }
}
