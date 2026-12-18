// SPDX-License-Identifier: GPL-2.0-or-later
// Runs EntryFinder on every BIN listed in tests/entry-bins/cases.json and compares
// the guesses with the entries the docs or the sources give, and with the last
// accepted run (baseline.csv). Exit code 1 when a case right in the baseline is
// now wrong.
// tests/entry-bins/cases.json の BIN すべてで CALL する番地を推定し、正解と前回の基準（baseline.csv）と比べる。
// 基準で当たっていたものが外れたら終了コード 1。
//
//   dotnet run --project tests/entry_bench -c Release [-- --update-baseline] [--group kenji] [--all]
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PokeCom;

/// <summary>
/// CALL する番地の推定（<see cref="EntryFinder"/>）を、tests/entry-bins の BIN で測るコマンド。
/// </summary>
static class Bench
{
    /// <summary>
    /// cases.json の 1 件：調べる BIN と、CALL する番地の正解。
    /// </summary>
    /// <param name="File">BIN のファイル名（データのフォルダからの相対パス）。</param>
    /// <param name="Group">組の名前（kenji・tmizuno・vector・woods・user・own・synth など）。ないときは空文字列。</param>
    /// <param name="Entries">CALL する番地の正解（16 進の文字列）。どれか 1 つに当たれば正解。</param>
    /// <param name="Source">正解の出どころ（cases.json の source。ここでは読むだけで使わない）。</param>
    /// <param name="Kind">BIN の種類（CSV の kind 列にそのまま書く）。</param>
    /// <param name="Skip">対象外にする理由。null でなければ推定しない。</param>
    /// <param name="Origin">ヘッダーのない BIN を置く番地（16 進の文字列）。ヘッダーがあれば null でよい。</param>
    sealed record Case(
        string File,
        string Group,
        string[] Entries,
        string? Source,
        string? Kind,
        string? Skip,
        string? Origin
    );
    /// <summary>
    /// 1 件の推定の結果。
    /// </summary>
    /// <param name="Case">調べた件。</param>
    /// <param name="Top">推定した番地の候補（確からしい順、最大 3 つ）。</param>
    /// <param name="Rank">候補のうち最初に正解だったものの位置（0 が 1 番目）。3 つ以内にないときは <c>-1</c>。</param>
    /// <param name="Confidence">推定の確かさ（<see cref="EntryFinder.Confidence"/> の名前：Low・Mid・High）。</param>
    /// <param name="Ms">推定にかかった時間（ミリ秒）。</param>
    sealed record Result(Case Case, int[] Top, int Rank, string Confidence, long Ms);

    /// <summary>
    /// cases.json の BIN すべてで CALL する番地を推定し、組ごとの当たりの割合、外れ、基準との違いを表示する。
    /// </summary>
    /// <remarks>
    /// 結果はデータのフォルダの last.csv に毎回書く。BIN は並列に調べる。
    /// オプション：<c>--data フォルダ</c>（cases.json のあるフォルダ。省くと <see cref="FindData"/> で探す）、
    /// <c>--group 名前</c>（その組だけ）、<c>--update-baseline</c>（今の結果を baseline.csv にする）、
    /// <c>--all</c>（synth の組の外れと良くなったものも表示する）。
    /// </remarks>
    /// <param name="args">コマンドラインの引数。</param>
    /// <returns>
    /// <c>0</c>：基準より悪くなったものがない（または基準を書き換えた）。<c>1</c>：基準で当たっていたものが悪くなった。
    /// <c>2</c>：cases.json がない、または <c>--group</c> と <c>--update-baseline</c> を一緒に付けた。
    /// </returns>
    static int Main(string[] args) {
        Console.OutputEncoding = Encoding.UTF8;
        string? data = Value(args, "--data") ?? FindData();
        if (data is null || !File.Exists(Path.Combine(data, "cases.json"))) {
            Console.WriteLine(
                "tests/entry-bins/cases.json がありません（データはこの PC にだけ置いています）。--data で場所を指定できます。"
            );
            return 2;
        }
        string? only = Value(args, "--group");
        bool update = args.Contains("--update-baseline"), all = args.Contains("--all");
        var cases = Load(Path.Combine(data, "cases.json")).Where(c => only is null || c.Group == only).ToList();
        var skipped = cases.Where(c => c.Skip is not null).ToList();
        cases = cases.Where(c => c.Skip is null).ToList();

        var clock = Stopwatch.StartNew();
        var results = new ConcurrentBag<Result>();
        Parallel.ForEach(cases, c => results.Add(Run(data, c)));
        var list = results
            .OrderBy(r => GroupOrder(r.Case.Group))
            .ThenBy(r => r.Case.File, StringComparer.Ordinal)
            .ToList();
        clock.Stop();

        PrintGroups(list);
        Console.WriteLine($"（{list.Count} 件、{clock.Elapsed.TotalSeconds:F1} 秒。対象外 {skipped.Count} 件）");
        PrintMisses(list, all);

        string basePath = Path.Combine(data, "baseline.csv");
        int worse = 0;
        if (File.Exists(basePath))
            worse = CompareWithBaseline(list, basePath, all);
        else
            Console.WriteLine("基準（baseline.csv）はまだありません。--update-baseline で今の結果を基準にします。");

        string csv = Csv(list);
        File.WriteAllText(Path.Combine(data, "last.csv"), csv);
        if (update) {
            if (only is not null) {
                Console.WriteLine("--group を付けたときは基準を書き換えません。");
                return 2;
            }
            File.WriteAllText(basePath, csv);
            Console.WriteLine("今の結果を基準にしました: " + basePath);
            return 0;
        }
        return worse > 0 ? 1 : 0;
    }

