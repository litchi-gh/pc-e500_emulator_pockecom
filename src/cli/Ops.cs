// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text;
namespace PokeCom;

/// <summary>引数の種類。</summary>
/// <remarks>
/// コマンドラインでの読み方と、MCP の inputSchema の型を決める。
/// <list type="bullet">
/// <item><description><c>Text</c>：文字列（MCP では string）。</description></item>
/// <item><description><c>Number</c>：0 以上の実数（MCP では number）。</description></item>
/// <item><description><c>Integer</c>：0 以上の整数（MCP では integer）。</description></item>
/// <item><description><c>Flag</c>：真偽。コマンドラインでは --名前 だけで true（MCP では boolean）。</description></item>
/// <item><description><c>List</c>：文字列のリスト。コマンドラインでは、空白で区切った1つの値か、名前なしの引数の残り全部（MCP では文字列の array）。</description></item>
/// <item><description><c>Address</c>：16進で書く番地・大きさ・値（0x・&amp;H・&amp;・$ を前に付けてもよい。MCP では string）。</description></item>
/// </list>
/// </remarks>
internal enum Kind
{
    Text, Number, Integer, Flag, List, Address
}
/// <summary>操作の引数1つ。</summary>
/// <param name="Name">名前（コマンドラインでは _ を - にした --名前、MCP ではそのまま）。</param>
/// <param name="Kind">種類。</param>
/// <param name="About">説明（英語。ヘルプと MCP の description にそのまま出す）。</param>
/// <param name="Required">省けないか。</param>
/// <param name="Place">コマンドラインで名前なしに書くときの順（0 なら --名前 だけ）</param>
internal sealed record Field(string Name, Kind Kind, string About, bool Required = false, int Place = 0);
/// <summary>操作の結果。</summary>
/// <param name="Text">説明（画面のほかに伝えること。なければ空）</param>
/// <param name="Show">画面も見せるか</param>
/// <param name="Code">0 正常、3 時間内に終わらなかった、4 BASIC のエラー</param>
/// <param name="Picture">PNG（なければ null）</param>
internal sealed record Reply(string Text = "", bool Show = true, int Code = 0, byte[]? Picture = null);
/// <summary>操作1つ。コマンドラインのコマンドと MCP のツールは、どちらもここから作る。</summary>
/// <param name="Name">名前（MCP のツール名。コマンドラインでは _ を - にしても書ける）。</param>
/// <param name="About">説明（英語。ヘルプと MCP の description にそのまま出す）。</param>
/// <param name="Fields">引数。</param>
/// <param name="Call">操作を行い、結果を返す処理。</param>
/// <param name="Plain">本体を使わない操作か</param>
internal sealed record Op(string Name, string About, Field[] Fields, Func<Values, Reply> Call, bool Plain = false);

/// <summary>操作に渡された値（名前から引く）。種類と範囲は、取り出すときに確かめる。</summary>
/// <remarks>
/// 値は、コマンドラインからは文字列（Flag は true か文字列、List は文字列の配列）、MCP からは
/// 文字列・bool・double・文字列の配列で入る。取り出すメソッドがどちらの形でも読む。
/// </remarks>
internal sealed class Values
{
    /// <summary>渡された値（名前から引く。大文字小文字を区別する）。</summary>
    readonly Dictionary<string, object> values = new(StringComparer.Ordinal);
    /// <summary>操作の引数として値を受け取り、名前と省けない引数を確かめる。</summary>
    /// <param name="op">値を受け取る操作。</param>
    /// <param name="given">名前と値の組（同じ名前が2つあれば後のもの）。</param>
    /// <exception cref="ArgumentException">操作にない名前がある、または省けない引数がない。</exception>
    internal Values(Op op, IEnumerable<KeyValuePair<string, object>> given) {
        foreach (var (name, value) in given) {
            if (op.Fields.All(f => f.Name != name))
                throw new ArgumentException(L.T($"{op.Name} に {name} はありません。", $"{op.Name} does not take {name}."));
            values[name] = value;
        }
        if (op.Fields.FirstOrDefault(f => f.Required && !values.ContainsKey(f.Name)) is Field missing)
            throw new ArgumentException(L.T($"{missing.Name} がありません。", $"{missing.Name} is missing."));
    }
    /// <summary>その名前の値が渡されたか。</summary>
    /// <param name="name">引数の名前。</param>
    /// <returns>渡されていれば true（種類は問わない）。</returns>
    internal bool Has(string name) => values.ContainsKey(name);
    /// <summary>文字列の値を取り出す。</summary>
    /// <param name="name">引数の名前。</param>
    /// <returns>値。渡されていなければ null。</returns>
    /// <exception cref="ArgumentException">値が文字列でない。</exception>
    internal string? Text(string name) {
        if (!values.TryGetValue(name, out var v))
            return null;
        return v as string ?? throw Wrong(name, "text");
    }
    /// <summary>省けない文字列の値を取り出す。</summary>
    /// <param name="name">引数の名前。</param>
    /// <returns>値。</returns>
    /// <exception cref="ArgumentException">渡されていない、または文字列でない。</exception>
    internal string Need(string name) =>
        Text(name) ?? throw new ArgumentException(L.T($"{name} がありません。", $"{name} is missing."));
    /// <summary>数の値を取り出す（double か、数として読める文字列）。</summary>
    /// <param name="name">引数の名前。</param>
    /// <param name="fallback">渡されていないときの値（範囲は確かめない）。</param>
    /// <param name="max">受け付ける最大の値（最小は 0）。</param>
    /// <returns>値。</returns>
    /// <exception cref="ArgumentException">数でない、または 0〜<paramref name="max"/> の外。</exception>
    internal double Number(string name, double fallback, double max) {
        if (!values.TryGetValue(name, out var v))
            return fallback;
        double d = v switch {
            double n => n,
            string s when double.TryParse(s, CultureInfo.InvariantCulture, out double n) => n,
            _ => double.NaN
        };
        if (d >= 0 && d <= max)
            return d;
        throw Wrong(name, $"a number from 0 to {max.ToString(CultureInfo.InvariantCulture)}");
    }
    /// <summary>整数の値を取り出す（<see cref="Number"/> と同じ読み方で、小数部のないもの）。</summary>
    /// <param name="name">引数の名前。</param>
    /// <param name="fallback">渡されていないときの値。</param>
    /// <param name="max">受け付ける最大の値（最小は 0）。</param>
    /// <returns>値。</returns>
    /// <exception cref="ArgumentException">数でない、0〜<paramref name="max"/> の外、または整数でない。</exception>
    internal int Integer(string name, int fallback, int max) {
        double d = Number(name, fallback, max);
        return d == Math.Floor(d) ? (int)d : throw Wrong(name, "a whole number");
    }
    /// <summary>真偽の値を取り出す。</summary>
    /// <remarks>bool のほか、文字列 <c>""</c>・true・on・yes を true、false・off・no を false と読む。</remarks>
    /// <param name="name">引数の名前。</param>
    /// <returns>値。渡されていなければ null。</returns>
    /// <exception cref="ArgumentException">真偽として読めない。</exception>
    internal bool? Flag(string name) {
        if (!values.TryGetValue(name, out var v))
            return null;
        return v switch {
            bool b => b,
            "" or "true" or "on" or "yes" => true,
            "false" or "off" or "no" => false,
            _ => throw Wrong(name, "true or false")
        };
    }
    /// <summary>文字列のリストの値を取り出す。</summary>
    /// <param name="name">引数の名前。</param>
    /// <returns>値。渡されていなければ空の配列。</returns>
    /// <exception cref="ArgumentException">値が文字列の配列でない。</exception>
    internal string[] List(string name) {
        if (!values.TryGetValue(name, out var v))
            return [];
        return v as string[] ?? throw Wrong(name, "a list of texts");
    }
    /// <summary>番地（16進）の値を取り出す。</summary>
    /// <remarks>文字列は前後の空白を除き、前の 0x・&amp;H・&amp;・$ を1つ外して16進で読む。double はそのまま整数として読む。</remarks>
    /// <param name="name">引数の名前。</param>
    /// <param name="max">受け付ける最大の値（最小は 0。既定は FFFFFh）。</param>
    /// <returns>値。渡されていなければ null。</returns>
    /// <exception cref="ArgumentException">16進の整数として読めない、または 0〜<paramref name="max"/> の外。</exception>
    internal int? Address(string name, int max = 0xfffff) {
        if (!values.TryGetValue(name, out var v))
            return null;
        if (v is double d && d >= 0 && d <= max && d == Math.Floor(d))
            return (int)d;
        if (v is string s) {
            s = s.Trim().ToUpperInvariant();
            foreach (string prefix in new[] { "0X", "&H", "&", "$" })
                if (s.StartsWith(prefix, StringComparison.Ordinal)) {
                    s = s[prefix.Length..];
                    break;
                }
            bool parsed = int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int n);
            if (parsed && n >= 0 && n <= max)
                return n;
        }
        throw Wrong(name, $"an address in hex, up to {max:X}");
    }
    /// <summary>16進のバイト列の値を取り出す（空白は読み飛ばす）。</summary>
    /// <param name="name">引数の名前（省けない）。</param>
    /// <returns>バイト列（空の文字列なら空の配列）。</returns>
    /// <exception cref="ArgumentException">渡されていない、または2桁ずつの16進として読めない。</exception>
    internal byte[] Bytes(string name) {
        try {
            return Convert.FromHexString(string.Concat(Need(name).Where(c => !char.IsWhiteSpace(c))));
        } catch (FormatException) {
            throw Wrong(name, "pairs of hex digits");
        }
    }
    /// <summary>値が正しくないときの例外を作る（投げるのは呼び出し側）。</summary>
    /// <param name="name">引数の名前。</param>
    /// <param name="wanted">受け付ける値の説明（英語。日本語の文にもそのまま入る）。</param>
    /// <returns>作った例外。</returns>
    static ArgumentException Wrong(string name, string wanted) =>
        new(L.T($"{name} の値が正しくありません（{wanted}）。", $"{name} must be {wanted}."));
}

