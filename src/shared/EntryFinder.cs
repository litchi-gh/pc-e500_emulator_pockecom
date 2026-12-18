// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.RegularExpressions;
using E500Disassembler;
using Sc62015Decoder = E500Disassembler.Decoder;
namespace PokeCom;

// Where a block of machine code is entered (the address to CALL), guessed from its
// bytes alone, for a BIN whose header gives none.
//
// Every offset is tried as the entry and the code is followed from there: both
// ways at a branch, into calls, along jumps. Data followed as code soon goes
// wrong - an opcode or a form no assembler writes, a jump out of the block to
// anything but the ROM, two instructions overlapping, running off the end - and
// such an entry is dropped. Of those left, the one that reaches RETF (back to
// BASIC) wins; then the one whose first instructions read nothing still unset,
// for a CALL from BASIC leaves A, B, I, X, Y and the flags holding whatever was
// there, and real code sets them before it reads them (data mostly does not:
// ADD A,41h, ROL A, POPU before any PUSHU); then the one that covers the most
// code. The start of the block goes first when it passes too and does not just
// run into the winner, for programs are made to be CALLed at their first byte.
// Old hand-written code is allowed its habits: PRE 32, skipping an instruction
// inside an immediate, a CALL followed by its message, FF after a call that does
// not return, calls to the drivers' hooks at the top of RAM. Measured on 95 BINs
// of the 1990s from software libraries and magazines, the first guess was right
// for 93 (one of the two left starts in the middle and its header says so); on
// 1,350 BINs made from 24 programs of
// this project - with data, other code or rubbish before and after them, the
// parts moved around - in 95%. What it gets wrong there is mostly a byte or three
// of data just before the entry that reads as clean code running into it, which
// the bytes alone cannot tell apart. tests/entry_bench measures it.
// 機械語の入口（CALL する番地）を中身だけから推定する。全部の番地を入口として命令の流れを追い、
// 途中でおかしくなる（アセンブラが書かない形、ROM 以外の外への分岐、命令の重なり、終わりの先へ進む）ものを落とす。
// 残りから、RETF に届く、値を入れる前のレジスタを読まない、コードを多く通る、の順に優先して選ぶ。
// ブロックの先頭がきれいな入口なら先頭を選ぶ。古い手書きのコードの書き方（PRE 32、即値の中に命令を隠す、
// CALL の後ろの文字列、戻らない CALL の後ろの FF）は認める。tests/entry_bench で測る。
/// <summary>機械語の入口の推定。</summary>
internal static class EntryFinder
{
    /// <summary>推定の確かさ。High は入口がブロックの先頭か、その前がコードの読むデータのとき。</summary>
    /// <remarks>
    /// 対抗は、通る命令の半分より多くが 1 位の通る命令と重ならない、ほかの入口（2 位から 200 個まで見る）。
    /// その重みを 1 位の重みとの比で比べる。
    /// Low：RETF に届かない、値を入れる前のレジスタを読む、または対抗が 0.6 倍以上。
    /// Mid：対抗が 0.6 倍未満で High に当たらない。High：対抗が 0.3 倍未満で、入口がブロックの先頭か、その前がコードの読むデータ。
    /// </remarks>
    internal enum Confidence
    {
        Low, Mid, High
    }
    /// <summary>推定の結果：入口の候補（確からしい順、最大3つ）と確かさ。</summary>
    /// <param name="Addresses">入口の候補の番地（確からしい順、最大3つ。なければ空）。</param>
    /// <param name="Confidence">1つ目の候補の確かさ。</param>
    internal sealed record Guess(IReadOnlyList<int> Addresses, Confidence Confidence);

    // Opcodes the ROM's own code never starts an instruction with (counted on
    // ROM 7.2 by following its code from the vectors): rarer in code than in data.
    // ROM 7.2 のコード（ベクタから追ったもの）が一度も使わない命令の先頭バイト。
    /// <summary>ROM 7.2 のコードが命令の先頭に一度も使わないバイト（コードよりデータに多く出る）。</summary>
    static readonly HashSet<int> Unused = [
        0x10,0x20,0x25,0x26,0x27,0x31,0x33,0x35,0x36,0x37,0x47,0x50,0x51,0x52,0x53,0x55,
        0x56,0x57,0x58,0x59,0x5A,0x5D,0x5E,0x67,0x73,0x77,0x7F,0x87,0x98,0x99,0x9B,0x9D,
        0x9E,0xA7,0xAE,0xAF,0xB8,0xB9,0xBA,0xBB,0xBD,0xBE,0xBF,0xC0,0xC1,0xC2,0xC6,0xC7,
        0xCE,0xD2,0xD3,0xD8,0xD9,0xDA,0xE4,0xF0,0xF1,0xF2,0xF3,0xF8,0xF9,0xFA,0xFB,0xFE];
    /// <summary>アセンブラならほかの形で書く命令の重み（CPU は実行するが、コードよりデータによく出る）。</summary>
    const double OddWeight = -1;
    /// <summary>ブロックの先頭を優先する最小の重み（数命令分のデータが偶然コードとして読めただけのものを除く）。</summary>
    const double MinStart = 8;
    /// <summary>
    /// 命令1つの重み（NOP・RETI・HALT・OFF・RESET はコードにまず出ないので -2、
    /// ROM が使わない命令は -0.5、ほかは 1）。
    /// </summary>
    /// <param name="op">命令の先頭バイト（PRE があれば PRE のバイト）。</param>
    /// <returns>重み（-2、-0.5、1 のどれか）。</returns>
    static double Weight(int op) => op is 0x00 or 0x01 or 0xDE or 0xDF or 0xFF ? -2 : Unused.Contains(op) ? -0.5 : 1;

