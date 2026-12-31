// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Key = PokeCom.PocketLayout.Key;
namespace PokeCom;

/// <summary>
/// 本体の絵（ケース・キー・LCD・表示シンボル）と、キーのクリック。Windows 版の PocketSurface と同じ絵を描く。
/// 重ねた3枚（ケース、表示シンボル、LCD のドット）からなり、変わった1枚だけを描き直す。
/// </summary>
/// <remarks>
/// 使い方：<see cref="Core"/> に本体を入れ、コマごとに <see cref="UpdateLcd()"/> を呼ぶ。外観は <see cref="SetModel"/>、
/// LCD の見え方は <see cref="SetLcd"/>・<see cref="SetAfterimage"/>、画面だけの表示は <see cref="SetScreenOnly"/> で変える。
/// 絵は仮想の座標（PocketLayout の座標。高さ 400）で描き、<see cref="Zoom"/>・<see cref="Ox"/>・<see cref="Oy"/> で
/// コントロールの座標にする。UI スレッドから使う。
/// </remarks>
internal sealed class PocketView : Panel
{
    /// <summary>表示するエミュレーションコア（LCD と表示シンボルを読む）。</summary>
    internal Core? Core;
    /// <summary>キーがクリックされたときに、キーの Id を知らせる。</summary>
    internal event Action<string, KeyModifiers>? KeyClicked;
    /// <summary>クリックしたキーからボタンを離したときに、キーの Id と押していたミリ秒を知らせる。</summary>
    internal event Action<string, long>? KeyReleased;
    /// <summary>ボタンで押しているキーの Id と押した時刻（Environment.TickCount64。なければ null）。</summary>
    (string Id, long At)? pressedKey;
    /// <summary>キーのない所（画面だけの表示ではどこでも）のダブルクリック。</summary>
    internal event Action? BackgroundDoubleClicked;
    /// <summary>キーのない所で左ボタンを押したまま、少し動かしたこと（ドラッグの始まり。引数は押したときのもの）。</summary>
    internal event Action<PointerPressedEventArgs>? BackgroundDragged;
    /// <summary>枠のない表示で、絵の端をつかんで大きさを変え始めたこと。</summary>
    internal event Action<WindowEdge, PointerPressedEventArgs>? EdgeDragged;
    /// <summary>絵の端をつかんで大きさを変えられるか（枠のない表示のとき true）。</summary>
    internal bool Resizable;
    /// <summary>今の外観のキー（RESET 穴を含む。位置は仮想の座標）。</summary>
    internal List<Key> Keys { get; } = [];
    /// <summary>押した見た目にしているキーの Id。</summary>
    readonly HashSet<string> pressed = [];
    /// <summary>LCD のドットの濃さ（残像と動きの補完）を決めるもの。</summary>
    readonly LcdMotion motion = new();
    /// <summary>重ねた3枚：ケースとキー、表示シンボル、LCD のドット（この順に上へ重ねる）。</summary>
    readonly Layer caseLayer, symbolLayer, dotLayer;
    /// <summary>
    /// 仮想の座標からコントロールの座標への変換：x' = Ox + x × Zoom、y' = Oy + y × Zoom。
    /// 大きさが変わるたびに ArrangeOverride が決める。
    /// </summary>
    internal double Zoom = 1, Ox, Oy;
    /// <summary>今の外観の型番。</summary>
    string model = "PC-E500";
    /// <summary>今の外観の色と形。</summary>
    PocketLayout.Look look = PocketLayout.LookOf("PC-E500");
    /// <summary>realLcd はリアル表示（ドットのすき間）か、screenOnly は画面だけの表示か。</summary>
    bool realLcd, screenOnly;
    /// <summary>LCD のコントラスト（0〜100）。</summary>
    int contrast = LcdGlass.DefaultContrast;
    /// <summary>ふたの付く横長のケース（PC-E650 の形）か。</summary>
    bool IsWide => look.Wide;
    /// <summary>仮想の座標の高さ（PocketLayout の座標は高さ 400）。</summary>
    const double CanvasHeight = 400;
    /// <summary>本体の絵の周りの余白（左右・上下それぞれの合計）。</summary>
    const double CaseBorder = 12;
    /// <summary>仮想の座標の幅（ケースの形で決まる）。</summary>
    float CanvasWidth => PocketLayout.CanvasWidth(IsWide);
    /// <summary>LCD と表示シンボルの範囲（仮想の座標）。</summary>
    Rect LcdRegion => Paint.Of(PocketLayout.LcdRegion(IsWide));
    /// <summary>LCD の 240×32 ドットの範囲（仮想の座標）。</summary>
    Rect DotRegion => Paint.Of(PocketLayout.DotRegion(IsWide));
    /// <summary>LCD の色：点灯した所、消えたドット、消えた表示シンボル（コントラストとリアル表示で決まる）。</summary>
    (Color Lit, Color Unlit, Color Off) Colours {
        get {
            var c = LcdGlass.Colors(contrast, realLcd);
            return (Paint.Of(c.Lit), Paint.Of(c.Unlit), Paint.Of(c.Off));
        }
    }
    /// <summary>リアル表示（ドットのすき間）か。</summary>
    internal bool RealLcd => realLcd;
    /// <summary>LCD のコントラスト（0〜100）。</summary>
    internal int Contrast => contrast;
    /// <summary>LCD の残像を使っているか。</summary>
    internal bool Afterimage => motion.Afterimage;
    /// <summary>実機に近い残像か（でなければ、見やすい残像）。</summary>
    internal bool RealAfterimage => motion.Real;
    /// <summary>画面だけの表示か。</summary>
    internal bool ScreenOnly => screenOnly;
    /// <summary>表示している部分の大きさ（仮想の座標。90 度・270 度に回したときは縦と横を入れ替える）。</summary>
    internal Size ShownSize {
        get {
            var size = screenOnly ? LcdRegion.Size : new Size(CanvasWidth, CanvasHeight);
            return Quarter % 2 == 1 ? new Size(size.Height, size.Width) : size;
        }
    }
    // The window turns the control (a layout transform around it); the control
    // only needs the angle for the sizes, the edges and the recording.
    /// <summary>絵を右へ回した回数（90 度ずつ、0〜3）。回すのはウィンドウの側で、ここでは大きさ・端・録画に使う。</summary>
    internal int Quarter { get; set; }
    /// <summary>本体の絵の周りの余白（左右・上下それぞれの合計。画面だけの表示では 0）。</summary>
    internal double Border => screenOnly ? 0 : CaseBorder;

