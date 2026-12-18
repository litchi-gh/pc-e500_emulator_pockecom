// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>コントローラーの種類（XInput か、Windows のゲームコントローラー＝DirectInput 系か）。</summary>
/// <remarks>
/// <c>XInput</c>：Xbox の並びで名前の付いた操作を持つ（Linux ではゲームパッドのボタンを持つもの）。
/// <c>DirectInput</c>：ボタンを番号（Button1 など）で、軸を X・Y・Z・R・U・V で読む。
/// </remarks>
internal enum PadKind
{
    XInput, DirectInput
}

/// <summary>見つかったコントローラー1台。</summary>
/// <param name="Id">設定に残す名前（xinput:番号、joy:VID:PID）</param>
/// <param name="Name">表示する名前</param>
/// <param name="Kind">種類</param>
/// <param name="Index">XInput の番号（0〜3）か winmm のジョイスティック番号</param>
/// <param name="Buttons">ボタンの数（DirectInput 系）</param>
/// <param name="Pov">十字キー（POV）があるか</param>
/// <param name="Axes">軸（X・Y・Z・R・U・V の順の範囲。ない軸は null）</param>
internal sealed record PadDevice(
    string Id,
    string Name,
    PadKind Kind,
    int Index,
    int Buttons = 0,
    bool Pov = false,
    (int Min, int Max)?[]? Axes = null);

/// <summary>コントローラーの操作の名前と、状態の読み方のうち共通の部分（探す処理と読む処理は、システムごとの部分が行う）。</summary>
internal static partial class GamePad
{
    // ---- Control names: one set for both kinds where they mean the same thing.
    /// <summary>XInput のコントローラーの操作（表示の順）。</summary>
    internal static readonly string[] XInputControls = [
        "Up","Down","Left","Right","A","B","X","Y","LB","RB","LT","RT","Back","Start","LS","RS",
        "LStickUp","LStickDown","LStickLeft","LStickRight","RStickUp","RStickDown","RStickLeft","RStickRight"];
    /// <summary>軸の名前（番号の順）。</summary>
    static readonly string[] AxisNames = ["X", "Y", "Z", "R", "U", "V"];
    /// <summary>コントローラーにある操作（表示の順）。DirectInput 系は、十字キー・左スティック（X・Y 軸）・ほかの軸・ボタン。</summary>
    /// <param name="device">コントローラー（null なら XInput の並び）。</param>
    /// <returns>操作の名前の配列。XInput なら <see cref="XInputControls"/> そのもの（書き換えない）。</returns>
    internal static string[] Controls(PadDevice? device) {
        if (device is null || device.Kind == PadKind.XInput)
            return XInputControls;
        var list = new List<string>();
        if (device.Pov)
            list.AddRange(["Up", "Down", "Left", "Right"]);
        var axes = device.Axes ?? [];
        if (axes.Length > 1 && axes[0] is not null && axes[1] is not null)
            list.AddRange(["LStickUp", "LStickDown", "LStickLeft", "LStickRight"]);
        for (int i = 2; i < axes.Length; i++)
            if (axes[i] is not null)
                list.AddRange([$"Axis{AxisNames[i]}-", $"Axis{AxisNames[i]}+"]);
        for (int b = 1; b <= device.Buttons; b++)
            list.Add($"Button{b}");
        return list.ToArray();
    }
    /// <summary>操作の表示名。</summary>
    /// <param name="id">操作の名前（"Up"、"Button3"、"AxisZ-" など）。</param>
    /// <returns>表示中の言語の名前。知らない名前なら <paramref name="id"/> のまま。</returns>
    internal static string ControlName(string id) => id switch {
        "Up" => L.T("十字キー 上", "D-pad up"),
        "Down" => L.T("十字キー 下", "D-pad down"),
        "Left" => L.T("十字キー 左", "D-pad left"),
        "Right" => L.T("十字キー 右", "D-pad right"),
        "LStickUp" => L.T("左スティック 上", "Left stick up"),
        "LStickDown" => L.T("左スティック 下", "Left stick down"),
        "LStickLeft" => L.T("左スティック 左", "Left stick left"),
        "LStickRight" => L.T("左スティック 右", "Left stick right"),
        "RStickUp" => L.T("右スティック 上", "Right stick up"),
        "RStickDown" => L.T("右スティック 下", "Right stick down"),
        "RStickLeft" => L.T("右スティック 左", "Right stick left"),
        "RStickRight" => L.T("右スティック 右", "Right stick right"),
        "LB" => "LB",
        "RB" => "RB",
        "LT" => "LT",
        "RT" => "RT",
        "Back" => "Back (View)",
        "Start" => "Start (Menu)",
        "LS" => L.T("左スティック押し込み", "Left stick press"),
        "RS" => L.T("右スティック押し込み", "Right stick press"),
        _ when id.StartsWith("Button", StringComparison.Ordinal) => L.T("ボタン ", "Button ") + id[6..],
        // Z and R are drawn as the right stick, so they are named as its directions.
        "AxisR-" => L.T("右スティック 上（R軸）", "Right stick up (R axis)"),
        "AxisR+" => L.T("右スティック 下（R軸）", "Right stick down (R axis)"),
        "AxisZ-" => L.T("右スティック 左（Z軸）", "Right stick left (Z axis)"),
        "AxisZ+" => L.T("右スティック 右（Z軸）", "Right stick right (Z axis)"),
        _ when id.StartsWith("Axis", StringComparison.Ordinal) => L.T("軸 ", "Axis ") + id[4..],
        _ => id
    };

