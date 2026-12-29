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
    /// <summary>
    /// 描く部品（<see cref="PadLayout.Parts"/> が作る。描く順）。
    /// </summary>
    readonly List<Part> parts = [];
    /// <summary>
    /// 絵にするコントローラー（null なら Xbox 系の並び）。
    /// </summary>
    PadDevice? device;
    /// <summary>
    /// つながっているか（<c>false</c> なら絵を薄くして「つながっていません」と書く）。
    /// </summary>
    bool live;
    /// <summary>
    /// 押されている操作の名前（光らせる）。
    /// </summary>
    readonly HashSet<string> pressed = [];
    /// <summary>
    /// スティックの倒し具合とトリガーの引き具合。
    /// </summary>
    readonly PadAxes axes = new();
    /// <summary>
    /// DirectInput のボタンの位置（位置の名前からボタンの番号への表）。
    /// </summary>
    Dictionary<string, int> layout = PadConfig.StandardLayout();
    /// <summary>位置合わせで利用者に聞いている場所（なければ null）と、出しているヒントの文字。</summary>
    string? target, tipText;
    /// <summary>絵の座標からコントロールの座標への拡大率とずれ（Render で決める）。</summary>
    double scale = 1;
    /// <summary>
    /// 絵の座標の原点に当たる、コントロールの座標の点（<see cref="scale"/> と一緒に Render で決める）。
    /// </summary>
    Point origin;
    /// <summary>操作の割り当て（マウスを重ねたときに出す。なければ null）。</summary>
    /// <remarks>
    /// 操作の名前を受け取り、本体のキーの割り当て（"SHIFT+A" など。なければ null）を返す。
    /// </remarks>
    internal Func<string, string?>? BindingOf;
    /// <summary>
    /// 操作のある部品をクリックしたときに、その部品の最初の操作の名前を知らせる（設定ウィンドウは表のその行へ動く）。
    /// </summary>
    internal event Action<string>? ControlClicked;
    /// <summary>
    /// 絵を作る（高さ 300、Xbox 系の並び、つながっていない状態）。
    /// </summary>
    internal PadPicture() {
        Height = 300;
        Build();
    }
    /// <summary>
    /// 絵にするコントローラーを替える。押している操作と軸の量、位置合わせの印は消す。
    /// </summary>
    /// <param name="d">コントローラー（null なら Xbox 系の並び）。</param>
    /// <param name="connected">つながっているか（<c>false</c> なら薄く描く）。</param>
    /// <param name="buttons">DirectInput のボタンの位置（null ならよくある並び <see cref="PadConfig.StandardLayout"/>）。</param>
    internal void SetDevice(PadDevice? d, bool connected, Dictionary<string, int>? buttons = null) {
        device = d;
        live = connected;
        layout = buttons ?? PadConfig.StandardLayout();
        target = null;
        pressed.Clear();
        axes.Clear();
        Build();
    }
    /// <summary>
    /// 位置合わせで聞いている場所を、太いオレンジの輪で示す。
    /// </summary>
    /// <param name="pos">聞いている位置の名前（<see cref="PadLayout.Positions"/>。null なら位置合わせをやめた絵）。</param>
    /// <param name="buttons">ここまでに覚えたボタンの位置。</param>
    internal void SetTarget(string? pos, Dictionary<string, int> buttons) {
        target = pos;
        layout = buttons;
        Build();
    }
    /// <summary>
    /// 押している操作と軸の量を写し、変わっていれば描き直す。
    /// </summary>
    /// <remarks>
    /// 設定ウィンドウが 16 ミリ秒ごとに呼ぶ。軸の量は差が小さければ（<see cref="PadAxes.Same"/>）同じとみなす。
    /// </remarks>
    /// <param name="now">押している操作の名前（写すので、あとで変えてもよい）。</param>
    /// <param name="a">スティックとトリガーの量（写す）。</param>
    internal void SetState(HashSet<string> now, PadAxes a) {
        if (pressed.SetEquals(now) && axes.Same(a))
            return;
        pressed.Clear();
        pressed.UnionWith(now);
        a.CopyTo(axes);
        InvalidateVisual();
    }
    /// <summary>テスト用：絵に描いた操作（ボタン・軸）。</summary>
    internal IEnumerable<string> TestDrawn => parts.SelectMany(p => p.Controls).Where(c => c.Length > 0);
    /// <summary>
    /// テスト用：位置 pos の部品に書いた文字。
    /// </summary>
    /// <param name="pos">位置の名前（<see cref="PadLayout.Positions"/>）。</param>
    /// <returns>その文字。その位置の部品がなければ null。</returns>
    internal string? TestLabelAt(string pos) => parts.FirstOrDefault(p => p.Pos == pos)?.Label;
    /// <summary>
    /// 今のコントローラー、ボタンの位置、位置合わせ中かどうかに合わせて部品を作り直し、描き直す。
    /// </summary>
    void Build() {
        parts.Clear();
        parts.AddRange(PadLayout.Parts(device, layout, target is not null));
        InvalidateVisual();
    }
    /// <summary>
    /// 円に外接する四角。
    /// </summary>
    /// <param name="c">中心。</param>
    /// <param name="r">半径。</param>
    /// <returns>四角。</returns>
    static Rect Circle(Point c, double r) => new(c.X - r, c.Y - r, r * 2, r * 2);
    /// <summary>
    /// 文字を、at を中心にして描く（空なら何もしない）。
    /// </summary>
    /// <param name="g">描く先。</param>
    /// <param name="text">文字。</param>
    /// <param name="at">文字の中心。</param>
    /// <param name="size">文字の大きさ（ポイント）。</param>
    /// <param name="bold"><c>true</c> なら太字。</param>
    /// <param name="ink">文字の色のブラシ。</param>
    static void Text(DrawingContext g, string text, Point at, double size, bool bold, IBrush ink) {
        if (text.Length == 0)
            return;
        var typeface = new Typeface(Paint.Ui, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, ink);
        g.DrawText(f, new Point(at.X - f.Width / 2, at.Y - f.Height / 2));
    }
    /// <summary>
    /// 絵をコントロールの大きさに合わせて真ん中に描く。つながっていなければ薄くして「つながっていません」と書く。
    /// </summary>
    /// <remarks>
    /// ここで決めた拡大率とずれを、マウスの位置から部品を探すのに使う（<see cref="At"/>）。
    /// </remarks>
    /// <param name="g">描く先。</param>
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
    /// <summary>
    /// コントローラーの絵の色の組。
    /// </summary>
    /// <param name="Body">本体。</param>
    /// <param name="Line">輪郭と線。</param>
    /// <param name="Button">ボタン（バンパーも）。</param>
    /// <param name="Back">奥の肩ボタン（トリガー）。</param>
    /// <param name="Ring">スティックの台と、肩ボタンの間に見える本体の上面。</param>
    /// <param name="Mark">ボタンの文字。</param>
    /// <param name="Seam">グリップの境目の線。</param>
    /// <param name="Deep">スティックの頭の内側の円（押し込んでいないとき）。</param>
    /// <param name="Arrow">十字キーの矢印。</param>
    sealed record Palette(
        Color Body, Color Line, Color Button, Color Back, Color Ring, Color Mark, Color Seam, Color Deep, Color Arrow);
    /// <summary>
    /// ライトテーマの色。
    /// </summary>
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
    /// <summary>
    /// ダークテーマの色。
    /// </summary>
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
    /// <param name="Palette">テーマの色の組。</param>
    /// <param name="On">押している所のブラシ（強調の色）。</param>
    /// <param name="Button">ボタンのブラシ。</param>
    /// <param name="Mark">ボタンの文字のブラシ。</param>
    /// <param name="Line">ボタンの輪郭のペン（太さ 1.2）。</param>
    /// <param name="Thin">細い輪郭のペン（太さ 0.8）。</param>
    readonly record struct Inks(Palette Palette, IBrush On, IBrush Button, IBrush Mark, IPen Line, IPen Thin);

    /// <summary>
    /// 部品の操作のどれかが押されているか。
    /// </summary>
    /// <param name="p">部品。</param>
    /// <returns>押されていれば <c>true</c>。</returns>
    bool Lit(Part p) => p.Controls.Any(pressed.Contains);
    /// <summary>
    /// 絵の座標でコントローラー全体を描く：肩ボタン、本体、各部品、位置合わせの印の順。
    /// </summary>
    /// <param name="g">描く先（絵の座標に変換してあるもの）。</param>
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
    /// <param name="g">描く先。</param>
    /// <param name="p">肩ボタンの部品（Trigger か Bumper）。</param>
    /// <param name="ink">この描画の色。</param>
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
    /// <param name="g">描く先。</param>
    /// <param name="p">ボタンの部品。</param>
    /// <param name="r">ボタンの場所（絵の座標）。幅 24 以上なら大きなボタンの文字にする。</param>
    /// <param name="lit">押されているか（強調の色で塗る）。</param>
    /// <param name="ink">この描画の色。</param>
    static void DrawRound(DrawingContext g, Part p, Rect r, bool lit, Inks ink) {
        bool face = r.Width >= 24;
        g.DrawEllipse(lit ? ink.On : ink.Button, ink.Line, r);
        Text(g, p.Label, r.Center, RoundLabelSize(p.Label, face), true, ink.Mark);
        if (p.Caption.Length > 0)
            Text(g, p.Caption, new Point(r.Center.X, r.Bottom + 6), 5.5, false, Paint.Solid(ink.Palette.Line));
    }
    /// <summary>丸いボタンの文字の大きさ（大きなボタン、2文字以上、− と +、そのほか）。</summary>
    /// <param name="label">ボタンの文字。</param>
    /// <param name="face">大きなボタン（幅 24 以上）か。</param>
    /// <returns>文字の大きさ（12、6.5、10、7 のどれか）。</returns>
    static double RoundLabelSize(string label, bool face) =>
        face ? 12 : label.Length > 1 ? 6.5 : label is "−" or "+" ? 10 : 7;
    /// <summary>十字キーの台。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="r">十字キー全体の場所（絵の座標）。</param>
    /// <param name="ink">この描画の色。</param>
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
    /// <remarks>
    /// 向きはその方向の部品の中心を含む十字キーの台（なければ部品そのもの）の中心から見て決める。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="r">その方向の部品の場所（絵の座標）。</param>
    /// <param name="lit">押されているか。</param>
    /// <param name="ink">この描画の色。</param>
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
    /// <remarks>
    /// 部品の操作の最初の4つを倒す向き、5つ目からを押し込みとみなす。頭は最大 8 動く。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="p">スティックの部品（<see cref="Part.Right"/> なら右スティック）。</param>
    /// <param name="r">台の場所（絵の座標）。</param>
    /// <param name="ink">この描画の色。</param>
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
    /// <summary>
    /// 位置合わせで聞いている部品を、太いオレンジの線で囲む（聞いていなければ何もしない）。
    /// </summary>
    /// <param name="g">描く先。</param>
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
    /// <summary>
    /// 上辺の中央（輪郭の始まり。絵の座標）。
    /// </summary>
    static readonly Point Top = new(200, 37);
    /// <summary>
    /// 左半分の輪郭の3次ベジェ曲線（2つの制御点と終点。前の終点、最初は <see cref="Top"/> から続ける）。
    /// </summary>
    static readonly (Point C1, Point C2, Point To)[] Half = [
        (new(181.1, 35.4), new(162.3, 37.1), new(143.5, 40)),
        (new(50.7, 51.2), new(51.7, 65.6), new(51.5, 66)),
        (new(31.5, 104.2), new(18.4, 205.7), new(18.5, 236)),
        (new(17.5, 278.8), new(33.4, 286.7), new(58.5, 286)),
        (new(76.3, 285.4), new(94.0, 232.5), new(106.5, 216)),
        (new(107.0, 215.4), new(118.5, 210.0), new(118.5, 210)),
        (new(147.7, 210.9), new(173.8, 210.8), new(200.0, 210))];
    /// <summary>
    /// 点を左右に折り返す（絵の中央 x=200 を軸に）。
    /// </summary>
    /// <param name="p">絵の座標の点。</param>
    /// <returns>折り返した点。</returns>
    static Point Mirror(Point p) => new(PadLayout.W - p.X, p.Y);
    /// <summary>3次ベジェ曲線の t の位置の点。</summary>
    /// <param name="p0">始点。</param>
    /// <param name="c1">1つ目の制御点。</param>
    /// <param name="c2">2つ目の制御点。</param>
    /// <param name="p3">終点。</param>
    /// <param name="t">曲線の上の位置（0 で始点、1 で終点）。</param>
    /// <returns>その点。</returns>
    static Point Bezier(Point p0, Point c1, Point c2, Point p3, double t) {
        double u = 1 - t;
        double w0 = u * u * u, w1 = 3 * u * u * t, w2 = 3 * u * t * t, w3 = t * t * t;
        return new(w0 * p0.X + w1 * c1.X + w2 * c2.X + w3 * p3.X, w0 * p0.Y + w1 * c1.Y + w2 * c2.Y + w3 * p3.Y);
    }
    /// <summary>左半分の輪郭の点（上辺の中央から、1 区間 40 点）。</summary>
    static readonly List<Point> LeftPoints = MakeLeftPoints();
    /// <summary>
    /// <see cref="LeftPoints"/> を作る：<see cref="Half"/> の曲線を、それぞれ 40 点に分ける。
    /// </summary>
    /// <returns><see cref="Top"/> から始まる点の並び。</returns>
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
    /// <summary>
    /// 本体の輪郭（閉じた形。左半分と、その鏡像の右半分）。
    /// </summary>
    static readonly Geometry Shell = MakeShell();
    /// <summary>
    /// <see cref="Shell"/> を作る：<see cref="Half"/> の曲線で左半分を下辺の中央まで描き、鏡像でたどって上辺の中央へ戻る。
    /// </summary>
    /// <returns>本体の輪郭。</returns>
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
    /// <summary>
    /// 肩ボタンの間に見える本体の上面（<see cref="Palette.Ring"/> の色で塗る）。
    /// </summary>
    static readonly Geometry TopStrip = MakeTopStrip();
    /// <summary>
    /// <see cref="TopStrip"/> を作る：上辺の x=130〜270 の輪郭と、それを 3.5 上げた線で囲む。
    /// </summary>
    /// <returns>上面の帯。</returns>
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
    /// <summary>
    /// 左右のグリップの境目の線。
    /// </summary>
    static readonly Geometry Seams = MakeSeams();
    /// <summary>
    /// <see cref="Seams"/> を作る：左の境目の曲線と、その鏡像（開いた線）。
    /// </summary>
    /// <returns>左右の境目の線。</returns>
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
    /// <summary>
    /// 作った肩ボタンの形と文字の位置（種類と、右側かどうかの組ごと。<see cref="Cap"/> が初めて使うときに作って入れる）。
    /// </summary>
    static readonly Dictionary<(Shape, bool), (Geometry Shape, Point Label)> Caps = [];
    /// <summary>
    /// 肩ボタンの形と、文字を置く点を返す（作ったものは <see cref="Caps"/> に取っておく）。
    /// </summary>
    /// <remarks>
    /// 左半分の輪郭の上の角（トリガーは x=70〜138、バンパーは x=54〜144）を、トリガーは 19、バンパーは 10 まで外へ押し出す。
    /// 右側のものは左の形の鏡像。UI のスレッドだけから呼ぶ（作った形を取っておく表にはロックをかけない）。
    /// </remarks>
    /// <param name="p">肩ボタンの部品（<see cref="Shape.Trigger"/> か <see cref="Shape.Bumper"/>）。</param>
    /// <returns>形（絵の座標）と、文字の中心の点。</returns>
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
        // 輪郭の i 番目の点で押し出す厚さ（内側の端から 5 分の 2 で最大の thick、両端で 0）。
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
    /// <remarks>
    /// 最後の Render の拡大率とずれで絵の座標に直して探す。肩ボタン以外は場所を 3 広げた四角で探し（後に描いたものが先）、
    /// 肩ボタンは形で探す（バンパーがトリガーより先）。
    /// </remarks>
    /// <param name="p">このコントロールの座標の点。</param>
    /// <returns>その部品、または null。</returns>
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
    /// <summary>
    /// マウスの下の部品の操作と、その割り当て（<see cref="BindingOf"/>）をヒントに出し、カーソルを手の形にする。
    /// </summary>
    /// <param name="e">マウスの動き。</param>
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
    /// <summary>
    /// マウスのボタンを部品の上で離したら、<see cref="ControlClicked"/> でその部品の最初の操作を知らせる（どのボタンでも）。
    /// </summary>
    /// <param name="e">マウスのボタンを離したイベント。</param>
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
    /// <summary>
    /// 編集している設定（受け取った設定の写し。「適用」ではさらにその写しを渡す）。
    /// </summary>
    readonly PadConfig config;
    /// <summary>
    /// 最後に探したときに見つかったコントローラー。
    /// </summary>
    List<PadDevice> devices = [];
    /// <summary>絵と表に出しているコントローラー（つながっていなければ null）。</summary>
    PadDevice? shown;
    /// <summary>
    /// 「コントローラーを使う」（下の帯の左）。
    /// </summary>
    readonly CheckBox enabled = new() { Content = L.T("コントローラーを使う", "Use a controller") };
    /// <summary>
    /// 使うコントローラーの選択と、使うプリセットの選択（項目は <see cref="Item"/>）。
    /// </summary>
    readonly ComboBox device = new() { Width = 330 }, preset = new() { Width = 250 };
    /// <summary>
    /// つながっているコントローラーの説明。
    /// </summary>
    readonly TextBlock deviceNote = Ui.Note("", 580);
    /// <summary>
    /// 押しているボタンの行（位置合わせの間は、その案内）。
    /// </summary>
    readonly TextBlock pressedLine = new() { MinHeight = 24, TextWrapping = TextWrapping.Wrap };
    /// <summary>
    /// コントローラーの絵。
    /// </summary>
    readonly PadPicture picture = new();
    /// <summary>
    /// 割り当ての表の行を並べる所。
    /// </summary>
    readonly StackPanel rows = new() { Spacing = 2 };
    /// <summary>操作ごとの表の行と、その行の2つの選択。</summary>
    readonly Dictionary<string, (Border Row, ComboBox Modifier, ComboBox Key)> bindingRows = [];
    /// <summary>
    /// プリセットと割り当ての表のスクロール。
    /// </summary>
    readonly ScrollViewer listScroll = new();
    /// <summary>
    /// 最後に読んだスティックとトリガーの量。
    /// </summary>
    readonly PadAxes axes = new();
    /// <summary>
    /// 今押している操作と、前に読んだときに押していた操作。
    /// </summary>
    readonly HashSet<string> pressed = [], pressedBefore = [];
    /// <summary>
    /// コントローラーを読むタイマー（16 ミリ秒ごと。開いている間だけ動く）。
    /// </summary>
    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    /// <summary>
    /// コントローラーがつながっていない間、探し直すタイマー（2 秒ごと）。
    /// </summary>
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    /// <summary>
    /// 「ボタンの位置合わせ...」「とばす」「やめる」のボタン。
    /// </summary>
    readonly Button learn, skip, stopLearn;
    /// <summary>位置合わせで覚えた、場所ごとのボタンの番号（位置合わせ中でなければ null）。</summary>
    Dictionary<string, int>? learning;
    /// <summary>
    /// 位置合わせで今聞いている場所の番号（<see cref="PadLayout.Positions"/> の添字）。
    /// </summary>
    int learnStep;
    /// <summary>
    /// 一覧や選択を入れている最中か（その間の選択の変化は設定に入れない）、探している最中か、
    /// テストが作り物のコントローラーを見せているか（探さず読まない）。
    /// </summary>
    bool filling, scanning, testOnly;
    /// <summary>
    /// 選択の一覧の項目1つ。
    /// </summary>
    /// <param name="Value">設定に入れる値（コントローラーの Id、プリセットの名前、キーの名前など）。</param>
    /// <param name="Text">一覧に出す文字。</param>
    sealed record Item(string Value, string Text)
    {
        /// <summary>
        /// 一覧に出す文字を返す（ComboBox が項目を書くときに使う）。
        /// </summary>
        /// <returns><see cref="Text"/>。</returns>
        public override string ToString() => Text;
    }
    /// <summary>キーの一覧：「（なし）」と、本体のキーすべて。</summary>
    static readonly Item[] KeyItems = [
        new("", L.T("（なし）", "(none)")),
        .. Keyboard.Matrix.SelectMany(r => r).Where(k => k.Length > 0).Select(k => new Item(k, KeyLabel(k)))
    ];
    /// <summary>
    /// 一緒に押すキーの一覧：なし、SHIFT、CTRL。
    /// </summary>
    static readonly Item[] Modifiers = [new("", ""), new("SHIFT", "SHIFT +"), new("CTRL", "CTRL +")];
    /// <summary>一覧に出すキーの名前（矢印は記号に）。</summary>
    /// <param name="key">本体のキーの名前（<see cref="Keyboard.Matrix"/> のもの）。</param>
    /// <returns>一覧に出す名前（矢印と ON/BRK のほかは <paramref name="key"/> のまま）。</returns>
    static string KeyLabel(string key) => key switch {
        "UP" => "↑",
        "DOWN" => "↓",
        "LEFT" => "←",
        "RIGHT" => "→",
        "ON/BRK" => "ON (BREAK)",
        _ => key
    };
    /// <summary>
    /// ウィンドウを作る。
    /// </summary>
    /// <remarks>
    /// 設定は写して編集し、<paramref name="current"/> は変えない。開くとコントローラーを探し、16 ミリ秒ごとに読み、
    /// つながっていなければ 2 秒ごとに探し直す（閉じると止める）。作ったあと、メインウィンドウが <see cref="Apply"/> を入れる。
    /// </remarks>
    /// <param name="current">今のコントローラーの設定。</param>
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
    /// <returns>作った面。</returns>
    Border ControllerCard() => Ui.CardOf(L.T("コントローラーと動作の確認", "Controller and test"), Ui.Stack(
        Ui.Row(Ui.Label(L.T("使うもの", "Use"), 90), device, Ui.Button(L.T("再検索", "Search again"), () => _ = Rescan())),
        picture,
        pressedLine,
        Ui.Row(learn, skip, stopLearn),
        deviceNote));
    /// <summary>「プリセット」の面：使うプリセットと、追加・名前の変更・削除。</summary>
    /// <returns>作った面。</returns>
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
    /// <returns>作った面（表の行は <see cref="BuildRows"/> が入れる）。</returns>
    Border ButtonsCard() => Ui.CardOf(L.T("ボタンの割り当て", "Buttons"), Ui.Stack(
        Ui.Note(
            L.T(
                "コントローラーのボタンを押すと、その行が光ります。押している間、本体のキーを押したままにします。",
                "Press a button on the controller and its row lights. The machine's key is held while the button is."),
            580),
        rows));
    /// <summary>
    /// 「追加...」：名前を聞き、表示中のプリセットを写した新しいプリセットを作って、それを使うものにする。
    /// </summary>
    /// <returns>終わると完了するタスク（やめたら何もしない）。</returns>
    async Task AddPreset() {
        string title = L.T("プリセットの追加", "Add a preset");
        if (await AskName(title, config.Current.Name + L.T(" のコピー", " copy")) is not string name)
            return;
        config.Presets.Add(config.Current.Copy(name));
        config.Active = name;
        FillPresets();
    }
    /// <summary>
    /// 「名前の変更...」：表示中のプリセットの新しい名前を聞いて変える。
    /// </summary>
    /// <returns>終わると完了するタスク（やめたら何もしない）。</returns>
    async Task RenamePreset() {
        var p = config.Current;
        if (await AskName(L.T("プリセットの名前の変更", "Rename the preset"), p.Name, p.Name) is not string name)
            return;
        p.Name = name;
        config.Active = name;
        FillPresets();
    }
    /// <summary>
    /// 「削除」：利用者に確認してから表示中のプリセットを消し、一覧の最初のものを使うものにする。
    /// </summary>
    /// <remarks>
    /// プリセットが1つしかなければ消さずに知らせる。
    /// </remarks>
    /// <returns>終わると完了するタスク。</returns>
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
    /// <param name="title">ダイアログの題。</param>
    /// <param name="suggestion">はじめに欄に入れておく名前。</param>
    /// <param name="own">名前を変えるプリセットの今の名前（同じ名前のままでもよい。追加なら null）。</param>
    /// <returns>決めた名前（前後の空白を除く）。やめたら null。</returns>
    async Task<string?> AskName(string title, string suggestion, string? own = null) {
        while (await Ask.Name(this, title, suggestion) is string name) {
            if (name == own || !config.Presets.Any(p => p.Name == name))
                return name;
            await Ask.Message(this, L.T("同じ名前のプリセットがあります。", "A preset of that name exists."), title);
        }
        return null;
    }
    /// <summary>
    /// コントローラーを探し直し（別のスレッドで <see cref="GamePad.Scan"/>）、使うものの一覧を作り直して表示を合わせる。
    /// </summary>
    /// <remarks>
    /// 探している最中とテストの間は何もしない。探すのに失敗したら、見つからなかったことにする。
    /// 設定のコントローラーがつながっていなければ、一覧の最後に「（つながっていない）」として残す。
    /// </remarks>
    /// <returns>終わると完了するタスク（呼ぶ側は待たない）。</returns>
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
        // A test showing a made-up pad keeps it (TestShow). テストが作り物のコントローラーを見せているときは、そのままにする。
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
    /// <summary>
    /// 設定のコントローラーを見つかったものから選び（<see cref="GamePad.Pick"/>）、説明・絵・表をそれに合わせる。
    /// </summary>
    /// <remarks>
    /// 「ボタンの位置合わせ」は DirectInput のコントローラーのときだけ見せる。位置合わせの途中でコントローラーが変わるか
    /// DirectInput でなくなれば、覚えた位置を捨てて位置合わせをやめる。操作の並びが変わったときだけ表を作り直す。
    /// </remarks>
    void ShowDevice() {
        var picked = GamePad.Pick(devices, config.Device);
        bool numbered = picked?.Kind == PadKind.DirectInput;
        string text = picked is not null ? L.T($"接続中: {picked.Name}", $"Connected: {picked.Name}")
            : devices.Count == 0 && GamePad.Denied ? L.T(
                "コントローラー（/dev/input/js*）を読む権限がありません。利用者を input グループに入れて（sudo usermod -aG input $USER）、ログインし直してください。",
                "No permission to read the controller (/dev/input/js*). Add the user to the input group (sudo usermod -aG input $USER) and log in again.")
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
    /// <summary>
    /// 割り当ての表を作り直す：操作ごとに1行（操作の名前、一緒に押すキー、本体のキー）。そのあと今のプリセットの割り当てを入れる。
    /// </summary>
    /// <param name="controls">表に並べる操作の名前（<see cref="GamePad.Controls"/> の順）。</param>
    void BuildRows(string[] controls) {
        rows.Children.Clear();
        bindingRows.Clear();
        foreach (string id in controls) {
            var modifier = new ComboBox { ItemsSource = Modifiers, Width = 110 };
            var key = new ComboBox { ItemsSource = KeyItems, Width = 170, MaxDropDownHeight = 420 };
            // 行の選択が変わったら、表を入れている最中でなければ、その操作の割り当てに入れる。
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
    /// <param name="binding">割り当ての文字（"SHIFT+A"、"UP" など。空なら割り当てなし）。</param>
    /// <returns>同時に押すキー（"SHIFT"、"CTRL"、""）と本体のキーの名前。"SHIFT+" だけのように後ろが空なら、全体をキーの名前とする。</returns>
    static (string Modifier, string Key) Split(string binding) {
        if (binding.StartsWith("SHIFT+", StringComparison.Ordinal) && binding.Length > 6)
            return ("SHIFT", binding[6..]);
        if (binding.StartsWith("CTRL+", StringComparison.Ordinal) && binding.Length > 5)
            return ("CTRL", binding[5..]);
        return ("", binding);
    }
    /// <summary>
    /// 表の各行の選択を、使うプリセットの割り当てに合わせる（知らないキーは「（なし）」）。選択の変化は設定に入れない。
    /// </summary>
    void ShowBindings() {
        filling = true;
        foreach (var (id, row) in bindingRows) {
            var (modifier, key) = Split(config.Current.Map.GetValueOrDefault(id) ?? "");
            row.Modifier.SelectedItem = Modifiers.First(i => i.Value == modifier);
            row.Key.SelectedItem = KeyItems.FirstOrDefault(i => i.Value == key) ?? KeyItems[0];
        }
        filling = false;
    }
    /// <summary>
    /// 使うプリセットの、操作 id の割り当てを変える。
    /// </summary>
    /// <param name="id">操作の名前。</param>
    /// <param name="modifier">一緒に押すキー（"SHIFT"、"CTRL"、""）。</param>
    /// <param name="key">本体のキーの名前（空なら割り当てを消す）。</param>
    void Set(string id, string modifier, string key) {
        var map = config.Current.Map;
        if (key.Length == 0)
            map.Remove(id);
        else
            map[id] = PadConfig.Binding(modifier, key);
    }
    /// <summary>
    /// 絵で押した操作の行を見える所まで動かし、本体のキーの選択にフォーカスを移す（表にない操作なら何もしない）。
    /// </summary>
    /// <param name="id">操作の名前。</param>
    void Choose(string id) {
        if (bindingRows.TryGetValue(id, out var row)) {
            row.Row.BringIntoView();
            row.Key.Focus();
        }
    }
    /// <summary>
    /// プリセットの一覧を作り直して使うものを選び、表をその割り当てに合わせる。
    /// </summary>
    void FillPresets() {
        filling = true;
        var items = config.Presets.Select(p => new Item(p.Name, p.Name)).ToArray();
        preset.ItemsSource = items;
        preset.SelectedIndex = Math.Max(0, config.Presets.IndexOf(config.Current));
        filling = false;
        ShowBindings();
    }
    /// <summary>
    /// コントローラーを読み（16 ミリ秒ごと）、絵、押しているボタンの行、光らせる表の行をそれに合わせる。
    /// </summary>
    /// <remarks>
    /// 読めなければコントローラーが外れたとみなして探し直す。
    /// 位置合わせの間は、新しく押した番号のボタン（"Button…"）を、聞いている場所のボタンとして覚える。
    /// 新しく押した操作があれば、その表の行を見える所まで動かす。
    /// </remarks>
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
    /// <summary>押しているボタンを絵の下の行に書き、表のそのボタンの行を光らせる。</summary>
    /// <remarks>
    /// ボタンは表の順に、「操作の名前 → 割り当て」の形で並べる。
    /// </remarks>
    void Highlight() {
        var order = GamePad.Controls(shown);
        // 操作が表の何番目か（表にない操作は最後）。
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
    // テスト用：作り物のコントローラーをつながっているものとして見せ（そのあとは探さず読まない）、ボタンを押し、表を読む。
    /// <summary>テスト用：d をつながっているコントローラーとして見せる（null なら見つからないとき）。</summary>
    /// <remarks>
    /// タイマーを止め、このあとは探しも読みもしない。位置合わせはやめ、使うコントローラーの設定は「自動」にする。
    /// </remarks>
    /// <param name="d">見せるコントローラー（作り物でよい）。</param>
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
    /// <summary>
    /// テスト用：表の行の操作の名前（表の順）。
    /// </summary>
    internal string[] TestRows => [.. bindingRows.Keys];
    /// <summary>
    /// テスト用：編集している設定（写しではなくそのもの）。
    /// </summary>
    internal PadConfig TestConfig => config;
    /// <summary>
    /// テスト用：コントローラーの絵。
    /// </summary>
    internal PadPicture TestView => picture;
    /// <summary>
    /// テスト用：押しているボタンの行の文字。
    /// </summary>
    internal string TestPressedLine => pressedLine.Text ?? "";
    /// <summary>
    /// テスト用：位置合わせの最中か。
    /// </summary>
    internal bool TestLearning => learning is not null;
    /// <summary>テスト用：ids を押し、スティックとトリガーを a の量にした状態にする（ほかは離している）。</summary>
    /// <param name="a">スティックとトリガーの量。</param>
    /// <param name="ids">押している操作の名前。</param>
    internal void TestPress(PadAxes a, params string[] ids) {
        a.CopyTo(axes);
        pressed.Clear();
        pressed.UnionWith(ids);
        picture.SetState(pressed, axes);
        Highlight();
    }
    /// <summary>
    /// テスト用：ids を押した状態にする（スティックとトリガーは 0、ほかは離している）。
    /// </summary>
    /// <param name="ids">押している操作の名前。</param>
    internal void TestPress(params string[] ids) => TestPress(new PadAxes(), ids);
    /// <summary>テスト用：その操作の行が光っているか。</summary>
    /// <param name="id">操作の名前（表にない名前なら <see cref="KeyNotFoundException"/>）。</param>
    /// <returns>行の地が透明でなければ <c>true</c>。</returns>
    internal bool TestLit(string id) => bindingRows[id].Row.Background is ISolidColorBrush { Color.A: > 0 };
    /// <summary>テスト用：その操作の行で、同時に押すキーと本体のキーを選ぶ。</summary>
    /// <param name="id">操作の名前。</param>
    /// <param name="modifier">同時に押すキー（"SHIFT"、"CTRL"、""）。</param>
    /// <param name="key">本体のキーの名前（"" なら「（なし）」）。</param>
    internal void TestSet(string id, string modifier, string key) {
        var row = bindingRows[id];
        row.Modifier.SelectedItem = Modifiers.First(i => i.Value == modifier);
        row.Key.SelectedItem = KeyItems.First(i => i.Value == key);
    }
    /// <summary>テスト用：位置合わせで、聞かれた順にボタンを押す（0 は「とばす」）。</summary>
    /// <param name="presses">押すボタンの番号（1 から）。0 以下は「とばす」。</param>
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
    /// <summary>
    /// 「ボタンの位置合わせ」を始める：<see cref="PadLayout.Positions"/> の順に場所を聞き、押されたボタンの番号を覚える。
    /// </summary>
    /// <remarks>
    /// DirectInput のコントローラーを見せているときだけ始める。覚えた位置は空から作り直す。
    /// </remarks>
    void StartLearn() {
        if (shown is not { Kind: PadKind.DirectInput })
            return;
        learning = [];
        learnStep = 0;
        learn.IsVisible = false;
        skip.IsVisible = stopLearn.IsVisible = true;
        ShowLearn();
    }
    /// <summary>次に聞く場所を、絵とその下の行に出す（聞き終えたら位置合わせを終える）。</summary>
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
    /// <summary>聞いている場所のボタンの番号を button にする（ほかの場所にあった同じ番号は外す）。</summary>
    /// <remarks>
    /// 覚えたら次の場所を聞く。位置合わせ中でなければ何もしない。
    /// </remarks>
    /// <param name="button">押されたボタンの番号（"Button3" なら 3）。</param>
    void Learn(int button) {
        if (learning is null)
            return;
        foreach (var key in learning.Where(x => x.Value == button).Select(x => x.Key).ToList())
            learning.Remove(key);
        learning[PadLayout.Positions[learnStep]] = button;
        learnStep++;
        ShowLearn();
    }
    /// <summary>
    /// 位置合わせを終える（位置合わせ中でなければ何もしない）。
    /// </summary>
    /// <remarks>
    /// 覚えた位置はそのコントローラーの VID:PID（<see cref="PadConfig.LayoutKey"/>）の名前で編集中の設定に入れる。
    /// 設定のファイルに残るのは「適用」のとき。
    /// </remarks>
    /// <param name="keep"><c>true</c> なら覚えた位置を設定に入れる（最後まで聞いたとき、「適用」のとき）。<c>false</c> なら捨てる（「やめる」など）。</param>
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
