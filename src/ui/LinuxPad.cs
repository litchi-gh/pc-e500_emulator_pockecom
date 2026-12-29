// SPDX-License-Identifier: GPL-2.0-or-later
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
namespace PokeCom;

// The kernel's joystick devices (/dev/input/js*), which a desktop session may
// read without any set-up. A pad whose buttons are the kernel's gamepad ones
// (BTN_SOUTH and on: Xbox, PlayStation, Switch and most others) is given the
// Xbox names; any other is numbered, as a DirectInput pad is on Windows.
// カーネルのジョイスティック（/dev/input/js*）を読む。ゲームパッドのボタンを持つもの（Xbox・PlayStation・Switch など）は
// Xbox の名前にし、ほかは Windows の DirectInput と同じく番号にする。
internal static partial class GamePad
{
    /// <summary>ファイルを開く（libc の open）。</summary>
    /// <param name="path">パス。</param>
    /// <param name="flags">open のフラグ（ここでは <see cref="NonBlocking"/>）。</param>
    /// <returns>ファイル記述子。失敗なら <c>-1</c>。</returns>
    [DllImport("libc", SetLastError = true)]
    static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    /// <summary>ファイルを閉じる（libc の close）。</summary>
    /// <param name="fd">ファイル記述子。</param>
    /// <returns>成功なら <c>0</c>。</returns>
    [DllImport("libc", SetLastError = true)] static extern int close(int fd);
    /// <summary>読む（libc の read）。</summary>
    /// <param name="fd">ファイル記述子。</param>
    /// <param name="buffer">入れ先。</param>
    /// <param name="count">読む最大のバイト数。</param>
    /// <returns>読んだバイト数。読むものがなければ <c>-1</c>（errno は EAGAIN）、外されたなどの失敗も <c>-1</c>。</returns>
    [DllImport("libc", SetLastError = true)] static extern nint read(int fd, byte[] buffer, nint count);
    /// <summary>機器への命令（libc の ioctl）。</summary>
    /// <param name="fd">ファイル記述子。</param>
    /// <param name="request">命令（JSIOC の値）。</param>
    /// <param name="data">命令の答えを入れる所。</param>
    /// <returns>失敗なら負の値。</returns>
    [DllImport("libc", SetLastError = true)] static extern int ioctl(int fd, nuint request, byte[] data);
    /// <summary>open の O_NONBLOCK（読むものがなくても待たない）。</summary>
    const int NonBlocking = 0x800;
    /// <summary>ioctl の命令：軸の数（JSIOCGAXES）、ボタンの数（JSIOCGBUTTONS）、名前（JSIOCGNAME、128 バイト）。</summary>
    const nuint AxisCount = 0x80016a11, ButtonCount = 0x80016a12, Name = 0x80806a13;
    /// <summary>ioctl の命令：軸のコードの表（JSIOCGAXMAP、64 バイト）、ボタンのコードの表（JSIOCGBTNMAP、1024 バイト）。</summary>
    const nuint AxisMap = 0x80406a32, ButtonMap = 0x84006a34;
    // Linux's own codes (linux/input-event-codes.h).
    /// <summary>BTN_SOUTH（ゲームパッドの下のボタン）、ABS_HAT0X と ABS_HAT0Y（十字キーの横と縦）。</summary>
    const int South = 0x130, HatX = 0x10, HatY = 0x11;
    /// <summary>読んでいるパッド：開いたファイルと、今のボタンと軸の値。</summary>
    sealed class OpenPad
    {
        /// <summary>開いた /dev/input/js* のファイル記述子。</summary>
        internal int Fd;
        /// <summary>ボタン（0 か 1）と軸（-32767〜32767）の今の値（js の番号の順）。</summary>
        internal int[] Buttons = [], Axes = [];
        /// <summary>js の番号ごとの、カーネルのボタンと軸のコード（linux/input-event-codes.h）。</summary>
        internal int[] ButtonCodes = [], AxisCodes = [];
        /// <summary>USB の VID（読めなければ 0）。</summary>
        internal int Vendor;
    }
    /// <summary>読んでいるパッド（<see cref="PadDevice.Id"/> ごと）。開いたまま残し、外されたら除く。</summary>
    static readonly Dictionary<string, OpenPad> pads = [];
    /// <summary><see cref="pads"/> を守るロック。</summary>
    static readonly object gate = new();
    // Without a desktop session's own rule (udev's uaccess), the devices belong to the input group.
    // デスクトップの決まり（udev の uaccess）がない環境では、デバイスを読めるのは input グループだけ。
    /// <summary>最後の <see cref="ScanLinux"/> で、読む権限のないコントローラーがあったか。</summary>
    internal static volatile bool Denied;
    /// <summary>番号で指したジョイスティックのファイルのパス。</summary>
    /// <param name="index">js の番号。</param>
    /// <returns>"/dev/input/js番号"。</returns>
    static string Path(int index) => $"/dev/input/js{index}";
    /// <summary>ジョイスティックの機器の sysfs の値を読む。</summary>
    /// <param name="index">js の番号。</param>
    /// <param name="name">device の下のファイル（"id/vendor" など）。</param>
    /// <returns>前後の空白を除いた中身。読めなければ ""。</returns>
    static string Sys(int index, string name) {
        try {
            return File.ReadAllText($"/sys/class/input/js{index}/device/{name}").Trim();
        } catch (Exception) { return ""; }
    }
    /// <summary>ジョイスティックを開き、軸とボタンの数とコードの表を読む。</summary>
    /// <remarks>開いたファイルは呼んだ側が閉じる（<see cref="OpenPad.Fd"/>）。</remarks>
    /// <param name="index">js の番号。</param>
    /// <returns>開いたパッド。開けないか、軸の数が読めなければ null。</returns>
    static OpenPad? Open(int index) {
        int fd = open(Path(index), NonBlocking);
        if (fd < 0) {
            const int EACCES = 13;
            if (Marshal.GetLastPInvokeError() == EACCES)
                Denied = true;
            return null;
        }
        var one = new byte[1];
        if (ioctl(fd, AxisCount, one) < 0) {
            close(fd);
            return null;
        }
        int axes = one[0];
        ioctl(fd, ButtonCount, one);
        int buttons = one[0];
        var axisMap = new byte[64];
        ioctl(fd, AxisMap, axisMap);
        var buttonMap = new byte[1024];
        ioctl(fd, ButtonMap, buttonMap);
        int.TryParse(Sys(index, "id/vendor"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int vendor);
        return new OpenPad {
            Fd = fd,
            Vendor = vendor,
            Buttons = new int[buttons],
            Axes = new int[axes],
            AxisCodes = [.. axisMap.Take(axes).Select(b => (int)b)],
            ButtonCodes = [.. Enumerable.Range(0, Math.Min(buttons, 512))
                .Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(buttonMap.AsSpan(i * 2)))]
        };
    }
    /// <summary>ジョイスティックの名前を読む（開いて閉じる）。</summary>
    /// <param name="index">js の番号。</param>
    /// <returns>名前。読めなければ ""。</returns>
    static string NameOf(int index) {
        int fd = open(Path(index), NonBlocking);
        if (fd < 0)
            return "";
        var name = new byte[128];
        int result = ioctl(fd, Name, name);
        close(fd);
        return result < 0 ? "" : Encoding.UTF8.GetString(name).TrimEnd('\0').Trim();
    }
    /// <summary>今つながっているコントローラーの一覧（ゲームパッドが先）。</summary>
    /// <remarks>
    /// js0〜js15 を調べる。ジョイスティックかゲームパッドのボタン（120h〜13Eh）を持たないものは除く。
    /// BTN_SOUTH と2つ以上の軸を持つものは <see cref="PadKind.XInput"/>（Id は "pad:VID:PID"）、
    /// ほかは <see cref="PadKind.DirectInput"/>（Id は "joy:VID:PID"、軸は ±32767、十字キーの軸があれば POV あり）。
    /// </remarks>
    /// <returns>見つかったコントローラー（Linux 以外では空）。</returns>
    static List<PadDevice> ScanLinux() {
        var list = new List<PadDevice>();
        if (!OperatingSystem.IsLinux())
            return list;
        Denied = false;
        try {
            for (int index = 0; index < 16; index++) {
                if (!File.Exists(Path(index)))
                    continue;
                var pad = Open(index);
                if (pad is null)
                    continue;
                close(pad.Fd);
                // A tablet or an absolute mouse (a virtual machine's) is a joystick to the kernel
                // as well: only what has a joystick's or a gamepad's buttons is one.
                // タブレットや仮想マシンのマウスもジョイスティックとして見えるので、
                // ジョイスティックかゲームパッドのボタンを持つものだけにする。
                if (!pad.ButtonCodes.Any(c => c is >= 0x120 and < 0x13f))
                    continue;
                string vendor = Sys(index, "id/vendor").ToUpperInvariant();
                string product = Sys(index, "id/product").ToUpperInvariant();
                string name = NameOf(index);
                if (name.Length == 0)
                    name = L.T("ゲームコントローラー", "Game controller");
                bool gamepad = pad.ButtonCodes.Contains(South) && pad.AxisCodes.Length >= 2;
                string baseId = gamepad ? $"pad:{vendor}:{product}" : $"joy:{vendor}:{product}", id = baseId;
                for (int n = 2; list.Any(d => d.Id == id); n++)
                    id = $"{baseId}:{n}";
                if (gamepad) {
                    list.Add(new(id, name, PadKind.XInput, index));
                    continue;
                }
                // X, Y, Z, R, U, V in the order the axes come, the hat apart.
                bool hat = pad.AxisCodes.Contains(HatX);
                var axes = new (int, int)?[6];
                int axisCount = 0;
                foreach (int code in pad.AxisCodes)
                    if (code < HatX && axisCount < 6)
                        axes[axisCount++] = (-32767, 32767);
                list.Add(new(id, name, PadKind.DirectInput, index, Math.Min(32, pad.Buttons.Length), hat, axes));
            }
        } catch (Exception) { }
        return [.. list.OrderBy(d => d.Kind)];
    }
    /// <summary>押されている操作を読む。</summary>
    /// <remarks>
    /// <see cref="Read"/> が Linux で呼ぶ。初めて読むときにパッドを開いて残し、たまったイベントをすべて読んでから今の状態を調べる。
    /// 読めなくなったら閉じて忘れる（次に呼ぶと開き直す）。
    /// </remarks>
    /// <param name="device">コントローラー。</param>
    /// <param name="pressed">押されている操作を入れる（先に空にする）。</param>
    /// <param name="axes">スティックとトリガーの量を入れる（要らなければ null）。</param>
    /// <returns>読めたか（外されていれば false）</returns>
    static bool ReadLinux(PadDevice device, HashSet<string> pressed, PadAxes? axes = null) {
        pressed.Clear();
        axes?.Clear();
        if (!OperatingSystem.IsLinux())
            return false;
        lock (gate) {
            if (!pads.TryGetValue(device.Id, out var pad)) {
                pad = Open(device.Index);
                if (pad is null)
                    return false;
                pads[device.Id] = pad;
            }
            // js_event: time (4), value (2), type (1), number (1); the first reads give every control's state.
            var buffer = new byte[8 * 64];
            while (true) {
                nint got = read(pad.Fd, buffer, buffer.Length);
                if (got < 0) {
                    const int EAGAIN = 11;
                    if (Marshal.GetLastPInvokeError() == EAGAIN)
                        break;
                    close(pad.Fd);
                    pads.Remove(device.Id);
                    return false;
                }
                if (got == 0)
                    break;
                for (int at = 0; at + 8 <= got; at += 8) {
                    int value = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(at + 4));
                    int type = buffer[at + 6] & 0x7f, number = buffer[at + 7];
                    if (type == 1 && number < pad.Buttons.Length)
                        pad.Buttons[number] = value;
                    else if (type == 2 && number < pad.Axes.Length)
                        pad.Axes[number] = value;
                }
            }
            if (device.Kind == PadKind.XInput)
                ReadGamepad(pad, pressed, axes);
            else
                ReadNumbered(pad, pressed, axes);
            return true;
        }
    }
    /// <summary>ゲームパッドの今の状態を、Xbox の名前の操作にする。</summary>
    /// <param name="pad">読んだパッド。</param>
    /// <param name="pressed">押されている操作を足す。</param>
    /// <param name="axes">スティックとトリガーの量を入れる（null なら入れない）。</param>
    static void ReadGamepad(OpenPad pad, HashSet<string> pressed, PadAxes? axes) {
        // カーネルのボタンのコードが押されているか。
        bool Down(int code) {
            int i = Array.IndexOf(pad.ButtonCodes, code);
            return i >= 0 && i < pad.Buttons.Length && pad.Buttons[i] != 0;
        }
        // カーネルの軸のコードの値（その軸がなければ none）。
        int Axis(int code, int none = 0) {
            int i = Array.IndexOf(pad.AxisCodes, code);
            return i >= 0 ? pad.Axes[i] : none;
        }
        bool Has(int code) => pad.AxisCodes.Contains(code);
        // The xpad driver (and the many that copy it) reports X and Y as BTN_NORTH and
        // BTN_WEST; Sony's, Nintendo's and others report where the button is.
        bool byPlace = pad.Vendor is 0x054c or 0x057e;
        foreach (var (code, id) in new[]{
            (0x130,"A"),(0x131,"B"),(0x133,byPlace?"Y":"X"),(0x134,byPlace?"X":"Y"),
            (0x136,"LB"),(0x137,"RB"),(0x138,"LT"),(0x139,"RT"),
            (0x13a,"Back"),(0x13b,"Start"),(0x13d,"LS"),(0x13e,"RS"),
            (0x220,"Up"),(0x221,"Down"),(0x222,"Left"),(0x223,"Right")})
            if (Down(code))
                pressed.Add(id);
        int hatAcross = Axis(HatX), hatDown = Axis(HatY);
        if (hatAcross < 0)
            pressed.Add("Left");
        else if (hatAcross > 0)
            pressed.Add("Right");
        if (hatDown < 0)
            pressed.Add("Up");
        else if (hatDown > 0)
            pressed.Add("Down");
        // Triggers on ABS_Z and ABS_RZ where the right stick is RX and RY; on GAS and BRAKE
        // for some Bluetooth pads, whose right stick is Z and RZ.
        // トリガーの軸の値を 0〜1 にする（軸がなければ 0）。
        double Trigger(int code) => (Axis(code, -32767) + 32767) / 65534.0;
        bool hasRx = Has(3);
        double lt = hasRx ? Trigger(2) : Has(0x0a) ? Trigger(0x0a) : 0;
        double rt = hasRx ? Trigger(5) : Has(0x09) ? Trigger(0x09) : 0;
        if (lt * 255 >= TriggerThreshold)
            pressed.Add("LT");
        if (rt * 255 >= TriggerThreshold)
            pressed.Add("RT");
        int lx = Axis(0), ly = Axis(1), rx = Axis(hasRx ? 3 : 2), ry = Axis(hasRx ? 4 : 5);
        Stick((short)lx, (short)-ly, "LStick", pressed);
        Stick((short)rx, (short)-ry, "RStick", pressed);
        if (axes is null)
            return;
        axes.LX = lx / 32768f;
        axes.LY = ly / 32768f;
        axes.RX = rx / 32768f;
        axes.RY = ry / 32768f;
        axes.LT = (float)lt;
        axes.RT = (float)rt;
    }
    /// <summary>ゲームパッドでないジョイスティックの今の状態を、番号の操作（Button1・軸・十字キー）にする。</summary>
    /// <param name="pad">読んだパッド。</param>
    /// <param name="pressed">押されている操作を足す。</param>
    /// <param name="axes">番号 0〜3 の軸の量を入れる（null なら入れない）。</param>
    static void ReadNumbered(OpenPad pad, HashSet<string> pressed, PadAxes? axes) {
        for (int b = 0; b < Math.Min(32, pad.Buttons.Length); b++)
            if (pad.Buttons[b] != 0)
                pressed.Add($"Button{b + 1}");
        int stickAxes = 0;
        for (int i = 0; i < pad.Axes.Length; i++) {
            int code = pad.AxisCodes[i];
            double value = pad.Axes[i] / 32767.0;
            if (code is HatX or HatY) {
                if (value <= -0.5)
                    pressed.Add(code == HatX ? "Left" : "Up");
                else if (value >= 0.5)
                    pressed.Add(code == HatX ? "Right" : "Down");
                continue;
            }
            if (code > HatX || stickAxes >= 6)
                continue;
            NumberedAxis(stickAxes++, value, pressed, axes);
        }
    }
}