    /// <summary>BIN を CALL する番地：番地、どこから分かったか、ほかの候補、確かか（ファイルか BASIC に書いてある）。</summary>
    /// <param name="Address">CALL する番地。</param>
    /// <param name="Source">どこから分かったか（表示する文。今の言語）。</param>
    /// <param name="Others">ほかの候補の番地（なければ空）。</param>
    /// <param name="Sure">ヘッダーの実行アドレスか、BASIC の CALL が1つだけのとき true。</param>
    internal sealed record Entry(int Address, string Source, IReadOnlyList<int> Others, bool Sure);
    // Where to CALL a BIN: the run address SAVE M wrote in the header; else the one
    // CALL &H... into it in the BASIC program in RAM; else a guess from its bytes.
    // CALL する番地：ヘッダーの実行アドレス、なければ RAM の BASIC にあるこの範囲への CALL &H...（1つのとき）、なければ中身からの推定。
    /// <summary>SAVE M のヘッダー付きの BIN を CALL する番地を探す（見つからなければ null）。</summary>
    /// <param name="core">本体（BASIC のプログラムを読む）</param>
    /// <param name="file">ヘッダー付きのファイル</param>
    /// <param name="start">書き込む番地</param>
    /// <param name="length">ヘッダーを除いた中身の長さ</param>
    /// <returns>見つかった番地と出どころ。ヘッダーにも BASIC にもなく、中身からも候補が出なければ null。</returns>
    /// <remarks><paramref name="file"/> には SAVEM ヘッダーがあること（推定はヘッダーの後ろの中身で行う）。</remarks>
    internal static Entry? Locate(Core core, byte[] file, int start, int length) {
        if (BinaryTransfer.ExecAddress(file) is int exec)
            return new(exec, L.T("ファイルに書かれた実行アドレス", "the run address in the file"), [], true);
        var calls = BasicImage.CallAddresses(core).Where(a => a >= start && a < start + length).ToList();
        string basic = L.T("BASIC のプログラムの CALL", "the CALL in the BASIC program");
        if (calls.Count == 1)
            return new(calls[0], basic, [], true);
        if (calls.Count > 1)
            return new(calls[0], basic, calls.Skip(1).ToList(), false);
        var guess = Find(file[BinaryTransfer.HeaderLength..], start);
        if (guess.Addresses.Count == 0)
            return null;
        string level = guess.Confidence switch {
            Confidence.High => L.T("高", "high"),
            Confidence.Mid => L.T("中", "medium"),
            _ => L.T("低", "low")
        };
        string source = L.T(
            $"中身からの推定、確かさ：{level}",
            $"guessed from its contents, confidence: {level}");
        return new(guess.Addresses[0], source, guess.Addresses.Skip(1).ToList(), false);
    }
    /// <summary>ほかの候補を「。ほかの候補：…」の形にする（なければ空）。</summary>
    /// <param name="e"><see cref="Locate"/> の結果。</param>
    /// <returns>番地を 5 桁の 16 進＋h で並べた文（今の言語）。ほかの候補がなければ空文字列。</returns>
    internal static string Others(Entry e) {
        if (e.Others.Count == 0)
            return "";
        var addresses = e.Others.Select(a => $"{a:X5}h");
        return L.T(
            "。ほかの候補：" + string.Join("、", addresses),
            "; others: " + string.Join(", ", addresses));
    }

    /// <summary>入口を推定する。</summary>
    /// <param name="data">機械語（ヘッダーなし）</param>
    /// <param name="origin">先頭の番地</param>
    /// <returns>推定（候補がなければ空）</returns>
    /// <remarks>空、または 64KB（10000h バイト）を超えるものは推定しない（候補なし、確かさ Low）。</remarks>
    internal static Guess Find(byte[] data, int origin) {
        if (data.Length == 0 || data.Length > 0x10000)
            return new([], Confidence.Low);
        return new Finder(data, origin).Run();
    }

    /// <summary>入口の候補1つ：<see cref="Finder.Trace"/> で最後まで追えた入口と、その評価。</summary>
    /// <param name="Offset">入口のブロックの中の位置。</param>
    /// <param name="Retf">RETF（BASIC へ戻る）に届くか。</param>
    /// <param name="Score">通った命令の重みの合計。</param>
    /// <param name="Bytes">通った命令のバイト数の合計。</param>
    /// <param name="Tables">MV X/Y で番地の表を指す命令を通るか。</param>
    sealed record Candidate(int Offset, bool Retf, double Score, int Bytes, bool Tables)
    {
        /// <summary>入口から読んで、値を入れる前のものを読む命令の説明（<see cref="Finder.Garbage"/> の結果）。空ならきれいな入口。</summary>
        internal string Garbage = "";
    }