    /// <summary>絵の1枚：描く処理を受け取り、それだけを描く。</summary>
    sealed class Layer(Action<DrawingContext> draw) : Control
    {
        /// <summary>受け取った処理で描く。</summary>
        /// <param name="context">描く先。</param>
        public override void Render(DrawingContext context) => draw(context);
    }
    /// <summary>3枚の絵を重ね、PC-E500 の外観のキーを並べる。</summary>
    internal PocketView() {
        Focusable = true;
        Background = Brushes.Transparent;
        ClipToBounds = true;
        caseLayer = new(DrawCase) {
            IsHitTestVisible = false
        };
        symbolLayer = new(DrawSymbolLayer) {
            IsHitTestVisible = false
        };
        dotLayer = new(DrawDots) {
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapInterpolationMode(dotLayer, BitmapInterpolationMode.None);
        Children.AddRange([caseLayer, symbolLayer, dotLayer]);
        SetKeys();
    }
    /// <summary>今の外観のキーを <see cref="Keys"/> に並べ直す。</summary>
    void SetKeys() {
        Keys.Clear();
        Keys.AddRange(PocketLayout.KeysOf(model));
    }
    /// <summary>外観を変えて、キーを並べ直し、全部を描き直す（同じ型番なら何もしない）。</summary>
    /// <param name="value">外観の型番（"PC-E500"、"PC-E650" など）。</param>
    internal void SetModel(string value) {
        if (model == value)
            return;
        model = value;
        look = PocketLayout.LookOf(value);
        SetKeys();
        Redraw();
    }
    /// <summary>リアル表示とコントラストを変えて、全部を描き直す。</summary>
    /// <param name="real">リアル表示（ドットのすき間）にするか。</param>
    /// <param name="value">コントラスト（0〜100。外れた値は範囲に収める）。</param>
    internal void SetLcd(bool real, int value) {
        realLcd = real;
        contrast = Math.Clamp(value, 0, 100);
        Redraw();
    }
    /// <summary>LCD の残像を切り替える（<see cref="LcdMotion.SetAfterimage"/>）。</summary>
    /// <param name="on">残像を使うか。</param>
    /// <param name="real">実機に近い残像にするか（でなければ、見やすい残像と動きの補完）。</param>
    internal void SetAfterimage(bool on, bool real = false) => motion.SetAfterimage(on, real);
    /// <summary>画面だけの表示（LCD だけを大きく描き、キーを受けない）を切り替える。</summary>
    /// <param name="value">画面だけにするなら <c>true</c>。</param>
    internal void SetScreenOnly(bool value) {
        if (screenOnly == value)
            return;
        screenOnly = value;
        Redraw();
    }
    /// <summary>全部を描き直す。</summary>
    internal void Redraw() {
        InvalidateArrange();
        InvalidateCase();
        symbolLayer.InvalidateVisual();
        dotLayer.InvalidateVisual();
    }
    /// <summary>キーを押した見た目にする・戻す（変わったときだけケースを描き直す）。</summary>
    /// <remarks>KeyInput が本体へキーを送るたびに呼ぶ。</remarks>
    /// <param name="id">キーの Id。</param>
    /// <param name="down">押した見た目にするなら <c>true</c>。</param>
    internal void SetPressed(string id, bool down) {
        if (down ? pressed.Add(id) : pressed.Remove(id))
            InvalidateCase();
    }
    /// <summary>押した見た目のキーを、全部戻す。</summary>
    internal void ReleaseKeys() {
        if (pressed.Count == 0)
            return;
        pressed.Clear();
        InvalidateCase();
    }

    /// <summary>与えられた大きさを全部使う（無限なら 0）。</summary>
    /// <param name="available">使える大きさ。</param>
    /// <returns>使う大きさ。</returns>
    protected override Size MeasureOverride(Size available) {
        foreach (var c in Children)
            c.Measure(available);
        double width = double.IsInfinity(available.Width) ? 0 : available.Width;
        double height = double.IsInfinity(available.Height) ? 0 : available.Height;
        return new Size(width, height);
    }
    /// <summary>
    /// 絵が収まる倍率と位置（<see cref="Zoom"/>・<see cref="Ox"/>・<see cref="Oy"/>）を決め、3枚を並べる。
    /// </summary>
    /// <remarks>
    /// 本体の絵は余白 <see cref="CaseBorder"/> を残して中央に、画面だけなら LCD の範囲を中央に置く（倍率は 0.01 以上）。
    /// 倍率か位置が変わったら3枚とも描き直す。
    /// </remarks>
    /// <param name="size">コントロールの大きさ。</param>
    /// <returns><paramref name="size"/> そのまま。</returns>
    protected override Size ArrangeOverride(Size size) {
        var was = (Zoom, Ox, Oy);
        (Zoom, Ox, Oy) = Fit(size);
        foreach (var c in Children)
            c.Arrange(new Rect(size));
        if (was != (Zoom, Ox, Oy)) {
            InvalidateCase();
            symbolLayer.InvalidateVisual();
            dotLayer.InvalidateVisual();
        }
        return size;
    }
    /// <summary>その大きさに絵が収まる倍率と位置（<see cref="ArrangeOverride"/> の決め方）。</summary>
    /// <param name="size">描く先の大きさ。</param>
    /// <returns><see cref="Zoom"/>、<see cref="Ox"/>、<see cref="Oy"/> にする値。</returns>
    (double Zoom, double Ox, double Oy) Fit(Size size) {
        if (screenOnly) {
            var region = LcdRegion;
            double zoom = Math.Max(0.01, Math.Min(size.Width / region.Width, size.Height / region.Height));
            return (zoom, (size.Width - region.Width * zoom) / 2 - region.X * zoom,
                (size.Height - region.Height * zoom) / 2 - region.Y * zoom);
        }
        double fit = Math.Max(0.01, Math.Min((size.Width - CaseBorder) / CanvasWidth, (size.Height - CaseBorder) / CanvasHeight));
        var origin = PocketLayout.CanvasOrigin(IsWide);
        return (fit, (size.Width - CanvasWidth * fit) / 2 - origin.X * fit, (size.Height - CanvasHeight * fit) / 2 - origin.Y * fit);
    }
    /// <summary>ケースの絵を描き直すたびに増える数（録画がケースの絵を描き直すかを決める）。</summary>
    internal int CaseVersion { get; private set; }
    /// <summary>ケースの1枚を描き直させる。</summary>
    void InvalidateCase() {
        CaseVersion++;
        caseLayer.InvalidateVisual();
    }
    /// <summary>録画の1コマ：見えているのと同じ絵（ケースか画面だけか）を、その大きさに収めて描く。</summary>
    /// <remarks>ウィンドウの絵とは別のビットマップで LCD を描くので、ウィンドウの表示は変わらない。UI スレッドから呼ぶ。</remarks>
    /// <param name="g">描く先（拡大なしのピクセルで描く）。</param>
    /// <param name="size">描く先の大きさ。</param>
    /// <param name="body">true ならケースの1枚、false なら表示シンボルと LCD のドットを描く。</param>
    internal void RenderFrame(DrawingContext g, Size size, bool body) {
        var was = (Zoom, Ox, Oy);
        var turned = Quarter % 2 == 1 ? new Size(size.Height, size.Width) : size;
        (Zoom, Ox, Oy) = Fit(turned);
        frameSize = turned;
        // Drawn upright in the turned size, then turned about the middle into the frame.
        using var _turn = g.PushTransform(Matrix.CreateTranslation(-turned.Width / 2, -turned.Height / 2)
            * Matrix.CreateRotation(Math.PI / 2 * Quarter) * Matrix.CreateTranslation(size.Width / 2, size.Height / 2));
        try {
            if (body)
                DrawCase(g);
            else {
                DrawSymbolLayer(g);
                DrawDots(g);
            }
        } finally {
            frameSize = null;
            (Zoom, Ox, Oy) = was;
        }
    }
    /// <summary>録画の1コマを描いている間だけ、その大きさ（ほかは null）。</summary>
    Size? frameSize;
    /// <summary>仮想の座標の四角を、コントロールの座標にする。</summary>
    /// <param name="r">仮想の座標の四角。</param>
    /// <returns>コントロールの座標の四角。</returns>
    Rect ToView(Rect r) => new(Ox + r.X * Zoom, Oy + r.Y * Zoom, r.Width * Zoom, r.Height * Zoom);
    /// <summary>LCD と表示シンボルの範囲（コントロールの座標）。</summary>
    internal Rect LcdArea => ToView(LcdRegion);
    /// <summary>LCD のドット（240×32）の範囲（コントロールの座標）。</summary>
    internal Rect DotArea => ToView(DotRegion);
    /// <summary>仮想の座標の点を、コントロールの座標にする。</summary>
    /// <param name="x">仮想の座標の x。</param>
    /// <param name="y">仮想の座標の y。</param>
    /// <returns>コントロールの座標の点。</returns>
    internal Point ToView(double x, double y) => new(Ox + x * Zoom, Oy + y * Zoom);

    // --- The mouse -------------------------------------------------------------
    /// <summary>コントロールの座標の点にあるキーを返す。</summary>
    /// <param name="at">コントロールの座標の点。</param>
    /// <returns>そこにあるキー。キーがないときと、画面だけの表示では <c>null</c>。</returns>
    Key? KeyAt(Point at) {
        if (screenOnly)
            return null;
        var onCanvas = new System.Drawing.PointF((float)((at.X - Ox) / Zoom), (float)((at.Y - Oy) / Zoom));
        foreach (var k in Keys)
            if (k.Bounds.Contains(onCanvas))
                return k;
        return null;
    }
    /// <summary>表示している絵の範囲。本体だけならケースの外形、画面だけなら全体。</summary>
    internal Rect PictureArea => screenOnly ? new Rect(Bounds.Size) : ToView(Paint.Of(PocketLayout.Outline(IsWide)));
    /// <summary>点が絵のどの端にあるか（端でなければ null）。キーの上は端にしない。</summary>
    /// <remarks>
    /// 端の幅はコントロールの座標で倍率の 6 倍（3〜8 に収める）。角はその2倍まで角として扱う。<see cref="Resizable"/> でなければ
    /// いつも null。
    /// </remarks>
    /// <param name="p">コントロールの座標の点。</param>
    /// <returns>端の向き（回した絵では、画面で見たときの向き）。絵の外、キーの上、端でないときは <c>null</c>。</returns>
    internal WindowEdge? EdgeAt(Point p) => UnturnedEdgeAt(p) is { } e ? Clockwise[(Array.IndexOf(Clockwise, e) + 2 * Quarter) % 8] : null;
    /// <summary>右回りに並べた端の向き（右へ 90 度回すと 2 つ先になる）。</summary>
    static readonly WindowEdge[] Clockwise = [
        WindowEdge.North, WindowEdge.NorthEast, WindowEdge.East, WindowEdge.SouthEast,
        WindowEdge.South, WindowEdge.SouthWest, WindowEdge.West, WindowEdge.NorthWest
    ];
    /// <summary>回す前の絵で、点がどの端にあるか（<see cref="EdgeAt"/>）。</summary>
    /// <param name="p">コントロールの座標の点。</param>
    /// <returns>端の向き（なければ null）。</returns>
    WindowEdge? UnturnedEdgeAt(Point p) {
        if (!Resizable)
            return null;
        var area = PictureArea;
        if (!area.Contains(p) || KeyAt(p) is not null)
            return null;
        // A side is grabbed within the edge's width; a corner reaches twice as far along the sides.
        // 辺は edge の幅の中でつかめる。角は辺に沿って、その2倍まで角として扱う。
        double edge = Math.Max(3, Math.Min(8, 6 * Zoom)), corner = edge * 2;
        bool left = p.X < area.Left + edge, right = p.X >= area.Right - edge;
        bool top = p.Y < area.Top + edge, bottom = p.Y >= area.Bottom - edge;
        bool nearLeft = p.X < area.Left + corner, nearRight = p.X >= area.Right - corner;
        bool nearTop = p.Y < area.Top + corner, nearBottom = p.Y >= area.Bottom - corner;
        if ((top && nearLeft) || (left && nearTop))
            return WindowEdge.NorthWest;
        if ((top && nearRight) || (right && nearTop))
            return WindowEdge.NorthEast;
        if ((bottom && nearLeft) || (left && nearBottom))
            return WindowEdge.SouthWest;
        if ((bottom && nearRight) || (right && nearBottom))
            return WindowEdge.SouthEast;
        if (left)
            return WindowEdge.West;
        if (right)
            return WindowEdge.East;
        if (top)
            return WindowEdge.North;
        return bottom ? WindowEdge.South : null;
    }
    /// <summary>キーの上のマウスカーソル。</summary>
    static readonly Cursor Hand = new(StandardCursorType.Hand);
    /// <summary>絵の端ごとの、大きさを変えるマウスカーソル。</summary>
    static readonly Dictionary<WindowEdge, Cursor> Edges = new() {
        [WindowEdge.West] = new(StandardCursorType.LeftSide),
        [WindowEdge.East] = new(StandardCursorType.RightSide),
        [WindowEdge.North] = new(StandardCursorType.TopSide),
        [WindowEdge.South] = new(StandardCursorType.BottomSide),
        [WindowEdge.NorthWest] = new(StandardCursorType.TopLeftCorner),
        [WindowEdge.NorthEast] = new(StandardCursorType.TopRightCorner),
        [WindowEdge.SouthWest] = new(StandardCursorType.BottomLeftCorner),
        [WindowEdge.SouthEast] = new(StandardCursorType.BottomRightCorner)
    };
    /// <summary>キーのない所で左ボタンを押したときの引数と点（ドラッグになるかを見ている間だけ。なければ null）。</summary>
    (PointerPressedEventArgs Args, Point At)? dragFrom;
    /// <summary>
    /// 左ボタンを押したとき：キーの上なら <see cref="KeyClicked"/>、ダブルクリックなら <see cref="BackgroundDoubleClicked"/>、
    /// 絵の端なら <see cref="EdgeDragged"/> を知らせる。ほかはドラッグになるかを見始める。
    /// </summary>
    /// <param name="e">押したときの引数。</param>
    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        Focus();
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var at = e.GetPosition(this);
        if (KeyAt(at) is Key k) {
            dragFrom = null;
            pressedKey = (k.Id, Environment.TickCount64);
            KeyClicked?.Invoke(k.Id, e.KeyModifiers);
            e.Handled = true;
            return;
        }
        if (e.ClickCount % 2 == 0) {
            dragFrom = null;
            BackgroundDoubleClicked?.Invoke();
            return;
        }
        if (EdgeAt(at) is WindowEdge edge) {
            EdgeDragged?.Invoke(edge, e);
            return;
        }
        dragFrom = (e, at);
    }
    /// <summary>
    /// マウスカーソルをキーの上なら手、端なら大きさを変える形にする。押した所から <see cref="DragStart"/> より
    /// 遠くへ動いたら <see cref="BackgroundDragged"/> を知らせる。
    /// </summary>
    /// <param name="e">動いたときの引数。</param>
    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        Cursor = KeyAt(at) is not null ? Hand : EdgeAt(at) is WindowEdge edge ? Edges[edge] : null;
        // Past a small distance, so that a double-click still reads as one.
        if (dragFrom is { } from && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            && (Math.Abs(at.X - from.At.X) > DragStart || Math.Abs(at.Y - from.At.Y) > DragStart)) {
            dragFrom = null;
            BackgroundDragged?.Invoke(from.Args);
        }
    }
    /// <summary>ボタンを押したまま、これより遠く動かしたらドラッグとする（ピクセル）。</summary>
    const double DragStart = 4;
    /// <summary>ボタンを離したら、ドラッグになるかを見るのをやめる。</summary>
    /// <param name="e">離したときの引数。</param>
    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        dragFrom = null;
        if (pressedKey is { } key) {
            pressedKey = null;
            KeyReleased?.Invoke(key.Id, Environment.TickCount64 - key.At);
        }
    }

    // --- The LCD ---------------------------------------------------------------
    /// <summary>
    /// 表示シンボルの値（e500_symbols の 0・4・5・6 番。本体がなければすべて 0）。
    /// 0・4・5 番は <see cref="LcdGlass.Legends"/> に渡し、6 番のビット 0 は BATT。
    /// </summary>
    (int, int, int, int) Symbols => Core is null
        ? (0, 0, 0, 0)
        : (Native.e500_symbols(Core.Handle, 0), Native.e500_symbols(Core.Handle, 4),
            Native.e500_symbols(Core.Handle, 5), Native.e500_symbols(Core.Handle, 6));
    /// <summary>前に描かせたドットの濃さ（変わったかを比べる）。</summary>
    readonly byte[] shown = new byte[240 * 32];
    /// <summary>前に描かせた表示シンボル。</summary>
    (int, int, int, int) shownSymbols;
    /// <summary>一度でも LCD を描かせたか。</summary>
    bool shownAny;
    /// <summary>LCD を描き直させた回数（テスト用）。</summary>
    internal int LcdRepaints;
    /// <summary>テスト用：ドットの濃さ（0〜255）。</summary>
    /// <param name="index">ドットの番号（行 × 240 + 列）。</param>
    /// <returns>そのドットの濃さ（0〜255）。</returns>
    internal byte TestShade(int index) => motion.Shade[index];
    /// <summary>テスト用：今滑っているドットの数。</summary>
    internal int TestSliding => motion.Slides.Count;
    /// <summary>LCD を読み直したあとに呼ぶ：ドットか表示シンボルが変わっていれば、それだけを描き直させる。</summary>
    /// <remarks>時刻は本体の時間（速度を変えたり止めたりしても、残像は本体と同じに進む）。<see cref="Core.Refresh"/> のあとに呼ぶ。</remarks>
    /// <returns>残像のドットがまだ変わっている途中か（途中なら、次のコマでも呼ぶ）</returns>
    internal bool UpdateLcd() => UpdateLcd((Core?.Cycles ?? 0) / (double)Session.CpuHz);
    /// <summary>UpdateLcd を、時刻 now（秒）のこととして行う（テストが時刻を決める）。</summary>
    /// <param name="now">今の時刻（秒。前の呼び出しより後）。</param>
    /// <returns>残像のドットがまだ変わっている途中か。本体がなければ <c>false</c>。</returns>
    internal bool UpdateLcd(double now) {
        if (Core is null)
            return false;
        bool settling = motion.Settle(now, Core.Duty, Core.Scan, Core.IsE650Family);
        var symbols = Symbols;
        if (!shownAny || symbols != shownSymbols) {
            shownSymbols = symbols;
            symbolLayer.InvalidateVisual();
        }
        if (shownAny && !motion.OffsetsChanged && motion.Shade.AsSpan().SequenceEqual(shown))
            return settling;
        motion.Shade.CopyTo(shown, 0);
        shownAny = true;
        LcdRepaints++;
        dotLayer.InvalidateVisual();
        return settling;
    }
    /// <summary>LCD のドットの絵（画面の実際のピクセルの大きさ。大きさが変われば作り直す）。</summary>
    WriteableBitmap? picture, framePicture;
    /// <summary>ドットの濃さから、LCD の絵のピクセルを作るもの（frameReal は録画の1コマ用）。</summary>
    readonly RealLcd real = new(), frameReal = new();
    // The pixels are worked out at the screen's own resolution and drawn one to
    // one: scaled by the system, the gaps between the dots would come out uneven.
    /// <summary>LCD の 240×32 ドットを、画面の実際のピクセルで作って等倍で描く。</summary>
    /// <remarks>
    /// 本体がなければ「ROMを開いてください」と書く。リアル表示は、1ドットに1ピクセル以上あるときだけ
    /// ドットのすき間をあける。ピクセルが変わったときだけビットマップに写す。
    /// </remarks>
    /// <param name="g">描く先（ドットの1枚）。</param>
    void DrawDots(DrawingContext g) {
        var (lit, unlit, _) = Colours;
        if (Core is null) {
            using (g.PushTransform(Transform))
                Paint.TextAt(g, L.T("ROMを開いてください", "Open a ROM"), DotRegion.X + 6, DotRegion.Y + 10, 12, lit);
            return;
        }
        double scaling = frameSize is null ? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1 : 1;
        var lcd = frameSize is null ? real : frameReal;
        ref var bitmap = ref frameSize is null ? ref picture : ref framePicture;
        var area = ToView(DotRegion);
        // The dots' place in the screen's own pixels.
        // ドットの範囲（画面の実際のピクセル）。
        var pixels = new PixelRect(
            (int)Math.Round(area.X * scaling),
            (int)Math.Round(area.Y * scaling),
            Math.Max(1, (int)Math.Round(area.Width * scaling)),
            Math.Max(1, (int)Math.Round(area.Height * scaling)));
        bool spaced = realLcd && PokeCom.RealLcd.Fits(pixels.Width, pixels.Height);
        var drawLit = System.Drawing.Color.FromArgb(lit.R, lit.G, lit.B);
        var drawUnlit = System.Drawing.Color.FromArgb(unlit.A, unlit.R, unlit.G, unlit.B);
        bool changed = lcd.Update(pixels.Width, pixels.Height, drawLit, drawUnlit, spaced, motion.Shade, motion.Slides);
        if (bitmap is null || bitmap.PixelSize != pixels.Size) {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(pixels.Size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            changed = true;
        }
        if (changed) {
            using var frame = bitmap.Lock();
            for (int y = 0; y < pixels.Height; y++)
                Marshal.Copy(lcd.Argb, y * pixels.Width, frame.Address + y * frame.RowBytes, pixels.Width);
        }
        var source = new Rect(0, 0, pixels.Width, pixels.Height);
        var target = new Rect(pixels.X / scaling, pixels.Y / scaling, pixels.Width / scaling, pixels.Height / scaling);
        g.DrawImage(bitmap, source, target);
    }
    /// <summary>仮想の座標からコントロールの座標への変換（<see cref="Zoom"/> 倍してから <see cref="Ox"/>, <see cref="Oy"/> だけずらす）。</summary>
    Matrix Transform => Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(Ox, Oy);
    /// <summary>LCD の表示シンボル（BUSY・RUN・DEG・CAPS・カナ・BATT など）を、点灯していれば濃く、消えていれば薄く描く。</summary>
    /// <param name="g">描く先（表示シンボルの1枚）。</param>
    void DrawSymbolLayer(DrawingContext g) {
        var (lit, _, off) = Colours;
        var (s0, s4, s5, s6) = Symbols;
        using var _t = g.PushTransform(Transform);
        var dots = DotRegion;
        double pixelX = dots.X, pixelY = dots.Y, dotW = dots.Width / 240, dotH = dots.Height / 32;
        double cap = LcdGlass.CapDots * dotH;
        double previousFrom = 0, previousAt = 0;
        foreach (var legend in LcdGlass.Legends(s0, s4, s5)) {
            double at = legend.Joined
                ? previousAt + (legend.From - previousFrom) * dotW
                : pixelX + legend.From * dotW;
            double middle = pixelY + legend.Row * dotH;
            double right = at + (legend.To - legend.From) * dotW;
            var colour = (legend.Value & legend.Mask) != 0 ? lit : off;
            Paint.Lettering(g, legend.Name, at, right, middle - cap / 2, middle + cap / 2, colour);
            previousFrom = legend.From;
            previousAt = at;
        }
        double battX = pixelX + 219.7 * dotW, battMiddle = pixelY + LcdGlass.LowerRow * dotH;
        var battery = Paint.Solid((s6 & 1) != 0 ? lit : off);
        g.FillRectangle(battery, new Rect(battX, battMiddle - 1.6 * dotH, 15.9 * dotW, 3.2 * dotH));
        g.FillRectangle(battery, new Rect(battX - 1.3 * dotW, battMiddle - 0.67 * dotH, 1.3 * dotW + 0.6, 1.34 * dotH));
        Paint.Lettering(g, "BATT", battX + 2.4 * dotW, battX + 14.2 * dotW, battMiddle - cap / 2, battMiddle + cap / 2,
            Paint.Of(LcdGlass.Glass));
    }

    // --- The case ----------------------------------------------------------------
    /// <summary>不透明な色を作る。</summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <returns>作った色。</returns>
    static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    // The coloured lettering: the medians of the photographs of three PC-E650 cases.
    /// <summary>
    /// キーの文字の色：Lettering はふつうの白、GreenText・GoldText・RedText はキーに色を付けない外観で使う色付きの文字、
    /// Pressed は押したキーの面の色。
    /// </summary>
    static readonly Color Lettering = Rgb(244, 244, 240),
        GreenText = Rgb(180, 250, 225), GoldText = Rgb(248, 236, 176), RedText = Rgb(232, 140, 140),
        Pressed = Rgb(104, 147, 128);
    /// <summary>System.Drawing の色を、Avalonia の色にする（<see cref="Paint.Of(System.Drawing.Color)"/>）。</summary>
    /// <param name="c">外観の色。</param>
    /// <returns>同じ色。</returns>
    Color Of(System.Drawing.Color c) => Paint.Of(c);
    /// <summary>LCD のガラスの範囲（仮想の座標）と、上端・下端の色。</summary>
    (Rect Rect, Color Top, Color Bottom) GlassPanel {
        get {
            var p = PocketLayout.GlassPanel(IsWide);
            return (Paint.Of(p.Rect), Paint.Of(p.Top), Paint.Of(p.Bottom));
        }
    }
    /// <summary>ケースの1枚を描く：本体、PLAY BACK の枠、キー。画面だけの表示ならガラスの色で全体を塗る。</summary>
    /// <param name="g">描く先（ケースの1枚）。</param>
    void DrawCase(DrawingContext g) {
        using var _t = g.PushTransform(Transform);
        if (screenOnly) {
            // The glass alone, square and out to the edges.
            var (glass, top, bottom) = GlassPanel;
            var view = frameSize ?? Bounds.Size;
            var wholeView = new Rect(-Ox / Zoom, -Oy / Zoom, view.Width / Zoom, view.Height / Zoom);
            g.FillRectangle(Paint.Gradient(glass, top, bottom), wholeView);
            return;
        }
        DrawBody(g);
        DrawTransportFrame(g);
        foreach (var k in Keys)
            DrawKey(g, k);
    }
    /// <summary>2色のグラデーションで塗った角丸の四角を描く。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="r">四角の範囲。</param>
    /// <param name="radius">角の半径。</param>
    /// <param name="from">上端（左端）の色。</param>
    /// <param name="to">下端（右端）の色。</param>
    /// <param name="across"><c>true</c> なら左から右へ変わる。</param>
    /// <param name="pen">縁の線（null なら引かない）。</param>
    static void Box(DrawingContext g, Rect r, double radius, Color from, Color to, bool across = false, IPen? pen = null) =>
        Paint.Rounded(g, Paint.Gradient(r, from, to, across), pen, r, radius);
    /// <summary>縦のグラデーション（位置 0〜1 と色の組）。</summary>
    /// <param name="r">グラデーションをかける範囲（上端が 0、下端が 1）。</param>
    /// <param name="stops">位置（0〜1）と色の組。</param>
    /// <returns>作ったブラシ。</returns>
    static IBrush Stops(Rect r, params (double At, Color Colour)[] stops) {
        var brush = new LinearGradientBrush {
            StartPoint = new RelativePoint(r.TopLeft, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(r.BottomLeft, RelativeUnit.Absolute)
        };
        foreach (var (at, colour) in stops)
            brush.GradientStops.Add(new GradientStop(colour, at));
        return brush;
    }
    /// <summary>浮き出た線（暗い線と明るい線の組）。</summary>
    /// <remarks>横の線なら明るい線を1下に、縦の線なら1右に引く。</remarks>
    /// <param name="g">描く先。</param>
    /// <param name="body">ケースの色（これより暗い線と明るい線を引く）。</param>
    /// <param name="a">線の始まり。</param>
    /// <param name="b">線の終わり。</param>
    static void Ridge(DrawingContext g, Color body, Point a, Point b) {
        bool across = a.Y == b.Y;
        var step = across ? new Vector(0, 1) : new Vector(1, 0);
        g.DrawLine(Paint.Pen(Paint.Shade(body, -0.32), 1), a, b);
        g.DrawLine(Paint.Pen(Paint.Shade(body, 0.16), 0.8), a + step, b + step);
    }
    /// <summary>ケース、刻印、LCD の枠とガラスを描く。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    void DrawBody(DrawingContext g) {
        var o = Paint.Of(PocketLayout.Outline(IsWide));
        Color body = Of(look.Body), low = Of(look.BodyLow), name = Of(look.Name);
        double radius = IsWide ? 14 : 12;
        Paint.Rounded(g, Paint.Solid(Paint.Shade(low, -0.4)), null, o, radius);
        var bodyFill = Stops(o, (0, body), (0.6, Paint.Shade(body, -0.03)), (1, low));
        Paint.Rounded(g, bodyFill, null, new Rect(o.X + 0.8, o.Y + 0.4, o.Width - 1.6, o.Height - 1.8), radius - 1);
        // The top of the case (and the lid's hinge bar) is the case's own colour.
        if (IsWide)
            DrawHinge(g, o, body, name);
        else
            DrawBand(g, o, body, name);
        // The LCD sits in a black bezel; on the PC-E500 case, ruled at both ends.
        var bezel = Paint.Of(PocketLayout.Bezel(IsWide));
        var bezelColour = Of(look.Bezel);
        var bezelRim = new Rect(bezel.X - 0.6, bezel.Y - 0.6, bezel.Width + 1.2, bezel.Height + 1.8);
        Paint.Rounded(g, Paint.Solid(Paint.Shade(body, 0.12)), null, bezelRim, 5);
        Paint.Rounded(g, Stops(bezel, (0, Paint.Shade(bezelColour, -0.1)), (1, bezelColour)),
            Paint.Pen(Paint.Shade(bezelColour, -0.55), 0.8), bezel, 4.5);
        var (glass, glassTop, glassBottom) = GlassPanel;
        if (!look.BezelLines.IsEmpty) {
            var rule = Paint.Pen(Of(look.BezelLines), 0.9);
            for (int i = 0; i < 7; i++) {
                double y = 114 + i * 10.15;
                g.DrawLine(rule, new(bezel.X + 1.5, y), new(glass.X - 2, y));
                g.DrawLine(rule, new(glass.Right + 2, y), new(bezel.Right - 1.5, y));
            }
        }
        var glassRim = new Rect(glass.X - 1, glass.Y - 1, glass.Width + 2, glass.Height + 2);
        Paint.Rounded(g, Paint.Solid(Paint.Shade(bezelColour, -0.6)), null, glassRim, 2.5);
        Box(g, glass, 2, glassTop, glassBottom);
        // A row of small marks under the dots, one in six columns.
        var dots = DotRegion;
        double dotW = dots.Width / 240;
        var mark = Paint.Solid(Rgb(196, 198, 194));
        double markY = glass.Bottom + (IsWide ? 2.4 : 3.8);
        for (int i = 0; i < 40; i++)
            g.FillRectangle(mark, new Rect(dots.X + (6 * i + 2.5) * dotW, markY, dotW * 1.1, 1.1));
        if (look.Model == "PC-U6000")
            Paint.Lettering(g, "UNIV.TOOL", 445, 487, 75, 80.5, Of(look.Marks), false);
        // The keyboard is in two parts, and the PC-E500 case steps down under the function keys.
        if (IsWide)
            Ridge(g, body, new(550, 62), new(550, o.Bottom - 3));
        else {
            Ridge(g, body, new(498, 60), new(498, 386));
            Ridge(g, body, new(498, 199), new(766, 199));
        }
    }
    /// <summary>PC-E500 の形のケースの上の帯と刻印。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="o">ケースの外形。</param>
    /// <param name="body">ケースの色。</param>
    /// <param name="name">刻印（SHARP、POCKET COMPUTER、型番）の色。</param>
    void DrawBand(DrawingContext g, Rect o, Color body, Color name) {
        var top = new Rect(o.X + 0.8, o.Y + 0.4, o.Width - 1.6, 34.6);
        // Rounded at the top only: below, it runs into the case.
        var shade = Stops(top, (0, Paint.Shade(body, 0.06)), (0.5, body), (1, Paint.Shade(body, -0.05)));
        Paint.Rounded(g, shade, null, top, 11);
        g.FillRectangle(shade, new Rect(top.X, top.Y + top.Height / 2, top.Width, top.Height / 2));
        var groove = new Rect(top.X, 47.5, top.Width, 10);
        g.FillRectangle(Stops(groove, (0, Paint.Shade(body, -0.35)), (0.15, Paint.Shade(body, -0.18)), (1, body)), groove);
        g.DrawLine(Paint.Pen(Paint.Shade(body, 0.18), 0.8), new(top.X + 4, 57.5), new(top.Right - 4, 57.5));
        // Heights are from the groove under the band: the photographs, fitted on the keys,
        // lean, and the band's lettering is level.
        CaseArt.Draw(g, CaseArt.Sharp, CaseArt.SharpWidth, 33.6, 130.3, 25.4, 38.9, name);
        Paint.Lettering(g, "POCKET", 148.4, 187.5, 31.9, 39.5, name, false, Grow);
        Paint.Lettering(g, "COMPUTER", 192.3, 247, 31.9, 39.5, name, false, Grow);
        // The PC-E500 and PC-E500BL(PJ) are lettered wider than the PC-E550.
        if (look.Model is "PC-E500" or "PC-E500BL(PJ)")
            DrawModelName(g, 258.2, 31.7, 39.5, 45.1, "PC-E500", name);
        else
            DrawModelName(g, 258, 31.7, 39.5, 40.6, "PC-E550", name);
        // The PC-E500's ENGINEER SOFTWARE is printed pale cream, the PC-E500BL(PJ)'s faint.
        var engineer = look.Model == "PC-E500BL(PJ)" ? Paint.Shade(body, 0.24) : Rgb(218, 208, 174);
        switch (look.Model) {
            case "PC-E500" or "PC-E500BL(PJ)":
                // Faint on the PC-E500BL(PJ).
                DrawEngineer(g, 544.5, 20.7, engineer,
                    [("ENGINEER", 0, 84.8), ("SOFTWARE", 96.2, 195.5)],
                    [("SCIENTIFIC", 0.4, 50.7), ("CONSTANTS", 56.3, 113.9), ("AND", 119.7, 138.3), ("FORMULAS", 143.9, 195.5)]);
                if (look.Model == "PC-E500BL(PJ)") {
                    g.DrawEllipse(Paint.Solid(Rgb(250, 250, 248)), null, new Point(343.6, 33.2), 30.5, 12.5);
                    CaseArt.Draw(g, CaseArt.Pj, CaseArt.PjWidth, 332.4, 354.9, 22.6, 43.4, Rgb(222, 38, 48));
                }
                break;
            case "PC-E550":
                // ENGINEER SOFTWARE and 64kB are printed brown, unlike the rest.
                var brown = Rgb(72, 52, 38);
                DrawEngineer(g, 466.1, 21.6, brown,
                    [("ENGINEER", 0, 84.7), ("SOFTWARE", 94.9, 194.4)],
                    [("SCIENTIFIC", 0.5, 50.4), ("CONSTANTS", 55.9, 113.4), ("AND", 118, 137.4), ("FORMULAS", 142.7, 194.7)]);
                CaseArt.Draw(g, CaseArt.Kb64Small, CaseArt.Kb64SmallWidth, 668, 739.4, 22.3, 40.4, brown);
                break;
            case "PC-1490UII":
                CaseArt.Draw(g, CaseArt.Kb64, CaseArt.Kb64Width, 564.5, 628.6, 24.7, 40.7, name);
                CaseArt.Draw(g, CaseArt.UnivTool, CaseArt.UnivToolWidth, 643.9, 739, 20.5, 44.6, name);
                break;
            case "PC-1480U" or "PC-1490U":
                CaseArt.Draw(g, CaseArt.Coop, CaseArt.CoopWidth, 682.8, 736.5, 17.6, 43.4, name);
                break;
        }
    }
    /// <summary>
    /// ENGINEER SOFTWARE と SCIENTIFIC CONSTANTS AND FORMULAS の 2 行を、写真で測った語の位置（left からの距離）に描く。
    /// top は 1 行目の上端。
    /// </summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="left">語の位置の基準になる左端。</param>
    /// <param name="top">1 行目の上端。</param>
    /// <param name="colour">文字の色。</param>
    /// <param name="first">1 行目の語と、その左端・右端（left からの距離）。</param>
    /// <param name="second">2 行目の語と、その左端・右端（left からの距離）。</param>
    static void DrawEngineer(DrawingContext g, double left, double top, Color colour,
        (string Word, double From, double To)[] first, (string Word, double From, double To)[] second) {
        foreach (var (word, from, to) in first)
            Paint.Lettering(g, Paint.RoundMark + word, left + from, left + to, top, top + 9.6, colour, false, 0.15);
        // The second line is smaller and a little heavier.
        foreach (var (word, from, to) in second)
            Paint.Lettering(g, Paint.RoundMark + word, left + from, left + to, top + 12.05, top + 19.55, colour, false, 0.3);
    }
    // POCKET COMPUTER and the model are a little heavier than the regular face.
    /// <summary>POCKET COMPUTER と型番の字に足す縁の太さ（<see cref="Paint.Lettering"/> の grow）。</summary>
    const double Grow = 0.25;
    /// <summary>型番を、測った型番 measured の幅 width に合わせた字幅で描く（PC-1490UII の II はローマ数字の形）。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="left">左端。</param>
    /// <param name="top">大文字の上端。</param>
    /// <param name="bottom">大文字の下端。</param>
    /// <param name="width">写真で測った <paramref name="measured"/> の幅。</param>
    /// <param name="measured">幅を測った型番。</param>
    /// <param name="name">文字の色。</param>
    void DrawModelName(
        DrawingContext g, double left, double top, double bottom, double width, string measured, Color name) {
        // The PC-E500BL(PJ) is lettered PC-E500, with its PJ mark beside.
        string text = look.Model switch {
            "PC-1490UII" => "PC-1490U",
            "PC-E500BL(PJ)" => "PC-E500",
            _ => look.Model
        };
        double right = left + width * Paint.InkRatio(text, measured, false);
        Paint.Lettering(g, text, left, right, top, bottom, name, false, Grow);
        if (look.Model != "PC-1490UII")
            return;
        // Ⅱ: two strokes between a bar above and a bar below.
        double x = right + 1.6, w = (bottom - top) * 0.62;
        var pen = Paint.Pen(name, 1);
        g.DrawLine(pen, new(x, top + 0.5), new(x + w, top + 0.5));
        g.DrawLine(pen, new(x, bottom - 0.5), new(x + w, bottom - 0.5));
        g.DrawLine(pen, new(x + w * 0.3, top + 0.5), new(x + w * 0.3, bottom - 0.5));
        g.DrawLine(pen, new(x + w * 0.7, top + 0.5), new(x + w * 0.7, bottom - 0.5));
    }
    /// <summary>ふたの付くケースの蝶番の棒、留め具、刻印。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="o">ケースの外形。</param>
    /// <param name="body">ケースの色。</param>
    /// <param name="name">刻印の色。</param>
    void DrawHinge(DrawingContext g, Rect o, Color body, Color name) {
        var bar = new Rect(o.X, o.Y, o.Width, 46);
        var barFill = Stops(bar,
            (0, Paint.Shade(body, -0.08)), (0.3, Paint.Shade(body, 0.14)), (0.7, body), (1, Paint.Shade(body, -0.25)));
        Paint.Rounded(g, barFill, null, bar, 10);
        // The bar's ends turn on the lid; a little darker.
        var end = Stops(bar, (0, Paint.Shade(body, -0.3)), (0.3, Paint.Shade(body, 0.02)), (1, Paint.Shade(body, -0.5)));
        Paint.Rounded(g, end, null, new Rect(o.X, o.Y, 12, 46), 8);
        Paint.Rounded(g, end, null, new Rect(o.Right - 12, o.Y, 12, 46), 8);
        var underBar = Stops(new Rect(o.X, 48, o.Width, 5), (0, Paint.Shade(body, -0.45)), (1, body));
        g.FillRectangle(underBar, new Rect(o.X + 3, 48, o.Width - 6, 5));
        // The latch that holds the lid shut, and the arrow beside it.
        Paint.Rounded(g, Paint.Solid(Paint.Shade(body, -0.55)), null, new Rect(33, 11.5, 19, 17.5), 2.5);
        var latch = new Rect(35, 13.5, 13, 13.5);
        Paint.Rounded(g, Stops(latch, (0, Paint.Shade(body, -0.2)), (1, Paint.Shade(body, -0.45))), null, latch, 2);
        Triangle(g, Paint.Solid(Paint.Shade(body, 0.35)), new(62, 19), new(67, 21.5), new(62, 24));
        CaseArt.Draw(g, CaseArt.Sharp, CaseArt.SharpWidth, 93, 186.7, 22.6, 35.6, name);
        Paint.Lettering(g, "POCKET", 205.4, 243, 28.2, 34.9, name, false, Grow);
        Paint.Lettering(g, "COMPUTER", 248, 299.9, 28.2, 34.9, name, false, Grow);
        // The PC-U6000 is lettered a little wider than the PC-E650.
        if (look.Model == "PC-U6000")
            DrawModelName(g, 312.7, 28.2, 34.9, 47.7, "PC-U6000", name);
        else
            DrawModelName(g, 312.7, 28.2, 34.9, 39.3, "PC-E650", name);
        if (look.Model == "PC-E650")
            CaseArt.Draw(g, CaseArt.Kb64, CaseArt.Kb64Width, 725, 782.7, 21, 36.5, name);
        else if (look.Model == "PC-E500S")
            Paint.Lettering(g, "32KB", 725, 782.7, 21, 36.5, name);
    }
    /// <summary>◀ ▶ キーを囲む「PLAY BACK」の枠を描く。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    void DrawTransportFrame(DrawingContext g) {
        var f = Paint.Of(PocketLayout.TransportFrame(IsWide));
        double x = f.X, w = f.Width, top = f.Y, bottom = f.Bottom, cap = IsWide ? 6.8 : 6.3;
        var colour = Of(look.Marks);
        var pen = Paint.Pen(colour, 1);
        g.DrawLine(pen, new(x, top), new(x, bottom));
        g.DrawLine(pen, new(x, bottom), new(x + w, bottom));
        g.DrawLine(pen, new(x + w, bottom), new(x + w, top));
        double[] words = IsWide ? [0.1, 0.375, 0.46, 0.9] : [0.107, 0.487, 0.514, 0.889];
        g.DrawLine(pen, new(x, top), new(x + w * words[0] - 1.5, top));
        g.DrawLine(pen, new(x + w * words[3] + 1.5, top), new(x + w, top));
        Paint.Lettering(g, "PLAY", x + w * words[0], x + w * words[1], top - cap / 2, top + cap / 2, colour, false);
        Paint.Lettering(g, "BACK", x + w * words[2], x + w * words[3], top - cap / 2, top + cap / 2, colour, false);
    }
    /// <summary>点を順に結ぶ折れ線を描く（閉じない）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="pen">線。</param>
    /// <param name="points">結ぶ点（2つ以上）。</param>
    static void Lines(DrawingContext g, IPen pen, params Point[] points) {
        for (int i = 1; i < points.Length; i++)
            g.DrawLine(pen, points[i - 1], points[i]);
    }
    /// <summary>塗った三角を描く。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="brush">塗り。</param>
    /// <param name="a">1つ目の頂点。</param>
    /// <param name="b">2つ目の頂点。</param>
    /// <param name="c">3つ目の頂点。</param>
    static void Triangle(DrawingContext g, IBrush brush, Point a, Point b, Point c) {
        var shape = new StreamGeometry();
        using (var s = shape.Open()) {
            s.BeginFigure(a, true);
            s.LineTo(b);
            s.LineTo(c);
            s.EndFigure(true);
        }
        g.DrawGeometry(brush, null, shape);
    }
    /// <summary>キーの面の色。</summary>
    /// <remarks>Style（0 文字キー、1 PF キー、2 SHIFT・2ndF、3 緑のキー、4 ENTER、5 C・CE、6 数字キー、8 機能のキー、9 関数キー）と外観で決まる。</remarks>
    /// <param name="k">キー。</param>
    /// <returns>面の色。</returns>
    Color FaceOf(Key k) => k.Style switch {
        0 => Of(look.Letter),
        1 => Of(look.Pf),
        4 or 8 => Of(look.Small),
        9 => Of(look.Fn),
        6 => Of(look.Num),
        2 => look.ColouredKeys ? Of(look.Gold) : Of(look.Small),
        3 => look.ColouredKeys ? Of(look.Green) : Of(look.Small),
        5 => look.ColouredKeys ? Of(look.Red) : Of(look.Fn),
        _ => Of(look.Small)
    };
    /// <summary>キートップの文字の色。</summary>
    /// <param name="k">キー。</param>
    /// <returns>文字の色。</returns>
    Color TextOf(Key k) => k.Style switch {
        2 => look.ColouredKeys ? Paint.Shade(Of(look.Gold), -0.76) : GoldText,
        3 => look.ColouredKeys ? Lettering : GreenText,
        5 => look.ColouredKeys ? Lettering : RedText,
        _ => Lettering
    };
    /// <summary>キーの形（ENTER は左上が欠けた L の形）。</summary>
    /// <param name="k">キー（Style が 4 なら ENTER の形）。</param>
    /// <param name="r">キーの範囲。</param>
    /// <param name="radius">角の半径（ENTER の形では使わない）。</param>
    /// <returns>キーの形。</returns>
    Geometry Shape(Key k, Rect r, double radius) {
        if (k.Style != 4)
            return new RectangleGeometry(r) { RadiusX = radius, RadiusY = radius };
        // The ENTER key is wider at the bottom, where it reaches under the row to its left.
        double notchW = IsWide ? 8 : 7.3, notchH = r.Height * (IsWide ? 0.68 : 0.62);
        var shape = new StreamGeometry();
        using (var s = shape.Open()) {
            s.BeginFigure(new(r.X + notchW, r.Y), true);
            s.LineTo(new(r.Right, r.Y));
            s.LineTo(new(r.Right, r.Bottom));
            s.LineTo(new(r.X, r.Bottom));
            s.LineTo(new(r.X, r.Y + notchH));
            s.LineTo(new(r.X + notchW, r.Y + notchH));
            s.EndFigure(true);
        }
        return shape;
    }
    /// <summary>キーを1つ描く（キーの上・右下の印字を含む）。キーは面と手前の側面からなり、押すと面が下がる。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="k">描くキー（Style が 7 なら RESET 穴）。</param>
    void DrawKey(DrawingContext g, Key k) {
        var at = Paint.Of(k.Bounds);
        bool down = pressed.Contains(k.Id);
        if (k.Style == 7) {
            DrawReset(g, at, down);
            return;
        }
        DrawLegends(g, k, at);
        double side = Math.Clamp(at.Height * 0.12, 1.6, 2.8), radius = k.Style == 6 ? 3 : 2.2;
        double sink = down ? side * 0.7 : 0;
        Color face = FaceOf(k);
        if (down)
            face = Pressed;
        var shadow = new Rect(at.X - 0.5, at.Y + 0.6, at.Width + 1, at.Height + 0.6);
        g.DrawGeometry(Paint.Solid(Color.FromArgb(90, 0, 0, 0)), null, Shape(k, shadow, radius + 0.5));
        g.DrawGeometry(Paint.Solid(Paint.Shade(face, -0.42)), Paint.Pen(Paint.Shade(face, -0.62), 0.5), Shape(k, at, radius));
        var top = new Rect(at.X + 0.5, at.Y + 0.3 + sink, at.Width - 1, at.Height - side - 0.3);
        var topFill = Stops(top, (0, Paint.Shade(face, 0.14)), (0.25, Paint.Shade(face, 0.04)), (1, Paint.Shade(face, -0.04)));
        g.DrawGeometry(topFill, null, Shape(k, top, radius));
        var colour = TextOf(k);
        double cx = top.X + top.Width / 2, cy = top.Y + top.Height / 2, fh = top.Height, fw = top.Width;
        switch (k.Label) {
            case "↵":
                DrawEnter(g, top, colour);
                break;
            case "↕":
                DrawTextKey(g, top, colour);
                break;
            case "◀" or "▶" or "▼" or "▲":
                DrawArrow(g, k.Label, cx, cy, fh, colour);
                break;
            case "↓" or "↑":
                DrawStraightArrow(g, k.Label == "↑", cx, cy, Math.Min(fh * 0.62, fw * 0.4), colour);
                break;
            case "√":
                DrawRoot(g, cx, cy, fh, colour);
                break;
            case "•":
                g.DrawEllipse(Paint.Solid(colour), null, new Point(cx, cy), fh * 0.11, fh * 0.11);
                break;
            default:
                // The lettering is as tall as the key is wide allows, narrowed to fit.
                if (k.Minor.Length > 0) {
                    double main = Math.Min(fw * 0.46, fh * 0.78);
                    Text(g, k.Label, top.X + fw * 0.37, cy, main, colour, 1, fw * 0.5);
                    Text(g, k.Minor, top.X + fw * 0.74, cy + main * 0.08, main * 0.8, colour, 1, fw * 0.3);
                    break;
                }
                bool one = k.Label.Length == 1;
                var (cap, squeeze) = k.Style switch {
                    0 when one => (Math.Min(fw * 0.39, fh * 0.8), 1.0),
                    6 when one => (Math.Min(fw * 0.48, fh * 0.78), 1.0),
                    6 => (Math.Min(fw * 0.4, fh * 0.64), 0.86),
                    1 => (fh * 0.8, 0.92),
                    9 or 5 => (Math.Min(fw * 0.34, fh * 0.7), 0.9),
                    _ => (Math.Min(fw * 0.39, fh * 0.74), 0.8)
                };
                Text(g, k.Label, cx, cy, cap, colour, squeeze, fw * 0.88);
                break;
        }
        if (k.Lower.Length > 0)
            DrawKanaMark(g, k.Lower, at, Of(look.Marks));
    }
    /// <summary>キーの上の印字（SHIFT の文字、関数キーの 2ndF の機能、PF キーの機能名、メモリ）。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="k">キー。</param>
    /// <param name="at">キーの範囲。</param>
    void DrawLegends(DrawingContext g, Key k, Rect at) {
        double cx = at.X + at.Width / 2, big = IsWide ? 1 : 0.94;
        if (k.Shift == "TITLE") {
            // TITLE is printed dark in a light box.
            double y = at.Y - (IsWide ? 8.8 : 7.9);
            var box = new Rect(cx - at.Width * 0.45, y - 4.4, at.Width * 0.9, 8.8);
            g.FillRectangle(Paint.Solid(Of(look.Marks)), box);
            Text(g, "TITLE", cx, y, 6.4, Paint.Shade(Of(look.Body), -0.5), 0.8, box.Width - 1.5, false);
        } else if (k.Style is 9 or 5) {
            Text(g, k.Shift, cx, at.Y - (IsWide ? 8.8 : 7.8), 7.8 * big, Of(look.Science), 0.86, at.Width + 12, IsWide);
        } else if (k.Shift.Length > 0) {
            bool function = k.Style is 3 or 4 || k.Id == "RCL";
            bool white = k.Id is "ON/BRK" or "CAPS" or "KANA" or "CTRL";
            var colour = white ? Of(look.Marks) : function ? Of(look.Function) : Of(look.Legend);
            bool kana = k.Shift.Any(c => c > 255);
            bool letter = k.Style == 0;
            double cap = (letter ? 7.6 : kana ? 6.6 : 7.8) * big;
            double y = at.Y - (IsWide ? (letter ? 8 : 8.8) : (letter ? 6.8 : 7.8));
            Text(g, k.Shift, cx, y, cap, colour, 0.8, at.Width + 14, IsWide && !white);
        }
        if (k.Extra.Length == 0)
            return;
        if (k.Style == 1) {
            double cap = (IsWide ? 8.4 : 8) * (k.Extra.Any(c => c > 255) ? 0.9 : 1);
            Text(g, k.Extra, cx, at.Y - (IsWide ? 10.6 : 8.6), cap, Of(look.PfLabel), 0.92, at.Width + 40, true);
        } else {
            bool drg = k.Extra == "DRG";
            var colour = drg ? Of(look.Function) : Of(look.NumLegend);
            Text(g, k.Extra, cx, at.Y - (IsWide ? 11 : 8.6), 7.4 * big, colour, 0.86, at.Width + 10, !drg);
        }
    }
    /// <summary>RESET の穴と文字。</summary>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="at">穴の範囲。</param>
    /// <param name="down">押した見た目にするか。</param>
    void DrawReset(DrawingContext g, Rect at, bool down) {
        var c = at.Center;
        if (IsWide) {
            Text(g, "RESET", c.X + 0.8, at.Y - 11, 7.4, Of(look.Marks), 0.78, 32, false);
            var body = Of(look.Body);
            g.DrawEllipse(Paint.Solid(Paint.Shade(body, -0.3)), Paint.Pen(Paint.Shade(body, 0.2), 1), c, 7.2, 7.2);
            g.DrawEllipse(Paint.Solid(down ? Pressed : Rgb(24, 26, 26)), null, c, 3.6, 3.6);
        } else {
            Text(g, "RESET", c.X - 1.8, at.Y - 8.4, 7.4, Of(look.Marks), 0.72, 24, false);
            var rim = Paint.Pen(Paint.Shade(Of(look.Body), -0.25), 1);
            g.DrawEllipse(Paint.Solid(down ? Pressed : Rgb(20, 21, 22)), rim, c, 5.4, 5.4);
        }
    }
    /// <summary>上付きの字（⁻¹ ² ³ ˣ ʸ）か。</summary>
    /// <param name="c">調べる字。</param>
    /// <returns>上付きの字なら <c>true</c>。</returns>
    static bool Raised(char c) => c is '⁻' or '¹' or '²' or '³' or 'ˣ' or 'ʸ';
    /// <summary>上付きの字を、同じふつうの字にする（ほかの字はそのまま）。</summary>
    /// <param name="c">字。</param>
    /// <returns>ふつうの字。</returns>
    static char Plain(char c) => c switch {
        '⁻' => '-',
        '¹' => '1',
        '²' => '2',
        '³' => '3',
        'ˣ' => 'x',
        'ʸ' => 'y',
        _ => c
    };
    /// <summary>変数の字を斜体で印字してある文字（その中の英字・θ・π が斜体）。</summary>
    static readonly HashSet<string> MathText = ["eˣ", "10ˣ", "→rθ", "π", "x√y", "→xy", "n!", "1/x", "yˣ", "x²", "x→M"];
    /// <summary>
    /// 印字を中心 (x, y)・大文字の高さ cap で描く。→ は実機の太い矢印にし、上付きの字（⁻¹ ˣ ² ³）は小さく上げ、
    /// 数式の変数の字は斜体にする。幅が most を超えるなら狭めて収める。
    /// </summary>
    /// <remarks>小文字だけの語は大文字の高さの 1.22 倍で描く。</remarks>
    /// <param name="g">描く先（仮想の座標）。</param>
    /// <param name="text">印字。</param>
    /// <param name="x">中心の横の位置。</param>
    /// <param name="y">大文字の縦の中心。</param>
    /// <param name="cap">大文字の高さ。</param>
    /// <param name="colour">文字の色。</param>
    /// <param name="squeeze">横の倍率（斜体の字にはかけない）。</param>
    /// <param name="most">幅の上限。</param>
    /// <param name="bold">太字にするか。</param>
    static void Text(DrawingContext g, string text, double x, double y, double cap, Color colour,
        double squeeze = 0.86, double most = double.MaxValue, bool bold = true) {
        // The cases' lettering has tall small letters: a word in small letters is drawn bigger.
        if (text.Any(char.IsLower) && !text.Any(char.IsUpper))
            cap *= 1.22;
        bool math = MathText.Contains(text);
        if (!math && !text.Any(c => c == '→' || Raised(c))) {
            Paint.Label(g, text, x, y, cap, colour, squeeze, most, bold);
            return;
        }
        var runs = new List<(string Text, bool Raised, bool Arrow, bool Italic)>();
        foreach (char c in text) {
            bool arrow = c == '→', raised = Raised(c), italic = math && char.IsLetter(Plain(c));
            // A character like the run before it joins that run; an arrow is a run of its own.
            // 前のまとまりと同じ種類の字は、そのまとまりに足す。矢印はそれだけで1つのまとまり。
            bool sameAsLast = runs.Count > 0 && !runs[^1].Arrow && runs[^1].Raised == raised && runs[^1].Italic == italic;
            if (!arrow && sameAsLast)
                runs[^1] = (runs[^1].Text + Plain(c), raised, false, italic);
            else
                runs.Add((arrow ? "" : Plain(c).ToString(), raised, arrow, italic));
        }
        runs = runs.Select(r => r.Italic ? (Paint.MathMark + r.Text, r.Raised, r.Arrow, true) : r).ToList();
        // Small は上付きの字の大きさ（cap に対する割合）、Gap はまとまりの間のすき間（cap に対する割合）。
        const double Small = 0.74, Gap = 0.1;
        // まとまり1つの幅（矢印は cap の 0.9 倍、上付きは小さく、斜体でない字は squeeze 倍）。
        double Width((string Text, bool Raised, bool Arrow, bool Italic) r) => r.Arrow
            ? cap * 0.9
            : Paint.InkWidth(r.Text, bold) * cap * (r.Raised ? Small : 1) * (r.Italic ? 1 : squeeze);
        double total = runs.Sum(Width) + Gap * cap * (runs.Count - 1);
        double fit = total > most ? most / total : 1, left = x - total * fit / 2;
        foreach (var r in runs) {
            double w = Width(r) * fit;
            if (r.Arrow)
                FatArrow(g, left, left + w, y, cap, colour);
            else if (r.Raised) {
                double raisedTop = y - cap / 2 - cap * 0.08;
                Paint.Lettering(g, r.Text, left, left + w, raisedTop, raisedTop + cap * Small, colour, bold);
            } else
                Paint.Lettering(g, r.Text, left, left + w, y - cap / 2, y + cap / 2, colour, bold);
            left += w + Gap * cap * fit;
        }
    }
    /// <summary>実機の印字の太い右向きの矢印（➔）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="left">左端。</param>
    /// <param name="right">右端（矢の先）。</param>
    /// <param name="y">縦の中心。</param>
    /// <param name="cap">大文字の高さ（軸と矢じりの太さを決める）。</param>
    /// <param name="colour">色。</param>
    static void FatArrow(DrawingContext g, double left, double right, double y, double cap, Color colour) {
        double w = right - left, bar = cap * 0.24, head = cap * 0.36;
        var brush = Paint.Solid(colour);
        g.FillRectangle(brush, new Rect(left, y - bar / 2, w * 0.5, bar));
        Triangle(g, brush, new(left + w * 0.42, y - head), new(right, y), new(left + w * 0.42, y + head));
    }
    /// <summary>↓ ↑ キーの印字（太い軸の矢印）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="up">上向きなら <c>true</c>。</param>
    /// <param name="cx">中心の x。</param>
    /// <param name="cy">中心の y。</param>
    /// <param name="size">矢印の長さ。</param>
    /// <param name="colour">色。</param>
    static void DrawStraightArrow(DrawingContext g, bool up, double cx, double cy, double size, Color colour) {
        double half = size / 2, shaft = size * 0.12, head = size * 0.42, wing = size * 0.3, dir = up ? -1 : 1;
        var brush = Paint.Solid(colour);
        g.FillRectangle(brush, new Rect(cx - shaft / 2, cy - half + (up ? head * 0.8 : 0), shaft, size - head * 0.8));
        double wingY = cy + dir * (half - head);
        Triangle(g, brush, new(cx, cy + dir * half), new(cx - wing, wingY), new(cx + wing, wingY));
    }
    /// <summary>ENTER の印字（下へ降りて左へ曲がる矢印）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="face">キーの面の範囲。</param>
    /// <param name="colour">色。</param>
    void DrawEnter(DrawingContext g, Rect face, Color colour) {
        // The arrow is drawn on a grid 37 wide and 50 high, laid over the key's face.
        // 矢印は幅 37・高さ 50 の格子で描き、キーの面に合わせて伸ばす。
        double sx = face.Width / 37, sy = face.Height / 50, x = face.X + face.Width * 0.64, y = face.Y + face.Height * 0.14;
        // 格子の点 (dx, dy) を、キーの面の上の点にする。
        Point P(double dx, double dy) => new(x + dx * sx, y + dy * sy);
        Lines(g, Paint.Pen(colour, 1.1),
            P(0, 0), P(0, 25), P(-9, 25), P(-9, 19.5), P(-17, 28.5), P(-9, 37.5), P(-9, 32), P(6, 32), P(6, 0), P(0, 0));
    }
    /// <summary>↕ キーの印字：上向きと下向きの塗った三角を上下にほぼ接して並べた形。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="r">キーの面の範囲。</param>
    /// <param name="colour">色。</param>
    static void DrawTextKey(DrawingContext g, Rect r, Color colour) {
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        double half = r.Height * 0.32, tall = r.Height * 0.3, gap = r.Height * 0.03;
        Triangle(g, Paint.Solid(colour), new(cx, cy - gap - tall), new(cx + half, cy - gap), new(cx - half, cy - gap));
        Triangle(g, Paint.Solid(colour), new(cx - half, cy + gap), new(cx + half, cy + gap), new(cx, cy + gap + tall));
    }
    /// <summary>塗った三角の矢印（◀ ▶ ▼ ▲）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="arrow">"◀"、"▶"、"▼"（ほかは ▲ として描く）。</param>
    /// <param name="cx">中心の x。</param>
    /// <param name="cy">中心の y。</param>
    /// <param name="fh">キーの面の高さ。</param>
    /// <param name="colour">色。</param>
    static void DrawArrow(DrawingContext g, string arrow, double cx, double cy, double fh, Color colour) {
        double a = fh * 0.36, b = fh * 0.3;
        var brush = Paint.Solid(colour);
        switch (arrow) {
            case "◀":
                Triangle(g, brush, new(cx - a, cy), new(cx + a * 0.8, cy - b), new(cx + a * 0.8, cy + b));
                break;
            case "▶":
                Triangle(g, brush, new(cx + a, cy), new(cx - a * 0.8, cy - b), new(cx - a * 0.8, cy + b));
                break;
            case "▼":
                Triangle(g, brush, new(cx, cy + b), new(cx - a, cy - b), new(cx + a, cy - b));
                break;
            default:
                Triangle(g, brush, new(cx, cy - b), new(cx - a, cy + b), new(cx + a, cy + b));
                break;
        }
    }
    /// <summary>√ キーの印字（根号と上の横棒）。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="cx">中心の x。</param>
    /// <param name="cy">中心の y。</param>
    /// <param name="fh">キーの面の高さ。</param>
    /// <param name="colour">色。</param>
    static void DrawRoot(DrawingContext g, double cx, double cy, double fh, Color colour) {
        double h = fh * 0.3;
        var pen = Paint.Pen(colour, 1.3);
        Lines(g, pen,
            new(cx - h * 1.4, cy), new(cx - h * 0.9, cy - h * 0.2), new(cx - h * 0.3, cy + h),
            new(cx + h * 0.3, cy - h), new(cx + h * 1.8, cy - h));
    }
    /// <summary>キーの右下に、かなの句読点（「 」 、 。 ・）を描く。</summary>
    /// <param name="g">描く先。</param>
    /// <param name="mark">"「"、"」"、"、"、"。"（ほかは ・ として描く）。</param>
    /// <param name="r">キーの範囲。</param>
    /// <param name="colour">色。</param>
    static void DrawKanaMark(DrawingContext g, string mark, Rect r, Color colour) {
        var pen = Paint.Pen(colour, 0.8);
        if (mark is "「" or "」") {
            double left = r.Right + 0.5, right = r.Right + 4, top = r.Bottom - 6.5, bottom = r.Bottom + 1;
            if (mark == "「")
                Lines(g, pen, new(right, top), new(left, top), new(left, bottom));
            else
                Lines(g, pen, new(right, top), new(right, bottom), new(left, bottom));
            return;
        }
        var box = new Rect(r.Right + 3, r.Bottom - 5, 6, 6.5);
        g.DrawRectangle(null, pen, box);
        if (mark == "、")
            g.DrawLine(pen, new(box.X + 1.2, box.Bottom - 2.6), new(box.X + 2.4, box.Bottom - 1.2));
        else if (mark == "。")
            g.DrawEllipse(null, pen, new Point(box.X + 1.9, box.Bottom - 1.9), 1, 1);
        else
            g.DrawEllipse(Paint.Solid(colour), null, box.Center, 0.9, 0.9);
    }
}
