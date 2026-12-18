// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>メモリの領域の種類（色分けと、書き換えできるかの判断に使う）。</summary>
/// <remarks>
/// <c>Unmapped</c>：何もつながっていない（内部エリアや未使用の CE も含む）。
/// <c>Ram</c>：内蔵 RAM とそのミラー、装着した RAM カード。デバッガで書き換えできる。
/// <c>Rom</c>：内蔵 ROM と、E650 系の拡張 ROM。
/// </remarks>
internal enum MemoryKind
{
    Unmapped, Ram, Rom
}

// What the bus has at an address, as the debugger colours and names it.
/// <summary>アドレスがどの領域か（ROM・内蔵 RAM・カード・未使用）を答える。</summary>
internal static class MemoryMap
{
    /// <summary>アドレスの領域の種類。</summary>
    /// <remarks>デバッガのメモリ表示の色分けと、書き換えてよいかの判断に使う。</remarks>
    /// <param name="core">カードの容量と機種を見る本体。</param>
    /// <param name="address">20 ビットのアドレス（00000h〜FFFFFh）。</param>
    /// <returns>
    /// C0000h 以上は <see cref="MemoryKind.Rom"/>、80000h 以上は <see cref="MemoryKind.Ram"/>、
    /// 40000h 以上はカードがあれば Ram、20000h 以上は E650 系なら Rom。ほかは <see cref="MemoryKind.Unmapped"/>。
    /// </returns>
    internal static MemoryKind Kind(Core core, int address) {
        if (address >= 0xc0000)
            return MemoryKind.Rom;
        if (address >= 0x80000)
            return MemoryKind.Ram;
        if (address >= 0x40000)
            return core.CardKB > 0 ? MemoryKind.Ram : MemoryKind.Unmapped;
        if (address >= 0x20000)
            return core.IsE650Family ? MemoryKind.Rom : MemoryKind.Unmapped;
        return MemoryKind.Unmapped;
    }
    /// <summary>アドレスの領域の名前（表示用）。</summary>
    /// <remarks>デバッガの状態表示と、書き換えできないときのメッセージに使う。表示中の言語で返す。</remarks>
    /// <param name="core">内蔵 RAM とカードの容量、機種を見る本体。</param>
    /// <param name="address">20 ビットのアドレス（00000h〜FFFFFh）。</param>
    /// <returns>領域の名前（「内蔵RAM 32KB」など、容量を含む）。</returns>
    internal static string Name(Core core, int address) {
        if (address >= 0xc0000)
            return L.T("内蔵ROM (CE2)", "Internal ROM (CE2)");
        if (address >= 0xc0000 - core.InternalKB * 1024)
            return L.T($"内蔵RAM {core.InternalKB}KB", $"Internal RAM {core.InternalKB}KB");
        if (address >= 0x80000)
            return L.T(
                $"内蔵RAM {core.InternalKB}KBのミラー",
                $"Mirror of internal RAM {core.InternalKB}KB");
        if (address >= 0x40000)
            return core.CardKB > 0
                ? L.T($"RAMカード {core.CardKB}KB とそのミラー", $"RAM card {core.CardKB}KB and its mirrors")
                : L.T("カードスロット (未装着)", "Card slot (empty)");
        if (address >= 0x20000)
            return core.IsE650Family
                ? L.T("拡張ROM (CE3)", "Extension ROM (CE3)")
                : L.T("CE3 (未使用)", "CE3 (unused)");
        if (address >= 0x10000)
            return L.T("CE6 (未使用)", "CE6 (unused)");
        if (address >= 0x2000 && address < 0x4000)
            return L.T(
                "LCDコントローラの窓 (表示に影響しない生の値)",
                "LCD controller window (raw bus, display unaffected)");
        return L.T("内部エリア", "Internal area");
    }
}
