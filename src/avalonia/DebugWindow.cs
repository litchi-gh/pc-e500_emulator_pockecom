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
    internal const int A = 0, IL = 1, BA = 2, I = 3, X = 4, Y = 5, U = 7, S = 8, PC = 9, F = 10;
}

/// <summary>デバッガのメモリ表示：1MB 全体の HEX ダンプ。カーソルの位置のバイトを16進のキー入力で書き換えられる（RAM のみ）。</summary>
internal sealed class HexPane : Control
{
    /// <summary>メモリ全体の大きさ（1MB）と、その最後の番地。</summary>
    const int MemorySize = 0x100000, LastAddress = 0xfffff;
    // A line is the address (HexStart characters with its spaces), then groups of Group bytes. A group
    // takes GroupChars: "XX " for each byte, " : " and the checksum, and "  - " before the next group.
    // 1行は番地（空白とで HexStart 文字）、続けて Group バイトずつの組。組は GroupChars 文字：
    // 1バイトに "XX "、" : " とチェックサム、次の組との間の "  - "。
    const int HexStart = 7, GroupChars = 32, Group = 8;
    const double TextSize = 13;
    readonly Func<Core?> read;
    readonly ScrollBar scroll;
    readonly double charWidth, lineHeight;
    int columns = 16, address, cursor = -1, nibble, pending = -1;
    byte[] data = [];
    MemoryKind[] kinds = [];
    /// <summary>data を読んだコア。</summary>
    Core? shownCore;
    internal event Action<string>? Note;
    internal event Action? Moved;
    internal int Address => address;
    internal int Caret => cursor;
    /// <summary>テスト用：打った上の桁（待っていなければ -1）、スクロールバーの位置とその最大、1行の高さ。</summary>
    internal int Pending => pending;
    internal int TestScrollValue => (int)scroll.Value;
    internal int TestScrollMax => (int)scroll.Maximum;
    internal double LineHeight => lineHeight;
    /// <summary>テスト用：表示の row 行目の文字（描いているもの）。</summary>
    internal string TestRowText(int row) => Row(row).Text;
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
    int LineChars => HexStart + columns / Group * GroupChars - 4;
    static int ByteColumn(int i) => HexStart + i / Group * GroupChars + i % Group * 3;
    static FormattedText Form(string text, Color color) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(Ui.Mono),
        TextSize,
        Paint.Solid(color));
    internal double PreferredWidth => charWidth * (LineChars + 1) + 8;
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
    protected override Size MeasureOverride(Size available) => new(PreferredWidth, 0);
    int TotalRows => MemorySize / columns;
    internal int VisibleRows() => Math.Max(4, Math.Min(TotalRows, (int)((Bounds.Height - 4) / lineHeight)));
    /// <summary>value を含む行が先頭に来るように表示を動かし、読み直す。</summary>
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
    internal void Jump(int value) {
        cursor = Math.Clamp(value, 0, LastAddress);
        nibble = 0;
        pending = -1;
        Goto(cursor);
        InvalidateVisual();
    }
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
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {
        base.OnPointerWheelChanged(e);
        Goto(address - (int)Math.Round(e.Delta.Y * 3) * columns);
    }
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
    double ColumnX(int column) => 4 + column * charWidth;
    /// <summary>カーソルのバイトの背景と、（フォーカスがあれば）書き換える桁の下線を描く。</summary>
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
    // 1行を1つの文字にして、色は区間ごとに付ける（1バイトずつ描くと1ページで1300回ほどになる）。
    /// <summary>表示の row 行目の文字と、その色の区間（番地、8バイトずつの16進とチェックサム）。</summary>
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
    (string Name, string Value)[] cells = [];
    string state = "", cycles = "";
    Color stateColor;
    bool carry, zero;
    internal RegisterView() {
        Height = 214;
    }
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
    static (string Text, Color Color) StateBadge(int status) {
        if ((status & 4) != 0)
            return (L.T("エラー停止", "Fault"), Color.FromRgb(196, 43, 28));
        if ((status & 1) != 0)
            return (L.T("電源OFF", "Power OFF"), Color.FromRgb(128, 128, 128));
        if ((status & 2) != 0)
            return ("HALT", Color.FromRgb(202, 128, 0));
        return (L.T("実行中", "Running"), Color.FromRgb(16, 140, 60));
    }
    static FormattedText Form(string text, Color color, bool mono = false) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        new Typeface(mono ? Ui.Mono : Paint.Ui),
        mono ? 13 : 12,
        Paint.Solid(color));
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
        // レジスタは1行に4つのタイルで。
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
    readonly Func<Core?> read;
    readonly HexPane memory;
    readonly RegisterView registers = new();
    readonly MemoryBar internalMap = new(), cardMap = new() { Legend = false };
    readonly TextBox addressBox = new() { Width = 90, FontFamily = Ui.Mono, Text = "B0000" };
    readonly CheckBox live = new() { Content = L.T("自動更新", "Auto refresh"), IsChecked = true };
    readonly SelectableTextBlock cpu = new() { FontFamily = Ui.Mono, FontSize = 12.5 };
    readonly TextBlock region = new() { FontSize = 12 };
    readonly TextBlock note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly ComboBox rowWidth = new() {
        ItemsSource = (string[])[L.T("16 バイト/行", "16 bytes/row"), L.T("8 バイト/行", "8 bytes/row")],
        SelectedIndex = 0,
        Margin = new Thickness(8, 0, 0, 4)
    };
    readonly ScrollViewer cpuScroll = new();
    /// <summary>メモリの表示。</summary>
    internal HexPane Memory => memory;
    /// <summary>テスト用：1行のバイト数を選ぶ（0 は 16、1 は 8）。</summary>
    internal void TestRowWidth(int index) => rowWidth.SelectedIndex = index;
    /// <summary>テスト用：メモリの欄でキーを押す（modifiers は Ctrl など）。</summary>
    internal void TestType(Key key, KeyModifiers modifiers = KeyModifiers.None) => memory.RaiseEvent(new KeyEventArgs {
        RoutedEvent = InputElement.KeyDownEvent,
        Key = key,
        KeyModifiers = modifiers
    });
    /// <summary>テスト用：CPU の欄のスクロールの位置（上からの距離）。</summary>
    internal double TestCpuTop => cpuScroll.Offset.Y;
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
        var caption = Ui.Heading(L.T("内部 RAM のポインタ・I/O と 256 バイト", "Internal RAM pointers, I/O and its 256 bytes"));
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
    static int InternalRamStart(Core core) => 0xc0000 - core.InternalKB * 1024;
    /// <summary>メモリ欄の上の帯：アドレスの欄、レジスタや区画へ飛ぶボタン、更新、BIN の読込・保存、1行のバイト数。</summary>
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
    Button JumpButton(string text, Func<Core, int> target) => SmallButton(text, () => {
        if (read() is { } core) {
            memory.Jump(target(core));
            Render();
        }
    });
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
    internal static bool TryParse(string text, out int value) {
        text = text.Trim();
        if (text.StartsWith("&H", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        else if (text.StartsWith('$') || text.StartsWith('&'))
            text = text[1..];
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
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
    internal int? Done { get; private set; }
    readonly Func<Core?> read;
    readonly bool saving;
    readonly TextBox file = new() { Width = 330 };
    readonly TextBox address = new() { Width = 100, FontFamily = Ui.Mono };
    readonly TextBox length = new() { Width = 100, FontFamily = Ui.Mono, Text = "100" };
    readonly CheckBox header = new();
    readonly TextBlock info;
    /// <summary>調べたファイルの中身（ファイルの欄が変わったら null）。</summary>
    byte[]? loaded;
    static string TitleFor(bool saving) => saving
        ? L.T("BIN書出し (メモリ → ファイル)", "Save BIN (memory → file)")
        : L.T("BIN書込み (ファイル → メモリ)", "Load BIN (file → memory)");
    internal BinWindow(Func<Core?> read, bool saving, int suggested) : base(TitleFor(saving), 600) {
        this.read = read;
        this.saving = saving;
        address.Text = suggested.ToString("X5");
        header.Content = saving
            ? L.T("SAVEMヘッダー(16バイト)を付けて書き出す", "Write with a 16-byte SAVEM header")
            : L.T("SAVEMヘッダーを除き、ヘッダーの開始アドレスへ書き込む", "Strip the SAVEM header and load at its start address");
        header.IsChecked = saving;
        header.IsEnabled = saving;
        info = Ui.Note(saving
            ? L.T(
                "指定した範囲のメモリをそのままファイルへ書き出します。",
                "Writes the selected memory range to a file as it is.")
            : L.T(
                "ファイルの内容を指定アドレスから書き込みます。内蔵RAM・RAMカードの範囲のみです。",
                "Writes the file from the given address: internal RAM and the RAM card only."));
        file.TextChanged += (_, _) => loaded = null;
        if (!saving)
            header.IsCheckedChanged += (_, _) => address.IsEnabled = header.IsChecked != true;
        var browse = Ui.Button(L.T("参照", "Browse"), async () => await Browse());
        var rows = Ui.Stack(
            Ui.Row(Ui.Label(L.T("ファイル", "File"), 120), file, browse),
            Ui.Row(Ui.Label(L.T("アドレス (16進)", "Address (hex)"), 120), address));
        if (saving)
            rows.Children.Add(Ui.Row(Ui.Label(L.T("長さ (16進)", "Length (hex)"), 120), length));
        rows.Children.Add(header);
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
    async Task Browse() {
        string? path = saving
            ? await Ui.SaveFile(this, null, "MEMORY.BIN", "bin", Ui.Type(L.T("バイナリ", "Binary"), "*.bin"))
            : await Ui.OpenFile(this, null, Ui.Type(L.T("バイナリ", "Binary"), "*.bin", "*.ram", "*.rom"));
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
        loaded = File.ReadAllBytes(path);
        if (BinaryTransfer.TryReadHeader(loaded, out int start, out int count)) {
            header.IsEnabled = true;
            header.IsChecked = true;
            address.Text = start.ToString("X5");
            info.Text = L.T(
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
    /// <returns>終わったか（手で入れたファイルの番地が変わって、表示だけしたときは false）</returns>
    bool Run() {
        var core = read() ?? throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        if (!DebugWindow.TryParse(address.Text ?? "", out int at))
            throw new FormatException(L.T("アドレスは16進で入力してください。", "Enter the address in hex."));
        if (saving) {
            if (!DebugWindow.TryParse(length.Text ?? "", out int count))
                throw new FormatException(L.T("長さは16進で入力してください。", "Enter the length in hex."));
            if (string.IsNullOrWhiteSpace(file.Text))
                throw new InvalidOperationException(L.T("書き出すファイルを指定してください。", "Choose the file to save to."));
            AtomicFile.Write(file.Text, BinaryTransfer.Save(core, at, count, header.IsChecked == true));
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
    internal void TestSet(string path, string at, bool useHeader, string? count = null) {
        file.Text = path;
        if (!saving)
            Inspect();
        address.Text = at;
        header.IsChecked = useHeader && (saving || header.IsEnabled);
        if (count is not null)
            length.Text = count;
    }
    /// <summary>テスト用：書込み・書出しを実行する。</summary>
    internal bool TestRun() => Run();
}
