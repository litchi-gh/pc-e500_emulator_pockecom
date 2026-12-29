// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
namespace PokeCom;

/// <summary>Core.Register に渡すレジスタの番号。</summary>
file static class RegisterId
{
    /// <summary>
    /// 各レジスタの番号（ネイティブの REGNAME の値。<see cref="Core.Register"/> に渡す）。
    /// </summary>
    internal const int A = 0, IL = 1, BA = 2, I = 3, X = 4, Y = 5, U = 7, S = 8, PC = 9, F = 10;
}

/// <summary>デバッガのメモリ表示：1MB 全体の HEX ダンプ。カーソルの位置のバイトを16進のキー入力で書き換えられる（RAM のみ）。</summary>
internal sealed class HexPane : Control
{
    /// <summary>メモリ全体の大きさ（1MB）と、その最後の番地。</summary>
    const int MemorySize = 0x100000, LastAddress = 0xfffff;
    // A line is the address (HexStart characters with its spaces), then groups of Group bytes. A group
    // takes GroupChars: "XX " for each byte, " : " and the checksum, and "  - " before the next group.
    // 1行は番地（空白を含めて HexStart 文字）、続けて Group バイトずつの組。1組は GroupChars 文字で、
    // 1バイトごとの "XX "、" : " とチェックサム、次の組との間の "  - " からなる。
    /// <summary>
    /// 1行の並び：16進の始まる文字の位置、1組の文字数、1組のバイト数。
    /// </summary>
    const int HexStart = 7, GroupChars = 32, Group = 8;
    /// <summary>
    /// 文字の大きさ（ポイント。等幅の書体）。
    /// </summary>
    const double TextSize = 13;
    /// <summary>
    /// 今のコアを返す（ROM がなければ null）。
    /// </summary>
    readonly Func<Core?> read;
    /// <summary>
    /// 横に置く縦のスクロールバー（1 目盛りが 1 行）。
    /// </summary>
    readonly ScrollBar scroll;
    /// <summary>
    /// 等幅の1文字の幅と、1行の高さ（論理ピクセル。作ったときに測る）。
    /// </summary>
    readonly double charWidth, lineHeight;
    /// <summary>
    /// 1行のバイト数（16 か 8）、表示の先頭の番地、カーソルの番地（-1 ならなし）、
    /// 書き換える桁（0 が上、1 が下）、打った上の桁（下の桁を待っていなければ -1）。
    /// </summary>
    int columns = 16, address, cursor = -1, nibble, pending = -1;
    /// <summary>
    /// 表示している範囲のメモリの内容（ROM がなければ空）。
    /// </summary>
    byte[] data = [];
    /// <summary>
    /// <see cref="data"/> の各バイトの種類（RAM・ROM・未定義。色分けに使う）。
    /// </summary>
    MemoryKind[] kinds = [];
    /// <summary>data を読んだコア。</summary>
    Core? shownCore;
    /// <summary>
    /// 案内や結果の文を知らせる（書き換えたバイト、書き換えられない理由など）。デバッグウィンドウが下の帯に出す。
    /// </summary>
    internal event Action<string>? Note;
    /// <summary>
    /// 表示の位置かカーソルが動いたことを知らせる。
    /// </summary>
    internal event Action? Moved;
    /// <summary>
    /// 表示の先頭の番地（1行のバイト数の倍数）。
    /// </summary>
    internal int Address => address;
    /// <summary>
    /// カーソルの番地（カーソルがなければ -1）。
    /// </summary>
    internal int Caret => cursor;
    /// <summary>テスト用：打った上の桁（下の桁を待っていなければ -1）。</summary>
    internal int Pending => pending;
    /// <summary>
    /// テスト用：スクロールバーの位置（行）。
    /// </summary>
    internal int TestScrollValue => (int)scroll.Value;
    /// <summary>
    /// テスト用：スクロールバーの最大（行）。
    /// </summary>
    internal int TestScrollMax => (int)scroll.Maximum;
    /// <summary>
    /// 1行の高さ（論理ピクセル）。マニュアルの画像を切り抜くのにも使う。
    /// </summary>
    internal double LineHeight => lineHeight;
    /// <summary>テスト用：表示の row 行目の文字（描いているもの）。</summary>
    /// <param name="row">表示の行（0 が先頭）。</param>
    /// <returns>その行の文字（番地、16進、チェックサム）。</returns>
    internal string TestRowText(int row) => Row(row).Text;
    /// <summary>
    /// 1行のバイト数（16 か 8）。変えると、カーソル（なければ表示の先頭）の行へ表示を合わせ直す。
    /// </summary>
    internal int Columns {
        get => columns;
        set {
            if (value == columns)
                return;
            columns = value;
            Goto(cursor >= 0 ? cursor : address);
            InvalidateMeasure();
            InvalidateVisual();
        }
    }
    /// <summary>
    /// 1行の文字数（最後の組のあとの "  - " の 4 文字は含めない）。
    /// </summary>
    int LineChars => HexStart + columns / Group * GroupChars - 4;
    /// <summary>
    /// 行の i 番目のバイトの、16進の上の桁が何文字目にあるか。
    /// </summary>
    /// <param name="i">行の中のバイトの番号（0 から）。</param>
    /// <returns>行の先頭からの文字の位置。</returns>
    static int ByteColumn(int i) => HexStart + i / Group * GroupChars + i % Group * 3;
    /// <summary>
    /// 描く文字を作る（等幅の書体、<see cref="TextSize"/>）。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="color">文字の色。</param>
    /// <returns>描ける形にした文字。</returns>
    static FormattedText Form(string text, Color color) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(Ui.Mono),
        TextSize,
        Paint.Solid(color));
    /// <summary>
    /// 1行がちょうど入る幅（論理ピクセル）。
    /// </summary>
    internal double PreferredWidth => charWidth * (LineChars + 1) + 8;
    /// <summary>
    /// 表示を作る。
    /// </summary>
    /// <remarks>
    /// <paramref name="scroll"/> の範囲と動きはこの表示が受け持つ。最初の表示は <see cref="Jump"/> か <see cref="Goto"/> で決める。
    /// </remarks>
    /// <param name="read">今のコアを返す（ROM がなければ null）。</param>
    /// <param name="scroll">横に置く縦のスクロールバー。</param>
    internal HexPane(Func<Core?> read, ScrollBar scroll) {
        this.read = read;
        this.scroll = scroll;
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        var probe = Form(new string('0', 40), Colors.Black);
        charWidth = probe.Width / 40;
        lineHeight = Math.Ceiling(probe.Height);
        scroll.Minimum = 0;
        scroll.SmallChange = 1;
        scroll.Scroll += (_, e) => {
            int row = (int)e.NewValue;
            if (row != address / columns)
                Goto(row * columns);
        };
        SizeChanged += (_, _) => Goto(address);
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
    }
    /// <summary>
    /// 欲しい大きさ：幅は1行が入る幅、高さは置かれた所に任せる。
    /// </summary>
    /// <param name="available">使える大きさ（使わない）。</param>
    /// <returns>欲しい大きさ。</returns>
    protected override Size MeasureOverride(Size available) => new(PreferredWidth, 0);
    /// <summary>
    /// 1MB 全体の行数。
    /// </summary>
    int TotalRows => MemorySize / columns;
    /// <summary>
    /// 今の高さに入る行数を数える。
    /// </summary>
    /// <returns>行数（4 以上、全体の行数以下）。</returns>
    internal int VisibleRows() => Math.Max(4, Math.Min(TotalRows, (int)((Bounds.Height - 4) / lineHeight)));
    /// <summary>value を含む行が先頭に来るように表示を動かし、読み直す。</summary>
    /// <remarks>
    /// 最後の行より下へは動かさない。スクロールバーを合わせ、<see cref="Moved"/> で知らせる。カーソルは動かさない。
    /// </remarks>
    /// <param name="value">番地（範囲の外なら 0〜1MB に収める）。</param>
    internal void Goto(int value) {
        int rows = VisibleRows();
        address = Math.Clamp(value, 0, MemorySize - rows * columns) & ~(columns - 1);
        scroll.Maximum = TotalRows - rows;
        scroll.ViewportSize = rows;
        scroll.LargeChange = rows;
        scroll.Value = address / columns;
        Reload();
        Moved?.Invoke();
    }
    /// <summary>カーソルを value に置き、見える位置まで動かす。</summary>
    /// <remarks>
    /// カーソルの行を表示の先頭にする（最後のほうでは収まる所まで）。打ちかけの桁は捨て、上の桁から書き換える。
    /// </remarks>
    /// <param name="value">番地（0〜FFFFF に収める）。</param>
    internal void Jump(int value) {
        cursor = Math.Clamp(value, 0, LastAddress);
        nibble = 0;
        pending = -1;
        Goto(cursor);
        InvalidateVisual();
    }
    /// <summary>
    /// カーソルが表示の外なら、見える所まで表示を動かす（上に外れたら先頭の行、下に外れたら最後の行に来るように）。
    /// </summary>
    void EnsureVisible() {
        if (cursor < 0)
            return;
        int rows = VisibleRows();
        if (cursor < address)
            Goto(cursor);
        else if (cursor >= address + rows * columns)
            Goto(cursor - (rows - 1) * columns);
    }
    /// <summary>表示している範囲のメモリを読み直す（変わったときだけ描き直す）。</summary>
    /// <remarks>
    /// 表示を動かしたときに呼ぶ。<see cref="DebugWindow.Render"/>（自動更新なら 250 ミリ秒ごと）も呼ぶ。
    /// 中身と種類を比べ、コアが同じで変わりがなければ描き直さない。
    /// ROM がなければ中身を空にする。
    /// </remarks>
    internal void Reload() {
        var core = read();
        if (core is null) {
            if (data.Length > 0 || shownCore is not null)
                InvalidateVisual();
            data = [];
            shownCore = null;
            return;
        }
        int count = Math.Min(VisibleRows() * columns, MemorySize - address);
        byte[] next = core.Dump(address, count);
        var nextKinds = new MemoryKind[count];
        for (int i = 0; i < count; i++)
            nextKinds[i] = MemoryMap.Kind(core, address + i);
        if (core == shownCore && next.AsSpan().SequenceEqual(data) && nextKinds.AsSpan().SequenceEqual(kinds))
            return;
        shownCore = core;
        data = next;
        kinds = nextKinds;
        InvalidateVisual();
    }
    /// <summary>
    /// キーの操作：矢印でカーソルを動かし、PageUp・PageDown で1画面ずつ、Home・End で行の端（Ctrl と一緒なら 00000・FFFFF）へ、
    /// 16進の数字でカーソルのバイトを書き換える。
    /// </summary>
    /// <remarks>
    /// カーソルがないときの PageUp・PageDown は表示だけを動かす。扱ったキーは <c>Handled</c> にする。
    /// </remarks>
    /// <param name="e">押したキー。</param>
    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        int rows = VisibleRows();
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key) {
            case Key.Left:
                Move(-1);
                break;
            case Key.Right:
                Move(1);
                break;
            case Key.Up:
                Move(-columns);
                break;
            case Key.Down:
                Move(columns);
                break;
            case Key.PageUp:
                if (cursor >= 0)
                    Move(-rows * columns);
                else
                    Goto(address - rows * columns);
                break;
            case Key.PageDown:
                if (cursor >= 0)
                    Move(rows * columns);
                else
                    Goto(address + rows * columns);
                break;
            case Key.Home:
                if (ctrl)
                    Jump(0);
                else if (cursor >= 0)
                    Move(-(cursor % columns));
                break;
            case Key.End:
                if (ctrl)
                    Jump(LastAddress);
                else if (cursor >= 0)
                    Move(columns - 1 - cursor % columns);
                break;
            default:
                int digit = HexDigit(e);
                if (digit < 0)
                    return;
                Edit(digit);
                break;
        }
        e.Handled = true;
    }
    /// <summary>16進の1桁のキー（0〜9、テンキー、A〜F）ならその値、ほかは -1。</summary>
    /// <param name="e">押したキー。Ctrl・Alt・Shift と一緒なら数字とみなさない。</param>
    /// <returns>0〜15、または -1。</returns>
    static int HexDigit(KeyEventArgs e) {
        // A digit with Ctrl, Alt or Shift is a shortcut or a symbol, not a nibble.
        if (e.KeyModifiers != KeyModifiers.None)
            return -1;
        if (e.Key is >= Key.D0 and <= Key.D9)
            return e.Key - Key.D0;
        if (e.Key is >= Key.NumPad0 and <= Key.NumPad9)
            return e.Key - Key.NumPad0;
        if (e.Key is >= Key.A and <= Key.F)
            return e.Key - Key.A + 10;
        return -1;
    }
    /// <summary>
    /// カーソルを delta バイト動かし、見える所まで表示を動かす（カーソルがなければ表示の先頭から）。
    /// </summary>
    /// <remarks>
    /// 打ちかけの桁は捨てる。<see cref="Moved"/> で知らせる。
    /// </remarks>
    /// <param name="delta">動かすバイト数（負なら前へ。結果は 0〜FFFFF に収める）。</param>
    void Move(int delta) {
        if (cursor < 0)
            cursor = address;
        cursor = Math.Clamp(cursor + delta, 0, LastAddress);
        nibble = 0;
        pending = -1;
        EnsureVisible();
        Reload();
        InvalidateVisual();
        Moved?.Invoke();
    }
    // The high digit waits for the low one, and the byte is written once, whole:
    // written straight away, a running program would read the half-typed value.
    /// <summary>カーソルの位置のバイトの、今の桁を digit に書き換え、次の桁へ進む。</summary>
    /// <remarks>
    /// 上の桁は打っただけでは書かず、下の桁を打ったときに1バイトまとめて書く（クリックで下の桁を選んでいたら、上の桁はもとのまま）。
    /// 書いたらカーソルを次のバイトへ進める。書けるのは内蔵 RAM と RAM カード（<see cref="MemoryKind.Ram"/>）だけ。
    /// 書けないとき、カーソルがないとき、書き込みが失敗したときは <see cref="Note"/> で理由を知らせる。
    /// </remarks>
    /// <param name="digit">打った16進の値（0〜15）。</param>
    void Edit(int digit) {
        var core = read();
        if (core is null || cursor < 0) {
            Note?.Invoke(L.T("書き換える位置をクリックしてください。", "Click the byte to edit."));
            return;
        }
        if (MemoryMap.Kind(core, cursor) != MemoryKind.Ram) {
            Note?.Invoke(L.T(
                $"{cursor:X5} は {MemoryMap.Name(core, cursor)} のため書き換えできません。内蔵RAM・RAMカードのみ書き換えられます。",
                $"{cursor:X5} is {MemoryMap.Name(core, cursor)} and cannot be edited. Only internal RAM and the RAM card can."));
            return;
        }
        byte old = core.Dump(cursor, 1)[0];
        if (nibble == 0) {
            pending = digit;
            nibble = 1;
            Note?.Invoke(L.T(
                $"{cursor:X5}: {old:X2} → {digit:X}_（下の桁を入力してください）",
                $"{cursor:X5}: {old:X2} → {digit:X}_ (type the low digit)"));
            InvalidateVisual();
            Moved?.Invoke();
            return;
        }
        byte value = pending >= 0 ? (byte)((pending << 4) | digit) : (byte)((old & 0xf0) | digit);
        pending = -1;
        try {
            core.Write(cursor, [value]);
        } catch (Exception ex) {
            nibble = 0;
            Note?.Invoke(ex.Message);
            return;
        }
        Note?.Invoke($"{cursor:X5}: {old:X2} → {value:X2}");
        nibble = 0;
        if (cursor < LastAddress)
            cursor++;
        EnsureVisible();
        Reload();
        InvalidateVisual();
        Moved?.Invoke();
    }
    /// <summary>
    /// クリックでフォーカスを取り、左クリックした16進の桁にカーソルを置く（上の桁なら上から、下の桁なら下から書き換える）。
    /// </summary>
    /// <param name="e">マウスのボタンを押したイベント。</param>
    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || data.Length == 0)
            return;
        var p = e.GetPosition(this);
        int row = (int)((p.Y - 2) / lineHeight), column = (int)((p.X - 4) / charWidth);
        if (column < HexStart || column >= LineChars)
            return;
        // Only the two digits of a byte take a click, not the spaces or the checksum.
        // 押せるのはバイトの2桁だけ（空白やチェックサムは押せない）。
        int hexColumn = column - HexStart, group = hexColumn / GroupChars, within = hexColumn % GroupChars;
        if (within >= Group * 3 - 1 || within % 3 >= 2)
            return;
        int offset = row * columns + group * Group + within / 3;
        if (offset < data.Length) {
            cursor = address + offset;
            nibble = within % 3;
            pending = -1;
            InvalidateVisual();
            Moved?.Invoke();
        }
        e.Handled = true;
    }
    /// <summary>
    /// ホイール1目盛りで3行ずつ表示を動かす（カーソルは動かさない）。
    /// </summary>
    /// <param name="e">ホイールの動き。</param>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {
        base.OnPointerWheelChanged(e);
        Goto(address - (int)Math.Round(e.Delta.Y * 3) * columns);
    }
    /// <summary>
    /// 表示している行とカーソルを描く（ROM がなければその旨だけ）。
    /// </summary>
    /// <param name="g">描く先。</param>
    public override void Render(DrawingContext g) {
        g.FillRectangle(Paint.Solid(Ui.Input), new Rect(Bounds.Size));
        if (shownCore is null || data.Length == 0) {
            g.DrawText(Form(L.T("ROMが読み込まれていません。", "No ROM is loaded."), Colors.Gray), new Point(4, 2));
            return;
        }
        for (int row = 0; row * columns < data.Length; row++) {
            double y = 2 + row * lineHeight;
            int caretColumn = cursor - address - row * columns;
            if (caretColumn >= 0 && caretColumn < columns && row * columns + caretColumn < data.Length)
                DrawCaret(g, ColumnX(ByteColumn(caretColumn)), y);
            var (line, runs) = Row(row);
            var text = Form(line, Ui.Text);
            foreach (var (at, length, color) in runs)
                text.SetForegroundBrush(Paint.Solid(color), at, Math.Min(length, line.Length - at));
            g.DrawText(text, new Point(4, y));
        }
    }
    /// <summary>
    /// 行の column 文字目の左端の x 座標。
    /// </summary>
    /// <param name="column">行の先頭からの文字の位置。</param>
    /// <returns>x 座標（論理ピクセル）。</returns>
    double ColumnX(int column) => 4 + column * charWidth;
    /// <summary>カーソルのバイトの背景と、（フォーカスがあれば）書き換える桁の下線を描く。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="x">そのバイトの上の桁の左端。</param>
    /// <param name="y">その行の上端。</param>
    void DrawCaret(DrawingContext g, double x, double y) {
        Color back = Ui.Dark
            ? (IsFocused ? Color.FromRgb(38, 79, 120) : Color.FromRgb(60, 60, 60))
            : (IsFocused ? Color.FromRgb(200, 222, 255) : Color.FromRgb(225, 225, 225));
        g.FillRectangle(Paint.Solid(back), new Rect(x, y, charWidth * 2, lineHeight));
        if (!IsFocused)
            return;
        double underX = x + nibble * charWidth;
        var underline = Paint.Pen(Ui.Dark ? Color.FromRgb(120, 180, 255) : Color.FromRgb(0, 90, 200), 2);
        g.DrawLine(underline, new Point(underX, y + lineHeight - 1), new Point(underX + charWidth, y + lineHeight - 1));
    }
    // The whole line in one text, coloured by runs: a call per byte would be some 1300 a page.
    // 1行を1つの文字列にして、色は区間ごとに付ける（1バイトずつ描くと、描く回数が1ページで1300回ほどになる）。
    /// <summary>表示の row 行目の文字と、その色の区間（番地、8バイトずつの16進とチェックサム）。</summary>
    /// <remarks>
    /// バイトの色は RAM なら文字の色、ROM なら青、未定義なら灰色。チェックサムは8バイトの和の下位8ビット。
    /// 上の桁を打ちかけているカーソルのバイトは、打った桁ともとの下の桁で書く。
    /// </remarks>
    /// <param name="row">表示の行（0 が先頭）。</param>
    /// <returns>行の文字と、色の区間（先頭からの位置、文字数、色）の一覧。</returns>
    (string Text, List<(int At, int Length, Color Color)> Runs) Row(int row) {
        Color rom = Ui.Dark ? Color.FromRgb(130, 170, 255) : Color.FromRgb(0, 0, 140);
        Color empty = Ui.Dark ? Color.FromRgb(110, 110, 110) : Color.FromRgb(160, 160, 160);
        int first = row * columns;
        var line = new StringBuilder($"{address + first:X5}  ");
        var runs = new List<(int At, int Length, Color Color)> { (0, HexStart, Ui.SubText) };
        for (int c = 0; c < columns && first + c < data.Length; c++) {
            int at = address + first + c, i = first + c;
            if (c > 0 && c % Group == 0) {
                runs.Add((line.Length, 4, Ui.SubText));
                line.Append("  - ");
            }
            runs.Add((line.Length, 2, kinds[i] switch {
                MemoryKind.Ram => Ui.Text,
                MemoryKind.Rom => rom,
                _ => empty
            }));
            line.Append(at == cursor && pending >= 0 ? $"{pending:X}{data[i] & 15:X}" : data[i].ToString("X2"));
            if (c % Group == Group - 1) {
                int sum = 0;
                for (int k = 0; k < Group; k++)
                    sum += data[i - k];
                runs.Add((line.Length, 3, Ui.SubText));
                line.Append(" : ");
                runs.Add((line.Length, 2, Ui.NoteText));
                line.Append((sum & 0xff).ToString("X2"));
            } else
                line.Append(' ');
        }
        return (line.ToString(), runs);
    }
}

