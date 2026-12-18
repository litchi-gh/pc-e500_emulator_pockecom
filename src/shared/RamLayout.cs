// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>メモリの区画の種類（色分けに使う）。</summary>
/// <remarks>
/// Header：スロットの見出し・ブロックの終わり・読めない所、Variables：変数（DATA）、Program：プログラム（TEXT）、
/// Block：そのほかの名前付きのブロック（FUNCKEY・AER など）、RamDisk：RAM ディスク（RAMFILE）、Free：空き・使っていない所、
/// Stack：U・S スタック、Work：作業域、MachineCode：機械語エリア、System：BFC00h からのシステムの番地。
/// </remarks>
internal enum RegionKind
{
    Header, Variables, Program, Block, RamDisk, Free, Stack, Work, MachineCode, System
}

/// <summary>メモリの区画1つ：先頭、終わり（含まない）、種類、名前。</summary>
/// <param name="Start">先頭の番地。</param>
/// <param name="End">終わりの次の番地。</param>
/// <param name="Kind">種類。</param>
/// <param name="Name">表示する名前（今の言語。名前付きのブロックはその名前）。</param>
internal sealed record Region(int Start, int End, RegionKind Kind, string Name)
{
    /// <summary>大きさ（バイト）。</summary>
    internal int Size => End - Start;
}

