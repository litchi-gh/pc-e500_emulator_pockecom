// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// The machine-code area is the user's part of RAM below the system, from the
// address kept at BFD1Ah up to BFBFFh; empty after a reset (BFD1Ah = BFC00h).
// The ROM sizes it with IOCS device 8 command 42h, which the public entry
// FFFD8h runs for BASIC with the pointer's address at BFE03h and the size at
// BFE06h, moving the work areas and stacks below it, and then goes to the main
// menu (Analysis/ASSEMBLER_MANUAL.md section 3.2). The size given is the size
// the area ends up (asked twice for 1000h, it stays 1000h; 0 gives it back), and
// the BASIC program and variables stay.
// 機械語エリアは BFD1Ah に入っている番地から BFBFFh まで（リセット直後は BFC00h で大きさ 0）。大きさは ROM の IOCS
// （装置 8、命令 42h）で決める。公開入口 FFFD8h は、BFE03h に置いたポインタの番地と BFE06h に置いた大きさでこの IOCS を実行し、
// 作業域とスタックを下へずらしてメインメニューへ戻る。指定するのは確保後の大きさ（1000h を2回指定しても 1000h のまま、
// 0 なら確保した分を返す）。BASIC のプログラムと変数は残る。
/// <summary>機械語エリアの大きさを読む・決める。</summary>
internal static class MachineCodeArea
{
    /// <summary>Pointer：機械語エリアの先頭の番地（3 バイト）が入っている所。Top：機械語エリアの終わりの次（システムの番地の始まり）。</summary>
    const int Pointer = 0xbfd1a, Top = 0xbfc00;
    /// <summary>ROM の確保の処理に渡す、ポインタの番地（3バイト）と大きさ（3バイト）を置く所。</summary>
    const int RequestAt = 0xbfe03;
    /// <summary>機械語エリアの大きさを決める ROM の公開入口。</summary>
    const int ResizeEntry = 0xfffd8;
    /// <summary>今の機械語エリア（大きさが分からなければ null。RAM が初期化されていないときなど）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>先頭の番地と大きさ（バイト。BFC00h までの長さ）。BFD1Ah の番地が内蔵 RAM の下端〜BFC00h の外なら null。</returns>
    internal static (int Start, int Size)? Read(Core core) {
        var pointer = core.Dump(Pointer, 3);
        int start = pointer[0] | pointer[1] << 8 | pointer[2] << 16;
        int bottom = 0xc0000 - core.InternalKB * 1024;
        if (start < bottom || start > Top)
            return null;
        return (start, Top - start);
    }
    // Room is left for the BASIC program and variables to work in: the ROM stops a
    // request it cannot meet, but one that leaves nothing would stop BASIC instead.
    /// <summary>
    /// 機械語エリアにできるいちばん大きい値（今の大きさと空きの合計から BASIC の分の 200h を引き、100h 単位に切り捨てる）。
    /// </summary>
    /// <param name="current">今の機械語エリアの大きさ（バイト）。</param>
    /// <param name="free">BASIC の区画の並びの空き（バイト。<see cref="BasicImage.FreeBytes"/>）。</param>
    /// <returns>大きさ（バイト）。今の大きさより小さくはしない。</returns>
    internal static int Largest(int current, int free) => Math.Max(current, (current + free - 0x200) / 0x100 * 0x100);
    // POKE and CALL in decimal: every character of it is on the machine's keys.
    /// <summary>機械語エリアを size バイトにする BASIC の命令（ROM の確保の処理を呼ぶ）。</summary>
    /// <remarks>使い方：BASIC のプロンプトで打ち込む。実行すると ROM がメインメニューへ戻る。</remarks>
    /// <param name="size">確保後の機械語エリアの大きさ（バイト。0 なら確保した分を返す）。</param>
    /// <returns><c>POKE 785923,26,253,11,…:CALL 1048536</c> の形の1行（数はすべて 10 進）。</returns>
    internal static string Command(int size) {
        string pointerBytes = $"{Pointer & 0xff},{(Pointer >> 8) & 0xff},{Pointer >> 16}";
        string sizeBytes = $"{size & 0xff},{(size >> 8) & 0xff},{size >> 16}";
        return $"POKE {RequestAt},{pointerBytes},{sizeBytes}:CALL {ResizeEntry}";
    }
}
