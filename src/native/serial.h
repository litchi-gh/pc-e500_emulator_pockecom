// SPDX-License-Identifier: GPL-2.0-or-later
// SC62015 UART register-level endpoint. Framed bytes, not an electrical waveform.
#pragma once
#include <algorithm>
#include <cstdint>
#include <deque>
#include "devicecode.h"

struct SerialPort {
    static constexpr size_t MaxQueue = 65536;
    // The internal-memory ports the UART works through (the same as IMEM_* in sc62015.h).
    // UART が使う内部メモリのポート（sc62015.h の IMEM_* と同じ番地）。
    static constexpr uint8_t Koh = 0xf1, Eil = 0xf5, Ucr = 0xf7, Usr = 0xf8, RxD = 0xf9, TxD = 0xfa, Isr = 0xfc;
    struct Frame {
        uint8_t byte, status;
    };
    bool connected = false, cts = false, cd = false, loopback = false, rxRead = false;
    bool holding = false, shifting = false;
    uint8_t holdByte = 0, shiftByte = 0;
    uint32_t txCycles = 0, rxCycles = 0;
    std::deque<Frame> input;
    std::deque<uint8_t> output;
    void reset() {
        holding = shifting = rxRead = false;
        txCycles = rxCycles = 0;
        input.clear();
    }
    void connect(bool on, bool cs, bool carrier, bool loop) {
        reset();
        connected = on;
        cts = on && cs;
        cd = on && carrier;
        loopback = loop;
    }
    /// Nothing on the line. Bytes still queued at the PC end are not the machine's state (a
    /// snapshot leaves them out, loading one drops them), so while the machine holds them off with
    /// RR down (before OPEN "COM:", after CLOSE) they do not keep it from being saved.
    /// 線の上に何もない。PC の側に残った文字は本体の状態ではないので、本体が RR を下げて止めている間は保存を妨げない。
    bool quiescent(const uint8_t *imem) const {
        return !holding && !shifting && !rxRead && !rxCycles && (input.empty() || !(imem[Koh] & 0x20));
    }
    /// Bit 0 plugged in, 1 the machine is sending a character, 2 a character is coming in,
    /// 4-6 the machine's RS, RR and ER (F1h bits 4-6, the pins 4, 11 and 14).
    int status(const uint8_t *imem) const {
        return (connected ? 1 : 0) | ((holding || shifting) ? 2 : 0) | (rxCycles ? 4 : 0) | (imem[Koh] & 0x70);
    }
    int pending() const { return int(input.size()); }
    void clearInput() {
        input.clear();
        rxCycles = 0;
    }
    /// UCR の設定 control で1文字（スタート・データ・パリティ・ストップのビット）にかかるサイクル数。0 なら UART は止まっている。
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
    void read(uint8_t port) {
        if (port == RxD)
            rxRead = true;
    }
    int inject(const uint8_t *data, int length, uint8_t status = 0) {
        if (!connected || !data || length < 0)
            return 0;
        int n = std::min(length, int(MaxQueue - input.size()));
        for (int i = 0; i < n; i++)
            input.push_back({data[i], uint8_t(status & 7)});
        return n;
    }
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
        // 次の文字を始め、始めた文字は送り切る。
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
