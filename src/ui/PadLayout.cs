// SPDX-License-Identifier: GPL-2.0-or-later
using System.Drawing;
namespace PokeCom;

/// <summary>コントローラーの絵の部分と、その位置。</summary>
internal static class PadLayout
{
    // The drawing space: 400 wide, the middle of the pad at x=200 (PadPicture draws the body to match).
    /// <summary>絵を描く座標の広さ（これを枠に合わせて拡大・縮小する。本体の中央は x=200）。</summary>
    internal const float W = 400, H = 310;
    // Trigger and Bumper are the caps over the top corners: their areas are only where they are, for the
    // bounds; PadPicture draws them along the body's outline.
    /// <summary>部分の形（Trigger と Bumper は上の角にかぶさる肩ボタン。Area は場所の目安で、形は PadPicture が本体の輪郭に沿って描く）。</summary>
    internal enum Shape
    {
        Round, Arm, Stick, Trigger, Bumper, Hub
    }
    /// <summary>絵の部分1つ：形、場所、受け持つ操作（最初のものを押したときに知らせる）、文字、右側か、位置の名前（位置合わせ用）、下に添える名前。</summary>
    internal sealed record Part(
        Shape Shape,
        RectangleF Area,
        string[] Controls,
        string Label = "",
        bool Right = false,
        string Pos = "",
        string Caption = "");
    /// <summary>番号のボタンを置く位置（位置合わせで尋ねる順）。</summary>
    internal static readonly string[] Positions = ["Top", "Right", "Bottom", "Left", "LB", "RB", "LT", "RT", "Back", "Start", "LS", "RS", "Home"];
    /// <summary>位置の表示名（位置合わせの案内に使う）。</summary>
    internal static string PositionName(string pos) => pos switch {
        "Top" => L.T("右の4つの上", "the top of the four"),
        "Right" => L.T("右の4つの右", "the right of the four"),
        "Bottom" => L.T("右の4つの下", "the bottom of the four"),
        "Left" => L.T("右の4つの左", "the left of the four"),
        "LB" => L.T("左の肩（手前）", "left shoulder"),
        "RB" => L.T("右の肩（手前）", "right shoulder"),
        "LT" => L.T("左のトリガー（奥）", "left trigger"),
        "RT" => L.T("右のトリガー（奥）", "right trigger"),
        "Back" => L.T("中央の左", "middle left"),
        "Start" => L.T("中央の右", "middle right"),
        "LS" => L.T("左スティックの押し込み", "left stick press"),
        "RS" => L.T("右スティックの押し込み", "right stick press"),
        "Home" => L.T("中央の下", "middle bottom"),
        _ => pos
    };
    static RectangleF Circle(float x, float y, float r) => new(x - r, y - r, r * 2, r * 2);
    /// <summary>コントローラーの絵の部分を作る。</summary>
    /// <param name="device">コントローラー（null なら Xbox 系の並び）</param>
    /// <param name="layout">DirectInput のボタンの位置</param>
    /// <param name="learning">位置合わせ中か（すべての位置を描く）</param>
    internal static List<Part> Parts(PadDevice? device, Dictionary<string, int> layout, bool learning) {
        var parts = new List<Part>();
        bool isXInput = device is null || device.Kind == PadKind.XInput;
        int buttons = device?.Buttons ?? 0;
        string B(int b) => $"Button{b}";
        // The cross first (drawn whole), then an arm for each way (lit when pressed, and clicked).
        void Dpad(float cx, float cy) {
            const float reach = 27.5f, halfWidth = 9;
            const float arm = reach - halfWidth;
            parts.Add(new(Shape.Hub, new(cx - reach, cy - reach, reach * 2, reach * 2), []));
            parts.Add(new(Shape.Arm, new(cx - halfWidth, cy - reach, halfWidth * 2, arm), ["Up"]));
            parts.Add(new(Shape.Arm, new(cx - halfWidth, cy + halfWidth, halfWidth * 2, arm), ["Down"]));
            parts.Add(new(Shape.Arm, new(cx - reach, cy - halfWidth, arm, halfWidth * 2), ["Left"]));
            parts.Add(new(Shape.Arm, new(cx + halfWidth, cy - halfWidth, arm, halfWidth * 2), ["Right"]));
        }
        // Where each place is: the shoulder caps first, as the body is drawn over their lower edge.
        var places = new (string Pos, Shape Shape, RectangleF Area, bool Right)[]{
            ("LT",Shape.Trigger,new(60,24,82,22),false),("RT",Shape.Trigger,new(W-142,24,82,22),true),
            ("LB",Shape.Bumper,new(44,30,104,30),false),("RB",Shape.Bumper,new(W-148,30,104,30),true),
            ("Top",Shape.Round,Circle(297,81.5f,14),false),("Bottom",Shape.Round,Circle(297,131.5f,14),false),
            ("Left",Shape.Round,Circle(268,106.5f,14),false),("Right",Shape.Round,Circle(326,106.5f,14),false),
            ("Back",Shape.Round,Circle(154,79,9),false),("Start",Shape.Round,Circle(245.5f,79,9),false),("Home",Shape.Round,Circle(226,106,9),false)};
        if (isXInput) {
            var names = new Dictionary<string, string> {
                ["LT"] = "LT", ["RT"] = "RT", ["LB"] = "LB", ["RB"] = "RB",
                ["Top"] = "Y", ["Bottom"] = "A", ["Left"] = "X", ["Right"] = "B",
                ["Back"] = "Back", ["Start"] = "Start"
            };
            foreach (var (pos, shape, area, right) in places.Where(p => names.ContainsKey(p.Pos))) {
                string id = names[pos];
                parts.Add(pos switch {
                    "Back" => new(shape, area, [id], "−", right, pos, "Back"),
                    "Start" => new(shape, area, [id], "+", right, pos, "Start"),
                    _ => new(shape, area, [id], id, right, pos)
                });
            }
            parts.Add(new(
                Shape.Stick, Circle(98, 107, 29),
                ["LStickUp", "LStickDown", "LStickLeft", "LStickRight", "LS"], "L"));
            Dpad(143.5f, 158);
            parts.Add(new(
                Shape.Stick, Circle(247.5f, 158, 29),
                ["RStickUp", "RStickDown", "RStickLeft", "RStickRight", "RS"], "R", true));
            return parts;
        }
        // A number is drawn only where the pad has that button; while the places are
        // being learned, every place is drawn, a "?" where none is known yet.
        int At(string pos) => layout.TryGetValue(pos, out int n) && n >= 1 && n <= buttons ? n : 0;
        foreach (var (pos, shape, area, right) in places) {
            int n = At(pos);
            if (n > 0)
                parts.Add(new(shape, area, [B(n)], n.ToString(), right, pos));
            else if (learning)
                parts.Add(new(shape, area, [], "?", right, pos));
        }
        if (device!.Pov)
            Dpad(98, 107);
        var axes = device.Axes ?? [];
        int leftPress = At("LS"), rightPress = At("RS");
        string Press(int n, string none) => n > 0 ? n.ToString() : learning ? "?" : none;
        if (axes.Length > 1 && axes[0] is not null && axes[1] is not null) {
            string[] press = leftPress > 0 ? [B(leftPress)] : [];
            string[] controls = ["LStickUp", "LStickDown", "LStickLeft", "LStickRight", .. press];
            parts.Add(new(Shape.Stick, Circle(143.5f, 158, 29), controls, Press(leftPress, "L"), false, "LS"));
        }
        // Z and R are the right stick on most pads; one of them alone still moves the cap one way.
        bool hasZ = axes.Length > 2 && axes[2] is not null, hasR = axes.Length > 3 && axes[3] is not null;
        if (hasZ || hasR) {
            string[] tilt = [
                .. (hasR ? new[] { "AxisR-", "AxisR+" } : []),
                .. (hasZ ? new[] { "AxisZ-", "AxisZ+" } : [])];
            // Four tilt slots so the press is always fifth: an absent axis's slot is a name never pressed.
            while (tilt.Length < 4)
                tilt = [.. tilt, ""];
            string[] press = rightPress > 0 ? [B(rightPress)] : [];
            string[] controls = [.. tilt, .. press];
            parts.Add(new(Shape.Stick, Circle(247.5f, 158, 29), controls, Press(rightPress, "R"), true, "RS"));
        }
        // Buttons with no place go in a row under the pad, clear of the grips.
        var placed = Positions.Select(At).Where(n => n > 0).ToHashSet();
        var extra = Enumerable.Range(1, buttons).Where(b => !placed.Contains(b)).ToArray();
        for (int i = 0; i < extra.Length; i++) {
            float centreX = W / 2 + (i - (extra.Length - 1) / 2f) * 26;
            parts.Add(new(Shape.Round, Circle(centreX, 304, 11), [B(extra[i])], extra[i].ToString()));
        }
        return parts;
    }
}
