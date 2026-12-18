// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace PokeCom;

// Two of Windows' own ways in, so nothing has to be installed: XInput for the
// Xbox kind (and pads that copy it), and the joystick functions of winmm for
// every other game controller Windows knows (the DirectInput kind: PlayStation,
// Switch, the many generic USB pads). An XInput pad shows up in winmm as well;
// that copy is left out of the list, told by "IG_" in its HID device name.
/// <summary>コントローラーを探し、押されているボタン（操作の名前）を読む。</summary>
internal static partial class GamePad
{
    // ---- XInput
    /// <summary>XInput のコントローラーの状態（XINPUT_STATE と、その中の XINPUT_GAMEPAD を1つにしたもの）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct XInputState
    {
        /// <summary>状態が変わるたびに変わる番号。</summary>
        public uint Packet;
        /// <summary>押されているボタンのビット（<see cref="XButtons"/> の値）。</summary>
        public ushort Buttons;
        /// <summary>トリガーの引き具合（0〜255）。</summary>
        public byte LeftTrigger, RightTrigger;
        /// <summary>スティックの倒し具合（-32768〜32767、右・上が正）。</summary>
        public short LX, LY, RX, RY;
    }
    /// <summary>XInput のコントローラーの状態を読む（xinput1_4 の XInputGetState）。</summary>
    /// <param name="index">コントローラーの番号（0〜3）。</param>
    /// <param name="state">読んだ状態。</param>
    /// <returns>成功なら <c>0</c>。つながっていなければ ERROR_DEVICE_NOT_CONNECTED。</returns>
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int index, out XInputState state);
    /// <summary>XInput のボタンのビットと、その操作の名前。</summary>
    static readonly (ushort Bit, string Id)[] XButtons = [
        (0x0001,"Up"),(0x0002,"Down"),(0x0004,"Left"),(0x0008,"Right"),(0x0010,"Start"),(0x0020,"Back"),(0x0040,"LS"),(0x0080,"RS"),
        (0x0100,"LB"),(0x0200,"RB"),(0x1000,"A"),(0x2000,"B"),(0x4000,"X"),(0x8000,"Y")];

    // ---- winmm joystick
    /// <summary>ジョイスティックの位置とボタン（winmm の JOYINFOEX）。Size に構造体の大きさ、Flags に読むものを入れて渡す。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct JoyInfoEx
    {
        /// <summary>JOYINFOEX のメンバー（Windows の定義の順）。X〜V は軸の値、Buttons はボタンのビット、Pov は POV の角度（1/100 度）。</summary>
        public int Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2;
    }
    /// <summary>ジョイスティックの性能（winmm の JOYCAPSW）。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct JoyCaps
    {
        /// <summary>メーカーの番号（USB の VID）と製品の番号（PID）。</summary>
        public ushort Mid, Pid;
        /// <summary>winmm の付けた名前（多くは "Microsoft PC-joystick driver"）。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Pname;
        /// <summary>X・Y・Z 軸の範囲、ボタンの数、読み取りの周期の範囲。</summary>
        public int Xmin, Xmax, Ymin, Ymax, Zmin, Zmax, NumButtons, PeriodMin, PeriodMax;
        /// <summary>R・U・V 軸の範囲、備えている機能のビット（JOYCAPS_ の値）、軸とボタンの数。</summary>
        public int Rmin, Rmax, Umin, Umax, Vmin, Vmax, Caps, MaxAxes, NumAxes, MaxButtons;
        /// <summary>レジストリのキー名。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string RegKey;
        /// <summary>ドライバーの名前。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string OemVxD;
    }
    /// <summary>winmm が受け持つジョイスティックの数（つながっていない分も含む）。</summary>
    /// <returns>ジョイスティックの番号の数。</returns>
    [DllImport("winmm.dll")] static extern int joyGetNumDevs();
    /// <summary>ジョイスティックの位置とボタンを読む。</summary>
    /// <param name="id">ジョイスティックの番号。</param>
    /// <param name="info">読む内容（Size と Flags を入れて渡す）と、読んだ値。</param>
    /// <returns>成功なら <c>0</c>（JOYERR_NOERROR）。つながっていなければ <c>0</c> 以外。</returns>
    [DllImport("winmm.dll")] static extern int joyGetPosEx(int id, ref JoyInfoEx info);
    /// <summary>ジョイスティックの性能を読む。</summary>
    /// <param name="id">ジョイスティックの番号。</param>
    /// <param name="caps">読んだ性能。</param>
    /// <param name="size"><see cref="JoyCaps"/> の大きさ（バイト）。</param>
    /// <returns>成功なら <c>0</c>。</returns>
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "joyGetDevCapsW")]
    static extern int joyGetDevCaps(nint id, out JoyCaps caps, int size);
    /// <summary>ジョイスティックの構成が変わったことを winmm に知らせる（あとで差したものを見つけさせる）。</summary>
    /// <param name="flags">使わない（<c>0</c>）。</param>
    /// <returns>成功なら <c>0</c>。</returns>
    [DllImport("winmm.dll")] static extern int joyConfigChanged(int flags);
    /// <summary>JOYINFOEX の Flags：すべてを読む、POV を 1/100 度で読む。</summary>
    const int JOY_RETURNALL = 0xFF, JOY_RETURNPOVCTS = 0x200;
    /// <summary>JOYCAPS の Caps：Z・R・U・V 軸があるか。</summary>
    const int JOYCAPS_HASZ = 1, JOYCAPS_HASR = 2, JOYCAPS_HASU = 4, JOYCAPS_HASV = 8;
    /// <summary>JOYCAPS の Caps：POV（十字キー）があるか。</summary>
    const int JOYCAPS_HASPOV = 0x10;

    // ---- Raw Input, only to tell which HID devices are XInput ones
    /// <summary>Raw Input の機器1つ（RAWINPUTDEVICELIST）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct RawInputDeviceList
    {
        /// <summary>機器のハンドル。</summary>
        public nint Device;
        /// <summary>機器の種類（HID なら <see cref="RIM_TYPEHID"/>）。</summary>
        public int Type;
    }
    /// <summary>Raw Input の機器の一覧を読む。</summary>
    /// <param name="list">入れ先。null なら数だけを <paramref name="count"/> に返す。</param>
    /// <param name="count">入れ先の数。返るときは機器の数。</param>
    /// <param name="size"><see cref="RawInputDeviceList"/> の大きさ（バイト）。</param>
    /// <returns>入れた数。失敗なら <c>-1</c>。</returns>
    [DllImport("user32.dll", SetLastError = true)]
    static extern int GetRawInputDeviceList([Out] RawInputDeviceList[]? list, ref int count, int size);
    /// <summary>Raw Input の機器の情報を読む。</summary>
    /// <param name="device">機器のハンドル。</param>
    /// <param name="command">読むもの（名前なら <see cref="RIDI_DEVICENAME"/>）。</param>
    /// <param name="data">入れ先。null なら要る文字数だけを <paramref name="size"/> に返す。</param>
    /// <param name="size">入れ先の文字数。</param>
    /// <returns>入れた文字数。失敗なら負の値。</returns>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW")]
    static extern int GetRawInputDeviceInfo(nint device, int command, [Out] char[]? data, ref int size);
    /// <summary>Raw Input の HID の種類と、機器の名前を読む命令（Windows の定義）。</summary>
    const int RIM_TYPEHID = 2, RIDI_DEVICENAME = 0x20000007;
    /// <summary>機器の名前から VID を取り出す（"VID&amp;0002xxxx" のように前に 0001 か 0002 が付く形も読む）。</summary>
    static readonly Regex Vid = new(@"VID[_&](?:000[12])?([0-9A-F]{4})", RegexOptions.IgnoreCase);
    /// <summary>機器の名前から PID を取り出す。</summary>
    static readonly Regex Pid = new(@"PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase);
    /// <summary>XInput で読める HID 機器の VID・PID（名前に IG_ がある機器）。</summary>
    /// <remarks>XInput のパッドが winmm の一覧に重ねて出るのを除くために使う。Raw Input が使えなければ空。</remarks>
    /// <returns>(VID, PID) の組。</returns>
    static HashSet<(int, int)> XInputHids() {
        var found = new HashSet<(int, int)>();
        try {
            int size = Marshal.SizeOf<RawInputDeviceList>(), count = 0;
            if (GetRawInputDeviceList(null, ref count, size) != 0 || count == 0)
                return found;
            var list = new RawInputDeviceList[count];
            if (GetRawInputDeviceList(list, ref count, size) < 0)
                return found;
            foreach (var entry in list.Take(count)) {
                if (entry.Type != RIM_TYPEHID)
                    continue;
                int chars = 0;
                GetRawInputDeviceInfo(entry.Device, RIDI_DEVICENAME, null, ref chars);
                if (chars <= 0)
                    continue;
                var name = new char[chars];
                if (GetRawInputDeviceInfo(entry.Device, RIDI_DEVICENAME, name, ref chars) <= 0)
                    continue;
                string text = new string(name).TrimEnd('\0');
                if (!text.Contains("IG_", StringComparison.OrdinalIgnoreCase))
                    continue;
                var vid = Vid.Match(text);
                var pid = Pid.Match(text);
                if (vid.Success && pid.Success)
                    found.Add((Convert.ToInt32(vid.Groups[1].Value, 16), Convert.ToInt32(pid.Groups[1].Value, 16)));
            }
        } catch (Exception) { }
        return found;
    }
    // winmm names nearly every pad "Microsoft PC-joystick driver"; the product's
    // own name is kept per VID and PID under MediaProperties.
    /// <summary>コントローラーの製品名（レジストリの OEMName。なければ winmm の名前）。</summary>
    /// <param name="caps">winmm から読んだ性能（VID・PID と名前）。</param>
    /// <returns>製品名。どれもなければ「ゲームコントローラー」。</returns>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static string ProductName(JoyCaps caps) {
        const string OemKeys = @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\";
        string key = $"{OemKeys}VID_{caps.Mid:X4}&PID_{caps.Pid:X4}";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine }) {
            try {
                if (hive.OpenSubKey(key)?.GetValue("OEMName") is string oemName && oemName.Trim().Length > 0)
                    return oemName.Trim();
            } catch (Exception) { }
        }
        return string.IsNullOrWhiteSpace(caps.Pname) ? L.T("ゲームコントローラー", "Game controller") : caps.Pname.Trim();
    }

    /// <summary>今つながっているコントローラーの一覧（XInput が先）。</summary>
    /// <remarks>XInput は番号 0〜3、winmm は最大 16 台を調べる。同じ機種が2台あれば、2台目から Id に ":2" などを付ける。</remarks>
    /// <returns>見つかったコントローラー。読めなければ、そこまでの分。</returns>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static List<PadDevice> ScanWindows() {
        var list = new List<PadDevice>();
        for (int i = 0; i < 4; i++) {
            try {
                if (XInputGetState(i, out _) == 0) {
                    string name = L.T(
                        $"Xbox 系コントローラー {i + 1}（XInput）",
                        $"Xbox-style controller {i + 1} (XInput)");
                    list.Add(new($"xinput:{i}", name, PadKind.XInput, i));
                }
            } catch (Exception) { break; }
        }
        try {
            // A pad plugged in after the first call is seen only once winmm is told to look again.
            joyConfigChanged(0);
            var xinput = XInputHids();
            int count = Math.Min(joyGetNumDevs(), 16);
            for (int id = 0; id < count; id++) {
                var info = new JoyInfoEx { Size = Marshal.SizeOf<JoyInfoEx>(), Flags = JOY_RETURNALL };
                if (joyGetPosEx(id, ref info) != 0)
                    continue;
                if (joyGetDevCaps(id, out var caps, Marshal.SizeOf<JoyCaps>()) != 0)
                    continue;
                if (xinput.Contains((caps.Mid, caps.Pid)))
                    continue;
                int flags = caps.Caps;
                (int, int)?[] axes = [
                    (caps.Xmin, caps.Xmax),
                    (caps.Ymin, caps.Ymax),
                    (flags & JOYCAPS_HASZ) != 0 ? (caps.Zmin, caps.Zmax) : null,
                    (flags & JOYCAPS_HASR) != 0 ? (caps.Rmin, caps.Rmax) : null,
                    (flags & JOYCAPS_HASU) != 0 ? (caps.Umin, caps.Umax) : null,
                    (flags & JOYCAPS_HASV) != 0 ? (caps.Vmin, caps.Vmax) : null];
                // Two of one model share VID and PID; the second is told apart by a number.
                string baseId = $"joy:{caps.Mid:X4}:{caps.Pid:X4}", padId = baseId;
                for (int n = 2; list.Any(d => d.Id == padId); n++)
                    padId = $"{baseId}:{n}";
                string name = ProductName(caps) + L.T("（DirectInput）", " (DirectInput)");
                int buttons = Math.Clamp(caps.NumButtons, 0, 32);
                list.Add(new(padId, name, PadKind.DirectInput, id, buttons, (flags & JOYCAPS_HASPOV) != 0, axes));
            }
        } catch (Exception) { }
        return list;
    }
    /// <summary>押されている操作を読む。</summary>
    /// <param name="device">コントローラー</param>
    /// <param name="pressed">押されている操作を入れる（先に空にする）</param>
    /// <param name="axes">スティックとトリガーの量を入れる（要らなければ null）</param>
    /// <returns>読めたか（外されていれば false）</returns>
    /// <remarks><see cref="Read"/> が Windows で呼ぶ。</remarks>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static bool ReadWindows(PadDevice device, HashSet<string> pressed, PadAxes? axes = null) {
        pressed.Clear();
        axes?.Clear();
        try {
            if (device.Kind == PadKind.XInput) {
                if (XInputGetState(device.Index, out var state) != 0)
                    return false;
                foreach (var (bit, id) in XButtons)
                    if ((state.Buttons & bit) != 0)
                        pressed.Add(id);
                if (state.LeftTrigger >= TriggerThreshold)
                    pressed.Add("LT");
                if (state.RightTrigger >= TriggerThreshold)
                    pressed.Add("RT");
                Stick(state.LX, state.LY, "LStick", pressed);
                Stick(state.RX, state.RY, "RStick", pressed);
                if (axes is not null) {
                    axes.LX = state.LX / 32768f;
                    axes.LY = -state.LY / 32768f;
                    axes.RX = state.RX / 32768f;
                    axes.RY = -state.RY / 32768f;
                    axes.LT = state.LeftTrigger / 255f;
                    axes.RT = state.RightTrigger / 255f;
                }
                return true;
            }
            var info = new JoyInfoEx {
                Size = Marshal.SizeOf<JoyInfoEx>(),
                Flags = JOY_RETURNALL | (device.Pov ? JOY_RETURNPOVCTS : 0)
            };
            if (joyGetPosEx(device.Index, ref info) != 0)
                return false;
            for (int b = 0; b < device.Buttons; b++)
                if ((info.Buttons & (1 << b)) != 0)
                    pressed.Add($"Button{b + 1}");
            // The POV is in hundredths of a degree clockwise from up; FFFFh is centred.
            if (device.Pov && (info.Pov & 0xFFFF) != 0xFFFF) {
                int angle = info.Pov & 0xFFFF;
                if (angle >= 31500 || angle <= 4500)
                    pressed.Add("Up");
                if (angle >= 4500 && angle <= 13500)
                    pressed.Add("Right");
                if (angle >= 13500 && angle <= 22500)
                    pressed.Add("Down");
                if (angle >= 22500 && angle <= 31500)
                    pressed.Add("Left");
            }
            var ranges = device.Axes ?? [];
            int[] values = [info.X, info.Y, info.Z, info.R, info.U, info.V];
            for (int i = 0; i < ranges.Length && i < 6; i++) {
                if (ranges[i] is not (int min, int max) || max <= min)
                    continue;
                // -1 to 1 across the range; half way out counts as pressed.
                double value = (values[i] - min) * 2.0 / (max - min) - 1;
                NumberedAxis(i, value, pressed, axes);
            }
            return true;
        } catch (Exception) { return false; }
    }
}
