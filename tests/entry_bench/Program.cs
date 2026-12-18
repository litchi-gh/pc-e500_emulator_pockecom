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

static class Bench
{
    sealed record Case(string File, string Group, string[] Entries, string? Source, string? Kind, string? Skip, string? Origin);
    sealed record Result(Case Case, int[] Top, int Rank, string Confidence, long Ms);

    static int Main(string[] args) {
        Console.OutputEncoding = Encoding.UTF8;
        string? data = Value(args, "--data") ?? FindData();
        if (data is null || !File.Exists(Path.Combine(data, "cases.json"))) {
            Console.WriteLine("tests/entry-bins/cases.json がありません（データはこの PC にだけ置いています）。--data で場所を指定できます。");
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
        var list = results.OrderBy(r => GroupOrder(r.Case.Group)).ThenBy(r => r.Case.File, StringComparer.Ordinal).ToList();
        clock.Stop();

        // Per group: right first guess, right in the three, and how often "high" was right.
        Console.WriteLine($"{"組",-6} {"件数",5} {"1番目",14} {"3つ以内",14} {"確かさ「高」の当たり",14}");
        foreach (var g in list.GroupBy(r => r.Case.Group)) {
            int n = g.Count(), one = g.Count(r => r.Rank == 0), three = g.Count(r => r.Rank >= 0);
            int high = g.Count(r => r.Confidence == "High"), highRight = g.Count(r => r.Confidence == "High" && r.Rank == 0);
            Console.WriteLine($"{g.Key,-6} {n,5} {Pct(one, n),14} {Pct(three, n),14} {Pct(highRight, high),14}");
        }
        Console.WriteLine($"（{list.Count} 件、{clock.Elapsed.TotalSeconds:F1} 秒。対象外 {skipped.Count} 件）");

        // The real programs are few: list every miss. 実物は少ないので、外れをすべて出す。
        foreach (var r in list.Where(r => r.Rank != 0 && (all || r.Case.Group != "synth")))
            Console.WriteLine($"  外れ {r.Case.File}: 推定 {Hex(r.Top)}（{r.Confidence}）、正解 {string.Join(" ", r.Case.Entries)}{(r.Rank > 0 ? $"、{r.Rank + 1}番目に正解" : "")}");

        string basePath = Path.Combine(data, "baseline.csv");
        int worse = 0;
        if (File.Exists(basePath)) {
            var before = File.ReadAllLines(basePath).Skip(1).Select(l => l.Split(',')).Where(p => p.Length >= 4).ToDictionary(p => p[0], p => int.Parse(p[3], CultureInfo.InvariantCulture));
            var lines = new List<string>();
            int better = 0;
            foreach (var r in list) {
                if (!before.TryGetValue(r.Case.File, out int was))
                    continue;
                if (Better(r.Rank, was)) {
                    better++;
                    if (r.Case.Group != "synth" || all)
                        lines.Add($"  良くなった {r.Case.File}: {Rank(was)} → {Rank(r.Rank)}");
                } else if (Better(was, r.Rank)) {
                    worse++;
                    lines.Add($"  悪くなった {r.Case.File}: {Rank(was)} → {Rank(r.Rank)}（推定 {Hex(r.Top)}、正解 {string.Join(" ", r.Case.Entries)}）");
                }
            }
            Console.WriteLine($"基準（baseline.csv）と比べて：良くなった {better} 件、悪くなった {worse} 件");
            foreach (var l in lines)
                Console.WriteLine(l);
        } else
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

    static Result Run(string data, Case c) {
        byte[] file = File.ReadAllBytes(Path.Combine(data, c.File));
        byte[] body;
        int origin;
        if (BinaryTransfer.TryReadHeader(file, out int start, out _)) {
            body = file[BinaryTransfer.HeaderLength..];
            origin = start;
        }
        // A SAVE M header with bytes after the length it gives (POORWAR's BASCOM.BIN): the length it gives.
        // ヘッダーの長さの後ろに余りがあるファイルは、ヘッダーの長さだけ使う。
        else if (file.Length > BinaryTransfer.HeaderLength && file[0] == 0xff && file[1] == 0 && file[2] == 6 && file[3] == 1 && file[4] == 0x10
            && (file[5] | file[6] << 8 | file[7] << 16) is int length && length > 0 && length < file.Length - BinaryTransfer.HeaderLength) {
            body = file[BinaryTransfer.HeaderLength..(BinaryTransfer.HeaderLength + length)];
            origin = file[8] | file[9] << 8 | file[10] << 16;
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

    static List<Case> Load(string path) {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<Case>();
        foreach (var e in doc.RootElement.EnumerateArray()) {
            string? S(string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
            var entries = e.TryGetProperty("entries", out var a) ? a.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
            list.Add(new(S("file")!, S("group") ?? "", entries, S("source"), S("kind"), S("skip"), S("origin")));
        }
        return list;
    }

    // From here up to the drive's root, the first tests/entry-bins with cases.json.
    static string? FindData() {
        for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d is not null; d = d.Parent) {
            foreach (var p in new[] { Path.Combine(d.FullName, "tests", "entry-bins"), Path.Combine(d.FullName, "entry-bins") })
                if (File.Exists(Path.Combine(p, "cases.json")))
                    return p;
        }
        return null;
    }
    static string? Value(string[] args, string name) {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
    static int GroupOrder(string g) => g switch { "kenji" => 0, "tmizuno" => 1, "vector" => 2, "woods" => 3, "user" => 4, "own" => 5, "synth" => 6, _ => 7 };
    static string Pct(int a, int n) => n == 0 ? "-" : $"{a}/{n} ({100.0 * a / n:F1}%)";
    static string Hex(int[] a) => a.Length == 0 ? "なし" : string.Join(" ", a.Select(x => x.ToString("X5")));
    static string Rank(int r) => r < 0 ? "3つ以内になし" : $"{r + 1}番目";
    // A rank is better when it is found and nearer the top.
    static bool Better(int a, int b) => a >= 0 && (b < 0 || a < b);
    static string Csv(List<Result> list) {
        var sb = new StringBuilder("file,group,kind,rank,top,confidence,entries,ms\n");
        foreach (var r in list)
            sb.Append($"{r.Case.File},{r.Case.Group},{r.Case.Kind},{r.Rank},{Hex(r.Top)},{r.Confidence},{string.Join(" ", r.Case.Entries)},{r.Ms}\n");
        return sb.ToString();
    }
}