/// <summary>CPU のレジスタの表示：状態とサイクル数、各レジスタ、フラグ。</summary>
internal sealed class RegisterView : Control
{
    /// <summary>
    /// タイルに出すレジスタの名前と値（16進の文字。<see cref="Show"/> の前は空で、何も描かない）。
    /// </summary>
    (string Name, string Value)[] cells = [];
    /// <summary>
    /// 状態の札の文字と、サイクル数の文字。
    /// </summary>
    string state = "", cycles = "";
    /// <summary>
    /// 状態の札の色。
    /// </summary>
    Color stateColor;
    /// <summary>
    /// F のキャリー（ビット 0）とゼロ（ビット 1）が立っているか。
    /// </summary>
    bool carry, zero;
    /// <summary>
    /// 空の表示を作る（高さ 214）。
    /// </summary>
    internal RegisterView() {
        Height = 214;
    }
    /// <summary>
    /// コアのレジスタと状態を読んで、描き直す。
    /// </summary>
    /// <remarks>
    /// B・IH は BA・I の上位バイトから作る。デバッグウィンドウの <see cref="DebugWindow.Render"/> が呼ぶ。
    /// </remarks>
    /// <param name="core">読むコア。</param>
    /// <param name="status">CPU の状態（<c>e500_status</c> の値：1 電源 OFF、2 HALT 中、4 エラーで停止）。</param>
    internal void Show(Core core, int status) {
        uint ba = core.Register(RegisterId.BA), i = core.Register(RegisterId.I), f = core.Register(RegisterId.F);
        cells = [
            ("A", $"{core.Register(RegisterId.A):X2}"),
            ("B", $"{ba >> 8:X2}"),
            ("BA", $"{ba:X4}"),
            ("I", $"{i:X4}"),
            ("IL", $"{core.Register(RegisterId.IL):X2}"),
            ("IH", $"{i >> 8:X2}"),
            ("F", $"{f:X2}"),
            ("PC", $"{core.Register(RegisterId.PC):X5}"),
            ("X", $"{core.Register(RegisterId.X):X5}"),
            ("Y", $"{core.Register(RegisterId.Y):X5}"),
            ("U", $"{core.Register(RegisterId.U):X5}"),
            ("S", $"{core.Register(RegisterId.S):X5}")
        ];
        (state, stateColor) = StateBadge(status);
        cycles = L.T($"サイクル {core.Cycles:N0}", $"Cycles {core.Cycles:N0}");
        carry = (f & 1) != 0;
        zero = (f & 2) != 0;
        InvalidateVisual();
    }
    /// <summary>状態の札の文字と色（status は e500_status の値）。</summary>
    /// <param name="status">CPU の状態のビット（4 エラー停止、1 電源 OFF、2 HALT。この順に見て、先に立っているものを出す）。</param>
    /// <returns>札の文字と色（どれも立っていなければ「実行中」の緑）。</returns>
    static (string Text, Color Color) StateBadge(int status) {
        if ((status & 4) != 0)
            return (L.T("エラー停止", "Fault"), Color.FromRgb(196, 43, 28));
        if ((status & 1) != 0)
            return (L.T("電源OFF", "Power OFF"), Color.FromRgb(128, 128, 128));
        if ((status & 2) != 0)
            return ("HALT", Color.FromRgb(202, 128, 0));
        return (L.T("実行中", "Running"), Color.FromRgb(16, 140, 60));
    }
    /// <summary>
    /// 描く文字を作る。
    /// </summary>
    /// <param name="text">文字。</param>
    /// <param name="color">文字の色。</param>
    /// <param name="mono"><c>true</c> なら等幅の 13 ポイント（値）、<c>false</c> なら UI の書体の 12 ポイント（名前）。</param>
    /// <returns>描ける形にした文字。</returns>
    static FormattedText Form(string text, Color color, bool mono = false) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(mono ? Ui.Mono : Paint.Ui),
        mono ? 13 : 12,
        Paint.Solid(color));
    /// <summary>
    /// 状態の札とサイクル数、レジスタのタイル（1行に4つ）、C・Z のフラグを描く。
    /// </summary>
    /// <param name="g">描く先。</param>
    public override void Render(DrawingContext g) {
        if (cells.Length == 0)
            return;
        var badge = Form(state, Colors.White);
        var box = new Rect(0, 0, badge.Width + 20, 22);
        g.DrawRectangle(Paint.Solid(stateColor), null, new RoundedRect(box, 11));
        g.DrawText(badge, new Point(10, (22 - badge.Height) / 2));
        var count = Form(cycles, Ui.SubText);
        g.DrawText(count, new Point(box.Right + 10, (22 - count.Height) / 2));
        // The registers in tiles, four a row.
        // レジスタは1行に4つずつタイルで描く。
        double gap = 6, top = 32, w = (Bounds.Width - gap * 3) / 4, h = 44;
        var tile = Paint.Solid(Ui.Dark ? Color.FromRgb(50, 50, 50) : Color.FromRgb(243, 245, 248));
        for (int n = 0; n < cells.Length; n++) {
            var r = new Rect(n % 4 * (w + gap), top + n / 4 * (h + gap), w, h);
            g.DrawRectangle(tile, null, new RoundedRect(r, 5));
            g.DrawText(Form(cells[n].Name, Ui.SubText), new Point(r.X + 8, r.Y + 4));
            g.DrawText(Form(cells[n].Value, Ui.Text, true), new Point(r.X + 8, r.Y + 21));
        }
        double fy = top + 3 * (h + gap) + 2, fx = 0;
        foreach (var (name, on) in new[] { (L.T("C（キャリー）", "C (carry)"), carry), (L.T("Z（ゼロ）", "Z (zero)"), zero) }) {
            var dot = on ? Ui.Accent : Ui.Dark ? Color.FromRgb(70, 70, 70) : Color.FromRgb(215, 215, 215);
            g.DrawEllipse(Paint.Solid(dot), null, new Rect(fx, fy + 3, 12, 12));
            g.DrawText(Form(name, on ? Ui.Text : Ui.SubText), new Point(fx + 18, fy + 1));
            fx += 130;
        }
    }
}

