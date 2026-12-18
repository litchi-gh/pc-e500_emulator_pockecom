// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
namespace PokeCom;

// RamLayout の続き（src/shared/RamLayout.cs）：区画の色と、帯に並べるときの幅。
internal static partial class RamLayout
{
    /// <summary>区画の種類の色。</summary>
    /// <remarks>メモリ表示の帯と凡例が使う。</remarks>
    /// <param name="kind">区画の種類。</param>
    /// <param name="dark">暗い外観なら <c>true</c>（暗い地で見やすい明るめの色を返す）。</param>
    /// <returns>その種類の色。</returns>
    internal static Color Color(RegionKind kind, bool dark) => kind switch {
        RegionKind.Program => dark ? Rgb(76, 160, 255) : Rgb(0, 103, 192),
        RegionKind.Variables => dark ? Rgb(56, 196, 186) : Rgb(0, 153, 143),
        RegionKind.Block => dark ? Rgb(150, 150, 200) : Rgb(110, 110, 160),
        RegionKind.RamDisk => dark ? Rgb(120, 200, 110) : Rgb(70, 150, 60),
        RegionKind.Free => dark ? Rgb(58, 58, 58) : Rgb(232, 232, 232),
        RegionKind.Stack => dark ? Rgb(190, 150, 240) : Rgb(135, 100, 184),
        RegionKind.Work => dark ? Rgb(160, 130, 210) : Rgb(160, 130, 200),
        RegionKind.MachineCode => dark ? Rgb(255, 150, 60) : Rgb(230, 110, 10),
        RegionKind.System => dark ? Rgb(110, 110, 110) : Rgb(120, 120, 120),
        _ => dark ? Rgb(90, 90, 90) : Rgb(180, 180, 180)
    };
    /// <summary>赤・緑・青（0〜255）から色を作る。</summary>
    /// <param name="r">赤（0〜255）。</param>
    /// <param name="g">緑（0〜255）。</param>
    /// <param name="b">青（0〜255）。</param>
    /// <returns>不透明の色。</returns>
    static Color Rgb(int r, int g, int b) => System.Drawing.Color.FromArgb(r, g, b);
    // Widths: each region gets its share of the bar, but none less than a few
    // pixels; what the small ones are given comes out of the large ones.
    /// <summary>区画ごとの幅（大きさの割合で分け、細いものは下限まで広げ、その分を大きいものから引く）。</summary>
    /// <remarks>メモリ表示の帯を描くときに呼ぶ。下限に広げる区画の見直しは最大4回。</remarks>
    /// <param name="regions">並べる区画（左から順）。</param>
    /// <param name="total">帯の全体の幅（ピクセル）。</param>
    /// <param name="min">1つの区画の最小の幅（ピクセル）。</param>
    /// <returns>区画ごとの幅（ピクセル、<paramref name="regions"/> と同じ順）。合計は <paramref name="total"/>（すべてが下限になるほど区画が多いときは、それより大きくなる）。区画がなければ空の配列。</returns>
    internal static int[] Widths(IReadOnlyList<Region> regions, int total, int min) {
        int n = regions.Count;
        if (n == 0)
            return [];
        var widths = new double[n];
        var small = new bool[n];
        for (int pass = 0; pass < 4; pass++) {
            double bigSize = regions.Where((r, i) => !small[i]).Sum(r => (double)r.Size);
            double bigWidth = total - small.Count(s => s) * min;
            bool changed = false;
            for (int i = 0; i < n; i++) {
                if (small[i]) {
                    widths[i] = min;
                    continue;
                }
                widths[i] = bigSize > 0 ? bigWidth * regions[i].Size / bigSize : 0;
                if (widths[i] < min) {
                    small[i] = true;
                    changed = true;
                }
            }
            if (!changed)
                break;
        }
        // Round the running edge, not each width, so the bar adds up to total.
        // 幅ごとではなく累計の端を丸め、合計が total になるようにする。
        var result = new int[n];
        double edgeSoFar = 0;
        int prevEdge = 0;
        for (int i = 0; i < n; i++) {
            edgeSoFar += widths[i];
            int edge = (int)Math.Round(edgeSoFar);
            result[i] = edge - prevEdge;
            prevEdge = edge;
        }
        return result;
    }
}