    /// <summary>1つのブロックの入口を推定するクラス。ブロックの全部の位置を一度だけ逆アセンブルして持つ。</summary>
    sealed class Finder
    {
        // Kinds: 0 goes on, 1 jumps, 2 branches (both ways), 3 calls (there, then on), 4 stops, 5 RETF.
        /// <summary>
        /// 1つの番地から読んだ命令：長さ、種類、ブロック内の行き先（なければ -1）、読めないか、先頭バイト、
        /// [番地] で読み書きするブロック内の位置と幅、ほかの形で書く命令か、ブロックの外への分岐か、
        /// MV X/Y で指す表の位置。
        /// </summary>
        /// <param name="Len">命令の長さ（バイト、PRE を含む）。</param>
        /// <param name="Kind">種類（0 次へ進む、1 ジャンプ、2 条件分岐、3 CALL、4 止まる、5 RETF）。</param>
        /// <param name="Target">分岐先のブロックの中の位置（ブロックの外、または分岐でなければ -1）。</param>
        /// <param name="Bad">命令として読めない（RESET も含む）。</param>
        /// <param name="Key">命令の先頭バイト（PRE があれば PRE）。</param>
        /// <param name="DataRef">[番地] で読み書きするブロックの中の位置（なければ -1）。</param>
        /// <param name="DataWidth">その読み書きの幅（バイト）。</param>
        /// <param name="Odd">CPU は実行するが、アセンブラならほかの形で書く命令。</param>
        /// <param name="Wild">ROM 以外の、ブロックの外への分岐。</param>
        /// <param name="Table">MV X/Y で指す表のブロックの中の位置（なければ -1）。</param>
        readonly record struct Inst(
            int Len,
            int Kind,
            int Target,
            bool Bad,
            int Key,
            int DataRef,
            int DataWidth,
            bool Odd = false,
            bool Wild = false,
            int Table = -1);
        /// <summary>Abs：オペランドの中の 20 ビットの番地（$ と 5 桁の 16 進）。AddressReg：番地に使うレジスタ X・Y・U・S。</summary>
        static readonly Regex Abs = new(@"\$([0-9A-F]{5})"), AddressReg = new(@"\b(X|Y|U|S)\b");
        /// <summary>ブロックの中身（機械語、ヘッダーなし）。</summary>
        readonly byte[] data;
        /// <summary>ブロックの先頭の番地。</summary>
        readonly int origin;
        /// <summary>ブロックの長さ（バイト数）。</summary>
        readonly int n;
        /// <summary>各位置から読んだ命令（読めなければ Bad が true）。</summary>
        readonly Inst[] at;
        /// <summary>各位置から逆アセンブルした行（読めなければ null）。</summary>
        readonly DecodedLine?[] lines;
        // Per-offset marks of the current Trace (equal to stamp when set in it), so the
        // arrays need no clearing between traces.
        // Trace ごとの印（stamp と同じなら今の Trace で付けたもの）。Trace のたびに消さなくてよい。
        /// <summary>
        /// 位置ごとの印。visit：命令の先頭として通った、cover：命令のバイトとして通った、owner：そのバイトを含む命令の先頭の位置。
        /// </summary>
        readonly int[] visit, cover, owner;
        /// <summary>そこへ来たらどの入口もだめになる位置。</summary>
        readonly bool[] knownBad;
        /// <summary>今の Trace の番号（Trace のたびに 1 増やす）。</summary>
        int stamp;
        /// <summary>Trace でこれから追う位置。</summary>
        readonly Stack<int> stack = new();

        /// <summary>ブロックの全部の位置を逆アセンブルして、命令の表を作る。</summary>
        /// <param name="data">ブロックの中身（機械語、ヘッダーなし）。</param>
        /// <param name="origin">ブロックの先頭の番地。</param>
        internal Finder(byte[] data, int origin) {
            this.data = data;
            this.origin = origin;
            n = data.Length;
            at = new Inst[n];
            lines = new DecodedLine?[n];
            visit = new int[n];
            cover = new int[n];
            owner = new int[n];
            knownBad = new bool[n];
            var dec = new Sc62015Decoder(data, origin);
            // PRE 30 or 32 (absolute addresses) on an instruction with an (n) operand, where
            // e500asm picks another, is no sign of data: older assemblers wrote PRE 32 for
            // MV A,(EC) and the like. The PX/PY forms stay odd.
            // 古いアセンブラは MV A,(EC) などに PRE 32 を書くので、(n) のある命令の PRE 30・32 は減点しない。
            for (int o = 0; o < n; o++) {
                lines[o] = dec.At(o, out string why);
                bool oldPre = data[o] is 0x30 or 0x32
                    && lines[o] is { } l
                    && l.Operands.Any(op => op.StartsWith('('));
                at[o] = Decode(o, lines[o]) with {
                    Odd = why.Length != 0 && !oldPre
                };
            }
        }

