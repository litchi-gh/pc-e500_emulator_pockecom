// SPDX-License-Identifier: GPL-2.0-or-later
// The port settings (Latin1, DTR on, RTS/CTS) follow the PC-G850 emulator's SioComBridge (same author).
using System.Collections.Concurrent;
using System.IO.Ports;
namespace PokeCom;

// A COM port in place of the PC on the emulated machine's 15-pin serial port: what the machine sends goes
// out of the port (to a real machine through a level converter, say), and what comes in goes to the
// machine. The port takes the machine's OPEN "COM:" form (speed, bits, parity, stop bits). The emulated
// machine takes what comes in while its RR is up (serial.h), so nothing has to be paced for it; a real
// machine on the far end drops RR (or sends XOFF) when its 10-character buffer fills, so the port uses
// RTS/CTS, and a gap after each line can be added for a link without the control lines.
// エミュレートしている本体の 15 ピンのシリアルに、PC の代わりとして COM ポートをつなぐ。本体が送るものはポートから出し
// （たとえば、レベル変換器の先の実機へ送る）、入ってきたものは本体へ渡す。ポートの設定は本体の OPEN "COM:" の形に合わせる。
// エミュレートしている本体は RR が上がっている間に受ける（serial.h）ので、そちらに合わせて待つ必要はない。つないだ先の実機は
// 10 文字のバッファが埋まると RR を下げる（または XOFF を送る）ので、ポートは RTS/CTS を使う。
// 制御の線のないつなぎ方のために、1 行ごとに待つこともできる。
/// <summary>15 ピンのシリアルと COM ポートの中継。</summary>
internal sealed class SioComBridge : IDisposable
{
    /// <summary>開いた COM ポート。</summary>
    readonly SerialPort port;
    /// <summary>ポートから受けたまま、本体へまだ渡していない分（受けるスレッドが入れ、UI のスレッドが取り出す）。</summary>
    readonly ConcurrentQueue<byte[]> fromPort = new();
    /// <summary>本体が送り、まだポートへ出していない分（書くスレッドが取り出す）。</summary>
    readonly BlockingCollection<byte[]> toPort = new();
    /// <summary>ポートへ書くスレッド（<see cref="Write"/>）。</summary>
    readonly Thread writer;
    /// <summary>1文字のビット数（スタート・データ・パリティ・ストップ）。1行ごとに待つ長さの計算に使う。</summary>
    readonly int bitsPerChar;
    /// <summary>ポートの今の速さ（bps）。</summary>
    volatile int baud;
    /// <summary>語長・ストップビット・パリティの表示（"8 bit, stop 1, parity none" の形）。</summary>
    readonly string form;
    /// <summary>本体の行末の最後のバイト（ここで1行が終わったとみなす）。</summary>
    readonly byte lineEndLast;
    /// <summary>まだポートへ出していないバイト数（<see cref="Waiting"/>）。</summary>
    long waiting;
    // A speed the port refused, so it is not tried again every frame.
    // ポートが受け付けなかった速さ（毎コマ試し直さないため）。
    int refused;
    // What the machine's queue had no room for, handed out again first by the next Take (UI thread only).
    // 本体の待ち行列に入りきらなかった分。次の Take で先に渡す（UI のスレッドだけで使う）。
    byte[] left = [];
    /// <summary>ポートの名前。</summary>
    internal string Name {
        get;
    }
    /// <summary>ポートの速さ（PC 側。本体の設定と違ってもよい。合わせるのはつないだ先の実機の設定）。</summary>
    internal int Baud => baud;
    /// <summary>本体の設定の速さに合わせているか（PC 側で速さを選んでいなければ）。</summary>
    internal bool FollowsMachine {
        get; private set;
    }
    /// <summary>今の設定の表示（速さとその出どころ、語長・ストップビット・パリティ）。</summary>
    /// <value>"9600 bps（本体の設定と同じ）, 8 bit, stop 1, parity none" の形（表示中の言語）。</value>
    internal string Settings {
        get {
            string source = FollowsMachine
                ? L.T("（本体の設定と同じ）", " (as the machine's setting)")
                : L.T("（PC 側で選んだ速さ）", " (chosen on the PC)");
            return $"{baud} bps{source}, {form}";
        }
    }
    /// <summary>ポートから受けたバイト数、ポートへ出したバイト数。</summary>
    internal long BytesIn, BytesOut;
    /// <summary>まだポートへ出していないバイト数。</summary>
    internal long Waiting => Interlocked.Read(ref waiting);
    /// <summary>1 行ごとに待つか（制御の線なしで実機が受けるとき）。</summary>
    internal volatile bool Paced;
    /// <summary>最後に起きた失敗（抜けたケーブルなど）。</summary>
    internal volatile string? Error;
    /// <summary><see cref="Paced"/> のとき、1行を出し終わる時間のあとに足して待つ長さ。</summary>
    internal static readonly TimeSpan LineGap = TimeSpan.FromMilliseconds(150);