// Everything the machine can be asked to do, once: the command line's commands
// and the MCP server's tools are both made from this table, so neither has
// anything the other lacks. The descriptions are English: they are read by
// programs, and the help shows them as they are.
/// <summary>操作の表。</summary>
/// <remarks>
/// 本体（<see cref="Session"/>）を1つ持ち、本体の要る最初の操作のときに起動する。コマンドラインでは1回だけ使い、
/// script と mcp では終わるまで同じ本体を使う。使い終わったら <see cref="Dispose"/> する。
/// </remarks>
internal sealed class Ops : IDisposable
{
    /// <summary>次に起動するときの構成（start・configure で変わる）。</summary>
    Setup setup;
    /// <summary>今の本体（まだ起動していなければ null）。</summary>
    Session? session;
    /// <summary>今の本体（まだなければ起動する）。</summary>
    /// <remarks>起動は <see cref="Session.Boot"/> まで進める。起動できなければ、作りかけの本体を閉じて例外をそのまま投げる。</remarks>
    internal Session Machine {
        get {
            if (session is null) {
                var started = new Session(setup);
                try {
                    started.Boot();
                } catch {
                    started.Dispose();
                    throw;
                }
                session = started;
            }
            return session;
        }
    }
    /// <summary>本体がもう動いているか。</summary>
    internal bool Started => session is not null;
    /// <summary>すべての操作（表の順）。</summary>
    internal IReadOnlyList<Op> All {
        get;
    }
    /// <summary>操作の表を作る（本体はまだ起動しない）。</summary>
    /// <param name="setup">最初に起動するときの構成（Rom が空なら探す）</param>
    internal Ops(Setup setup) {
        this.setup = setup;
        All = Table();
    }
    /// <summary>本体を閉じる（RAM カードが変わっていれば書く）。</summary>
    public void Dispose() {
        session?.Dispose();
        session = null;
    }
    /// <summary>状態ファイルから始める（起動の手順は飛ばす）。</summary>
    /// <remarks>読めたときだけ、今の本体と入れ替える。読めなければ今の本体はそのまま。</remarks>
    /// <param name="state">状態ファイル（*.e500state）のパス。</param>
    /// <exception cref="InvalidDataException">ファイルが不正、ROM が違う、またはカードの容量が違う（<see cref="Core.Load"/>）。</exception>
    internal void StartFrom(string state) {
        var loaded = new Session(setup);
        try {
            loaded.Load(state);
        } catch {
            loaded.Dispose();
            throw;
        }
        session?.Dispose();
        session = loaded;
        // start with no arguments boots the RAM size of the state, not the one given at launch.
        // 引数なしの start が、起動時でなく状態ファイルの RAM の容量で起動するように。
        setup = loaded.Setup;
    }
    /// <summary>名前から操作を探す（- は _ と同じ）。</summary>
    /// <param name="name">操作の名前（例：<c>all-reset</c>、<c>all_reset</c>）。</param>
    /// <returns>その操作。</returns>
    /// <exception cref="KeyNotFoundException">その名前の操作がない。</exception>
    internal Op Find(string name) =>
        All.FirstOrDefault(o => o.Name == name.Replace('-', '_')) ?? throw new KeyNotFoundException(name);
    /// <summary>操作を行い、RAM カードが変わっていれば書く。</summary>
    /// <param name="op">行う操作。</param>
    /// <param name="v">操作に渡す値。</param>
    /// <returns>操作の結果。</returns>
    internal Reply Do(Op op, Values v) {
        var r = op.Call(v);
        session?.SaveCard();
        return r;
    }

