// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using DrawingColor = System.Drawing.Color;
using RectangleF = System.Drawing.RectangleF;
namespace PokeCom;

/// <summary>本体の絵を描くための小さな道具（色・角丸・グラデーション・文字）。</summary>
internal static class Paint
{
    internal static Color Of(DrawingColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    internal static Rect Of(RectangleF r) => new(r.X, r.Y, r.Width, r.Height);
    static readonly Dictionary<Color, IImmutableSolidColorBrush> brushes = [];
    internal static IBrush Solid(Color c) {
        if (!brushes.TryGetValue(c, out var brush))
            brushes[c] = brush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c);
        return brush;
    }
    internal static IBrush Solid(byte r, byte g, byte b) => Solid(Color.FromRgb(r, g, b));
    internal static IPen Pen(Color c, double width) => new Pen(Solid(c), width);
    internal static IPen Pen(byte r, byte g, byte b, double width) => Pen(Color.FromRgb(r, g, b), width);
    /// <summary>範囲 r の上から下（または左から右）への2色のグラデーション。範囲の外は折り返す。</summary>
    internal static IBrush Gradient(Rect r, Color from, Color to, bool across = false) => new LinearGradientBrush {
        StartPoint = new RelativePoint(r.TopLeft, RelativeUnit.Absolute),
        EndPoint = new RelativePoint(across ? r.TopRight : r.BottomLeft, RelativeUnit.Absolute),
        SpreadMethod = GradientSpreadMethod.Reflect,
        GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) }
    };
    internal static void Rounded(DrawingContext g, IBrush? fill, IPen? pen, Rect r, double radius) =>
        g.DrawRectangle(fill, pen, new RoundedRect(r, radius));
    // The faces Windows has, then the ones Ubuntu has: Liberation Sans has Arial's
    // own widths, and Noto Sans CJK is the Japanese face of the desktop.
    static readonly FontFamily Latin = new("Arial, Liberation Sans, Noto Sans, DejaVu Sans, Ubuntu Sans"),
        Kana = new("Yu Gothic UI, Noto Sans CJK JP, Noto Sans JP, IPAexGothic, IPAGothic, Takao Pゴシック, "
            + "Droid Sans Fallback");
    /// <summary>ウィンドウの文字の書体（日本語を持つもの）。</summary>
    internal static readonly FontFamily Ui =
        new("Yu Gothic UI, Noto Sans CJK JP, Noto Sans JP, Ubuntu Sans, Ubuntu, Noto Sans, DejaVu Sans");
    // The ENGINEER SOFTWARE badge is in a thin round face like Avant Garde: Century Gothic on
    // Windows (with Office), its free copies URW Gothic and TeX Gyre Adventor on Linux.
    static readonly FontFamily Serif = new("Times New Roman, Liberation Serif, DejaVu Serif, Noto Serif"),
        Round = new("Century Gothic, URW Gothic, URW Gothic L, TeX Gyre Adventor, Segoe UI Light, "
            + "Liberation Sans");
    /// <summary>この字で始まる文字は、数式の変数の字（セリフの斜体）で描く。</summary>
    internal const char MathMark = '\u0001';
    /// <summary>この字で始まる文字は、細い丸い書体（ENGINEER SOFTWARE の刻印の字）で描く。</summary>
    internal const char RoundMark = '\u0002';
    static bool Marked(string text) => text.Length > 0 && text[0] is MathMark or RoundMark;
    /// <summary>文字に使う書体（印で始まればその書体、日本語の字があれば日本語の書体）。</summary>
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
    static FormattedText Form(string text, double size, bool bold, IBrush? brush) {
        string shown = Marked(text) ? text[1..] : text;
        return new(shown, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face(text, bold), size, brush);
    }
    static readonly Dictionary<(string, bool, double), double> widths = [];
    /// <summary>文字を描く。width を指定すると、その幅の中央に置き、入らなければ縮める。</summary>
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
    static readonly Dictionary<(string, bool), (Geometry Path, Rect Ink, Rect Cap)?> outlines = [];
    static readonly Dictionary<(string, bool, double, double, double, double), Geometry?> placed = [];
    /// <summary>文字の外形と、インクの範囲と、その書体の大文字 H の範囲（外形を作れなければ null）。</summary>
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
    /// <summary>text のインクの幅が、measured の何倍か（別の型番を同じ字幅で描くため）。</summary>
    internal static double InkRatio(string text, string measured, bool bold) =>
        Outline(text, bold) is { } mine && Outline(measured, bold) is { } other && other.Ink.Width > 0
            ? mine.Ink.Width / other.Ink.Width
            : 1;
    /// <summary>文字のインクの幅を、大文字 H の高さを 1 として返す（外形を作れなければ字数の 0.6 倍）。</summary>
    internal static double InkWidth(string text, bool bold) =>
        Outline(text, bold) is { } o && o.Cap.Height > 0 ? o.Ink.Width / o.Cap.Height : text.Length * 0.6;
    /// <summary>
    /// 実機で測った範囲に、文字の外形がぴったり収まるように描く（横に伸ばして合わせる）。
    /// grow を指定すると、その太さの線で縁を足して字を太らせる（範囲は変えない）。
    /// </summary>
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
    internal static void Outlined(DrawingContext g, string text, double left, double right, double top, double bottom,
        Color color, double width, bool bold = true) {
        if (Placed(text, left, right, top, bottom, bold) is { } path)
            g.DrawGeometry(null, Pen(color, width), path);
        else
            Lettering(g, text, left, right, top, bottom, color, bold);
    }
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
    internal static Color Shade(Color c, double amount) {
        static byte Channel(byte value, double amount) =>
            (byte)Math.Clamp(amount >= 0 ? value + (255 - value) * amount : value * (1 + amount), 0, 255);
        return Color.FromArgb(c.A, Channel(c.R, amount), Channel(c.G, amount), Channel(c.B, amount));
    }
}
