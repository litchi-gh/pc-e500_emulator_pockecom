// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.CompilerServices;
namespace PokeCom;

/// <summary>LCD の残像（ドットの濃さ）と、動くドットの補完。</summary>
/// <remarks>
/// PocketView が1つ持ち、LCD を読み直すたびに <see cref="Settle"/> を呼ぶ。描くのは <see cref="Shade"/> と
/// <see cref="Slides"/>（RealLcd に渡す）。UI のスレッドだけで使う。
/// </remarks>
internal sealed class LcdMotion
{
    // The afterimage (frame interpolation): every dot has a darkness of its own
    // that moves towards on or off over a few frames, as the slow liquid crystal
    // of the real glass does, instead of jumping. A program redraws its screen
    // about ten times a second; the frames between then show the dots on their
    // way, so a moving picture runs on instead of stepping. A dot gets most of the
    // way on in RiseSeconds and off in FallSeconds (the real glass is slower to
    // let go), short enough that text stays sharp to read. 25 ms and 50 ms left a
    // dot going off visible for four frames, a trail behind anything that moved;
    // now it is gone in about two, enough to hide a picture caught half redrawn.
    // 残像（フレーム補完）：ドットごとに濃さを持ち、点く・消えるを数コマかけて変える（実機の液晶の遅い反応と同じ）。
    // 以前の 25ms・50ms では消えるドットが4コマほど残り、動くものが尾を引いたので、2コマほどで消えるようにした。
    /// <summary>見やすい残像で、ドットが点く・消えるのにかかる時間の目安（秒。指数関数の時定数）。</summary>
    const double RiseSeconds = 0.010, FallSeconds = 0.020;
    /// <summary>残像を使うか、それが実機に近い残像か。</summary>
    bool afterimage, real;
    /// <summary>ドットの濃さ（0〜1）と、それを 0〜255 にしたもの（描くのはこちら）。</summary>
    readonly float[] level = new float[240 * 32];
    readonly byte[] shade = new byte[240 * 32];
    /// <summary>濃さを最後に進めた時刻（秒。負なら次の呼び出しで今のドットから始め直す）。</summary>
    double levelAt = -1;
    /// <summary>このコマで、半分より長く点いていたドット（動きを見つけるのに使う）。</summary>
    readonly byte[] seen = new byte[240 * 32];
    /// <summary>ドットの濃さ（描く値。0〜255）。</summary>
    /// <value>240×32 の配列（行の順）。同じ配列を書き換えて使う。</value>
    internal byte[] Shade => shade;
    /// <summary>残像を使うか。</summary>
    internal bool Afterimage => afterimage;
    /// <summary>残像が実機に近いものか（でなければ、見やすい残像と動きの補完）。</summary>
    internal bool Real => real;
    /// <summary>残像を切り替える。切り替えたら、今の絵から始め直す。</summary>
    /// <param name="on">残像を使うか</param>
    /// <param name="realLike">実機に近い残像にするか（でなければ、見やすい残像と動きの補完）</param>
    internal void SetAfterimage(bool on, bool realLike = false) {
        if (afterimage == on && real == realLike)
            return;
        afterimage = on;
        real = realLike;
        levelAt = -1;
        offsetsChanged = slides.Count > 0;
        slides.Clear();
    }
    // The real-like afterimage, as filmed on a PC-E500 and a PC-E650 (120 frames a
    // second, analysed against the same test program): the darkness D of a dot
    // (the share of the light it takes, full on = 1) moves by itself. Driven on it
    // rises at a (1-D)^q, driven off it falls at b D^s; the E500's glass rises
    // almost evenly and falls almost exponentially, the E650's rises fast and falls
    // slowly. The drive is what the LCD's scan took (Core.Scan), so a start line
    // switched near the frame rate beats as on the real glass. A dot also darkens
    // a little with the dots on in the other half of its segment line (crosstalk;
    // the line runs through column x of one half and 239-x of the other): seen =
    // D + X (1-D) share, share the darkness of that other column, as fitted.
    // 実機に近い残像（PC-E500 と PC-E650 を毎秒 120 コマで撮って、同じ試験プログラムで測った）：ドットの濃さ D（光の量で、
    // 全点灯を 1）そのものが動く。点けているときは a (1−D)^q、消しているときは b D^s の速さ。E500 の液晶は点くのがほぼ一定の
    // 速さで、消えるのはほぼ指数関数。E650 の液晶は速く点き、遅く消える。駆動には、液晶の走査で行が選ばれたときの
    // ドットの値（Core.Scan）を使うので、フレームに近い周期で開始ラインを切り替えると、実機と同じうなりが出る。
    // ドットは、同じ縦の線（左右の半分で x 列と 239−x 列）のうち、反対の半分で点いているドットの割合に応じて
    // 少し濃く見える（クロストーク）。見える濃さ = D + X (1−D) 割合
    // （割合は反対の列の濃さの平均。撮った値に式を合わせたときと同じ形）。
    /// <summary>実機に近い残像の液晶の値（点く速さ a・q、消える速さ b・s、クロストーク X）。</summary>
    /// <param name="A">点けているときの速さの係数 a（1/秒）。</param>
    /// <param name="Q">点けているときの指数 q（dD/dt = a (1−D)^q）。</param>
    /// <param name="B">消しているときの速さの係数 b（1/秒）。</param>
    /// <param name="S">消しているときの指数 s（dD/dt = −b D^s）。</param>
    /// <param name="X">クロストークの強さ（反対の半分の列の濃さの平均に掛ける）。</param>
    internal readonly record struct Glass(double A, double Q, double B, double S, double X);
    /// <summary>PC-E500 系統（PC-E500・E550・1480U・1490U・1490UII）の液晶の値。</summary>
    internal static readonly Glass E500Glass = new(12.10, 0.774, 13.08, 1.192, 0.106);
    /// <summary>PC-E650 系統（PC-E650・E500S・U6000）の液晶の値。</summary>
    internal static readonly Glass E650Glass = new(32.49, 1.253, 6.00, 0.251, 0.287);
    /// <summary>見える濃さから描く濃さへの表の段の数。</summary>
    const int CurveSteps = 1024;
    /// <summary>実機に近い残像の、ドットの濃さ D（0〜1）。</summary>
    readonly float[] dark = new float[240 * 32];
    /// <summary>列ごとの、濃さの平均（クロストークに使う）。</summary>
    readonly float[] columnShare = new float[240];
    /// <summary><see cref="dark"/> が PC-E650 系統の液晶で進めたものか（変われば始め直す）。</summary>
    bool darkFor650;
    /// <summary>見える濃さから描く濃さへの表（<see cref="MakeRealShade"/>）。</summary>
    static readonly byte[] RealShade = MakeRealShade();
    /// <summary>見える濃さ（光の量。CurveSteps 段）から、描く濃さ（0〜255、ガラスとインクの色を混ぜる割合）への表。</summary>
    /// <returns><see cref="CurveSteps"/> 個の表。</returns>
    static byte[] MakeRealShade() {
        // sRGB to linear light and back.
        // sRGB と光の量（リニア）の行き来。
        static double Linear(int channel) {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        // 光の量（リニア）を sRGB の値（0〜1）にする。
        static double Encode(double linear) =>
            linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        // 色の明るさ（光の量）。
        static double Light(System.Drawing.Color colour) =>
            0.2126 * Linear(colour.R) + 0.7152 * Linear(colour.G) + 0.0722 * Linear(colour.B);
        double glass = Light(LcdGlass.Glass), ink = Light(LcdGlass.Ink);
        double glassEncoded = Encode(glass), inkEncoded = Encode(ink);
        var table = new byte[CurveSteps];
        for (int i = 0; i < CurveSteps; i++) {
            double darkness = i / (double)(CurveSteps - 1);
            double mix = (glassEncoded - Encode(glass - darkness * (glass - ink))) / (glassEncoded - inkEncoded);
            table[i] = (byte)Math.Clamp(Math.Round(mix * 255), 0, 255);
        }
        return table;
    }
    /// <summary>点けたまま seconds 秒たったときの濃さ。</summary>
    /// <param name="darkness">今の濃さ D（0〜1）。</param>
    /// <param name="seconds">点けている時間（秒。0 以下なら変えない）。</param>
    /// <param name="glass">液晶の値（a・q を使う）。</param>
    /// <returns>dD/dt = a (1−D)^q を解いた濃さ（0〜1）。</returns>
    static float Rise(float darkness, double seconds, in Glass glass) {
        if (darkness >= 1 || seconds <= 0)
            return darkness;
        double light = 1 - darkness, after;
        if (Math.Abs(glass.Q - 1) < 1e-6)
            after = light * Math.Exp(-glass.A * seconds);
        else if (glass.Q < 1) {
            double root = Math.Pow(light, 1 - glass.Q) - (1 - glass.Q) * glass.A * seconds;
            after = root > 0 ? Math.Pow(root, 1 / (1 - glass.Q)) : 0;
        } else
            after = Math.Pow(Math.Pow(light, 1 - glass.Q) + (glass.Q - 1) * glass.A * seconds, 1 / (1 - glass.Q));
        return (float)(1 - after);
    }
    /// <summary>消したまま seconds 秒たったときの濃さ。</summary>
    /// <param name="darkness">今の濃さ D（0〜1）。</param>
    /// <param name="seconds">消している時間（秒。0 以下なら変えない）。</param>
    /// <param name="glass">液晶の値（b・s を使う）。</param>
    /// <returns>dD/dt = −b D^s を解いた濃さ（0〜1）。</returns>
    static float Fall(float darkness, double seconds, in Glass glass) {
        if (darkness <= 0 || seconds <= 0)
            return darkness;
        if (Math.Abs(glass.S - 1) < 1e-6)
            return (float)(darkness * Math.Exp(-glass.B * seconds));
        if (glass.S < 1) {
            double root = Math.Pow(darkness, 1 - glass.S) - (1 - glass.S) * glass.B * seconds;
            return root > 0 ? (float)Math.Pow(root, 1 / (1 - glass.S)) : 0;
        }
        return (float)Math.Pow(Math.Pow(darkness, 1 - glass.S) + (glass.S - 1) * glass.B * seconds, 1 / (1 - glass.S));
    }
    /// <summary>実機に近い残像：濃さを、行が選ばれたときに点いていた割合に向けて now までの時間だけ進める。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="scan">液晶の走査で行が選ばれたときに点いていた割合（240×32、0〜255）。</param>
    /// <param name="e650">PC-E650 系統の液晶か。</param>
    /// <returns>まだ変わっている途中のドットがあるか。</returns>
    /// <remarks>初めて呼ばれたとき、時刻が戻ったとき、液晶が変わったときは、今の割合から始め直す。1回に進めるのは1秒まで。</remarks>
    bool SettleReal(double now, byte[] scan, bool e650) {
        var glass = e650 ? E650Glass : E500Glass;
        bool restart = levelAt < 0 || now < levelAt || darkFor650 != e650;
        double dt = restart ? 0 : Math.Min(now - levelAt, 1);
        levelAt = now;
        darkFor650 = e650;
        bool settling = false;
        for (int i = 0; i < dark.Length; i++) {
            float darkness = dark[i];
            int driven = scan[i];
            if (restart) {
                dark[i] = driven / 255f;
                continue;
            }
            if (driven == 0 && darkness == 0 || driven == 255 && darkness == 1)
                continue;
            // On for its share of the time, off for the rest, the off time split around the on time.
            // 点けていた割合の時間だけ点け、残りは消す（消す時間はその前後に半分ずつ）。
            double on = dt * driven / 255, off = (dt - on) / 2;
            darkness = Fall(Rise(Fall(darkness, off, glass), on, glass), off, glass);
            // Within half a step of the last shade, it is there.
            if (driven == 0 && darkness < 0.5f / 255)
                darkness = 0;
            else if (driven == 255 && darkness > 1 - 0.5f / 255)
                darkness = 1;
            else
                settling = true;
            dark[i] = darkness;
        }
        for (int x = 0; x < 240; x++) {
            float sum = 0;
            for (int y = 0; y < 32; y++)
                sum += dark[y * 240 + x];
            columnShare[x] = sum / 32;
        }
        for (int i = 0; i < dark.Length; i++) {
            int x = i % 240;
            float darkness = dark[i];
            float look = darkness + (float)glass.X * (1 - darkness) * columnShare[239 - x];
            shade[i] = RealShade[(int)(Math.Clamp(look, 0, 1) * (CurveSteps - 1) + 0.5f)];
        }
        return settling;
    }
    /// <summary>ドットの濃さを、LCD のドットに向けて now までの時間だけ進める（残像を使わなければ、そのまま写す）。</summary>
    /// <param name="duty">前に読んでから点いていた時間の割合（0〜255）。目指す濃さ。点滅で出す灰色もこれで出る</param>
    /// <param name="scan">前に読んでから、液晶の走査で行が選ばれたときに点いていた割合（0〜255。実機に近い残像で使う）</param>
    /// <param name="e650">PC-E650 系統（PC-E650・E500S・U6000）の液晶か（実機に近い残像で使う）</param>
    /// <returns>まだ変わっている途中のドットがあるか</returns>
    /// <param name="now">今の時刻（秒。前の呼び出しより後。戻ったら今のドットから始め直す）。</param>
    internal bool Settle(double now, byte[] duty, byte[] scan, bool e650 = false) {
        if (afterimage && real) {
            offsetsChanged = slides.Count > 0;
            slides.Clear();
            return SettleReal(now, scan, e650);
        }
        // Motion is looked for in the dots more on than off, not in the dots of
        // this instant: a grey blinks every frame, and its blinking is no move.
        // 動きは、その瞬間のドットではなく、半分より長く点いていたドットで見る（灰色の点滅を動きと取り違えない）。
        var pixels = seen;
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = duty[i] >= 128 ? (byte)1 : (byte)0;
        if (!afterimage || levelAt < 0 || now < levelAt) {
            for (int i = 0; i < pixels.Length; i++) {
                level[i] = duty[i] / 255f;
                shade[i] = duty[i];
            }
            levelAt = now;
            ResetMotion(pixels);
            return false;
        }
        double dt = now - levelAt;
        levelAt = now;
        float rise = (float)(1 - Math.Exp(-dt / RiseSeconds));
        float fall = (float)(1 - Math.Exp(-dt / FallSeconds));
        bool settling = Slide(now, pixels);
        for (int i = 0; i < pixels.Length; i++) {
            float target = duty[i] / 255f, dotLevel = level[i];
            // A dot that moved, and the one it left, change at once: the slide carries the change.
            // A block caught half redrawn at the start of a step keeps its last picture until the rest comes.
            if (holding[BlockOf(i)]) {
                float was = motionBase[i];
                level[i] = was;
                shade[i] = (byte)(was * 255);
                settling = true;
                continue;
            }
            if (snap[i]) {
                level[i] = target;
                shade[i] = duty[i];
                continue;
            }
            if (dotLevel == target)
                continue;
            dotLevel += (target - dotLevel) * (target > dotLevel ? rise : fall);
            // Within a step of the last shade, it is there.
            if (MathF.Abs(target - dotLevel) < 0.5f / 255)
                dotLevel = target;
            else
                settling = true;
            level[i] = dotLevel;
            shade[i] = (byte)(dotLevel * 255 + 0.5f);
        }
        return settling;
    }
    // Motion: a game moves a picture a dot at a time, a few times a second, and
    // the afterimage alone cannot carry it from one place to the next (a row of
    // every other dot, moved by one, would only fade to grey and back). A dot
    // that moved one up, down, left or right is drawn where it was and slid to
    // where it is over as long as its last step took, arriving as the next step
    // comes, so things moving at different speeds each keep their own. A move is
    // found two ways: an 8x8 block whose new picture is its old one moved a dot
    // (a scrolling band, where every other dot fits either way), and a dot that
    // came on beside one that went off (a star passing letters that stay put).
    // A change after a long still, or not such a move (text, a scroll of a whole
    // line), is shown as before. A redraw caught half done (the rest a frame
    // later) is one step.
    // 動きの補完：ゲームは絵を1ドットずつ、1秒に数回動かす。残像だけでは次の位置までつながらない
    // （1つおきのドットの列を1ドット動かすと、灰色になって戻るだけ）。上下左右に1ドット動いたドットは、
    // 前の位置に描いて、そのドットの前の1歩にかかった時間で新しい位置まで滑らせる（次の1歩が来るころに着く。
    // 速さの違うものもそれぞれの速さになる）。動きは2通りで見つける：8×8 の区画の新しい絵が前の絵を1ドット
    // 動かしたもの（流れる帯。1つおきのドットはどちら向きにも合う）と、消えたドットのとなりに点いたドット
    // （止まった文字の間を流れる星）。長く止まっていたあとの変化や、こうした動きでない変化（文字、1行分のスクロール）は
    // 今までどおりに見せる。途中まで描かれ、残りが次のコマに描かれたものは1歩と数える。
    /// <summary>8×8 ドットの区画の横と縦の数、区画の数、ドットの数。</summary>
    const int BlockCols = 30, BlockRows = 4, Blocks = BlockCols * BlockRows, Dots = 240 * 32;
    /// <summary>
    /// 変化の間隔を見分ける時間（秒）：<c>JoinSeconds</c> より短ければ同じ1歩（描き直しの途中）とみなし、
    /// <c>MaxStepSeconds</c> より長く止まったあとの変化は動きとみなさない。
    /// </summary>
    const double JoinSeconds = 0.05, MaxStepSeconds = 0.6;
    /// <summary>見る動きの向き：左・右・上・下（この順）。</summary>
    static readonly (sbyte X, sbyte Y)[] Moves = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    /// <summary>前のコマのドット（1 か 0）と、区画の今の1歩が始まる前のドット。</summary>
    readonly byte[] motionPrev = new byte[Dots], motionBase = new byte[Dots];
    /// <summary>区画の今の1歩が始まった時刻と、その前の1歩の長さ（秒。0 なら動きと見ない）。</summary>
    readonly double[] blockStart = new double[Blocks], blockStep = new double[Blocks];
    /// <summary>区画が最後に動いた向き。</summary>
    readonly sbyte[] lastSx = new sbyte[Blocks], lastSy = new sbyte[Blocks];
    /// <summary>ドットが点いた（動いて来た）時刻、消えた時刻、消えたドットを動きの元に使ったときの、そのドットの消えた時刻。</summary>
    readonly double[] dotOn = new double[Dots], dotOff = new double[Dots], usedOff = new double[Dots];
    /// <summary>点いているドットがどちらから動いて来たか（滑り終わっても残す。次の1歩の向きの手がかり）。</summary>
    readonly sbyte[] cameX = new sbyte[Dots], cameY = new sbyte[Dots];
    /// <summary>滑らせている1歩の始まりと長さ（長さ 0 なら滑っていない）。</summary>
    readonly double[] slideStart = new double[Dots], slideStep = new double[Dots];
    // A step that comes a little early or late is not a jerk: the time a step takes is reckoned
    // from the last guess and the last step together, and what was still to go when the next
    // step came is carried into it (up to a dot), so the speed runs on.
    // 1歩が少し早く・遅く来てもガクッとさせない：1歩の時間は前の見込みと今の1歩の平均で見込み、次の1歩が来たときに
    // 残っていた分（1ドットまで）を次の1歩に足して、同じ速さで滑り続ける。
    /// <summary>ドットの1歩の見込みの時間（秒）。</summary>
    readonly double[] dotPace = new double[Dots];
    /// <summary>滑らせる長さ（ドット。1＋持ち越し）と、新しい1歩の前に残っていた長さ（ドット）。</summary>
    readonly float[] slideDist = new float[Dots], remain = new float[Dots];
    /// <summary>新しい1歩の前に、ドットが滑っていた向き（横と縦）。</summary>
    readonly sbyte[] remainX = new sbyte[Dots], remainY = new sbyte[Dots];
    /// <summary>区画の1歩の見込みの時間（秒）。</summary>
    readonly double[] blockPace = new double[Blocks];
    /// <summary>このコマで変わった・動いた・ドットの組が見つかった区画（Slide の中で使う）。</summary>
    readonly bool[] blockChanged = new bool[Blocks], blockMoved = new bool[Blocks], blockPaired = new bool[Blocks];
    /// <summary>このコマで、濃さを残像なしで今のドットにするか。</summary>
    readonly bool[] snap = new bool[Dots];
    // A game redraws a moved thing over a frame or two; caught half done, the block is no move yet
    // and its new dots would show at once, then slide back from where they were once the rest came.
    // So a block that steps in rhythm but is not (yet) a move keeps its last picture until the step
    // is a move or JoinSeconds have gone.
    // ゲームは動かしたものを1〜2コマかけて描く。途中のコマでは区画が動きと認められず、新しいドットがすぐ出て、残りが
    // 描かれると前の位置から滑り直していた。リズムよく変わる区画が動きと認められないうちは、動きになるか JoinSeconds が
    // 過ぎるまで前の絵のままにする。
    /// <summary>区画を前の絵のままにしているか。</summary>
    readonly bool[] holding = new bool[Blocks];
    /// <summary>滑っているドットと、描く位置のずれ（ドット）。</summary>
    readonly List<(int Index, float X, float Y)> slides = [];
    /// <summary>ずれが前の呼び出しから変わったか（なら描き直す）。</summary>
    bool offsetsChanged;
    /// <summary>滑っているドットと、描く位置のずれ（ドット）。</summary>
    internal List<(int Index, float X, float Y)> Slides => slides;
    /// <summary>ずれが前の呼び出しから変わったか（なら描き直す）。</summary>
    internal bool OffsetsChanged => offsetsChanged;
    /// <summary>ドット i（行×240＋列）のある区画。</summary>
    /// <param name="i">ドットの番号。</param>
    /// <returns>区画の番号（行×30＋列）。</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int BlockOf(int i) => i / 240 / 8 * BlockCols + i % 240 / 8;
    /// <summary>区画 b の左上のドットの列と行。</summary>
    /// <param name="b">区画の番号。</param>
    /// <returns>左上のドットの列と行。</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static (int X0, int Y0) BlockCorner(int b) => (b % BlockCols * 8, b / BlockCols * 8);
    /// <summary>ドットの列と行が画面の中か。</summary>
    /// <param name="x">列。</param>
    /// <param name="y">行。</param>
    /// <returns>240×32 の中なら <c>true</c>。</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool OnScreen(int x, int y) => x >= 0 && x < 240 && y >= 0 && y < 32;
    /// <summary>区画 b の左・右・上・下のとなり（この順。画面の外は範囲外の番号か -1）。</summary>
    /// <param name="b">区画の番号。</param>
    /// <param name="into">4つのとなりを入れる所（4 個以上）。左右が画面の外なら -1、上下が画面の外なら 0 より小さいか <see cref="Blocks"/> 以上の番号。</param>
    static void Neighbours(int b, Span<int> into) {
        int col = b % BlockCols;
        into[0] = col > 0 ? b - 1 : -1;
        into[1] = col < BlockCols - 1 ? b + 1 : -1;
        into[2] = b - BlockCols;
        into[3] = b + BlockCols;
    }
    /// <summary>今の絵から、動きなしで始め直す。</summary>
    /// <param name="pixels">今のドット（0 以外が点いている）。</param>
    void ResetMotion(byte[] pixels) {
        for (int i = 0; i < pixels.Length; i++)
            motionPrev[i] = pixels[i] != 0 ? (byte)1 : (byte)0;
        offsetsChanged = slides.Count > 0;
        slides.Clear();
        Array.Fill(blockStart, double.MinValue);
        Array.Clear(blockStep);
        Array.Clear(blockPace);
        Array.Clear(dotPace);
        Array.Clear(remain);
        Array.Fill(dotOn, double.MinValue);
        Array.Fill(dotOff, double.MinValue);
        Array.Fill(usedOff, double.NaN);
        Array.Clear(cameX);
        Array.Clear(cameY);
        Array.Clear(slideStep);
        Array.Clear(snap);
        Array.Clear(holding);
    }
    /// <summary>ドット i を、向き (x, y) の1歩として start から step 秒かけて滑らせる。</summary>
    /// <param name="i">滑らせるドットの番号（行×240＋列）。</param>
    /// <param name="x">来た向きの横（-1・0・1）。</param>
    /// <param name="y">来た向きの縦（-1・0・1）。</param>
    /// <param name="start">1歩の始まりの時刻（秒）。</param>
    /// <param name="step">1歩の時間（秒）。</param>
    /// <param name="from">動く前の位置のドットの番号（そのドットの滑りの残りを持ち越す。なければ -1）</param>
    void StartSlide(int i, sbyte x, sbyte y, double start, double step, int from) {
        float carry = from >= 0 && remainX[from] == x && remainY[from] == y ? remain[from] : 0;
        cameX[i] = x;
        cameY[i] = y;
        slideStart[i] = start;
        slideStep[i] = step;
        dotPace[i] = step;
        slideDist[i] = 1 + Math.Min(1, carry);
        dotOn[i] = start;
        snap[i] = true;
    }
    /// <summary>前の見込みと今の1歩から、次の1歩の時間を見込む（大きく違えば今の1歩）。</summary>
    /// <param name="guess">前の見込み（秒。0 以下なら見込みなし）。</param>
    /// <param name="gap">今の1歩の時間（秒）。</param>
    /// <returns>今の1歩が見込みの 0.6〜1.6 倍なら2つの平均、ほかは今の1歩（秒）。</returns>
    static double Pace(double guess, double gap) =>
        guess > 0 && gap > guess * 0.6 && gap < guess * 1.6 ? (guess + gap) / 2 : gap;
    /// <summary>新しい1歩を見つけ、滑らせているドットのずれを now まで進める。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    /// <returns>まだ滑っているドットがあるか</returns>
    bool Slide(double now, byte[] pixels) {
        Array.Clear(snap);
        Array.Clear(blockChanged);
        Array.Clear(blockMoved);
        Array.Clear(blockPaired);
        if (FindChangedBlocks(now, pixels)) {
            TakeRemains(now);
            MarkDotChanges(now, pixels);
            FindBlockMoves(now, pixels);
            FollowNeighbourMoves(now, pixels);
            PairSingleDots(now, pixels);
            HoldHalfDrawnBlocks(now);
            for (int i = 0; i < pixels.Length; i++)
                motionPrev[i] = pixels[i] != 0 ? (byte)1 : (byte)0;
        }
        for (int b = 0; b < holding.Length; b++)
            if (holding[b] && (blockMoved[b] || blockPaired[b] || now - blockStart[b] >= JoinSeconds))
                holding[b] = false;
        return UpdateSlides(now, pixels);
    }
    /// <summary>変わった区画（と、前の絵のまま待っている区画）に印を付け、新しい1歩の始まりを記す。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    /// <returns>印を付けた区画があるか</returns>
    bool FindChangedBlocks(double now, byte[] pixels) {
        bool any = false;
        for (int b = 0; b < Blocks; b++) {
            var (x0, y0) = BlockCorner(b);
            for (int y = y0; y < y0 + 8 && !blockChanged[b]; y++)
                for (int x = x0; x < x0 + 8; x++)
                    if ((pixels[y * 240 + x] != 0 ? 1 : 0) != motionPrev[y * 240 + x]) {
                        blockChanged[b] = true;
                        break;
                    }
            // A block held for the rest of its step is looked at again, changed or not:
            // a neighbour may have become a move it goes along with.
            // 前の絵のまま待っている区画は、変わっていなくても見直す（となりが動きになり、一緒に動けることがある）。
            if (!blockChanged[b]) {
                if (holding[b] && now - blockStart[b] < JoinSeconds) {
                    blockChanged[b] = true;
                    any = true;
                }
                continue;
            }
            any = true;
            // A new step: the picture before it is what the move is found from.
            if (now - blockStart[b] >= JoinSeconds) {
                double step = now - blockStart[b];
                blockStep[b] = step <= MaxStepSeconds ? step : 0;
                blockStart[b] = now;
                blockPace[b] = blockStep[b] > 0 ? Pace(blockPace[b], step) : 0;
                for (int y = y0; y < y0 + 8; y++)
                    Array.Copy(motionPrev, y * 240 + x0, motionBase, y * 240 + x0, 8);
            }
        }
        return any;
    }
    // What each sliding dot still had to go, before this step ends the slides.
    // Taken when a block's step starts; the frames that finish a half-drawn step keep it.
    // 滑りの残りは、区画の1歩が始まるコマで取る（描きかけの1歩を描き終えるコマでは、そのとき取った値を使う）。
    /// <summary>今1歩が始まった区画のドットについて、滑りの残り（ドット）と向きを取っておく。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    void TakeRemains(double now) {
        for (int i = 0; i < Dots; i++) {
            if (blockStart[BlockOf(i)] != now)
                continue;
            remain[i] = 0;
            remainX[i] = cameX[i];
            remainY[i] = cameY[i];
            if (slideStep[i] > 0)
                remain[i] = slideDist[i] * (float)Math.Clamp(1 - (now - slideStart[i]) / slideStep[i], 0, 1);
        }
    }
    /// <summary>点いた・消えたドットの時刻を記し、そのドットの滑りを止める。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    void MarkDotChanges(double now, byte[] pixels) {
        for (int i = 0; i < pixels.Length; i++) {
            int lit = pixels[i] != 0 ? 1 : 0;
            if (lit == motionPrev[i])
                continue;
            if (lit != 0) {
                dotOn[i] = now;
                cameX[i] = 0;
                cameY[i] = 0;
            } else
                dotOff[i] = now;
            slideStep[i] = 0;
        }
    }
    // The picture before this step at a dot: the step's start for a block in one, else the last frame.
    /// <summary>このドットの、この1歩の前の絵（1歩の途中の区画なら1歩の始まりの絵、ほかは前のコマ）。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="x">列（画面の外なら 0 を返す）。</param>
    /// <param name="y">行。</param>
    /// <returns>点いていれば 1、消えていれば 0。</returns>
    int Old(double now, int x, int y) {
        if (!OnScreen(x, y))
            return 0;
        int b = y / 8 * BlockCols + x / 8;
        return now - blockStart[b] < JoinSeconds ? motionBase[y * 240 + x] : motionPrev[y * 240 + x];
    }
    /// <summary>1歩のあいだに変わった区画のうち、前の絵を1ドット動かしたものを滑らせる。</summary>
    /// <remarks>変わったドットが2つ以上あり、動かした絵と合わないドットの数がその 1/4 以下になる向きを動きとする。</remarks>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    void FindBlockMoves(double now, byte[] pixels) {
        Span<int> errors = stackalloc int[4];
        for (int b = 0; b < Blocks; b++) {
            if (!blockChanged[b] || blockStep[b] <= 0)
                continue;
            var (x0, y0) = BlockCorner(b);
            int differ = 0;
            errors.Clear();
            for (int y = y0; y < y0 + 8; y++)
                for (int x = x0; x < x0 + 8; x++) {
                    int lit = pixels[y * 240 + x] != 0 ? 1 : 0;
                    if (lit != motionBase[y * 240 + x])
                        differ++;
                    for (int m = 0; m < 4; m++)
                        if (lit != Old(now, x - Moves[m].X, y - Moves[m].Y))
                            errors[m]++;
                }
            // Most of the change must be the move. A row of every other dot fits a move
            // either way: the block's last direction wins a tie.
            int best = -1;
            for (int m = 0; m < 4; m++)
                if (best < 0 || errors[m] < errors[best]
                    || errors[m] == errors[best] && Moves[m] == (lastSx[b], lastSy[b]))
                    best = m;
            if (differ < 2 || errors[best] * 4 > differ)
                continue;
            MoveBlock(now, pixels, b, Moves[best].X, Moves[best].Y, blockStart[b], blockPace[b]);
        }
    }
    // A block the moving thing has only just reached was still before, so it has no
    // step of its own yet: it moves with a neighbour that moved this way, if that
    // move is what changed in it (else the thing's front would stand while the rest slid).
    // 動くものが入ったばかりの区画は、それまで止まっていたので自分の1歩がない。となりの区画が動いた向きで
    // 変化が説明できれば、となりと一緒に滑らせる（そうしないと、先頭だけが止まって残りが滑る）。
    /// <summary>動いたとなりの区画の向きで変化が説明できる区画を、となりと一緒に滑らせる。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    void FollowNeighbourMoves(double now, byte[] pixels) {
        Span<int> neighbours = stackalloc int[4];
        for (int b = 0; b < Blocks; b++) {
            if (!blockChanged[b] || blockMoved[b])
                continue;
            var (x0, y0) = BlockCorner(b);
            Neighbours(b, neighbours);
            foreach (int nb in neighbours) {
                if (nb < 0 || nb >= Blocks || !blockMoved[nb] || nb == b)
                    continue;
                sbyte sx = lastSx[nb], sy = lastSy[nb];
                int differ = 0, wrong = 0;
                for (int y = y0; y < y0 + 8; y++)
                    for (int x = x0; x < x0 + 8; x++) {
                        int lit = pixels[y * 240 + x] != 0 ? 1 : 0;
                        if (lit != motionBase[y * 240 + x])
                            differ++;
                        if (lit != Old(now, x - sx, y - sy))
                            wrong++;
                    }
                if (differ < 1 || wrong * 4 > differ)
                    continue;
                MoveBlock(now, pixels, b, sx, sy, blockStart[nb], blockPace[nb]);
                break;
            }
        }
    }
    /// <summary>区画 b の1歩を、向き (sx, sy) の動きとして滑らせる。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    /// <param name="b">区画の番号。</param>
    /// <param name="sx">動いた向きの横（-1・0・1）。</param>
    /// <param name="sy">動いた向きの縦（-1・0・1）。</param>
    /// <param name="start">1歩の始まりの時刻（秒）。</param>
    /// <param name="pace">1歩の見込みの時間（秒）。</param>
    void MoveBlock(double now, byte[] pixels, int b, sbyte sx, sbyte sy, double start, double pace) {
        var (x0, y0) = BlockCorner(b);
        lastSx[b] = sx;
        lastSy[b] = sy;
        blockMoved[b] = true;
        for (int y = y0; y < y0 + 8; y++)
            for (int x = x0; x < x0 + 8; x++) {
                int i = y * 240 + x;
                snap[i] = true;
                // A dot that came along with the move slides; so does one that is new in
                // this step (the band's newest dot, entering at its end), so it does not
                // stand at its place beside its neighbour still on the way. A dot that
                // stays (lit before and now, with nothing behind it) does not move.
                // 動きと一緒に来たドットは滑らせる。この1歩で新しく点いたドット（帯の端に入ってくる新しいドット）も
                // 同じく滑らせる（途中のとなりのドットの横に、先に着いて並ばないように）。前から点いていて、
                // 後ろに何もないドット（止まったもの）は動かさない。
                if (pixels[i] == 0 || Old(now, x - sx, y - sy) == 0 && motionBase[i] != 0)
                    continue;
                int qx = x - sx, qy = y - sy;
                int behind = OnScreen(qx, qy) ? qy * 240 + qx : -1;
                StartSlide(i, sx, sy, start, pace, behind);
                if (OnScreen(qx, qy) && pixels[qy * 240 + qx] == 0)
                    usedOff[qy * 240 + qx] = dotOff[qy * 240 + qx];
            }
    }
    // Single dots: one that came on lately beside one that went off lately, not yet taken.
    /// <summary>区画の動きにならなかった、最近点いたドットを、となりの最近消えたドットから来たものとして滑らせる。</summary>
    /// <remarks>候補が2つ以上あれば、そのドットが前に来た向きと同じものだけを使う。</remarks>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    void PairSingleDots(double now, byte[] pixels) {
        for (int i = 0; i < pixels.Length; i++) {
            if (pixels[i] == 0 || now - dotOn[i] >= JoinSeconds || slideStep[i] > 0)
                continue;
            if (cameX[i] != 0 || cameY[i] != 0)
                continue;
            int x = i % 240, y = i / 240;
            if (blockMoved[y / 8 * BlockCols + x / 8])
                continue;
            int found = -1, count = 0;
            double start = 0, step = 0;
            bool agrees = false;
            for (int m = 0; m < 4; m++) {
                int qx = x - Moves[m].X, qy = y - Moves[m].Y;
                if (!OnScreen(qx, qy))
                    continue;
                int q = qy * 240 + qx;
                if (pixels[q] != 0 || now - dotOff[q] >= JoinSeconds || usedOff[q] == dotOff[q])
                    continue;
                // The step is from when the dot it left got there.
                double stepStart = Math.Min(dotOn[i], dotOff[q]), gap = stepStart - dotOn[q];
                if (gap < JoinSeconds || gap > MaxStepSeconds)
                    continue;
                count++;
                // Two ways to have come: the way that dot came before.
                bool same = Moves[m] == (cameX[q], cameY[q]);
                if (found < 0 || same) {
                    found = m;
                    start = stepStart;
                    step = Pace(dotPace[q], gap);
                    agrees = same;
                }
            }
            if (found < 0 || count > 1 && !agrees)
                continue;
            int from = (y - Moves[found].Y) * 240 + x - Moves[found].X;
            StartSlide(i, Moves[found].X, Moves[found].Y, start, step, from);
            usedOff[from] = dotOff[from];
            snap[from] = true;
            blockPaired[y / 8 * BlockCols + x / 8] = true;
        }
    }
    /// <summary>1歩の途中で、まだ動きと認められない区画を前の絵のままにする。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    void HoldHalfDrawnBlocks(double now) {
        for (int b = 0; b < Blocks; b++) {
            bool stillStepping = blockStep[b] > 0 && now - blockStart[b] < JoinSeconds;
            if (blockChanged[b] && !blockMoved[b] && !blockPaired[b] && stillStepping)
                holding[b] = true;
        }
        // A block still before, beside one held or moving (a moving thing's front reaching
        // it in a half-drawn frame), waits with it rather than showing its part at once.
        // 止まっていた区画も、となりが待っているか動いているなら一緒に待つ（描きかけのコマで、動くものの先頭が入ってきたとき）。
        Span<int> neighbours = stackalloc int[4];
        for (int b = 0; b < Blocks; b++) {
            if (!blockChanged[b] || blockMoved[b] || blockPaired[b] || holding[b])
                continue;
            if (now - blockStart[b] >= JoinSeconds)
                continue;
            Neighbours(b, neighbours);
            foreach (int nb in neighbours)
                if (nb >= 0 && nb < holding.Length && (holding[nb] || blockMoved[nb])) {
                    holding[b] = true;
                    break;
                }
        }
    }
    /// <summary>滑っているドットのずれを now まで進め、着いたものを外す。</summary>
    /// <param name="now">今の時刻（秒）。</param>
    /// <param name="pixels">このコマの、半分より長く点いていたドット（240×32、1 か 0）。</param>
    /// <returns>まだ滑っているドットがあるか</returns>
    bool UpdateSlides(double now, byte[] pixels) {
        bool was = slides.Count > 0;
        slides.Clear();
        for (int i = 0; i < pixels.Length; i++) {
            if (slideStep[i] <= 0)
                continue;
            double progress = (now - slideStart[i]) / slideStep[i];
            if (pixels[i] == 0 || progress >= 1) {
                slideStep[i] = 0;
                continue;
            }
            float left = (float)(1 - Math.Max(0, progress));
            slides.Add((i, -cameX[i] * left * slideDist[i], -cameY[i] * left * slideDist[i]));
            snap[i] = true;
        }
        offsetsChanged = was || slides.Count > 0;
        return slides.Count > 0;
    }
}