    /// <summary>表に書く引数を作る（<see cref="Field"/> の短い書き方）。</summary>
    /// <param name="name">名前。</param>
    /// <param name="kind">種類。</param>
    /// <param name="about">説明（英語）。</param>
    /// <param name="required">省けないか。</param>
    /// <param name="place">名前なしに書くときの順（0 なら --名前 だけ）。</param>
    /// <returns>作った引数。</returns>
    static Field F(string name, Kind kind, string about, bool required = false, int place = 0) =>
        new(name, kind, about, required, place);
    /// <summary>エミュレータの秒数を受け取る引数 seconds を作る。</summary>
    /// <param name="about">説明（英語。既定の秒数も書く）。</param>
    /// <returns>作った引数。</returns>
    static Field Seconds(string about) => F("seconds", Kind.Number, about);
    /// <summary>BASIC の実行の終わり方を結果にする。</summary>
    /// <remarks>終わっていれば、画面に BASIC のエラーが出ていないかも見る。</remarks>
    /// <param name="ended">時間内に終わったか。</param>
    /// <param name="text">結果の説明（印字など。なければ空）。</param>
    /// <returns>終わらなければ Code 3、BASIC のエラーなら Code 4（説明にエラーの文を足す）、ほかは Code 0 の結果。</returns>
    Reply Ended(bool ended, string text = "") {
        if (!ended) {
            string notEnded = L.T(
                "時間内に終わりませんでした（実行中か入力待ち）。",
                "It did not end in time (running, or waiting for input).");
            return new((text + "\n" + notEnded).TrimStart('\n'), Code: 3);
        }
        if (Machine.BasicError() is string error)
            return new((text + "\n" + L.T("BASIC のエラー: ", "BASIC error: ") + error).TrimStart('\n'), Code: 4);
        return new(text);
    }
    /// <summary>標準入力がほかに使われている（MCP のやり取り、script -）。そのときは - をファイルとして読まない。</summary>
    internal static bool StandardInputTaken;
    /// <summary>引数で指定されたファイルを読む（- なら標準入力）。</summary>
    /// <remarks>
    /// <see cref="StandardInputTaken"/> のときは、- と、Windows 以外で /dev・/proc の下にあるもの（リンクの先も見る）や
    /// 普通のファイルでないものを断る。
    /// </remarks>
    /// <param name="path">ファイルのパスか、<c>-</c>（標準入力）。</param>
    /// <returns>ファイルの中身。</returns>
    /// <exception cref="ArgumentException">ここでは標準入力や装置のファイルを読めない。</exception>
    /// <exception cref="FileNotFoundException">ファイルがない。</exception>
    /// <exception cref="InvalidDataException">ファイルが 1MB（とヘッダー 16 バイト）より大きい。</exception>
    static byte[] ReadFile(string path) {
        // Under MCP or script -, standard input carries the next requests: reading it
        // to the end as a file would hang and swallow them, whatever the argument is called.
        // MCP や script - では標準入力が次の要求なので、どの引数でもファイルとして読まない。
        if (path == "-" && StandardInputTaken)
            throw new ArgumentException(L.T(
                "ここでは標準入力（-）をファイルにできません。",
                "Standard input (-) cannot be a file here."));
        // /dev/stdin, /dev/fd/0 and /proc/self/fd/0 are standard input under other names.
        // /dev/stdin などは別の名前の標準入力なので、同じく断る。
        if (StandardInputTaken && !OperatingSystem.IsWindows() && path != "-") {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full))
                throw new FileNotFoundException(L.T($"ファイルが見つかりません: {path}", $"No such file: {path}"));
            string target = new FileInfo(full).ResolveLinkTarget(true)?.FullName ?? full;
            bool isDevice = full.StartsWith("/dev/", StringComparison.Ordinal)
                || full.StartsWith("/proc/", StringComparison.Ordinal)
                || target.StartsWith("/dev/", StringComparison.Ordinal)
                || target.StartsWith("/proc/", StringComparison.Ordinal);
            if (isDevice || !File.Exists(target))
                throw new ArgumentException(L.T(
                    "ここでは標準入力や装置のファイルを読めません。",
                    "Standard input or a device cannot be read here."));
        }
        if (path == "-") {
            using var buffer = new MemoryStream();
            using var input = Console.OpenStandardInput();
            input.CopyTo(buffer);
            return buffer.ToArray();
        }
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException(L.T($"ファイルが見つかりません: {path}", $"No such file: {path}"));
        if (info.Length > 0x100000 + BinaryTransfer.HeaderLength)
            throw new InvalidDataException(L.T(
                "1MB を超えるファイルは読み込めません。",
                "Files larger than 1MB cannot be loaded."));
        return File.ReadAllBytes(path);
    }
    // A program as given: its text, or a file (a BIN by its header or its name).
    /// <summary>run・load に渡されたプログラム（引数 program のテキストか、引数 file のファイル）を取り出す。</summary>
    /// <param name="v">操作の値（file か program のどちらか1つ）。</param>
    /// <returns>中身（program なら UTF-8）と、BIN か（SAVE M のヘッダーがあるか、名前が .bin で終わるか、Intel HEX）。</returns>
    /// <exception cref="ArgumentException">file と program が両方ある、またはどちらもない（ほかは <see cref="ReadFile"/> と同じ）。</exception>
    (byte[] Data, bool Bin) Program(Values v) {
        string? text = v.Text("program"), file = v.Text("file");
        if ((text is null) == (file is null))
            throw new ArgumentException(L.T("file か program のどちらか1つを指定してください。", "Give either file or program."));
        if (text is not null)
            return (Encoding.UTF8.GetBytes(text), false);
        byte[] data = ReadFile(file!);
        bool bin = BinaryTransfer.TryReadHeader(data, out _, out _)
            || file!.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)
            || IntelHex.Looks(data);
        return (data, bin);
    }
    /// <summary>引数 path を、状態ファイルの完全なパスにする。</summary>
    /// <param name="v">操作の値（path は省けない）。</param>
    /// <returns>完全なパス。</returns>
    /// <exception cref="ArgumentException">path がない、または .e500state で終わらない。</exception>
    static string StatePath(Values v) {
        string path = Path.GetFullPath(v.Need("path"));
        if (path.EndsWith(".e500state", StringComparison.OrdinalIgnoreCase))
            return path;
        throw new ArgumentException(L.T(
            "ファイル名は .e500state で終わるものにしてください。",
            "The file name must end in .e500state."));
    }
    /// <summary>CE-140F のファイル名を、そのフォルダの中のパスにする。</summary>
    /// <param name="name">ファイル名だけ（フォルダの区切り・: を含まない）。</param>
    /// <returns>CE-140F のフォルダの中のパス。</returns>
    /// <exception cref="ArgumentException">名前が空、. か ..、または区切りを含む。</exception>
    /// <exception cref="InvalidOperationException">CE-140F を接続していない。</exception>
    string DriveFile(string name) {
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new ArgumentException(L.T("ファイル名だけを指定してください。", "Give a file name alone."));
        return Path.Combine(Machine.DriveFolder, name);
    }
    /// <summary>16バイトを1行にした16進ダンプを作る（行頭に、at から数えた番地を format の書式で付ける）。</summary>
    /// <param name="data">ダンプするバイト列。</param>
    /// <param name="at">先頭のバイトの番地。</param>
    /// <param name="format">番地の書式（例：<c>"X5"</c>）。</param>
    /// <returns>「番地: バイト …」の行を LF でつないだもの。</returns>
    static string Hex(byte[] data, int at, string format) {
        var text = new StringBuilder();
        for (int i = 0; i < data.Length; i += 16) {
            string bytes = string.Join(" ", data.Skip(i).Take(16).Select(x => x.ToString("X2")));
            text.Append((at + i).ToString(format)).Append(": ").Append(bytes).Append('\n');
        }
        return text.ToString().TrimEnd('\n');
    }
    /// <summary>RAM の区画の並びを、1区画1行の表にする（範囲、大きさ、名前）。</summary>
    /// <param name="regions">区画（<see cref="RamLayout.Internal"/> か <see cref="RamLayout.Card"/>）。</param>
    /// <returns>LF でつないだ行。</returns>
    string Map(List<Region> regions) =>
        string.Join("\n", regions.Select(r => $"{r.Start:X5}-{r.End - 1:X5} {RamLayout.Size(r.Size),8}  {r.Name}"));
    /// <summary>info の中身（ROM・RAM・カード・周辺機器・電源・シンボル・機械語エリア・空き・経過時間）を作る。</summary>
    /// <remarks>本体がまだなければ起動する。項目名と値は英語のまま（プログラムが読む）。</remarks>
    /// <returns>「項目: 値」の行を LF でつないだもの。</returns>
    string Info() {
        var machine = Machine;
        var core = machine.Core;
        var text = new StringBuilder();
        void Line(string name, string value) => text.Append(name).Append(": ").Append(value).Append('\n');
        string model = core.IsE500S ? "PC-E500S" : core.IsE650Family ? "PC-E650/U6000" : "PC-E500 family";
        Line("ROM", $"{Path.GetFileName(core.RomPath)}, version {core.RomVersion}, {core.RomKB}KB ({model})");
        Line("Internal RAM", $"{core.InternalKB}KB");
        Line("RAM card", core.HasCard ? $"{core.CardKB}KB ({core.CardPath})" : "none");
        Line("CE-140F", DiskInfo(machine.Setup));
        Line("CE-126P", core.PrinterConnected ? "connected" : "not connected");
        Line("Auto power off", machine.Setup.AutoPowerOff ? "on" : "held off");
        Line("Power", machine.PowerOff ? "off" : "on");
        if (core.Faulted)
            Line("CPU", "stopped on an undefined instruction");
        Line("Symbols", string.Join(" ", machine.Symbols()));
        if (MachineCodeArea.Read(core) is { } area)
            Line("Machine-code area", area.Size > 0 ? $"{area.Start:X5}-BFBFF ({area.Size:X}h bytes)" : "none");
        // Switched off, the ROM keeps its memory in another order.
        int free = machine.PowerOff ? -1 : BasicImage.FreeBytes(core);
        if (free >= 0)
            Line("Free for BASIC", $"{free} bytes");
        Line("Emulated time", $"{core.Cycles / (double)Session.CpuHz:0.0} s");
        return text.ToString().TrimEnd('\n');
    }
    /// <summary>info に出す CE-140F の接続（フォルダ、書き込み禁止か）。</summary>
    /// <param name="setup">構成。</param>
    /// <returns>英語の説明（接続していなければ <c>not connected</c>）。</returns>
    static string DiskInfo(Setup setup) {
        if (!setup.DiskConnected)
            return "not connected";
        string folder = setup.Disk.Length > 0 ? setup.Disk : "a temporary folder";
        return folder + (setup.DiskReadOnly ? " (read only)" : "");
    }
    /// <summary>ファイルに書く（あれば上書き）。</summary>
    /// <param name="path">書くファイル。</param>
    /// <param name="data">中身。</param>
    static void Save(string path, byte[] data) => File.WriteAllBytes(path, data);

    /// <summary>操作の表を作る（名前、説明、引数、行う処理）。</summary>
    /// <remarks>説明と引数の説明は、ヘルプと MCP の tools/list にそのまま出る。</remarks>
    /// <returns>すべての操作。</returns>
    List<Op> Table() => [
        // ---- the machine ----
        new("start",
            "Starts a fresh machine (RAM empty) at BASIC's RUN prompt. Other operations start one by themselves; "
                + "this is for a clean start, another ROM or another set-up.",
            [
                F("rom", Kind.Text, "ROM image file (omit to keep, or find one)"),
                F("ram", Kind.Integer, "Internal RAM in KB: 8, 16, 32, 64, 128, 256"),
                F("card", Kind.Text, "RAM card image file"),
                F("disk", Kind.Text, "Folder the CE-140F drive (X:) keeps its files in")
            ],
            StartMachine),
        new("info",
            "Tells the ROM, RAM, card, drive, printer, power, symbols lit, machine-code area and free memory.",
            [],
            _ => new(Info(), false)),
        new("configure",
            "Changes the set-up. Another RAM size or card switches the machine on afresh "
                + "(the internal RAM's contents stay when its size does); the rest changes at once.",
            [
                F("ram", Kind.Integer, "Internal RAM in KB"),
                F("card", Kind.Text, "RAM card image file, or \"none\" to take it out"),
                F("disk", Kind.Text, "Folder for the CE-140F, \"none\" to disconnect it, or \"temporary\""),
                F("disk_read_only", Kind.Flag, "Write-protect the CE-140F"),
                F("printer", Kind.Flag, "Connect the CE-126P printer"),
                F("auto_power_off", Kind.Flag, "Let the machine switch itself off when left alone (about 10 minutes)")
            ],
            ConfigureMachine),
        new("reset",
            "Presses the RESET hole: the CPU, LCD and keys start again, the data stays.",
            [],
            _ => {
                Machine.Reset();
                return new();
            }),
        new("all_reset",
            "ON+RESET, which asks whether to erase everything.",
            [F("answer", Kind.Text, "\"yes\" erases all data, \"no\" keeps it; omit to stop at the question", place: 1)],
            AllReset),
        new("save_state",
            "Saves the whole machine to a file, to go back to later (the emulator with a window reads it too).",
            [F("path", Kind.Text, "File name ending in .e500state", true, 1)],
            SaveState),
        new("load_state",
            "Goes back to a saved state (of the same ROM and RAM card size).",
            [F("path", Kind.Text, "File name ending in .e500state", true, 1)],
            LoadState),
        // ---- programs ----
        new("run",
            "Replaces the BASIC program with this one, runs it, and shows the screen and what it printed (LPRINT). "
                + "Only the last four lines of PRINT stay on the screen: use LPRINT for long output. "
                + "A BIN is loaded and CALLed at call, or at the run address in its header, "
                + "or at the one CALL &H... into it in the BASIC program; "
                + "with none of them it is only loaded, and the address it seems to start at is told.",
            [
                F("file", Kind.Text,
                    "Program file: BASIC text (UTF-8 or Shift_JIS), one the machine saved, a BIN or an Intel HEX; - is standard input",
                    place: 1),
                F("program", Kind.Text, "The program text itself, one numbered line per line"),
                F("input", Kind.Text, "Typed while it runs, one line per INPUT"),
                F("call", Kind.Address, "For a BIN: the address to CALL, in hex"),
                Seconds("Emulated seconds to wait for it to end (60)")
            ],
            RunProgram),
        new("load",
            "Loads a program without running it, as the emulator's \"Load program\" does: "
                + "BASIC text, one the machine saved, a BIN with the SAVE M header, or an Intel HEX.",
            [
                F("file", Kind.Text, "The file; - is standard input", place: 1),
                F("program", Kind.Text, "BASIC text itself"),
                F("no_reserve", Kind.Flag, "Do not reserve the machine-code area for a BIN outside it")
            ],
            LoadProgram),
        new("program",
            "Reads the BASIC program in the machine, changing nothing.",
            [
                F("to", Kind.Text, "Write it to this file instead of showing it"),
                F("saved", Kind.Flag, "In the form the machine saves (with to)")
            ],
            ShowProgram),
        new("exec",
            "Runs one line of BASIC at the RUN prompt (PRINT 12*34, LIST, RUN ...), stopping a program that is running.",
            [
                F("line", Kind.Text, "The line, without ENTER", true, 1),
                Seconds("Emulated seconds to wait for it to end (60)")
            ],
            ExecLine),
        new("reserve",
            "Sets the machine-code area's size (0 gives it back). The program and variables stay.",
            [F("size", Kind.Address, "Bytes in hex", true, 1)],
            v => {
                Machine.Reserve(v.Address("size", 0x40000)!.Value);
                return new(Info());
            }),
        // ---- keys and screen ----
        new("type",
            "Types text on the keyboard as it stands (a newline is ENTER). Letters come out as capitals.",
            [
                F("text", Kind.Text, "The text", true, 1),
                Seconds("Emulated seconds to run afterwards (0.5)")
            ],
            v => {
                var s = Machine;
                s.Type(v.Need("text"));
                s.Run(v.Number("seconds", 0.5, 36000));
                return new();
            }),
        new("key",
            "Presses keys one after another. Names: letters, digits, "
                + "ENTER SPACE BS DEL INS LEFT RIGHT UP DOWN SHIFT CTRL BASIC MENU F1-F5 (PF1-PF5) 2ndF C-CE BRK OFF "
                + "and the others printed on the case. SHIFT+Q holds SHIFT with Q.",
            [
                F("keys", Kind.List, "The keys in order", true, 1),
                F("hold", Kind.Number, "Emulated seconds to hold each (0 for a tap)"),
                Seconds("Emulated seconds to run afterwards (0.3)")
            ],
            PressKeys),
        new("key_down",
            "Presses keys and keeps them down (a game's keys, with wait between).",
            [F("keys", Kind.List, "The keys", true, 1)],
            v => Hold(v, true)),
        new("key_up",
            "Lets go of keys.",
            [F("keys", Kind.List, "The keys, or none for all of them", place: 1)],
            KeyUp),
        new("wait",
            "Lets the machine run for a while.",
            [F("seconds", Kind.Number, "Emulated seconds (1)", place: 1)],
            v => {
                Machine.Run(v.Number("seconds", 1, 36000));
                return new();
            }),
        new("wait_text",
            "Lets the machine run until the screen shows a text.",
            [
                F("text", Kind.Text, "The text", true, 1),
                Seconds("Emulated seconds at most (60)")
            ],
            WaitText),
        new("screen",
            "Shows the LCD: the 40x4 characters read from it and the symbols lit, and its dots as a picture.",
            [
                F("picture", Kind.Flag, "Also return the dots as a PNG (MCP)"),
                F("png", Kind.Text, "Save the dots as a PNG file"),
                F("scale", Kind.Integer, "Pixels per dot, 1 to 16 (4)")
            ],
            ShowScreen),
        // ---- sound ----
        new("record",
            "Records the sound (BEEP) to a WAV file while the machine runs, after a line of BASIC if one is given.",
            [
                F("to", Kind.Text, "The WAV file", true, 1),
                F("line", Kind.Text, "A line of BASIC to run first"),
                Seconds("Emulated seconds to record (3)")
            ],
            RecordSound),
        // ---- the CE-126P ----
        new("printed",
            "Shows everything on the CE-126P printer's paper.",
            [
                F("to", Kind.Text, "Save it as a text file"),
                F("png", Kind.Text, "Save a picture of the paper as a PNG file")
            ],
            ShowPrinted),
        new("paper_cut",
            "Cuts the CE-126P's paper: what was printed is gone.",
            [],
            _ => {
                Machine.Paper.Clear();
                return new(L.T("紙を切りました。", "Cut."), false);
            }),
        // ---- the 15-pin serial port (COM:) ----
        new("sio_send",
            "Plugs a PC into the 15-pin serial port (COM:) and gives it bytes to send: "
                + "the machine takes them with LOAD \"COM:\" or INPUT #1 after OPEN \"COM:\". "
                + "Text has its newlines made the machine's end of line (BFD3Bh) and its end-of-file code (BFD3Ch) added, "
                + "and codes from 80h wrapped in SO/SI with 7 bits and shift, unless raw. "
                + "The bytes go while the machine's RR is up, at its speed setting.",
            [
                F("file", Kind.Text, "A file to send", place: 1),
                F("text", Kind.Text, "Text to send instead of a file"),
                F("raw", Kind.Flag, "Send the bytes as they are (no end of line or end-of-file changes)"),
                Seconds("Emulated seconds to run afterwards (0)")
            ],
            SioSend),
        new("sio_received",
            "Shows what the machine sent on the 15-pin serial port since last asked "
                + "(SAVE \"COM:\", PRINT #1 after OPEN \"COM:\"), and forgets it. Plugs a PC in first if none is.",
            [
                F("to", Kind.Text, "Save the bytes to this file as they are"),
                F("hex", Kind.Flag, "Show the bytes in hex instead of as text")
            ],
            SioReceived),
        // ---- the CE-140F ----
        new("drive_files",
            "Lists the files on the CE-140F (X:).",
            [],
            DriveFiles),
        new("drive_put",
            "Copies a file to the CE-140F (X:).",
            [
                F("from", Kind.Text, "The file", true, 1),
                F("name", Kind.Text, "Its name there, 8.3 (as it is)", place: 2)
            ],
            DrivePut),
        new("drive_get",
            "Copies a file from the CE-140F (X:).",
            [
                F("name", Kind.Text, "Its name there", true, 1),
                F("to", Kind.Text, "Where to", true, 2)
            ],
            DriveGet),
        new("drive_trace",
            "Shows the CE-140F's commands and errors.",
            [],
            _ => new(Machine.Core.DiskTrace().Replace("\r\n", "\n").TrimEnd('\n'), false)),
        // ---- the RAM card ----
        new("card_create",
            "Makes a RAM card image file (empty), for configure or --card.",
            [
                F("path", Kind.Text, "The file", true, 1),
                F("kb", Kind.Integer, "Its size in KB: 8, 16, 32, 64, 128 or 256", true, 2)
            ],
            CardCreate,
            Plain: true),
        // ---- the debugger ----
        new("registers",
            "Shows the CPU's registers.",
            [],
            ShowRegisters),
        new("set_register",
            "Sets a CPU register.",
            [
                F("name", Kind.Text, "A IL BA I X Y U S P F", true, 1),
                F("value", Kind.Address, "The value in hex", true, 2)
            ],
            v => {
                Machine.SetRegister(v.Need("name"), v.Address("value")!.Value);
                return new(L.T("書きました。", "Set."), false);
            }),
        new("memory",
            "Shows memory in hex (ROM, RAM, the card).",
            [
                F("address", Kind.Address, "Where from, in hex", true, 1),
                F("length", Kind.Integer, "Bytes, up to 4096 (64)", place: 2)
            ],
            ShowMemory),
        new("poke",
            "Writes bytes to RAM: all of them, or none if any is not RAM.",
            [
                F("address", Kind.Address, "Where to, in hex", true, 1),
                F("bytes", Kind.Text, "The bytes in hex, e.g. \"08 05 06\"", true, 2)
            ],
            Poke),
        new("imem",
            "Shows the CPU's 256 bytes of internal RAM.",
            [],
            _ => new(Hex(Machine.Core.InternalMemory(), 0, "X2"), false)),
        new("poke_imem",
            "Writes the CPU's internal RAM, 00 to EE.",
            [
                F("address", Kind.Address, "Where to, in hex", true, 1),
                F("bytes", Kind.Text, "The bytes in hex", true, 2)
            ],
            v => {
                Machine.WriteInternal(v.Address("address", 0xff)!.Value, v.Bytes("bytes"));
                return new(L.T("書きました。", "Written."), false);
            }),
        new("ram_map",
            "Shows how the RAM (and the card) is laid out: "
                + "program, variables, free space, stacks, work areas, machine-code area.",
            [],
            RamMap),
        new("load_bin",
            "Writes a file's bytes to RAM at an address (any RAM), or at the one its SAVE M header or Intel HEX records name.",
            [
                F("file", Kind.Text, "The file", true, 1),
                F("address", Kind.Address, "Where to, in hex", place: 2)
            ],
            v => new(Machine.LoadBin(ReadFile(v.Need("file")), v.Address("address"), true), false)),
        new("save_bin",
            "Saves a range of memory to a file (an Intel HEX when the name ends in .hex or .ihx).",
            [
                F("file", Kind.Text, "The file", true, 1),
                F("address", Kind.Address, "Where from, in hex", true, 2),
                F("length", Kind.Address, "Bytes in hex", true, 3),
                F("header", Kind.Flag, "With the SAVE M header, to load back to its place")
            ],
            SaveBin),
        new("roms",
            "Lists the ROM images found.",
            [],
            _ => new(string.Join("\n", Roms.All()) is { Length: > 0 } t ? t : L.T("（ROM はありません）", "(no ROMs)"), false),
            Plain: true),
    ];

    // ---- the operations of the table ----

    /// <summary>start：まっさらな本体を起動し直す（今の本体は先に閉じる）。</summary>
    /// <remarks>省いた引数は前の構成のまま。ROM が決まっていなければ探す。起動できたときだけ、構成を新しいものにする。</remarks>
    /// <param name="v">rom・ram・card・disk。</param>
    /// <returns>info と同じ中身（画面も見せる）。</returns>
    /// <exception cref="ArgumentException">ram が 8・16・32・64・128・256 のどれでもない。</exception>
    /// <exception cref="FileNotFoundException">ROM が見つからない。</exception>
    Reply StartMachine(Values v) {
        int ram = v.Integer("ram", setup.Ram, 256);
        CheckRam(ram);
        var next = setup with {
            Rom = v.Text("rom") is string r ? Roms.Find(r) : setup.Rom,
            Ram = ram,
            Card = v.Text("card") ?? setup.Card,
            Disk = v.Text("disk") is string d ? Path.GetFullPath(d) : setup.Disk
        };
        if (next.Rom.Length == 0)
            next = next with {
                Rom = Roms.Find(null)
            };
        // One session at a time: a card's file must not be open in two.
        session?.Dispose();
        session = null;
        var s = new Session(next);
        try {
            s.Boot();
        } catch {
            s.Dispose();
            throw;
        }
        session = s;
        setup = next;
        return new(Info());
    }
    /// <summary>configure：構成を変える（<see cref="Session.Configure"/>）。</summary>
    /// <remarks>
    /// card の <c>none</c> か空はカードを外す。disk の <c>none</c> は CE-140F を外し、<c>temporary</c> か空は一時フォルダにする。
    /// </remarks>
    /// <param name="v">ram・card・disk・disk_read_only・printer・auto_power_off（省いたものは今のまま）。</param>
    /// <returns>info の中身（電源を入れ直したときは、その知らせも）。画面は入れ直したときだけ見せる。</returns>
    /// <exception cref="ArgumentException">ram が 8・16・32・64・128・256 のどれでもない、または値の形が違う。</exception>
    Reply ConfigureMachine(Values v) {
        var s = Machine;
        var next = s.Setup;
        if (v.Has("ram")) {
            int ram = v.Integer("ram", next.Ram, 256);
            CheckRam(ram);
            next = next with {
                Ram = ram
            };
        }
        if (v.Text("card") is string card)
            next = next with {
                Card = card is "none" or "" ? "" : Path.GetFullPath(card)
            };
        if (v.Text("disk") is string disk)
            next = disk switch {
                "none" => next with { DiskConnected = false },
                "temporary" or "" => next with { DiskConnected = true, Disk = "" },
                _ => next with { DiskConnected = true, Disk = Path.GetFullPath(disk) }
            };
        if (v.Flag("disk_read_only") is bool readOnly)
            next = next with {
                DiskReadOnly = readOnly
            };
        if (v.Flag("printer") is bool printer)
            next = next with {
                Printer = printer
            };
        if (v.Flag("auto_power_off") is bool off)
            next = next with {
                AutoPowerOff = off
            };
        bool again = s.Configure(next);
        setup = next;
        string switchedOn = again ? L.T("電源を入れ直しました。", "Switched on afresh.") + "\n" : "";
        return new(switchedOn + Info(), again);
    }
    /// <summary>all_reset：オールリセット（<see cref="Session.AllReset"/>）。</summary>
    /// <param name="v">answer（<c>yes</c> か <c>no</c>。省けば確認の画面で止める）。</param>
    /// <returns>画面を見せる結果。</returns>
    /// <exception cref="ArgumentException">answer が yes・no のどちらでもない。</exception>
    Reply AllReset(Values v) {
        string? answer = v.Text("answer");
        if (answer is not (null or "yes" or "no"))
            throw new ArgumentException(L.T("answer は yes か no です。", "answer must be yes or no."));
        Machine.AllReset(answer is null ? null : answer == "yes");
        return new();
    }
    /// <summary>save_state：本体の状態をファイルに保存する。</summary>
    /// <param name="v">path（.e500state で終わる）。</param>
    /// <returns>保存したパスの知らせ（画面は見せない）。</returns>
    /// <exception cref="ArgumentException">path が .e500state で終わらない。</exception>
    /// <exception cref="InvalidOperationException">今は保存できない状態。</exception>
    Reply SaveState(Values v) {
        string path = StatePath(v);
        Machine.Core.Save(path);
        return new(L.T("保存しました: ", "Saved ") + path, false);
    }
    /// <summary>load_state：保存した状態に戻す（キーは全部離してから）。</summary>
    /// <param name="v">path（.e500state で終わる）。</param>
    /// <returns>画面を見せる結果。</returns>
    /// <exception cref="ArgumentException">path が .e500state で終わらない。</exception>
    /// <exception cref="InvalidOperationException">今は読み込めない状態。</exception>
    /// <exception cref="InvalidDataException">ファイルが不正、ROM が違う、またはカードの容量が違う。</exception>
    Reply LoadState(Values v) {
        string path = StatePath(v);
        var s = Machine;
        s.Core.Release();
        if (!s.Core.CanLoad)
            throw new InvalidOperationException(Core.CannotLoad);
        s.Load(path);
        setup = s.Setup;
        return new();
    }
    /// <summary>run：プログラムを読み込んで実行する（BIN なら <see cref="RunBin"/>）。</summary>
    /// <param name="v">file か program、input、call、seconds（既定 60 秒）。</param>
    /// <returns>実行中の印字を説明にした結果（終わらなければ Code 3、BASIC のエラーなら Code 4）。</returns>
    Reply RunProgram(Values v) {
        double seconds = v.Number("seconds", 60, 36000);
        var (data, bin) = Program(v);
        var s = Machine;
        if (bin)
            return RunBin(v, s, data, seconds);
        string note = s.LoadBasic(data);
        long before = s.Paper.Dropped + s.Paper.Count;
        bool ended = s.RunBasic(v.Text("input"), seconds);
        return Ended(ended, (note.Length > 0 ? note + "\n" : "") + Since(s, before));
    }
    /// <summary>
    /// BIN を読み込み、call・ヘッダーの実行アドレス・BASIC の CALL のどれかで分かる番地を CALL する
    /// （どれもなければ読み込むだけ）。
    /// </summary>
    /// <remarks>推定しただけの番地は CALL しない。CALL は RUN の表示で BASIC の1行として打つ。</remarks>
    /// <param name="v">操作の値（call を見る）。</param>
    /// <param name="s">本体。</param>
    /// <param name="data">BIN の中身。</param>
    /// <param name="seconds">CALL が終わるのを待つ秒数の上限（エミュレータの時間）。</param>
    /// <returns>読み込みと実行の説明（印字も添える）。終わらなければ Code 3、BASIC のエラーなら Code 4。</returns>
    Reply RunBin(Values v, Session s, byte[] data, double seconds) {
        int? given = v.Address("call");
        var (said, entry) = s.LoadProgramBin(data, true);
        int? sure = entry is { Sure: true } e ? e.Address : null;
        if ((given ?? sure) is not int at)
            return new(said + L.T(" 実行するときは call に番地を書いてください。", " To run it, give call."));
        long from = s.Paper.Dropped + s.Paper.Count;
        bool done = s.Exec($"CALL &H{at:X5}", seconds);
        string ran = L.T($" CALL &H{at:X5} で実行しました。", $" Ran it with CALL &H{at:X5}.");
        return Ended(done, said + ran + "\n" + Since(s, from));
    }
    /// <summary>load：プログラムを読み込むだけで、実行はしない。</summary>
    /// <param name="v">file か program、no_reserve（BIN が機械語エリアの外にあっても、エリアを確保しない）。</param>
    /// <returns>読み込みの説明（BIN なら CALL する番地の知らせも）。</returns>
    Reply LoadProgram(Values v) {
        var (data, bin) = Program(v);
        var s = Machine;
        if (bin)
            return new(s.LoadProgramBin(data, v.Flag("no_reserve") != true).Said);
        string note = s.LoadBasic(data);
        return new((L.T("読み込みました。", "Loaded.") + " " + note).TrimEnd());
    }
    /// <summary>program：今の BASIC のプログラムを取り出し、見せるかファイルに書く。</summary>
    /// <param name="v">to（書くファイル）、saved（本体で保存した形。to が要る）。</param>
    /// <returns>プログラムのテキストか、保存したパスの知らせ（画面は見せない）。プログラムがなければその知らせだけで、ファイルは書かない。</returns>
    /// <exception cref="ArgumentException">saved なのに to がない。</exception>
    /// <exception cref="InvalidOperationException">取り出せない（<see cref="Session.SaveBasic"/>）。</exception>
    Reply ShowProgram(Values v) {
        bool saved = v.Flag("saved") == true;
        string? to = v.Text("to");
        if (saved && to is null)
            throw new ArgumentException(L.T("saved には to が要ります。", "saved needs to."));
        byte[] data = Machine.SaveBasic(saved);
        string text = saved ? "" : Session.FromMachine(data);
        // Nothing to write: the file named by to is left as it is.
        // 書くものがなければ、to のファイルには触れない。
        if (saved ? data.Length == 0 : text.Length == 0)
            return new(L.T("（プログラムはありません）", "(no program)"), false);
        if (to is null)
            return new(text, false);
        Save(to, saved ? data : Encoding.UTF8.GetBytes(text + "\n"));
        return new(L.T("保存しました: ", "Saved ") + to, false);
    }
    /// <summary>exec：BASIC の1行を実行する。</summary>
    /// <param name="v">line、seconds（既定 60 秒）。</param>
    /// <returns>実行中の印字を説明にした結果（終わらなければ Code 3、BASIC のエラーなら Code 4）。</returns>
    Reply ExecLine(Values v) {
        var s = Machine;
        long before = s.Paper.Dropped + s.Paper.Count;
        bool ended = s.Exec(v.Need("line"), v.Number("seconds", 60, 36000));
        return Ended(ended, Since(s, before));
    }
    /// <summary>key：キーを順に押して離す（1つ離すごとに 0.1 秒動かす）。</summary>
    /// <remarks>押す前に全部の名前を確かめるので、1つでも違えば何も押さない。</remarks>
    /// <param name="v">keys（1〜1000 個）、hold（押している秒数、600 まで）、seconds（最後に動かす秒数、既定 0.3）。</param>
    /// <returns>画面を見せる結果。</returns>
    /// <exception cref="ArgumentException">keys の数が範囲の外、または知らないキーがある。</exception>
    Reply PressKeys(Values v) {
        var keys = v.List("keys");
        if (keys.Length is 0 or > 1000)
            throw new ArgumentException(L.T("keys は 1〜1000 個です。", "keys must be 1 to 1000 names."));
        foreach (string k in keys)
            Session.CheckKey(k);
        double hold = v.Number("hold", 0, 600);
        var s = Machine;
        foreach (string k in keys) {
            s.Key(k, hold);
            s.Run(0.1);
        }
        s.Run(v.Number("seconds", 0.3, 36000));
        return new();
    }
    /// <summary>key_up：キーを離す（keys がなければ全部を離して 0.05 秒動かす）。</summary>
    /// <param name="v">keys（省いてよい）。</param>
    /// <returns>画面を見せる結果。</returns>
    Reply KeyUp(Values v) {
        if (v.List("keys").Length > 0)
            return Hold(v, false);
        Machine.Core.Release();
        Machine.Run(0.05);
        return new();
    }
    /// <summary>wait_text：画面に文字が出るまで動かす（0.05 秒ごとに見る）。</summary>
    /// <param name="v">text、seconds（上限、既定 60 秒）。</param>
    /// <returns>出れば Code 0、時間内に出なければ Code 3 の結果。</returns>
    Reply WaitText(Values v) {
        var s = Machine;
        string text = v.Need("text");
        double seconds = v.Number("seconds", 60, 36000);
        for (double t = 0; t < seconds; t += 0.05) {
            if (s.Screen().Contains(text, StringComparison.Ordinal))
                return new();
            s.Run(0.05);
        }
        if (s.Screen().Contains(text, StringComparison.Ordinal))
            return new();
        return new(L.T("時間内に表示されませんでした。", "It did not come up in time."), Code: 3);
    }
    /// <summary>screen：画面を見せる。頼まれれば LCD の絵を PNG にする。</summary>
    /// <param name="v">picture（結果に PNG を付ける）、png（PNG を書くファイル）、scale（1〜16、既定 4）。</param>
    /// <returns>画面を見せる結果（picture なら PNG 付き）。</returns>
    /// <exception cref="ArgumentException">scale が 1〜16 の外。</exception>
    Reply ShowScreen(Values v) {
        var s = Machine;
        int scale = v.Integer("scale", 4, 16);
        if (scale < 1)
            throw new ArgumentException(L.T("scale は 1〜16 です。", "scale must be 1 to 16."));
        byte[]? png = v.Has("png") || v.Flag("picture") == true ? s.Picture(scale) : null;
        if (v.Text("png") is string f)
            Save(f, png!);
        return new(Picture: v.Flag("picture") == true ? png : null);
    }
    /// <summary>record：本体を動かしながら音を録り、WAV に書く。</summary>
    /// <remarks>line があれば、RUN の表示にしてから録音を始め、line を打つ。録音は終わりに（例外でも）止める。</remarks>
    /// <param name="v">to（WAV ファイル）、line（先に実行する BASIC の1行）、seconds（録る秒数、600 まで、既定 3）。</param>
    /// <returns>録音したファイルの知らせ（画面も見せる）。</returns>
    Reply RecordSound(Values v) {
        string to = v.Need("to");
        double seconds = v.Number("seconds", 3, 600);
        var s = Machine;
        string? line = v.Text("line");
        if (line is not null)
            s.Prompt("RUN");
        s.Recording = [];
        try {
            if (line is not null)
                s.Type(line.TrimEnd('\r', '\n') + "\n");
            s.Run(seconds);
            Save(to, Png.Wave(s.Recording));
        } finally {
            s.Recording = null;
        }
        return new(L.T("録音しました: ", "Recorded ") + to);
    }
    /// <summary>printed：CE-126P の紙の文字を見せ、頼まれればテキストか PNG に書く。</summary>
    /// <param name="v">to（テキストファイル）、png（紙の絵の PNG ファイル）。</param>
    /// <returns>印字の全部（なければその知らせ。画面は見せない）。</returns>
    Reply ShowPrinted(Values v) {
        var s = Machine;
        string text = s.Printed();
        if (v.Text("to") is string f)
            Save(f, Encoding.UTF8.GetBytes(text + "\n"));
        if (v.Text("png") is string p)
            Save(p, Png.Paper(s.Paper, s.Core.Font));
        return new(text.Length > 0 ? text : L.T("（印字はありません）", "(nothing printed)"), false);
    }
    /// <summary>sio_send：15 ピンのシリアルに PC をつなぎ、本体へ送るバイトを入れる。</summary>
    /// <remarks>
    /// raw でなければ、テキストを本体の設定に合わせた形にする（<see cref="SioText.ForMachine"/>）。
    /// raw の text は Latin-1 で1文字1バイトにする。
    /// </remarks>
    /// <param name="v">file か text のどちらか1つ、raw、seconds（入れたあと動かす秒数、既定 0）。</param>
    /// <returns>入れたバイト数・まだ送っていないバイト数・本体の設定の知らせ（画面は見せない）。</returns>
    /// <exception cref="ArgumentException">file と text が両方ある、またはどちらもない。</exception>
    Reply SioSend(Values v) {
        string? text = v.Text("text"), file = v.Text("file");
        if ((text is null) == (file is null))
            throw new ArgumentException(L.T("file か text のどちらか1つを指定してください。", "Give either file or text."));
        var s = Machine;
        s.ConnectSio();
        byte[] data;
        if (v.Flag("raw") == true)
            data = text is not null ? Encoding.Latin1.GetBytes(text) : ReadFile(file!);
        else
            data = SioText.ForMachine(s.Core, text ?? Encoding.UTF8.GetString(ReadFile(file!)));
        int queued = s.Core.SioSend(data);
        s.Run(v.Number("seconds", 0, 36000));
        int pending = s.Core.SioPending;
        string settings = SioText.Settings(s.Core);
        return new(L.T(
            $"シリアルに {queued} バイトを入れました（まだ送っていないもの {pending} バイト。本体の設定: {settings}）。",
            $"Queued {queued} bytes on the serial port ({pending} not yet sent; the machine's setting: {settings})."),
            false);
    }
    /// <summary>sio_received：本体が 15 ピンのシリアルで送ったバイトを取り出し、ためたものを空にする。</summary>
    /// <remarks>PC をまだつないでいなければ、つなぐ（それより前に送られたものはない）。</remarks>
    /// <param name="v">to（バイトをそのまま書くファイル）、hex（16進で見せる）。</param>
    /// <returns>本体の設定で読んだテキスト（表せないバイトは「?」）か、16進ダンプか、保存の知らせ（画面は見せない）。</returns>
    Reply SioReceived(Values v) {
        var s = Machine;
        s.ConnectSio();
        byte[] got = [.. s.SioOut];
        s.SioOut.Clear();
        if (v.Text("to") is string to) {
            Save(to, got);
            return new(L.T($"{got.Length} バイトを保存しました: {to}", $"Saved {got.Length} bytes to {to}"), false);
        }
        if (got.Length == 0)
            return new(L.T("（受け取ったものはありません）", "(nothing received)"), false);
        if (v.Flag("hex") == true)
            return new(Hex(got, 0, "X4"), false);
        var (shown, unknown) = SioText.FromMachine(got, SioText.EndOfFileCode(s.Core), SioText.XonXoff(s.Core));
        string unknownNote = unknown > 0
            ? L.T(
                $"\n（表せない {unknown} バイトを「?」にしました。hex で見られます）",
                $"\n({unknown} bytes with no character became '?'; hex shows them)")
            : "";
        return new(shown.TrimEnd('\n') + unknownNote, false);
    }
    /// <summary>drive_files：CE-140F のフォルダのファイルを、大きさと名前の一覧にする（名前の順）。</summary>
    /// <param name="_">使わない。</param>
    /// <returns>一覧（画面は見せない）。</returns>
    /// <exception cref="InvalidOperationException">CE-140F を接続していない。</exception>
    Reply DriveFiles(Values _) {
        var files = new DirectoryInfo(Machine.DriveFolder).GetFiles()
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => $"{f.Length,9}  {f.Name}")
            .ToList();
        return new(files.Count > 0 ? string.Join("\n", files) : L.T("（ファイルはありません）", "(no files)"), false);
    }
    /// <summary>drive_put：ファイルを CE-140F のフォルダに置く（同じ名前があれば上書き）。</summary>
    /// <param name="v">from、name（省けば from のファイル名を大文字にしたもの）。</param>
    /// <returns>置いた名前の知らせ（画面は見せない）。</returns>
    /// <exception cref="ArgumentException">name がファイル名だけでない。</exception>
    /// <exception cref="InvalidOperationException">CE-140F を接続していない。</exception>
    Reply DrivePut(Values v) {
        string from = v.Need("from");
        string to = DriveFile(v.Text("name") ?? Path.GetFileName(from).ToUpperInvariant());
        Save(to, ReadFile(from));
        return new(L.T("置きました: X:", "Copied to X:") + Path.GetFileName(to), false);
    }
    /// <summary>drive_get：CE-140F のフォルダのファイルをコピーして取り出す（あれば上書き）。</summary>
    /// <param name="v">name（X: でのファイル名）、to（コピー先）。</param>
    /// <returns>保存したパスの知らせ（画面は見せない）。</returns>
    /// <exception cref="FileNotFoundException">X: にそのファイルがない。</exception>
    /// <exception cref="InvalidOperationException">CE-140F を接続していない。</exception>
    Reply DriveGet(Values v) {
        string from = DriveFile(v.Need("name")), to = v.Need("to");
        if (!File.Exists(from)) {
            string name = v.Need("name");
            throw new FileNotFoundException(L.T($"X: に {name} はありません。", $"X: has no {name}."));
        }
        File.Copy(from, to, true);
        return new(L.T("保存しました: ", "Saved ") + to, false);
    }
    /// <summary>card_create：空の RAM カードのイメージファイルを作る（本体は使わない）。</summary>
    /// <param name="v">path、kb（8・16・32・64・128・256）。</param>
    /// <returns>作ったパスの知らせ（画面は見せない）。</returns>
    /// <exception cref="ArgumentException">kb が決まった容量のどれでもない。</exception>
    /// <exception cref="IOException">そのファイルがもうある。</exception>
    /// <exception cref="InvalidDataException">カードにしてはいけないファイル（ROM・内蔵 RAM・状態のファイル）の名前（<see cref="Core.CreateCardImage"/>）。</exception>
    Reply CardCreate(Values v) {
        string path = v.Need("path");
        int kb = v.Integer("kb", 0, 256);
        CheckRam(kb);
        if (File.Exists(path))
            throw new IOException(L.T($"もうあります: {path}", $"It is there already: {path}"));
        Core.CreateCardImage(path, kb);
        return new(L.T("作りました: ", "Made ") + path, false);
    }
    /// <summary>registers：CPU のレジスタ、フラグ C・Z、CPU の状態（OFF・HALT・FAULT）を1行にする。</summary>
    /// <param name="_">使わない。</param>
    /// <returns>レジスタの行（画面は見せない）。</returns>
    Reply ShowRegisters(Values _) {
        var c = Machine.Core;
        int status = Native.e500_status(c.Handle);
        string Reg(string name, string format) => $"{name}={c.Register(Session.Registers[name]).ToString(format)}";
        uint flags = c.Register(Session.Registers["F"]);
        string registers = string.Join(" ",
            Reg("P", "X5"), Reg("S", "X5"), Reg("U", "X5"), Reg("X", "X5"), Reg("Y", "X5"),
            Reg("BA", "X4"), Reg("I", "X4"));
        string flagText = $" F={flags:X2} (C={flags & 1} Z={flags >> 1 & 1})";
        string state = ((status & 1) != 0 ? " OFF" : "")
            + ((status & 2) != 0 ? " HALT" : "")
            + ((status & 4) != 0 ? " FAULT" : "");
        return new(registers + flagText + state, false);
    }
    /// <summary>memory：メモリを16進ダンプにする（FFFFFh で打ち切る）。</summary>
    /// <param name="v">address、length（4096 まで、既定 64）。</param>
    /// <returns>ダンプ（画面は見せない）。</returns>
    /// <exception cref="ArgumentException">length が 1 より小さい。</exception>
    Reply ShowMemory(Values v) {
        int at = v.Address("address")!.Value, length = Math.Min(v.Integer("length", 64, 4096), 0x100000 - at);
        if (length < 1)
            throw new ArgumentException(L.T("length は 1 以上です。", "length must be at least 1."));
        return new(Hex(Machine.Core.Dump(at, length), at, "X5"), false);
    }
    /// <summary>poke：RAM にバイトを書く（<see cref="Core.Write"/>。RAM でない所を含めば何も書かない）。</summary>
    /// <param name="v">address、bytes（16進）。</param>
    /// <returns>書いた番地とバイト数の知らせ（画面は見せない）。</returns>
    /// <exception cref="InvalidOperationException">RAM でない所を含む。</exception>
    Reply Poke(Values v) {
        byte[] data = v.Bytes("bytes");
        int at = v.Address("address")!.Value;
        Machine.Core.Write(at, data);
        return new(L.T($"{at:X5} に {data.Length} バイト書きました。", $"Wrote {data.Length} bytes at {at:X5}."), false);
    }
    /// <summary>ram_map：内蔵 RAM（カードがあればカードも）の区画の並びを表にする。</summary>
    /// <param name="_">使わない。</param>
    /// <returns>区画の表（画面は見せない）。</returns>
    Reply RamMap(Values _) {
        var c = Machine.Core;
        string text = Map(RamLayout.Internal(c));
        if (!c.HasCard)
            return new(text, false);
        return new(text + "\n\n" + L.T("RAM カード", "RAM card") + "\n" + Map(RamLayout.Card(c)), false);
    }
    /// <summary>save_bin：メモリの範囲をファイルに書く（頼まれれば SAVE M のヘッダー付き）。</summary>
    /// <param name="v">file、address、length（16進、100000h まで）、header。</param>
    /// <returns>保存したファイルの知らせ（画面は見せない）。</returns>
    Reply SaveBin(Values v) {
        string file = v.Need("file");
        var core = Machine.Core;
        int address = v.Address("address")!.Value;
        int length = v.Address("length", 0x100000)!.Value;
        bool hex = IntelHex.Named(file), header = v.Flag("header") == true && !hex;
        byte[] data = BinaryTransfer.Save(core, address, length, header);
        Save(file, hex ? IntelHex.Write(address, data) : data);
        return new(L.T("保存しました: ", "Saved ") + file, false);
    }

    /// <summary>key_down・key_up：キーを押したままにする、または離す。</summary>
    /// <remarks>先に全部の名前を確かめるので、1つでも違えば何もしない。</remarks>
    /// <param name="v">keys。</param>
    /// <param name="down">押すなら true、離すなら false。</param>
    /// <returns>画面を見せる結果。</returns>
    /// <exception cref="ArgumentException">知らないキーがある。</exception>
    Reply Hold(Values v, bool down) {
        foreach (string k in v.List("keys"))
            Session.CheckKey(k);
        foreach (string k in v.List("keys"))
            Machine.Hold(k, down);
        return new();
    }
    /// <summary>ある時点より後に CE-126P が印字した行を、結果の説明にする。</summary>
    /// <param name="s">本体。</param>
    /// <param name="before">その時点の <see cref="PrinterPaper.Dropped"/> と <see cref="PrinterPaper.Count"/> の和（それまでの行数）。</param>
    /// <returns>「印字:」の行に続けた印字の行。なければ空。</returns>
    static string Since(Session s, long before) {
        int skip = (int)Math.Max(0, before - s.Paper.Dropped);
        var lines = s.Paper.Lines.Skip(skip).Select(LineText).ToList();
        return lines.Count == 0 ? "" : L.T("印字:", "Printed:") + "\n" + string.Join("\n", lines);
    }
    /// <summary>紙の1行を、行末の空白を除いたテキストにする。</summary>
    /// <param name="line">紙の1行（本体の文字コード）。</param>
    /// <returns>Unicode のテキスト。</returns>
    static string LineText(byte[] line) => new string(line.Select(PrinterPaper.ToChar).ToArray()).TrimEnd();
    /// <summary>RAM の容量が内蔵 RAM と RAM カードにある大きさかを確かめる。</summary>
    /// <param name="kb">容量（KB）。</param>
    /// <exception cref="ArgumentException">8・16・32・64・128・256 のどれでもない。</exception>
    internal static void CheckRam(int kb) {
        if (!RamSizes.Sizes.Contains(kb))
            throw new ArgumentException(L.T(
                "容量は 8・16・32・64・128・256 のどれかです。",
                "The size must be 8, 16, 32, 64, 128 or 256."));
    }
}