    /// <summary>スティックを倒したとみなす量（片側の半分）と、トリガーを引いたとみなす量。</summary>
    const int StickThreshold = 16384, TriggerThreshold = 100;
    /// <summary>設定のコントローラー（"" なら一覧の最初）を一覧から選ぶ。</summary>
    /// <param name="found"><see cref="Scan"/> で見つけた一覧。</param>
    /// <param name="id">設定に残した <see cref="PadDevice.Id"/>（"" なら最初のもの）。</param>
    /// <returns>選んだコントローラー。一覧が空か、その名前がなければ null。</returns>
    internal static PadDevice? Pick(List<PadDevice> found, string id) =>
        id.Length == 0 ? found.FirstOrDefault() : found.FirstOrDefault(d => d.Id == id);
    // The system's own part: XInput and winmm on Windows (WindowsPad.cs), the kernel's
    // joysticks on Linux (LinuxPad.cs).
    // システムごとの部分：Windows は XInput と winmm（WindowsPad.cs）、Linux はカーネルのジョイスティック（LinuxPad.cs）。
    /// <summary>今つながっているコントローラーの一覧（このシステムで読めるもの）。</summary>
    /// <remarks>時間がかかることがある（MainWindow と PadWindow は <c>Task.Run</c> で別のスレッドから呼ぶ）。</remarks>
    /// <returns>見つかったコントローラー（Windows・Linux 以外では空）。</returns>
    internal static List<PadDevice> Scan() =>
        OperatingSystem.IsWindows() ? ScanWindows()
        : OperatingSystem.IsLinux() ? ScanLinux()
        : [];
    /// <summary>押されている操作を読む。</summary>
    /// <param name="device">コントローラー</param>
    /// <param name="pressed">押されている操作を入れる（先に空にする）</param>
    /// <param name="axes">スティックとトリガーの量を入れる（要らなければ null）</param>
    /// <returns>読めたか（外されていれば false）</returns>
    /// <remarks>Windows・Linux 以外では、空にして <c>false</c> を返す。</remarks>
    internal static bool Read(PadDevice device, HashSet<string> pressed, PadAxes? axes = null) {
        if (OperatingSystem.IsWindows())
            return ReadWindows(device, pressed, axes);
        if (OperatingSystem.IsLinux())
            return ReadLinux(device, pressed, axes);
        pressed.Clear();
        axes?.Clear();
        return false;
    }