    // Per group: right first guess, right in the three, and how often "high" was right.
    /// <summary>
    /// 組ごとに、1 番目の候補が正解の割合、3 つ以内に正解がある割合、確かさ「高」のうち 1 番目が正解の割合を表示する。
    /// </summary>
    /// <param name="list">推定の結果（組の順に並べたもの）。</param>
    static void PrintGroups(List<Result> list) {
        Console.WriteLine($"{"組",-6} {"件数",5} {"1番目",14} {"3つ以内",14} {"確かさ「高」の当たり",14}");
        foreach (var group in list.GroupBy(r => r.Case.Group)) {
            int count = group.Count();
            int first = group.Count(r => r.Rank == 0);
            int inThree = group.Count(r => r.Rank >= 0);
            int high = group.Count(r => r.Confidence == "High");
            int highRight = group.Count(r => r.Confidence == "High" && r.Rank == 0);
            Console.WriteLine(
                $"{group.Key,-6} {count,5} {Pct(first, count),14} {Pct(inThree, count),14} {Pct(highRight, high),14}"
            );
        }
    }

    // The real programs are few: list every miss. 実物は少ないので、外れをすべて出す。
    /// <summary>
    /// 1 番目の候補が正解でなかった件を、推定と正解とともに 1 行ずつ表示する。
    /// </summary>
    /// <param name="list">推定の結果。</param>
    /// <param name="all"><c>true</c> なら synth の組の外れも出す。<c>false</c> なら synth の組は出さない。</param>
    static void PrintMisses(List<Result> list, bool all) {
        foreach (var r in list.Where(r => r.Rank != 0 && (all || r.Case.Group != "synth"))) {
            string rightAt = r.Rank > 0 ? $"、{r.Rank + 1}番目に正解" : "";
            Console.WriteLine(
                $"  外れ {r.Case.File}: 推定 {Hex(r.Top)}（{r.Confidence}）、正解 {string.Join(" ", r.Case.Entries)}{rightAt}"
            );
        }
    }

    /// <summary>
    /// 前回の基準（baseline.csv）と順位を比べて表示し、悪くなった件数を返す。
    /// </summary>
    /// <remarks>
    /// 基準にない件は比べない。悪くなったものはすべて、良くなったものは synth の組以外（<paramref name="all"/> なら全部）を表示する。
    /// </remarks>
    /// <param name="list">今回の推定の結果。</param>
    /// <param name="basePath">baseline.csv のパス（1 行目は見出し、4 列目が順位）。</param>
    /// <param name="all"><c>true</c> なら synth の組の良くなったものも表示する。</param>
    /// <returns>基準より順位が悪くなった件数（<see cref="Better"/> で比べる）。</returns>
    static int CompareWithBaseline(List<Result> list, string basePath, bool all) {
        // The rank column is the fourth: file,group,kind,rank,...
        // 順位は 4 列目（file,group,kind,rank,...）。
        var before = File.ReadAllLines(basePath)
            .Skip(1)
            .Select(line => line.Split(','))
            .Where(fields => fields.Length >= 4)
            .ToDictionary(fields => fields[0], fields => int.Parse(fields[3], CultureInfo.InvariantCulture));
        var lines = new List<string>();
        int better = 0, worse = 0;
        foreach (var r in list) {
            if (!before.TryGetValue(r.Case.File, out int was))
                continue;
            if (Better(r.Rank, was)) {
                better++;
                if (r.Case.Group != "synth" || all)
                    lines.Add($"  良くなった {r.Case.File}: {Rank(was)} → {Rank(r.Rank)}");
            } else if (Better(was, r.Rank)) {
                worse++;
                lines.Add(
                    $"  悪くなった {r.Case.File}: {Rank(was)} → {Rank(r.Rank)}"
                        + $"（推定 {Hex(r.Top)}、正解 {string.Join(" ", r.Case.Entries)}）"
                );
            }
        }
        Console.WriteLine($"基準（baseline.csv）と比べて：良くなった {better} 件、悪くなった {worse} 件");
        foreach (var line in lines)
            Console.WriteLine(line);
        return worse;
    }

