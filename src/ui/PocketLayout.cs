// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;

namespace PokeCom;

/// <summary>
/// 本体の絵の配置：キーの位置と印字、LCD の範囲、機種ごとの色と刻印。座標は高さ400の仮想の座標で、
/// PC-E500 の形のケースは幅775、ふたの付く PC-E650 の形のケースは幅809（左上の座標は (14.5, -9)）。
/// </summary>
// Every place and colour here was measured on photographs of the real machines, straightened and
// laid over each other: a PC-E550 for the PC-E500 case (its keys are dark on a light case), a
// PC-E500S for the PC-E650 case, and each model's own photograph for its colours and markings.
internal static class PocketLayout
{
    /// <summary>画面のキー1つ。</summary>
    /// <param name="Id">キーの名前（Keyboard.Codes のキー）</param>
    /// <param name="Label">キートップの文字</param>
    /// <param name="Bounds">位置と大きさ（仮想の座標。キーの手前の側面まで）</param>
    /// <param name="Shift">キーの上に印字された SHIFT の文字</param>
    /// <param name="Extra">キーの上の別の印字（PF キーの機能名、数字キーの x↔M など）</param>
    /// <param name="Style">形と色の種類（0 文字キー、1 PF キー、2 SHIFT・2ndF、3 緑のキー、4 ENTER、5 C・CE、6 数字キー、7 RESET 穴、8 機能のキー、9 関数キー）</param>
    /// <param name="Lower">キーの右下の印字（かなの句読点）</param>
    /// <param name="Minor">キートップの主な文字の右に小さく添える BASIC の文字（÷ の / など）</param>
    internal readonly record struct Key(
        string Id,
        string Label,
        RectangleF Bounds,
        string Shift = "",
        string Extra = "",
        int Style = 0,
        string Lower = "",
        string Minor = "");

    /// <summary>機種ごとの見た目：ケースの形、色、刻印、印字の違い。</summary>
    /// <param name="Model">型番（外観の名前）</param>
    /// <param name="Wide">ふたの付く PC-E650 の形のケースか</param>
    /// <param name="Body">ケースの色（上）</param>
    /// <param name="BodyLow">ケースの色（下）</param>
    /// <param name="Bezel">LCD の枠の色</param>
    /// <param name="BezelLines">LCD の枠の左右の横線の色（線がなければ Empty）</param>
    /// <param name="Letter">文字キー（と SPACE）の色</param>
    /// <param name="Pf">PF キーの色</param>
    /// <param name="Small">機能のキー（↕・OFF・ON・STO・RCL・CTRL・CAPS・カナ・矢印・ENTER）の色</param>
    /// <param name="Fn">関数キー（hyp〜)）の色</param>
    /// <param name="Num">数字キーの色</param>
    /// <param name="Name">型番などの刻印の色</param>
    /// <param name="Legend">文字キーの上の SHIFT の印字の色</param>
    /// <param name="Function">CAL・AER・ANS・P↔NP・DRG の印字の色</param>
    /// <param name="PfLabel">PF キーの上の機能名の色</param>
    /// <param name="NumLegend">数字キーの上の印字（x↔M・RM・M+）の色</param>
    /// <param name="Marks">BREAK・RESET・PLAY BACK・小文字などの白い印字と枠の色</param>
    /// <param name="ColouredKeys">MENU・BASIC・SHIFT・2ndF・C・CE のキー自体に色があるか（なければ文字に色がある）</param>
    /// <param name="Functions">PF キーの上の機能名（なければ空）</param>
    /// <param name="Timer">CTRL の上に「タイマー」があるか</param>
    /// <param name="English">かなのない機種か（カナのキーが ANS、かなの句読点と小文字の印字がなく、G の上が \）</param>
    /// <param name="Science">関数キーの上の印字（archyp・→DEC・π など）の色</param>
    /// <param name="Green">MENU・BASIC のキーの色（ColouredKeys のとき）</param>
    /// <param name="Gold">SHIFT・2ndF のキーの色（ColouredKeys のとき）</param>
    /// <param name="Red">C・CE のキーの色（ColouredKeys のとき）</param>
    internal sealed record Look(
        string Model, bool Wide, Color Body, Color BodyLow, Color Bezel, Color BezelLines,
        Color Letter, Color Pf, Color Small, Color Fn, Color Num,
        Color Name, Color Legend, Color Function, Color PfLabel, Color NumLegend, Color Marks,
        bool ColouredKeys, string[] Functions, bool Timer, bool English,
        Color Science, Color Green, Color Gold, Color Red);

