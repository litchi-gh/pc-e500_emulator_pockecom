// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace PokeCom;

// An MCP server on stdin and stdout: one JSON-RPC message a line. One machine,
// started the first time a tool needs it and kept until the client goes. Every
// operation of the table is a tool.
/// <summary>MCP サーバー（標準入出力、1行に1つの JSON-RPC）。操作の表にあるものは、すべてツールになる。</summary>
internal static class Mcp
{
    /// <summary>答えられる MCP のプロトコルのバージョン（新しい順。initialize で知らないバージョンを頼まれたら先頭を返す）。</summary>
    static readonly string[] Versions = ["2025-06-18", "2025-03-26", "2024-11-05"];
    /// <summary>JSON を書くときの設定（日本語などを \u でエスケープしない）。</summary>
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>initialize で返す、クライアントへの使い方の説明。</summary>
    const string Instructions =
        "Drives a SHARP PC-E500 pocket computer emulator: a 240x32 dot LCD (40x4 characters), BASIC, a key matrix, "
        + "a CE-140F drive (X:) and a CE-126P printer. It runs as fast as the PC goes, so seconds are emulated time. "
        + "run is the usual way to try a program. Only four lines stay on the screen: use LPRINT for long output. "
        + "Letters are typed as capitals.";

    /// <summary>MCP サーバーとして、標準入力の要求に標準出力で答え続ける。</summary>
    /// <remarks>
    /// 標準入力が閉じるまで続ける。<see cref="Ops.StandardInputTaken"/> を true にする（ファイル引数で - を読ませない）。
    /// 空の行と通知（id のないもの）には答えない。JSON として読めなければ -32700、オブジェクトでないか、答えを作る途中で
    /// 例外が出たら -32600 のエラーを返し、サーバーは止めない。
    /// </remarks>
    /// <param name="ops">操作の表（ツールと、その本体）。</param>
    /// <returns>終了コード（いつも <c>0</c>）。</returns>
    internal static int Serve(Ops ops) {
        Ops.StandardInputTaken = true;
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) {
            AutoFlush = true,
            NewLine = "\n"
        };
        while (input.ReadLine() is string line) {
            if (line.Length == 0)
                continue;
            JsonNode? message;
            try {
                message = JsonNode.Parse(line);
            } catch (JsonException e) {
                Send(output, Error(null, -32700, e.Message));
                continue;
            }
            if (message is not JsonObject o) {
                Send(output, Error(null, -32600, "Invalid request"));
                continue;
            }
            // A message the parser took but that breaks later (a key twice, half a
            // UTF-16 pair) is answered as invalid: the server, and the session it
            // saves on the way out, must not end over one bad line.
            // 解析は通っても後で例外になる要求（キーの重複、対のないサロゲート）には、不正な要求だと答える
            // （1行のために、サーバーと、終わるときに保存するセッションを失わないようにする）。
            JsonObject answer;
            JsonNode? known = null;
            try {
                // A notification (no id) is not answered.
                if (!o.TryGetPropertyValue("id", out var id) || id is null)
                    continue;
                // The id is kept apart, so that an answer that breaks later still reaches its caller.
                // id は先に取っておく（あとで例外が出ても、待っている呼び出し元に答えられるように）。
                known = id.DeepClone();
                answer = Answer(ops, o, id.DeepClone());
                answer.ToJsonString(Plain);
            } catch (Exception e) when (e is not OutOfMemoryException) {
                answer = Error(known, -32600, "Invalid request: " + e.Message);
            }
            Send(output, answer);
        }
        return 0;
    }
    /// <summary>JSON-RPC のメッセージを1行で書く。</summary>
    /// <param name="output">標準出力（AutoFlush、改行は LF）。</param>
    /// <param name="message">書くメッセージ。</param>
    static void Send(StreamWriter output, JsonObject message) => output.WriteLine(message.ToJsonString(Plain));
    /// <summary>JSON-RPC のエラーの答えを作る。</summary>
    /// <param name="id">要求の id（分からなければ null）。</param>
    /// <param name="code">JSON-RPC のエラー番号（-32700 読めない、-32600 不正な要求、-32601 知らないメソッド、-32602 知らないツール）。</param>
    /// <param name="text">エラーの説明（英語）。</param>
    /// <returns>jsonrpc・id・error を持つオブジェクト。</returns>
    static JsonObject Error(JsonNode? id, int code, string text) => new() {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = text }
    };
    /// <summary>JSON の値が文字列なら、それを取り出す。</summary>
    /// <param name="n">JSON の値（null でもよい）。</param>
    /// <returns>文字列。文字列でなければ null。</returns>
    static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    /// <summary>テキスト1つを content にした、ツールの結果を作る。</summary>
    /// <param name="text">結果のテキスト。</param>
    /// <param name="error">ツールが失敗したか（true なら isError を付ける）。</param>
    /// <returns>tools/call の result にするオブジェクト。</returns>
    static JsonObject Words(string text, bool error = false) {
        var r = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };
        if (error)
            r["isError"] = true;
        return r;
    }
    /// <summary>要求1つに答える（initialize・ping・tools/list・tools/call）。</summary>
    /// <remarks>
    /// tools/call でツールが投げた例外（メモリ不足のほか）は、isError の結果として返す。
    /// MCP では標準入力がやり取りに使われるので、file に - は渡せない。
    /// </remarks>
    /// <param name="ops">操作の表。</param>
    /// <param name="o">要求（method と params を見る）。</param>
    /// <param name="id">答えに付ける要求の id。</param>
    /// <returns>JSON-RPC の答え（知らないメソッドは -32601、知らないツールは -32602 のエラー）。</returns>
    static JsonObject Answer(Ops ops, JsonObject o, JsonNode id) {
        string method = Text(o["method"]) ?? "";
        var p = o["params"] as JsonObject ?? [];
        // 結果 r を、この要求への JSON-RPC の答えに包む。
        JsonObject Result(JsonObject r) => new() {
            ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = r
        };
        switch (method) {
            case "initialize":
                string asked = Text(p["protocolVersion"]) ?? "";
                return Result(new JsonObject {
                    ["protocolVersion"] = Versions.Contains(asked) ? asked : Versions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject {
                        ["name"] = "pokecom-e500",
                        ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3)
                    },
                    ["instructions"] = Instructions
                });
            case "ping":
                return Result([]);
            case "tools/list":
                var list = new JsonArray();
                foreach (var op in ops.All)
                    list.Add(new JsonObject {
                        ["name"] = op.Name,
                        ["description"] = op.About,
                        ["inputSchema"] = Schema(op)
                    });
                return Result(new JsonObject { ["tools"] = list });
            case "tools/call":
                string name = Text(p["name"]) ?? "";
                if (ops.All.FirstOrDefault(t => t.Name == name) is not Op tool)
                    return Error(id, -32602, $"Unknown tool: {name}");
                try {
                    // Standard input is the client's own line here.
                    if (Text((p["arguments"] as JsonObject)?["file"]) == "-")
                        throw new ArgumentException("file cannot be standard input here: give program");
                    return Result(Show(ops, ops.Do(tool, Arguments(tool, p["arguments"] as JsonObject ?? []))));
                }
                // What a tool could not do is told to the caller, not a failure of the server.
                catch (Exception e) when (e is not OutOfMemoryException) {
                    return Result(Words(e.Message, true));
                }
            default:
                return Error(id, -32601, $"Unknown method: {method}");
        }
    }
    /// <summary>tools/call の arguments を、操作の値にする。</summary>
    /// <remarks>null の値は渡されなかったものとして飛ばす。配列は文字列の配列、ほかは文字列・bool・double にする。</remarks>
    /// <param name="op">呼ばれたツールの操作。</param>
    /// <param name="given">arguments のオブジェクト。</param>
    /// <returns>操作の値。</returns>
    /// <exception cref="ArgumentException">配列に文字列でないものがある、受け付けない形の値がある、操作にない名前がある、または省けない引数がない。</exception>
    static Values Arguments(Op op, JsonObject given) {
        var list = new List<KeyValuePair<string, object>>();
        foreach (var (name, node) in given) {
            if (node is null)
                continue;
            object value = node switch {
                JsonArray a => a
                    .Select(x => Text(x) ?? throw new ArgumentException($"{name} must be a list of texts."))
                    .ToArray(),
                JsonValue v when v.TryGetValue(out string? s) => s,
                JsonValue v when v.TryGetValue(out bool b) => b,
                JsonValue v when v.TryGetValue(out double d) => d,
                _ => throw new ArgumentException($"{name} is not a value this tool takes.")
            };
            list.Add(new(name, value));
        }
        return new Values(op, list);
    }
    /// <summary>操作の結果を tools/call の result にする。</summary>
    /// <remarks>画面を見せる結果なら、説明のあとに「Screen:」と画面、「Symbols:」と表示シンボルを足す。PNG があれば image として足す。</remarks>
    /// <param name="ops">操作の表（画面を読む本体）。</param>
    /// <param name="r">操作の結果。</param>
    /// <returns>content を持つ result のオブジェクト。</returns>
    static JsonObject Show(Ops ops, Reply r) {
        var b = new StringBuilder(r.Text);
        if (r.Show) {
            if (b.Length > 0)
                b.Append('\n');
            b.Append("Screen:\n").Append(ops.Machine.Screen());
            b.Append("\nSymbols: ").Append(string.Join(" ", ops.Machine.Symbols()));
        }
        var result = Words(b.ToString());
        if (r.Picture is byte[] png)
            ((JsonArray)result["content"]!).Add(new JsonObject {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(png),
                ["mimeType"] = "image/png"
            });
        return result;
    }
    /// <summary>操作の引数から、tools/list に出す inputSchema（JSON Schema）を作る。</summary>
    /// <remarks>List は文字列の array、Number は number、Integer は integer、Flag は boolean、Text と Address は string にする。</remarks>
    /// <param name="op">操作。</param>
    /// <returns>type・properties・required を持つオブジェクト。</returns>
    static JsonObject Schema(Op op) {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var f in op.Fields) {
            var p = new JsonObject { ["description"] = f.About };
            switch (f.Kind) {
                case Kind.List:
                    p["type"] = "array";
                    p["items"] = new JsonObject { ["type"] = "string" };
                    break;
                case Kind.Number:
                    p["type"] = "number";
                    break;
                case Kind.Integer:
                    p["type"] = "integer";
                    break;
                case Kind.Flag:
                    p["type"] = "boolean";
                    break;
                default:
                    p["type"] = "string";
                    break;
            }
            properties[f.Name] = p;
            if (f.Required)
                required.Add(f.Name);
        }
        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }
}