        /// <summary>逆アセンブルした行を、追うための命令（<see cref="Inst"/>）にする。</summary>
        /// <param name="o">命令のブロックの中の位置。</param>
        /// <param name="line">その位置から逆アセンブルした行（読めなければ null）。</param>
        /// <returns>
        /// 命令。読めないか、RESET なら Bad。ブロックの外への分岐は、行き先が ROM のときと、CALL で RAM の上端（BFBF0h〜）へ
        /// 行くときを除いて Wild。
        /// ROM への JPF は RETF と同じ種類（5）にする。Odd はここでは false（呼び出し側が入れる）。
        /// </returns>
        Inst Decode(int o, DecodedLine? line) {
            if (line is null || line.Mnemonic == "RESET")
                return new(1, 4, -1, true, data[o], -1, 0);
            string m = line.Mnemonic;
            int len = line.Bytes.Length, key = line.Bytes[0];
            int kind = m switch {
                "JP" or "JPF" or "JR" => line.BranchTarget.HasValue ? 1 : 4,
                "JPZ" or "JPNZ" or "JPC" or "JPNC" or "JRZ" or "JRNZ" or "JRC" or "JRNC" => 2,
                "CALL" or "CALLF" => 3,
                "RET" or "RETI" => 4,
                "RETF" => 5,
                _ => 0
            };
            int target = -1;
            if (line.BranchTarget is int t) {
                int off = t - origin;
                if (off >= 0 && off < n)
                    target = off;
                // Out of the block, only the ROM is somewhere to go - unless the code
                // writes the address there itself before it gets there (Trace sees to that).
                // A call to the top of RAM (BFBF0h-, the hooks of resident drivers and the
                // system's work area) goes there as a call to the ROM does.
                // RAM の上端（常駐ドライバのフックやシステムの作業域）への CALL は、ROM への CALL と同じに扱う。
                else if (t < 0xc0000 && !(kind == 3 && t >= 0xbfbf0))
                    return new(len, kind, -1, false, key, -1, 0, Wild: true);
                // JPF into the ROM (JPF FFFE8h, IOCS) ends with the ROM's RETF: back to BASIC.
                // ROM への JPF は、ROM の RETF で BASIC に戻る。
                else if (m == "JPF")
                    kind = 5;
            }
            // Bytes the code reads or writes at [address] are data, not an entry.
            int dataRef = -1, width = 0;
            if (line.BranchTarget is null)
                foreach (var op in line.Operands)
                    if (op.StartsWith('[') && OffsetInBlock(op) is var d && d >= 0) {
                        dataRef = d;
                        width = Width(m, line.Operands);
                    }
            // MV X,table (or Y): a table there may hold the addresses of routines.
            int table = -1;
            if (m == "MV" && line.Operands is [("X" or "Y"), var value] && value.StartsWith('$'))
                table = OffsetInBlock(value);
            return new(len, kind, target, false, key, dataRef, width, Table: table);
        }
        /// <summary>オペランドの中の最初の $xxxxx の番地の、ブロックの中の位置（番地がないかブロックの外なら -1）。</summary>
        /// <param name="operand">逆アセンブルしたオペランド（例：<c>[$B0123]</c>）。</param>
        /// <returns>ブロックの中の位置。番地がない、ブロックの外なら -1。</returns>
        int OffsetInBlock(string operand) {
            if (Abs.Match(operand) is not { Success: true } address)
                return -1;
            int offset = Convert.ToInt32(address.Groups[1].Value, 16) - origin;
            return offset >= 0 && offset < n ? offset : -1;
        }
        // The routines a table of 2-byte addresses at p sends to (in p's 64 KB): the
        // entries from its start while each is a start in ok; none unless two or more.
        // 2 バイトの番地が並んだ表の行き先（先頭から、ok の候補を指す間）。2つ以上のときだけ。
        /// <summary>番地の表から、行き先のルーチンの位置を読む。</summary>
        /// <param name="p">表のブロックの中の位置。</param>
        /// <param name="ok">入口になれる位置（ここにない行き先で表が終わる）。</param>
        /// <returns>行き先の位置（最大 256 個）。2つ未満なら空。</returns>
        List<int> TableTargets(int p, HashSet<int> ok) {
            var found = new List<int>();
            int page = (origin + p) & 0xf0000;
            for (int e = p; e + 1 < n && found.Count < 256; e += 2) {
                int t = (page | data[e] | data[e + 1] << 8) - origin;
                if (t < 0 || t >= n || !ok.Contains(t))
                    break;
                found.Add(t);
            }
            return found.Count >= 2 ? found : [];
        }
        /// <summary>[番地] を読み書きする命令の幅を決める。</summary>
        /// <param name="m">ニーモニック。</param>
        /// <param name="ops">オペランド。</param>
        /// <returns>バイト数：MVW と BA・I は 2、MVP と X・Y・U・S は 3、ほかは 1。</returns>
        static int Width(string m, string[] ops) {
            if (m == "MVW")
                return 2;
            if (m == "MVP")
                return 3;
            if (m == "MV")
                foreach (var r in ops)
                    switch (r) {
                        case "BA" or "I":
                            return 2;
                        case "X" or "Y" or "U" or "S":
                            return 3;
                    }
            return 1;
        }

        // Follows the code from o; null when it goes wrong. hard: it goes wrong for
        // anything that reaches o as well (not so for a start that is data the code
        // uses, or a jump out of the block whose address the code might write from
        // further back).
        /// <summary>
        /// o を入口として命令の流れを追う（分岐は両方、CALL の先とその次、ジャンプの先）。途中でおかしくなれば null。
        /// </summary>
        /// <param name="o">入口のブロックの中の位置。</param>
        /// <param name="keep">null でなければ、通った命令の位置を加える。null のときは、入口の位置をコードがデータとして読み書きするものも落とす。</param>
        /// <param name="hard">null を返したとき、o へ来るほかの入口もだめになるなら true（<see cref="knownBad"/> に使う）。</param>
        /// <param name="tablesTo">null でなければ、番地の表の行き先のうち、ここにあるものも追う。</param>
        /// <returns>候補。読めない命令、命令の重なり、ブロックの終わりの先へ進む、番地をコードが書き換えない外への分岐などがあれば null。</returns>
        Candidate? Trace(int o, HashSet<int>? keep, out bool hard, HashSet<int>? tablesTo = null) {
            stamp++;
            stack.Clear();
            stack.Push(o);
            hard = true;
            bool retf = false, dataStart = false, tables = false;
            double score = 0;
            int bytes = 0;
            List<int>? wild = null;
            List<(int At, int Width)> refs = [];
            while (stack.Count > 0) {
                int s = stack.Pop();
                if (visit[s] == stamp)
                    continue;
                var ins = at[s];
                if (ins.Bad || knownBad[s] || s + ins.Len > n)
                    return null;
                for (int b = s; b < s + ins.Len; b++) {
                    if (cover[b] == stamp) {
                        if (!Skips(owner[b], s) && !Skips(s, owner[b]))
                            return null;
                        continue;
                    }
                    cover[b] = stamp;
                    owner[b] = s;
                }
                visit[s] = stamp;
                keep?.Add(s);
                bytes += ins.Len;
                score += ins.Odd ? OddWeight : Weight(ins.Key);
                // A JP at the start whose bytes the code rewrites is a vector it patches, still code.
                // 先頭の JP をコードが書き換えるのは飛び先の差し替えなので、その JP はデータではなくコードとして扱う。
                if (ins.DataRef >= 0) {
                    refs.Add((ins.DataRef, ins.DataWidth));
                    if (o >= ins.DataRef && o < ins.DataRef + ins.DataWidth && at[o].Kind != 1)
                        dataStart = true;
                }
                if (ins.Wild)
                    (wild ??= []).Add(s);
                if (ins.Table >= 0) {
                    tables = true;
                    if (tablesTo is not null)
                        foreach (int t in TableTargets(ins.Table, tablesTo))
                            stack.Push(t);
                }
                switch (ins.Kind) {
                    case 0:
                        if (s + ins.Len >= n)
                            return null;
                        stack.Push(s + ins.Len);
                        break;
                    case 1:
                        if (ins.Target >= 0)
                            stack.Push(ins.Target);
                        break;
                    // FF (RESET) after a CALL or a branch: the routine does not come back
                    // (an error exit) or the branch is always taken; the FF is data. A branch
                    // to FF on an error (JRC to RESET) is not followed either.
                    // CALL や分岐の直後の FF は、戻らないルーチンへの CALL か、必ず飛ぶ分岐の後ろに置かれたデータ。
                    // エラーで FF（RESET）へ飛ぶ分岐も、その先は追わない。
                    // A routine that takes its return address off the stack reads what follows
                    // the CALL (a message, as PARO's does) and goes on after it: not code.
                    // 戻り番地をスタックから取るルーチンは CALL の後ろ（文字列など）を読む。そこはコードとして追わない。
                    case 2:
                    case 3:
                        if (ins.Target >= 0 && !(ins.Kind == 2 && data[ins.Target] == 0xff))
                            stack.Push(ins.Target);
                        if (s + ins.Len >= n)
                            return null;
                        if (data[s + ins.Len] != 0xff
                            && !(ins.Kind == 3 && ins.Target >= 0 && TakesReturn(ins.Target)))
                            stack.Push(s + ins.Len);
                        break;
                    case 5:
                        retf = true;
                        break;
                }
            }
            hard = false;
            // A jump out of the block stands only when the code writes its address bytes
            // (MV [the address],I and then CALL 0000h: a table of routines).
            // ブロックの外への分岐は、その番地のバイトをコードが書き換えるときだけ認める。
            if (wild is not null)
                foreach (int s in wild)
                    if (!refs.Any(r => r.At < s + at[s].Len && s + 1 < r.At + r.Width))
                        return null;
            if (dataStart && keep is null)
                return null;
            return new(o, retf, score, bytes, tables);
        }

