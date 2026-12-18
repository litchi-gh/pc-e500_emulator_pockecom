// SPDX-License-Identifier: GPL-2.0-or-later
// SC62015 UART register-level endpoint. Framed bytes, not an electrical waveform.
#pragma once
#include <algorithm>
#include <cstdint>
#include <deque>
#include "devicecode.h"

/// <summary>
/// SC62015 の UART と、その先につながる PC の側。電気の波形ではなく、1文字（フレーム）ずつやり取りする。
/// </summary>
/// <remarks>
/// 本体は命令ごとに <see cref="tick"/> を呼び、内部メモリのポート（UCR・USR・RxD・TxD など）を読み書きしたときに
/// <see cref="read"/>・<see cref="write"/> を呼ぶ。デスクトップ側は e500_serial_* 関数で文字を送り（<see cref="inject"/>）、
/// 受け取る（<see cref="receive"/>）。1文字にかかる時間は UCR の設定（<see cref="frameCycles"/>）で決まる。
/// </remarks>
struct SerialPort {
    /// <summary>PC から送る文字と本体が送った文字を、それぞれためておける数（バイト）。</summary>
    static constexpr size_t MaxQueue = 65536;
    // The internal-memory ports the UART works through (the same as IMEM_* in sc62015.h).
    /// <summary>
    /// UART が使う内部メモリのポート（sc62015.h の IMEM_* と同じ番地）。
    /// </summary>
    static constexpr uint8_t Koh = 0xf1, Eil = 0xf5, Ucr = 0xf7, Usr = 0xf8, RxD = 0xf9, TxD = 0xfa, Isr = 0xfc;
    /// <summary>PC から送る1文字。</summary>
    struct Frame {
        /// <summary>byte：文字。status：受け取ったときに USR のビット 0〜2 に入れる値。</summary>
        uint8_t byte, status;
    };
    /// <summary>
    /// connected：PC の側がつながっているか。cts・cd：本体に返す CTS・CD の線（EIL のビット2・ビット1）。
    /// loopback：本体が送った文字を、そのまま受信に戻すか。rxRead：この命令で RxD が読まれたか（次の tick で RXR を落とす）。
    /// </summary>
    bool connected = false, cts = false, cd = false, loopback = false, rxRead = false;
    /// <summary>holding：送信の保持レジスタに文字があるか。shifting：1文字を送っている途中か。</summary>
    bool holding = false, shifting = false;
    /// <summary>holdByte：保持レジスタの文字。shiftByte：送っている途中の文字。</summary>
    uint8_t holdByte = 0, shiftByte = 0;
    /// <summary>txCycles：送っている文字の残りのサイクル数。rxCycles：受け取っている文字の残りのサイクル数（0 なら受け取っていない）。</summary>
    uint32_t txCycles = 0, rxCycles = 0;
    /// <summary>PC から送られ、本体がまだ受け取っていない文字。</summary>
    std::deque<Frame> input;
    /// <summary>本体が送り、PC の側がまだ受け取っていない文字。</summary>
    std::deque<uint8_t> output;
    /// <summary>
    /// 送信と受信の途中を捨て、PC から送られて待っている文字も捨てる。
    /// </summary>
    /// <remarks>つながり・線の設定と、本体が送った文字（<see cref="output"/>）は残す。本体のリセット、状態の読み込みで呼ぶ。</remarks>
    void reset() {
        holding = shifting = rxRead = false;
        txCycles = rxCycles = 0;
        input.clear();
    }
    /// <summary>
    /// PC の側をつなぐ・外す。<see cref="reset"/> してから線を設定する。
    /// </summary>
    /// <param name="on">つなぐなら true。</param>
    /// <param name="cs">CTS を上げるか（つなぐときだけ効く）。</param>
    /// <param name="carrier">CD を上げるか（つなぐときだけ効く）。</param>
    /// <param name="loop">本体が送った文字を受信に戻すか。</param>
    void connect(bool on, bool cs, bool carrier, bool loop) {
        reset();
        connected = on;
        cts = on && cs;
        cd = on && carrier;
        loopback = loop;
    }
    // Nothing on the line. Bytes still queued at the PC end are not the machine's state (a
    // snapshot leaves them out, loading one drops them), so while the machine holds them off with
    // RR down (before OPEN "COM:", after CLOSE) they do not keep it from being saved.
    /// <summary>
    /// 送受信の途中の文字がないか。PC の側に残った文字は本体の状態ではないので、本体が RR を下げて受信を止めている間は、
    /// 残っていても保存を妨げない。
    /// </summary>
    /// <remarks>e500_can_save・e500_can_load が状態保存してよいかを決めるのに使う。</remarks>
    /// <param name="imem">CPU の内部メモリ（256 バイト）。RR は F1h のビット5。</param>
    /// <returns>
    /// 送信・受信の途中でなく、RxD の読み出しの後始末も残っておらず、PC から送られて待っている文字がないか、
    /// RR が下がっていれば true。
    /// </returns>
    bool quiescent(const uint8_t *imem) const {
        return !holding && !shifting && !rxRead && !rxCycles && (input.empty() || !(imem[Koh] & 0x20));
    }
    // Bit 0 plugged in, 1 the machine is sending a character, 2 a character is coming in,
    // 4-6 the machine's RS, RR and ER (F1h bits 4-6, the pins 4, 11 and 14).
    /// <summary>
    /// UART の状態のビットを返す。
    /// </summary>
    /// <param name="imem">CPU の内部メモリ（256 バイト）。</param>
    /// <returns>
    /// ビット0：つながっている、ビット1：本体が文字を送っている、ビット2：文字を受け取っている、
    /// ビット4〜6：本体の RS・RR・ER（F1h のビット4〜6、ピンの 4・11・14 番）。
    /// </returns>
    int status(const uint8_t *imem) const {
        return (connected ? 1 : 0) | ((holding || shifting) ? 2 : 0) | (rxCycles ? 4 : 0) | (imem[Koh] & 0x70);
    }
    /// <summary>PC から送られ、本体がまだ受け取っていない文字の数を返す。</summary>
    /// <returns>文字の数（受け取っている途中の文字を含む）。</returns>
    int pending() const { return int(input.size()); }
    /// <summary>
    /// PC から送られて待っている文字と、受け取っている途中の文字を捨てる。
    /// </summary>
    void clearInput() {
        input.clear();
        rxCycles = 0;
    }
    /// <summary>
    /// UCR の設定 control で1文字（スタート・データ・パリティ・ストップのビット）にかかるサイクル数。0 なら UART は止まっている。
    /// </summary>
    /// <remarks>
    /// ビット4〜6 が速さ（1 で 300 bps、1 増えるごとに倍）、ビット1 が 7 ビット、ビット3 がパリティなし、ビット0 がストップ 2 ビット。
    /// </remarks>
    /// <param name="control">UCR の値。</param>
    /// <returns>1文字のサイクル数（切り上げ）。速さのビットが 0 なら 0。</returns>
    uint32_t frameCycles(uint8_t control) const {
        unsigned baudCode = (control >> 4) & 7;
        if (!baudCode)
            return 0;
        unsigned baud = 300u << (baudCode - 1);
        unsigned dataBits = (control & 2) ? 7 : 8;
        unsigned parityBits = (control & 8) ? 0 : 1;
        unsigned stopBits = (control & 1) ? 2 : 1;
        unsigned bits = 1 + dataBits + parityBits + stopBits;
        // Rounded up, so a frame never ends early.
        // 切り上げて、1文字が早く終わらないようにする。
        return uint32_t((CpuHz * bits + baud - 1) / baud);
    }
    /// <summary>
    /// 命令が内部メモリのポートに書いたときに呼ばれる。
    /// </summary>
    /// <remarks>
    /// UCR に速さのビット（4〜6）が 0 の値を書くと、UART を止めて送受信の途中を捨て、USR をビット6・7 だけ残して 18h にする。
    /// UART が動いている間に TxD に書くと、その文字を保持レジスタに入れ、USR のビット3 を落とす。
    /// </remarks>
    /// <param name="port">書いた内部メモリの番地。</param>
    /// <param name="byte">書いた値。</param>
    /// <param name="imem">CPU の内部メモリ（256 バイト）。USR を書き換える。</param>
    void write(uint8_t port, uint8_t byte, uint8_t *imem) {
        if (port == Ucr && !(byte & 0x70)) {
            holding = shifting = rxRead = false;
            txCycles = rxCycles = 0;
            imem[Usr] = (imem[Usr] & 0xc0) | 0x18;
        }
        if (port == TxD && (imem[Ucr] & 0x70)) {
            holdByte = byte;
            holding = true;
            imem[Usr] &= uint8_t(~8);
        }
    }
    /// <summary>
    /// 命令が内部メモリのポートを読む前に呼ばれる。RxD なら、次の <see cref="tick"/> で RXR（USR のビット5）を落とす。
    /// </summary>
    /// <param name="port">読む内部メモリの番地。</param>
    void read(uint8_t port) {
        if (port == RxD)
            rxRead = true;
    }
    /// <summary>
    /// PC から送る文字を、受信を待つ列に足す。
    /// </summary>
    /// <remarks>本体は RR が上がっている間に、1文字ずつ <see cref="frameCycles"/> の時間をかけて受け取る。</remarks>
    /// <param name="data">送る文字。</param>
    /// <param name="length">文字の数。</param>
    /// <param name="status">各文字を受け取ったときに USR のビット0〜2 に入れる値（下位3ビットだけ使う）。</param>
    /// <returns>
    /// 足した文字の数（列の空き <see cref="MaxQueue"/> まで）。つながっていない、data が null、length が負なら 0。
    /// </returns>
    int inject(const uint8_t *data, int length, uint8_t status = 0) {
        if (!connected || !data || length < 0)
            return 0;
        int n = std::min(length, int(MaxQueue - input.size()));
        for (int i = 0; i < n; i++)
            input.push_back({data[i], uint8_t(status & 7)});
        return n;
    }
    /// <summary>
    /// 本体が送った文字を古い順に取り出し、取り出した分を消す。
    /// </summary>
    /// <param name="data">取り出し先。</param>
    /// <param name="length">取り出す数の上限。</param>
    /// <returns>取り出した文字の数。data が null か length が負なら 0。</returns>
    int receive(uint8_t *data, int length) {
        if (!data || length < 0)
            return 0;
        int n = std::min(length, int(output.size()));
        for (int i = 0; i < n; i++) {
            data[i] = output.front();
            output.pop_front();
        }
        return n;
    }
    /// <summary>
    /// UART を cycles サイクル進める。命令ごとに本体（Machine::peripherals）から呼ばれる。
    /// </summary>
    /// <remarks>
    /// CTS・CD を EIL に出し、RxD が読まれていれば RXR を落とす。UART が止まっている間と、本体が HALT・電源 OFF の間は、
    /// それ以上進めない。送信：1文字を送り終えたら <see cref="output"/> に入れ（ループバックなら受信にも戻し）、USR のビット4 を立てる。
    /// 保持レジスタの文字を送り始めるときは USR のビット3 を立ててビット4 を落とし、ISR のビット4 を立てる。
    /// 受信：RR（F1h のビット5）が上がっている間だけ次の文字を受け取り始め、始めた文字は受け取り切る。受け取ったら RxD に入れ、
    /// USR のビット5（RXR）と ISR のビット5 を立てる。前の文字がまだ読まれていなければ RxD は変えず、USR のビット1 を立てる。
    /// </remarks>
    /// <param name="cycles">進めるサイクル数（その命令にかかったサイクル数）。</param>
    /// <param name="running">本体が動いているか（HALT・電源 OFF なら false）。</param>
    /// <param name="imem">CPU の内部メモリ（256 バイト）。EIL・USR・RxD・ISR を書き換える。</param>
    void tick(unsigned cycles, bool running, uint8_t *imem) {
        imem[Eil] = (imem[Eil] & uint8_t(~6)) | (cts ? 4 : 0) | (cd ? 2 : 0);
        if (rxRead) {
            imem[Usr] &= uint8_t(~0x20);
            rxRead = false;
        }
        uint32_t duration = frameCycles(imem[Ucr]);
        if (!duration || !running)
            return;
        if (shifting) {
            if (cycles >= txCycles) {
                shifting = false;
                txCycles = 0;
                if (connected && output.size() < MaxQueue)
                    output.push_back(shiftByte);
                if (connected && loopback && input.size() < MaxQueue)
                    input.push_back({shiftByte, 0});
                imem[Usr] |= 0x10;
            } else
                txCycles -= cycles;
        }
        if (!shifting && holding) {
            shifting = true;
            holding = false;
            shiftByte = holdByte & ((imem[Ucr] & 2) ? 0x7f : 0xff);
            txCycles = duration;
            imem[Usr] = (imem[Usr] | 8) & uint8_t(~0x10);
            imem[Isr] |= 0x10;
        }
        if (!connected || input.empty()) {
            rxCycles = 0;
            return;
        }
        // The PC end keeps hardware flow control: it starts a character only while the machine's
        // RR (pin 11, KO13 = F1h bit 5) is up, and finishes one it has started. The ROM raises RR
        // at OPEN and drops it when its 10-character buffer is 6 full (pc-e500_tools analysis §7.5).
        // PC の側はハードウェアのフロー制御を守る：本体の RR（11 番、KO13 = F1h ビット 5）が上がっている間だけ
        // 次の文字を送り始め、始めた文字は送り切る。
        if (!rxCycles) {
            if (!(imem[Koh] & 0x20))
                return;
            rxCycles = duration;
        }
        if (cycles < rxCycles) {
            rxCycles -= cycles;
            return;
        }
        Frame f = input.front();
        input.pop_front();
        rxCycles = 0;
        // A completed second frame records overrun while retaining the unread byte.
        uint8_t overrun = (imem[Usr] & 0x20) ? 2 : 0;
        if (!overrun)
            imem[RxD] = f.byte & ((imem[Ucr] & 2) ? 0x7f : 0xff);
        imem[Usr] = (imem[Usr] & 0xd8) | 0x20 | f.status | overrun;
        imem[Isr] |= 0x20;
    }
};
