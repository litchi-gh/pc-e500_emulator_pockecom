// SPDX-License-Identifier: GPL-2.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace PokeCom;

/// <summary>pokecom-e500：エミュレータを画面なしでコマンドラインか MCP から使う。</summary>
internal static class Program
{
    // Options that go with any command: how the machine is made, and what is done with the end of it.
    /// <summary>どのコマンドにも付けられるオプション（構成、終わりの状態・画面の保存、JSON、言語、ヘルプ）。</summary>
    static readonly Field[] Common = [
        new("rom", Kind.Text, "ROM image (else POKECOM_E500_ROM, or one in a rom folder)"),
        new("ram", Kind.Integer, "Internal RAM in KB (32)"),
        new("card", Kind.Text, "RAM card image file"),
        new("disk", Kind.Text, "Folder for the CE-140F drive X: (else a temporary one)"),
        new("disk_read_only", Kind.Flag, "Write-protect the drive"),
        new("no_printer", Kind.Flag, "Without the CE-126P"),
        new("state", Kind.Text, "Go on from this state file and write it back at the end (made if missing)"),
        new("png", Kind.Text, "Save the screen at the end as a PNG"),
        new("json", Kind.Flag, "Answer in JSON"),
        new("lang", Kind.Text, "Language of the messages: ja or en"),
        new("help", Kind.Flag, "Show help")];
    // The machine of the script and MCP modes lives as long as they do, so these only make sense there.
    /// <summary>script と mcp の中だけで使える操作の名前（1回のコマンドでは断る）。</summary>
    static readonly string[] Lasting = ["start", "key_down", "key_up"];