        // A CALL from BASIC leaves A, B, I, X, Y, the flags and internal RAM at an
        // unknown BP holding whatever was there, so code entered there sets them
        // before it reads them (saving with PUSHU/PUSHS is fine) and pops nothing it
        // has not pushed. Checks the run from o (along jumps and into calls) for a
        // dozen instructions; "" when it is clean.
        // BASIC から CALL された直後の A・B・I・X・Y・フラグ・BP からの内部 RAM は不定。値を入れる前にこれらを読む入口は怪しい。
        /// <summary>o から入ったとき、値を入れる前のレジスタ・フラグ・内部 RAM を読む命令がないかを見る（最大 12 命令）。</summary>
        /// <param name="o">入口のブロックの中の位置。</param>
        /// <returns>
        /// きれいなら空文字列。そうでなければ理由（例：<c>ADD reads A</c>、<c>POPU first</c>、<c>NOP at entry</c>、読めなければ <c>bad</c>）。
        /// </returns>
        string Garbage(int o) {
            // The registers (and halves of BA and I) given a value so far.
            // ここまでに値を入れたレジスタ（BA・I は半分ずつ）。
            var set = new HashSet<string> { "U", "S" };
            bool flags = false, bp = false;
            int pushed = 0;
            // BA・I を半分ずつのレジスタ名にする（ほかはそのまま）。
            static string[] Parts(string r) => r switch {
                "BA" => ["A", "B"],
                "I" => ["IL", "IH"],
                _ => [r]
            };
            static bool IsReg(string r) => r is "A" or "B" or "IL" or "BA" or "I" or "X" or "Y" or "U" or "S";
            // [ ] の番地の中で使うレジスタ（X・Y・U・S）。
            static IEnumerable<string> AddressRegs(string op) =>
                op.StartsWith('[') ? AddressReg.Matches(op).Select(m => m.Value) : [];
            // regs のうち、まだ値を入れていない最初のもの（なければ ""）。
            string Need(IEnumerable<string> regs) {
                foreach (var r in regs)
                    foreach (var p in Parts(r))
                        if (!set.Contains(p))
                            return r;
                return "";
            }
            // r に値を入れたことにする（IL に入れたら IH も入れたことにする）。
            void Write(string r) {
                if (r == "IL") {
                    set.Add("IL");
                    set.Add("IH");
                } else
                    foreach (var p in Parts(r))
                        set.Add(p);
            }
            for (int k = 0, s = o; k < 12 && s < n; k++) {
                var l = lines[s];
                if (l is null)
                    return "bad";
                string m = l.Mnemonic, miss;
                var ops = l.Operands;
                var regs = ops.Where(IsReg).ToList();
                var addr = ops.SelectMany(AddressRegs).ToList();
                switch (m) {
                    case "PUSHU" or "PUSHS":
                        pushed++;
                        break;
                    // POPU X ... PUSHU X looks at what BASIC left on the stack: a peek, not a pop.
                    // POPU X のあとに PUSHU X があれば、BASIC が積んだ値を見ているだけ。
                    case "POPU" or "POPS":
                        string pushBack = m == "POPU" ? "PUSHU" : "PUSHS";
                        if (pushed == 0 && !PushedBack(s + l.Bytes.Length, pushBack, ops[0]))
                            return m + " first";
                        if (pushed > 0)
                            pushed--;
                        if (IsReg(ops[0]))
                            Write(ops[0]);
                        break;
                    // SUB Y,Y clears a register: it reads nothing (A is cleared with MV A,00h).
                    // SUB Y,Y は 0 にするだけで、値は読まない（A は MV A,00h で消すので含めない）。
                    case "SUB" or "XOR"
                        when ops.Length == 2 && ops[0] == ops[1] && ops[0] is "BA" or "I" or "X" or "Y":
                        Write(ops[0]);
                        flags = true;
                        break;
                    // MV [--S],BA saves a register on the system stack, as PUSHU does on U -
                    // after the first instruction (code running into the entry starts so too).
                    // MV [--S],BA は退避（PUSHU と同じ）で、値を使うわけではない（最初の命令は除く）。
                    case "MV" or "MVW" or "MVP"
                        when k > 0 && ops.Length == 2 && ops[0] == "[--S]" && IsReg(ops[1]):
                        break;
                    case "MV" or "MVW" or "MVP" or "MVL" or "MVLD": {
                            if (ops.Length > 1 && ops[1].Contains("BP+") && !bp)
                                return m + " reads " + ops[1];
                            var reads = addr.ToList();
                            if (ops.Length > 1 && IsReg(ops[1]))
                                reads.Add(ops[1]);
                            if (m is "MVL" or "MVLD")
                                reads.Add("I");
                            if ((miss = Need(reads)) != "")
                                return m + " reads " + miss;
                            if (IsReg(ops[0]))
                                Write(ops[0]);
                            if (m is "MVL" or "MVLD")
                                Write("I");
                            // BP is internal RAM ECh: once set, (BP+n) is a known place.
                            if (ops[0] == "($EC)")
                                bp = true;
                            break;
                        }
                    case "EX":
                        if ((miss = Need(regs.Concat(addr))) != "")
                            return "EX reads " + miss;
                        break;
                    case "ADD" or "SUB" or "AND" or "OR" or "XOR" or "ADC" or "SBC"
                        or "CMP" or "TEST" or "CMPW" or "CMPP"
                        or "INC" or "DEC" or "SHL" or "SHR" or "ROL" or "ROR" or "SWAP" or "PMDF":
                        if ((miss = Need(regs.Concat(addr))) != "")
                            return m + " reads " + miss;
                        if (!bp && ops.FirstOrDefault(op => op.Contains("BP+")) is string where)
                            return m + " reads " + where;
                        if (m is "ADC" or "SBC" && !flags)
                            return m + " reads C";
                        if (m is not ("CMP" or "TEST" or "CMPW" or "CMPP") && ops.Length > 0 && IsReg(ops[0]))
                            Write(ops[0]);
                        flags = true;
                        break;
                    case "ADCL" or "SBCL" or "DADL" or "DSBL" or "DSLL" or "DSRL":
                        if (!set.Contains("IL"))
                            return m + " reads I";
                        flags = true;
                        break;
                    case "WAIT":
                        if (!set.Contains("IL"))
                            return "WAIT reads I";
                        break;
                    case "RC" or "SC":
                        flags = true;
                        break;
                    case "JRZ" or "JRNZ" or "JRC" or "JRNC" or "JPZ" or "JPNZ" or "JPC" or "JPNC":
                        return flags ? "" : m + " reads flags";
                    case "JP" or "JR" or "JPF" or "CALL" or "CALLF"
                        when l.BranchTarget is int t && t - origin >= 0 && t - origin < n:
                        s = t - origin;
                        continue;
                    case "JP" or "JR" or "JPF" or "CALL" or "CALLF" or "RET" or "RETF" or "RETI":
                        return "";
                    // Code is not entered on a NOP; zeros before code are. NOP から始まる入口はない（コードの前を 0 で埋めた所）。
                    case "NOP" when k == 0:
                        return "NOP at entry";
                    case "NOP" or "TCL":
                        break;
                    // A clock waits for the next tick with HALT: nothing more to check. Not as
                    // the first instruction (DEh in data). 時計のプログラムは HALT で次の割り込みを待つ（最初の命令は除く）。
                    case "HALT" when k > 0:
                        return "";
                    default:
                        return m + " at entry";
                }
                s += l.Bytes.Length;
            }
            return "";
        }

