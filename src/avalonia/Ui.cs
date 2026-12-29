// SPDX-License-Identifier: GPL-2.0-or-later
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ShapePath = Avalonia.Controls.Shapes.Path;
namespace PokeCom;

/// <summary>色と、ウィンドウの部品（Windows 版の Theme と同じ色・同じ並び）。</summary>
internal static class Ui
{
    /// <summary>
    /// アプリが今ダークテーマで表示しているか。
    /// </summary>
    /// <remarks>
    /// 下の色はどれも、読むたびにこの値でライトとダークを選ぶ。<see cref="Application.Current"/> がまだなければ <c>false</c>。
    /// </remarks>
    internal static bool Dark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
    /// <summary>
    /// 不透明な色を作る（<see cref="Color.FromRgb"/> の短い書き方）。
    /// </summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <returns>その色。</returns>
    static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    /// <summary>
    /// ウィンドウの地の色。
    /// </summary>
    internal static Color Window => Dark ? Rgb(32, 32, 32) : Rgb(243, 243, 243);
    /// <summary>
    /// 面（<see cref="CardOf"/>）と下の帯（<see cref="Footer"/>）、ステータスバーの地の色。
    /// </summary>
    internal static Color Card => Dark ? Rgb(43, 43, 43) : Rgb(251, 251, 251);
    /// <summary>
    /// 入力欄の地の色（デバッガの HEX 表示など）。
    /// </summary>
    internal static Color Input => Dark ? Rgb(28, 28, 28) : Colors.White;
    /// <summary>
    /// ふつうの文字の色。
    /// </summary>
    internal static Color Text => Dark ? Colors.White : Rgb(27, 27, 27);
    /// <summary>
    /// 控えめな文字の色（説明、ステータスバーのアイコンなど）。
    /// </summary>
    internal static Color SubText => Dark ? Rgb(200, 200, 200) : Rgb(96, 96, 96);
    /// <summary>
    /// 案内の文字の色（青系。デバッガの案内やチェックサムに使う）。
    /// </summary>
    internal static Color NoteText => Dark ? Rgb(153, 204, 255) : Rgb(0, 84, 166);
    /// <summary>
    /// 枠線と区切り線の色。
    /// </summary>
    internal static Color Border => Dark ? Rgb(62, 62, 62) : Rgb(214, 214, 214);
    /// <summary>
    /// 強調の色（「適用」などのボタン、押しているもの、点いているフラグ）。
    /// </summary>
    internal static Color Accent => Dark ? Rgb(76, 160, 255) : Rgb(0, 103, 192);
    /// <summary>
    /// マウスを重ねた所に重ねる半透明の色。
    /// </summary>
    internal static Color Hover => Dark
        ? Color.FromArgb(18, 255, 255, 255)
        : Color.FromArgb(14, 0, 0, 0);
    /// <summary>
    /// 警告の文字とアイコンの色。
    /// </summary>
    internal static Color Warn => Dark ? Rgb(252, 185, 0) : Rgb(157, 93, 0);
    /// <summary>
    /// 2つの色を混ぜる（赤・緑・青をそれぞれ直線で補間する）。
    /// </summary>
    /// <param name="a">t が 0 のときの色。</param>
    /// <param name="b">t が 1 のときの色。</param>
    /// <param name="t">b の割合（0〜1。範囲は確かめない）。</param>
    /// <returns>混ぜた不透明な色（a・b の透明度は使わない）。</returns>
    internal static Color Mix(Color a, Color b, double t) => Rgb(
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));
    /// <summary>等幅の書体。</summary>
    internal static readonly FontFamily Mono =
        new("Consolas, Liberation Mono, DejaVu Sans Mono, Noto Sans Mono, monospace");

    /// <summary>アイコン1つ（24×24 の線の絵）。</summary>
    /// <remarks>
    /// 線は太さ 1.6、端と角は丸い。24×24 の絵を <paramref name="size"/> の四角に拡大・縮小する。
    /// </remarks>
    /// <param name="data">線のパス（<see cref="Icons"/> の定数など。24×24 の座標、<see cref="Geometry.Parse"/> の書式）。</param>
    /// <param name="size">表示の幅と高さ（論理ピクセル）。</param>
    /// <param name="color">線の色（null なら <see cref="Text"/>）。</param>
    /// <returns>アイコンの部品（<see cref="Viewbox"/>）。</returns>
    internal static Control Icon(string data, double size = 16, Color? color = null) {
        var line = new ShapePath {
            Data = Geometry.Parse(data),
            Stroke = Paint.Solid(color ?? Text),
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round
        };
        return new Viewbox {
            Width = size,
            Height = size,
            Child = new Canvas { Width = 24, Height = 24, Children = { line } }
        };
    }
    /// <summary>
    /// 文字のボタンを作る（幅は 76 以上、文字は中央）。
    /// </summary>
    /// <param name="text">ボタンの文字。</param>
    /// <param name="click">押したときの処理。</param>
    /// <param name="accent"><c>true</c> なら強調の色のボタン（「適用」「OK」など、主な操作）。</param>
    /// <returns>作ったボタン。</returns>
    internal static Button Button(string text, Action click, bool accent = false) {
        var button = new Button {
            Content = text,
            MinWidth = 76,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (accent)
            button.Classes.Add("accent");
        button.Click += (_, _) => click();
        return button;
    }
    /// <summary>
    /// 行の見出しの文字を作る（上下の中央にそろえる）。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="width">幅（論理ピクセル。0 以下なら文字の幅）。</param>
    /// <returns>作った文字の部品。</returns>
    internal static TextBlock Label(string text, double width = 0) => new() {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Width = width > 0 ? width : double.NaN
    };
    /// <summary>
    /// 説明の文字を作る（12 ポイント、<see cref="SubText"/> の色、折り返す）。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="width">折り返す最大の幅（論理ピクセル。0 以下なら制限しない）。</param>
    /// <returns>作った文字の部品。</returns>
    internal static TextBlock Note(string text, double width = 0) => new() {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 12,
        Foreground = Paint.Solid(SubText),
        MaxWidth = width > 0 ? width : double.PositiveInfinity,
        HorizontalAlignment = HorizontalAlignment.Left
    };
    /// <summary>
    /// 部品を横に並べる（間は 8）。
    /// </summary>
    /// <param name="items">並べる部品（左から）。</param>
    /// <returns>部品を入れた横の <see cref="StackPanel"/>。</returns>
    internal static StackPanel Row(params Control[] items) {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.AddRange(items);
        return panel;
    }
    /// <summary>
    /// 部品を縦に並べる（間は 6）。
    /// </summary>
    /// <param name="items">並べる部品（上から）。</param>
    /// <returns>部品を入れた縦の <see cref="StackPanel"/>。</returns>
    internal static StackPanel Stack(params Control[] items) {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.AddRange(items);
        return panel;
    }
    /// <summary>
    /// 見出しの文字を作る（やや太字）。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <returns>作った文字の部品。</returns>
    internal static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold };
    /// <summary>題のついた面。</summary>
    /// <remarks>
    /// <see cref="Card"/> の地に <see cref="Border"/> の枠、角は丸い。題は中身の上に置く。
    /// </remarks>
    /// <param name="title">面の題（null なら題なし）。</param>
    /// <param name="content">面の中身。</param>
    /// <returns>作った面。</returns>
    internal static Border CardOf(string? title, Control content) {
        var dock = new DockPanel();
        if (title is not null) {
            var heading = Heading(title);
            heading.Margin = new Thickness(0, 0, 0, 8);
            DockPanel.SetDock(heading, Dock.Top);
            dock.Children.Add(heading);
        }
        dock.Children.Add(content);
        return new Border {
            Background = Paint.Solid(Card),
            BorderBrush = Paint.Solid(Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12),
            Child = dock
        };
    }
    /// <summary>ウィンドウの下の帯：左に left、右にボタン。</summary>
    /// <remarks>
    /// <see cref="AppWindow.Fill"/> に渡して、ウィンドウの下に置く。
    /// </remarks>
    /// <param name="left">左に置く部品（結果の文字やチェックボックスなど。null なら何も置かない）。</param>
    /// <param name="buttons">右に並べるボタン（左から）。</param>
    /// <returns>作った帯。</returns>
    internal static Border Footer(Control? left, params Button[] buttons) {
        var dock = new DockPanel();
        var right = Row(buttons);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(left ?? new Panel());
        return new Border {
            Background = Paint.Solid(Card),
            BorderBrush = Paint.Solid(Border),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10),
            Child = dock
        };
    }
    /// <summary>ファイルの種類（patterns は小文字と大文字の両方で選べるようにする）。</summary>
    /// <param name="name">ファイルを選ぶ画面に出す種類の名前。</param>
    /// <param name="patterns">ファイル名のパターン（<c>"*.bin"</c> など）。それぞれ大文字にしたものも加える。</param>
    /// <returns><see cref="OpenFile"/>・<see cref="SaveFile"/> に渡すファイルの種類。</returns>
    internal static FilePickerFileType Type(string name, params string[] patterns) => new(name) {
        Patterns = [.. patterns.SelectMany(p => new[] { p, p.ToUpperInvariant() }).Distinct()]
    };
    /// <summary>
    /// 「すべてのファイル」（<c>*</c>）の種類。<see cref="OpenFile"/>・<see cref="SaveFile"/> が一覧の最後に加える。
    /// </summary>
    internal static FilePickerFileType AllFiles => new(L.T("すべてのファイル", "All files")) { Patterns = ["*"] };
    /// <summary>開くファイルを選ぶ（やめたら null）。</summary>
    /// <param name="owner">選ぶ画面を出すウィンドウ。</param>
    /// <param name="folder">はじめに開くフォルダ（null ならシステムに任せる）。</param>
    /// <param name="types">選べる種類（最後に <see cref="AllFiles"/> を加える）。</param>
    /// <returns>選んだファイルのパス。やめたとき、またはローカルのパスにできないときは null。</returns>
    internal static async Task<string?> OpenFile(TopLevel owner, string? folder, params FilePickerFileType[] types) {
        var start = folder is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(folder);
        var files = await owner.StorageProvider.OpenFilePickerAsync(new() {
            FileTypeFilter = [.. types, AllFiles],
            SuggestedStartLocation = start
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
    /// <summary>保存先を選ぶ（やめたら null）。</summary>
    /// <param name="owner">選ぶ画面を出すウィンドウ。</param>
    /// <param name="folder">はじめに開くフォルダ（null ならシステムに任せる）。</param>
    /// <param name="name">はじめに出すファイル名。</param>
    /// <param name="extension">拡張子を書かなかったときに付ける拡張子（点なし。<c>"bin"</c> など）。</param>
    /// <param name="types">選べる種類（最後に <see cref="AllFiles"/> を加える）。</param>
    /// <returns>選んだ保存先のパス。やめたとき、またはローカルのパスにできないときは null。</returns>
    internal static async Task<string?> SaveFile(
        TopLevel owner, string? folder, string name, string extension, params FilePickerFileType[] types) {
        var start = folder is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(folder);
        var file = await owner.StorageProvider.SaveFilePickerAsync(new() {
            FileTypeChoices = [.. types, AllFiles],
            DefaultExtension = extension,
            SuggestedFileName = name,
            SuggestedStartLocation = start
        });
        return file?.TryGetLocalPath();
    }
    /// <summary>
    /// フォルダを選ぶ（やめたら null）。
    /// </summary>
    /// <param name="owner">選ぶ画面を出すウィンドウ。</param>
    /// <param name="title">選ぶ画面の題。</param>
    /// <returns>選んだフォルダのパス。やめたとき、またはローカルのパスにできないときは null。</returns>
    internal static async Task<string?> OpenFolder(TopLevel owner, string title) {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new() {
            Title = title
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
    /// <summary>フォルダやページを、システムの既定のもので開く。</summary>
    /// <remarks>
    /// 開けないときは <see cref="System.Diagnostics.Process.Start(System.Diagnostics.ProcessStartInfo)"/> の例外がそのまま出る（呼ぶ側で受ける）。
    /// </remarks>
    /// <param name="target">フォルダのパス、または URL。</param>
    internal static void Launch(string target) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
}

/// <summary>サブウィンドウに共通の部分：色、書体、Esc で閉じる動作。</summary>
internal class AppWindow : Window
{
    /// <summary>
    /// スタイルを選ぶときの型。派生したウィンドウにも <see cref="Window"/> のスタイルを当てる。
    /// </summary>
    protected override Type StyleKeyOverride => typeof(Window);
    /// <summary>
    /// 題・幅・高さを決めてウィンドウを作る。持ち主のウィンドウの中央に開き、タスクバーには出さない。
    /// </summary>
    /// <remarks>
    /// 高さを省くと、中身に合わせた高さで大きさを変えられないウィンドウになる。
    /// どのウィンドウも Esc で閉じ（中の部品が Esc を処理していなければ）、開いた画面の作業領域より高くはならない。
    /// 中身は派生したクラスが <see cref="Fill"/> で入れる。
    /// </remarks>
    /// <param name="title">ウィンドウの題。</param>
    /// <param name="width">幅（論理ピクセル）。</param>
    /// <param name="height">高さ（論理ピクセル。<see cref="double.NaN"/> なら中身に合わせる）。</param>
    internal AppWindow(string title, double width, double height = double.NaN) {
        Title = title;
        FontFamily = Paint.Ui;
        FontSize = 13;
        Background = Paint.Solid(Ui.Window);
        Width = width;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        if (double.IsNaN(height)) {
            SizeToContent = SizeToContent.Height;
            CanResize = false;
        } else
            Height = height;
        KeyDown += (_, e) => {
            if (e.Key == Key.Escape && !e.Handled) {
                e.Handled = true;
                Close();
            }
        };
        // Never taller than the screen it opens on.
        Opened += (_, _) => {
            if (Screens.ScreenFromWindow(this) is { } screen)
                MaxHeight = screen.WorkingArea.Height / screen.Scaling - 40;
        };
    }
    /// <summary>本文と下の帯を並べる。</summary>
    /// <remarks>
    /// ウィンドウの中身をこれで置き換える。本文には周りの余白を付ける（本文の Margin は上書きする）。
    /// </remarks>
    /// <param name="body">本文。</param>
    /// <param name="footer">下の帯（ふつうは <see cref="Ui.Footer"/> で作ったもの）。</param>
    /// <param name="scroll"><c>true</c> なら本文をスクロールできるようにする。</param>
    protected void Fill(Control body, Border footer, bool scroll = false) {
        var dock = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        body.Margin = new Thickness(16, 14, 16, 12);
        dock.Children.Add(scroll ? new ScrollViewer { Content = body } : body);
        Content = dock;
    }
}

/// <summary>メッセージと質問。</summary>
internal static class Ask
{
    /// <summary>text を見せてボタンで聞く。押したボタンの番号を返す（閉じたら cancelLast なら最後の番号、でなければ 0）。</summary>
    /// <remarks>
    /// <paramref name="owner"/> のモーダルのダイアログとして開き、閉じるまで待つ。最初のボタンが既定（Enter）で、強調の色になる。
    /// </remarks>
    /// <param name="owner">持ち主のウィンドウ。</param>
    /// <param name="title">ダイアログの題。</param>
    /// <param name="text">見せる文（選んでコピーできる。長ければスクロールする）。</param>
    /// <param name="cancelLast"><c>true</c> なら、ボタンを押さずに閉じたときに最後のボタンを押したことにする。</param>
    /// <param name="buttons">ボタンの文字（左から。1つ以上）。</param>
    /// <returns>押したボタンの番号（0 から）。</returns>
    static async Task<int> Show(Window owner, string title, string text, bool cancelLast, params string[] buttons) {
        int answer = cancelLast ? buttons.Length - 1 : 0;
        var window = new AppWindow(title, 480) { MinWidth = 300 };
        var choices = buttons
            .Select((label, i) => Ui.Button(label, () => { answer = i; window.Close(); }, i == 0))
            .ToArray();
        choices[0].IsDefault = true;
        var dock = new DockPanel();
        var footer = Ui.Footer(null, choices);
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(new ScrollViewer {
            MaxHeight = 420,
            Content = new SelectableTextBlock {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(18, 16)
            }
        });
        window.Content = dock;
        await window.ShowDialog(owner);
        return answer;
    }
    /// <summary>
    /// メッセージを「OK」のボタンだけで見せ、閉じるまで待つ（モーダル）。
    /// </summary>
    /// <param name="owner">持ち主のウィンドウ。</param>
    /// <param name="text">見せる文。</param>
    /// <param name="title">ダイアログの題（省くと <c>"PC-E500"</c>）。</param>
    /// <returns>ダイアログを閉じると終わるタスク。</returns>
    internal static Task Message(Window owner, string text, string title = "PC-E500") =>
        Show(owner, title, text, false, "OK");
    /// <summary>
    /// 「はい」「いいえ」で聞く（モーダル）。
    /// </summary>
    /// <param name="owner">持ち主のウィンドウ。</param>
    /// <param name="text">質問の文。</param>
    /// <param name="title">ダイアログの題。</param>
    /// <returns>「はい」なら <c>true</c>。「いいえ」と、ボタンを押さずに閉じたときは <c>false</c>。</returns>
    internal static async Task<bool> YesNo(Window owner, string text, string title) =>
        await Show(owner, title, text, true, L.T("はい", "Yes"), L.T("いいえ", "No")) == 0;
    /// <summary>
    /// 「はい」「いいえ」「キャンセル」で聞く（モーダル）。
    /// </summary>
    /// <param name="owner">持ち主のウィンドウ。</param>
    /// <param name="text">質問の文。</param>
    /// <param name="title">ダイアログの題。</param>
    /// <returns>押したボタン（ボタンの番号 0・1・2 をそのまま <see cref="ProgramLoader.Answer"/> にしたもの）。ボタンを押さずに閉じたときは「キャンセル」の番号。</returns>
    internal static async Task<ProgramLoader.Answer> YesNoCancel(Window owner, string text, string title) =>
        (ProgramLoader.Answer)await Show(
            owner, title, text, true, L.T("はい", "Yes"), L.T("いいえ", "No"), L.T("キャンセル", "Cancel"));
    /// <summary>文字を1つ聞く（やめたら null）。</summary>
    /// <remarks>
    /// 「名前」の欄が1つのダイアログをモーダルで開く。開くと欄の文字を全部選んだ状態になる。
    /// </remarks>
    /// <param name="owner">持ち主のウィンドウ。</param>
    /// <param name="title">ダイアログの題。</param>
    /// <param name="value">はじめに欄に入れておく文字。</param>
    /// <param name="label">欄の説明（null なら「名前」）。</param>
    /// <returns>「OK」で入力した文字（前後の空白を除く）。キャンセル、閉じた、空のときは null。</returns>
    internal static async Task<string?> Name(Window owner, string title, string value, string? label = null) {
        string? answer = null;
        var window = new AppWindow(title, 420);
        var box = new TextBox { Text = value };
        var ok = Ui.Button("OK", () => { answer = box.Text?.Trim(); window.Close(); }, true);
        ok.IsDefault = true;
        var dock = new DockPanel();
        var footer = Ui.Footer(null, ok, Ui.Button(L.T("キャンセル", "Cancel"), window.Close));
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        dock.Children.Add(new StackPanel {
            Margin = new Thickness(18, 16),
            Spacing = 6,
            Children = { new TextBlock { Text = label ?? L.T("名前", "Name"), TextWrapping = TextWrapping.Wrap }, box }
        });
        window.Content = dock;
        window.Opened += (_, _) => {
            box.Focus();
            box.SelectAll();
        };
        await window.ShowDialog(owner);
        return answer is { Length: > 0 } ? answer : null;
    }
}

/// <summary>アイコンの絵（24×24 の線）。</summary>
internal static class Icons
{
    /// <summary>
    /// 各アイコンの線のパス（24×24 の座標、<see cref="Geometry.Parse"/> の書式）。<see cref="Ui.Icon"/> に渡す。
    /// </summary>
    internal const string
        OpenFolder = "M3 19 V6 H9 L11 8 H20 V11 M3 19 L6 11 H22 L19 19 Z",
        Import = "M3 12 H14 M10 8 L14 12 L10 16 M14 5 H20 V19 H14",
        Export = "M10 12 H21 M17 8 L21 12 L17 16 M10 5 H4 V19 H10",
        Record = "M12 6 A6 6 0 1 1 11.99 6 Z M12 10 A2 2 0 1 1 11.99 10 Z",
        Stop = "M7 7 H17 V17 H7 Z",
        Pause = "M9 5 V19 M15 5 V19",
        Play = "M8 5 L19 12 L8 19 Z",
        Save = "M5 4 H16 L20 8 V20 H5 Z M8 4 V9 H15 V4 M8 20 V13 H17 V20",
        Load = "M3 19 V6 H9 L11 8 H20 V19 Z M12 17 V11 M9.5 13.5 L12 11 L14.5 13.5",
        Settings = "M12 9 A3 3 0 1 1 11.99 9 Z M12 3 V6 M12 18 V21 M3 12 H6 M18 12 H21 M5.6 5.6 L7.8 7.8 M16.2 16.2 L18.4 18.4 M5.6 18.4 L7.8 16.2 M16.2 7.8 L18.4 5.6",
        Display = "M3 5 H21 V16 H3 Z M9 20 H15 M12 16 V20",
        Drive = "M3 8 H21 V16 H3 Z M16 12 H18",
        Print = "M7 9 V4 H17 V9 M7 17 H4 V9 H20 V17 H17 M7 14 H17 V20 H7 Z",
        Text = "M4 18 L8.5 6 L13 18 M5.7 14 H11.3 M15 18 V11 M15 14.5 A2.5 3 0 1 1 15 14.6",
        Reset = "M19 12 A7 7 0 1 1 16.5 6.6 M17 3 V7 H13",
        Bug = "M12 7 C15 7 16 9 16 12 V14 C16 17 14 19 12 19 C10 19 8 17 8 14 V12 C8 9 9 7 12 7 Z M12 10 V19 M4 12 H8 M16 12 H20 M5 7 L8 9.5 M19 7 L16 9.5 M5 18 L8.3 16 M19 18 L15.7 16",
        Help = "M9 9 C9 5 15.5 5 15.5 9 C15.5 12 12 11.5 12 15 M12 18.6 V18.7",
        Speed = "M4 18 A8.5 8.5 0 1 1 20 18 M12 16 L16 9.5",
        Chip = "M7 7 H17 V17 H7 Z M10 4 V7 M14 4 V7 M10 17 V20 M14 17 V20 M4 10 H7 M4 14 H7 M17 10 H20 M17 14 H20",
        Memory = "M4 7 H20 V15 H4 Z M7 15 V18 M12 15 V18 M17 15 V18 M8 10 V12 M12 10 V12 M16 10 V12",
        Volume = "M4 10 H7 L11 6 V18 L7 14 H4 Z M14.5 9 A4.5 4.5 0 0 1 14.5 15 M17 6.5 A8 8 0 0 1 17 17.5",
        Mute = "M4 10 H7 L11 6 V18 L7 14 H4 Z M15 10 L20 15 M20 10 L15 15",
        Info = "M12 3.5 A8.5 8.5 0 1 1 11.99 3.5 Z M12 11 V16.5 M12 7.6 V7.7",
        Code = "M8.5 7 L3.5 12 L8.5 17 M15.5 7 L20.5 12 L15.5 17",
        Serial = "M4 9 H20 L18 16 H6 Z M8 12 V12.1 M12 12 V12.1 M16 12 V12.1",
        Warning = "M12 4 L21 20 H3 Z M12 10 V15 M12 17.4 V17.5",
        Download = "M12 4 V15 M8 11 L12 15 L16 11 M4 20 H20",
        Folder = "M3 19 V6 H9 L11 8 H21 V19 Z",
        Game = "M8 8 H16 C20 8 22 17 19.5 17.5 C18 17.8 17 15 15 15 H9 C7 15 6 17.8 4.5 17.5 C2 17 4 8 8 8 Z M8.5 10 V13 M7 11.5 H10 M15.5 11.5 V11.6",
        View = "M4 8 V4 H8 M16 4 H20 V8 M20 16 V20 H16 M8 20 H4 V16",
        Minimize = "M5 12 H19",
        Close = "M6 6 L18 18 M18 6 L6 18";
}

/// <summary>下のステータスバー：左に状態、横にメッセージ、右に各部の欄（押せる欄もある）。</summary>
internal sealed class StatusStrip : Border
{
    /// <summary>欄1つ：アイコン（空なら点）、文字、点の色、押したときの処理、ヒント、警告か、短い文字。</summary>
    /// <param name="Glyph">アイコンの線のパス（<see cref="Icons"/>）。空なら代わりに丸い点を描く。</param>
    /// <param name="Text">欄の文字。</param>
    /// <param name="Dot">点の色（<paramref name="Glyph"/> が空のときだけ使う。null なら <see cref="Ui.SubText"/>）。</param>
    /// <param name="Click">左クリックしたときの処理（null なら押せない欄）。</param>
    /// <param name="Tip">マウスを重ねたときのヒント（null ならなし）。</param>
    /// <param name="Warn"><c>true</c> なら警告の色で描く。</param>
    /// <param name="Short">幅が足りないときに使う短い文字（null なら短くしない）。</param>
    internal sealed record Part(
        string Glyph,
        string Text,
        Color? Dot = null,
        Action? Click = null,
        string? Tip = null,
        bool Warn = false,
        string? Short = null);
    /// <summary>
    /// 帯全体の並び（左に状態、右に各部の欄、残りの真ん中にメッセージ）。
    /// </summary>
    readonly DockPanel dock = new() { LastChildFill = true };
    /// <summary>
    /// 右の各部の欄を並べる所（<see cref="Fit"/> が入れ直す）。
    /// </summary>
    readonly StackPanel right = new() { Orientation = Orientation.Horizontal };
    /// <summary>
    /// 左の状態の欄の置き場と、真ん中のメッセージの置き場。
    /// </summary>
    readonly Panel left = new(), middle = new();
    /// <summary>
    /// 右の各部の欄（<see cref="SetParts"/> で渡されたもの）。
    /// </summary>
    IReadOnlyList<Part> parts = [];
    /// <summary>
    /// 左の状態の欄（まだ <see cref="SetParts"/> を呼んでいなければ null）と、メッセージの欄（なければ null）。
    /// </summary>
    Part? state, message;
    /// <summary>短くする欄の順（右の欄の番号）。</summary>
    internal int[] ShortOrder = [];
    /// <summary>
    /// 帯の文字すべて（状態、メッセージ、各部の欄の文字を空白3つでつないだもの。テストと、診断の出力に使う）。
    /// </summary>
    internal string Text { get; private set; } = "";
    /// <summary>
    /// 空の帯を作る（高さ 30、上に区切り線）。幅が変わるたびに欄を並べ直す。
    /// </summary>
    internal StatusStrip() {
        Height = 30;
        BorderThickness = new Thickness(0, 1, 0, 0);
        Background = Paint.Solid(Ui.Card);
        BorderBrush = Paint.Solid(Ui.Border);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.AddRange([left, right, middle]);
        Child = dock;
        ClipToBounds = true;
        SizeChanged += (_, e) => {
            if (e.WidthChanged)
                Fit();
        };
    }
    /// <summary>欄1つの部品（compact なら短い文字で）。</summary>
    /// <remarks>
    /// 押せる欄は、マウスを重ねると地の色が変わり、手の形のカーソルになる。
    /// </remarks>
    /// <param name="p">欄。</param>
    /// <param name="compact"><c>true</c> なら <see cref="Part.Short"/> を使う（null なら <see cref="Part.Text"/>）。</param>
    /// <returns>作った欄の部品。</returns>
    Control Field(Part p, bool compact) {
        var row = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var ink = p.Warn ? Ui.Warn : Ui.SubText;
        row.Children.Add(p.Glyph.Length == 0
            ? new Ellipse {
                Width = 8,
                Height = 8,
                Fill = Paint.Solid(p.Dot ?? Ui.SubText),
                VerticalAlignment = VerticalAlignment.Center
            }
            : Ui.Icon(p.Glyph, 14, ink));
        row.Children.Add(new TextBlock {
            Text = compact ? p.Short ?? p.Text : p.Text,
            FontSize = 12,
            Foreground = Paint.Solid(p.Warn ? Ui.Warn : Ui.Text),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var box = new Border {
            Child = row,
            Background = Brushes.Transparent,
            Margin = new Thickness(2, 3),
            CornerRadius = new CornerRadius(4)
        };
        if (p.Click is { } click) {
            box.Cursor = new Cursor(StandardCursorType.Hand);
            box.PointerEntered += (_, _) => box.Background = Paint.Solid(Ui.Hover);
            box.PointerExited += (_, _) => box.Background = Brushes.Transparent;
            box.PointerReleased += (_, e) => {
                if (e.InitialPressMouseButton == MouseButton.Left)
                    click();
            };
        }
        // Shortened, the field keeps its whole text in the tip.
        // 短くした欄はもとの文字をヒントに出す。
        string? tip = compact && p.Short is not null
            ? p.Text + (p.Tip is null ? "" : "\n" + p.Tip)
            : p.Tip;
        if (tip is not null)
            ToolTip.SetTip(box, tip);
        return box;
    }
    /// <summary>テスト用：状態の欄と、右の各部の欄。</summary>
    internal IEnumerable<Part> TestParts => state is null ? parts : parts.Prepend(state);
    /// <summary>テスト用：文字に text を含む欄を押す（押せる欄でなければ例外）。</summary>
    /// <param name="text">探す文字（大文字と小文字を区別する）。最初に見つかった欄を押す。</param>
    /// <exception cref="InvalidOperationException">その文字の欄がないとき、または押せない欄のとき。</exception>
    internal void TestClick(string text) {
        var part = TestParts.First(p => p.Text.Contains(text, StringComparison.Ordinal));
        (part.Click ?? throw new InvalidOperationException("Not clickable: " + text))();
    }
    /// <summary>
    /// 欄の間の縦の区切り線を作る。
    /// </summary>
    /// <returns>幅 1 の線。</returns>
    static Border Divider() => new() { Width = 1, Background = Paint.Solid(Ui.Border), Margin = new Thickness(0, 7) };
    /// <summary>
    /// 帯の中身を入れ替える。
    /// </summary>
    /// <remarks>
    /// メインウィンドウが状態を変えるたびに呼ぶ。色もテーマに合わせて塗り直し、右の欄を今の幅に合わせて並べる（<see cref="Fit"/>）。
    /// </remarks>
    /// <param name="newState">左の状態の欄。</param>
    /// <param name="newMessage">真ん中のメッセージ（null ならなし）。警告でないメッセージがある間は、右の欄を出さない。</param>
    /// <param name="fields">右の各部の欄（左から）。</param>
    internal void SetParts(Part newState, Part? newMessage, IReadOnlyList<Part> fields) {
        state = newState;
        message = newMessage;
        parts = fields;
        Text = string.Join("   ", new[] { state, message }
            .Concat(parts)
            .Where(p => p is not null)
            .Select(p => p!.Text));
        Background = Paint.Solid(Ui.Card);
        BorderBrush = Paint.Solid(Ui.Border);
        left.Children.Clear();
        left.Children.Add(Ui.Row(Field(state, false), Divider()));
        middle.Children.Clear();
        if (message is not null)
            middle.Children.Add(Field(message, false));
        Fit();
    }
    // A message of a few seconds has the bar to itself; otherwise the fields that
    // do not fit go short one by one, and last of all the leftmost go.
    /// <summary>
    /// 右の各部の欄を、今の帯の幅に入るように並べ直す。
    /// </summary>
    /// <remarks>
    /// 左の状態に 150、メッセージがあればさらに 120 を取っておき、残りに入れる。
    /// 入らなければ <see cref="ShortOrder"/> の順（続けて左から）に短い文字にし、それでも入らなければ左の欄から出さない。
    /// </remarks>
    void Fit() {
        right.Children.Clear();
        if (state is null || message is { Warn: false })
            return;
        var compact = new HashSet<int>();
        double room = Bounds.Width - 150 - (message is null ? 0 : 120);
        // 欄 i の幅（短くする欄なら短い文字で作って測る。区切り線の分の 1 を足す）。
        double WidthOf(int i) {
            var field = Field(parts[i], compact.Contains(i));
            field.Measure(Size.Infinity);
            return field.DesiredSize.Width + 1;
        }
        var widths = Enumerable.Range(0, parts.Count).Select(WidthOf).ToArray();
        foreach (int i in ShortOrder.Concat(Enumerable.Range(0, parts.Count))) {
            if (widths.Sum() <= room || i >= parts.Count)
                break;
            compact.Add(i);
            widths[i] = WidthOf(i);
        }
        int first = 0;
        while (first < parts.Count && widths.Skip(first).Sum() > room)
            first++;
        for (int i = first; i < parts.Count; i++) {
            right.Children.Add(Divider());
            right.Children.Add(Field(parts[i], compact.Contains(i)));
        }
    }
}
