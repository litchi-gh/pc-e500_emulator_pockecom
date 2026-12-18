// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Part = PokeCom.PadLayout.Part;
using Shape = PokeCom.PadLayout.Shape;
namespace PokeCom;

/// <summary>コントローラーの絵。押されているボタンを光らせ、スティックの倒し具合とトリガーの引き具合を描く。</summary>
internal sealed class PadPicture : Control
{
    readonly List<Part> parts = [];
    PadDevice? device;
    bool live;
    readonly HashSet<string> pressed = [];
    readonly PadAxes axes = new();
    Dictionary<string, int> layout = PadConfig.StandardLayout();
    /// <summary>位置合わせで聞いている場所（なければ null）と、出しているヒントの文字。</summary>
    string? target, tipText;
    /// <summary>絵の座標からコントロールの座標への拡大率とずれ（Render で決める）。</summary>
    double scale = 1;
    Point origin;
    /// <summary>操作の割り当て（マウスを重ねたときに出す。なければ null）。</summary>
    internal Func<string, string?>? BindingOf;
    internal event Action<string>? ControlClicked;
    internal PadPicture() {
        Height = 300;
        Build();
    }
    internal void SetDevice(PadDevice? d, bool connected, Dictionary<string, int>? buttons = null) {
        device = d;
        live = connected;
        layout = buttons ?? PadConfig.StandardLayout();
        target = null;
        pressed.Clear();
        axes.Clear();
        Build();
    }
    internal void SetTarget(string? pos, Dictionary<string, int> buttons) {
        target = pos;
        layout = buttons;
        Build();
    }
    internal void SetState(HashSet<string> now, PadAxes a) {
        if (pressed.SetEquals(now) && axes.Same(a))
            return;
        pressed.Clear();
        pressed.UnionWith(now);
        a.CopyTo(axes);
        InvalidateVisual();
    }
    /// <summary>テスト用：絵に描いた操作（ボタン・軸）と、場所 pos に書いた文字。</summary>
    internal IEnumerable<string> TestDrawn => parts.SelectMany(p => p.Controls).Where(c => c.Length > 0);
    internal string? TestLabelAt(string pos) => parts.FirstOrDefault(p => p.Pos == pos)?.Label;
    void Build() {
        parts.Clear();
        parts.AddRange(PadLayout.Parts(device, layout, target is not null));
        InvalidateVisual();
    }
    static Rect Circle(Point c, double r) => new(c.X - r, c.Y - r, r * 2, r * 2);
    static void Text(DrawingContext g, string text, Point at, double size, bool bold, IBrush ink) {
        if (text.Length == 0)
            return;
        var typeface = new Typeface(Paint.Ui, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, ink);
        g.DrawText(f, new Point(at.X - f.Width / 2, at.Y - f.Height / 2));
    }
    public override void Render(DrawingContext g) {
        var picture = new Rect(14, 22, PadLayout.W - 28, 270);
        foreach (var p in parts)
            picture = picture.Union(Paint.Of(p.Area));
        picture = picture.Inflate(6);
        // The picture fitted to the control and centred in it.
        // 絵をコントロールに収めて、真ん中に置く。
        scale = Math.Min(Bounds.Width / picture.Width, Bounds.Height / picture.Height);
        origin = new Point(
            (Bounds.Width - picture.Width * scale) / 2 - picture.X * scale,
            (Bounds.Height - picture.Height * scale) / 2 - picture.Y * scale);
        g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        using (g.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
            Draw(g);
        if (live)
            return;
        // Not connected: the drawing stays, faded, with a word over it.
        var veil = Color.FromArgb(150, Ui.Card.R, Ui.Card.G, Ui.Card.B);
        g.FillRectangle(Paint.Solid(veil), new Rect(Bounds.Size));
        string notConnected = L.T("つながっていません", "Not connected");
        Text(g, notConnected, new Rect(Bounds.Size).Center, 14 * scale, true, Paint.Solid(Ui.SubText));
    }

    // The colours: a light body with a dark outline and darker buttons with white marks; in the dark
    // theme a dark body with a light outline and buttons darker still.
    // 色：明るい本体に濃い輪郭、濃いボタンに白い文字。ダークテーマでは暗い本体に明るい輪郭、ボタンはさらに暗く。
    sealed record Palette(
        Color Body, Color Line, Color Button, Color Back, Color Ring, Color Mark, Color Seam, Color Deep, Color Arrow);
    static readonly Palette LightColors = new(
        Body: Color.FromRgb(226, 226, 228),
        Line: Color.FromRgb(78, 78, 82),
        Button: Color.FromRgb(106, 107, 111),
        Back: Color.FromRgb(88, 89, 93),
        Ring: Color.FromRgb(238, 238, 240),
        Mark: Colors.White,
        Seam: Color.FromRgb(78, 78, 82),
        Deep: Color.FromRgb(77, 80, 85),
        Arrow: Color.FromRgb(32, 34, 37));
    static readonly Palette DarkColors = new(
        Body: Color.FromRgb(66, 66, 72),
        Line: Color.FromRgb(165, 165, 172),
        Button: Color.FromRgb(40, 40, 46),
        Back: Color.FromRgb(30, 30, 34),
        Ring: Color.FromRgb(78, 78, 84),
        Mark: Color.FromRgb(235, 235, 235),
        Seam: Color.FromRgb(140, 140, 148),
        Deep: Color.FromRgb(24, 24, 28),
        Arrow: Color.FromRgb(225, 225, 230));
    /// <summary>1回の描画で使う色と、そこから作ったブラシ・ペン。</summary>
    readonly record struct Inks(Palette Palette, IBrush On, IBrush Button, IBrush Mark, IPen Line, IPen Thin);

    bool Lit(Part p) => p.Controls.Any(pressed.Contains);
    void Draw(DrawingContext g) {
        var c = Ui.Dark ? DarkColors : LightColors;
        var ink = new Inks(
            c,
            On: Paint.Solid(Ui.Accent),
            Button: Paint.Solid(c.Button),
            Mark: Paint.Solid(c.Mark),
            Line: Paint.Pen(c.Line, 1.2),
            Thin: Paint.Pen(c.Line, 0.8));
        // The shoulder caps go under the body's edge.
        var shoulders = parts
            .Where(p => p.Shape is Shape.Trigger or Shape.Bumper)
            .OrderBy(p => p.Shape == Shape.Bumper);
        foreach (var p in shoulders)
            DrawShoulder(g, p, ink);
        g.DrawGeometry(Paint.Solid(c.Ring), Paint.Pen(c.Line, 1), TopStrip);
        g.DrawGeometry(Paint.Solid(c.Body), null, Shell);
        g.DrawGeometry(null, Paint.Pen(c.Seam, 1), Seams);
        g.DrawGeometry(null, Paint.Pen(c.Line, 1.5), Shell);
        foreach (var p in parts) {
            var r = Paint.Of(p.Area);
            bool lit = Lit(p);
            switch (p.Shape) {
                case Shape.Round:
                    DrawRound(g, p, r, lit, ink);
                    break;
                case Shape.Hub:
                    DrawHub(g, r, ink);
                    break;
                case Shape.Arm:
                    DrawArm(g, r, lit, ink);
                    break;
                case Shape.Stick:
                    DrawStick(g, p, r, ink);
                    break;
            }
        }
        DrawTarget(g);
    }
    /// <summary>肩ボタン1つ（押すと光り、トリガーは引いた分だけ色が変わる）。</summary>
    void DrawShoulder(DrawingContext g, Part p, Inks ink) {
        var (shape, label) = Cap(p);
        bool trigger = p.Shape == Shape.Trigger;
        double pull = Lit(p) ? 1 : trigger ? (p.Right ? axes.RT : axes.LT) : 0;
        var rest = trigger ? ink.Palette.Back : ink.Palette.Button;
        var fill = pull > 0.02 ? Ui.Mix(rest, Ui.Accent, pull) : rest;
        g.DrawGeometry(Paint.Solid(fill), Paint.Pen(ink.Palette.Line, 1), shape);
        Text(g, p.Label, label, 5.5, true, ink.Mark);
    }
    /// <summary>丸いボタン（文字と、あれば下の説明）。</summary>
    static void DrawRound(DrawingContext g, Part p, Rect r, bool lit, Inks ink) {
        bool face = r.Width >= 24;
        g.DrawEllipse(lit ? ink.On : ink.Button, ink.Line, r);
        Text(g, p.Label, r.Center, RoundLabelSize(p.Label, face), true, ink.Mark);
        if (p.Caption.Length > 0)
            Text(g, p.Caption, new Point(r.Center.X, r.Bottom + 6), 5.5, false, Paint.Solid(ink.Palette.Line));
    }
    /// <summary>丸いボタンの文字の大きさ（大きなボタン、2文字以上、− と +、そのほか）。</summary>
    static double RoundLabelSize(string label, bool face) =>
        face ? 12 : label.Length > 1 ? 6.5 : label is "−" or "+" ? 10 : 7;
    /// <summary>十字キーの台。</summary>
    static void DrawHub(DrawingContext g, Rect r, Inks ink) {
        // The cross, whole: two bars with rounded ends made one shape, outlined only round its edge.
        double halfLength = r.Width / 2, halfWidth = 9;
        var m = r.Center;
        var cross = new CombinedGeometry(
            GeometryCombineMode.Union,
            new RectangleGeometry(new Rect(m.X - halfWidth, m.Y - halfLength, halfWidth * 2, halfLength * 2), 3, 3),
            new RectangleGeometry(new Rect(m.X - halfLength, m.Y - halfWidth, halfLength * 2, halfWidth * 2), 3, 3));
        g.DrawGeometry(ink.Button, ink.Thin, cross);
    }
    /// <summary>十字キーの1方向。</summary>
    void DrawArm(DrawingContext g, Rect r, bool lit, Inks ink) {
        // One way of the cross: lit when pressed, and its little arrow.
        var hub = parts.LastOrDefault(h => h.Shape == Shape.Hub && Paint.Of(h.Area).Contains(r.Center));
        var m = hub is null ? r.Center : Paint.Of(hub.Area).Center;
        // The way it points, from the middle of the cross: each of ux and uy is -1, 0 or 1.
        // 十字の真ん中から見た向き（ux・uy はそれぞれ -1、0、1）。
        double ux = Math.Sign(Math.Round(r.Center.X - m.X)), uy = Math.Sign(Math.Round(r.Center.Y - m.Y));
        var at = new Point(m.X + ux * 18, m.Y + uy * 18);
        if (lit)
            g.DrawRectangle(ink.On, null, new RoundedRect(new Rect(at.X - 8, at.Y - 8, 16, 16), 2));
        const double s = 2.6;
        var arrow = new StreamGeometry();
        using (var x = arrow.Open()) {
            x.BeginFigure(new Point(at.X + ux * s, at.Y + uy * s), true);
            x.LineTo(new Point(at.X - ux * s + uy * s, at.Y - uy * s + ux * s));
            x.LineTo(new Point(at.X - ux * s - uy * s, at.Y - uy * s - ux * s));
            x.EndFigure(true);
        }
        g.DrawGeometry(lit ? ink.Mark : Paint.Solid(ink.Palette.Arrow), null, arrow);
    }
    /// <summary>スティック（倒した分だけ頭が動き、倒すと輪が、押し込むと頭が光る）。</summary>
    void DrawStick(DrawingContext g, Part p, Rect r, Inks ink) {
        bool tilted = p.Controls.Take(4).Any(pressed.Contains), pushed = p.Controls.Skip(4).Any(pressed.Contains);
        var ring = tilted ? Paint.Pen(Ui.Accent, 2.5) : Paint.Pen(ink.Palette.Line, 1.6);
        g.DrawEllipse(Paint.Solid(ink.Palette.Ring), ring, r);
        double dx = (p.Right ? axes.RX : axes.LX) * 8, dy = (p.Right ? axes.RY : axes.LY) * 8;
        var cap = new Point(r.Center.X + dx, r.Center.Y + dy);
        g.DrawEllipse(pushed ? ink.On : ink.Button, ink.Line, Circle(cap, 21.5));
        g.DrawEllipse(pushed ? null : Paint.Solid(ink.Palette.Deep), ink.Thin, Circle(cap, 15));
        Text(g, p.Label, cap, 7, true, ink.Mark);
    }
    void DrawTarget(DrawingContext g) {
        // The place asked for while learning: a thick orange ring around it.
        if (target is null || parts.FirstOrDefault(p => p.Pos == target) is not { } asked)
            return;
        var orange = Paint.Pen(Color.FromRgb(240, 120, 0), 3);
        var r = Paint.Of(asked.Area);
        if (asked.Shape is Shape.Trigger or Shape.Bumper)
            g.DrawGeometry(null, orange, Cap(asked).Shape);
        else if (asked.Shape is Shape.Round or Shape.Stick)
            g.DrawEllipse(null, orange, r.Inflate(5));
        else
            g.DrawRectangle(null, orange, new RoundedRect(r.Inflate(5), 6));
    }

    // The body, fitted to a picture of a common pad: a near-flat top edge, the corners rounding down
    // under the shoulder caps, the sides widening down into two grips, and a flat lower edge between
    // them. The left half, from the middle of the top edge round to the middle of the lower edge; the
    // right half is its mirror image.
    // 本体の輪郭（よくあるコントローラーの絵に合わせたもの）：ほぼ平らな上辺、肩ボタンの下で丸くなる角、
    // 下へ広がる左右のグリップ、その間の平らな下辺。上辺の中央から下辺の中央までの左半分で、右半分はその鏡像。
    static readonly Point Top = new(200, 37);
    static readonly (Point C1, Point C2, Point To)[] Half = [
        (new(181.1, 35.4), new(162.3, 37.1), new(143.5, 40)),
        (new(50.7, 51.2), new(51.7, 65.6), new(51.5, 66)),
        (new(31.5, 104.2), new(18.4, 205.7), new(18.5, 236)),
        (new(17.5, 278.8), new(33.4, 286.7), new(58.5, 286)),
        (new(76.3, 285.4), new(94.0, 232.5), new(106.5, 216)),
        (new(107.0, 215.4), new(118.5, 210.0), new(118.5, 210)),
        (new(147.7, 210.9), new(173.8, 210.8), new(200.0, 210))];
    static Point Mirror(Point p) => new(PadLayout.W - p.X, p.Y);
    /// <summary>3次ベジェ曲線の t の位置の点。</summary>
    static Point Bezier(Point p0, Point c1, Point c2, Point p3, double t) {
        double u = 1 - t;
        double w0 = u * u * u, w1 = 3 * u * u * t, w2 = 3 * u * t * t, w3 = t * t * t;
        return new(w0 * p0.X + w1 * c1.X + w2 * c2.X + w3 * p3.X, w0 * p0.Y + w1 * c1.Y + w2 * c2.Y + w3 * p3.Y);
    }
    /// <summary>左半分の輪郭の点（上辺の中央から、1 区間 40 点）。</summary>
    static readonly List<Point> LeftPoints = MakeLeftPoints();
    static List<Point> MakeLeftPoints() {
        var points = new List<Point> { Top };
        var from = Top;
        foreach (var (c1, c2, to) in Half) {
            for (int i = 1; i <= 40; i++)
                points.Add(Bezier(from, c1, c2, to, i / 40.0));
            from = to;
        }
        return points;
    }
    static readonly Geometry Shell = MakeShell();
    static Geometry MakeShell() {
        var shell = new StreamGeometry();
        using (var c = shell.Open()) {
            c.BeginFigure(Top, true);
            foreach (var (c1, c2, to) in Half)
                c.CubicBezierTo(c1, c2, to);
            for (int i = Half.Length - 1; i >= 0; i--)
                c.CubicBezierTo(Mirror(Half[i].C2), Mirror(Half[i].C1), Mirror(i > 0 ? Half[i - 1].To : Top));
            c.EndFigure(true);
        }
        return shell;
    }
    // The top of the body seen between the shoulder caps: a thin strip over the top edge.
    // 肩ボタンの間に見える本体の上面：上辺の上の細い帯。
    static readonly Geometry TopStrip = MakeTopStrip();
    static Geometry MakeTopStrip() {
        const double rise = 3.5;
        var leftEdge = LeftPoints.Where(p => p.X >= 130 && p.Y < 50);
        var rightEdge = LeftPoints.Where(p => p.X > 130 && p.X < 200 && p.Y < 50).Select(Mirror);
        var edge = leftEdge.Concat(rightEdge).OrderBy(p => p.X).ToList();
        var strip = new StreamGeometry();
        using (var c = strip.Open()) {
            c.BeginFigure(new(edge[0].X, edge[0].Y - rise), true);
            foreach (var p in edge.Skip(1))
                c.LineTo(new(p.X, p.Y - rise));
            foreach (var p in Enumerable.Reverse(edge))
                c.LineTo(p);
            c.EndFigure(true);
        }
        return strip;
    }
    // Where each grip starts: a seam from the side down to the corner of the lower edge.
    // グリップの境目：側面から下辺の角へ下りる線。
    static readonly Geometry Seams = MakeSeams();
    static Geometry MakeSeams() {
        var seams = new StreamGeometry();
        using (var c = seams.Open()) {
            Point a = new(36, 112), c1 = new(60, 146), c2 = new(88, 186), b = new(106, 213);
            c.BeginFigure(a, false);
            c.CubicBezierTo(c1, c2, b);
            c.EndFigure(false);
            c.BeginFigure(Mirror(a), false);
            c.CubicBezierTo(Mirror(c1), Mirror(c2), Mirror(b));
            c.EndFigure(false);
        }
        return seams;
    }
    // A shoulder cap: the outline over the top corner pushed out, thickest two-fifths of the way from
    // its inner end, thinning to nothing at both ends; the trigger is a taller one behind the bumper.
    // 肩ボタン：上の角の輪郭を外へ押し出した形。内側の端から 5 分の 2 のところがいちばん厚く、両端で細くなる。
    // トリガーはバンパーの奥にある、背の高いもの。
    static readonly Dictionary<(Shape, bool), (Geometry Shape, Point Label)> Caps = [];
    static (Geometry Shape, Point Label) Cap(Part p) {
        if (Caps.TryGetValue((p.Shape, p.Right), out var made))
            return made;
        bool trigger = p.Shape == Shape.Trigger;
        double thick = trigger ? 19 : 10, from = trigger ? 70 : 54, to = trigger ? 138 : 144;
        var edge = LeftPoints.Take(90).Where(q => q.X >= from && q.X <= to && q.Y < 66).ToList();
        // The point i of the edge moved by distance across the edge (outwards when positive).
        // 輪郭の i 番目の点を、輪郭に直角に distance だけ動かした点（正なら外へ）。
        Point Push(int i, double distance) {
            var a = edge[Math.Max(i - 1, 0)];
            var b = edge[Math.Min(i + 1, edge.Count - 1)];
            double tx = b.X - a.X, ty = b.Y - a.Y, n = Math.Max(1e-9, Math.Sqrt(tx * tx + ty * ty));
            return new(edge[i].X - ty / n * distance, edge[i].Y + tx / n * distance);
        }
        double Depth(int i) {
            double t = i / (double)(edge.Count - 1), u = t < 0.4 ? t / 0.4 : 1 + (t - 0.4) / 0.6;
            return thick * Math.Pow(Math.Max(0, Math.Sin(Math.PI * u / 2)), 0.55);
        }
        var outer = Enumerable.Range(0, edge.Count).Select(i => Push(i, Depth(i)));
        var inner = Enumerable.Range(0, edge.Count).Reverse().Select(i => Push(i, -1));
        var outline = outer.Concat(inner).ToList();
        int peak = (int)(edge.Count * 0.4);
        var label = Push(peak, Depth(peak) * (trigger ? 0.8 : 0.55));
        if (p.Right) {
            outline = outline.Select(Mirror).ToList();
            label = Mirror(label);
        }
        var shape = new StreamGeometry();
        using (var c = shape.Open()) {
            c.BeginFigure(outline[0], true);
            foreach (var q in outline.Skip(1))
                c.LineTo(q);
            c.EndFigure(true);
        }
        return Caps[(p.Shape, p.Right)] = (shape, label);
    }
    /// <summary>コントロールの点 p にある、操作のある部品（なければ null）。</summary>
    Part? At(Point p) {
        var at = new Point((p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
        // The caps by their shape (the bumper over the trigger), the rest by their area.
        var byArea = parts.LastOrDefault(x =>
            x.Controls.Length > 0
            && x.Shape is not (Shape.Trigger or Shape.Bumper)
            && Paint.Of(x.Area).Inflate(3).Contains(at));
        return byArea ?? parts
            .Where(x => x.Controls.Length > 0 && x.Shape is Shape.Trigger or Shape.Bumper)
            .OrderBy(x => x.Shape == Shape.Trigger)
            .FirstOrDefault(x => Cap(x).Shape.FillContains(at));
    }
    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        var p = At(e.GetPosition(this));
        Cursor = p is null ? null : new Cursor(StandardCursorType.Hand);
        string? text = p is null ? null : string.Join("\n", p.Controls
            .Where(c => c.Length > 0)
            .Select(c => $"{GamePad.ControlName(c)} → {BindingOf?.Invoke(c) ?? L.T("なし", "none")}"));
        if (text != tipText) {
            tipText = text;
            ToolTip.SetTip(this, text);
        }
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (At(e.GetPosition(this)) is { } p)
            ControlClicked?.Invoke(p.Controls[0]);
    }
}

/// <summary>「コントローラー」ウィンドウ：使うコントローラー、プリセット、ボタンごとの本体のキー。</summary>
internal sealed class PadWindow : AppWindow
{
    /// <summary>「適用」で呼ぶ処理（false を返すとウィンドウを閉じない）。</summary>
    internal Func<PadConfig, Task<bool>>? Apply;
    readonly PadConfig config;
    List<PadDevice> devices = [];
    /// <summary>絵と表に出しているコントローラー（つながっていなければ null）。</summary>
    PadDevice? shown;
    readonly CheckBox enabled = new() { Content = L.T("コントローラーを使う", "Use a controller") };
    readonly ComboBox device = new() { Width = 330 }, preset = new() { Width = 250 };
    readonly TextBlock deviceNote = Ui.Note("", 580);
    readonly TextBlock pressedLine = new() { MinHeight = 24, TextWrapping = TextWrapping.Wrap };
    readonly PadPicture picture = new();
    readonly StackPanel rows = new() { Spacing = 2 };
    /// <summary>操作ごとの表の行と、その行の2つの選択。</summary>
    readonly Dictionary<string, (Border Row, ComboBox Modifier, ComboBox Key)> bindingRows = [];
    readonly ScrollViewer listScroll = new();
    readonly PadAxes axes = new();
    readonly HashSet<string> pressed = [], pressedBefore = [];
    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Button learn, skip, stopLearn;
    /// <summary>位置合わせで覚えた、場所ごとのボタンの番号（位置合わせ中でなければ null）。</summary>
    Dictionary<string, int>? learning;
    int learnStep;
    bool filling, scanning, testOnly;
    sealed record Item(string Value, string Text)
    {
        public override string ToString() => Text;
    }
    /// <summary>キーの一覧：割り当てない、と本体のキーすべて。</summary>
    static readonly Item[] KeyItems = [
        new("", L.T("（なし）", "(none)")),
        .. Keyboard.Matrix.SelectMany(r => r).Where(k => k.Length > 0).Select(k => new Item(k, KeyLabel(k)))
    ];
    static readonly Item[] Modifiers = [new("", ""), new("SHIFT", "SHIFT +"), new("CTRL", "CTRL +")];
    /// <summary>一覧に出すキーの名前（矢印は記号に）。</summary>
    static string KeyLabel(string key) => key switch {
        "UP" => "↑",
        "DOWN" => "↓",
        "LEFT" => "←",
        "RIGHT" => "→",
        "ON/BRK" => "ON (BREAK)",
        _ => key
    };
    internal PadWindow(PadConfig current) : base(L.T("コントローラー", "Controller"), 680, 860) {
        config = current.Copy();
        MinWidth = 600;
        MinHeight = 520;
        learn = Ui.Button(L.T("ボタンの位置合わせ...", "Match button places..."), StartLearn);
        skip = Ui.Button(L.T("とばす", "Skip"), () => {
            if (learning is null)
                return;
            learnStep++;
            ShowLearn();
        });
        stopLearn = Ui.Button(L.T("やめる", "Stop"), () => EndLearn(false));
        learn.IsVisible = skip.IsVisible = stopLearn.IsVisible = false;
        var top = ControllerCard();
        top.Margin = new Thickness(0, 0, 0, 10);
        listScroll.Content = new StackPanel {
            Spacing = 10,
            Children = { PresetsCard(), ButtonsCard() }
        };
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.AddRange([top, listScroll]);
        enabled.IsChecked = config.Enabled;
        var ok = Ui.Button(L.T("適用", "Apply"), async () => {
            EndLearn(true);
            config.Enabled = enabled.IsChecked == true;
            if (Apply is null || await Apply(config.Copy()))
                Close();
        }, true);
        Fill(body, Ui.Footer(enabled, ok, Ui.Button(L.T("閉じる", "Close"), Close)));
        picture.BindingOf = id => config.Current.Map.GetValueOrDefault(id);
        picture.ControlClicked += Choose;
        device.SelectionChanged += (_, _) => {
            if (filling)
                return;
            config.Device = device.SelectedItem is Item item ? item.Value : "";
            ShowDevice();
        };
        preset.SelectionChanged += (_, _) => {
            if (filling || preset.SelectedItem is not Item item)
                return;
            config.Active = item.Value;
            ShowBindings();
        };
        pollTimer.Tick += (_, _) => Poll();
        searchTimer.Tick += (_, _) => {
            if (shown is null)
                _ = Rescan();
        };
        Opened += (_, _) => {
            FillPresets();
            _ = Rescan();
            pollTimer.Start();
            searchTimer.Start();
        };
        Closed += (_, _) => {
            pollTimer.Stop();
            searchTimer.Stop();
        };
    }
    /// <summary>上の面：使うコントローラー、絵、押しているボタン、位置合わせ、説明。</summary>
    Border ControllerCard() => Ui.CardOf(L.T("コントローラーと動作の確認", "Controller and test"), Ui.Stack(
        Ui.Row(Ui.Label(L.T("使うもの", "Use"), 90), device, Ui.Button(L.T("再検索", "Search again"), () => _ = Rescan())),
        picture,
        pressedLine,
        Ui.Row(learn, skip, stopLearn),
        deviceNote));
    /// <summary>「プリセット」の面：使うプリセットと、追加・名前の変更・削除。</summary>
    Border PresetsCard() {
        var buttons = Ui.Row(
            Ui.Button(L.T("追加...", "Add..."), async () => await AddPreset()),
            Ui.Button(L.T("名前の変更...", "Rename..."), async () => await RenamePreset()),
            Ui.Button(L.T("削除", "Delete"), async () => await DeletePreset()));
        buttons.Margin = new Thickness(138, 0, 0, 0);
        return Ui.CardOf(L.T("プリセット", "Presets"), Ui.Stack(
            Ui.Row(Ui.Label(L.T("使うプリセット", "Preset in use"), 130), preset),
            buttons,
            Ui.Note(
                L.T(
                    "「追加」は今のプリセットを写して新しく作ります。割り当ての変更は、表示中のプリセットに入ります。",
                    "Add copies the preset shown into a new one. Changes to the buttons go into the preset shown."),
                580)));
    }
    /// <summary>「ボタンの割り当て」の面。</summary>
    Border ButtonsCard() => Ui.CardOf(L.T("ボタンの割り当て", "Buttons"), Ui.Stack(
        Ui.Note(
            L.T(
                "コントローラーのボタンを押すと、その行が光ります。押している間、本体のキーを押したままにします。",
                "Press a button on the controller and its row lights. The machine's key is held while the button is."),
            580),
        rows));
    async Task AddPreset() {
        string title = L.T("プリセットの追加", "Add a preset");
        if (await AskName(title, config.Current.Name + L.T(" のコピー", " copy")) is not string name)
            return;
        config.Presets.Add(config.Current.Copy(name));
        config.Active = name;
        FillPresets();
    }
    async Task RenamePreset() {
        var p = config.Current;
        if (await AskName(L.T("プリセットの名前の変更", "Rename the preset"), p.Name, p.Name) is not string name)
            return;
        p.Name = name;
        config.Active = name;
        FillPresets();
    }
    async Task DeletePreset() {
        if (config.Presets.Count <= 1) {
            await Ask.Message(this, L.T("最後のプリセットは削除できません。", "The last preset cannot be deleted."), Title!);
            return;
        }
        var p = config.Current;
        if (!await Ask.YesNo(this, L.T($"プリセット「{p.Name}」を削除しますか？", $"Delete the preset \"{p.Name}\"?"), Title!))
            return;
        config.Presets.Remove(p);
        config.Active = config.Presets[0].Name;
        FillPresets();
    }
    /// <summary>プリセットの名前を聞く（ほかのプリセットと同じ名前なら聞き直す。own は今の名前）。</summary>
    async Task<string?> AskName(string title, string suggestion, string? own = null) {
        while (await Ask.Name(this, title, suggestion) is string name) {
            if (name == own || !config.Presets.Any(p => p.Name == name))
                return name;
            await Ask.Message(this, L.T("同じ名前のプリセットがあります。", "A preset of that name exists."), title);
        }
        return null;
    }
    async Task Rescan() {
        if (scanning || testOnly)
            return;
        scanning = true;
        List<PadDevice> found;
        try {
            found = await Task.Run(GamePad.Scan);
        } catch (Exception) {
            found = [];
        }
        scanning = false;
        // A test showing a made-up pad keeps it (TestShow). 試験が作り物のコントローラーを見せているときは、それのまま。
        if (testOnly)
            return;
        devices = found;
        filling = true;
        var items = new List<Item> { new("", L.T("自動（最初に見つかったもの）", "Automatic (the first one found)")) };
        items.AddRange(devices.Select(d => new Item(d.Id, d.Name)));
        if (config.Device.Length > 0 && !devices.Any(d => d.Id == config.Device))
            items.Add(new(config.Device, L.T($"（つながっていない）{config.Device}", $"(not connected) {config.Device}")));
        device.ItemsSource = items;
        device.SelectedIndex = Math.Max(0, items.FindIndex(i => i.Value == config.Device));
        filling = false;
        ShowDevice();
    }
    void ShowDevice() {
        var picked = GamePad.Pick(devices, config.Device);
        bool numbered = picked?.Kind == PadKind.DirectInput;
        string text = picked is not null ? L.T($"接続中: {picked.Name}", $"Connected: {picked.Name}")
            : devices.Count == 0 ? L.T(
                "コントローラーが見つかりません。つなぐと自動で見つけます。絵と一覧は Xbox 系の並びです。",
                "No controller found; one plugged in is found by itself. The picture and list show the Xbox layout.")
            : L.T(
                "選んだコントローラーはつながっていません。絵と一覧は Xbox 系の並びです。",
                "The chosen controller is not connected. The picture and list show the Xbox layout.");
        if (numbered)
            text += L.T(
                "　番号の位置が実物と違うときは「ボタンの位置合わせ」で合わせられます。",
                "  If the numbers sit elsewhere on the pad, match them with Match button places.");
        deviceNote.Text = text;
        if (learning is not null && (shown?.Id != picked?.Id || !numbered))
            EndLearn(false);
        learn.IsVisible = numbered && learning is null;
        picture.SetDevice(picked, picked is not null, numbered ? config.LayoutFor(picked) : null);
        shown = picked;
        var controls = GamePad.Controls(picked);
        if (!controls.SequenceEqual(bindingRows.Keys))
            BuildRows(controls);
    }
    void BuildRows(string[] controls) {
        rows.Children.Clear();
        bindingRows.Clear();
        foreach (string id in controls) {
            var modifier = new ComboBox { ItemsSource = Modifiers, Width = 110 };
            var key = new ComboBox { ItemsSource = KeyItems, Width = 170, MaxDropDownHeight = 420 };
            void Changed() {
                if (!filling)
                    Set(id, (modifier.SelectedItem as Item)?.Value ?? "", (key.SelectedItem as Item)?.Value ?? "");
            }
            modifier.SelectionChanged += (_, _) => Changed();
            key.SelectionChanged += (_, _) => Changed();
            var row = new Border {
                Padding = new Thickness(8, 2),
                CornerRadius = new CornerRadius(4),
                Child = Ui.Row(Ui.Label(GamePad.ControlName(id), 220), modifier, key)
            };
            bindingRows[id] = (row, modifier, key);
            rows.Children.Add(row);
        }
        ShowBindings();
    }
    /// <summary>割り当ての文字を、同時に押すキー（SHIFT・CTRL・なし）と本体のキーに分ける。</summary>
    static (string Modifier, string Key) Split(string binding) {
        if (binding.StartsWith("SHIFT+", StringComparison.Ordinal) && binding.Length > 6)
            return ("SHIFT", binding[6..]);
        if (binding.StartsWith("CTRL+", StringComparison.Ordinal) && binding.Length > 5)
            return ("CTRL", binding[5..]);
        return ("", binding);
    }
    void ShowBindings() {
        filling = true;
        foreach (var (id, row) in bindingRows) {
            var (modifier, key) = Split(config.Current.Map.GetValueOrDefault(id) ?? "");
            row.Modifier.SelectedItem = Modifiers.First(i => i.Value == modifier);
            row.Key.SelectedItem = KeyItems.FirstOrDefault(i => i.Value == key) ?? KeyItems[0];
        }
        filling = false;
    }
    void Set(string id, string modifier, string key) {
        var map = config.Current.Map;
        if (key.Length == 0)
            map.Remove(id);
        else
            map[id] = PadConfig.Binding(modifier, key);
    }
    void Choose(string id) {
        if (bindingRows.TryGetValue(id, out var row)) {
            row.Row.BringIntoView();
            row.Key.Focus();
        }
    }
    void FillPresets() {
        filling = true;
        var items = config.Presets.Select(p => new Item(p.Name, p.Name)).ToArray();
        preset.ItemsSource = items;
        preset.SelectedIndex = Math.Max(0, config.Presets.IndexOf(config.Current));
        filling = false;
        ShowBindings();
    }
    void Poll() {
        pressedBefore.Clear();
        pressedBefore.UnionWith(pressed);
        if (shown is null || !GamePad.Read(shown, pressed, axes)) {
            pressed.Clear();
            axes.Clear();
            if (shown is not null) {
                shown = null;
                _ = Rescan();
            }
        }
        picture.SetState(pressed, axes);
        if (learning is not null) {
            // Learning: the first numbered button newly pressed belongs to the place asked for.
            var newlyPressed = pressed.Except(pressedBefore);
            if (newlyPressed.FirstOrDefault(c => c.StartsWith("Button", StringComparison.Ordinal)) is string hit)
                Learn(int.Parse(hit[6..], CultureInfo.InvariantCulture));
            return;
        }
        if (pressed.SetEquals(pressedBefore) && pressedLine.Text is { Length: > 0 })
            return;
        Highlight();
        if (pressed.Except(pressedBefore).FirstOrDefault(bindingRows.ContainsKey) is string fresh)
            bindingRows[fresh].Row.BringIntoView();
    }
    /// <summary>押しているボタンを下の行に書き、その表の行を光らせる。</summary>
    void Highlight() {
        var order = GamePad.Controls(shown);
        int Place(string control) {
            int i = Array.IndexOf(order, control);
            return i < 0 ? int.MaxValue : i;
        }
        var now = pressed
            .OrderBy(Place)
            .Select(c => $"{GamePad.ControlName(c)} → {config.Current.Map.GetValueOrDefault(c) ?? L.T("なし", "none")}")
            .ToArray();
        pressedLine.Text = now.Length == 0
            ? L.T("押しているボタン: なし", "Pressed: nothing")
            : L.T("押しているボタン: ", "Pressed: ") + string.Join(L.T("、", ", "), now);
        pressedLine.Foreground = Paint.Solid(now.Length == 0 ? Ui.SubText : Ui.Accent);
        foreach (var (id, row) in bindingRows)
            row.Row.Background = pressed.Contains(id)
                ? Paint.Solid(Color.FromArgb(60, Ui.Accent.R, Ui.Accent.G, Ui.Accent.B))
                : Brushes.Transparent;
    }
    // For the tests: a made-up pad shown as if plugged in (no scanning or reading after it), its
    // buttons pressed, the table.
    // 試験用：作り物のコントローラーをつながっているものとして見せ（そのあとは探さず読まない）、ボタンを押し、表を読む。
    /// <summary>テスト用：d をつながっているコントローラーとして見せる（null なら見つからないとき）。</summary>
    internal void TestShow(PadDevice? d) {
        pollTimer.Stop();
        searchTimer.Stop();
        testOnly = true;
        learning = null;
        devices = d is null ? [] : [d];
        config.Device = "";
        shown = null;
        ShowDevice();
    }
    internal string[] TestRows => [.. bindingRows.Keys];
    internal PadConfig TestConfig => config;
    internal PadPicture TestView => picture;
    internal string TestPressedLine => pressedLine.Text ?? "";
    internal bool TestLearning => learning is not null;
    /// <summary>テスト用：ids を押して、axes に倒している（ほかは離している）。</summary>
    internal void TestPress(PadAxes a, params string[] ids) {
        a.CopyTo(axes);
        pressed.Clear();
        pressed.UnionWith(ids);
        picture.SetState(pressed, axes);
        Highlight();
    }
    internal void TestPress(params string[] ids) => TestPress(new PadAxes(), ids);
    /// <summary>テスト用：その操作の行が光っているか。</summary>
    internal bool TestLit(string id) => bindingRows[id].Row.Background is ISolidColorBrush { Color.A: > 0 };
    /// <summary>テスト用：その操作の行で、同時に押すキーと本体のキーを選ぶ。</summary>
    internal void TestSet(string id, string modifier, string key) {
        var row = bindingRows[id];
        row.Modifier.SelectedItem = Modifiers.First(i => i.Value == modifier);
        row.Key.SelectedItem = KeyItems.First(i => i.Value == key);
    }
    /// <summary>テスト用：位置合わせで、聞かれた順にボタンを押す（0 は「とばす」）。</summary>
    internal void TestLearn(params int[] presses) {
        StartLearn();
        foreach (int b in presses) {
            if (b > 0)
                Learn(b);
            else {
                learnStep++;
                ShowLearn();
            }
        }
    }
    void StartLearn() {
        if (shown is not { Kind: PadKind.DirectInput })
            return;
        learning = [];
        learnStep = 0;
        learn.IsVisible = false;
        skip.IsVisible = stopLearn.IsVisible = true;
        ShowLearn();
    }
    /// <summary>次に聞く場所を絵と下の行に出す（聞き終えたら位置合わせを終える）。</summary>
    void ShowLearn() {
        if (learning is null)
            return;
        if (learnStep >= PadLayout.Positions.Length) {
            EndLearn(true);
            return;
        }
        string pos = PadLayout.Positions[learnStep];
        picture.SetTarget(pos, learning);
        pressedLine.Foreground = Paint.Solid(Color.FromRgb(200, 100, 0));
        pressedLine.Text = L.T(
            $"位置合わせ {learnStep + 1}/{PadLayout.Positions.Length}: 「{PadLayout.PositionName(pos)}」のボタンを押してください（ないときは「とばす」）",
            $"Matching {learnStep + 1}/{PadLayout.Positions.Length}: press the button at the {PadLayout.PositionName(pos)} (or Skip)");
    }
    /// <summary>聞いている場所を button の番号にする（ほかの場所にあった同じ番号は外す）。</summary>
    void Learn(int button) {
        if (learning is null)
            return;
        foreach (var key in learning.Where(x => x.Value == button).Select(x => x.Key).ToList())
            learning.Remove(key);
        learning[PadLayout.Positions[learnStep]] = button;
        learnStep++;
        ShowLearn();
    }
    void EndLearn(bool keep) {
        if (learning is null)
            return;
        if (keep && PadConfig.LayoutKey(shown) is string key)
            config.Layouts[key] = learning;
        learning = null;
        skip.IsVisible = stopLearn.IsVisible = false;
        bool numbered = shown?.Kind == PadKind.DirectInput;
        learn.IsVisible = numbered;
        picture.SetDevice(shown, shown is not null, numbered ? config.LayoutFor(shown) : null);
        Highlight();
        if (keep)
            pressedLine.Text = L.T("位置合わせが終わりました（「適用」で保存します）。", "Places matched (Apply keeps them).");
    }
}