        // Whether the routine at t takes its return address off the system stack in its
        // first few instructions (MV I,[S++] or POPS before any push to S), in a straight
        // line; calls on the way come back and leave S as it was.
        // t のルーチンが初めの数命令で戻り番地を S から取るか（途中の CALL は、戻ると S が元に戻っているので、その次の命令も見る）。
        /// <summary>CALL の先のルーチンが、戻り番地をスタックから取る（CALL の後ろを読む）か。</summary>
        /// <param name="t">ルーチンのブロックの中の位置。</param>
        /// <returns>初めの 8 命令までに POPS か MV …,[S++] があれば true。その前に、S へ積む命令か、直線上で先へ進まない命令があれば false。</returns>
        bool TakesReturn(int t) {
            for (int k = 0, s = t; k < 8 && s < n && lines[s] is { } l; k++, s += l.Bytes.Length) {
                bool popsReturn = l.Mnemonic == "POPS"
                    || l.Mnemonic is "MV" or "MVW" or "MVP" && l.Operands.Length == 2 && l.Operands[1] == "[S++]";
                if (popsReturn)
                    return true;
                if (l.Mnemonic == "PUSHS" || l.Operands.Contains("[--S]") || !GoesOn(l))
                    return false;
            }
            return false;
        }

        // Whether a skips b: an immediate load or compare whose operand bytes are whole
        // instructions, b one of them (MV IL,48h then 0A 09 47: MV BA,4709h jumps over
        // MV IL,47h), a trick to have two ways in that share the rest.
        // a の即値のバイトがそのまま命令の並びになっていて、b がその1つ（0A で次の MV IL,47h を飛ばす）なら、重なってもよい。
        /// <summary>命令 a の即値の中に命令 b が隠れている（重なってもよい）か。</summary>
        /// <param name="a">即値を持つ命令の位置。</param>
        /// <param name="b">a の中に重なる命令の位置。</param>
        /// <returns>
        /// a がレジスタだけを変える、2つ目のオペランドが即値の命令（PRE なし）で、先頭の1バイトの後ろがちょうど a の終わりまで命令の並びになり、
        /// b がその1つなら true。
        /// </returns>
        bool Skips(int a, int b) {
            int end = a + at[a].Len;
            if (b <= a || b >= end || Sc62015Decoder.IsPrefix(data[a]))
                return false;
            if (lines[a] is not { } l || l.Operands.Length != 2 || !l.Operands[1].StartsWith('$') || !RegisterOnly(l))
                return false;
            bool seen = false;
            int p = a + 1;
            while (p < end && !at[p].Bad) {
                seen |= p == b;
                p += at[p].Len;
            }
            return seen && p == end;
        }