    /// <summary>赤・緑・青（0〜255）から色を作る（<see cref="Looks"/> の表を短く書くため）。</summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <returns>不透明の色。</returns>
    static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);
    /// <summary>PF キーの上の機能名：日本語の機種。</summary>
    static readonly string[] Japanese = ["BASIC", "電卓", "行列", "統計", "エンジニア ソフトウェア"];
    /// <summary>PF キーの上の機能名：グラフのある機種（PC-1490U 系・PC-U6000）。</summary>
    static readonly string[] Graph = ["BASIC", "電卓", "行列", "統計", "グラフ"];
    /// <summary>PF キーの上の機能名：英語の機種（PC-E500S）。</summary>
    static readonly string[] English = ["BASIC", "CAL", "MATRIX", "STAT", "ENG"];
    /// <summary>選べる外観（型番）と、その見た目。</summary>
    internal static readonly Look[] Looks = [
        new("PC-E500",false,C(109,113,119),C(97,100,105),C(100,97,98),C(165,170,176),
            C(36,41,51),C(92,102,118),C(76,91,114),C(35,41,46),C(32,34,39),C(240,242,244),C(246,236,209),C(225,211,193),C(190,255,239),C(141,161,192),C(228,228,224),
            true,Japanese,false,false,C(242,231,199),C(90,184,188),C(229,218,188),C(233,126,132)),
        // The PC-E500BL(PJ)'s legends over the keys are printed faint, in a colour near the case's.
        new("PC-E500BL(PJ)",false,C(125,144,177),C(113,131,162),C(84,69,66),C(175,185,205),
            C(48,48,54),C(89,88,97),C(82,83,97),C(33,31,40),C(26,28,38),C(240,242,246),C(106,104,113),C(181,174,180),C(204,246,231),C(144,158,182),C(228,230,236),
            true,Japanese,false,false,C(141,132,133),C(111,174,160),C(240,214,173),C(222,112,117)),
        new("PC-E550",false,C(226,221,206),C(210,205,190),C(159,150,154),C(226,223,216),
            C(48,42,46),C(118,112,121),C(116,108,116),C(106,99,102),C(40,35,41),C(34,32,30),C(28,11,5),C(91,61,39),C(52,75,85),C(83,80,95),C(62,57,52),
            true,Japanese,false,false,C(26,9,2),C(64,124,103),C(207,178,144),C(206,85,91)),
        new("PC-1480U",false,C(116,113,124),C(106,103,113),C(85,72,69),C(170,172,180),
            C(48,45,50),C(188,195,215),C(179,184,200),C(175,182,200),C(28,26,33),C(240,240,244),C(254,226,195),C(228,206,193),C(150,255,239),C(144,161,201),C(228,228,230),
            true,[],true,false,C(255,226,198),C(100,173,164),C(247,222,190),C(232,122,134)),
        new("PC-1490U",false,C(56,58,71),C(48,48,59),C(99,100,115),C(152,156,166),
            C(46,51,64),C(130,151,182),C(120,138,168),C(122,143,173),C(31,36,46),C(236,238,242),C(246,233,201),C(241,223,194),C(177,255,230),C(209,233,255),C(226,226,226),
            true,Graph,true,false,C(255,242,210),C(94,195,192),C(248,238,207),C(239,137,151)),
        new("PC-1490UII",false,C(80,86,97),C(70,76,87),C(95,94,102),C(160,165,172),
            C(56,64,74),C(130,148,174),C(118,136,162),C(112,126,145),C(28,34,42),C(238,240,242),C(255,240,198),C(255,243,198),C(180,254,255),C(186,200,208),C(228,228,226),
            true,Graph,true,false,C(255,247,201),C(101,194,189),C(238,228,198),C(220,124,132)),
        new("PC-E500S",true,C(142,137,132),C(130,125,120),C(53,48,45),Color.Empty,
            C(114,110,105),C(146,140,135),C(150,146,140),C(158,149,140),C(120,112,107),C(238,238,236),C(231,203,138),C(233,212,171),C(180,255,225),C(198,239,255),C(234,234,230),
            false,English,false,true,C(240,207,133),C(92,180,169),C(238,218,186),C(225,120,127)),
        new("PC-E650",true,C(111,117,122),C(101,106,111),C(114,114,115),Color.Empty,
            C(92,100,104),C(140,152,160),C(121,129,129),C(132,138,136),C(86,90,88),C(236,238,238),C(237,219,168),C(224,203,158),C(188,255,248),C(164,219,255),C(228,228,224),
            false,Japanese,false,false,C(230,216,166),C(92,180,169),C(238,218,186),C(225,120,127)),
        new("PC-U6000",true,C(150,148,153),C(138,136,141),C(112,98,93),Color.Empty,
            C(80,74,70),C(128,120,118),C(114,104,103),C(83,77,74),C(37,30,28),C(240,240,240),C(190,180,158),C(251,233,199),C(199,255,238),C(163,190,222),C(236,236,232),
            false,Graph,true,false,C(210,193,170),C(92,180,169),C(238,218,186),C(225,120,127))
    ];
    /// <summary>型番の見た目（知らない型番なら PC-E500）。</summary>
    /// <param name="model">型番（<see cref="Look.Model"/>）。</param>
    /// <returns>その型番の見た目。知らなければ <see cref="Looks"/> の最初（PC-E500）。</returns>
    internal static Look LookOf(string model) => Looks.FirstOrDefault(l => l.Model == model) ?? Looks[0];
    /// <summary>外観の型番が ROM のファイル名に現れるときの書き方（PC- を除いたもの。PC-E500BL(PJ) は E500BL と E500PJ）。</summary>
    /// <param name="model">型番。</param>
    /// <returns>ファイル名での書き方の一覧（1つか2つ）。</returns>
    internal static string[] FileNamesOf(string model) =>
        model == "PC-E500BL(PJ)"
            ? ["E500BL", "E500PJ"]
            : [model.StartsWith("PC-", StringComparison.Ordinal) ? model[3..] : model];
    /// <summary>ファイル名（拡張子なし）に、その書き方の型番が入っているか（後ろに英数字が続けば別の型番：E500 は E500S ではない）。</summary>
    /// <param name="fileName">ファイル名（拡張子なし）。</param>
    /// <param name="written">型番の書き方（<see cref="FileNamesOf"/> の1つ）。大文字・小文字は区別しない。</param>
    /// <returns>入っていれば <c>true</c>。</returns>
    internal static bool Names(string fileName, string written) {
        int at = fileName.IndexOf(written, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return false;
        int after = at + written.Length;
        return after == fileName.Length || !char.IsLetterOrDigit(fileName[after]);
    }
    // The ROMs at hand, by version (pc-e500_tools docs/analysis 27, the table of models):
    // the upper digit is the revision, the lower one the model code.
    // 手元の ROM のバージョンと機種（解析資料 27 章の機種の一覧。上の桁が改訂、下の桁が機種コード）。
    /// <summary>手元の ROM のバージョン（「7.2」など）と、その外観の型番。</summary>
    static readonly (string Version, string Model)[] KnownRoms = [("2.1","PC-1480U"),("2.2","PC-E500"),("3.2","PC-E500"),("7.2","PC-E500"),("6.2","PC-E500BL(PJ)"),
        ("5.3","PC-E500"),("6.3","PC-E500"),("7.3","PC-E500"),("8.3","PC-E500S"),("6.4","PC-1490UII"),("8.4","PC-U6000"),("7.5","PC-E550"),("8.5","PC-E650")];
    /// <summary>ROM に合う外観。ROM の大きさと機種コードで候補を絞り、ファイル名に候補の型番が入っていればそれにする。
    /// なければ ROM のバージョンから、知らないバージョンなら機種コードから決める。</summary>
    /// <param name="fileName">ROM のファイル名（拡張子なし）</param>
    /// <param name="romKB">ROM の容量（256 か 384）</param>
    /// <param name="code">機種コード（バージョンの下の桁）</param>
    /// <param name="version">バージョン（「7.2」など）</param>
    /// <returns>外観の型番（<see cref="Looks"/> のどれか）。</returns>
    internal static string LookOfRom(string fileName, int romKB, int code, string version) {
        // The PC-1490U's ROM is not at hand: a model code 4 one is taken for the PC-1490UII
        // unless its file is named PC-1490U.
        // PC-1490U の ROM は手元にない。機種コード 4 は、ファイル名が PC-1490U でなければ PC-1490UII にする。
        string[] family = (romKB == 384, code) switch {
            (true, 3) => ["PC-E500S"],
            (true, 4) => ["PC-U6000"],
            (true, _) => ["PC-E650"],
            (false, 1) => ["PC-1480U"],
            (false, 2) => ["PC-E500", "PC-E500BL(PJ)"],
            (false, 4) => ["PC-1490UII", "PC-1490U"],
            (false, 5) => ["PC-E550"],
            _ => ["PC-E500"]
        };
        foreach (string model in family)
            if (FileNamesOf(model).Any(written => Names(fileName, written)))
                return model;
        foreach (var (romVersion, model) in KnownRoms)
            if (romVersion == version && family.Contains(model))
                return model;
        return family[0];
    }
    /// <summary>本体の絵の幅（仮想の座標）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>809（PC-E650 の形）か 775（PC-E500 の形）。</returns>
    internal static float CanvasWidth(bool wide) => wide ? 809 : 775;
    // The PC-E650 case's keys were measured on a PC-E500S whose lid was put under it, standing
    // out at the sides and the bottom: the case itself (as on the PC-E650 and PC-U6000 with no lid)
    // is narrower, so its picture starts right of and above the origin of those measures.
    /// <summary>本体の絵の左上（仮想の座標）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>(14.5, -9)（PC-E650 の形）か (0, 0)。</returns>
    internal static PointF CanvasOrigin(bool wide) => wide ? new(14.5f, -9) : new(0, 0);
    /// <summary>ケースの外形（仮想の座標。ふたは含まない）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>ケースの外形の四角。</returns>
    internal static RectangleF Outline(bool wide) => wide ? new(22.5f, 3, 793, 376) : new(8, 13, 759, 374);
    /// <summary>外観のキーの一覧を作る。</summary>
    /// <param name="model">外観（型番。知らなければ PC-E500）</param>
    /// <returns>新しいキーの一覧（並べた順）。</returns>
    internal static List<Key> KeysOf(string model) {
        var look = LookOf(model);
        var builder = new Builder(look);
        if (look.Wide)
            builder.Wide();
        else
            builder.E500();
        return builder.Keys;
    }
    /// <summary>キーの絵が届く範囲：上の印字、押したときのずれと影、右下の句読点まで。</summary>
    /// <param name="key">キー。</param>
    /// <returns>キーの位置を左右に 12、上に 17、下に 6 広げた四角（仮想の座標）。</returns>
    internal static RectangleF KeyArea(Key key) =>
        new(key.Bounds.X - 12, key.Bounds.Y - 17, key.Bounds.Width + 24, key.Bounds.Height + 23);
    /// <summary>LCD と表示シンボルの範囲（仮想の座標）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>範囲の四角。</returns>
    internal static RectangleF LcdRegion(bool wide) => wide ? new(91.5f, 82.7f, 402.5f, 96.3f) : new(72, 89, 381, 95);
    /// <summary>LCD の 240×32 ドットの範囲（仮想の座標）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>範囲の四角。</returns>
    internal static RectangleF DotRegion(bool wide) => wide ? new(98, 100.5f, 392, 65) : new(79.3f, 112.5f, 367.7f, 67);
    /// <summary>LCD のガラス（緑の面）の範囲と、上端・下端の色。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>範囲（<see cref="LcdRegion"/> と同じ）と、上下のグラデーションの色。</returns>
    internal static (RectangleF Rect, Color Top, Color Bottom) GlassPanel(bool wide) =>
        (LcdRegion(wide), Color.FromArgb(185, 211, 164), Color.FromArgb(158, 186, 146));
    /// <summary>LCD の枠（黒い縁）の範囲。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>範囲の四角（仮想の座標）。</returns>
    internal static RectangleF Bezel(bool wide) => wide ? new(52, 70.4f, 488.4f, 117) : new(33, 77, 456, 118);
    /// <summary>◀ ▶ キーを囲む「PLAY BACK」の枠（上の辺は文字の高さの中ほど）。</summary>
    /// <param name="wide">ふたの付く PC-E650 の形のケースなら <c>true</c>。</param>
    /// <returns>枠の四角（仮想の座標）。</returns>
    internal static RectangleF TransportFrame(bool wide) => wide ? new(416, 330, 78, 29) : new(373.4f, 348, 71, 29);
    // Printed beside a key the same on every case, by key: the kana punctuation
    // off the lower right corner, and the BASIC character small beside ÷ and ×.
    /// <summary>どの外観でも同じ、キーに添える印字（右下のかなの句読点と、÷ × に添える BASIC の文字）。</summary>
    static readonly Dictionary<string, (string Lower, string Minor)> Marks = new() {
        ["("] = ("「", ""), [")"] = ("」", ""), [","] = ("、", ""), ["."] = ("。", ""), ["+"] = ("・", ""),
        ["/"] = ("", "/"), ["*"] = ("", "*")
    };
    /// <summary>キーを並べる役。</summary>
    /// <param name="look">並べる機種の見た目（印字の違いに使う）。</param>
    sealed class Builder(Look look)
    {
        /// <summary>並べたキー。</summary>
        internal readonly List<Key> Keys = [];
        /// <summary>キーを1つ一覧に加える（引数は Key と同じ。右下の印字と、小さく添える BASIC の文字は Marks から決まる）。</summary>
        /// <param name="id">キーの名前（Keyboard.Codes のキー）。</param>
        /// <param name="label">キートップの文字。</param>
        /// <param name="x">左端（仮想の座標）。</param>
        /// <param name="y">上端（仮想の座標）。</param>
        /// <param name="w">幅。</param>
        /// <param name="h">高さ。</param>
        /// <param name="shift">キーの上の SHIFT の印字。</param>
        /// <param name="extra">キーの上の別の印字。</param>
        /// <param name="style">形と色の種類（<see cref="Key.Style"/>）。</param>
        void Add(
            string id, string label, float x, float y, float w, float h,
            string shift = "", string extra = "", int style = 0) {
            var (lower, minor) = Marks.GetValueOrDefault(id, ("", ""));
            if (look.English)
                lower = "";
            Keys.Add(new(id, label, new(x, y, w, h), shift, extra, style, lower, minor));
        }
        /// <summary>Q〜P の上の SHIFT の印字。</summary>
        static readonly string[] Shifts = ["!", "\"", "#", "$", "%", "&", "'", "<", ">", "@"];
        // M carries no shifted legend on the real cases, though SHIFT+M types ` by the
        // ROM's table, which text input follows (Keyboard.Shifted).
        /// <summary>いちばん下の文字の段のキー（Z〜;）。</summary>
        static readonly string[] ZRow = ["Z", "X", "C", "V", "B", "N", "M", ",", ";"];
        /// <summary>A〜L の上の SHIFT の印字（G の上は、かなのない機種なら \、ほかは ¥）。</summary>
        string[] AShifts => ["[", "]", "{", "}", look.English ? "\\" : "¥", "¦", "~", "_", "^"];
        /// <summary>関数キーの名前（3段×6列）。</summary>
        static readonly string[][] Scientific = [["HYP", "SIN", "COS", "TAN", "FSE", "C-CE"], ["HEX", "DEG", "LN", "LOG", "1/x", "STAT"], ["EXP", "^", "SQRT", "x²", "(", ")"]];
        /// <summary>関数キーのキートップの文字。</summary>
        static readonly string[][] SciLabels = [["hyp", "sin", "cos", "tan", "FSE", "C·CE"], ["→HEX", "→DEG", "ln", "log", "1/x", "↕"], ["EXP", "yˣ", "√", "x²", "(", ")"]];
        /// <summary>関数キーの上の印字。</summary>
        static readonly string[][] SciLegends = [["archyp", "sin⁻¹", "cos⁻¹", "tan⁻¹", "TAB", "CA"], ["→DEC", "→D.MS", "eˣ", "10ˣ", "→rθ", "TITLE"], ["π", "x√y", "³√", "%", "→xy", "n!"]];
        /// <summary>数字キーの名前（4段×5列）。</summary>
        static readonly string[][] Numeric = [["7", "8", "9", "/", "DEL"], ["4", "5", "6", "*", "BS"], ["1", "2", "3", "-", "INS"], ["0", "+/-", ".", "+", "="]];
        /// <summary>数字キーのキートップの文字。</summary>
        static readonly string[][] NumLabels = [["7", "8", "9", "÷", "DEL"], ["4", "5", "6", "×", "BS"], ["1", "2", "3", "−", "INS"], ["0", "+/−", "•", "+", "="]];
        /// <summary>数字キーの右端の列の上の印字（段の順）。</summary>
        static readonly string[] Memory = ["x→M", "RM", "M+", ""];
        /// <summary>機種で違う、左下の段（CTRL・CAPS・カナか ANS）。</summary>
        /// <param name="y">段の上端（仮想の座標）。</param>
        /// <param name="h">キーの高さ。</param>
        /// <param name="ctrl">CTRL の左端。</param>
        /// <param name="ctrlW">CTRL の幅。</param>
        /// <param name="caps">CAPS の左端。</param>
        /// <param name="kana">カナ（または ANS）の左端。</param>
        /// <param name="w">CAPS とカナの幅。</param>
        void LowerRow(float y, float h, float ctrl, float ctrlW, float caps, float kana, float w) {
            Add("CTRL", "CTRL", ctrl, y, ctrlW, h, shift: look.Timer ? "タイマー" : "", style: 8);
            Add("CAPS", "CAPS", caps, y, w, h, shift: look.English ? "" : "小文字", style: 8);
            // The PC-E500S has no kana: the key in its place types ANS.
            if (look.English)
                Add("KANA", "ANS", kana, y, w, h, style: 8);
            else
                Add("KANA", "カナ", kana, y, w, h, shift: "ー", style: 8);
        }
        /// <summary>PF キーの上の機能名（5つそろっていなければ空の文字を5つ）。</summary>
        string[] Functions => look.Functions.Length == 5 ? look.Functions : ["", "", "", "", ""];
        /// <summary>PC-E500 の形のケースのキーを並べる（位置は PC-E550 の写真で測った値）。</summary>
        internal void E500() {
            Add("TEXT", "↕", 25, 216, 27.5f, 17, style: 8);
            for (int i = 0; i < 5; i++)
                Add("F" + (i + 1), "PF" + (i + 1), 73.4f + i * 77.65f, 216, 65.5f, 16.5f,
                    extra: Functions[i], style: 1);
            Add("2ndF", "2ndF", 462.5f, 214.5f, 27, 17.5f, style: 2);
            Add("MENU", "MENU", 25, 250.5f, 27.5f, 18, shift: "CAL", style: 3);
            Add("BASIC", "BASIC", 25, 285.5f, 27.5f, 18.5f, shift: "AER", style: 3);
            Add("RESET", "", 64, 288.4f, 12.6f, 12, style: 7);
            Add("OFF", "OFF", 26.6f, 320, 28, 20, style: 8);
            Add("ON/BRK", "ON", 67, 320, 26, 20, shift: "BREAK", style: 8);
            Add("SHIFT", "SHIFT", 27.5f, 356, 36.5f, 19.6f, style: 2);
            // The three letter rows share a pitch; A stands a quarter key right of Q, Z three quarters.
            for (int i = 0; i < 10; i++) {
                string letter = "QWERTYUIOP"[i].ToString();
                Add(letter, letter, 73.4f + i * 38.89f, 248, 28.2f, 21, Shifts[i]);
            }
            for (int i = 0; i < 9; i++) {
                string letter = "ASDFGHJKL"[i].ToString();
                Add(letter, letter, 83.75f + i * 38.75f, 284, 28, 20.5f, AShifts[i]);
            }
            for (int i = 0; i < 9; i++)
                Add(ZRow[i], ZRow[i], 104.7f + i * 38.8f, 320, 26.5f, 20, i == 7 ? "?" : i == 8 ? ":" : "");
            Add("STO", "STO", 462.5f, 248, 26.5f, 20, style: 8);
            Add("RCL", "RCL", 453.75f, 284, 35.25f, 20, shift: look.English ? "" : "ANS", style: 8);
            Add("ENTER", "↵", 454.7f, 318.4f, 35.3f, 57.6f, shift: "P↔NP", style: 4);
            LowerRow(356, 19.6f, 95.3f, 35.7f, 143.75f, 182.8f, 26.3f);
            Add("SPACE", "SPACE", 221, 355, 67, 20.5f);
            Add("DOWN", "↓", 299, 356, 26, 19.6f, style: 8);
            Add("UP", "↑", 337.5f, 356, 25.5f, 19.6f, style: 8);
            Add("LEFT", "◀", 376.6f, 356, 26.4f, 19.6f, style: 8);
            Add("RIGHT", "▶", 415.6f, 356, 25.4f, 19.6f, style: 8);
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 6; c++)
                    Add(Scientific[r][c], SciLabels[r][c], 512 + c * 41.6f, 97 + r * 35.5f, 29, 18,
                        SciLegends[r][c], style: ScientificStyle(r, c));
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 5; c++)
                    Add(Numeric[r][c], NumLabels[r][c], 513.3f + c * 50.15f, 219.3f + r * 43, 36, 26,
                        NumericShift(r, c), NumericExtra(r, c), 6);
        }
        /// <summary>ふたの付く PC-E650 の形のケース（PC-E650・PC-E500S・PC-U6000）のキーを並べる（位置は PC-E500S の写真で測った値）。</summary>
        internal void Wide() {
            Add("TEXT", "↕", 46, 205.5f, 30, 15, style: 8);
            for (int i = 0; i < 5; i++)
                Add("F" + (i + 1), "PF" + (i + 1), 97 + i * 83.25f, 205.5f, 69.5f, 15, extra: Functions[i], style: 1);
            Add("2ndF", "2ndF", 512, 205.5f, 28, 15, style: 2);
            Add("MENU", "MENU", 46, 237.5f, 30, 16.5f, shift: "CAL", style: 3);
            Add("BASIC", "BASIC", 46, 271, 30, 17, shift: "AER", style: 3);
            Add("RESET", "", 83, 272, 14, 14, style: 7);
            Add("OFF", "OFF", 44, 305.5f, 30, 17.5f, style: 8);
            Add("ON/BRK", "ON", 86, 305.5f, 30, 17.5f, shift: "BREAK", style: 8);
            Add("SHIFT", "SHIFT", 44, 340, 39, 17.5f, style: 2);
            for (int i = 0; i < 10; i++) {
                string letter = "QWERTYUIOP"[i].ToString();
                Add(letter, letter, 97.5f + i * 41.5f, 238, 29, 16, Shifts[i]);
            }
            for (int i = 0; i < 9; i++) {
                string letter = "ASDFGHJKL"[i].ToString();
                Add(letter, letter, 108 + i * 41.6f, 271, 29, 17, AShifts[i]);
            }
            for (int i = 0; i < 9; i++)
                Add(ZRow[i], ZRow[i], 128.5f + i * 41.6f, 305.5f, 29, 17.5f, i == 7 ? "?" : i == 8 ? ":" : "");
            Add("STO", "STO", 512, 238, 28, 16, style: 8);
            Add("RCL", "RCL", 502.5f, 271, 38.5f, 17, shift: look.English ? "" : "ANS", style: 8);
            Add("ENTER", "↵", 504, 305, 37, 51, shift: "P↔NP", style: 4);
            LowerRow(340, 17.5f, 119, 38.5f, 170.5f, 212, 29);
            Add("SPACE", "SPACE", 253.5f, 339, 70.5f, 18);
            Add("DOWN", "▼", 337, 339.5f, 29, 17, style: 8);
            Add("UP", "▲", 379, 339.5f, 28.5f, 17, style: 8);
            Add("LEFT", "◀", 421, 339.5f, 29, 17, style: 8);
            Add("RIGHT", "▶", 462, 339.5f, 28.5f, 17, style: 8);
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 6; c++)
                    Add(Scientific[r][c], SciLabels[r][c], 567.5f + c * 39.3f, 99 + r * 32, 25.5f, 14.5f,
                        SciLegends[r][c], style: ScientificStyle(r, c));
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 5; c++)
                    Add(Numeric[r][c], NumLabels[r][c], 570 + c * 47.5f, 211.7f + r * 40.2f, 32.5f, 22.5f,
                        NumericShift(r, c), NumericExtra(r, c), 6);
        }
        /// <summary>関数キーの形と色の種類（C·CE だけは C・CE のキーと同じ）。</summary>
        /// <param name="row">段（0〜2）。</param>
        /// <param name="column">列（0〜5）。</param>
        /// <returns>5（C·CE）か 9。</returns>
        static int ScientificStyle(int row, int column) => row == 0 && column == 5 ? 5 : 9;
        /// <summary>数字キーの上の SHIFT の印字（• の上の DRG だけ）。</summary>
        /// <param name="row">段（0〜3）。</param>
        /// <param name="column">列（0〜4）。</param>
        /// <returns>"DRG" か ""。</returns>
        static string NumericShift(int row, int column) => row == 3 && column == 2 ? "DRG" : "";
        /// <summary>数字キーの上の別の印字（右端の列の x→M・RM・M+）。</summary>
        /// <param name="row">段（0〜3）。</param>
        /// <param name="column">列（0〜4）。</param>
        /// <returns>右端の列なら <see cref="Memory"/> のその段の印字、ほかは ""。</returns>
        static string NumericExtra(int row, int column) => column == 4 ? Memory[row] : "";
    }
}