    /// <summary>pokecom-e500 のエントリーポイント。コマンドを1つ行い、終了コードを返す。</summary>
    /// <remarks>
    /// 標準入出力を BOM なしの UTF-8 にし、言語を表示言語から決める。利用者の誤りで出た例外は、メッセージを標準エラー出力に書いて終わる。
    /// ほかの例外（プログラムの誤り）は捕まえない。
    /// </remarks>
    /// <param name="args">コマンドラインの引数。</param>
    /// <returns>
    /// 終了コード：<c>0</c> 正常、<c>1</c> エラー、<c>2</c> 使い方の誤り、<c>3</c> 時間内に終わらなかった、<c>4</c> BASIC のエラー。
    /// </returns>
    static int Main(string[] args) {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.InputEncoding = new UTF8Encoding(false);
        L.Set(L.Default);
        try {
            return Run(args);
        } catch (UsageException e) {
            Console.Error.WriteLine(e.Message);
            return 2;
        } catch (Exception e) when (Expected(e)) {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
    /// <summary>利用者に知らせて終わる例外か（ファイル・引数・形式の誤りなど。ほかはプログラムの誤り）。</summary>
    /// <param name="e">例外。</param>
    /// <returns>メッセージだけを見せて終わってよければ true。</returns>
    static bool Expected(Exception e) => e
        is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
        or ArgumentException or NotSupportedException or JsonException
        or DllNotFoundException or EntryPointNotFoundException;
    /// <summary>引数からコマンドを選んで行う（help・version・script・mcp と、表の操作）。</summary>
    /// <remarks>
    /// --lang は最初に読む（後で出すエラーの文もその言語にする）。コマンドは、-- で始まらない最初の語（値を取る共通の
    /// オプションの値は飛ばす）。--png・--state を頼まれていれば、終わりに画面と状態を残す。
    /// </remarks>
    /// <param name="args">コマンドラインの引数。</param>
    /// <returns>終了コード（<see cref="Main"/> と同じ。コマンドがなければ <c>2</c>、--help だけなら <c>0</c>）。</returns>
    /// <exception cref="UsageException">知らないコマンド・オプション、script と mcp だけの操作、引数の誤り。</exception>
    static int Run(string[] args) {
        int at = Array.FindIndex(args, a => !a.StartsWith("--", StringComparison.Ordinal));
        // The language first, so that a complaint about the rest is in it.
        int lang = Array.IndexOf(args, "--lang");
        if (lang >= 0 && lang + 1 < args.Length)
            L.Set(args[lang + 1]);
        // An option before the command takes the word after it with it.
        while (at > 0 && CommonOption(args[at - 1]) is { Kind: not Kind.Flag })
            at = Array.FindIndex(args, at + 1, a => !a.StartsWith("--", StringComparison.Ordinal));
        if (at < 0) {
            bool asked = args.Contains("--help");
            Console.WriteLine(Help());
            return asked ? 0 : 2;
        }
        string command = args[at];
        string[] rest = [.. args[..at], .. args[(at + 1)..]];
        using var none = new Ops(new Setup(""));
        if (command == "help") {
            Op? about = rest.Length > 0 ? none.All.FirstOrDefault(o => o.Name == rest[0].Replace('-', '_')) : null;
            Console.WriteLine(about is not null ? Help(about) : Help());
            return 0;
        }
        if (command == "version") {
            Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3));
            return 0;
        }
        if (command is "mcp" or "script") {
            var run = new Op(command, "", command == "script" ? [new("file", Kind.Text, "", true, 1)] : [], _ => new());
            var (own, common) = Parse(run, rest);
            if (common.Has("help")) {
                Console.WriteLine(Help());
                return 0;
            }
            using var ops = new Ops(Make(common));
            if (common.Text("state") is string s0 && File.Exists(s0))
                ops.StartFrom(s0);
            int code = command == "mcp" ? Mcp.Serve(ops) : Script(ops, own.Need("file"), common.Flag("json") == true);
            Finish(ops, common);
            return code;
        }
        Op op;
        try {
            op = none.Find(command);
        } catch (KeyNotFoundException) {
            throw new UsageException(L.T($"知らないコマンドです: {command}", $"Unknown command: {command}") + "\n\n" + Help());
        }
        if (Lasting.Contains(op.Name))
            throw new UsageException(L.T($"{command} は script か mcp の中で使います。", $"{command} is for script and mcp."));
        var (values, shared) = Parse(op, rest);
        if (shared.Has("help")) {
            Console.WriteLine(Help(op));
            return 0;
        }
        using var one = new Ops(op.Plain ? new Setup("") : Make(shared));
        op = one.Find(command);
        if (!op.Plain && shared.Text("state") is string s && File.Exists(s))
            one.StartFrom(s);
        var reply = one.Do(op, values);
        Print(one, reply, shared.Flag("json") == true);
        Finish(one, shared);
        return reply.Code;
    }
    /// <summary>共通のオプションから構成を作る（ROM はここで探す）。</summary>
    /// <param name="v">共通のオプションの値（rom・ram・card・disk・disk_read_only・no_printer）。</param>
    /// <returns>構成（ram の既定は 32KB。card・disk は完全なパス、なければ空）。</returns>
    /// <exception cref="ArgumentException">ram が決まった容量のどれでもない。</exception>
    /// <exception cref="FileNotFoundException">ROM が見つからない。</exception>
    static Setup Make(Values v) {
        int ram = v.Integer("ram", 32, 256);
        Ops.CheckRam(ram);
        string rom = Roms.Find(v.Text("rom"));
        string card = v.Text("card") is string c ? Path.GetFullPath(c) : "";
        string disk = v.Text("disk") is string d ? Path.GetFullPath(d) : "";
        return new Setup(rom, ram, card, disk, v.Flag("disk_read_only") == true, Printer: v.Flag("no_printer") != true);
    }
    /// <summary>--名前 の形の語に当たる共通のオプション（なければ null）。</summary>
    /// <param name="arg">コマンドラインの1語（例：<c>--disk-read-only</c>）。</param>
    /// <returns>その共通のオプション。</returns>
    static Field? CommonOption(string arg) => Common.FirstOrDefault(f => "--" + f.Name.Replace('_', '-') == arg);
    /// <summary>終わりの画面と状態を、頼まれていれば残す。</summary>
    /// <remarks>本体がまだ起動していなければ、ここで起動する。</remarks>
    /// <param name="ops">操作の表（その本体）。</param>
    /// <param name="common">共通のオプションの値（png・state を見る）。</param>
    static void Finish(Ops ops, Values common) {
        string? png = common.Text("png"), state = common.Text("state");
        if (png is not null)
            File.WriteAllBytes(png, ops.Machine.Picture());
        if (state is not null)
            ops.Machine.Core.Save(Path.GetFullPath(state));
    }
    /// <summary>操作の結果を標準出力に書く（テキストか JSON）。</summary>
    /// <remarks>
    /// JSON は code・text と、画面を見せる結果なら screen（行の配列）・symbols を持つ1行。
    /// テキストは画面を標準出力に、説明を Code が 0 なら標準出力、ほかは標準エラー出力に書く。
    /// </remarks>
    /// <param name="ops">操作の表（画面を読む本体）。</param>
    /// <param name="r">操作の結果。</param>
    /// <param name="json">JSON で書くか。</param>
    static void Print(Ops ops, Reply r, bool json) {
        if (json) {
            var answer = new JsonObject { ["code"] = r.Code, ["text"] = r.Text };
            if (r.Show) {
                answer["screen"] = new JsonArray(ops.Machine.Screen().Split('\n').Select(l => (JsonNode?)l).ToArray());
                answer["symbols"] = new JsonArray(ops.Machine.Symbols().Select(l => (JsonNode?)l).ToArray());
            }
            var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            Console.WriteLine(answer.ToJsonString(options));
            return;
        }
        // What went wrong goes to the error output; the screen and the result do not mix with it.
        if (r.Show)
            Console.WriteLine(ops.Machine.Screen());
        if (r.Text.Length > 0)
            (r.Code != 0 ? Console.Error : Console.Out).WriteLine(r.Text);
    }
    // A command a line, on one machine from the first to the last.
    /// <summary>script：ファイルの1行を1つのコマンドとして、同じ本体で順に行う。</summary>
    /// <remarks>
    /// 行は <see cref="Words"/> で分け、空の行（とコメントだけの行）は飛ばす。共通のオプションは書けない。
    /// Code が 0 でない結果が出たら、そこで止める。<paramref name="file"/> が - なら <see cref="Ops.StandardInputTaken"/> にする。
    /// </remarks>
    /// <param name="ops">操作の表（その本体）。</param>
    /// <param name="file">スクリプトのファイル（UTF-8）か、<c>-</c>（標準入力）。</param>
    /// <param name="json">結果を JSON で書くか。</param>
    /// <returns>最後の結果の Code（全部の行が正常なら <c>0</c>）。</returns>
    /// <exception cref="InvalidOperationException">どれかの行に誤りがあるか、その実行に失敗した（メッセージの先頭に行番号を付ける）。</exception>
    static int Script(Ops ops, string file, bool json) {
        if (file == "-")
            Ops.StandardInputTaken = true;
        using var reader = file == "-"
            ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))
            : new StreamReader(file, new UTF8Encoding(false));
        int n = 0;
        while (reader.ReadLine() is string line) {
            n++;
            try {
                var words = Words(line);
                if (words.Count == 0)
                    continue;
                Op op;
                try {
                    op = ops.Find(words[0]);
                } catch (KeyNotFoundException) {
                    throw new UsageException(L.T($"知らないコマンドです: {words[0]}", $"Unknown command: {words[0]}"));
                }
                var (values, _) = Parse(op, [.. words.Skip(1)], false);
                var reply = ops.Do(op, values);
                Print(ops, reply, json);
                if (reply.Code != 0)
                    return reply.Code;
            } catch (Exception e) when (e is UsageException || Expected(e)) {
                throw new InvalidOperationException(L.T($"{n} 行目: ", $"Line {n}: ") + e.Message);
            }
        }
        return 0;
    }
    /// <summary>1行を語に分ける（空白で区切る。"..." の中は1語にまとめ、その中の "" は " 1つとして読む。# から後は読み飛ばす）。</summary>
    /// <remarks># で読み飛ばすのは、引用符の外で語の先頭にあるときだけ（語の途中の # は文字のまま）。</remarks>
    /// <param name="line">script の1行。</param>
    /// <returns>語の並び（空の行なら空）。</returns>
    /// <exception cref="UsageException">引用符が閉じていない。</exception>
    internal static List<string> Words(string line) {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < line.Length; i++) {
            char c = line[i];
            // "" inside quotation marks is one of them, as in BASIC files and CSV.
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"') {
                word.Append('"');
                i++;
                continue;
            }
            if (c == '"') {
                quoted = !quoted;
                any = true;
                continue;
            }
            if (!quoted && c == '#' && !any)
                break;
            if (!quoted && char.IsWhiteSpace(c)) {
                if (any) {
                    words.Add(word.ToString());
                    word.Clear();
                    any = false;
                }
                continue;
            }
            word.Append(c);
            any = true;
        }
        if (quoted)
            throw new UsageException(L.T("引用符が閉じていません。", "A quotation mark is not closed."));
        if (any)
            words.Add(word.ToString());
        return words;
    }
    /// <summary>コマンドの引数を、操作の値と共通のオプションに分ける。</summary>
    /// <remarks>
    /// --名前 の - は _ と同じ。同じ名前なら操作のオプションが共通のものに勝つ。-- のあとは全部を名前なしの引数にする。
    /// Flag は次の語が true・false・on・off・yes・no なら、操作のオプションに限りその値を取る。
    /// List の名前なしの引数は残りの語を全部取る。
    /// </remarks>
    /// <param name="op">引数を受け取る操作。</param>
    /// <param name="args">コマンドの語（コマンドの名前は除く）。</param>
    /// <param name="common">共通のオプションを受け付けるか（script の行では false）。</param>
    /// <returns>操作の値と、共通のオプションの値。</returns>
    /// <exception cref="UsageException">知らないオプション、値のないオプション、余分な引数、操作にない名前、省けない引数がない。</exception>
    static (Values Own, Values Common) Parse(Op op, string[] args, bool common = true) {
        var own = new List<KeyValuePair<string, object>>();
        var shared = new List<KeyValuePair<string, object>>();
        var places = op.Fields.Where(f => f.Place > 0).OrderBy(f => f.Place).ToList();
        int place = 0;
        var many = new List<string>();
        bool raw = false;
        for (int i = 0; i < args.Length; i++) {
            string a = args[i];
            if (!raw && a == "--") {
                raw = true;
                continue;
            }
            if (!raw && a.StartsWith("--", StringComparison.Ordinal)) {
                string name = a[2..].Replace('-', '_');
                // A command's own option wins over the common one of the same name (screen --png).
                var f = op.Fields.FirstOrDefault(x => x.Name == name);
                bool mine = f is not null;
                f ??= common ? Common.FirstOrDefault(x => x.Name == name) : null;
                if (f is null)
                    throw new UsageException(L.T($"知らないオプションです: {a}", $"Unknown option: {a}"));
                object value;
                if (f.Kind == Kind.Flag) {
                    value = true;
                    bool flagValue = i + 1 < args.Length
                        && args[i + 1] is "true" or "false" or "on" or "off" or "yes" or "no";
                    if (flagValue && mine)
                        value = args[++i];
                } else if (i + 1 >= args.Length)
                    throw new UsageException(L.T($"{a} に値がありません。", $"{a} needs a value."));
                else if (f.Kind == Kind.List)
                    value = args[++i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                else
                    value = Unescape(op, f, args[++i]);
                (mine ? own : shared).Add(new(f.Name, value));
                continue;
            }
            if (place >= places.Count)
                throw new UsageException(L.T($"余分な引数です: {a}", $"One argument too many: {a}") + "\n\n" + Help(op));
            var p = places[place];
            if (p.Kind == Kind.List) {
                many.Add(a);
                continue;
            }
            own.Add(new(p.Name, Unescape(op, p, a)));
            place++;
        }
        if (many.Count > 0)
            own.Add(new(places[place].Name, many.ToArray()));
        try {
            return (new Values(op, own), new Values(new Op("pokecom-e500", "", Common, _ => new()), shared));
        } catch (ArgumentException e) {
            throw new UsageException(e.Message + "\n\n" + Help(op));
        }
    }
    // Text to be typed and programs given on the command line have no other way to a new line.
    /// <summary>打つ文字とプログラムの引数（type・run・load の text・input・program）だけ、\n と \\ を改行と \ に戻す。</summary>
    /// <param name="op">操作。</param>
    /// <param name="f">引数。</param>
    /// <param name="s">コマンドラインの語。</param>
    /// <returns>戻した文字列か、<paramref name="s"/> のまま。</returns>
    static string Unescape(Op op, Field f, string s) {
        bool typed = f.Name is "text" or "input" or "program" && op.Name is "type" or "run" or "load";
        return typed ? Unescape(s) : s;
    }
    /// <summary>\n と \\ を、改行と \ にする。</summary>
    /// <remarks>ほかの \ はそのまま残す。</remarks>
    /// <param name="s">元の文字列。</param>
    /// <returns>戻した文字列。</returns>
    internal static string Unescape(string s) {
        var text = new StringBuilder();
        for (int i = 0; i < s.Length; i++) {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] is 'n' or '\\') {
                text.Append(s[++i] == 'n' ? '\n' : '\\');
                continue;
            }
            text.Append(s[i]);
        }
        return text.ToString();
    }

    // ---- help ----
    /// <summary>ヘルプに出すコマンドの書き方（名前の _ は -、名前なしの引数を順に）。</summary>
    /// <param name="op">操作。</param>
    /// <returns>例：<c>drive-put &lt;from&gt; [name]</c>。</returns>
    static string Usage(Op op) {
        var placed = op.Fields.Where(f => f.Place > 0).OrderBy(f => f.Place).Select(Placeholder);
        return op.Name.Replace('_', '-') + string.Concat(placed);
    }
    /// <summary>名前なしの引数の書き方（&lt;必須&gt; か [省略可]、リストは ... 付き）。</summary>
    /// <param name="f">名前なしに書ける引数。</param>
    /// <returns>先頭に空白を付けた書き方。</returns>
    static string Placeholder(Field f) {
        string n = f.Name + (f.Kind == Kind.List ? "..." : "");
        return f.Required ? $" <{n}>" : $" [{n}]";
    }
    /// <summary>コマンド1つのヘルプ（書き方、説明、引数の一覧）を作る。</summary>
    /// <remarks>日本語のときは英語の説明の前に一覧用の日本語の1行を置く。</remarks>
    /// <param name="op">操作。</param>
    /// <returns>ヘルプの文（終わりの改行なし）。</returns>
    static string Help(Op op) {
        string about = L.En ? op.About : About(op) + "\n" + op.About;
        var b = new StringBuilder($"pokecom-e500 {Usage(op)}\n\n{about}\n");
        if (op.Fields.Length > 0)
            b.Append('\n');
        foreach (var f in op.Fields) {
            string name = f.Place > 0 ? f.Name : "--" + f.Name.Replace('_', '-');
            b.Append($"  {name,-18} {f.About}\n");
        }
        return b.ToString().TrimEnd('\n');
    }
    /// <summary>全体のヘルプ（書き方、コマンドの一覧、script・mcp、共通のオプション、終了コード）を作る。</summary>
    /// <returns>ヘルプの文（終わりの改行なし）。</returns>
    static string Help() {
        using var ops = new Ops(new Setup(""));
        var b = new StringBuilder();
        b.Append(L.T(
            "pokecom-e500: PC-E500 シリーズのエミュレータを、画面なしで動かします。\n\n"
                + "  pokecom-e500 <コマンド> [引数] [オプション]\n",
            "pokecom-e500: runs a PC-E500 series machine with no window.\n\n"
                + "  pokecom-e500 <command> [arguments] [options]\n"));
        b.Append(L.T(
            "\nコマンド（くわしくは pokecom-e500 help <コマンド>）:\n",
            "\nCommands (more with pokecom-e500 help <command>):\n"));
        foreach (var op in ops.All.Where(o => !Lasting.Contains(o.Name)))
            b.Append($"  {Usage(op),-38} {About(op)}\n");
        b.Append(L.T(
            "\n続けて動かす:\n"
                + "  script <file>                          1行に1つのコマンドを、同じ本体で順に実行（- は標準入力）\n"
                + "  mcp                                    MCP サーバー（標準入出力）\n",
            "\nOn one machine throughout:\n"
                + "  script <file>                          One command a line (- is standard input)\n"
                + "  mcp                                    An MCP server on standard input and output\n"));
        string lasting = string.Join(L.T("、", ", "), Lasting.Select(n => n.Replace('_', '-')));
        b.Append(L.T("  これらの中では、", "  In these, also: ") + lasting + L.T(" も使えます。\n", "\n"));
        b.Append(L.T("\nどのコマンドにも付けられるオプション:\n", "\nOptions of every command:\n"));
        foreach (var f in Common)
            b.Append($"  --{f.Name.Replace('_', '-'),-18} {f.About}\n");
        b.Append(L.T(
            "\n終了コード: 0 正常、1 エラー、2 使い方の誤り、3 時間内に終わらなかった（実行中か入力待ち）、"
                + "4 BASIC のエラー\n"
                + "ROM は含まれていません。PC の速さいっぱいで動き、普段のエミュレータの RAM や設定には触れません。\n",
            "\nExit code: 0 fine, 1 an error, 2 wrong usage, "
                + "3 not ended in time (running, or waiting for input), 4 a BASIC error\n"
                + "No ROM is included. It runs as fast as the PC goes "
                + "and leaves the RAM and settings of the windowed emulator alone.\n"));
        return b.ToString().TrimEnd('\n');
    }
    /// <summary>一覧に出す1行の説明（日本語、英語）。</summary>
    /// <remarks>キーは操作の名前。表の操作は、すべてここに要る（ないと <see cref="About"/> が例外になる）。</remarks>
    static readonly Dictionary<string, (string Ja, string En)> Summary = new() {
        ["start"] = ("まっさらな本体を起動し直す", "a fresh machine"),
        ["info"] = ("ROM・RAM・周辺機器・空きなどを表示", "ROM, RAM, peripherals, free memory"),
        ["configure"] = ("内蔵 RAM・カード・CE-140F・CE-126P などの設定を変える", "change RAM, card, drive, printer"),
        ["reset"] = ("RESET 穴（データは残る）", "the RESET hole (the data stays)"),
        ["all_reset"] = ("オールリセット（yes で全消去、no で残す）", "ON+RESET (yes erases, no keeps)"),
        ["save_state"] = ("状態を保存", "save the machine"),
        ["load_state"] = ("状態を読み込み", "go back to a saved machine"),
        ["run"] = ("プログラムを読み込んで実行（BAS のテキスト・本体の形、BIN、Intel HEX）", "load a program and run it"),
        ["load"] = ("プログラム読込（実行はしない）", "load a program"),
        ["program"] = ("今の BASIC のプログラムを取り出す", "read the BASIC program"),
        ["exec"] = ("BASIC の1行を実行", "run one line of BASIC"),
        ["reserve"] = ("機械語エリアの大きさを決める（16進、0 で返す）", "size the machine-code area (hex)"),
        ["type"] = ("文字を打つ（\\n は ENTER）", "type text (\\n is ENTER)"),
        ["key"] = ("キーを順に押す（SHIFT+Q のように同時押しも）", "press keys (SHIFT+Q together)"),
        ["key_down"] = ("キーを押したままにする", "hold keys down"),
        ["key_up"] = ("キーを離す（省略で全部）", "let go of keys (all if none)"),
        ["wait"] = ("本体を進める（秒）", "let it run (seconds)"),
        ["wait_text"] = ("画面に文字が出るまで進める", "run until a text shows"),
        ["screen"] = ("液晶を表示（--png で絵を保存）", "show the LCD (--png saves it)"),
        ["record"] = ("音を WAV に録音", "record the sound to a WAV"),
        ["printed"] = ("CE-126P の紙を表示（--to・--png で保存）", "show the printer paper"),
        ["paper_cut"] = ("CE-126P の紙を切る", "cut the paper"),
        ["sio_send"] = ("15 ピンのシリアルで本体へ送る（LOAD \"COM:\"、INPUT #）", "send to the machine on the 15-pin serial port"),
        ["sio_received"] = (
            "15 ピンのシリアルで本体が送ったもの（SAVE \"COM:\"、PRINT #）",
            "what the machine sent on the 15-pin serial port"),
        ["drive_files"] = ("CE-140F（X:）のファイル一覧", "files on the drive X:"),
        ["drive_put"] = ("X: へファイルを置く", "copy a file to X:"),
        ["drive_get"] = ("X: からファイルを取り出す", "copy a file from X:"),
        ["drive_trace"] = ("CE-140F の通信履歴", "the drive's commands and errors"),
        ["card_create"] = ("RAM カードのイメージを作る", "make a RAM card image"),
        ["registers"] = ("CPU のレジスタ", "the CPU registers"),
        ["set_register"] = ("レジスタに書く", "set a register"),
        ["memory"] = ("メモリを表示（16進）", "show memory"),
        ["poke"] = ("メモリに書く（RAM だけ）", "write memory (RAM only)"),
        ["imem"] = ("CPU の内部 RAM を表示", "show internal RAM"),
        ["poke_imem"] = ("CPU の内部 RAM に書く", "write internal RAM"),
        ["ram_map"] = ("RAM の並び（プログラム・変数・空きなど）", "how the RAM is laid out"),
        ["load_bin"] = ("BIN を番地に書く", "write a BIN to memory"),
        ["save_bin"] = ("メモリをファイルに書き出す", "save memory to a file"),
        ["roms"] = ("見つかった ROM の一覧", "the ROMs found")
    };
    /// <summary>操作の一覧用の1行の説明を、今の言語で返す。</summary>
    /// <param name="op">操作。</param>
    /// <returns><see cref="Summary"/> の日本語か英語。</returns>
    /// <exception cref="KeyNotFoundException"><see cref="Summary"/> にない操作。</exception>
    internal static string About(Op op) {
        var (ja, en) = Summary[op.Name];
        return L.T(ja, en);
    }
}