        // Whether the next few instructions from s, in a straight line, push reg back -
        // not at once (POPU r, PUSHU r does nothing: a data byte running into code).
        // 取り出したすぐ次の命令で積み直す組（何もしないのと同じ）は、コードの前のデータとみなす。
        /// <summary>取り出したレジスタを、少し先で積み直すか（BASIC が積んだ値を見ているだけか）。</summary>
        /// <param name="s">POPU・POPS の次の命令の位置。</param>
        /// <param name="push">積み直す命令（PUSHU か PUSHS）。</param>
        /// <param name="reg">取り出したレジスタ（X・Y・BA・A・I のときだけ見る）。</param>
        /// <returns>
        /// 12 命令までの直線上で、2つ目以降の命令が <paramref name="push"/> <paramref name="reg"/> なら true。
        /// すぐ次の命令がそれのとき、先へ進まない命令か POPU・POPS が先に来るとき、見つからないときは false。
        /// </returns>
        bool PushedBack(int s, string push, string reg) {
            if (reg is not ("X" or "Y" or "BA" or "A" or "I"))
                return false;
            for (int k = 0; k < 12 && s < n && lines[s] is { } l; k++, s += l.Bytes.Length) {
                if (l.Mnemonic == push && l.Operands.Length > 0 && l.Operands[0] == reg)
                    return k > 0;
                if (!GoesOn(l) || l.Mnemonic is "POPU" or "POPS")
                    return false;
            }
            return false;
        }
        // Whether the next instruction in a straight line is still run after l: so after
        // a CALL (it comes back) or a conditional branch (not taken), not after JP or RET.
        // l のあと直線上の次の命令も実行されるか（CALL と条件分岐のあとは実行され、JP や RET のあとは実行されない）。
        /// <summary>命令 l のあと、直線上の次の命令も実行されるか。</summary>
        /// <param name="l">逆アセンブルした行。</param>
        /// <returns>JP・JPF・JR・RET・RETF・RETI・HALT・OFF・RESET でなければ true。</returns>
        static bool GoesOn(DecodedLine l) =>
            l.Mnemonic is not ("JP" or "JPF" or "JR" or "RET" or "RETF" or "RETI" or "HALT" or "OFF" or "RESET");

        // Sets registers and nothing else (no memory, no stack, no jump, no flags BASIC reads at RETF).
        /// <summary>レジスタだけを変える命令か（メモリ・スタック・分岐に触れない）。</summary>
        /// <param name="l">逆アセンブルした行。</param>
        /// <returns>
        /// NOP、または MV・算術・論理・シフト・EX などで、先のオペランドが A・B・IL・BA・I・X・Y、残りがそのレジスタか即値なら true。
        /// </returns>
        static bool RegisterOnly(DecodedLine l) {
            static bool Reg(string r) => r is "A" or "B" or "IL" or "BA" or "I" or "X" or "Y";
            if (l.Mnemonic == "NOP")
                return true;
            if (l.Mnemonic is not ("MV" or "MVW" or "MVP" or "ADD" or "SUB" or "AND" or "OR" or "XOR"
                or "CMP" or "TEST" or "INC" or "DEC" or "SHL" or "SHR" or "ROL" or "ROR" or "SWAP" or "EX"))
                return false;
            if (l.Operands.Length == 0 || !Reg(l.Operands[0]))
                return false;
            return l.Operands.Skip(1).All(o => Reg(o) || o.StartsWith('$'));
        }

        // Whether the bytes before o start as data the code reads at [address].
        /// <summary>入口 o の前（ブロックの先頭）が、コードが [番地] で読み書きするデータか。</summary>
        /// <param name="reach">入口から通った命令の位置。</param>
        /// <param name="o">入口のブロックの中の位置。</param>
        /// <returns>通った命令のどれかがブロックの先頭（位置 0）を読み書きし、o が 0 でなければ true。</returns>
        bool DataBefore(HashSet<int> reach, int o) => reach.Any(s => at[s].DataRef == 0) && o > 0;

        // Whether o follows right after a jump, a return or a stop (within its last five bytes).
        // o の直前（5 バイト以内）が JP・RET・停止の命令で終わっているか。
        /// <summary>位置 o が、ジャンプ・リターン・停止の命令の直後か。</summary>
        /// <param name="o">ブロックの中の位置。</param>
        /// <returns>o の 1〜5 バイト前から始まる読める命令が、ちょうど o の前で終わり、ジャンプ・止まる・RETF の種類なら true。</returns>
        bool AfterStop(int o) {
            for (int k = 1; k <= 5 && k <= o; k++) {
                var p = at[o - k];
                if (!p.Bad && p.Len == k && p.Kind is 1 or 4 or 5)
                    return true;
            }
            return false;
        }

