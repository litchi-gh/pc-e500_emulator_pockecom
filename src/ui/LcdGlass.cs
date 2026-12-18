// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;

namespace PokeCom;

/// <summary>LCD のガラスの色と表示シンボル（描き方は各プログラムが持つ）。</summary>
internal static class LcdGlass
{
    /// <summary>コントラストの既定値（0〜100。今までの表示と同じ濃さ）。</summary>
    internal const int DefaultContrast = 50;
    // Glass is the bare LCD green, for legends cut out of a segment.
    /// <summary>コントラスト 50 のときの点灯した所の色（<see cref="Colors"/> がここから濃淡を作る）。</summary>
    internal static readonly Color Ink = Color.FromArgb(48, 74, 60);
    /// <summary>消えた表示シンボルの、コントラスト 50 のときの色。</summary>
    internal static readonly Color Ghost = Color.FromArgb(138, 167, 132);
    /// <summary>ガラスの地の緑（BATT のように、塗った形の中に抜いて書く文字の色）。</summary>
    internal static readonly Color Glass = Color.FromArgb(175, 201, 158);
    /// <summary>表示シンボルの上下の段の中心（ドットの行、LCD の上端から上向きが負）と、大文字の高さ（ドット）。</summary>
    internal const float UpperRow = -7.0f, LowerRow = -2.1f, CapDots = 2.35f;
    /// <summary>表示シンボルの一覧：名前、左右の端（ドットの列）、段、点灯ビットの値とマスク、前のシンボルに続くか。</summary>
    /// <remarks>
    /// PocketView が表示シンボルを描くときに呼ぶ。<c>(Value &amp; Mask) != 0</c> なら点灯。
    /// <c>Joined</c> が <c>true</c> のシンボル（DEG の G と RAD）は、前のシンボルの描いた位置からの差で置く。
    /// BATT はここに含まない（描く側が別に描く）。
    /// </remarks>
    /// <param name="s0">表示シンボルのバイト 0（コアの e500_symbols の 0 番。BUSY・DBL・RUN・PRO）。</param>
    /// <param name="s4">表示シンボルのバイト 4（HYP・2ndF・CAPS・カナ・小文字）。</param>
    /// <param name="s5">表示シンボルのバイト 5（DE・G・RAD・PRINT・E）。</param>
    /// <returns>描く順の表示シンボルの配列（毎回新しく作る）。</returns>
    internal static (string Name, float From, float To, float Row, int Value, int Mask, bool Joined)[] Legends(
        int s0, int s4, int s5) => [
        ("BUSY",4.2f,17.4f,LowerRow,s0,1,false),("DBL",24.3f,33.9f,LowerRow,s0,8,false),
        ("RUN",39.3f,49.2f,LowerRow,s0,2,false),("PRO",54.3f,64.5f,LowerRow,s0,4,false),
        ("DE",114.2f,120.6f,UpperRow,s5,16,false),("G",121.2f,124.8f,UpperRow,s5,8,true),("RAD",125.7f,135.3f,UpperRow,s5,4,true),
        ("HYP",140.7f,150.6f,UpperRow,s4,4,false),("2ndF",119.4f,131.4f,LowerRow,s4,16,false),("CAPS",136.5f,150.3f,LowerRow,s4,8,false),
        ("PRINT",186f,201.3f,UpperRow,s5,1,false),
        ("カナ",181.2f,188.7f,LowerRow,s4,2,false),("小文字",192.3f,205.8f,LowerRow,s4,1,false),("E",208.2f,211.8f,LowerRow,s5,2,false)
    ];
    // The bare glass the ink fades into at the lowest contrast, and the black
    // it all turns at the highest.
    /// <summary>コントラストを下げたとき消えた表示シンボルが溶け込むガラスの色と、上げきったときの黒。</summary>
    static readonly Color Bare = Color.FromArgb(172, 199, 154), Darkest = Color.FromArgb(6, 9, 6);
    // One knob for the whole glass, as on the real unit: what is on, the dots
    // that are off and the legends that are off all darken and fade together.
    // Below 50 the off legends fade into the glass, gone by 10; from 60 the
    // dots and legends that are off darken towards what is on, until at 100
    // the whole glass is black.
    // 実機と同じく、1つのつまみでガラス全体の濃さが変わる。点灯した所、消えたドット、消えた表示シンボルが一緒に動く。
    // 50 より下では消えた表示シンボルが薄くなり、10 で見えなくなる。60 より上では消えたドットとシンボルが
    // 点灯した色に近づき、100 でガラス全体が黒くなる。
    /// <summary>コントラストに応じた、点灯した所の色、消えたドットの色（透明度つき）、消えた表示シンボルの色。</summary>
    /// <param name="contrast">コントラスト（0〜100、既定は <see cref="DefaultContrast"/>）。</param>
    /// <param name="showDotLines">
    /// 消えたドットもうっすら見せるか（実機らしい LCD のとき <c>true</c>）。
    /// <c>false</c> なら、コントラストが 60 以下のときに、消えたドットを透明にする。
    /// </param>
    /// <returns>
    /// <c>Lit</c>：点灯した所の色。<c>Unlit</c>：消えたドットの色（<c>Lit</c> と同じ色に透明度をつけたもの）。
    /// <c>Off</c>：消えた表示シンボルの色。
    /// </returns>
    internal static (Color Lit, Color Unlit, Color Off) Colors(int contrast, bool showDotLines) {
        // from と to を t（0〜1）の割合で混ぜる。
        static Color Mix(Color from, Color to, float t) => Color.FromArgb(
            (int)MathF.Round(from.R + (to.R - from.R) * t),
            (int)MathF.Round(from.G + (to.G - from.G) * t),
            (int)MathF.Round(from.B + (to.B - from.B) * t));
        float strength = contrast / (float)DefaultContrast;
        Color lit = strength <= 1 ? Mix(Bare, Ink, 0.25f + 0.75f * strength) : Mix(Ink, Darkest, strength - 1);
        float over = Math.Clamp((contrast - 60) / 40f, 0, 1);
        over *= over;
        // The real display shows the dots that are off faintly always, as the glass does.
        float unlit = (showDotLines ? 0.07f : 0) * (1 - over) + over;
        Color off = contrast <= DefaultContrast
            ? Mix(Bare, Ghost, Math.Clamp((contrast - 10) / 40f, 0, 1))
            : Mix(Ghost, lit, over);
        return (lit, Color.FromArgb((int)MathF.Round(unlit * 255), lit), off);
    }
}