/// <summary>デバッグウィンドウ：CPU のレジスタ・内部メモリ・I/O ポートの表示と、1MB のメモリの HEX 表示・書き換え、BIN の読込・保存。</summary>
internal sealed class DebugWindow : AppWindow
{
    /// <summary>内部メモリの I/O ポート（名前と番地。4つずつ1行に出す）。</summary>
    static readonly (string Name, int Address)[] Ports = [
        ("BP", 0xec), ("PX", 0xed), ("PY", 0xee), ("AMC", 0xef),
        ("KOL", 0xf0), ("KOH", 0xf1), ("KI", 0xf2), ("EOL", 0xf3),
        ("EOH", 0xf4), ("EIL", 0xf5), ("EIH", 0xf6), ("UCR", 0xf7),
        ("USR", 0xf8), ("RXD", 0xf9), ("TXD", 0xfa), ("IMR", 0xfb),
        ("ISR", 0xfc), ("SCR", 0xfd), ("LCC", 0xfe), ("SSR", 0xff)
    ];
    /// <summary>
    /// 今のコアを返す（ROM がなければ null）。
    /// </summary>
    readonly Func<Core?> read;
    /// <summary>
    /// メモリの HEX 表示。
    /// </summary>
    readonly HexPane memory;
    /// <summary>
    /// レジスタの表示。
    /// </summary>
    readonly RegisterView registers = new();
    /// <summary>
    /// 内蔵 RAM のメモリマップと、RAM カードのメモリマップ（カードがなければ隠す）。
    /// </summary>
    readonly MemoryBar internalMap = new(), cardMap = new() { Legend = false };
    /// <summary>
    /// アドレスの欄（16進。Enter でその番地へ飛ぶ。カーソルが動くと書き換わる）。
    /// </summary>
    readonly TextBox addressBox = new() { Width = 90, FontFamily = Ui.Mono, Text = "B0000" };
    /// <summary>
    /// 「自動更新」（入っていれば 250 ミリ秒ごとに読み直す）。
    /// </summary>
    readonly CheckBox live = new() { Content = L.T("自動更新", "Auto refresh"), IsChecked = true };
    /// <summary>
    /// I/O ポートと内部 RAM の 256 バイトの表示（選んでコピーできる）。
    /// </summary>
    readonly SelectableTextBlock cpu = new() { FontFamily = Ui.Mono, FontSize = 12.5 };
    /// <summary>
    /// 表示している範囲とカーソルの番地、その区画の名前（下の帯）。
    /// </summary>
    readonly TextBlock region = new() { FontSize = 12 };
    /// <summary>
    /// 案内と操作の結果（下の帯）。
    /// </summary>
    readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    /// <summary>
    /// 自動更新のタイマー（開いている間だけ動く）。
    /// </summary>
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    /// <summary>
    /// 1行のバイト数の選択（0 が 16、1 が 8）。
    /// </summary>
    readonly ComboBox rowWidth = new() {
        ItemsSource = (string[])[L.T("16 バイト/行", "16 bytes/row"), L.T("8 バイト/行", "8 bytes/row")],
        SelectedIndex = 0,
        Margin = new Thickness(8, 0, 0, 4)
    };
    /// <summary>
    /// 左の「CPU」の面のスクロール。
    /// </summary>
    readonly ScrollViewer cpuScroll = new();
    /// <summary>メモリの表示。</summary>
    internal HexPane Memory => memory;
    /// <summary>テスト用：1行のバイト数を選ぶ（0 は 16、1 は 8）。</summary>
    /// <param name="index">選ぶ番号。</param>
    internal void TestRowWidth(int index) => rowWidth.SelectedIndex = index;
    /// <summary>テスト用：メモリの欄でキーを押す（modifiers は Ctrl など）。</summary>
    /// <param name="key">押すキー。</param>
    /// <param name="modifiers">一緒に押している Ctrl・Shift など。</param>
    internal void TestType(Key key, KeyModifiers modifiers = KeyModifiers.None) => memory.RaiseEvent(new KeyEventArgs {
        RoutedEvent = InputElement.KeyDownEvent,
        Key = key,
        KeyModifiers = modifiers
    });
    /// <summary>テスト用：CPU の欄のスクロールの位置（上からの距離）。</summary>
    internal double TestCpuTop => cpuScroll.Offset.Y;
    /// <summary>
    /// ウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 開くと内蔵 RAM の先頭にカーソルを置いて読み、自動更新を始める（閉じると止める）。
    /// メモリマップの区画を押すとその先頭へ、アドレスの欄で Enter を押すとその番地へ飛ぶ。
    /// </remarks>
    /// <param name="read">今のコアを返す（ROM がなければ null）。ROM を開き直しても今のコアを読むため関数で渡す。</param>
    internal DebugWindow(Func<Core?> read)
        : base(L.T("デバッグ / CPUレジスタ・メモリ", "Debug / CPU registers and memory"), 1120, 800) {
        this.read = read;
        MinWidth = 640;
        MinHeight = 480;
        var scroll = new ScrollBar { Orientation = Orientation.Vertical, AllowAutoHide = false };
        memory = new HexPane(read, scroll);
        note.Foreground = Paint.Solid(Ui.NoteText);
        rowWidth.SelectionChanged += (_, _) => {
            memory.Columns = rowWidth.SelectedIndex == 0 ? 16 : 8;
            Render();
        };
        var bar = AddressBar();
        var maps = Ui.CardOf(L.T("メモリマップ（押すとその区画へ）", "Memory map (click to go there)"), Ui.Stack(internalMap, cardMap));
        maps.Margin = new Thickness(0, 4, 0, 8);
        foreach (var map in new[] { internalMap, cardMap })
            map.RegionClicked += r => {
                memory.Jump(r.Start);
                Render();
            };
        var caption = Ui.Heading(L.T("内部 RAM のポインタ・I/O、スタック、内部 RAM の 256 バイト", "Internal RAM pointers and I/O, the stack, and the 256 bytes"));
        cpuScroll.Content = new Border {
            Padding = new Thickness(0, 0, 16, 0),
            Child = Ui.Stack(registers, caption, cpu)
        };
        var left = Ui.CardOf("CPU", cpuScroll);
        left.Width = 458;
        left.Margin = new Thickness(0, 0, 8, 0);
        var hex = new DockPanel();
        DockPanel.SetDock(scroll, Dock.Right);
        hex.Children.AddRange([scroll, memory]);
        var body = new DockPanel();
        var docked = new (Control, Dock)[] { (bar, Dock.Top), (maps, Dock.Top), (left, Dock.Left) };
        foreach (var (control, dock) in docked) {
            DockPanel.SetDock(control, dock);
            body.Children.Add(control);
        }
        body.Children.Add(Ui.CardOf(L.T("メモリ", "Memory"), hex));
        Fill(body, Ui.Footer(Ui.Stack(note, region), Ui.Button(L.T("閉じる", "Close"), Close)));
        // Hex only: with the Japanese input method on, the digits would go to it. 16 進だけなので、日本語入力（IME）は使わない。
        InputMethod.SetIsInputMethodEnabled(addressBox, false);
        addressBox.KeyDown += (_, e) => {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            if (TryParse(addressBox.Text ?? "", out int typed))
                memory.Jump(typed);
            Render();
        };
        memory.Moved += ShowCaret;
        memory.Note += text => note.Text = text;
        note.Text = L.T(
            "メモリ欄をクリックして16進を入力すると、その場で書き換えます（内蔵RAM・RAMカードのみ）。灰色は未定義、青はROM、「:」の右は8バイトのチェックサムです。",
            "Click a byte and type hex digits to edit it in place (internal RAM and RAM card only). Grey is unmapped, blue is ROM, and the byte after ':' is the checksum of the eight before it.");
        timer.Tick += (_, _) => {
            if (live.IsChecked == true)
                Render();
        };
        Opened += (_, _) => {
            if (read() is { } core)
                memory.Jump(InternalRamStart(core));
            Render();
            timer.Start();
        };
        Closed += (_, _) => timer.Stop();
    }
    /// <summary>内蔵 RAM の先頭の番地（内蔵 RAM は C0000 の手前まで）。</summary>
    /// <param name="core">内蔵 RAM の容量を読むコア。</param>
    /// <returns>先頭の番地（C0000 から容量を引いたもの）。</returns>
    static int InternalRamStart(Core core) => 0xc0000 - core.InternalKB * 1024;
    /// <summary>メモリ欄の上の帯：アドレスの欄、レジスタや区画へ飛ぶボタン、更新、BIN の読込・保存、1行のバイト数。</summary>
    /// <remarks>
    /// 飛ぶ先は PC・S・X・Y・U の値、内蔵 RAM の先頭、カード（40000）、ROM（C0000）。幅に入らなければ折り返す。
    /// </remarks>
    /// <returns>作った帯。</returns>
    WrapPanel AddressBar() {
        var bar = new WrapPanel();
        var label = Ui.Label(L.T("アドレス", "Address"));
        label.Margin = new Thickness(0, 0, 8, 4);
        addressBox.Margin = new Thickness(0, 0, 8, 4);
        live.Margin = new Thickness(8, 0, 8, 4);
        bar.Children.AddRange([
            label,
            addressBox,
            JumpButton("PC", c => (int)c.Register(RegisterId.PC)),
            JumpButton("S", c => (int)c.Register(RegisterId.S)),
            JumpButton("X", c => (int)c.Register(RegisterId.X)),
            JumpButton("Y", c => (int)c.Register(RegisterId.Y)),
            JumpButton("U", c => (int)c.Register(RegisterId.U)),
            JumpButton(L.T("内蔵RAM", "Internal RAM"), InternalRamStart),
            JumpButton(L.T("カード", "Card"), _ => 0x40000),
            JumpButton("ROM", _ => 0xc0000),
            SmallButton(L.T("更新", "Refresh"), Render),
            live,
            SmallButton(L.T("BIN書込み", "Load BIN"), () => _ = Transfer(false)),
            SmallButton(L.T("BIN書出し", "Save BIN"), () => _ = Transfer(true)),
            rowWidth
        ]);
        return bar;
    }
    /// <summary>押すと、target が返す番地へカーソルを動かすボタン。</summary>
    /// <param name="text">ボタンの文字。</param>
    /// <param name="target">今のコアから飛ぶ先の番地を返す（ROM がなければ呼ばず、何もしない）。</param>
    /// <returns>作った小さなボタン。</returns>
    Button JumpButton(string text, Func<Core, int> target) => SmallButton(text, () => {
        if (read() is { } core) {
            memory.Jump(target(core));
            Render();
        }
    });
    /// <summary>
    /// 帯に並べる小さなボタンを作る（最小幅なし、内側の余白を狭く）。
    /// </summary>
    /// <param name="text">ボタンの文字。</param>
    /// <param name="click">押したときの処理。</param>
    /// <returns>作ったボタン。</returns>
    static Button SmallButton(string text, Action click) {
        var button = Ui.Button(text, click);
        button.MinWidth = 0;
        button.Padding = new Thickness(8, 5);
        button.Margin = new Thickness(0, 0, 4, 4);
        return button;
    }
    /// <summary>カーソル（なければ表示の先頭）の番地を、アドレスの欄・区画の表示・メモリマップの印に出す。</summary>
    void ShowCaret() {
        int at = memory.Caret >= 0 ? memory.Caret : memory.Address;
        addressBox.Text = at.ToString("X5");
        ShowRegion();
        internalMap.Marker = cardMap.Marker = at;
    }
    /// <summary>16進のアドレスを読む（&amp;H・0x・$ の付いた形も受け付ける）。</summary>
    /// <remarks>
    /// 前後の空白は除く。先頭に &amp; だけが付いた形も受け付ける。範囲は確かめない。BIN のウィンドウも使う。
    /// </remarks>
    /// <param name="text">読む文字。</param>
    /// <param name="value">読めた値（読めなければ 0）。</param>
    /// <returns>16進として読めたら <c>true</c>。</returns>
    internal static bool TryParse(string text, out int value) {
        text = text.Trim();
        if (text.StartsWith("&H", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        else if (text.StartsWith('$') || text.StartsWith('&'))
            text = text[1..];
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
    /// <summary>
    /// 下の帯に、表示している範囲（先頭〜最後の番地）とその区画の名前、カーソルがあればその番地と区画の名前を書く。
    /// </summary>
    /// <remarks>
    /// ROM がなければ空にする。区画の名前は <see cref="MemoryMap.Name"/>。
    /// </remarks>
    void ShowRegion() {
        var core = read();
        if (core is null) {
            region.Text = "";
            return;
        }
        int at = memory.Address;
        int last = at + memory.VisibleRows() * memory.Columns - 1;
        string shown = $"{at:X5}-{last:X5}   {MemoryMap.Name(core, at)}";
        string caret = memory.Caret < 0 ? "" : L.T(
            $"   カーソル {memory.Caret:X5} ({MemoryMap.Name(core, memory.Caret)})",
            $"   Caret {memory.Caret:X5} ({MemoryMap.Name(core, memory.Caret)})");
        region.Text = shown + caret;
    }
    /// <summary>レジスタ・内部メモリ・メモリマップ・メモリの表示を読み直す。</summary>
    /// <remarks>
    /// 自動更新のたび（250 ミリ秒ごと）、「更新」、番地へ飛んだとき、1行のバイト数を変えたときに呼ぶ。テストやマニュアルの画像も呼ぶ。
    /// ROM がなければその旨を出す。
    /// </remarks>
    internal void Render() {
        var core = read();
        if (core is null) {
            cpu.Text = L.T("ROMが読み込まれていません。", "No ROM is loaded.");
            memory.Reload();
            region.Text = "";
            return;
        }
        byte[] imem = core.InternalMemory();
        var text = new StringBuilder();
        for (int p = 0; p < Ports.Length; p += 4) {
            var ports = Ports.Skip(p).Take(4).Select(x => $"{x.Name,-3} {x.Address:X2}={imem[x.Address]:X2}");
            text.AppendLine(string.Join("  ", ports));
        }
        // The system stack from S up: 16 words, low byte first. S から上の16ワード（下位バイトが先）。
        int s = (int)core.Register(RegisterId.S);
        byte[] stack = core.Dump(s, Math.Min(32, 0x100000 - s));
        text.AppendLine().AppendLine(L.T("スタック（S から）", "Stack (from S)"));
        for (int row = 0; row < stack.Length; row += 16) {
            var words = Enumerable.Range(0, Math.Min(16, stack.Length - row) / 2)
                .Select(i => (stack[row + i * 2] | stack[row + i * 2 + 1] << 8).ToString("X4"));
            text.AppendLine($"{s + row:X5}  " + string.Join(" ", words));
        }
        text.AppendLine();
        for (int row = 0; row < 256; row += 16)
            text.AppendLine($"{row:X2}  " + string.Join(" ", imem.Skip(row).Take(16).Select(b => b.ToString("X2"))));
        // A selection being made (to copy) is not swept away.
        // コピーのために選んでいる間は書き換えない。
        if (cpu.SelectionStart == cpu.SelectionEnd)
            cpu.Text = text.ToString().TrimEnd();
        registers.Show(core, Native.e500_status(core.Handle));
        internalMap.BarTitle = L.T($"内蔵 RAM {core.InternalKB}KB", $"Internal RAM {core.InternalKB}KB");
        internalMap.SetRegions(RamLayout.Internal(core));
        cardMap.IsVisible = core.CardKB > 0;
        if (cardMap.IsVisible) {
            cardMap.BarTitle = L.T($"RAM カード {core.CardKB}KB", $"RAM card {core.CardKB}KB");
            cardMap.SetRegions(RamLayout.Card(core));
        }
        memory.Reload();
        ShowRegion();
    }
    /// <summary>
    /// BIN の読込・保存のウィンドウ（<see cref="BinWindow"/>）をモーダルで開き、終わったらその番地へ飛んで結果を書く。
    /// </summary>
    /// <remarks>
    /// アドレスのはじめの値は、カーソル（なければ表示の先頭）の番地。やめたら何もしない。
    /// </remarks>
    /// <param name="saving"><c>true</c> なら書出し（メモリ → ファイル）、<c>false</c> なら書込み（ファイル → メモリ）。</param>
    /// <returns>ウィンドウを閉じて表示を直すと完了するタスク。</returns>
    async Task Transfer(bool saving) {
        var dialog = new BinWindow(read, saving, memory.Caret >= 0 ? memory.Caret : memory.Address);
        await dialog.ShowDialog(this);
        if (dialog.Done is not int at)
            return;
        note.Text = saving
            ? L.T($"{at:X5} からメモリを書き出しました。", $"Memory saved from {at:X5}.")
            : L.T($"{at:X5} へ書き込みました。", $"Written at {at:X5}.");
        memory.Jump(at);
        Render();
    }
}

/// <summary>BIN の読込・保存のウィンドウ。</summary>
internal sealed class BinWindow : AppWindow
{
    /// <summary>成功したときの先頭アドレス。</summary>
    /// <value>書込みならデータを書いた先頭の番地（SAVE M のヘッダーを使えばその番地）、書出しなら読んだ先頭の番地。成功していなければ null。</value>
    internal int? Done {
        get; private set;
    }
    /// <summary>
    /// 今のコアを返す（ROM がなければ null）。
    /// </summary>
    readonly Func<Core?> read;
    /// <summary>
    /// 書出し（メモリ → ファイル）なら <c>true</c>、書込み（ファイル → メモリ）なら <c>false</c>。
    /// </summary>
    readonly bool saving;
    /// <summary>
    /// ファイルのパスの欄。
    /// </summary>
    readonly TextBox file = new() { Width = 330 };
    /// <summary>
    /// 先頭の番地の欄（16進）。
    /// </summary>
    readonly TextBox address = new() { Width = 100, FontFamily = Ui.Mono };
    /// <summary>
    /// 書き出す長さの欄（16進。書出しのときだけ見せる）。
    /// </summary>
    readonly TextBox length = new() { Width = 100, FontFamily = Ui.Mono, Text = "100" };
    /// <summary>
    /// 書き出す範囲を、長さ（byLength）か終了アドレス（byEnd。その番地も含む）のどちらで決めるかの選択。
    /// </summary>
    readonly RadioButton byLength = new() { Content = L.T("長さ (16進)", "Length (hex)"), GroupName = "binRange", Width = 120, IsChecked = true },
        byEnd = new() { Content = L.T("終了アドレス (16進)", "End address (hex)"), GroupName = "binRange", Width = 120 };
    /// <summary>
    /// 書き出す範囲の終わりの番地の欄（16進。その番地も含む）。
    /// </summary>
    readonly TextBox end = new() { Width = 100, FontFamily = Ui.Mono, IsEnabled = false };
    /// <summary>
    /// SAVE M のヘッダーに書く実行アドレスの欄（16進。空なら指定なし）。
    /// </summary>
    readonly TextBox exec = new() { Width = 100, FontFamily = Ui.Mono };
    /// <summary>
    /// SAVE M のヘッダー（16 バイト）を付ける・使うか。書込みでは、ヘッダーのあるファイルを調べたときだけ選べる。
    /// </summary>
    readonly CheckBox header = new();
    /// <summary>
    /// 説明と、調べたファイルの大きさ・ヘッダーの内容。
    /// </summary>
    readonly TextBlock info;
    /// <summary>調べたファイルの中身（ファイルの欄が変わったら null）。</summary>
    byte[]? loaded;
    /// <summary>
    /// ウィンドウの題。
    /// </summary>
    /// <param name="saving">書出しなら <c>true</c>。</param>
    /// <returns>題の文字。</returns>
    static string TitleFor(bool saving) => saving
        ? L.T("BIN書出し (メモリ → ファイル)", "Save BIN (memory → file)")
        : L.T("BIN書込み (ファイル → メモリ)", "Load BIN (file → memory)");
    /// <summary>
    /// ウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 「書込み」「書出し」を押すと <see cref="Run"/> を呼び、終われば閉じる。失敗したら理由を見せ、開いたままにする。
    /// 呼んだ側は閉じたあと <see cref="Done"/> を見る。
    /// </remarks>
    /// <param name="read">今のコアを返す（ROM がなければ null）。</param>
    /// <param name="saving">書出しなら <c>true</c>、書込みなら <c>false</c>。</param>
    /// <param name="suggested">アドレスの欄のはじめの値（番地）。</param>
    internal BinWindow(Func<Core?> read, bool saving, int suggested) : base(TitleFor(saving), 600) {
        this.read = read;
        this.saving = saving;
        address.Text = suggested.ToString("X5");
        end.Text = Math.Min(suggested + 0xff, 0xfffff).ToString("X5");
        header.Content = saving
            ? L.T("SAVEMヘッダー(16バイト)を付けて書き出す", "Write with a 16-byte SAVEM header")
            : L.T("SAVEMヘッダーを除き、ヘッダーの開始アドレスへ書き込む", "Strip the SAVEM header and load at its start address");
        header.IsChecked = saving;
        header.IsEnabled = saving;
        info = Ui.Note(saving
            ? L.T(
                "指定した範囲のメモリをファイルへ書き出します（名前が .hex・.ihx なら Intel HEX）。範囲は長さか終了アドレス（その番地も含む）で決めます。実行アドレスは、ヘッダーを付けるときに書きます（空なら指定なし）。",
                "Writes the selected memory range to a file (an Intel HEX when the name ends in .hex or .ihx). Give the range by its length or its end address (which is included). The run address goes in the header, when there is one (empty: none).")
            : L.T(
                "ファイルの内容を指定アドレスから書き込みます（Intel HEX はファイルの番地へ）。内蔵RAM・RAMカードの範囲のみです。",
                "Writes the file from the given address (an Intel HEX goes where it says): internal RAM and the RAM card only."));
        file.TextChanged += (_, _) => loaded = null;
        if (!saving)
            header.IsCheckedChanged += (_, _) => address.IsEnabled = header.IsChecked != true;
        foreach (var hexBox in new[] { address, length, end, exec })
            InputMethod.SetIsInputMethodEnabled(hexBox, false);
        var browse = Ui.Button(L.T("参照", "Browse"), async () => await Browse());
        var rows = Ui.Stack(
            Ui.Row(Ui.Label(L.T("ファイル", "File"), 120), file, browse),
            Ui.Row(Ui.Label(L.T("アドレス (16進)", "Address (hex)"), 120), address));
        if (saving) {
            byLength.IsCheckedChanged += (_, _) => (length.IsEnabled, end.IsEnabled) = (byLength.IsChecked == true, byLength.IsChecked != true);
            header.IsCheckedChanged += (_, _) => exec.IsEnabled = header.IsChecked == true;
            rows.Children.Add(Ui.Row(byLength, length));
            rows.Children.Add(Ui.Row(byEnd, end));
        }
        rows.Children.Add(header);
        if (saving)
            rows.Children.Add(Ui.Row(Ui.Label(L.T("実行アドレス (16進)", "Run address (hex)"), 120), exec));
        rows.Children.Add(info);
        var ok = Ui.Button(saving ? L.T("書出し", "Save") : L.T("書込み", "Load"), async () => {
            try {
                if (Run())
                    Close();
            } catch (Exception ex) {
                await Ask.Message(this, ex.Message, Title ?? "");
            }
        }, true);
        ok.IsDefault = true;
        Fill(Ui.CardOf(null, rows), Ui.Footer(null, ok, Ui.Button(L.T("キャンセル", "Cancel"), Close)));
    }
    /// <summary>ファイルを選ぶ（読込なら、選んだファイルを調べる）。</summary>
    /// <remarks>
    /// 書出しなら保存先（はじめの名前は MEMORY.BIN）、書込みなら .bin・.ram・.rom を選ぶ。読めなかったら理由を説明の欄に書く。
    /// </remarks>
    /// <returns>終わると完了するタスク（例外は外に出さない）。</returns>
    async Task Browse() {
        string? path = saving
            ? await Ui.SaveFile(this, null, "MEMORY.BIN", "bin", Ui.Type(L.T("バイナリ", "Binary"), "*.bin"), Ui.Type("Intel HEX", "*.hex", "*.ihx"))
            : await Ui.OpenFile(this, null, Ui.Type(L.T("バイナリ・Intel HEX", "Binary and Intel HEX"), "*.bin", "*.ram", "*.rom", "*.hex", "*.ihx"));
        if (path is null)
            return;
        file.Text = path;
        if (!saving) {
            try {
                Inspect();
            } catch (Exception ex) {
                info.Text = L.T("読み込めません: ", "Could not read the file: ") + ex.Message;
            }
        }
    }
    /// <summary>選んだファイルの大きさと、SAVE M のヘッダーがあればその番地を調べて表示する。</summary>
    /// <remarks>
    /// 読めたら中身を <see cref="loaded"/> に入れる（ファイルがないときと、大きさが 1MB とヘッダーの分を超えるときは null のまま）。
    /// ヘッダーがあればヘッダーを使う選択を入れてアドレスの欄をヘッダーの番地にし、なければヘッダーの選択を外して選べなくする。
    /// </remarks>
    /// <exception cref="IOException">ファイルを読めないとき（<see cref="File.ReadAllBytes"/> の例外）。</exception>
    /// <exception cref="UnauthorizedAccessException">ファイルを読む権限がないとき。</exception>
    void Inspect() {
        loaded = null;
        string path = file.Text ?? "";
        if (!File.Exists(path)) {
            info.Text = L.T("ファイルが見つかりません。", "File not found.");
            return;
        }
        if (new FileInfo(path).Length > 0x100000 + BinaryTransfer.HeaderLength) {
            info.Text = L.T("1MBを超えるファイルは書き込めません。", "Files larger than 1MB cannot be loaded.");
            return;
        }
        byte[] data = File.ReadAllBytes(path);
        // An Intel HEX says where it goes, as a SAVE M header does: it becomes a BIN with one.
        // Intel HEX は、SAVE M のヘッダーと同じく書き込む番地が決まっているので、ヘッダー付きの BIN にする。
        bool hex = IntelHex.Named(path) || IntelHex.Looks(data);
        if (hex)
            data = IntelHex.ToBin(data, (at, size) => read()?.Dump(at, size) ?? new byte[size]);
        loaded = data;
        if (BinaryTransfer.TryReadHeader(loaded, out int start, out int count)) {
            header.IsEnabled = true;
            header.IsChecked = true;
            address.Text = start.ToString("X5");
            info.Text = hex ? L.T(
                $"Intel HEX: 開始 {start:X5}、長さ {count:X}h ({count}バイト)。",
                $"Intel HEX: start {start:X5}, length {count:X}h ({count} bytes).") : L.T(
                $"{loaded.Length}バイト。SAVEMヘッダーを検出: 開始 {start:X5}、長さ {count:X}h ({count}バイト)。",
                $"{loaded.Length} bytes. SAVEM header found: start {start:X5}, length {count:X}h ({count} bytes).");
        } else {
            header.IsEnabled = false;
            header.IsChecked = false;
            info.Text = L.T(
                $"{loaded.Length}バイト ({loaded.Length:X}h)。ヘッダーなし: アドレス欄の位置から書き込みます。",
                $"{loaded.Length} bytes ({loaded.Length:X}h). No header: loads at the address given above.");
        }
    }
    /// <summary>書込み・書出しを実行する。</summary>
    /// <remarks>
    /// 書出しは <see cref="BinaryTransfer.Save"/> の結果を <see cref="AtomicFile.Write"/> で書く。
    /// 書込みは <see cref="BinaryTransfer.Load"/> で書く（書けるのは内蔵 RAM と RAM カードだけ）。
    /// 成功したら <see cref="Done"/> に先頭の番地を入れる。BinaryTransfer とファイルの書き込みの例外は、そのまま出る。
    /// </remarks>
    /// <returns>終わったか（手で入力したファイルを調べて番地かヘッダーの選択が変わり、表示だけしたときは false）</returns>
    /// <exception cref="InvalidOperationException">ROM が読み込まれていないとき、または書き出すファイルを指定していないとき。</exception>
    /// <exception cref="FormatException">アドレスか長さが16進で読めないとき。</exception>
    /// <exception cref="FileNotFoundException">書込みで、読み込むファイルが見つからないか読めない大きさのとき。</exception>
    bool Run() {
        var core = read() ?? throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        if (!DebugWindow.TryParse(address.Text ?? "", out int at))
            throw new FormatException(L.T("アドレスは16進で入力してください。", "Enter the address in hex."));
        if (saving) {
            int count;
            if (byEnd.IsChecked == true) {
                if (!DebugWindow.TryParse(end.Text ?? "", out int last))
                    throw new FormatException(L.T("終了アドレスは16進で入力してください。", "Enter the end address in hex."));
                if (last < at)
                    throw new FormatException(L.T("終了アドレスは開始アドレス以上にしてください。", "The end address must not be below the start."));
                count = last - at + 1;
            } else if (!DebugWindow.TryParse(length.Text ?? "", out count))
                throw new FormatException(L.T("長さは16進で入力してください。", "Enter the length in hex."));
            bool withHeader = header.IsChecked == true;
            int? run = null;
            if (withHeader && !string.IsNullOrWhiteSpace(exec.Text)) {
                if (!DebugWindow.TryParse(exec.Text, out int given))
                    throw new FormatException(L.T("実行アドレスは16進で入力してください。", "Enter the run address in hex."));
                run = given;
            }
            if (string.IsNullOrWhiteSpace(file.Text))
                throw new InvalidOperationException(L.T("書き出すファイルを指定してください。", "Choose the file to save to."));
            bool hex = IntelHex.Named(file.Text);
            byte[] data = BinaryTransfer.Save(core, at, count, withHeader && !hex, run);
            AtomicFile.Write(file.Text, hex ? IntelHex.Write(at, data, run) : data);
            Done = at;
        } else {
            if (loaded is null) {
                // A path typed in is looked at only now: a SAVE M header found here changes
                // where it goes, so that is shown, not written. 手で入力したファイルで番地が変わったら、書かずに表示する。
                bool wasHeader = header.IsChecked == true;
                string? wasAt = address.Text;
                Inspect();
                if (loaded is null)
                    throw new FileNotFoundException(L.T("読み込むファイルを指定してください。", "Choose the file to load."));
                if ((header.IsChecked == true) != wasHeader || address.Text != wasAt)
                    return false;
            }
            Done = BinaryTransfer.Load(core, loaded, at, header.IsChecked == true).Address;
        }
        return true;
    }
    /// <summary>テスト用：欄を埋める（読込ならファイルを調べる）。</summary>
    /// <param name="path">ファイルのパス。</param>
    /// <param name="at">アドレスの欄に入れる文字（16進）。</param>
    /// <param name="useHeader">SAVE M のヘッダーを使うか（書込みでは、ヘッダーのあるファイルのときだけ入れる）。</param>
    /// <param name="count">長さの欄に入れる文字（16進。null なら変えない）。</param>
    /// <param name="last">終了アドレスの欄に入れる文字（16進。null でなければ、範囲を終了アドレスで決める）。</param>
    /// <param name="run">実行アドレスの欄に入れる文字（16進。null なら変えない）。</param>
    internal void TestSet(string path, string at, bool useHeader, string? count = null, string? last = null, string? run = null) {
        file.Text = path;
        if (!saving)
            Inspect();
        address.Text = at;
        header.IsChecked = useHeader && (saving || header.IsEnabled);
        if (count is not null)
            length.Text = count;
        if (last is not null) {
            byEnd.IsChecked = true;
            end.Text = last;
        }
        if (run is not null)
            exec.Text = run;
    }
    /// <summary>テスト用：書込み・書出しを実行する。</summary>
    /// <returns><see cref="Run"/> の結果（例外もそのまま出る）。</returns>
    internal bool TestRun() => Run();
}