        /// <summary>全部の位置を入口として追い、候補を順位付けして推定を返す。</summary>
        /// <remarks>
        /// 順位：RETF に届く、値を入れる前のものを読まない、重み、バイト数、ブロックの先頭、止まる命令の直後、位置の若い順。
        /// そのあと、ブロックの先頭がきれいな入口で、先頭から 1 位へ流れ込まなければ先頭を 1 位にする。
        /// 1 位が先頭でなければ、1 位から続くレジスタだけを変える命令（最大 6 つ）を越えた所がきれいな入口なら、そこを 1 位にする。
        /// </remarks>
        /// <returns>候補の番地（最大3つ）と確かさ。候補がなければ空と Low。</returns>
        internal Guess Run() {
            var ok = new List<Candidate>();
            // From the end back, so that what goes wrong further on is known when an earlier start reaches it.
            for (int o = n - 1; o >= 0; o--) {
                if (at[o].Bad)
                    continue;
                if (Trace(o, null, out bool hard) is { } c)
                    ok.Add(c);
                else if (hard)
                    knownBad[o] = true;
            }
            if (ok.Count == 0)
                return new([], Confidence.Low);
            // Again, through tables of routine addresses, for the starts that load one
            // (a dispatcher reaches its routines only so). Kept as it was if that goes wrong.
            // 番地の表を読む候補は、表の行き先も通してもう一度追う（だめなら元のまま）。
            var good = ok.Select(c => c.Offset).ToHashSet();
            {
                for (int i = 0; i < ok.Count; i++)
                    if (ok[i].Tables && Trace(ok[i].Offset, null, out _, good) is { } wider)
                        ok[i] = wider;
            }
            foreach (var c in ok)
                c.Garbage = Garbage(c.Offset);
            var ranked = ok
                .OrderByDescending(c => c.Retf)
                .ThenBy(c => c.Garbage.Length != 0)
                .ThenByDescending(c => Math.Round(c.Score, 6))
                .ThenByDescending(c => c.Bytes)
                .ThenByDescending(c => c.Offset == 0)
                .ThenByDescending(c => AfterStop(c.Offset))
                .ThenBy(c => c.Offset)
                .ToList();
            // The start of the block, when it is a clean way in (RETF, nothing unset read)
            // and does not run into the top one (data before code does): programs are
            // loaded to be CALLed at their first byte - an installer there and what it
            // installs further on (KNJSCRN, MAPPE, 5LINES), or a JP to the main part (PARO).
            // ブロックの先頭がきれいな入口で、上位の候補へそのまま流れ込む前置き（コードの前のデータ）でなければ、先頭を選ぶ
            // （先頭にインストーラや本体への JP があり、後ろに常駐部分や本体がある作りが多い）。
            var byOffset = ok.ToDictionary(c => c.Offset);
            if (ranked[0].Offset != 0 && byOffset.TryGetValue(0, out var first) && IsCleanEntry(first, MinStart)) {
                var reachFromStart = new HashSet<int>();
                Trace(0, reachFromStart, out _, good);
                if (!reachFromStart.Contains(ranked[0].Offset)) {
                    ranked.Remove(first);
                    ranked.Insert(0, first);
                }
            }
            // Registers set before the entry and never read - data reading as MV X,... and
            // running into the code: move past them while the code after reads nothing unset.
            // Not at the start of the block, where MV X,message then CALL is how programs begin.
            // レジスタだけを変える命令を越えるこの処理は、1 位がブロックの先頭なら行わない
            // （MV X,文字列 のあと CALL で始まるプログラムが多い）。
            if (ranked[0].Offset != 0) {
                var top = ranked[0];
                int p = top.Offset, steps = 0;
                Candidate? pick = null;
                while (steps < 6 && p < n && lines[p] is { } l && RegisterOnly(l)) {
                    p += l.Bytes.Length;
                    steps++;
                    if (byOffset.TryGetValue(p, out var c) && IsCleanEntry(c, top.Score - steps - 0.01))
                        pick = c;
                }
                if (pick is not null) {
                    ranked.Remove(pick);
                    ranked.Insert(0, pick);
                }
            }
            var best = ranked[0];
            var reach = new HashSet<int>();
            Trace(best.Offset, reach, out _, good);
            // A rival: another entry with code mostly of its own, nearly as big.
            double rival = 0;
            foreach (var c in ranked.Skip(1).Take(200)) {
                var r = new HashSet<int>();
                if (Trace(c.Offset, r, out _, good) is null)
                    continue;
                if (r.Count(reach.Contains) < r.Count / 2)
                    rival = Math.Max(rival, c.Score / Math.Max(best.Score, 1e-9));
            }
            bool before = best.Offset == 0 || DataBefore(reach, best.Offset);
            Confidence conf;
            if (!best.Retf || best.Garbage.Length != 0)
                conf = Confidence.Low;
            else if (rival < 0.3 && before)
                conf = Confidence.High;
            else if (rival < 0.6)
                conf = Confidence.Mid;
            else
                conf = Confidence.Low;
            return new(ranked.Take(3).Select(c => origin + c.Offset).ToList(), conf);
        }
        // A way in that reaches RETF, reads nothing unset and weighs at least minScore.
        // RETF に届き、値を入れる前のレジスタを読まず、重みが minScore 以上の入口か。
        /// <summary>候補が、RETF に届き、値を入れる前のものを読まず、重みが <paramref name="minScore"/> 以上の入口か。</summary>
        /// <param name="c">候補。</param>
        /// <param name="minScore">重みの下限。</param>
        /// <returns>きれいな入口なら true。</returns>
        static bool IsCleanEntry(Candidate c, double minScore) =>
            c.Retf && c.Garbage.Length == 0 && c.Score >= minScore;
    }
}