    /// <summary>
    /// 1 件の BIN を読み、<see cref="EntryFinder.Find"/> で CALL する番地を推定して、正解と比べる。
    /// </summary>
    /// <remarks>
    /// 置く番地は、SAVE M のヘッダー、書かれた長さの後ろに余りがあるヘッダー（<see cref="TryReadPaddedHeader"/>）、
    /// cases.json の origin の順に探す。<see cref="Main"/> から並列に呼ばれる。
    /// </remarks>
    /// <param name="data">データのフォルダ（cases.json のある場所）。</param>
    /// <param name="c">調べる件。</param>
    /// <returns>推定の候補、正解の順位、確かさ、かかった時間。</returns>
    /// <exception cref="InvalidDataException">ファイルに SAVE M のヘッダーがなく、origin もないとき。</exception>
    static Result Run(string data, Case c) {
        byte[] file = File.ReadAllBytes(Path.Combine(data, c.File));
        byte[] body;
        int origin;
        if (BinaryTransfer.TryReadHeader(file, out int start, out _)) {
            body = file[BinaryTransfer.HeaderLength..];
            origin = start;
        }
        // A SAVE M header with bytes after the length it gives (POORWAR's BASCOM.BIN): the length it gives.
        // ヘッダーに書かれた長さの後ろに余りがあるファイルは、書かれた長さの分だけ使う。
        else if (TryReadPaddedHeader(file, out int length, out int paddedOrigin)) {
            body = file[BinaryTransfer.HeaderLength..(BinaryTransfer.HeaderLength + length)];
            origin = paddedOrigin;
        } else if (c.Origin is not null) {
            body = file;
            origin = Convert.ToInt32(c.Origin, 16);
        } else
            throw new InvalidDataException(c.File + ": SAVE M のヘッダーがなく、origin もありません。");
        var clock = Stopwatch.StartNew();
        var guess = EntryFinder.Find(body, origin);
        clock.Stop();
        var entries = c.Entries.Select(e => Convert.ToInt32(e, 16)).ToHashSet();
        int rank = -1;
        for (int i = 0; i < guess.Addresses.Count; i++)
            if (entries.Contains(guess.Addresses[i])) {
                rank = i;
                break;
            }
        return new(c, guess.Addresses.ToArray(), rank, guess.Confidence.ToString(), clock.ElapsedMilliseconds);
    }

    /// <summary>
    /// SAVE M のヘッダーで、書かれた長さより後ろにバイトが余っているものを読む。
    /// length はヘッダーに書かれた長さ、origin は開始アドレス。
    /// </summary>
    /// <param name="file">ファイルの中身（ヘッダーを含む）。</param>
    /// <param name="length">ヘッダーに書かれたデータの長さ（バイト）。読めないときは <c>0</c>。</param>
    /// <param name="origin">ヘッダーに書かれた開始アドレス。読めないときは <c>0</c>。</param>
    /// <returns>
    /// 先頭が FF 00 06 01 10 で、長さが 1 以上かつ実際のデータ（ファイルの長さ − 16）より短いとき <c>true</c>。
    /// それ以外は <c>false</c>（長さがちょうどのヘッダーも <c>false</c>）。
    /// </returns>
    static bool TryReadPaddedHeader(byte[] file, out int length, out int origin) {
        int header = BinaryTransfer.HeaderLength;
        length = 0;
        origin = 0;
        bool savemType =
            file.Length > header && file[0] == 0xff && file[1] == 0 && file[2] == 6 && file[3] == 1 && file[4] == 0x10;
        if (!savemType)
            return false;
        length = file[5] | file[6] << 8 | file[7] << 16;
        if (!(length > 0 && length < file.Length - header))
            return false;
        origin = file[8] | file[9] << 8 | file[10] << 16;
        return true;
    }