/// <summary>コマンドの使い方の誤り。</summary>
/// <remarks><see cref="Program.Main"/> が捕まえ、メッセージを標準エラー出力に書いて終了コード 2 で終わる。</remarks>
/// <param name="message">利用者に見せるメッセージ。</param>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>ROM を探す場所と選び方。</summary>
internal static class Roms
{
    /// <summary>rom フォルダの候補（カレント、実行ファイルの横、利用者のデータフォルダ、開発中の app）。</summary>
    /// <remarks>開発中の app は、実行ファイルが src/cli/bin の下にあるとき、上のフォルダをたどって見つかる app/rom の全部。</remarks>
    /// <returns>フォルダのパス（あるかどうかは確かめない。同じものが出ることもある）。</returns>
    static IEnumerable<string> Folders() {
        yield return Path.Combine(Environment.CurrentDirectory, "rom");
        string here = AppContext.BaseDirectory;
        yield return Path.Combine(here, "rom");
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(localAppData, AppFolders.Name, "rom");
        char sep = Path.DirectorySeparatorChar;
        if (here.Contains($"{sep}src{sep}cli{sep}bin{sep}", StringComparison.Ordinal))
            for (var dir = new DirectoryInfo(here); dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "app", "rom")))
                    yield return Path.Combine(dir.FullName, "app", "rom");
    }
    /// <summary>フォルダの中の ROM（256KB・384KB のイメージ）。</summary>
    /// <remarks>大きさだけで選ぶ（256KB、256KB＋16 バイト、384KB）。中身は見ない。</remarks>
    /// <param name="folder">探すフォルダ（あるもの）。</param>
    /// <returns>ROM のパス（名前の順、大文字小文字を区別しない）。</returns>
    static List<string> In(string folder) => [
        .. Directory.EnumerateFiles(folder)
            .Where(f => new FileInfo(f).Length is 256 * 1024 or 256 * 1024 + 16 or 384 * 1024)
            .Order(StringComparer.OrdinalIgnoreCase)
    ];
    /// <summary>見つかった ROM。</summary>
    /// <returns>候補のフォルダ（あるもの）の ROM を、フォルダの順に並べたもの。</returns>
    internal static List<string> All() => [.. Folders().Distinct().Where(Directory.Exists).SelectMany(In)];
    /// <summary>「PC-E500(7.2).ROM」の形の名前にある ROM のバージョン（その形でなければ null）。</summary>
    /// <param name="path">ROM のパス（ファイル名だけを見る。大文字小文字を区別しない）。</param>
    /// <returns>括弧の中のバージョン。</returns>
    static Version? E500Version(string path) {
        var m = System.Text.RegularExpressions.Regex.Match(
            Path.GetFileName(path), @"^PC-E500\((\d+\.\d+)\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success && Version.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }
    /// <summary>使う ROM（指定、環境変数 POKECOM_E500_ROM、見つかったものの順）。</summary>
    /// <remarks>
    /// 探すときは、ROM のある最初のフォルダの中から、名前でバージョンが分かる PC-E500 のうちいちばん新しいものを選ぶ。
    /// なければ、名前の順で最初のものにする。
    /// </remarks>
    /// <param name="asked">指定された ROM のパス（null なら環境変数、それもなければ探す）。</param>
    /// <returns>ROM のパス。</returns>
    /// <exception cref="FileNotFoundException">指定されたファイルがない、または ROM が見つからない（探したフォルダを添える）。</exception>
    internal static string Find(string? asked) {
        asked ??= Environment.GetEnvironmentVariable("POKECOM_E500_ROM") is { Length: > 0 } e ? e : null;
        if (asked is not null) {
            if (File.Exists(asked))
                return asked;
            throw new FileNotFoundException(L.T($"ROM が見つかりません: {asked}", $"No ROM here: {asked}"));
        }
        // The first folder with a ROM: there, the PC-E500 of the highest version, else whatever comes first.
        var roms = Folders().Where(Directory.Exists).Select(In).FirstOrDefault(r => r.Count > 0);
        string? found = roms?.Where(f => E500Version(f) is not null).MaxBy(E500Version) ?? roms?[0];
        if (found is not null)
            return found;
        throw new FileNotFoundException(L.T(
            "ROM が見つかりません。--rom か環境変数 POKECOM_E500_ROM で指定するか、次のどこかに置いてください。",
            "No ROM was found. Give it with --rom or POKECOM_E500_ROM, or put one in one of these folders.")
            + "\n" + string.Join("\n", Folders()));
    }
}