    /// <summary>番号で読むパッドの軸1つ（-1〜1）を、スティックの量と、半分より倒した向きの操作にする。</summary>
    /// <param name="index">軸の番号（X・Y・Z・R・U・V の順）</param>
    /// <param name="value">倒し具合（-1〜1）</param>
    /// <param name="pressed">半分（0.5）より倒していれば、その向きの操作を足す。X 軸は LStickLeft・LStickRight、Y 軸は LStickUp・LStickDown、ほかは Axis〇- と Axis〇+。</param>
    /// <param name="axes">番号 0〜3 の軸の量を LX・LY・RX・RY に入れる（null なら入れない）。</param>
    static void NumberedAxis(int index, double value, HashSet<string> pressed, PadAxes? axes) {
        // X and Y are the left stick; Z and R the right one on most pads.
        if (axes is not null)
            switch (index) {
                case 0:
                    axes.LX = (float)value;
                    break;
                case 1:
                    axes.LY = (float)value;
                    break;
                case 2:
                    axes.RX = (float)value;
                    break;
                case 3:
                    axes.RY = (float)value;
                    break;
            }
        string minus = index switch {
            0 => "LStickLeft",
            1 => "LStickUp",
            _ => $"Axis{AxisNames[index]}-"
        }, plus = index switch {
            0 => "LStickRight",
            1 => "LStickDown",
            _ => $"Axis{AxisNames[index]}+"
        };
        if (value <= -0.5)
            pressed.Add(minus);
        else if (value >= 0.5)
            pressed.Add(plus);
    }

    /// <summary>XInput の並びのスティックの量を、半分より倒した向きの操作にする。</summary>
    /// <param name="x">横の量（-32768〜32767、右が正）。</param>
    /// <param name="y">縦の量（-32768〜32767、上が正）。</param>
    /// <param name="name">操作の名前の先頭部分（"LStick" か "RStick"）。</param>
    /// <param name="pressed">倒した向きの操作（name + "Left" など）を足す。</param>
    static void Stick(short x, short y, string name, HashSet<string> pressed) {
        if (x <= -StickThreshold)
            pressed.Add(name + "Left");
        else if (x >= StickThreshold)
            pressed.Add(name + "Right");
        if (y >= StickThreshold)
            pressed.Add(name + "Up");
        else if (y <= -StickThreshold)
            pressed.Add(name + "Down");
    }
}

/// <summary>スティックの倒し具合（-1〜1、右・下が正）とトリガーの引き具合（0〜1）。</summary>
internal sealed class PadAxes
{
    /// <summary>左スティック（LX・LY）と右スティック（RX・RY）の倒し具合（-1〜1）、左右のトリガー（LT・RT）の引き具合（0〜1）。</summary>
    internal float LX, LY, RX, RY, LT, RT;
    /// <summary>すべてを 0 にする。</summary>
    internal void Clear() => LX = LY = RX = RY = LT = RT = 0;
    /// <summary>すべての値を写す。</summary>
    /// <param name="to">写し先。</param>
    internal void CopyTo(PadAxes to) {
        to.LX = LX;
        to.LY = LY;
        to.RX = RX;
        to.RY = RY;
        to.LT = LT;
        to.RT = RT;
    }
    /// <summary>ほぼ同じ値か（絵を描き直すかの判断に使う）。</summary>
    /// <param name="other">比べる相手。</param>
    /// <returns>差の絶対値の合計が 0.01 より小さければ <c>true</c>。</returns>
    internal bool Same(PadAxes other) =>
        Math.Abs(LX - other.LX) + Math.Abs(LY - other.LY)
        + Math.Abs(RX - other.RX) + Math.Abs(RY - other.RY)
        + Math.Abs(LT - other.LT) + Math.Abs(RT - other.RT) < 0.01f;
}