// How a RAM slot is laid out, read from the machine: the slot header, the chain
// of named blocks with the free space one of them holds, and for the internal
// RAM the work areas, stacks and machine-code area the pointer table at BFCDEh
// gives, up to the system's own bytes from BFC00h (Analysis/MEMORY.md §2-§4).
// RAM のスロットの並びを本体から読む：スロットの見出し、名前付きのブロックの並びと空き、内蔵 RAM ではさらに
// BFCDEh からのポインタ表が示す作業域・スタック・機械語エリアと、BFC00h からのシステムの番地。
/// <summary>RAM の区画の並びを読む。</summary>
internal static partial class RamLayout
{
    /// <summary>
    /// TableAt：作業域・スタック・機械語エリアの境目のポインタ表（3 バイトずつ）。TableCount：その数。SystemAt：システムの番地の始まり。
    /// </summary>
    const int TableAt = 0xbfcde, TableCount = 21, SystemAt = 0xbfc00;
    /// <summary>内蔵 RAM の上端の次の番地。</summary>
    const int InternalRamEnd = 0xc0000;
    /// <summary>下位から並んだ3バイトを数にする。</summary>
    /// <param name="bytes">3 バイト以上の並び（先頭の3バイトを読む）。</param>
    /// <returns>24 ビットの値。</returns>
    static int Le3(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;
    /// <summary>内蔵 RAM の並び（読めない所は「不明」の1区画にする）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>
    /// 番地の順の区画（大きさ 0 のものは除く）。ポインタ表が、ブロックの並びの後ろからシステムの前までの昇順になっていなければ、その間を「不明」の1区画にする。
    /// </returns>
    internal static List<Region> Internal(Core core) {
        int bottom = InternalRamEnd - core.InternalKB * 1024;
        var regions = new List<Region>();
        int chainEnd = Chain(core, bottom, SystemAt, regions);
        var table = core.Dump(TableAt, TableCount * 3);
        var pointers = Enumerable.Range(0, TableCount).Select(i => Le3(table.AsSpan(i * 3))).ToArray();
        bool ordered = pointers[0] >= chainEnd
            && pointers[^1] <= SystemAt
            && pointers.Zip(pointers.Skip(1)).All(x => x.First <= x.Second);
        if (!ordered) {
            regions.Add(new(chainEnd, SystemAt, RegionKind.Header, L.T("不明", "Unknown")));
        } else {
            if (pointers[0] > chainEnd)
                regions.Add(new(chainEnd, pointers[0], RegionKind.Header, L.T("ブロックの終わり", "End of blocks")));
            for (int i = 0; i < TableCount - 1; i++) {
                if (pointers[i + 1] <= pointers[i])
                    continue;
                var (kind, name) = i switch {
                    0 => (RegionKind.Stack, L.T("U スタック", "U stack")),
                    1 => (RegionKind.Stack, L.T("S スタック", "S stack")),
                    16 => (RegionKind.Work, L.T("BASIC 作業域", "BASIC work")),
                    19 => (RegionKind.Work, L.T("IOCS 作業域", "IOCS work")),
                    _ => (RegionKind.Work, L.T("作業域", "Work area"))
                };
                regions.Add(new(pointers[i], pointers[i + 1], kind, name));
            }
            regions.Add(new(pointers[^1], SystemAt, RegionKind.MachineCode, L.T("機械語エリア", "Machine code")));
        }
        regions.Add(new(SystemAt, InternalRamEnd, RegionKind.System, L.T("システム", "System")));
        // Empty ones (the machine-code area before any is taken) are not drawn at all.
        return regions.Where(r => r.Size > 0).ToList();
    }
    /// <summary>RAM カードの並び（初期化されていなければ1区画）。</summary>
    /// <param name="core">本体（カードがあること）。</param>
    /// <returns>
    /// 40000h からの区画。先頭が 10h 12h でなければ「未初期化」の1区画。ブロックの並びの後ろは「使っていない」区画。
    /// </returns>
    internal static List<Region> Card(Core core) {
        int bottom = 0x40000, top = bottom + core.CardKB * 1024;
        var regions = new List<Region>();
        var head = core.Dump(bottom, 2);
        if (head[0] != 0x10 || head[1] != 0x12) {
            regions.Add(new(bottom, top, RegionKind.Free, L.T("未初期化", "Not set up")));
            return regions;
        }
        int end = Chain(core, bottom, top, regions);
        if (end < top)
            regions.Add(new(end, top, RegionKind.Free, L.T("使っていない", "Unused")));
        return regions;
    }
    /// <summary>スロットの見出しとブロックの並びを regions に足し、並びの終わりを返す。</summary>
    /// <param name="core">本体。</param>
    /// <param name="bottom">スロットの下端の番地（見出しは +18h まで）。</param>
    /// <param name="limit">ブロックが越えてはいけない番地。</param>
    /// <param name="regions">区画を足す先。ブロックの使っている部分と、空き（あれば）を足す。</param>
    /// <returns>読めた最後のブロックの終わりの次の番地（FBh で始まらない所か大きさが合わない所、または 64 個で止める）。</returns>
    static int Chain(Core core, int bottom, int limit, List<Region> regions) {
        regions.Add(new(bottom, bottom + 0x18, RegionKind.Header, L.T("スロットの見出し", "Slot header")));
        int at = bottom + 0x18;
        for (int n = 0; n < 64 && at < limit - 0x22; n++) {
            var header = core.Dump(at, 0x1c);
            if (header[0] != 0xfb)
                break;
            int size = Le3(header.AsSpan(0x11)), used = Le3(header.AsSpan(0x16));
            if (size < used || used < 0x1c || at + size > limit)
                break;
            string name = System.Text.Encoding.ASCII.GetString(header, 1, 8).TrimEnd();
            var (kind, shown) = name switch {
                "DATA" => (RegionKind.Variables, L.T("変数", "Variables")),
                "TEXT" => (RegionKind.Program, L.T("プログラム", "Program")),
                "RAMFILE" => (RegionKind.RamDisk, L.T("RAM ディスク", "RAM disk")),
                "FUNCKEY" => (RegionKind.Block, L.T("PF キー", "PF keys")),
                _ => (RegionKind.Block, name)
            };
            regions.Add(new(at, at + used, kind, shown));
            if (size > used)
                regions.Add(new(at + used, at + size, RegionKind.Free, L.T("空き", "Free")));
            at += size;
        }
        return at;
    }
    // The ROM's reservation moves everything from the top of the free space up
    // to the machine-code area down by the change, and the free space shrinks:
    // what the map will look like once a new size is applied.
    /// <summary>機械語エリアを size にしたあとの並び（空きの上から機械語エリアまでが下へずれる）。</summary>
    /// <param name="regions">今の並び（<see cref="Internal"/> の結果）。変えずに新しい一覧を返す。</param>
    /// <param name="size">新しい機械語エリアの大きさ（バイト）。</param>
    /// <returns>ずらしたあとの並び（大きさ 0 の区画は除く）。機械語エリアか空きがなければ <paramref name="regions"/>（機械語エリアがなかったときは大きさ 0 のものを加えた写し）。</returns>
    internal static List<Region> WithMachineCode(List<Region> regions, int size) {
        // None taken yet: an empty one just below the system bytes, to grow from.
        bool noMachineCode = regions.All(r => r.Kind != RegionKind.MachineCode);
        if (noMachineCode && regions.FindIndex(r => r.Kind == RegionKind.System) is int systemIndex and >= 0) {
            regions = [.. regions];
            int systemStart = regions[systemIndex].Start;
            var empty = new Region(systemStart, systemStart, RegionKind.MachineCode, L.T("機械語エリア", "Machine code"));
            regions.Insert(systemIndex, empty);
        }
        var machineCode = regions.FirstOrDefault(r => r.Kind == RegionKind.MachineCode);
        var largestFree = regions.Where(r => r.Kind == RegionKind.Free).OrderByDescending(r => r.Size).FirstOrDefault();
        if (machineCode is null || largestFree is null)
            return regions;
        Region free = largestFree;
        int delta = size - machineCode.Size;
        // 区画 r を、機械語エリアの大きさの変化 delta だけずらす（一番大きい空きは終わりを、機械語エリアは先頭を、
        // その間のシステム以外の区画は全体を下げる）。
        Region Moved(Region r) {
            if (r == free)
                return r with {
                    End = r.End - delta
                };
            if (r.Kind == RegionKind.MachineCode)
                return r with {
                    Start = r.Start - delta
                };
            if (r.Start >= free.End && r.Kind != RegionKind.System)
                return r with {
                    Start = r.Start - delta,
                    End = r.End - delta
                };
            return r;
        }
        return regions.Select(Moved).Where(r => r.Size > 0).ToList();
    }
    /// <summary>区画の種類の名前（凡例に使う）。</summary>
    /// <param name="kind">区画の種類。</param>
    /// <returns>今の言語の名前（Header は「見出しなど」）。</returns>
    internal static string KindName(RegionKind kind) => kind switch {
        RegionKind.Program => L.T("プログラム", "Program"),
        RegionKind.Variables => L.T("変数", "Variables"),
        RegionKind.Block => L.T("PFキー・AER など", "PF keys, AER..."),
        RegionKind.RamDisk => L.T("RAM ディスク", "RAM disk"),
        RegionKind.Free => L.T("空き", "Free"),
        RegionKind.Stack => L.T("スタック", "Stacks"),
        RegionKind.Work => L.T("作業域", "Work areas"),
        RegionKind.MachineCode => L.T("機械語エリア", "Machine code"),
        RegionKind.System => L.T("システム", "System"),
        _ => L.T("見出しなど", "Headers")
    };
    /// <summary>大きさを読みやすい文字列にする（1KB 以上は KB、小数1桁まで）。</summary>
    /// <param name="n">大きさ（バイト）。</param>
    /// <returns>例：<c>512B</c>、<c>32KB</c>、<c>1.5KB</c>。</returns>
    internal static string Size(int n) {
        if (n < 1024)
            return $"{n}B";
        return n % 1024 == 0 ? $"{n / 1024}KB" : $"{n / 1024.0:0.0}KB";
    }
}