    /// <summary>COM ポートを本体の設定の形で開き、書くスレッドを始める。</summary>
    /// <remarks>
    /// MainWindow が COM ポートをつなぐときに作る。使い終わったら <see cref="Dispose"/> する。
    /// ポートが開けなければ、<see cref="SerialPort"/> の例外（<see cref="UnauthorizedAccessException"/>、<see cref="IOException"/> など）がそのまま出る。
    /// </remarks>
    /// <param name="name">COM ポート</param>
    /// <param name="core">設定を読む本体（速さ・語長・パリティ・ストップビット・行末）</param>
    /// <param name="speed">PC 側の速さ（null なら本体の設定の速さ。本体の設定が「なし」なら 1200）</param>
    // The emulated machine only passes bytes to and from the bridge, so the port's speed need only match the
    // real machine's on the far end; the bits, parity and stop bits stay those of the emulated machine.
    // エミュレートしている本体とはバイトを受け渡すだけなので、ポートの速さはつないだ先の実機と合っていればよい。
    // 語長・パリティ・ストップビットは本体の設定のまま。
    internal SioComBridge(string name, Core core, int? speed = null) {
        var machineForm = SioText.PortForm(core);
        baud = speed ?? (machineForm.Baud > 0 ? machineForm.Baud : 1200);
        FollowsMachine = speed is null;
        var parity = machineForm.Parity == 0 ? Parity.None : machineForm.Parity == 2 ? Parity.Even : Parity.Odd;
        var stopBits = machineForm.StopBits == 2 ? StopBits.Two : StopBits.One;
        port = new SerialPort(name, baud, parity, machineForm.DataBits, stopBits) {
            Encoding = System.Text.Encoding.Latin1, Handshake = Handshake.RequestToSend, DtrEnable = true,
            // A write waits on CTS for as long as the far end is not taking; closing the port ends it.
            // 書き込みは、つないだ先が受けていない間は CTS を待ち続ける。ポートを閉じると終わる。
            WriteTimeout = SerialPort.InfiniteTimeout, ReadTimeout = 500,
        };
        var lineEnd = SioText.LineEnd(core);
        lineEndLast = lineEnd[^1];
        bitsPerChar = 1 + machineForm.DataBits + (machineForm.Parity == 0 ? 0 : 1) + machineForm.StopBits;
        string parityName = machineForm.Parity == 0 ? "none" : machineForm.Parity == 2 ? "even" : "odd";
        form = $"{machineForm.DataBits} bit, stop {machineForm.StopBits}, parity {parityName}";
        Name = name;
        port.DataReceived += (_, _) => {
            try {
                int count = port.BytesToRead;
                if (count <= 0)
                    return;
                var data = new byte[count];
                count = port.Read(data, 0, count);
                if (count > 0) {
                    fromPort.Enqueue(count < data.Length ? data[..count] : data);
                    Interlocked.Add(ref BytesIn, count);
                }
            } catch (Exception e) when (
                e is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException) {
                Error = e.Message;
            }
        };
        port.Open();
        writer = new Thread(Write) { IsBackground = true, Name = "Serial COM writer" };
        writer.Start();
    }
    /// <summary>PC 側の速さを変える（開いたまま。null なら本体の設定の速さ）。</summary>
    /// <remarks>ポートが受け付けなければ、速さは変えずに <see cref="Error"/> に理由を入れる。</remarks>
    /// <param name="speed">PC 側の速さ（bps）。null なら本体の設定の速さ（本体の設定が「なし」なら 1200）。</param>
    /// <param name="core">設定を読む本体。</param>
    internal void SetSpeed(int? speed, Core core) {
        refused = 0;
        int machine = SioText.PortForm(core).Baud;
        int newBaud = speed ?? (machine > 0 ? machine : 1200);
        try {
            port.BaudRate = newBaud;
            baud = newBaud;
            FollowsMachine = speed is null;
        } catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException) {
            Error = e.Message;
        }
    }
    /// <summary>本体の設定の速さに合わせているなら、本体が OPEN "COM:" で変えた速さにポートを合わせ直す。</summary>
    /// <remarks>MainWindow がコマごとに呼ぶ。一度受け付けられなかった速さは、本体の設定がまた変わるまで試さない。</remarks>
    /// <param name="core">設定を読む本体。</param>
    internal void Follow(Core core) {
        if (!FollowsMachine)
            return;
        int machine = SioText.PortForm(core).Baud;
        if (machine <= 0 || machine == baud || machine == refused)
            return;
        SetSpeed(null, core);
        refused = baud == machine ? 0 : machine;   // a speed the port refused is not tried again every frame
    }
    /// <summary>ポートから受けたバイト（前に本体が受け取れずに戻した分と、受けた分を全部取り出す）。</summary>
    /// <remarks>UI のスレッドから呼ぶ。本体が受け取りきれなかった分は <see cref="Untaken"/> で戻す。</remarks>
    /// <returns>戻した分に続けて、受けた順のバイト。なければ空の配列。</returns>
    internal byte[] Take() {
        if (fromPort.IsEmpty && left.Length == 0)
            return [];
        var all = new List<byte>(left);
        left = [];
        while (fromPort.TryDequeue(out var chunk))
            all.AddRange(chunk);
        return all.ToArray();
    }
    /// <summary>Take で取り出したうち、本体が受け取らなかった taken 以降を戻す。</summary>
    /// <param name="data"><see cref="Take"/> が返した配列。</param>
    /// <param name="taken">本体が受け取ったバイト数（data の長さ以上なら何も戻さない）。</param>
    internal void Untaken(byte[] data, int taken) {
        if (taken < data.Length)
            left = data[Math.Max(taken, 0)..];
    }
    /// <summary>戻した分を捨てる（「送るのをやめる」）。</summary>
    internal void DropUntaken() => left = [];
    /// <summary>本体が送ったバイトをポートへ出す（裏で）。</summary>
    /// <remarks>書くスレッドに渡してすぐ戻る。閉じたあとや空のときは何もしない。</remarks>
    /// <param name="data">本体が送ったバイト。</param>
    internal void Send(byte[] data) {
        if (data.Length == 0 || toPort.IsAddingCompleted)
            return;
        Interlocked.Add(ref waiting, data.Length);
        toPort.Add(data);
    }
    /// <summary>書くスレッドの本体：本体が送った分を順にポートへ書く。</summary>
    /// <remarks>
    /// 行末ごとに区切って書き、<see cref="Paced"/> なら1行を出し終わる時間と <see cref="LineGap"/> だけ待つ。
    /// ポートの失敗で終わり、閉じたあとでなければ <see cref="Error"/> に理由を入れる。
    /// </remarks>
    void Write() {
        try {
            foreach (var chunk in toPort.GetConsumingEnumerable()) {
                int start = 0;
                for (int i = 0; i < chunk.Length; i++) {
                    if (chunk[i] != lineEndLast && i != chunk.Length - 1)
                        continue;
                    int count = i - start + 1;
                    port.Write(chunk, start, count);
                    Interlocked.Add(ref BytesOut, count);
                    Interlocked.Add(ref waiting, -count);
                    if (chunk[i] == lineEndLast && Paced)
                        Thread.Sleep(TimeSpan.FromSeconds(count * bitsPerChar / (double)baud) + LineGap);
                    start = i + 1;
                }
            }
        } catch (Exception e) when (
            e is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException
                or ObjectDisposedException) {
            if (!toPort.IsAddingCompleted)
                Error = e.Message;
        }
    }
    /// <summary>書くのをやめ、ポートを閉じ、書くスレッドの終わりを最大2秒待つ。</summary>
    public void Dispose() {
        toPort.CompleteAdding();
        // A removed USB adapter makes Close throw; closing also ends a write waiting on CTS.
        // 抜いた USB のアダプタは Close で例外になる。閉じると CTS を待っている書き込みも終わる。
        try {
            port.Close();
        } catch (Exception) { }
        try {
            port.Dispose();
        } catch (Exception) { }
        writer.Join(2000);
        toPort.Dispose();
    }
}
