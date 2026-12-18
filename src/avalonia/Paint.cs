// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using DrawingColor = System.Drawing.Color;
using RectangleF = System.Drawing.RectangleF;
namespace PokeCom;

/// <summary>本体の絵を描くための補助のメソッド（色・角丸・グラデーション・文字）。</summary>
/// <remarks>
/// ブラシ、文字の幅、文字の外形をキャッシュする（排他制御はしない）。UI スレッドの描画からだけ呼ぶ。
/// </remarks>
internal static class Paint
{
    /// <summary>System.Drawing の色を、Avalonia の色にする（アルファも写す）。</summary>
    /// <param name="c">PocketLayout・LcdGlass などが使う System.Drawing の色。</param>
    /// <returns>同じ ARGB の Avalonia の色。</returns>
    internal static Color Of(DrawingColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    /// <summary>System.Drawing の四角を、Avalonia の四角にする。</summary>
    /// <param name="r">PocketLayout の仮想の座標の四角。</param>
    /// <returns>同じ位置と大きさの <see cref="Rect"/>。</returns>
    internal static Rect Of(RectangleF r) => new(r.X, r.Y, r.Width, r.Height);
    /// <summary>色ごとに作ったブラシ（<see cref="Solid(Color)"/> が使い回す）。</summary>
    static readonly Dictionary<Color, IImmutableSolidColorBrush> brushes = [];
    /// <summary>単色のブラシを返す。同じ色なら、前に作ったものを使い回す。</summary>
    /// <param name="c">塗る色。</param>
    /// <returns>変えられない（immutable）単色のブラシ。</returns>
    internal static IBrush Solid(Color c) {
        if (!brushes.TryGetValue(c, out var brush))
            brushes[c] = brush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);
        return brush;
    }
    /// <summary>不透明な単色のブラシを返す（<see cref="Solid(Color)"/> と同じく使い回す）。</summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <returns>単色のブラシ。</returns>
    internal static IBrush Solid(byte r, byte g, byte b) => Solid(Color.FromRgb(r, g, b));
    /// <summary>単色のペンを作る（毎回新しく作る）。</summary>
    /// <param name="c">線の色。</param>
    /// <param name="width">線の太さ（描くときの座標の単位）。</param>
    /// <returns>作ったペン。</returns>
    internal static IPen Pen(Color c, double width) => new Pen(Solid(c), width);
    /// <summary>不透明な単色のペンを作る。</summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <param name="width">線の太さ（描くときの座標の単位）。</param>
    /// <returns>作ったペン。</returns>
    internal static IPen Pen(byte r, byte g, byte b, double width) => Pen(Color.FromRgb(r, g, b), width);
    /// <summary>範囲 r の上から下（または左から右）への2色のグラデーション。範囲の外は折り返す。</summary>
    /// <param name="r">グラデーションをかける範囲（描くときの座標）。</param>
    /// <param name="from">上端（左端）の色。</param>
    /// <param name="to">下端（右端）の色。</param>
    /// <param name="across"><c>true</c> なら左から右、<c>false</c> なら上から下。</param>
    /// <returns>作ったブラシ（毎回新しく作る）。</returns>
    internal static IBrush Gradient(Rect r, Color from, Color to, bool across = false) => new LinearGradientBrush {
        StartPoint = new RelativePoint(r.TopLeft, RelativeUnit.Absolute),
        EndPoint = new RelativePoint(across ? r.TopRight : r.BottomLeft, RelativeUnit.Absolute),
        SpreadMethod = GradientSpreadMethod.Reflect,
        GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) }
    };
    /// <summary>角の丸い四角を描く。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="fill">塗り（null なら塗らない）。</param>
    /// <param name="pen">縁の線（null なら引かない）。</param>
    /// <param name="r">四角の範囲。</param>
    /// <param name="radius">角の半径。</param>
    internal static void Rounded(DrawingContext g, IBrush? fill, IPen? pen, Rect r, double radius) =>
        g.DrawRectangle(fill, pen, new RoundedRect(r, radius));
    // The faces Windows has, then the ones Ubuntu has: Liberation Sans has Arial's
    // own widths, and Noto Sans CJK is the Japanese face of the desktop.
    /// <summary>Latin は英数字の書体、Kana は日本語の字を含む文字の書体（どちらも、前にあるものほど優先）。</summary>
    static readonly FontFamily Latin = new("Arial, Liberation Sans, Noto Sans, DejaVu Sans, Ubuntu Sans"),
        Kana = new("Yu Gothic UI, Noto Sans CJK JP, Noto Sans JP, IPAexGothic, IPAGothic, Takao Pゴシック, "
            + "Droid Sans Fallback");
    /// <summary>ウィンドウの文字の書体（日本語を持つもの）。</summary>
    internal static readonly FontFamily Ui =
        new("Yu Gothic UI, Noto Sans CJK JP, Noto Sans JP, Ubuntu Sans, Ubuntu, Noto Sans, DejaVu Sans");
    // The ENGINEER SOFTWARE badge is in a thin round face like Avant Garde: Century Gothic on
    // Windows (with Office), its free copies URW Gothic and TeX Gyre Adventor on Linux.
    /// <summary>Serif は数式の変数の字（<see cref="MathMark"/>）の書体、Round は細い丸い書体（<see cref="RoundMark"/>）。</summary>
    static readonly FontFamily Serif = new("Times New Roman, Liberation Serif, DejaVu Serif, Noto Serif"),
        Round = new("Century Gothic, URW Gothic, URW Gothic L, TeX Gyre Adventor, Segoe UI Light, "
            + "Liberation Sans");
    /// <summary>この字で始まる文字列は数式の変数の字（セリフの斜体）で描く。</summary>
    internal const char MathMark = '\u0001';
    /// <summary>この字で始まる文字列は細い丸い書体（ENGINEER SOFTWARE の刻印の字）で描く。</summary>
    internal const char RoundMark = '\u0002';
    /// <summary>文字列が書体の印（<see cref="MathMark"/> か <see cref="RoundMark"/>）で始まるか。</summary>
    /// <param name="text">描く文字。</param>
    /// <returns>印で始まれば <c>true</c>。</returns>
    static bool Marked(string text) => text.Length > 0 && text[0] is MathMark or RoundMark;
    /// <summary>文字に使う書体（印で始まればその書体、日本語の字があれば日本語の書体）。</summary>
    /// <remarks>
    /// <see cref="MathMark"/> ならセリフの斜体、<see cref="RoundMark"/> なら細い丸い書体（太字にしない）。
    /// 255 を超える字（θ・π を除く）があれば日本語の書体、なければ欧文の書体。
    /// </remarks>
    /// <param name="text">描く文字（印を含む）。</param>
    /// <param name="bold">太字にするか。</param>
    /// <returns>使う書体。</returns>
    static Typeface Face(string text, bool bold) {
        var weight = bold ? FontWeight.Bold : FontWeight.Normal;
        if (text.Length > 0 && text[0] == MathMark)
            return new(Serif, FontStyle.Italic, weight);
        if (text.Length > 0 && text[0] == RoundMark)
            return new(Round, FontStyle.Normal, FontWeight.Normal);
        // θ and π are in the Latin faces too.
        // θ と π は欧文の書体にもある。
        bool japanese = text.Any(c => c > 255 && c != 'θ' && c != 'π');
        return new(japanese ? Kana : Latin, FontStyle.Normal, weight);
    }
    /// <summary>書体の印を除いて文字を組む。</summary>
    /// <param name="text">描く文字（印を含む）。</param>
    /// <param name="size">文字の大きさ（描くときの座標の単位）。</param>
    /// <param name="bold">太字にするか。</param>
    /// <param name="brush">文字の色（null なら幅を測るだけ）。</param>
    /// <returns>組んだ文字。</returns>
    static FormattedText Form(string text, double size, bool bold, IBrush? brush) {
        string shown = Marked(text) ? text[1..] : text;
        return new(shown, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(text, bold), size, brush);
    }
    /// <summary>文字・太字・大きさごとに測った幅（<see cref="TextAt"/> が使い回す）。</summary>
    static readonly Dictionary<(string, bool, double), double> widths = [];
    /// <summary>文字を描く。width を指定すると、その幅の中央に置き、入らなければ縮める。</summary>
    /// <remarks>
    /// width を指定したときは、幅 width - 3 に入るまで大きさを縮め（4 より小さくはしない）、高さ size × 1.5 の箱の
    /// 縦の中央にも置く。指定しないときは (x, y) を左上にして、そのまま描く。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="text">描く文字（<see cref="MathMark"/>・<see cref="RoundMark"/> で始めると、その書体）。</param>
    /// <param name="x">左端。</param>
    /// <param name="y">上端。</param>
    /// <param name="size">文字の大きさ（描くときの座標の単位）。</param>
    /// <param name="color">文字の色。</param>
    /// <param name="bold">太字にするか。</param>
    /// <param name="width">収める幅（0 以下なら収めない）。</param>
    internal static void TextAt(
        DrawingContext g, string text, double x, double y, double size, Color color, bool bold = false, double width = 0) {
        if (!widths.TryGetValue((text, bold, size), out double measured))
            widths[(text, bold, size)] = measured = Form(text, size, bold, null).Width;
        double fitted = width > 0 && measured > width - 3 ? size * (width - 3) / measured : size;
        var form = Form(text, Math.Max(4, fitted), bold, Solid(color));
        // Centred in a box a line and a half high, as the Windows program does.
        var at = width > 0
            ? new Point(x + (width - form.Width) / 2, y + (size * 1.5 - form.Height) / 2)
            : new Point(x, y);
        g.DrawText(form, at);
    }
    /// <summary>文字と太字ごとに作った外形（<see cref="Outline"/> が使い回す。作れなかったものは null）。</summary>
    static readonly Dictionary<(string, bool), (Geometry Path, Rect Ink, Rect Cap)?> outlines = [];
    /// <summary>範囲に合わせて置いた外形（<see cref="Placed"/> が使い回す）。</summary>
    static readonly Dictionary<(string, bool, double, double, double, double), Geometry?> placed = [];
    /// <summary>文字の外形と、インクの範囲と、その書体の大文字 H の範囲（外形を作れなければ null）。</summary>
    /// <remarks>大きさ 100 で組んだもの。一度作った結果は覚えておく。</remarks>
    /// <param name="text">描く文字（印を含む）。</param>
    /// <param name="bold">太字にするか。</param>
    /// <returns>外形（Path）、そのインクの範囲（Ink）、同じ書体の H の範囲（Cap）。作れなければ <c>null</c>。</returns>
    static (Geometry Path, Rect Ink, Rect Cap)? Outline(string text, bool bold) {
        if (outlines.TryGetValue((text, bold), out var known))
            return known;
        var path = Form(text, 100, bold, Brushes.Black).BuildGeometry(default);
        var capitalH = new FormattedText(
            "H", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(text, bold), 100, Brushes.Black);
        var capital = capitalH.BuildGeometry(default);
        (Geometry, Rect, Rect)? made = path is null || capital is null ? null : (path, path.Bounds, capital.Bounds);
        return outlines[(text, bold)] = made;
    }
    /// <summary>text のインクの幅が measured の何倍か（別の型番を同じ字幅で描くため）。</summary>
    /// <param name="text">描く文字。</param>
    /// <param name="measured">写真で幅を測った文字。</param>
    /// <param name="bold">太字にするか。</param>
    /// <returns>幅の比。外形を作れないときは 1。</returns>
    internal static double InkRatio(string text, string measured, bool bold) =>
        Outline(text, bold) is { } mine && Outline(measured, bold) is { } other && other.Ink.Width > 0
            ? mine.Ink.Width / other.Ink.Width
            : 1;
    /// <summary>文字のインクの幅を、大文字 H の高さを 1 として返す（外形を作れなければ字数の 0.6 倍）。</summary>
    /// <param name="text">描く文字（印を含む）。</param>
    /// <param name="bold">太字にするか。</param>
    /// <returns>H の高さを 1 としたインクの幅。</returns>
    internal static double InkWidth(string text, bool bold) =>
        Outline(text, bold) is { } o && o.Cap.Height > 0 ? o.Ink.Width / o.Cap.Height : text.Length * 0.6;
    /// <summary>
    /// 実機で測った範囲に、文字の外形がぴったり収まるように描く（横に伸ばして合わせる）。
    /// grow を指定すると、その太さの線で縁を足して字を太らせる（範囲は変えない）。
    /// </summary>
    /// <remarks>
    /// インクの左端と右端を left・right に、大文字 H の上端と下端を top・bottom に合わせる（H より下に出る字は
    /// bottom の下に出る）。外形を作れないときは <see cref="TextAt"/> で、だいたい同じ所に描く。
    /// </remarks>
    /// <param name="g">描く先。</param>
    /// <param name="text">描く文字（<see cref="MathMark"/>・<see cref="RoundMark"/> で始めると、その書体）。</param>
    /// <param name="left">インクの左端。</param>
    /// <param name="right">インクの右端。</param>
    /// <param name="top">大文字の上端。</param>
    /// <param name="bottom">大文字の下端（ベースライン）。</param>
    /// <param name="color">文字の色。</param>
    /// <param name="bold">太字にするか。</param>
    /// <param name="grow">足す縁の線の太さ（0 なら足さない）。</param>
    internal static void Lettering(DrawingContext g, string text, double left, double right, double top, double bottom,
        Color color, bool bold = true, double grow = 0) {
        // The outline is drawn half the pen inside the range, so the pen's outer edge meets it.
        // 縁の線の半分だけ内側に描き、線の外側が範囲に合うようにする。
        double inset = grow / 2;
        if (Placed(text, left + inset, right - inset, top + inset, bottom - inset, bold) is { } path) {
            var edge = grow > 0 ? new Pen(Solid(color), grow, lineJoin: PenLineJoin.Round) : null;
            g.DrawGeometry(Solid(color), edge, path);
            return;
        }
        double size = (bottom - top) / 0.72;
        TextAt(g, text, left, (top + bottom) / 2 - size * 0.75, size, color, bold, right - left);
    }
    /// <summary>Lettering と同じ範囲に、文字の輪郭だけを線で描く（中を塗らない白抜きの刻印）。</summary>
    /// <remarks>外形を作れないときは、<see cref="Lettering"/> で塗って描く。</remarks>
    /// <param name="g">描く先。</param>
    /// <param name="text">描く文字。</param>
    /// <param name="left">インクの左端。</param>
    /// <param name="right">インクの右端。</param>
    /// <param name="top">大文字の上端。</param>
    /// <param name="bottom">大文字の下端。</param>
    /// <param name="color">線の色。</param>
    /// <param name="width">線の太さ。</param>
    /// <param name="bold">太字にするか。</param>
    internal static void Outlined(DrawingContext g, string text, double left, double right, double top, double bottom,
        Color color, double width, bool bold = true) {
        if (Placed(text, left, right, top, bottom, bold) is { } path)
            g.DrawGeometry(null, Pen(color, width), path);
        else
            Lettering(g, text, left, right, top, bottom, color, bold);
    }
    /// <summary>文字の外形を、インクの幅と大文字 H の高さが範囲に合うように伸ばして置く（結果は覚えておく）。</summary>
    /// <param name="text">描く文字（印を含む）。</param>
    /// <param name="left">インクの左端。</param>
    /// <param name="right">インクの右端。</param>
    /// <param name="top">大文字の上端。</param>
    /// <param name="bottom">大文字の下端。</param>
    /// <param name="bold">太字にするか。</param>
    /// <returns>置いた外形。外形を作れないとき、インクや H の大きさが 0 のときは <c>null</c>。</returns>
    static Geometry? Placed(string text, double left, double right, double top, double bottom, bool bold) {
        var key = (text, bold, left, right, top, bottom);
        if (!placed.TryGetValue(key, out var path)) {
            if (Outline(text, bold) is { } o && o.Ink.Width > 0 && o.Ink.Height > 0 && o.Cap.Height > 0) {
                // The ink's left and the capital H's top go to (left, top); the ink's width and the
                // H's height are stretched to the range.
                // インクの左端と H の上端を (left, top) に置き、インクの幅と H の高さを範囲に合わせる。
                var toOrigin = Matrix.CreateTranslation(-o.Ink.Left, -o.Cap.Top);
                var stretch = Matrix.CreateScale((right - left) / o.Ink.Width, (bottom - top) / o.Cap.Height);
                path = o.Path.Clone();
                path.Transform = new MatrixTransform(toOrigin * stretch * Matrix.CreateTranslation(left, top));
            }
            placed[key] = path;
        }
        return path;
    }
    // The cases are lettered in a narrow face that the systems do not have: a common
    // face drawn narrower by its outline gets close.
    /// <summary>
    /// 文字を、中心 (x, y)・大文字の高さ cap で、横を squeeze 倍に縮めて描く。幅が most を超えるなら、さらに縮めて収める。
    /// </summary>
    /// <remarks>空の文字は描かない。外形を作れないときは <see cref="TextAt"/> で、most と cap × 字数の小さいほうの幅に収めて描く。</remarks>
    /// <param name="g">描く先。</param>
    /// <param name="text">描く文字（<see cref="MathMark"/>・<see cref="RoundMark"/> で始めると、その書体）。</param>
    /// <param name="x">中心の横の位置。</param>
    /// <param name="y">大文字の縦の中心。</param>
    /// <param name="cap">大文字の高さ。</param>
    /// <param name="color">文字の色。</param>
    /// <param name="squeeze">横の倍率（1 ならそのまま）。</param>
    /// <param name="most">幅の上限。</param>
    /// <param name="bold">太字にするか。</param>
    internal static void Label(DrawingContext g, string text, double x, double y, double cap, Color color,
        double squeeze = 1, double most = double.MaxValue, bool bold = true) {
        if (text.Length == 0)
            return;
        if (Outline(text, bold) is not { } o || o.Ink.Width <= 0 || o.Cap.Height <= 0) {
            TextAt(g, text, x - most / 2, y - cap, cap * 1.4, color, bold, Math.Min(most, cap * text.Length));
            return;
        }
        double width = Math.Min(o.Ink.Width * cap / o.Cap.Height * squeeze, most);
        Lettering(g, text, x - width / 2, x + width / 2, y - cap / 2, y + cap / 2, color, bold);
    }
    /// <summary>色を明るく（amount が正）または暗く（負）する。</summary>
    /// <remarks>
    /// 正なら RGB それぞれを 255 との差の amount の割合だけ明るくし、負なら (1 + amount) 倍にする。アルファは変えない。
    /// </remarks>
    /// <param name="c">元の色。</param>
    /// <param name="amount">-1〜1。1 で白、-1 で黒、0 でそのまま。</param>
    /// <returns>変えた色。</returns>
    internal static Color Shade(Color c, double amount) {
        // RGB の1つを明るく・暗くする（0〜255 に収める）。
        static byte Channel(byte value, double amount) =>
            (byte)Math.Clamp(amount >= 0 ? value + (255 - value) * amount : value * (1 + amount), 0, 255);
        return Color.FromArgb(c.A, Channel(c.R, amount), Channel(c.G, amount), Channel(c.B, amount));
    }
}
