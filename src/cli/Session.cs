// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System.Text;
namespace PokeCom;

/// <summary>コアの関数のうち、デバッグ用の書き込みをするもの。</summary>
/// <remarks>
/// CLI の set_register・poke_imem だけが使う。ほかのネイティブ関数は <see cref="Native"/> にある。
/// </remarks>
internal static class DebugNative
{
    /// <summary>CPU のレジスタを書く（e500_set_reg）。</summary>
    /// <remarks>
    /// コアが値をレジスタの幅に切り詰める（A・IL・F は 8 ビット、BA・I は 16 ビット、ほかは 20 ビット）。
    /// <paramref name="id"/> が範囲の外か REG_PC なら何もしない。
    /// </remarks>
    /// <param name="m">本体（<see cref="PokeCom.Core.Handle"/>）。</param>
    /// <param name="id">ネイティブの REGNAME の番号（<see cref="Session.Registers"/> の値）。</param>
    /// <param name="value">書く値。</param>
    [DllImport("e500core", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void e500_set_reg(IntPtr m, int id, uint value);
    /// <summary>CPU の内部 RAM に書く（e500_debug_write_imem）。</summary>
    /// <remarks>書けるのは 00h〜EEh だけ。範囲の外を 1 バイトでも含めば、何も書かない。</remarks>
    /// <param name="m">本体（<see cref="PokeCom.Core.Handle"/>）。</param>
    /// <param name="at">書き始める内部 RAM の番地（00h〜EEh）。</param>
    /// <param name="data">書くバイト列。</param>
    /// <param name="length"><paramref name="data"/> のうち書くバイト数（1 以上）。</param>
    /// <returns>書けば <c>1</c>。範囲の外か、本体・データのどちらかがなければ <c>0</c>。</returns>
    [DllImport("e500core", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int e500_debug_write_imem(IntPtr m, int at, byte[] data, int length);
}

/// <summary>本体の構成（アプリの「設定」のうち、画面に関係しないもの）。</summary>
/// <param name="Rom">ROM のファイル</param>
/// <param name="Ram">内蔵 RAM（KB）</param>
/// <param name="Card">RAM カードのイメージファイル（空ならなし）</param>
/// <param name="Disk">CE-140F のフォルダ（空なら、一時フォルダ）</param>
/// <param name="DiskReadOnly">CE-140F を書き込み禁止にするか</param>
/// <param name="DiskConnected">CE-140F を接続するか</param>
/// <param name="Printer">CE-126P を接続するか</param>
/// <param name="AutoPowerOff">自動電源 OFF を働かせるか</param>
internal sealed record Setup(
    string Rom,
    int Ram = 32,
    string Card = "",
    string Disk = "",
    bool DiskReadOnly = false,
    bool DiskConnected = true,
    bool Printer = true,
    bool AutoPowerOff = false);

// A machine with no window, run as fast as the PC goes: what the command line
// and the MCP server work on. It is a machine of its own: the RAM files and
// settings of the emulator with a window are never touched. Its CE-140F is a
// scratch folder unless one is given, and a RAM card only the file given.
/// <summary>画面のない本体1台。普段のエミュレータの RAM・設定には触れず、PC の速さいっぱいで動かす。</summary>
/// <remarks>
/// <see cref="Ops"/> が1つだけ持つ。作ったら <see cref="Boot"/> で BASIC の表示まで進めてから使い、
/// 使い終わったら <see cref="Dispose"/> する。1つのスレッドから使う。
/// </remarks>
internal sealed class Session : IDisposable
{
    /// <summary>エミュレータの1秒のサイクル数。</summary>
    internal const int CpuHz = 768000;
    /// <summary>
    /// キー操作のあとに進めるサイクル数。<c>KeyDownCycles</c> は最後のキーを押したあと、<c>KeyUpCycles</c> は
    /// 1つ離すごと、<c>ShiftCycles</c> は同時押しの前のキー（SHIFT など）を押す・離すごと。
    /// <c>Slice</c> は <see cref="Run"/> が1回に進めるサイクル数（1/64 秒）。
    /// </summary>
    const int KeyDownCycles = 18000, KeyUpCycles = 24000, ShiftCycles = 18000, Slice = CpuHz / 64;
    /// <summary>内蔵 RAM の上端の次の番地、RAM カードの先頭、システムの番地の先頭（BFC00h）。</summary>
    const int InternalRamEnd = 0xc0000, CardStart = 0x40000, SystemStart = 0xbfc00;
    /// <summary>今のコア。</summary>
    /// <value><see cref="Configure"/> で内蔵 RAM の容量かカードが変わると、新しいコアに替わる。</value>
    internal Core Core {
        get; private set;
    }
    /// <summary>今の構成。</summary>
    internal Setup Setup {
        get; private set;
    }
    /// <summary>CE-126P の紙。コアを作り直しても同じものを使い続ける。</summary>
    internal PrinterPaper Paper { get; } = new();
    /// <summary>このセッションの一時フォルダ（CE-140F のフォルダの既定。<see cref="Dispose"/> で消す）。</summary>
    readonly string scratch;
    /// <summary>コアから音を取り出すバッファ（48kHz で1秒分のサンプル）。</summary>
    readonly short[] sound = new short[48000];
    /// <summary>RAM カードの、最後にファイルと同じだった中身（<see cref="SaveCard"/> が比べる）。</summary>
    byte[] cardSaved = [];
    /// <summary>録音中の音（録音していなければ null）。</summary>
    internal List<short>? Recording {
        get; set;
    }

    /// <summary>構成どおりのコアを作る（電源を入れただけ。BASIC の表示には <see cref="Boot"/> で進める）。</summary>
    /// <remarks>一時フォルダを作る。コアを作れなければ、一時フォルダを消してから例外をそのまま投げる。</remarks>
    /// <param name="setup">構成（<see cref="PokeCom.Setup.Rom"/> は見つかった ROM のパス）。</param>
    internal Session(Setup setup) {
        Setup = setup;
        scratch = Directory.CreateTempSubdirectory("pokecom-e500-").FullName;
        try {
            Core = Make(setup);
        } catch {
            Directory.Delete(scratch, true);
            throw;
        }
    }
    /// <summary>構成どおりのコアを作り、CE-126P・CE-140F をつなぐ。</summary>
    /// <remarks>RAM カードの今の中身を、ファイルと同じものとして覚える。途中で失敗すれば、作ったコアを閉じてから例外を投げ直す。</remarks>
    /// <param name="s">構成。</param>
    /// <returns>作ったコア。</returns>
    Core Make(Setup s) {
        var core = new Core(s.Rom, s.Ram, s.Card.Length > 0 ? s.Card : null) { Paper = Paper };
        try {
            core.PrinterConnected = s.Printer;
            Mount(core, s);
            cardSaved = core.CardImage();
            return core;
        } catch {
            core.Dispose();
            throw;
        }
    }
    /// <summary>状態ファイルを読み、構成の内蔵 RAM の容量をその状態のものにする。</summary>
    /// <remarks>構成が古い容量のままだと、次の <see cref="Configure"/> で RAM の中身が消える。</remarks>
    /// <param name="path">状態ファイル（*.e500state）のパス。</param>
    /// <exception cref="InvalidDataException">ファイルが不正、ROM が違う、またはカードの容量が違う（<see cref="Core.Load"/>）。</exception>
    internal void Load(string path) {
        Core.Load(path);
        Setup = Setup with {
            Ram = Core.InternalKB
        };
    }
    /// <summary>構成どおりに CE-140F をつなぐ（接続しないなら外す。フォルダが空なら一時フォルダ）。</summary>
    /// <param name="core">つなぐ先のコア。</param>
    /// <param name="s">構成（<see cref="PokeCom.Setup.DiskConnected"/>・<see cref="PokeCom.Setup.Disk"/>・<see cref="PokeCom.Setup.DiskReadOnly"/> を見る）。</param>
    void Mount(Core core, Setup s) {
        string? folder = !s.DiskConnected ? null : s.Disk.Length > 0 ? s.Disk : scratch;
        core.MountDisk(folder, s.DiskReadOnly);
    }
    /// <summary>CE-140F のフォルダ（接続していなければ例外）。</summary>
    /// <value>構成のフォルダ。空なら、このセッションの一時フォルダ。</value>
    /// <exception cref="InvalidOperationException">CE-140F を接続していない。</exception>
    internal string DriveFolder {
        get {
            if (!Setup.DiskConnected)
                throw new InvalidOperationException(L.T("CE-140F は接続されていません。", "The CE-140F is not connected."));
            return Setup.Disk.Length > 0 ? Setup.Disk : scratch;
        }
    }
    /// <summary>RAM カードが変わっていれば書き、コアを閉じて一時フォルダを消す。</summary>
    /// <remarks>一時フォルダを消せない（使用中など）ときは、そのまま残す。</remarks>
    public void Dispose() {
        try {
            SaveCard();
        } finally {
            Core.Dispose();
            try {
                Directory.Delete(scratch, true);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    /// <summary>RAM カードの中身が変わっていれば、イメージファイルに書く。</summary>
    /// <remarks>カードがなければ何もしない。<see cref="Ops.Do"/> が操作のたびに呼ぶ。</remarks>
    internal void SaveCard() {
        if (!Core.HasCard)
            return;
        var now = Core.CardImage();
        if (now.AsSpan().SequenceEqual(cardSaved))
            return;
        Core.SaveCard();
        cardSaved = now;
    }
    // The settings a machine in use can take at once are taken at once; another
    // RAM size or card is another machine, switched on afresh. The internal RAM
    // goes over when its size stays, as it does in the emulator with a window.
    /// <summary>
    /// 構成を変える。内蔵 RAM の容量かカードが変われば、電源を入れ直す（容量が同じなら内蔵 RAM の中身は残す）。
    /// </summary>
    /// <remarks>
    /// ROM・内蔵 RAM・カードが同じなら、CE-140F と CE-126P だけをその場でつなぎ直す。
    /// どれかが違えば、カードを書いてからコアを作り直し、15 ピンのシリアルをつないでいたらつなぎ直して、<see cref="Boot"/> まで進める。
    /// 内蔵 RAM の中身を移すのは、ROM が同じで容量も同じときだけ。
    /// </remarks>
    /// <param name="next">新しい構成。</param>
    /// <returns>電源を入れ直したか</returns>
    internal bool Configure(Setup next) {
        if (next.Rom == Setup.Rom && next.Ram == Setup.Ram && next.Card == Setup.Card) {
            bool diskChanged = next.DiskConnected != Setup.DiskConnected
                || next.Disk != Setup.Disk
                || next.DiskReadOnly != Setup.DiskReadOnly;
            if (diskChanged)
                Mount(Core, next);
            if (next.Printer != Setup.Printer)
                Core.PrinterConnected = next.Printer;
            Setup = next;
            return false;
        }
        SaveCard();
        var memory = new byte[Core.InternalKB * 1024];
        Native.e500_memory(Core.Handle, 0, memory, memory.Length, 0);
        var old = Core;
        bool sameRom = next.Rom == Setup.Rom;
        Core = Make(next);
        Setup = next;
        old.Dispose();
        if (sioConnected)
            Core.SioConnected = true;
        if (sameRom && Core.InternalKB * 1024 == memory.Length)
            Native.e500_memory(Core.Handle, 0, memory, memory.Length, 1);
        Boot();
        return true;
    }

    /// <summary>
    /// CPU を動かし、音を取り出す（録音中ならためる）。シリアルをつないでいれば、本体が送ったバイトもためる。
    /// </summary>
    /// <remarks>自動電源 OFF を止める処理はしない（それは <see cref="Run"/> がする）。</remarks>
    /// <param name="cycles">進めるサイクル数。</param>
    /// <exception cref="InvalidOperationException">CPU が未定義の命令で止まった（<see cref="PokeCom.Core.Run"/>）。</exception>
    void Step(int cycles) {
        Core.Run(cycles);
        int samples;
        while ((samples = Native.e500_audio(Core.Handle, sound, sound.Length)) > 0)
            Recording?.AddRange(sound.AsSpan(0, samples));
        if (sioConnected)
            SioOut.AddRange(Core.SioReceive());
    }
    /// <summary>15 ピンのシリアルに PC をつないだか（<see cref="ConnectSio"/> で true になり、そのまま）。</summary>
    bool sioConnected;
    /// <summary>本体が 15 ピンのシリアルで送ったバイト（sio_received が取り出すまで）。</summary>
    internal List<byte> SioOut { get; } = new();
    /// <summary>15 ピンのシリアルに PC をつなぐ（つないだあとは、本体が送ったバイトを SioOut にためる）。</summary>
    /// <remarks>もうつないでいれば何もしない。<see cref="Configure"/> でコアが替わっても、つないだままにする。</remarks>
    internal void ConnectSio() {
        if (!sioConnected) {
            Core.SioConnected = true;
            sioConnected = true;
        }
    }
    /// <summary>本体を seconds 秒（エミュレータの時間）動かす。</summary>
    /// <remarks>
    /// 1/64 秒ずつ進め、構成で自動電源 OFF を働かせないときは、そのたびに残り時間を戻す（<see cref="PokeCom.Core.HoldPower"/>）。
    /// </remarks>
    /// <param name="seconds">動かす秒数（エミュレータの時間）。0 以下なら何もしない。</param>
    /// <exception cref="InvalidOperationException">CPU が未定義の命令で止まった（<see cref="PokeCom.Core.Run"/>）。</exception>
    internal void Run(double seconds) {
        for (long left = (long)(seconds * CpuHz); left > 0; left -= Slice) {
            Step((int)Math.Min(left, Slice));
            if (!Setup.AutoPowerOff)
                Core.HoldPower();
        }
    }
    /// <summary>表示シンボル BUSY・RUN・PRO。</summary>
    /// <returns>それぞれが点いているか。</returns>
    internal (bool Busy, bool Run, bool Pro) Mode() {
        int symbols = Native.e500_symbols(Core.Handle, 0);
        return ((symbols & 1) != 0, (symbols & 2) != 0, (symbols & 4) != 0);
    }
    /// <summary>電源が切れているか（CPU の状態のビット 0）。</summary>
    internal bool PowerOff => (Native.e500_status(Core.Handle) & 1) != 0;
    /// <summary>点いている表示シンボルの名前。</summary>
    /// <remarks>DE・G・RAD の組み合わせは DEG・GRAD・RAD の1つにまとめる。</remarks>
    /// <returns>BUSY・RUN・PRO・DBL・小文字・カナ・HYP・CAPS・2ndF・PRINT・E・角度・BATT のうち、点いているものの名前（この順）。</returns>
    internal List<string> Symbols() {
        int a = Native.e500_symbols(Core.Handle, 0);
        int b = Native.e500_symbols(Core.Handle, 4);
        int c = Native.e500_symbols(Core.Handle, 5);
        int d = Native.e500_symbols(Core.Handle, 6);
        var on = new List<string>();
        var named = new[] {
            ("BUSY", a, 1), ("RUN", a, 2), ("PRO", a, 4), ("DBL", a, 8),
            ("小文字", b, 1), ("カナ", b, 2), ("HYP", b, 4), ("CAPS", b, 8), ("2ndF", b, 16),
            ("PRINT", c, 1), ("E", c, 2)
        };
        foreach (var (name, value, mask) in named)
            if ((value & mask) != 0)
                on.Add(name);
        // DE + G + RAD read DEG / GRAD / RAD, as on the glass.
        string? angle = (c & 0x1c) switch {
            0x18 => "DEG",
            0x0c => "GRAD",
            0x04 => "RAD",
            _ => null
        };
        if (angle is not null)
            on.Add(angle);
        if ((d & 1) != 0)
            on.Add("BATT");
        return on;
    }
    /// <summary>LCD の表示を文字にする（40桁×4行、行の区切りは LF）。</summary>
    /// <returns>ROM のフォントと照らして読み取った文字列（<see cref="PokeCom.Core.ScreenText"/>）。</returns>
    internal string Screen() => Core.ScreenText().Replace("\r\n", "\n");
    /// <summary>LCD のドットを PNG にする。</summary>
    /// <param name="scale">1ドットのピクセル数（<see cref="Png.Lcd"/> に渡す）。</param>
    /// <returns>PNG ファイルの中身。</returns>
    internal byte[] Picture(int scale = 4) {
        Core.Refresh();
        return Png.Lcd(Core.Pixels, scale);
    }
    /// <summary>CE-126P の紙の文字（印字の全部）。</summary>
    /// <returns>行の区切りは LF、最後の改行は除く。印字がなければ空。</returns>
    internal string Printed() => Paper.Text().Replace("\r\n", "\n").TrimEnd('\n');

    // ---- keys ----
    /// <summary>キーの名前とキーコード（<see cref="Keyboard.Codes"/> に別名 BRK・ON・CLS・PF1〜PF5 を足したもの。大文字小文字を区別しない）。</summary>
    static readonly Dictionary<string, int> codes = new(Keyboard.Codes, StringComparer.OrdinalIgnoreCase) {
        ["BRK"] = Keyboard.Codes["ON/BRK"], ["ON"] = Keyboard.Codes["ON/BRK"], ["CLS"] = Keyboard.Codes["C-CE"],
        ["PF1"] = Keyboard.Codes["F1"], ["PF2"] = Keyboard.Codes["F2"], ["PF3"] = Keyboard.Codes["F3"],
        ["PF4"] = Keyboard.Codes["F4"], ["PF5"] = Keyboard.Codes["F5"]
    };
    /// <summary>キーの名前1つをキーコードにする。</summary>
    /// <param name="name">キーの名前（前後の空白は除く）。</param>
    /// <returns>キーコード（行×8＋ビット）。</returns>
    /// <exception cref="ArgumentException">その名前のキーがない（使える名前の一覧を添える）。</exception>
    static int Code(string name) {
        if (codes.TryGetValue(name.Trim(), out int code))
            return code;
        throw new ArgumentException(
            L.T($"キー {name} はありません。使える名前: ", $"There is no key {name}. The names are: ")
            + string.Join(" ", Keyboard.Codes.Keys));
    }
    // "+" itself and "+/-" are keys too.
    /// <summary>+ でつないだキーの名前を、キーコードの並びにする。</summary>
    /// <remarks>名前全体が1つのキーの名前（「+」「+/-」など）なら、分けずにそのキーにする。</remarks>
    /// <param name="names">キーの名前（例：<c>SHIFT+Q</c>）。</param>
    /// <returns>キーコード（書いた順）。</returns>
    /// <exception cref="ArgumentException">名前がない、または知らないキーがある。</exception>
    static int[] Codes(string names) {
        string[] parts = codes.ContainsKey(names) ? [names] : names.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            throw new ArgumentException(L.T("キーの名前がありません。", "No key was named."));
        return parts.Select(Code).ToArray();
    }
    /// <summary>キーの名前が正しいかだけを確かめる。</summary>
    /// <remarks>本体は動かさない。キーを押す前に、全部の名前を先に確かめるのに使う。</remarks>
    /// <param name="names">+ でつないでもよいキーの名前。</param>
    /// <exception cref="ArgumentException">名前がない、または知らないキーがある。</exception>
    internal static void CheckKey(string names) => Codes(names);
    /// <summary>キーを1つ押して離す（names を + でつなぐと、前のものを押したまま。例：SHIFT+Q）。</summary>
    /// <remarks>前から順に押し、逆の順に離す。押す・離すたびに少しずつ本体を進める。</remarks>
    /// <param name="names">キーの名前。+ でつなぐと同時押し。</param>
    /// <param name="hold">全部を押したあと、離す前に動かす秒数（エミュレータの時間）。<c>0</c> ならすぐ離す。</param>
    /// <exception cref="ArgumentException">名前がない、または知らないキーがある。</exception>
    internal void Key(string names, double hold = 0) {
        var keys = Codes(names);
        for (int i = 0; i < keys.Length; i++) {
            Core.Key(keys[i], true);
            Step(i == keys.Length - 1 ? KeyDownCycles : ShiftCycles);
        }
        if (hold > 0)
            Run(hold);
        foreach (int code in keys.Reverse()) {
            Core.Key(code, false);
            Step(KeyUpCycles);
        }
    }
    /// <summary>キーを押したままにする、または離す。</summary>
    /// <remarks>key_down・key_up が使う。キー1つごとに本体を少し進める。</remarks>
    /// <param name="names">キーの名前（+ でつなぐと、その全部）。</param>
    /// <param name="down">押すなら true、離すなら false。</param>
    /// <exception cref="ArgumentException">名前がない、または知らないキーがある。</exception>
    internal void Hold(string names, bool down) {
        foreach (int code in Codes(names)) {
            Core.Key(code, down);
            Step(KeyDownCycles);
        }
    }
    /// <summary>文字をキー入力として打つ（改行は ENTER）。打てない文字があれば、何も打たずに例外。</summary>
    /// <remarks>CR LF は LF に、タブは空白4つにする。英字は大文字のキーを押す。キーにない記号は SHIFT を押しながら打つ。</remarks>
    /// <param name="text">打つ文字。</param>
    /// <exception cref="ArgumentException">本体のキーで打てない文字がある。</exception>
    internal void Type(string text) {
        text = text.Replace("\r\n", "\n").Replace("\t", "    ");
        var bad = text.Where(c => c != '\n' && !Typable(c)).Distinct().ToArray();
        if (bad.Length > 0) {
            string shown = new string(bad);
            throw new ArgumentException(L.T($"本体のキーにない文字です: {shown}", $"No key types: {shown}"));
        }
        foreach (char c in text) {
            if (c == '\n') {
                Key("ENTER");
                continue;
            }
            if (c == ' ') {
                Key("SPACE");
                continue;
            }
            string name = char.ToUpperInvariant(c).ToString();
            if (Keyboard.Codes.ContainsKey(name))
                Key(name);
            else {
                int shift = Keyboard.Codes["SHIFT"];
                Core.Key(shift, true);
                Step(ShiftCycles);
                Key(Keyboard.Shifted[c]);
                Core.Key(shift, false);
                Step(ShiftCycles);
            }
        }
    }
    /// <summary>1文字が本体のキーで打てるか（空白、キーの名前の1文字、SHIFT で打つ文字）。</summary>
    /// <param name="c">文字。</param>
    /// <returns>打てれば true。</returns>
    static bool Typable(char c) =>
        c == ' ' || Keyboard.Codes.ContainsKey(char.ToUpperInvariant(c).ToString()) || Keyboard.Shifted.ContainsKey(c);

    // ---- BASIC ----
    // A fresh machine asks for PF1 (the memory set up), then BASIC for its prompt;
    // one whose RAM is set up shows its menu. At the largest RAM sizes the keys are
    // not looked at for a while, so each is tried until the machine answers.
    /// <summary>電源を入れたばかりの本体を、BASIC の RUN の表示まで進める。</summary>
    /// <remarks>2.5 秒動かしてから、RUN か PRO が点くまで BASIC キーと F1 を交互に押す（7 回まで）。最後に <see cref="Prompt"/> で RUN にする。</remarks>
    /// <exception cref="InvalidOperationException">BASIC の表示にならなかった（画面の文字を添える）。</exception>
    internal void Boot() {
        Run(2.5);
        for (int i = 0; i < 7 && !Mode().Run && !Mode().Pro; i++) {
            Key("BASIC");
            Run(2);
            if (Mode().Run || Mode().Pro)
                break;
            Key("F1");
            Run(2);
        }
        if (!Mode().Run && !Mode().Pro)
            throw new InvalidOperationException(
                L.T("BASIC の表示になりませんでした。", "BASIC did not come up.") + "\n" + Screen());
        Prompt("RUN");
    }
    /// <summary>BASIC の RUN か PRO の入力待ちにする（電源が切れていれば入れ、動いているプログラムは止める）。</summary>
    /// <remarks>BUSY の間は ON/BRK を3回まで押し、C-CE で入力を消してから、BASIC キーを4回まで押してモードを合わせる。</remarks>
    /// <param name="mode"><c>"PRO"</c> なら PRO、ほかは RUN にする。</param>
    /// <exception cref="InvalidOperationException">そのモードの表示にならなかった（画面の文字を添える）。</exception>
    internal void Prompt(string mode) {
        // Switching off takes the machine a moment; caught in it, it is waited for.
        // 電源が切れる途中なら、切れるのを待ってから入れる。
        if (!Mode().Run && !Mode().Pro && !Mode().Busy && !PowerOff)
            Run(1);
        if (PowerOff) {
            Key("ON/BRK");
            Run(1.5);
        }
        for (int i = 0; i < 3 && Mode().Busy; i++) {
            Key("ON/BRK");
            Run(0.5);
        }
        Key("C-CE");
        Run(0.2);
        for (int i = 0; i < 4; i++) {
            var m = Mode();
            if (mode == "PRO" ? m.Pro : m.Run)
                return;
            Key("BASIC");
            Run(0.5);
        }
        throw new InvalidOperationException(
            L.T($"BASIC の {mode} の表示にできません。", $"BASIC's {mode} prompt did not come up.") + "\n" + Screen());
    }
    /// <summary>BUSY が消えるまで動かす（seconds 秒まで）。</summary>
    /// <remarks>0.05 秒ごとに見て、消えたら 0.1 秒後にもう一度確かめる（文と文の間で一瞬消えるため）。</remarks>
    /// <param name="seconds">待つ秒数の上限（エミュレータの時間）。</param>
    /// <returns>終わったか（false なら、まだ実行中か入力待ち）</returns>
    internal bool Finish(double seconds) {
        // BUSY comes on a moment after ENTER, and goes out between statements for no time at all.
        Run(Math.Min(0.15, seconds));
        for (double t = 0.15; t < seconds; t += 0.05) {
            if (!Mode().Busy) {
                Run(0.1);
                if (!Mode().Busy)
                    return true;
            }
            Run(0.05);
        }
        return !Mode().Busy;
    }
    /// <summary>BASIC の命令を1行、RUN の表示で実行する。</summary>
    /// <remarks>動いているプログラムは止めてから打つ。行の終わりの CR・LF は除いて ENTER を押す。</remarks>
    /// <param name="line">BASIC の1行（ENTER なし）。</param>
    /// <param name="seconds">終わるのを待つ秒数の上限（エミュレータの時間）。</param>
    /// <returns>時間内に終わったか（false なら、まだ実行中か入力待ち）。</returns>
    /// <exception cref="ArgumentException">本体のキーで打てない文字がある。</exception>
    internal bool Exec(string line, double seconds) {
        Prompt("RUN");
        Type(line.TrimEnd('\r', '\n') + "\n");
        return Finish(seconds);
    }

    // Every ROM has its messages as one table of strings ended by zeros, in order
    // of their numbers from 1, "Syntax error".
    /// <summary>ROM ごとの BASIC のエラーの文（キーは <see cref="PokeCom.Core.RomHash"/>）。</summary>
    readonly Dictionary<string, HashSet<string>> messageTables = [];
    /// <summary>今の ROM の BASIC のエラーの文を集める（ROM ごとに1回だけ読み、あとは覚えたものを返す）。</summary>
    /// <remarks>ROM のファイルから「Undefined line」の前の「Syntax error」を探し、0 で区切られた文を 90 個まで読む。</remarks>
    /// <returns>エラーの文の集まり。表が見つからなければ空。</returns>
    HashSet<string> Messages() {
        if (messageTables.TryGetValue(Core.RomHash, out var known))
            return known;
        var found = new HashSet<string>(StringComparer.Ordinal);
        byte[] rom = File.ReadAllBytes(Core.RomPath);
        int at = rom.AsSpan().IndexOf("\0Undefined line\0"u8) + 1;
        if (at > 0) {
            int start = rom.AsSpan(0, at).LastIndexOf("Syntax error\0"u8);
            for (int i = start, n = 1; start >= 0 && n <= 90 && i < rom.Length; n++) {
                int end = Array.IndexOf(rom, (byte)0, i);
                if (end < 0)
                    break;
                if (end > i)
                    found.Add(Encoding.Latin1.GetString(rom, i, end - i));
                i = end + 1;
            }
        }
        return messageTables[Core.RomHash] = found;
    }
    /// <summary>
    /// BASIC がエラーで止まっているなら、その文（なければ null）。正常に終わると最後の行は &gt; か値になる。
    /// </summary>
    /// <remarks>
    /// 画面の空でない最後の1行か2行（長い文は次の行に続く）から「 in 行番号」を除き、ROM のエラーの文と比べる。
    /// </remarks>
    /// <returns>画面に出ているエラーの文（「 in 行番号」も含む）。</returns>
    internal string? BasicError() {
        var lines = Screen().Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0 && l != "_")
            .ToList();
        // A long message goes on over the next line.
        for (int n = 1; n <= Math.Min(2, lines.Count); n++) {
            string text = string.Concat(lines.TakeLast(n).Select((l, i) => i < n - 1 ? l.PadRight(40) : l)).Trim();
            string bare = System.Text.RegularExpressions.Regex.Replace(text, @" in \d+$", "");
            if (Messages().Contains(bare))
                return text;
        }
        return null;
    }

    // A program goes in as the emulator's "Load program" takes it: one the machine
    // saved straight into RAM, and text through the CE-140F, the ROM's own LOAD.
    // Text is made what LOAD takes: CR LF, no empty lines (LOAD stops at one), in
    // the machine's character set. The drive is the scratch folder meanwhile, so a
    // folder of the user's gets no file of ours.
    /// <summary>BASIC のプログラム（テキストか、本体で保存した形）を読み込む。</summary>
    /// <remarks>
    /// 本体で保存した形は、まず RAM へじかに入れる（<see cref="BasicImage.Load"/>）。入れられないときと
    /// テキストは、一時フォルダの PROG.BAS にして NEW のあと LOAD "X:PROG.BAS" で読ませる（長いテキストは <see cref="Compile"/>）。
    /// </remarks>
    /// <param name="file">ファイルの中身（テキスト（<see cref="BasicSource.ForLoad"/>）か、先頭が FFh の本体で保存した形）。</param>
    /// <returns>文字コードを決めかねたときの知らせ（<see cref="BasicSource.GuessNote"/>。なければ ""）。</returns>
    /// <exception cref="ArgumentException">テキストでない、空、行番号のない行や本体にない文字がある。</exception>
    /// <exception cref="InvalidOperationException">LOAD が時間内に終わらなかったか、BASIC のエラーになった。</exception>
    internal string LoadBasic(byte[] file) {
        Prompt("RUN");
        if (BasicImage.IsSaved(file) && BasicImage.Load(Core, file))
            return "";
        bool saved = file.Length > 0 && file[0] == 0xff, guessed = false;
        byte[] data = saved ? file : BasicSource.ForLoad(file, out guessed);
        Prompt("PRO");
        Type("NEW\n");
        Run(0.5);
        Prompt("RUN");
        bool quick = !saved && Pieces(data).Count > 1
            && Compile(Setup.Rom, Core.InternalKB, data) is { } program && BasicImage.Load(Core, program);
        if (!quick)
            LoadThroughDrive(data);
        return guessed ? BasicSource.GuessNote : "";
    }
    /// <summary>プログラムを一時フォルダの PROG.BAS にし、LOAD "X:PROG.BAS" を打って ROM に読ませる（RUN の表示で呼ぶ）。</summary>
    /// <param name="data">LOAD が読む形のテキスト（<see cref="BasicSource.ForLoad"/>）か、本体で保存した形。</param>
    /// <exception cref="InvalidOperationException">LOAD が時間内に終わらなかったか、BASIC のエラーになった。</exception>
    void LoadThroughDrive(byte[] data) {
        WithScratchDrive(() => {
            File.WriteAllBytes(Path.Combine(scratch, "PROG.BAS"), data);
            Type("LOAD \"X:PROG.BAS\"\n");
            // About 0.2 s a line and 3 ms a character, measured on Ver.2.1, 7.2 and 8.4; allowed half as much again and more.
            // 1 行に約 0.2 秒、1 文字に約 3 ミリ秒（Ver.2.1・7.2・8.4 で測った）。その 1.5 倍より長く待つ。
            bool done = Finish(30 + data.Count(b => b == 10) * 0.3 + data.Length / 200.0);
            if (!done)
                throw new InvalidOperationException(
                    L.T("プログラムを読み込めませんでした。", "The program could not be loaded.") + "\n" + Screen());
            if (BasicError() is string error)
                throw new InvalidOperationException(L.T(
                    "プログラムの読み込みでエラーになりました: ",
                    "Loading the program ended in an error: ") + error);
        });
    }
    // The ROM's LOAD takes the machine's time, 0.2 s a line, and a line's tokens do not depend on the other
    // lines: a long text is cut up and each piece LOADed on a machine of its own, all at once.
    // ROM の LOAD は本体の時間で 1 行に約 0.2 秒かかる。行の中間コードはほかの行によらないので、長いテキストは
    // 分けて、それぞれを別の本体に同時に LOAD させる。
    /// <summary>BASIC のテキストを、見えない本体の ROM の LOAD で、本体が保存した形にする。</summary>
    /// <param name="rom">ROM のファイル。</param>
    /// <param name="ram">内蔵 RAM（KB）。</param>
    /// <param name="text">LOAD が読む形のテキスト（<see cref="BasicSource.ForLoad"/>）。</param>
    /// <returns>保存した形のプログラム。取り出せなければ null。</returns>
    /// <exception cref="InvalidOperationException">BASIC のエラーになったとき（いちばん前のもの）。</exception>
    internal static byte[]? Compile(string rom, int ram, byte[] text) {
        byte[]? One(byte[] piece) {
            using var machine = new Session(new Setup(rom, ram));
            machine.Boot();
            machine.LoadThroughDrive(piece);
            return BasicImage.Saved(machine.Core);
        }
        var pieces = Pieces(text);
        var programs = new byte[]?[pieces.Count];
        var errors = new Exception?[pieces.Count];
        Parallel.For(0, pieces.Count, i => {
            try {
                programs[i] = One(pieces[i]);
            } catch (Exception e) { errors[i] = e; }
        });
        if (errors.FirstOrDefault(e => e is not null) is { } first)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
        // Lines out of order (or given twice) do not join up: the ROM sorts them out in one LOAD.
        // 行番号の順でない（同じ番号がある）と、つながらない。1 回の LOAD で ROM に並べさせる。
        return pieces.Count == 1 ? programs[0] : BasicImage.Join(programs) ?? One(text);
    }
    /// <summary>テキストを、同時に LOAD する分に分ける（かかる時間が同じくらいになるように、行の境で）。</summary>
    /// <param name="text">LOAD が読む形のテキスト（行ごとに CR LF）。</param>
    /// <returns>分けたもの（短ければ 1 つ。CPU のコアの数より 1 つ少ない数まで）。</returns>
    static List<byte[]> Pieces(byte[] text) {
        // A line takes as long as 60 characters, besides its own; fewer than some 40 lines are not worth a machine.
        // 1 行には、その文字のほかに 60 文字分の時間がかかる。40 行ほどより短く分けても、本体を起動する分だけ損になる。
        const int LineCost = 60, Least = 3600;
        int lines = text.Count(b => b == 10), total = text.Length + lines * LineCost;
        int count = Math.Clamp(total / Least, 1, Math.Max(1, Environment.ProcessorCount - 1));
        var pieces = new List<byte[]>();
        int from = 0, cost = 0;
        bool bare = true;
        for (int i = 0; i < text.Length; i++) {
            bare &= text[i] is >= (byte)'0' and <= (byte)'9' or (byte)' ' or 13 or 10;
            cost++;
            if (text[i] != 10)
                continue;
            // A number alone may act on a line of another piece.
            // 行番号だけの行は、ほかの分の行に働くことがある。
            if (bare)
                return [text];
            bare = true;
            cost += LineCost;
            if (cost < total / count)
                continue;
            pieces.Add(text[from..(i + 1)]);
            from = i + 1;
            cost = 0;
        }
        if (from < text.Length)
            pieces.Add(text[from..]);
        return pieces;
    }
    /// <summary>CE-140F を一時フォルダ（書き込みできる）につないだ間に <paramref name="action"/> を行う。</summary>
    /// <remarks>終わったら（例外でも）一時フォルダの PROG.BAS を消し、構成どおりのつなぎ方に戻す。</remarks>
    /// <param name="action">行う処理。</param>
    void WithScratchDrive(Action action) {
        var there = Setup;
        var mine = there with {
            Disk = "",
            DiskReadOnly = false,
            DiskConnected = true
        };
        if (there != mine)
            Mount(Core, mine);
        try {
            action();
        } finally {
            File.Delete(Path.Combine(scratch, "PROG.BAS"));
            if (there != mine)
                Mount(Core, there);
        }
    }
    // The program is saved by the ROM itself, and the machine then put back as it
    // was, screen and all: reading it changes nothing.
    /// <summary>今の BASIC のプログラムを取り出す（本体の状態は変えない）。</summary>
    /// <remarks>
    /// 状態を取っておき、SAVE "X:PROG.BAS"（テキストなら ,A を付ける）で一時フォルダに保存させてから状態を戻す。
    /// 状態を戻したら、RAM カードだけは SAVE したあとの中身に書き直す。
    /// </remarks>
    /// <param name="saved">本体で保存した形か（false ならテキスト）</param>
    /// <returns>中身（プログラムがなければ空）</returns>
    /// <exception cref="InvalidOperationException">
    /// 今は状態を保存・読み込みできない、SAVE が時間内に終わらなかった、または BASIC のエラーになった（PASS のあるプログラムなど）。
    /// </exception>
    internal byte[] SaveBasic(bool saved) {
        byte[] state = Core.Snapshot();
        byte[] result = [];
        string? failure = null;
        // SAVE takes as long as LOAD: 0.2 s a line, some 40 bytes a second at the slowest.
        // SAVE も LOAD と同じくらいかかる（1 行に約 0.2 秒。短い行ばかりだと 1 秒に 40 バイトほど）。
        double limit = 120 + (BasicImage.Saved(Core)?.Length ?? 0) / 20.0;
        WithScratchDrive(() => {
            Prompt("RUN");
            string path = Path.Combine(scratch, "PROG.BAS");
            Type("SAVE \"X:PROG.BAS\"" + (saved ? "" : ",A") + "\n");
            if (!Finish(limit))
                failure = L.T("プログラムを取り出せませんでした。", "The program could not be read.") + "\n" + Screen();
            else if (BasicError() is string error)
                failure = L.T("プログラムを取り出せませんでした: ", "The program could not be read: ") + error;
            else if (File.Exists(path))
                result = File.ReadAllBytes(path);
        });
        byte[]? card = Core.CardKB > 0 ? Core.CardImage() : null;
        if (Native.e500_load(Core.Handle, state, state.Length) == 0)
            throw new InvalidOperationException(failure ?? Core.CannotLoad);
        if (card is not null)
            Native.e500_memory(Core.Handle, 1, card, card.Length, 1);
        if (failure is not null)
            throw new InvalidOperationException(failure);
        return result;
    }
    /// <summary>本体の文字コードのテキストを、Unicode にする（改行は LF）。</summary>
    /// <remarks>CR と 1Ah は除き、表せない文字コードは □ にする。終わりの改行は除く。</remarks>
    /// <param name="data">本体の文字コードのテキスト（SAVE ,A の形など）。</param>
    /// <returns>Unicode の文字列。</returns>
    internal static string FromMachine(byte[] data) {
        var text = new StringBuilder();
        foreach (byte code in data)
            if (code == 10)
                text.Append('\n');
            else if (code is not (13 or 0x1a))
                text.Append(LcdTextDecoder.Unicode(code) ?? '□');
        return text.ToString().TrimEnd('\n');
    }
    /// <summary>読み込んだプログラムを実行する。input は実行中に打つ文字（INPUT への答えなど）。</summary>
    /// <remarks>RUN を打ってから 0.5 秒待ち、<paramref name="input"/> を1行ずつ、ENTER と 0.5 秒の待ちを挟んで打つ。</remarks>
    /// <param name="input">実行中に打つ文字（1行が1回の入力）。null か空なら打たない。</param>
    /// <param name="seconds">終わるのを待つ秒数の上限（エミュレータの時間）。</param>
    /// <returns>終わったか（false なら、seconds 秒たってもまだ実行中か入力待ち）</returns>
    /// <exception cref="ArgumentException"><paramref name="input"/> に本体のキーで打てない文字がある。</exception>
    internal bool RunBasic(string? input, double seconds) {
        Prompt("RUN");
        Type("RUN\n");
        if (!string.IsNullOrEmpty(input)) {
            Run(0.5);
            foreach (string line in input.Replace("\r\n", "\n").TrimEnd('\n').Split('\n')) {
                Type(line + "\n");
                Run(0.5);
            }
        }
        return Finish(seconds);
    }

    // ---- machine code ----
    /// <summary>機械語エリアを size バイトにする（ROM の確保の処理）。</summary>
    /// <remarks>
    /// 今と同じ大きさなら何もしない。BASIC の命令（POKE と CALL）で ROM の処理を呼び、メニューに戻った本体を RUN の表示に戻す。
    /// プログラムと変数は残る。
    /// </remarks>
    /// <param name="size">機械語エリアのバイト数（0 なら、確保していた分を返す）。</param>
    /// <exception cref="InvalidOperationException">
    /// 機械語エリアや空きを RAM から読めない、<paramref name="size"/> が負か大きすぎる、または確保できなかった。
    /// </exception>
    internal void Reserve(int size) {
        Prompt("RUN");
        var area = MachineCodeArea.Read(Core);
        int free = BasicImage.FreeBytes(Core);
        if (area is not { } a || free < 0)
            throw new InvalidOperationException(L.T(
                "今の RAM からは機械語エリアを読めません。",
                "The machine-code area cannot be read from the RAM now."));
        int most = MachineCodeArea.Largest(a.Size, free);
        if (size < 0 || size > most)
            throw new InvalidOperationException(L.T(
                $"大きすぎます。いちばん大きくて {most:X}h バイトです。",
                $"Too large: the most is {most:X}h bytes."));
        if (size == a.Size)
            return;
        Type(MachineCodeArea.Command(size) + "\n");
        Run(2);
        // The ROM ends at the main menu; BASIC brings the prompt back.
        for (int i = 0; i < 4 && !Mode().Run && !Mode().Pro; i++) {
            Key("BASIC");
            Run(1);
        }
        Prompt("RUN");
        if (MachineCodeArea.Read(Core) is not { Size: var got } || got != size)
            throw new InvalidOperationException(L.T(
                "機械語エリアを確保できませんでした。",
                "The machine-code area was not reserved."));
    }
    // As the emulator's "Load program" does, it also says where to CALL it: the run
    // address in the header, the one CALL &H... into it in the BASIC program, or a guess.
    /// <summary>ヘッダー付きの BIN か Intel HEX を「プログラム読込」と同じように読み込み、CALL する番地も返す。</summary>
    /// <remarks>番地は読み込む前に探す（<see cref="EntryFinder.Locate"/>）。読み込みは <see cref="LoadBin"/> と同じ決まり。</remarks>
    /// <param name="file">ファイルの中身（SAVE M のヘッダー付き）。</param>
    /// <param name="reserve">書く範囲が機械語エリアの外なら、先にエリアを確保するか。</param>
    /// <returns>結果の説明と、CALL する番地（分からなければ null）</returns>
    /// <exception cref="InvalidDataException">ヘッダーがない、書く範囲がこの本体の RAM にない、または使用中の所に重なる。</exception>
    internal (string Said, EntryFinder.Entry? Entry) LoadProgramBin(byte[] file, bool reserve) {
        if (IntelHex.Looks(file))
            file = IntelHex.ToBin(file, Core.Dump);
        var entry = BinaryTransfer.TryReadHeader(file, out int start, out int length)
            ? EntryFinder.Locate(Core, file, start, length)
            : null;
        string said = LoadBin(file, null, reserve);
        if (entry is { } e)
            said += e.Sure ? SureEntry(e) : GuessedEntry(e);
        return (said, entry);
    }
    /// <summary>ファイルか BASIC に書いてあった CALL の番地の知らせ。</summary>
    /// <param name="e">確かな番地（<see cref="EntryFinder.Entry.Sure"/> が true）。</param>
    /// <returns>結果の説明に足す文（先頭は空白）。</returns>
    static string SureEntry(EntryFinder.Entry e) => L.T(
        $" 実行は CALL &H{e.Address:X5}（{e.Source}）。",
        $" To run it: CALL &H{e.Address:X5} ({e.Source}).");
    /// <summary>推定した CALL の番地の知らせ（ほかの候補も添える）。</summary>
    /// <param name="e">推定した番地。</param>
    /// <returns>結果の説明に足す文（先頭は空白）。</returns>
    static string GuessedEntry(EntryFinder.Entry e) {
        string others = EntryFinder.Others(e);
        return L.T(
            $" 実行アドレスは書かれていません。CALL する番地は {e.Address:X5}h のようです（{e.Source}{others}）。",
            $" No run address is given; the address to CALL looks like {e.Address:X5}h ({e.Source}{others}).");
    }
    // The rules of the emulator's "Load program": only RAM that is there, never over
    // parts in use; a place in BASIC's free space is reserved first. With an
    // address given it is the debugger's "BIN load": any RAM, asked for by name.
    /// <summary>BIN か Intel HEX を読み込む。address があればその番地へ（RAM ならどこでも）、なければヘッダーの番地へ。</summary>
    /// <remarks>
    /// <paramref name="address"/> がなければ、ヘッダーの範囲が内蔵 RAM かカードに収まり、使用中の所（空きと機械語エリアの外）に
    /// 重ならないときだけ書く。範囲が機械語エリアより下の内蔵 RAM から始まるなら、
    /// <paramref name="reserve"/> のとき、その先頭から BFC00h の手前までを先に機械語エリアとして確保する。
    /// </remarks>
    /// <param name="file">ファイルの中身（ヘッダーがあれば、番地を指定してもヘッダーの後ろだけを書く）。</param>
    /// <param name="address">書く番地。null ならヘッダーの番地。</param>
    /// <param name="reserve">書く範囲が機械語エリアの外なら、先にエリアを確保するか</param>
    /// <returns>結果の説明</returns>
    /// <exception cref="InvalidDataException">番地がなくヘッダーもない、書く範囲がこの本体の RAM にない、または使用中の所に重なる。</exception>
    /// <exception cref="InvalidOperationException">機械語エリアを確保できなかった。</exception>
    internal string LoadBin(byte[] file, int? address, bool reserve) {
        if (IntelHex.Looks(file))
            file = IntelHex.ToBin(file, Core.Dump);
        bool headed = BinaryTransfer.TryReadHeader(file, out int start, out int length);
        if (address is int to) {
            byte[] payload = headed ? file[BinaryTransfer.HeaderLength..] : file;
            var (at, n) = BinaryTransfer.Load(Core, payload, to, false);
            return L.T($"{at:X5}-{at + n - 1:X5} に書き込みました。", $"Wrote {at:X5}-{at + n - 1:X5}.");
        }
        if (!headed)
            throw new InvalidDataException(L.T(
                "SAVE M のヘッダーがない BIN は、番地を指定してください。",
                "A BIN without the SAVE M header needs an address."));
        int bottom = InternalRamEnd - Core.InternalKB * 1024, end = start + length;
        string range = $"{start:X5}-{end - 1:X5}";
        bool inside = start >= bottom && end <= InternalRamEnd;
        bool card = Core.CardKB > 0 && start >= CardStart && end <= CardStart + Core.CardKB * 1024;
        if (!inside && !card)
            throw new InvalidDataException(L.T(
                $"{range} は、この本体の RAM にありません。",
                $"{range} is not in this machine's RAM."));
        var regions = inside ? RamLayout.Internal(Core) : RamLayout.Card(Core);
        bool inUse = regions.Any(r =>
            r.Kind is not (RegionKind.Free or RegionKind.MachineCode) && r.Start < end && start < r.End);
        bool outside = inside && end <= SystemStart && MachineCodeArea.Read(Core) is { } area && start < area.Start;
        string done = "";
        if (outside && reserve) {
            Reserve(SystemStart - start);
            done = L.T("機械語エリアを確保し、", "Reserved the machine-code area and ");
        } else if (inUse)
            throw new InvalidDataException(L.T(
                $"{range} には使用中の所（プログラム・変数・作業域など）があります。番地を指定すれば書けます。",
                $"{range} holds parts in use (program, variables, work areas). Give the address to write it all the same."));
        BinaryTransfer.Load(Core, file, 0, true);
        return done + L.T($"{range} に書き込みました。", $"{(done.Length > 0 ? "wrote" : "Wrote")} {range}.");
    }

    // ---- resets ----
    /// <summary>RESET 穴（データは残る）。</summary>
    /// <remarks>キーを全部離してからリセットし、1.5 秒動かす。</remarks>
    internal void Reset() {
        Core.Release();
        Native.e500_reset(Core.Handle, 0);
        Run(1.5);
    }
    /// <summary>
    /// オールリセット（ON＋RESET）。answer が true なら Y（全消去）、false なら N、null なら確認の画面で止める。
    /// </summary>
    /// <remarks>ON/BRK を押したままリセットして 2.7 秒、離して 1.4 秒動かす。答えたあとは 6 秒動かす。</remarks>
    /// <param name="answer">確認への答え（true は Y、false は N、null は答えない）。</param>
    internal void AllReset(bool? answer) {
        Core.Release();
        int on = Keyboard.Codes["ON/BRK"];
        Native.e500_reset(Core.Handle, 0);
        Core.Key(on, true);
        Run(2.7);
        Core.Key(on, false);
        Run(1.4);
        if (answer is not bool yes)
            return;
        Key(yes ? "Y" : "N");
        Run(6);
    }
    // ---- memory ----
    /// <summary>レジスタの名前と、コアの番号。</summary>
    /// <remarks>番号はネイティブの REGNAME。名前の大文字小文字は区別しない。</remarks>
    internal static readonly Dictionary<string, int> Registers = new(StringComparer.OrdinalIgnoreCase) {
        ["A"] = 0, ["IL"] = 1, ["BA"] = 2, ["I"] = 3, ["X"] = 4,
        ["Y"] = 5, ["U"] = 7, ["S"] = 8, ["P"] = 9, ["F"] = 10
    };
    /// <summary>CPU のレジスタに書く。</summary>
    /// <remarks>値はコアがレジスタの幅に切り詰める（A・IL・F は 8 ビット、BA・I は 16 ビット、ほかは 20 ビット）。</remarks>
    /// <param name="name">レジスタの名前（<see cref="Registers"/> のキー）。</param>
    /// <param name="value">書く値。</param>
    /// <exception cref="ArgumentException">その名前のレジスタがない（使える名前の一覧を添える）。</exception>
    internal void SetRegister(string name, int value) {
        if (!Registers.TryGetValue(name, out int id))
            throw new ArgumentException(
                L.T($"レジスタ {name} はありません。使える名前: ", $"There is no register {name}. The names are: ")
                + string.Join(" ", Registers.Keys));
        DebugNative.e500_set_reg(Core.Handle, id, (uint)value);
    }
    /// <summary>CPU の内部 RAM に書く（全部書くか、何も書かないか）。</summary>
    /// <param name="at">書き始める内部 RAM の番地（00h〜EEh）。</param>
    /// <param name="data">書くバイト列（1 バイト以上）。</param>
    /// <exception cref="ArgumentException">EEh を越える所を含む、または <paramref name="data"/> が空。</exception>
    internal void WriteInternal(int at, byte[] data) {
        if (DebugNative.e500_debug_write_imem(Core.Handle, at, data, data.Length) == 0)
            throw new ArgumentException(L.T(
                "内部 RAM に書けるのは 00〜EE です（EF から先は、書くと働く I/O です）。",
                "Internal RAM 00 to EE can be written (from EF on are registers that act when written)."));
    }
}
