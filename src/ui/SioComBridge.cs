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
// エミュレートしている本体の 15 ピンのシリアルの、PC の代わりに COM ポートをつなぐ。本体が送るものはポートから出し（レベル変換器の先の実機など）、
// 入ってきたものは本体へ渡す。ポートの設定は本体の OPEN "COM:" の形に合わせる。エミュレートしている本体は RR が上がっている間に受ける（serial.h）ので、
// そちらに合わせて待つ必要はない。先の実機は 10 文字のバッファが埋まると RR を下げる（または XOFF を送る）ので、ポートは RTS/CTS を使う。
// 制御の線のないつなぎ方のために、1 行ごとに待つこともできる。
/// <summary>15 ピンのシリアルと COM ポートの中継。</summary>
internal sealed class SioComBridge : IDisposable
{
    readonly SerialPort port;
    readonly ConcurrentQueue<byte[]> fromPort = new();
    readonly BlockingCollection<byte[]> toPort = new();
    readonly Thread writer;
    readonly int bitsPerChar;
    volatile int baud;
    readonly string form;
    readonly byte lineEndLast;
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
    /// <summary>ポートの速さ（PC 側。本体の設定と違ってもよい。合わせるのは先の実機の設定）。</summary>
    internal int Baud => baud;
    /// <summary>本体の設定の速さに合わせているか（PC 側で速さを選んでいなければ）。</summary>
    internal bool FollowsMachine {
        get; private set;
    }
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
    internal static readonly TimeSpan LineGap = TimeSpan.FromMilliseconds(150);

    /// <param name="name">COM ポート</param>
    /// <param name="core">設定を読む本体（速さ・語長・パリティ・ストップビット・行末）</param>
    /// <param name="speed">PC 側の速さ（null なら本体の設定の速さ。本体の設定が「なし」なら 1200）</param>
    // The emulated machine only passes bytes to and from the bridge, so the port's speed need only match the
    // real machine's on the far end; the bits, parity and stop bits stay those of the emulated machine.
    // エミュレートしている本体とはバイトを受け渡すだけなので、ポートの速さは先の実機と合っていればよい。語長・パリティ・ストップビットは本体の設定のまま。
    internal SioComBridge(string name, Core core, int? speed = null) {
        var machineForm = SioText.PortForm(core);
        baud = speed ?? (machineForm.Baud > 0 ? machineForm.Baud : 1200);
        FollowsMachine = speed is null;
        var parity = machineForm.Parity == 0 ? Parity.None : machineForm.Parity == 2 ? Parity.Even : Parity.Odd;
        var stopBits = machineForm.StopBits == 2 ? StopBits.Two : StopBits.One;
        port = new SerialPort(name, baud, parity, machineForm.DataBits, stopBits) {
            Encoding = System.Text.Encoding.Latin1, Handshake = Handshake.RequestToSend, DtrEnable = true,
            // A write waits on CTS for as long as the far end is not taking; closing the port ends it.
            // 先が受けていない間は CTS を待ち続ける。ポートを閉じると終わる。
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
    internal void Untaken(byte[] data, int taken) {
        if (taken < data.Length)
            left = data[Math.Max(taken, 0)..];
    }
    /// <summary>戻した分を捨てる（「送るのをやめる」）。</summary>
    internal void DropUntaken() => left = [];
    /// <summary>本体が送ったバイトをポートへ出す（裏で）。</summary>
    internal void Send(byte[] data) {
        if (data.Length == 0 || toPort.IsAddingCompleted)
            return;
        Interlocked.Add(ref waiting, data.Length);
        toPort.Add(data);
    }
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