    /// <summary>
    /// cases.json（オブジェクトの配列）を読む。
    /// </summary>
    /// <param name="path">cases.json のパス。</param>
    /// <returns>ファイルの順に並べた件。entries がなければ空の配列、group がなければ空文字列にする。</returns>
    static List<Case> Load(string path) {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<Case>();
        foreach (var e in doc.RootElement.EnumerateArray()) {
            // 文字列の項目 name を読む（ないときは null）。
            string? S(string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
            var entries = e.TryGetProperty("entries", out var array)
                ? array.EnumerateArray().Select(x => x.GetString()!).ToArray()
                : [];
            list.Add(new(S("file")!, S("group") ?? "", entries, S("source"), S("kind"), S("skip"), S("origin")));
        }
        return list;
    }

    // From here up to the drive's root, the first tests/entry-bins with cases.json.
    /// <summary>
    /// 今のフォルダから親へたどり、cases.json のある tests/entry-bins（または entry-bins）を探す。
    /// </summary>
    /// <returns>見つかったフォルダのパス。ドライブのルートまでなければ null。</returns>
    static string? FindData() {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent) {
            string[] candidates = [
                Path.Combine(dir.FullName, "tests", "entry-bins"),
                Path.Combine(dir.FullName, "entry-bins"),
            ];
            foreach (var candidate in candidates)
                if (File.Exists(Path.Combine(candidate, "cases.json")))
                    return candidate;
        }
        return null;
    }
    /// <summary>
    /// コマンドラインのオプションの値（オプションのすぐ後ろの引数）を返す。
    /// </summary>
    /// <param name="args">コマンドラインの引数。</param>
    /// <param name="name">オプションの名前（<c>--data</c> など）。</param>
    /// <returns>オプションの次の引数。オプションがないか、最後の引数のときは null。</returns>
    static string? Value(string[] args, string name) {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
    /// <summary>
    /// 表示と CSV で組を並べる順番を返す。
    /// </summary>
    /// <param name="group">組の名前。</param>
    /// <returns>kenji・tmizuno・vector・woods・user・own・synth の順に <c>0</c>〜<c>6</c>、知らない組は <c>7</c>。</returns>
    static int GroupOrder(string group) =>
        group switch {
            "kenji" => 0,
            "tmizuno" => 1,
            "vector" => 2,
            "woods" => 3,
            "user" => 4,
            "own" => 5,
            "synth" => 6,
            _ => 7,
        };
    /// <summary>
    /// 割合を「part/total (xx.x%)」の形にする。
    /// </summary>
    /// <param name="part">当たった件数。</param>
    /// <param name="total">全体の件数。</param>
    /// <returns>表示する文字列。<paramref name="total"/> が <c>0</c> のときは <c>-</c>。</returns>
    static string Pct(int part, int total) => total == 0 ? "-" : $"{part}/{total} ({100.0 * part / total:F1}%)";
    /// <summary>
    /// 番地の並びを、5 桁の 16 進を空白で区切った文字列にする。
    /// </summary>
    /// <param name="addresses">番地。</param>
    /// <returns>「C0000 C0010」のような文字列。空なら「なし」。</returns>
    static string Hex(int[] addresses) =>
        addresses.Length == 0 ? "なし" : string.Join(" ", addresses.Select(x => x.ToString("X5")));
    /// <summary>
    /// 順位を表示用の文字列にする。
    /// </summary>
    /// <param name="rank">順位（0 が 1 番目、<c>-1</c> は 3 つ以内になし）。</param>
    /// <returns>「1番目」のような文字列。負なら「3つ以内になし」。</returns>
    static string Rank(int rank) => rank < 0 ? "3つ以内になし" : $"{rank + 1}番目";
    // A rank is better when it is found and nearer the top.
    /// <summary>
    /// 順位 <paramref name="a"/> が <paramref name="b"/> より良いかを返す。
    /// </summary>
    /// <param name="a">比べる順位（<c>-1</c> は 3 つ以内になし）。</param>
    /// <param name="b">比べられる順位（<c>-1</c> は 3 つ以内になし）。</param>
    /// <returns>
    /// <paramref name="a"/> が 3 つ以内にあり、<paramref name="b"/> が 3 つ以内にないか <paramref name="a"/> より下のとき <c>true</c>。
    /// </returns>
    static bool Better(int a, int b) => a >= 0 && (b < 0 || a < b);
    /// <summary>
    /// 結果を CSV（file,group,kind,rank,top,confidence,entries,ms）にする。last.csv と baseline.csv の中身。
    /// </summary>
    /// <param name="list">推定の結果。</param>
    /// <returns>見出しの行を含む CSV の文字列（行末は LF）。</returns>
    static string Csv(List<Result> list) {
        var sb = new StringBuilder("file,group,kind,rank,top,confidence,entries,ms\n");
        foreach (var r in list) {
            string entries = string.Join(" ", r.Case.Entries);
            sb.Append(
                $"{r.Case.File},{r.Case.Group},{r.Case.Kind},{r.Rank},{Hex(r.Top)},{r.Confidence},{entries},{r.Ms}\n"
            );
        }
        return sb.ToString();
    }
}
