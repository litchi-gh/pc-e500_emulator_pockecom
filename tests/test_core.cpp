// SPDX-License-Identifier: GPL-2.0-or-later
// ネイティブのコア（CPU・バス・キーボード・LCD・タイマー・状態保存・CE-140F・CE-126P）の
// 単体テスト。ROM を使わず、命令やバスの信号を直接与えて確かめる。tools/test-native.cmd で
// ビルドして実行する。失敗すると最初に失敗した確認の名前を出して終了コード 1 を返す。
#include "../src/native/machine.h"
#include <memory>
#include <iostream>
#include <vector>
#include <stdexcept>
#include <fstream>
#include <chrono>
#include <cstddef>
// テストから呼ぶ公開 API（machine.cpp の e500_* 関数。説明はそちらを参照）。
extern "C" int e500_state_size();
extern "C" int e500_can_save(Machine *);
extern "C" int e500_save(Machine *, BYTE *, int);
extern "C" int e500_load(Machine *, const BYTE *, int);
extern "C" int e500_state_card(const BYTE *, int);
extern "C" int e500_state_same(const BYTE *, const BYTE *, int);
extern "C" int e500_memory(Machine *, int, BYTE *, int, int);
extern "C" int e500_audio(Machine *, int16_t *, int);
extern "C" void e500_reset(Machine *, int);
extern "C" Machine *e500_create(const BYTE *, int);
extern "C" Machine *e500_create_config(const BYTE *, int, int, int);
extern "C" void e500_destroy(Machine *);
extern "C" int e500_write(Machine *, int, const BYTE *, int);
extern "C" int e500_dump(Machine *, int, BYTE *, int);
extern "C" int e500_peek(Machine *, int);
extern "C" int e500_run(Machine *, int);
extern "C" int e500_can_load(Machine *);
extern "C" int e500_tape_connect(Machine *, int);
extern "C" int e500_tape_remote(Machine *, int);
extern "C" void e500_printer_connect(Machine *, int);
extern "C" int e500_tape_load(Machine *, const uint32_t *, const BYTE *, int);
extern "C" int e500_tape_append(Machine *, const uint32_t *, const BYTE *, int);
extern "C" int e500_tape_play(Machine *);
extern "C" int e500_tape_record(Machine *);
extern "C" int e500_tape_stop(Machine *);
extern "C" int e500_tape_status(Machine *);
extern "C" int e500_tape_read(Machine *, uint32_t *, BYTE *, int);

// 確認の数と、確認の本体（条件が偽なら message の例外で止める）。
/// <summary>ここまでに行った確認の数（main が最後に表示する）。</summary>
int checks = 0;
/// <summary>
/// 確認を1つ数え、条件が偽なら message の例外で止める。
/// </summary>
/// <param name="condition">確かめる条件。</param>
/// <param name="message">確認の名前（失敗したときに main が表示する）。</param>
/// <exception cref="std::runtime_error">condition が偽のとき。</exception>
void check(bool condition, const char *message) {
    ++checks;
    if (!condition)
        throw std::runtime_error(message);
}
/// <summary>
/// AMC（内部メモリ EFh）の AME で、RAM カード（CE1）の終わりを内蔵 RAM（CE0）の始まりにつなげる番地の変換を確かめる。
/// </summary>
/// <remarks>
/// 公式の例（CE0 32KB・CE1 64KB）、AM5..0 の各値とカードの各容量、予約のビット6、AME を落としたときのミラー、
/// デバッガの書き込み・読み出しが境目をまたぐこと、境目をまたぐ命令の実行、状態保存、リセット、カードがないときを見る。
/// </remarks>
void testAmc() {
    auto joined = std::make_unique<Machine>();
    auto &r = joined->cpu;
    joined->internalKB = 32;
    joined->cardKB = 64;
    r.Reset();
    std::fill(joined->mem.begin() + 0xb8000, joined->mem.begin() + 0xc0000, 0xa5);
    for (UINT32 n = 0; n < 65536; n++)
        joined->mem[0x40000 + n] = BYTE(n ^ (n >> 8));
    r.imem[IMEM_AMC] = 0x8f;
    // The official32KB CE0/64KB CE1 example: virtual A8000..B7FFF
    // immediately precedes populated CE0 B8000..BFFFF.
    check(joined->amcBase() == 0xb8000 && joined->mirror(0xa8000) == 0x40000 && joined->mirror(0xb7fff) == 0x4ffff &&
                  joined->mirror(0xb8000) == 0xb8000,
          "AMC official contiguous CE1/CE0 mapping");
    joined->Set_8(0xa8123, 0x37);
    check(joined->Get_8(0x40123) == 0x37 && joined->mem[0xb8123] == 0xa5,
          "AMC CPU writes reach physical card without internal-RAM aliasing");
    // CE1 still mirrors below its populated window: the CPU has no CE1
    // capacity register, so mapping cannot depend on the card image length.
    check(joined->mirror(0x98000) == 0x40000 && joined->mirror(0xa7fff) == 0x4ffff,
          "AMC lower CE0 aliases preserve external card mirroring");
    struct Geometry {
        BYTE am;
        UINT32 base;
    };
    const Geometry geometry[] = {{0, 0xbf800},  {1, 0xbf000},  {3, 0xbe000}, {7, 0xbc000},
                                 {15, 0xb8000}, {31, 0xb0000}, {63, 0xa0000}};
    for (const auto &g : geometry)
        for (int card : {2, 4, 8, 16, 32, 64, 128, 256}) {
            joined->cardKB = card;
            r.imem[IMEM_AMC] = BYTE(0x80 | g.am);
            UINT32 bytes = UINT32(card) * 1024;
            check(joined->amcBase() == g.base, "AMC documented2KB..128KB control codes");
            check(joined->mirror(g.base - 1) == 0x40000 + bytes - 1, "AMC last card byte adjoins CE0");
            check(joined->Get_8(g.base) == 0xa5, "AMC CE0 remains physical internal RAM");
            if (g.base - bytes >= 0x80000)
                check(joined->mirror(g.base - bytes) == 0x40000, "AMC first card byte for a window inside CE0 decode");
            check(joined->mirror(0x40000) == 0x40000, "AMC preserves direct CE1 access");
            r.imem[IMEM_AMC] |= 0x40;
            check(joined->amcBase() == g.base && joined->mirror(g.base - 1) == 0x40000 + bytes - 1,
                  "AMC reserved bit6 does not change the address translation");
            r.imem[IMEM_AMC] &= 0x7f;
            check(joined->mirror(0xa8000) == 0xb8000, "AMC disabled preserves ordinary internal mirrors");
        }
    joined->cardKB = 64;
    r.imem[IMEM_AMC] = 0x8f;
    BYTE patch[] = {1, 2, 3, 4}, got[4]{};
    check(e500_write(joined.get(), 0xb7ffe, patch, 4) == 1 && joined->mem[0x4fffe] == 1 && joined->mem[0x4ffff] == 2 &&
                  joined->mem[0xb8000] == 3 && joined->mem[0xb8001] == 4,
          "AMC debugger write atomically crosses distinct card/internal banks");
    check(e500_dump(joined.get(), 0xb7ffe, got, 4) == 1 && std::equal(got, got + 4, patch),
          "AMC debugger dump follows the contiguous logical view");
    std::vector<BYTE> tooLong(98305, 0x73);
    check(!e500_write(joined.get(), 0xa8000, tooLong.data(), int(tooLong.size())) && joined->mem[0x4fffe] == 1 &&
                  joined->mem[0xb8000] == 3,
          "AMC debugger rejects a range reaching ROM before any bank is changed");
    std::vector<BYTE> wrapping(65537, 0x71);
    BYTE guard = joined->mem[0x48000];
    check(!e500_write(joined.get(), 0x80000, wrapping.data(), int(wrapping.size())) && joined->mem[0x48000] == guard,
          "AMC debugger still rejects wrapping card aliases atomically");
    BYTE ownCode[] = {0x08, 42, 0xde}; // MV A,42 / HALT; no manufacturer ROM.
    check(e500_write(joined.get(), 0xb7fff, ownCode, 3) == 1, "AMC own instruction spans the bank boundary");
    r.reg.x.p = 0xb7fff;
    r.halt = false;
    r.step();
    r.step();
    check(r.reg.r.a == 42 && r.halt && r.reg.x.p == 0xb8002 && r.imem[IMEM_AMC] == 0x8f,
          "AMC instruction/operand fetch crosses CE1/CE0 and HALT retains control");
    std::vector<BYTE> state(e500_state_size());
    check(e500_save(joined.get(), state.data(), int(state.size())) == 1, "AMC idle snapshot save");
    r.imem[IMEM_AMC] = 0;
    joined->mem[0x40000] = 0;
    check(e500_load(joined.get(), state.data(), int(state.size())) == 1 && r.imem[IMEM_AMC] == 0x8f &&
                  joined->mirror(0xa8000) == 0x40000,
          "AMC snapshot restores the control and physical memory without a format change");
    r.imem[0xfe] = 0xe3;
    r.Reset();
    check(r.imem[IMEM_AMC] == 0x0f && r.imem[0xfe] == 0xe3,
          "AMC reset disables AME, retains size bits and leaves LCC bit7 intact");
    auto absent = std::make_unique<Machine>();
    absent->cpu.imem[IMEM_AMC] = 0x8f;
    absent->Set_8(0xa8000, 0x42);
    check(absent->Get_8(0xa8000) == 0xff && absent->mem[0xb8000] == 0xff,
          "AMC absent card does not fall through to an internal-RAM mirror");
}
extern "C" void e500_set_reg(Machine *, int, UINT32);
extern "C" void e500_debug_breakpoints(Machine *, const uint32_t *, int);
extern "C" int e500_debug_run(Machine *, int, int, int);
extern "C" int e500_debug_step(Machine *);
extern "C" int e500_debug_frames(Machine *, uint32_t *, int);
extern "C" int e500_debug_call(Machine *, int, int, int);
extern "C" void e500_debug_watch_reads(Machine *, const uint32_t *, int, int);
extern "C" int e500_debug_read_hit(Machine *);
extern "C" int e500_debug_write_imem(Machine *, int, const BYTE *, int);
/// <summary>
/// LCD の点滅で作る灰色：ドットごとに、点いていた時間の割合を出す（e500_pixels_duty）。
/// </summary>
/// <remarks>
/// 何も点いていない画面、1/3 の時間点いたドット、点いたままのドット、開始行の移動、3コマに1コマだけ点く灰色をならすこと、
/// リセットのあとを確かめる。
/// </remarks>
void testGrayDuty() {
    auto m = std::make_unique<Machine>();
    auto &c = m->cpu;
    BYTE out[240 * 32];
    // CPU のサイクル数を cycle にする（時刻を進める）。
    auto at = [&](uint64_t cycle) {
        c.cycles = cycle;
    };
    at(1000);
    m->dotsResync();
    m->Set_8(0x2000, 0x3f);
    m->Set_8(0x2000, 0xc0); // both on, start line 0
    m->duty(out);
    check(out[0] == 0 && out[239] == 0, "duty: blank screen");
    // A dot on for a third of the span: x 0, y 0 is controller 2, page 0, column 0, bit 0.
    m->Set_8(0x2004, 0xb8);
    m->Set_8(0x2004, 0x40);
    m->Set_8(0x2006, 0x01);
    at(2000);
    m->Set_8(0x2004, 0x40);
    m->Set_8(0x2006, 0x00);
    at(4000);
    m->duty(out);
    check(out[0] == 85, "duty: a third of the span is 85");
    // A dot drawn once and left on shows full at the next look, not smoothed.
    m->Set_8(0x2004, 0x40);
    m->Set_8(0x2006, 0x01);
    at(6000);
    m->duty(out);
    check(out[0] == 255, "duty: a still dot is sharp");
    at(9000);
    m->duty(out);
    check(out[0] == 255 && out[1] == 0, "duty: still on");
    // The start line moved halfway: the RAM bit shows at x 0, y 0, then at x 239, y 0
    // (the right half shows lines 32..).
    // (More than BlinkSeconds later, so the dot is not counted as blinking.)
    at(300000);
    m->duty(out);
    at(303000);
    m->Set_8(0x2000, 0xc0 + 32);
    at(306000);
    m->duty(out);
    check(out[0] >= 126 && out[0] <= 129 && out[239] >= 126 && out[239] <= 129,
          "duty: the start line moves a dot to the other half");
    m->Set_8(0x2000, 0xc0);
    m->Set_8(0x2004, 0x40);
    m->Set_8(0x2006, 0x00);
    // A grey blinking on in one frame of three (11500 cycles a frame), looked at every
    // 12800 cycles (a 60 Hz screen): smoothed, it stays near a third.
    // 3コマに1コマ点く灰色を、画面のコマ（12800 サイクル）ごとに見ると、ならした値は 1/3 くらいに落ち着く。
    uint64_t t0 = 700000, frame = 11500, look = 12800, next = t0 + look;
    int lo = 255, hi = 0;
    for (uint64_t t = t0, k = 0; t < t0 + CpuHz; t += frame, k++) {
        while (next <= t) {
            at(next);
            m->duty(out);
            if (next > t0 + CpuHz / 2) {
                lo = std::min<int>(lo, out[0]);
                hi = std::max<int>(hi, out[0]);
            }
            next += look;
        }
        at(t);
        m->Set_8(0x2004, 0x40);
        m->Set_8(0x2006, k % 3 == 0 ? 0x01 : 0x00);
    }
    check(lo >= 60 && hi <= 110, "duty: a blinking grey is smoothed to about a third");
    // A reset clears the screen and the counts.
    e500_reset(m.get(), 0);
    m->duty(out);
    check(out[0] == 0, "duty: reset");
}
/// <summary>
/// 実機に近い残像：画面の更新の間隔が 4 フレームを超えても（4x の速さ）、すべての行を今の表示で数える。
/// </summary>
/// <remarks>Machine::pixelsScan を 51200 サイクルおきに2回呼び、点いたドットが 255 で出ることを確かめる。</remarks>
void testScanAfterLongGap() {
    auto m = std::make_unique<Machine>();
    auto &c = m->cpu;
    BYTE out[240 * 32];
    c.cycles = 1000;
    m->scanReset();
    m->Set_8(0x2000, 0x3f);
    m->Set_8(0x2000, 0xc0); // both on, start line 0
    c.cycles = 2000;        // x 0, y 10: controller 2, page 1, column 0, bit 2
    m->Set_8(0x2004, 0xb9);
    m->Set_8(0x2004, 0x40);
    m->Set_8(0x2006, 0x04);
    c.cycles = 2000 + 51200;
    m->pixelsScan(out); // one 60 Hz frame at 4x
    check(out[10 * 240] == 255 && out[0] == 0, "scan: a long gap counts every row with the current dots");
    c.cycles += 51200;
    m->pixelsScan(out);
    check(out[10 * 240] == 255, "scan: still on after another long gap");
}

/// <summary>
/// デバッガの API：ブレークポイント、呼び出しの記録、ステップアウト、1命令の実行、レジスタの書き込み、呼び出し。
/// </summary>
/// <remarks>
/// RAM に置いた小さなプログラム（CALL と RET、RETF）で、e500_debug_run の戻り値、e500_debug_call の CALL・CALLF、
/// 読み出しウォッチとその絞り込み、e500_debug_write_imem の範囲も確かめる。
/// </remarks>
void testDebugger() {
    auto m = std::make_unique<Machine>();
    auto &c = m->cpu;
    c.Reset();
    // B8000: CALL 8010 / NOP / HALT    B8010: MV A,5 / RET
    const BYTE code[] = {0x04, 0x10, 0x80, 0x00, 0xde};
    const BYTE sub[] = {0x08, 0x05, 0x06};
    std::copy_n(code, sizeof code, m->mem.begin() + 0xb8000);
    std::copy_n(sub, sizeof sub, m->mem.begin() + 0xb8010);
    c.reg.x.p = 0xb8000;
    c.reg.x.s = 0xbff00;
    c.imem[IMEM_IMR] = 0;
    uint32_t bp = 0xb8010;
    e500_debug_breakpoints(m.get(), &bp, 1);
    check(e500_debug_run(m.get(), 1000, 0, -1) == 2 && c.reg.x.p == 0xb8010,
          "debugger stops at a breakpoint before running it");
    uint32_t f[8]{};
    check(e500_debug_frames(m.get(), f, 2) == 1 && f[0] == 0xb8000 && f[1] == 0xb8010 && f[2] == 0xbfefe && f[3] == 0,
          "debugger records the CALL as a frame");
    check(e500_debug_run(m.get(), 1000, 0, -1) == 2, "debugger stays at the breakpoint without flag 1");
    check(e500_debug_run(m.get(), 1000, 1, 1) == 3 && c.reg.x.p == 0xb8003 && c.reg.r.a == 5 && m->frames.empty(),
          "step out returns to the caller");
    check(e500_debug_step(m.get()) == 0 && c.reg.x.p == 0xb8004, "one step runs one instruction");
    e500_set_reg(m.get(), 0, 0x177);
    e500_set_reg(m.get(), 9, 0xfb8010);
    check(c.reg.r.a == 0x77 && c.reg.x.p == 0xb8010, "registers are written masked to their width");
    e500_debug_breakpoints(m.get(), nullptr, 0);
    check(!m->isBreak(0xb8010), "breakpoints are cleared");
    uint32_t sentinel = 0xbfff2;
    e500_debug_breakpoints(m.get(), &sentinel, 1);
    check(e500_debug_call(m.get(), 0xb8010, 0xbfff2, 0) == 1 && m->frames.size() == 1, "a near call is pushed");
    check(e500_debug_run(m.get(), 1000, 0, -1) == 2 && c.reg.x.p == 0xbfff2 && c.reg.x.s == 0xbff00 &&
                  m->frames.empty(),
          "the near call returns to the sentinel");
    // A far call, as BASIC's CALL makes, returns by RETF.
    const BYTE farSub[] = {0x08, 0x09, 0x07};
    std::copy_n(farSub, sizeof farSub, m->mem.begin() + 0xb8020);
    sentinel = 0xffff2;
    e500_debug_breakpoints(m.get(), &sentinel, 1);
    check(e500_debug_call(m.get(), 0xb8020, 0xffff2, 1) == 1 && e500_debug_run(m.get(), 1000, 0, -1) == 2 &&
                  c.reg.x.p == 0xffff2 && c.reg.r.a == 9 && c.reg.x.s == 0xbff00,
          "the far call returns by RETF");
    // A read watch stops after the instruction that read the byte, through a mirror too.
    // B8030: NOP / MV A,[B9000] / NOP     (B1000 is the same byte as B9000 in 32KB)
    const BYTE reader[] = {0x00, 0x88, 0x00, 0x90, 0x0b, 0x00};
    std::copy_n(reader, sizeof reader, m->mem.begin() + 0xb8030);
    m->mem[0xb9000] = 0x5a;
    e500_debug_breakpoints(m.get(), nullptr, 0);
    uint32_t watched = 0xb1000;
    e500_debug_watch_reads(m.get(), &watched, 1, -1);
    c.reg.x.p = 0xb8030;
    c.halt = false;
    check(e500_debug_run(m.get(), 1000, 0, -1) == 4 && c.reg.x.p == 0xb8035 && c.reg.r.a == 0x5a &&
                  e500_debug_read_hit(m.get()) == 0xb9000,
          "a read watch stops after the reading instruction");
    // Filtered to reads that leave P elsewhere, this one goes by; at its own place it stops.
    e500_debug_watch_reads(m.get(), &watched, 1, 0xb8099);
    c.reg.x.p = 0xb8030;
    c.reg.r.a = 0;
    check(e500_debug_run(m.get(), 200, 0, -1) == 0 && c.reg.r.a == 0x5a,
          "a read from another place passes the filter by");
    e500_debug_watch_reads(m.get(), &watched, 1, 0xb8035);
    c.reg.x.p = 0xb8030;
    check(e500_debug_run(m.get(), 1000, 0, -1) == 4 && c.reg.x.p == 0xb8035, "a read at the filter's place stops");
    e500_debug_watch_reads(m.get(), nullptr, 0, -1);
    check(e500_debug_read_hit(m.get()) == -1 && m->readBits.empty(), "read watches are cleared");
    // The internal RAM up to PY; not the AMC and the I/O after it.
    const BYTE two[] = {0x12, 0x34};
    BYTE amc = c.imem[IMEM_AMC];
    check(e500_debug_write_imem(m.get(), 0xed, two, 2) == 1 && c.imem[0xed] == 0x12 && c.imem[0xee] == 0x34,
          "internal RAM is written up to PY");
    check(!e500_debug_write_imem(m.get(), 0xee, two, 2) && c.imem[0xee] == 0x34 && c.imem[IMEM_AMC] == amc,
          "a write reaching the AMC writes nothing");
    check(!e500_debug_write_imem(m.get(), 0xfb, two, 1) && !e500_debug_write_imem(m.get(), -1, two, 1) &&
                  !e500_debug_write_imem(m.get(), 0, two, 0),
          "I/O and bad ranges are refused");
}
// Cassette: playing pulses from outside, recording CO, snapshots, and the API's argument checks.
/// <summary>
/// カセット：外からのパルスの再生、CO の出力の記録、状態保存との関係、API の引数の確認。
/// </summary>
/// <remarks>
/// CI が SCR のビット6 で開くこと、区間の終わりのサイクルで変わること、音のモード6・7 が CI を写すこと、48kHz の音声にも出ること、
/// 再生・録音中は状態保存を断ること、状態の読み込みとリセットで記録が消えないことも見る。
/// </remarks>
void testCassetteRecorder() {
    auto recorder = std::make_unique<Machine>();
    auto &r = recorder->cpu;
    r.Reset();
    uint32_t durations[] = {13, 9, 31};
    BYTE levels[] = {1, 0, 1};
    check(e500_tape_connect(recorder.get(), 1) == 1, "cassette connection");
    check(e500_tape_load(recorder.get(), durations, levels, 3) == 1, "cassette host pulse input");
    uint32_t invalid[] = {0};
    check(!e500_tape_load(recorder.get(), invalid, levels, 1) && recorder->tape.pendingInput() == 3,
          "cassette invalid input leaves loaded waveform intact");
    check(!e500_can_save(recorder.get()) && !e500_can_load(recorder.get()),
          "pending external cassette input rejects snapshots");
    check(e500_tape_play(recorder.get()) == 1 && !(r.imem[IMEM_SSR] & 2), "CI input disabled without SCR BZ2");
    r.imem[IMEM_SCR] = 0x40;
    r.AddState(12);
    check((r.imem[IMEM_SSR] & 2) && !recorder->toneLevel(4), "enabled CI high with independent low CO mode");
    r.AddState(1);
    check(!(r.imem[IMEM_SSR] & 2), "CI changes at the pulse's exact end cycle");
    r.imem[IMEM_SCR] = 0x60;
    r.AddState(9);
    check((r.imem[IMEM_SSR] & 2) && recorder->toneLevel(6), "CO mode6 mirrors physical CI");
    r.imem[IMEM_SCR] = 0;
    r.AddState(1);
    check(!(r.imem[IMEM_SSR] & 2), "disabling input gate clears CI without rewinding playback");
    r.imem[IMEM_SCR] = 0x70;
    r.AddState(1);
    check((r.imem[IMEM_SSR] & 2) && recorder->toneLevel(7), "CO mode7 mirrors the ongoing input pulse");
    r.AddState(29);
    check(!(r.imem[IMEM_SSR] & 2) && !recorder->tape.playing(), "exhausted cassette waveform returns CI low");
    int16_t samples[8]{};
    check(e500_audio(recorder.get(), samples, 8) == 3 && samples[0] == -6000 && samples[1] == 6000 &&
                  samples[2] == 6000,
          "cassette CI monitor reaches real48kHz audio at sample cycles");
    std::vector<BYTE> saved(e500_state_size());
    check(e500_save(recorder.get(), saved.data(), int(saved.size())) == 1, "idle cassette permits snapshot");
    r.imem[IMEM_SCR] = 0;
    check(e500_tape_record(recorder.get()) == 1 && e500_can_save(recorder.get()) && e500_can_load(recorder.get()),
          "cassette recording permits snapshots");
    r.AddState(10);
    r.imem[IMEM_SCR] = 0x10;
    r.AddState(1);
    r.AddState(9);
    r.imem[IMEM_SCR] = 0;
    r.AddState(1);
    check(e500_tape_stop(recorder.get()) == 1 && (e500_tape_status(recorder.get()) & 32),
          "cassette CO output capture closes");
    check(e500_load(recorder.get(), saved.data(), int(saved.size())) == 1,
          "idle state load with external cassette output");
    e500_reset(recorder.get(), 0);
    uint32_t got[4]{};
    BYTE high[4]{};
    check(e500_tape_read(recorder.get(), got, high, 4) == 2 && got[0] == 11 && got[1] == 10 && !high[0] && high[1],
          "snapshot load and reset retain exact external output history");
    check(e500_tape_connect(nullptr, 1) == 0 && e500_tape_load(recorder.get(), nullptr, nullptr, -1) == 0 &&
                  e500_tape_read(recorder.get(), nullptr, nullptr, 1) == 0,
          "cassette public API rejects malformed buffers/counts");
}
// Cassette: tone output edges are recorded at their exact cycle, even inside long peripheral steps.
/// <summary>
/// カセット：周辺機器を一度に長く進めても、音の出力の切り替わりを正確な時刻で記録する。
/// </summary>
/// <remarks>音のモード2（2kHz）を 255 サイクルずつ2回進め、192・192・126 サイクルの区間になることを確かめる。</remarks>
void testCassetteToneCapture() {
    auto oscillator = std::make_unique<Machine>();
    oscillator->cpu.Reset();
    e500_tape_connect(oscillator.get(), 1);
    oscillator->cpu.imem[IMEM_SCR] = 0x20;
    check(e500_tape_record(oscillator.get()) == 1, "cassette records hardware tone output");
    oscillator->cpu.AddState(255);
    oscillator->cpu.AddState(255);
    e500_tape_stop(oscillator.get());
    uint32_t cycles[4]{};
    BYTE high[4]{};
    check(e500_tape_read(oscillator.get(), cycles, high, 4) == 3 && cycles[0] == 192 && cycles[1] == 192 &&
                  cycles[2] == 126 && high[0] && !high[1] && high[2],
          "2kHz cassette output records exact edges inside long peripheral steps");
}
// Cassette: pulses appended while playing follow without a gap.
/// <summary>
/// カセット：再生中にパルスを足しても、途切れずに続けて再生する。
/// </summary>
/// <remarks>e500_tape_append で足した区間が、今の区間の終わりから続き、最後の区間のちょうど終わりで再生が止まることを確かめる。</remarks>
void testCassetteStreaming() {
    auto stream = std::make_unique<Machine>();
    stream->cpu.Reset();
    stream->cpu.imem[IMEM_SCR] = 0x40;
    e500_tape_connect(stream.get(), 1);
    uint32_t duration = 13;
    BYTE high = 1;
    check(e500_tape_load(stream.get(), &duration, &high, 1) && e500_tape_play(stream.get()),
          "cassette streamed playback begins");
    stream->cpu.AddState(5);
    uint32_t more[] = {9, 31};
    BYTE levels[] = {0, 1};
    check(e500_tape_append(stream.get(), more, levels, 2) == 1,
          "append cassette pulses while the current pulse is partially consumed");
    stream->cpu.AddState(8);
    check(!(stream->cpu.imem[IMEM_SSR] & 2), "append retains the original current-pulse deadline");
    stream->cpu.AddState(9);
    check(stream->cpu.imem[IMEM_SSR] & 2, "appended pulse follows without a playback gap");
    stream->cpu.AddState(31);
    check(!stream->tape.busy(), "streamed cassette input drains at its exact final cycle");
}
// Cassette remote: the CE-126P's motor codes start and stop the deck.
/// <summary>
/// カセットのリモート：CE-126P のモーターのコードでデッキを動かし、止める。
/// </summary>
/// <remarks>
/// 8ビットそろったコード 10h・00h だけがモーターを変えること、止まったモーターが区間の途中で再生を止めること、
/// プリンタを外すとモーターが止まること、状態の読み込みとリセットではモーターとリモートの設定が戻らないことを確かめる。
/// </remarks>
void testCassetteRemote() {
    auto remote = std::make_unique<Machine>();
    auto &r = remote->cpu;
    r.Reset();
    // 11ピンの XOUT（SCR）・BUSY（EOL）・DOUT（EOH）をポートに書き、1 サイクル進める。
    auto pins = [&](bool xout, bool busy, bool data) {
        r.imem[IMEM_SCR] = xout ? 0x10 : 0;
        r.imem[IMEM_EOL] = busy ? 0x40 : 0;
        r.imem[IMEM_EOH] = data ? 4 : 0;
        r.AddState(1);
    };
    // ROM のようにデバイスコード value の下位 bits ビットを送る（XOUT を上げ、ビットごとに BUSY を上げ下げし、XOUT を下げる）。
    auto device = [&](BYTE value, int bits = 8) {
        pins(true, false, false);
        for (int n = 0; n < bits; n++) {
            pins(true, true, (value >> n) & 1);
            pins(true, false, false);
        }
        pins(false, false, false);
    };
    check(!e500_tape_remote(nullptr, 1) && !e500_tape_remote(remote.get(), 2),
          "cassette remote API validates machine and boolean");
    check(e500_tape_connect(remote.get(), 1) && e500_tape_remote(remote.get(), 1), "cassette remote cable configured");
    uint32_t durations[] = {1000, 1000};
    BYTE levels[] = {1, 0};
    check(e500_tape_load(remote.get(), durations, levels, 2) && e500_tape_play(remote.get()),
          "remote playback armed before motor start");
    r.imem[IMEM_SCR] = 0x40;
    r.AddState(200);
    check(!(r.imem[IMEM_SSR] & 2) && (e500_tape_status(remote.get()) & 0xca) == 0x4a,
          "stopped remote motor retains pending input and keeps CI low");
    check(!e500_tape_remote(remote.get(), 0) && !e500_can_save(remote.get()),
          "armed remote playback rejects configuration and snapshot rollback");
    device(0x10, 7);
    check(!remote->printer.remoteMotor, "partial motor code does not start deck");
    device(0x10);
    check(remote->printer.remoteMotor && (e500_tape_status(remote.get()) & 128),
          "complete10h starts external cassette motor");
    r.imem[IMEM_SCR] = 0x40;
    r.AddState(5);
    check(r.imem[IMEM_SSR] & 2, "remote motor advances actual CI waveform");
    device(0x41);
    check(remote->printer.remoteMotor, "another device code retains cassette motor");
    device(0x00);
    check(!remote->printer.remoteMotor && !(e500_tape_status(remote.get()) & 128), "complete00h stops cassette motor");
    r.imem[IMEM_SCR] = 0x40;
    r.AddState(200);
    check(!(r.imem[IMEM_SSR] & 2) && remote->tape.pendingInput() == 2,
          "stopped motor freezes a partially consumed input pulse");
    device(0x10);
    r.imem[IMEM_SCR] = 0x40;
    r.AddState(1);
    check(r.imem[IMEM_SSR] & 2, "motor restart resumes retained pulse");
    e500_printer_connect(remote.get(), 0);
    check(!remote->printer.remoteMotor && !(r.imem[IMEM_SSR] & 2) && !(e500_tape_status(remote.get()) & 128),
          "unplugged CE126P stops motor and immediately clears CI");
    device(0x10);
    check(!remote->printer.remoteMotor, "disconnected adapter ignores complete motor code");
    e500_printer_connect(remote.get(), 1);
    device(0x10);
    check(remote->printer.remoteMotor, "reconnected adapter accepts next motor command");
    e500_tape_stop(remote.get());
    e500_tape_load(remote.get(), nullptr, nullptr, 0);
    std::vector<BYTE> saved(e500_state_size());
    check(e500_save(remote.get(), saved.data(), int(saved.size())) == 1, "idle remote motor allows CPU snapshot");
    device(0x00);
    check(e500_load(remote.get(), saved.data(), int(saved.size())) == 1,
          "CPU snapshot reload with external motor stopped");
    check(!remote->printer.remoteMotor && !(e500_tape_status(remote.get()) & 128),
          "CPU snapshot does not rewind physical motor state");
    device(0x10);
    e500_reset(remote.get(), 0);
    check(remote->printer.remoteMotor && (e500_tape_status(remote.get()) & 0xc0) == 0xc0,
          "CPU reset preserves powered external motor and cable preference");
}
// The UART: sending, receiving, waiting on RR, parity and overrun.
/// <summary>
/// UART：送信、受信、RR による待ち、パリティ、オーバーラン。
/// </summary>
/// <remarks>
/// UCR から1文字の時間を求めること、HALT・電源 OFF の間は止まること、RxD を読むと RXR が落ちること、7 ビットの受信、
/// 状態保存してよいかの判定、UART を止めたときの状態も確かめる。
/// </remarks>
void testUart() {
    auto uart = std::make_unique<Machine>();
    auto &u = uart->cpu;
    u.Reset();
    uart->serial.connect(true, true, true, false);
    u.Set_i8(0xf7, 0x6c, 0); // 9600, no parity, eight bits, one stop.
    auto frame = uart->serial.frameCycles(0x6c);
    check(frame == 800, "UART frame duration derives from UCR and CPU clock");
    u.Set_i8(0xfa, 'A', 0);
    check(!(u.imem[0xf8] & 8), "UART TX holding register becomes occupied");
    uart->serial.tick(1, true, u.imem);
    check((u.imem[0xf8] & 0x18) == 8 && (u.imem[0xfc] & 0x10), "UART holding-to-shifter and TX interrupt");
    auto remaining = uart->serial.txCycles;
    uart->serial.tick(1000, false, u.imem);
    check(uart->serial.txCycles == remaining, "UART stops its clock during HALT/OFF");
    uart->serial.tick(frame, true, u.imem);
    BYTE out = 0;
    check(uart->serial.receive(&out, 1) == 1 && out == 'A' && (u.imem[0xf8] & 0x18) == 0x18,
          "UART framed transmit completes");
    BYTE incoming = 'B';
    check(uart->serial.inject(&incoming, 1) == 1, "UART host input accepted");
    uart->serial.tick(frame * 3, true, u.imem);
    check(!(u.imem[0xf8] & 0x20) && uart->serial.pending() == 1 && !(uart->serial.status(u.imem) & 4),
          "UART host waits while the machine's RR is down");
    u.imem[0xf1] |= 0x60; // ER and RR up, as OPEN "COM:" leaves them.
    check((uart->serial.status(u.imem) & 0x61) == 0x61, "UART status reports plugged in, ER and RR");
    uart->serial.tick(0, true, u.imem);
    check((uart->serial.status(u.imem) & 4), "UART host starts a character once RR is up");
    u.imem[0xf1] &= uint8_t(~0x20);
    uart->serial.tick(frame - 1, true, u.imem);
    check(!(u.imem[0xf8] & 0x20), "UART does not deliver an incomplete frame");
    uart->serial.tick(1, true, u.imem);
    check((u.imem[0xf8] & 0x20) && (u.imem[0xfc] & 0x20), "UART RX ready and interrupt");
    check(u.Get_i8(0xf9, 0) == 'B', "UART RXD read returns received byte");
    uart->serial.tick(1, true, u.imem);
    check(!(u.imem[0xf8] & 0x20), "UART RXD read clears RXR after the instruction");
    u.imem[0xf1] |= 0x20;
    u.Set_i8(0xf7, 0x6e, 0);
    incoming = 0xff;
    uart->serial.inject(&incoming, 1, 1);
    uart->serial.tick(uart->serial.frameCycles(0x6e), true, u.imem);
    check(u.imem[0xf9] == 0x7f && (u.imem[0xf8] & 1), "UART seven-bit receive and parity status");
    incoming = 'C';
    uart->serial.inject(&incoming, 1);
    check(!uart->serial.quiescent(u.imem), "UART in-flight host input cannot be snapshotted");
    u.imem[0xf1] &= uint8_t(~0x20);
    check(uart->serial.quiescent(u.imem), "UART input held off by RR down does not block snapshots");
    u.imem[0xf1] |= 0x20;
    uart->serial.tick(uart->serial.frameCycles(0x6e), true, u.imem);
    check(u.imem[0xf8] & 2, "UART unread receive reports overrun");
    u.Set_i8(0xf7, 0, 0);
    check((u.imem[0xf8] & 0x3f) == 0x18, "UART disabled control resets its status");
}
// ROM sizes and each model's memory map, RAM capacities, debugger writes and reads, a peek, and a run of prefixes.
/// <summary>
/// ROM の大きさと機種ごとのメモリの配置、RAM の容量、デバッガの書き込みと読み出し、バスの読み出し、連続するプリフィクス。
/// </summary>
/// <remarks>
/// メーカーの ROM は使わず、決まった値で埋めた 256KB・384KB のイメージで e500_create・e500_create_config を確かめる。
/// </remarks>
void testRomMaps() {
    std::vector<BYTE> mainRom(256 * 1024, 0x5a), familyRom(384 * 1024, 0xff);
    mainRom[mainRom.size() - 3] = 0x34;
    mainRom[mainRom.size() - 2] = 0x12;
    mainRom[mainRom.size() - 1] = 0x0c;
    std::fill(familyRom.begin(), familyRom.begin() + 128 * 1024, 0xa5);
    std::copy(mainRom.begin(), mainRom.end(), familyRom.begin() + 128 * 1024);
    check(e500_create(mainRom.data(), int(mainRom.size()) - 1) == nullptr, "reject unsupported ROM size");
    std::unique_ptr<Machine, void (*)(Machine *)> e500(e500_create(mainRom.data(), int(mainRom.size())), e500_destroy);
    check(e500 && e500->romKB == 256 && e500->Get_8(0x20000) == 0xff && e500->Get_8(0xc0000) == 0x5a,
          "PC-E500 ROM map");
    std::unique_ptr<Machine, void (*)(Machine *)> e650(e500_create(familyRom.data(), int(familyRom.size())),
                                                       e500_destroy);
    check(e650 && e650->romKB == 384 && e650->internalKB == 64 && e650->Get_8(0x20000) == 0xa5 &&
                  e650->Get_8(0x3ffff) == 0xa5 && e650->Get_8(0xc0000) == 0x5a,
          "PC-E650/U6000 split ROM map");
    check(e650->cpu.reg.x.p == 0xc1234, "PC-E650/U6000 reset vector comes from CE2 ROM");
    e650->Set_8(0x20000, 0);
    e650->Set_8(0xc0000, 0);
    check(e650->Get_8(0x20000) == 0xa5 && e650->Get_8(0xc0000) == 0x5a,
          "both internal ROM regions are write protected");
    std::unique_ptr<Machine, void (*)(Machine *)> configured(
            e500_create_config(familyRom.data(), int(familyRom.size()), 256, 128), e500_destroy);
    check(configured && configured->internalKB == 256 && configured->cardKB == 128,
          "PC-E650/U6000 accepts the 628128 expansion to 256KB");
    for (int kb : {64, 128, 256}) {
        std::unique_ptr<Machine, void (*)(Machine *)> sized(
                e500_create_config(familyRom.data(), int(familyRom.size()), kb, 0), e500_destroy);
        check(sized && sized->internalKB == kb, "PC-E650/U6000 internal RAM capacity");
    }
    for (int kb : {8, 16, 32})
        check(e500_create_config(familyRom.data(), int(familyRom.size()), kb, 0) == nullptr,
              "PC-E650/U6000 rejects capacities below its two 62256 sockets");
    // The PC-E500S packs its ROM the same way, but its model code (FFFF1h) is 3
    // and it has one 62256, so it starts with 32KB and takes the E500's sizes.
    std::vector<BYTE> e500sRom(familyRom);
    e500sRom[e500sRom.size() - 15] = 3;
    std::unique_ptr<Machine, void (*)(Machine *)> e500s(e500_create(e500sRom.data(), int(e500sRom.size())),
                                                        e500_destroy);
    check(e500s && e500s->romKB == 384 && e500s->standardKB == 32 && e500s->internalKB == 32 &&
                  e500s->Get_8(0x20000) == 0xa5,
          "PC-E500S: split ROM map, 32KB internal RAM");
    for (int kb : {8, 16, 32, 64, 128, 256}) {
        std::unique_ptr<Machine, void (*)(Machine *)> sized(
                e500_create_config(e500sRom.data(), int(e500sRom.size()), kb, 0), e500_destroy);
        check(sized && sized->internalKB == kb, "PC-E500S internal RAM capacity");
    }
    configured->Set_8(0x80000, 0x81);
    check(configured->Get_8(0x80000) == 0x81 && configured->Get_8(0xbffff) != 0x81,
          "256KB internal RAM reaches 80000 without mirroring");
    // Debugger writes land in RAM only, through the mirrors, and all or nothing.
    BYTE patch[4] = {1, 2, 3, 4}, back[4] = {};
    check(e500_write(configured.get(), 0xbfffe, patch, 2) && configured->Get_8(0xbfffe) == 1 &&
                  configured->Get_8(0xbffff) == 2,
          "debugger write into internal RAM");
    check(e500_write(configured.get(), 0x7fffe, patch, 2) && configured->Get_8(0x5fffe) == 1 &&
                  configured->Get_8(0x40000 + 128 * 1024 - 1) == 2,
          "debugger write through the card mirror");
    check(!e500_write(configured.get(), 0xbffff, patch, 2) && configured->Get_8(0xc0000) == 0x5a &&
                  configured->Get_8(0xbffff) == 2,
          "debugger write that reaches ROM is refused whole");
    check(!e500_write(configured.get(), 0x10000, patch, 1) && !e500_write(configured.get(), 0xfffff, patch, 2),
          "debugger write refuses unmapped space and the end of memory");
    check(e500_dump(configured.get(), 0xbfffe, back, 2) && back[0] == 1 && back[1] == 2,
          "debugger dump reads the written bytes");
    // A write longer than the RAM it lands in would wrap round the mirror
    // over its own start: refused whole.
    // RAM より長い書き込みは、ミラーで折り返して自分の先頭を上書きするので、全体を断る。
    std::vector<BYTE> big(130 * 1024, 0x77);
    check(!e500_write(configured.get(), 0x40000, big.data(), int(big.size())) && configured->Get_8(0x40000) != 0x77,
          "debugger write longer than the card is refused");
    // A peek changes nothing: a write port of the LCD is not written, the
    // data port does not move its column, and the watch is not counted.
    // バスの読み出しは何も変えない（LCD に書かない、桁を進めない、ウォッチに数えない）。
    auto lcdBefore = configured->lcd[0];
    configured->watchAddr = 0xbfffe;
    configured->watchHits = 0;
    e500_peek(configured.get(), 0x2002);
    e500_peek(configured.get(), 0x200b);
    e500_peek(configured.get(), 0xbfffe);
    check(configured->lcd[0].ram == lcdBefore.ram && configured->lcd[0].column == lcdBefore.column &&
                  configured->watchHits == 0,
          "a peek changes nothing");
    // A run of prefix bytes is no deeper a call for every byte: a page of
    // them (a runaway into '0'-'7') runs as long as asked and comes back.
    // プリフィクスが続いても呼び出しは深くならない（ページいっぱいでも、指定の時間だけ動いて戻る）。
    for (UINT32 a = 0x80000; a < 0xc0000; a++)
        configured->mem[a] = 0x30;
    configured->cpu.reg.x.p = 0xb8000;
    configured->cpu.halt = configured->cpu.off = false;
    configured->cpu.imem[IMEM_IMR] = 0;
    check(e500_run(configured.get(), 200000) == 0 && configured->cpu.prefixed &&
                  (configured->cpu.reg.x.p & 0xf0000) == 0xb0000,
          "a page of prefix bytes runs without a call per byte");
}
// A CE-140F command packet: the bytes and their 8-bit sum.
/// <summary>
/// CE-140F のコマンドのパケット：バイト列と、その 8 ビットの和。
/// </summary>
/// <param name="b">コマンドのバイト列。</param>
/// <returns>b の末尾に、全バイトの和の下位8ビットを足したもの。</returns>
std::vector<BYTE> withChecksum(std::vector<BYTE> b) {
    BYTE sum = 0;
    for (auto v : b)
        sum += v;
    b.push_back(sum);
    return b;
}
// A CE-140F command with a file name, X: and the 8.3 name padded with spaces.
/// <summary>
/// ファイル名を持つ CE-140F のコマンド：X: と、空白で埋めた 8.3 の名前。
/// </summary>
/// <param name="cmd">コマンドの番号。</param>
/// <param name="stem">名前（8 文字に空白で埋める）。</param>
/// <param name="ext">拡張子（"." と合わせて 12 文字になるよう空白で埋める）。</param>
/// <returns>cmd、'X'、':'、12 文字の名前の 15 バイト（チェックサムは付けない）。</returns>
std::vector<BYTE> fileCommand(BYTE cmd, std::string stem, std::string ext = "BAS") {
    std::vector<BYTE> b{cmd, 'X', ':'};
    stem.resize(8, ' ');
    stem += '.';
    stem += ext;
    stem.resize(12, ' ');
    b.insert(b.end(), stem.begin(), stem.end());
    return b;
}
// The drive's fixes of the 2026-11 review, on a disk mounted at path.
/// <summary>
/// 2026-11 のレビューで直した CE-140F の動き（path のフォルダをディスクにして確かめる）。
/// </summary>
/// <remarks>
/// APPEND・PRINT#・CLOSE、CR だけの行末、テキストの SAVE、256 バイトちょうどの LOAD、拡張子のない名前とデバイス名、
/// 各エラーの状態のバイト、書き込み禁止、FILES・LOAD・INIT と小文字の名前を確かめる。
/// </remarks>
/// <param name="disk">確かめるドライブ（このテストの中で接続し直す）。</param>
/// <param name="path">ディスクにするフォルダ（TEST.BAS がある）。</param>
void testCe140fReviewFixes(Ce140f &disk, const std::filesystem::path &path) {
    namespace fs = std::filesystem;
    check(disk.mount(path.c_str(), false), "CE140F mounted for the review checks");
    // OPEN のパケット（名前、モード、ファイル番号）を送り、応答を返す。
    auto opened = [&](std::string stem, std::string ext, BYTE mode, BYTE number) {
        auto b = fileCommand(0x03, stem, ext);
        b.push_back(mode);
        b.push_back(number);
        return disk.command(withChecksum(b));
    };
    // APPEND to a missing file starts it; PRINT# is kept until CLOSE, which writes it once.
    check(opened("LOG", "TXT", 3, 2) == std::vector<BYTE>{0} && fs::exists(path / "LOG.TXT"),
          "APPEND to a missing file creates it");
    check(disk.command(withChecksum({0x15, 2})) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({'H', 'I', 13, 10, 0})) == std::vector<BYTE>{0},
          "PRINT# a line");
    check(fs::file_size(path / "LOG.TXT") == 0, "PRINT# is kept until CLOSE");
    check(disk.command(withChecksum({0x04, 2})) == std::vector<BYTE>{0} && fs::file_size(path / "LOG.TXT") == 4,
          "CLOSE writes what PRINT# kept");
    // PRINT# past 1MB is refused, and CLOSE still writes the lines before it.
    {
        const std::vector<BYTE> ok{0}, full{0x34};
        std::vector<BYTE> block(250, 'A');
        block.push_back(0);
        bool taken = opened("LONG", "TXT", 2, 2) == ok;
        size_t kept = 0;
        for (; kept + 250 <= 1024 * 1024; kept += 250)
            taken = taken && disk.command(withChecksum({0x15, 2})) == ok && disk.command(withChecksum(block)) == ok;
        disk.command(withChecksum({0x15, 2}));
        check(taken && disk.command(withChecksum(block)) == full, "PRINT# past 1MB");
        check(disk.command(withChecksum({0x04, 2})) == ok && fs::file_size(path / "LONG.TXT") == kept,
              "CLOSE after PRINT# past 1MB keeps the lines before it");
        fs::remove(path / "LONG.TXT");
    }
    // A line ends at a CR with no LF after it.
    std::ofstream(path / "CR.TXT", std::ios::binary) << "A\rB\r";
    check(opened("CR", "TXT", 1, 3) == std::vector<BYTE>{0}, "OPEN a file with CR line ends");
    auto line = disk.command(withChecksum({0x14, 3}));
    check(line.size() == 6 && line[1] == 'A' && line[2] == 13, "INPUT# ends a line at a lone CR");
    disk.command(withChecksum({0x04, 3}));
    // A text SAVE is written once, at its end.
    check(disk.command(withChecksum(fileCommand(0x10, "ASCII", "TXT"))) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x16, 1})) == std::vector<BYTE>{0},
          "text SAVE begins");
    check(disk.command(withChecksum({'1', '0', ' ', 'E', 'N', 'D', 13, 10})) == std::vector<BYTE>{0} &&
                  !fs::exists(path / "ASCII.TXT"),
          "text SAVE keeps its lines until the end");
    check(disk.command(withChecksum({0x16, 1})) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x1a})) == std::vector<BYTE>{0} && fs::file_size(path / "ASCII.TXT") == 8,
          "text SAVE writes the file at its end");
    // A LOAD body of exactly 256 bytes has its checksum once.
    {
        std::ofstream f(path / "B256.BIN", std::ios::binary);
        for (int i = 0; i < 256; i++)
            f.put(char(i));
    }
    check(disk.command(withChecksum(fileCommand(0x0e, "B256", "BIN"))).size() > 1, "LOAD of 256 bytes begins");
    check(disk.command(withChecksum({0x0f, 1})).size() == 1 + 256 + 1 + 1, "a 256-byte body sends its checksum once");
    // No extension, and names that only look like devices.
    check(disk.command(withChecksum(fileCommand(0x10, "PROG", ""))) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x11, 0, 1, 0, 0})) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x41})) == std::vector<BYTE>{0} && fs::exists(path / "PROG"),
          "SAVE with no extension");
    check(disk.command(withChecksum(fileCommand(0x10, "COMP"))) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x11, 0, 1, 0, 0})) == std::vector<BYTE>{0} &&
                  disk.command(withChecksum({0x42})) == std::vector<BYTE>{0},
          "COMP is not a device name");
    check(disk.command(withChecksum(fileCommand(0x10, "COM1"))) == std::vector<BYTE>{0x31}, "COM1 is a device name");
    // Every error is a status the ROM makes a BASIC error of: FFh, and
    // anything below 10h, pass for success there.
    // エラーは、ROM が BASIC のエラーにする状態で返す（FFh と 10h 未満は成功とみなされる）。
    // 名前を2つ持つコマンド（NAME・COPY）を送り、応答を返す。
    auto two = [&](BYTE cmd, std::string from, std::string to) {
        auto b = fileCommand(cmd, from), c = fileCommand(0, to);
        b.insert(b.end(), c.begin() + 1, c.end());
        return disk.command(withChecksum(b));
    };
    const std::vector<BYTE> done{0}, notFound{0x32}, isProtected{0x33}, full{0x34}, nameError{0x35}, mode{0x3e},
            io{0x40};
    check(opened("NONE", "DAT", 1, 2) == notFound &&
                  disk.command(withChecksum(fileCommand(0x0e, "NONE"))) == notFound &&
                  disk.command(withChecksum(fileCommand(0x0a, "NONE"))) == notFound,
          "OPEN, LOAD and KILL of a missing file");
    check(two(0x0b, "NONE", "NEW") == notFound && two(0x0d, "NONE", "NEW") == notFound,
          "NAME and COPY of a missing file");
    check(two(0x0b, "TEST", "COMP") == nameError && two(0x0b, "TEST", "COM1") == nameError &&
                  fs::exists(path / "TEST.BAS"),
          "NAME to a name taken, or one that cannot be used");
    auto attribute = fileCommand(0x0c, "NONE");
    attribute.push_back('P');
    attribute.push_back(1);
    check(disk.command(withChecksum(attribute)) == notFound, "SET of a missing file");
    fs::create_directory(path / "SUB");
    check(disk.command(withChecksum(fileCommand(0x0a, "SUB", ""))) == notFound && fs::exists(path / "SUB"),
          "KILL leaves a folder alone");
    fs::remove(path / "SUB");
    check(opened("CR", "TXT", 1, 2) == done && disk.command(withChecksum({0x15, 2})) == mode,
          "PRINT# to a file open for INPUT");
    check(opened("OUT", "TXT", 2, 3) == done && disk.command(withChecksum({0x13, 3})) == mode,
          "INPUT# from a file open for OUTPUT");
    disk.command(withChecksum({0x04, 0xff}));
    fs::remove(path / "OUT.TXT");
    check(disk.command(withChecksum({0x13, 2})) == io && disk.command(withChecksum({0x7f, 0})) == io,
          "a file not open, and a command there is not");
    check(disk.command(withChecksum(fileCommand(0x10, "BIG"))) == done &&
                  disk.command(withChecksum({0x11, 0, 1, 0, 0x20})) == full && disk.canSnapshot(),
          "SAVE too large for the disk ends there");
    {
        std::ofstream f(path / "EMPTY.BAS");
    }
    check(disk.command(withChecksum(fileCommand(0x0e, "EMPTY"))).size() > 1 &&
                  disk.command(withChecksum({0x17, 1})) == io && disk.canSnapshot(),
          "LOAD past the end of a file");
    fs::remove(path / "EMPTY.BAS");
    check(disk.mount(path.c_str(), true) && opened("NEW", "TXT", 2, 2) == isProtected &&
                  opened("CR", "TXT", 3, 2) == isProtected &&
                  disk.command(withChecksum(fileCommand(0x10, "NEW"))) == isProtected &&
                  two(0x0b, "TEST", "NEW") == isProtected && two(0x0d, "TEST", "NEW") == isProtected &&
                  disk.command(withChecksum({0x08})) == isProtected &&
                  disk.command(withChecksum({0x09})) == isProtected,
          "a write-protected disk");
    check(disk.mount(path.c_str(), false), "CE140F mounted again");
    // FILES lists PROG and COMP.BAS though a name outside the code page sits beside them.
    std::ofstream(path / fs::u8path("\xe2\x98\x83.TXT")) << "x";
    std::ofstream(path / "lower.bas") << "x";
    auto listed = disk.command(withChecksum(fileCommand(0x05, "????????", "???")));
    // LOG.TXT CR.TXT ASCII.TXT B256.BIN PROG COMP.BAS LOWER.BAS TEST.BAS
    check(listed.size() == 3 && listed[1] == 8, "FILES lists the disk past a name it cannot show");
    // A small-letter name copied from a PC is read by the name FILES shows.
    auto small = disk.command(withChecksum(fileCommand(0x0e, "LOWER", "BAS")));
    check(small.size() > 1 && small[0] == 0 && small[2] == 1, "LOAD finds a lower-case file");
    // INIT clears what FILES shows, lower-case names included.
    check(disk.command(withChecksum({0x09})) == std::vector<BYTE>{0} && !fs::exists(path / "lower.bas") &&
                  !fs::exists(path / "PROG"),
          "INIT clears lower-case and extensionless names");
    fs::remove(path / fs::u8path("\xe2\x98\x83.TXT"));
}
// CE-140F: a folder as the disk, driven by command packets given directly.
/// <summary>
/// CE-140F：フォルダをディスクとして、コマンドのパケットを直接与えて確かめる。
/// </summary>
/// <remarks>
/// 一時フォルダを作り、チェックサムの誤り、SAVE・LOAD、FILES のパターン、フォルダの外を指す名前、開けないフォルダ、
/// 書き込み禁止、本体の RESET を確かめ、最後に <see cref="testCe140fReviewFixes"/> を呼ぶ。作ったファイルとフォルダは消す。
/// </remarks>
void testCe140fDisk() {
    namespace fs = std::filesystem;
    auto path = fs::temp_directory_path() /
                ("pce500-native-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    Ce140f disk;
    check(disk.mount(path.c_str(), false), "CE140F mount");
    check(disk.command({5, 0}) == std::vector<BYTE>{0x40}, "CE rejects checksum mismatch");
    check(disk.command(withChecksum(fileCommand(0x10, "TEST"))) == std::vector<BYTE>{0}, "SAVE filename");
    check(!disk.canSnapshot(), "SAVE context prevents inconsistent snapshots");
    check(disk.command(withChecksum({0x11, 0, 3, 0, 0})) == std::vector<BYTE>{0}, "SAVE size");
    check(disk.command(withChecksum({0x41, 0x42, 0x43})) == std::vector<BYTE>{0}, "SAVE commit");
    check(fs::file_size(path / "TEST.BAS") == 3, "SAVE creates disk file");
    check(disk.command(withChecksum(fileCommand(0x0e, "TEST"))) == std::vector<BYTE>({0, 32, 3, 0, 0, 35}),
          "LOAD size response");
    check(disk.command(withChecksum({0x17, 1})) == std::vector<BYTE>({0, 65, 65}), "LOAD first byte");
    check(disk.command(withChecksum({0x0f, 1})) == std::vector<BYTE>({0, 66, 67, 133, 0}), "LOAD stream checksums");
    {
        // FILES "X:" comes as ????????.???, padded to the 8.3 fields: a ?
        // stands for a space too, so short names are listed (they were not).
        // FILES の ? は空白にも合う：短い名前も一覧に出る。* はその欄の残りすべてに合う。
        std::ofstream(path / "A.BAS") << "1";
        std::ofstream(path / "LONGNAME.TXT") << "1";
        check(disk.command(withChecksum(fileCommand(0x05, "????????", "???"))) == std::vector<BYTE>({0, 3, 3}),
              "FILES ????????.??? lists short names");
        check(disk.command(withChecksum({0x06})) ==
                      std::vector<BYTE>({0, 'X', ':', 'A', ' ', ' ', ' ', ' ', ' ', ' ', ' ', '.', 'B', 'A', 'S', ' ',
                                         BYTE(0 + 'X' + ':' + 'A' + 7 * ' ' + '.' + 'B' + 'A' + 'S' + ' ')}),
              "FILES first name, padded");
        check(disk.command(withChecksum(fileCommand(0x05, "*", "BAS"))) == std::vector<BYTE>({0, 2, 2}), "FILES *.BAS");
        check(disk.command(withChecksum(fileCommand(0x05, "T???", "???"))) == std::vector<BYTE>({0, 1, 1}),
              "FILES T???.??? matches TEST");
        check(disk.command(withChecksum(fileCommand(0x05, "T??", "???"))) == std::vector<BYTE>({0, 0, 0}),
              "FILES T??.??? does not match TEST");
        fs::remove(path / "A.BAS");
        fs::remove(path / "LONGNAME.TXT");
    }
    auto bad = fileCommand(0x10, "..\\EVIL");
    check(disk.command(withChecksum(bad)) == std::vector<BYTE>{0x31}, "CE rejects path traversal");
    {
        // A folder that cannot be opened (here a file) leaves the drive on the
        // one it had, with its open file still open.
        // 開けないフォルダを指定しても、それまでのフォルダとファイルのまま。
        auto open = fileCommand(0x03, "TEST");
        open.push_back(1);
        open.push_back(2);
        check(disk.command(withChecksum(open)) == std::vector<BYTE>{0}, "CE140F file open before a bad mount");
        check(!disk.mount((path / "TEST.BAS").c_str(), false), "CE140F refuses a file as its folder");
        check((disk.status() & 1) && !disk.canSnapshot() && disk.command(withChecksum({0x1b, 2})).size() == 5,
              "CE140F keeps its folder and open file after a refused mount");
        check(disk.command(withChecksum({0x04, 0xff})) == std::vector<BYTE>{0} && disk.canSnapshot(),
              "CE140F closes the file");
    }
    disk.mount(path.c_str(), true);
    check(disk.command(withChecksum(fileCommand(0x0a, "TEST"))) == std::vector<BYTE>{0x33} &&
                  fs::exists(path / "TEST.BAS"),
          "write protection enforces KILL");
    {
        // The machine's RESET closes the drive's files and transfer: BASIC
        // has no file number left to close them with.
        // 本体の RESET で、CE-140F の開いたファイルと転送も閉じる（接続はそのまま）。
        auto r = std::make_unique<Machine>();
        check(r->disk.mount(path.c_str(), false), "CE140F mounted in a machine");
        auto open = fileCommand(0x03, "TEST");
        open.push_back(1);
        open.push_back(2);
        check(r->disk.command(withChecksum(open)) == std::vector<BYTE>{0} &&
                      r->disk.command(withChecksum(fileCommand(0x10, "NEW"))) == std::vector<BYTE>{0} &&
                      !e500_can_save(r.get()),
              "CE140F file open and SAVE under way");
        e500_reset(r.get(), 0);
        check(e500_can_save(r.get()) && (r->disk.status() & 1),
              "RESET closes the CE140F's files and transfer, mounted still");
        r->disk.mount(nullptr, false);
    }
    testCe140fReviewFixes(disk, path);
    // Only the specifically created file and empty test directory are removed.
    fs::remove(path / "TEST.BAS");
    fs::remove(path);
}
// The ROM's side of the CE-126P bus: a device code with XOUT high,
// then data bytes with XOUT low, each bit LSB first on a BUSY strobe.
// A CE-140F with a folder shares the bus, as it does in the machine.
/// <summary>
/// CE-126P のバスを ROM の側から動かす。CE-140F もフォルダをつないで同じバスに置く（本体と同じ）。
/// </summary>
/// <remarks>テストの各段階はメンバー関数で、<see cref="testCe140fBesidePrinter"/> が決まった順に呼ぶ（前の段階の状態を引き継ぐ）。</remarks>
struct PrinterBusTest {
    /// <summary>CE-140F のディスクにするフォルダ。</summary>
    std::filesystem::path path;
    /// <summary>確かめるプリンタ。</summary>
    Ce126p p;
    /// <summary>同じバスに置くディスクドライブ。</summary>
    Ce140f disk;
    /// <summary>ROM が出している XOUT。</summary>
    bool xout = false;
    /// <summary>今の CPU のサイクル数（tick ごとに 100 進む）。</summary>
    uint64_t now = 0;
    /// <summary>XOUT が High の間に、プリンタが ACK を下げているのに CE-140F が ACK を上げていたことがあるか。</summary>
    bool apart = false;

    /// <summary>
    /// バスを作る。
    /// </summary>
    /// <param name="folder">CE-140F のディスクにするフォルダ（接続は呼ぶ側がする）。</param>
    explicit PrinterBusTest(std::filesystem::path folder) : path(std::move(folder)) {}

    /// <summary>
    /// 100 サイクル進め、今の XOUT と、BUSY・DOUT を両方の機器に渡す。
    /// </summary>
    /// <param name="busy">BUSY。</param>
    /// <param name="bit">DOUT（CE-140F にはデータ線のビット2として渡す）。</param>
    void tick(bool busy, bool bit) {
        now += 100;
        p.tick(now, xout, busy, bit);
        disk.tick(now, xout, busy, bit ? 4 : 0);
        // The printer answers every code; the disk only codes whose first
        // bit is 1, as 41h's. It never holds the wired-OR ACK up where the
        // printer has let it down.
        apart |= xout && disk.ack && !p.ack;
    }
    /// <summary>
    /// 1ビットを送る：DOUT を bit にして、BUSY を下げ・上げ・下げる。
    /// </summary>
    /// <param name="bit">送るビット。</param>
    void strobe(bool bit) {
        tick(false, bit);
        tick(true, bit);
        tick(false, bit);
    }
    /// <summary>
    /// ROM のようにデバイスコードを送る：XOUT を上げ、LSB から8ビットを送り、XOUT を下げる。
    /// </summary>
    /// <remarks>各ビットの前に、プリンタが ACK を上げていることを確かめる。</remarks>
    /// <param name="code">デバイスコード。</param>
    void device(BYTE code) {
        xout = true;
        tick(false, false);
        for (int i = 0; i < 8; i++) {
            check(p.ack, "CE126P ready for a device bit");
            strobe(code >> i & 1);
        }
        xout = false;
        tick(false, false);
    }
    /// <summary>
    /// 印字データの1バイトを、LSB から8ビット送る（XOUT はそのまま）。
    /// </summary>
    /// <param name="b">送るバイト。</param>
    void data(BYTE b) {
        for (int i = 0; i < 8; i++)
            strobe(b >> i & 1);
    }
    // One nibble of a CE-140F transfer on the data lines, BUSY as given.
    /// <summary>
    /// CE-140F の転送の 4 ビットを、BUSY を指定してデータ線に出す。
    /// </summary>
    /// <remarks>100 サイクル進める。プリンタには DOUT を 0 として渡す。</remarks>
    /// <param name="busy">BUSY。</param>
    /// <param name="v">データ線の 4 ビット。</param>
    void nibble(bool busy, BYTE v) {
        now += 100;
        p.tick(now, xout, busy, false);
        disk.tick(now, xout, busy, v);
    }
    /// <summary>
    /// プリンタが印字した行を取り出す（64 バイトまで）。
    /// </summary>
    /// <returns>印字された文字列（各行は '\n' で終わる）。</returns>
    std::string printed() {
        BYTE b[64];
        int n = p.read(b, sizeof(b));
        return std::string(b, b + n);
    }
    /// <summary>
    /// CE-140F のトレースを取り出す（4095 バイトまで）。
    /// </summary>
    /// <returns>トレースの文字列。</returns>
    std::string trace() {
        char b[4096];
        int n = disk.trace(b, sizeof(b));
        return std::string(b, n);
    }
    // How many times what appears in the CE-140F trace.
    /// <summary>
    /// CE-140F のトレースに what が出てくる回数。
    /// </summary>
    /// <param name="what">探す文字列。</param>
    /// <returns>出てくる回数。</returns>
    size_t count(const std::string &what) {
        size_t n = 0;
        auto t = trace();
        for (size_t at = t.find(what); at != std::string::npos; at = t.find(what, at + 1))
            n++;
        return n;
    }

    // Printer codes and lines go by the disk; the disk's own code and transfer, and BEEP.
    /// <summary>
    /// プリンタのコードと行は CE-140F を素通りし、CE-140F は自分のコードだけを受ける。BEEP では、どちらの機器も選ばれない。
    /// </summary>
    /// <remarks>
    /// プリンタの有無の確認と1行の印字、待機中のストローブ、41h による CE-140F の選択、転送に割り込む音、プリンタのコードで
    /// 打ち切られる転送、BEEP で状態保存が妨げられないことを確かめる。
    /// </remarks>
    void printerAndDiskShareTheBus() {
        std::string before = trace();
        device(0x0f);
        device(0x20);
        data(0x0f);
        check(p.status() == 1 && !p.ack && printed().empty(), "CE126P presence check ends the selection");
        device(0x20);
        for (BYTE b : {BYTE('H'), BYTE(0xf0), BYTE(0x30), BYTE(' ')})
            data(b);
        data(0x0d);
        check(p.status() == 3, "CE126P stays selected until 0Eh");
        data(0x0e);
        check(p.status() == 1 && !p.ack, "CE126P 0Eh returns to idle");
        check(printed() == "H0O\n", "CE126P line decoded back to the PC-E500 set");
        check(!apart && !disk.ack && (disk.status() & 4) == 0 && disk.canSnapshot(),
              "CE140F stays out of the printer's codes");
        check(trace() == before, "CE140F trace untouched by the printer's codes");
        // BUSY strobes after the line (another device, or the CE-140F's
        // nibbles) must neither raise ACK nor print.
        bool raised = false;
        for (int i = 0; i < 8; i++) {
            tick(true, true);
            raised |= p.ack;
            tick(false, true);
        }
        data(0x0d);
        check(!raised && printed().empty() && p.status() == 1, "CE126P ignores the bus while idle");
        device(0x41);
        check(p.status() == 1 && !p.ack, "CE126P not selected by the CE-140F code");
        check(trace().find("Device select 41") != std::string::npos, "CE140F selected by its own code");
        now += 10000;
        tick(false, false);
        check((disk.status() & 4) != 0, "CE140F receiving after its acknowledge");
        xout = true;
        tick(false, false);
        check((disk.status() & 4) != 0, "CE140F busy while a tone cuts into its transfer");
        xout = false;
        tick(false, false);
        // A tone in the middle of a transfer leaves it going.
        for (int i = 0; i < 4; i++) {
            xout = !xout;
            tick(false, false);
        }
        check((disk.status() & 4) != 0 && !disk.ack, "CE140F transfer survives a tone");
        // The ROM turning to the printer mid-transfer ends the transfer, so
        // the printer's data strobes are not taken for CE-140F nibbles.
        device(0x20);
        check((disk.status() & 4) == 0 && trace().find("Transfer dropped for device 20") != std::string::npos,
              "CE140F drops a transfer for another device");
        bool diskAck = false;
        for (BYTE b : {BYTE('Z'), BYTE(0x0d), BYTE(0x0e)})
            for (int i = 0; i < 8; i++) {
                strobe(b >> i & 1);
                diskAck |= disk.ack;
            }
        now += 60000;
        tick(false, false);
        check(!diskAck && !disk.ack && (disk.status() & 4) == 0 && printed() == "Z\n",
              "CE140F ignores the printer's data after dropping its transfer");
        device(0x10);
        check(p.status() == 1, "CE126P not selected by code 10h");
        // A tone on XOUT is a code cut short, and changes nothing. Each high
        // half looks like the start of a code, which must not hold off saves.
        bool saves = true;
        for (int i = 0; i < 20; i++) {
            xout = !xout;
            tick(false, false);
            saves &= disk.canSnapshot();
        }
        check(saves, "BEEP leaves snapshots allowed");
        xout = false;
        tick(false, false);
        check(p.status() == 1 && !p.ack && !disk.ack && disk.canSnapshot(), "BEEP selects neither device");
    }
    // The printer's snapshot mid-line, an abandoned line, and a full buffer.
    /// <summary>
    /// 行の途中での CE-126P の状態保存、途中で打ち切られた行、いっぱいになったバッファ。
    /// </summary>
    /// <remarks>
    /// ありえない状態（範囲の外、項目どうしが合わない）を Ce126p::restore が断ること、行の途中から続きを印字すること、
    /// タイムアウトで半端な行を捨てること、紙バッファが 64KB を超えたら古い行から捨てることを確かめる。
    /// </remarks>
    void printerSnapshotAndTimeout() {
        // A snapshot mid-line carries the printer's place: restored over a
        // printer that has moved on, the line goes on where it was.
        device(0x20);
        data('A');
        strobe(0);
        strobe(1);
        auto saved = p.save();
        p.resetBus();
        Ce126p::State bad = saved;
        bad.phase = 9;
        check(!p.restore(bad, now) && p.status() == 1, "CE126P refuses an impossible state");
        // Fields each in range but not together, as tick never leaves them.
        Ce126p::State loose = saved;
        loose.bits = 8;
        loose.oldBusy = 0;
        check(!p.restore(loose, now), "CE126P refuses a line's eighth bit with BUSY already low");
        loose = saved;
        loose.phase = 0;
        check(!p.restore(loose, now), "CE126P refuses idle with bits taken");
        loose = saved;
        loose.value = 0xff;
        check(!p.restore(loose, now), "CE126P refuses bits beyond those taken");
        loose = saved;
        loose.line[0] = 0x0a;
        check(!p.restore(loose, now), "CE126P refuses a control byte in the line");
        loose = saved;
        loose.line[loose.length] = 'Z';
        check(!p.restore(loose, now), "CE126P refuses bytes past the line's length");
        loose = saved;
        loose.phase = 1;
        check(!p.restore(loose, now), "CE126P refuses a code with XOUT low");
        check(p.restore(saved, now) && p.status() == 3, "CE126P restores mid-line");
        for (int i = 2; i < 8; i++)
            strobe('B' >> i & 1);
        data(0x0d);
        data(0x0e);
        check(printed() == "AB\n" && p.status() == 1, "CE126P line resumes from a snapshot mid-byte");
        // A line the ROM abandons (BREAK) times out instead of holding the bus.
        device(0x20);
        data('A');
        check(p.status() == 3, "CE126P selected mid-line");
        now += 2048000;
        tick(false, false);
        check(p.status() == 1, "CE126P abandoned line times out");
        device(0x20);
        data(0x0d);
        data(0x0e);
        check(printed() == "\n", "CE126P drops the abandoned half line");
        // Unread output keeps the newest lines, like the window's roll.
        for (int i = 0; i < 3000; i++) {
            std::string number = std::to_string(i);
            number.insert(0, 24 - number.size(), 'X');
            device(0x20);
            for (char c : number)
                data(c == '0' ? 0xf0 : BYTE(c));
            data(0x0d);
            data(0x0e);
        }
        std::vector<BYTE> all(70000);
        int n = p.read(all.data(), int(all.size()));
        std::string kept(all.begin(), all.begin() + n);
        int lines = int(std::count(kept.begin(), kept.end(), '\n'));
        check(n <= 64 * 1024 && lines < 3000 && kept.substr(kept.size() - 5) == "2999\n" &&
                      std::stoi(kept.substr(kept.find_first_not_of('X'))) == 3000 - lines,
              "CE126P full buffer drops the oldest lines");
    }
    /// <summary>
    /// XOUT が High のまま、ストローブが来ない（音のモードや、シリアルの線）ときの、両方の機器の動き。
    /// </summary>
    /// <remarks>
    /// どちらもタイムアウトのあと、エラーにせず ACK を下げて待機に戻り、次のコードを普通に受けることを確かめる。
    /// XOUT が High のまま接続したプリンタ・ドライブが応答しないことも見る。
    /// </remarks>
    void xoutHeldHigh() {
        // XOUT held high by a tone mode or the serial line, with no strobe for
        // longer than either device's timeout, is no code: each lets it go
        // quietly, with no error and its ACK down on the wired-OR line, and
        // takes the next code as ever.
        bool wasApart = apart;
        xout = true;
        tick(false, false);
        check(p.ack && p.status() == 1, "CE126P answers XOUT, and is not busy");
        now += 1100000;
        tick(false, false);
        check(!p.ack && p.status() == 1, "CE126P lets XOUT held high go");
        tick(false, true);
        check(disk.ack, "CE140F answers a 1 on DOUT under XOUT");
        now += 5000000;
        tick(false, true);
        check(!disk.ack && trace().find("Bus timeout") == std::string::npos && (disk.status() & 8) == 0 &&
                      disk.canSnapshot(),
              "CE140F lets XOUT held high go quietly");
        apart = wasApart;
        xout = false;
        tick(false, false);
        device(0x20);
        data('H');
        data(0x0d);
        data(0x0e);
        check(printed() == "H\n", "CE126P takes the next code after XOUT held high");
        // Plugged in, or a drive mounted, under XOUT already high: that is no
        // rise, and so no code to answer.
        {
            Ce126p late;
            late.connected = false;
            late.tick(now, true, false, true);
            late.connected = true;
            late.resetBus();
            late.tick(now + 100, true, false, true);
            check(!late.ack && late.status() == 1, "CE126P plugged in under XOUT high answers nothing");
            Ce140f drive;
            drive.tick(now, true, false, 4);
            check(drive.mount(path.c_str(), false), "CE140F mounted under XOUT high");
            drive.tick(now + 100, true, false, 4);
            check(!drive.ack, "CE140F mounted under XOUT high answers nothing");
            drive.mount(nullptr, false);
        }
    }
    /// <summary>
    /// デバイスコードの途中での CE-140F の状態保存と、コードの途中での接続し直し。
    /// </summary>
    /// <remarks>
    /// 41h の途中で接続し直しても、復元しても、残りのビットで選ばれること、最後のストローブの前に XOUT が下がった状態も
    /// 読み込めること、ありえないコードの状態を Ce140f::restoreCode が断ることを確かめる。
    /// </remarks>
    void codeSnapshots() {
        // A code going by is no transfer of the CE-140F's: it allows a snapshot
        // mid-code and carries its place, so even its own 41h, cut by a
        // restore, is accepted when the rest of the bits come.
        // Mounted again mid-code (a settings change, or the desktop mounting the
        // drive after a restore), the drive keeps the bits it has taken.
        size_t remounted = count("Device select 41");
        xout = true;
        tick(false, false);
        for (int i = 0; i < 3; i++)
            strobe(0x41 >> i & 1);
        check(disk.mount(path.c_str(), false), "CE140F mounted again mid-code");
        for (int i = 3; i < 8; i++)
            strobe(0x41 >> i & 1);
        xout = false;
        tick(false, false);
        check(count("Device select 41") == remounted + 1, "CE140F accepts its code after being mounted again");
        now += 10000;
        tick(false, false);
        device(0x20);
        data(0x0e);
        check((disk.status() & 4) == 0 && p.status() == 1, "CE140F transfer dropped for the printer, which goes idle");
        // XOUT can fall after the eighth bit's strobe rises and before it falls;
        // a snapshot taken then has to load again.
        xout = true;
        tick(false, false);
        for (int i = 0; i < 7; i++)
            strobe(0x20 >> i & 1);
        tick(true, false);
        xout = false;
        tick(true, false);
        auto late = disk.saveCode();
        check(disk.canSnapshot() && Ce140f::validCode(late, now),
              "CE140F state with XOUT down before the last strobe ends loads again");
        tick(false, false);
        data(0x0e);
        check(p.status() == 1 && (disk.status() & 4) == 0, "both idle after a code ending with XOUT down early");
        size_t selects = count("Device select 41");
        xout = true;
        tick(false, false);
        for (int i = 0; i < 3; i++)
            strobe(0x41 >> i & 1);
        check(disk.canSnapshot() && (p.status() & 2) != 0, "CE140F allows a snapshot mid-code");
        auto code = disk.saveCode();
        disk.resetBus();
        Ce140f::CodeState wrong = code;
        wrong.bits = 9;
        check(!disk.restoreCode(wrong, now), "CE140F refuses an impossible code state");
        wrong = code;
        wrong.device = 0xff;
        check(!disk.restoreCode(wrong, now), "CE140F refuses bits beyond those taken");
        check(disk.restoreCode(code, now), "CE140F restores mid-code");
        for (int i = 3; i < 8; i++)
            strobe(0x41 >> i & 1);
        xout = false;
        tick(false, false);
        check(count("Device select 41") == selects + 1, "CE140F accepts its code finished after a restore");
    }
    // Tones across a CE-140F transfer, and an answer dropped for the printer.
    /// <summary>
    /// CE-140F の転送をまたぐ音と、プリンタのために捨てられる応答。
    /// </summary>
    /// <remarks>
    /// パケット 1Dh（空き容量）を音をまたいで送り、受信・応答の ACK が音のあとで元の手順に戻ること、長い音がパケットの
    /// 終わりとみなされないこと、応答の途中でプリンタのコードが来たら応答を捨てることを確かめる。
    /// </remarks>
    void tonesAcrossTransfer() {
        // Tones across a transfer: ACK comes back where the transfer's own
        // handshake has it. Packet 1Dh (free space) and its checksum, low
        // nibble first.
        now += 10000;
        tick(false, false);
        nibble(true, 0xd);
        check(disk.ack, "CE140F takes a nibble");
        xout = true;
        nibble(true, 0xd);
        xout = false;
        nibble(true, 0xd);
        check(disk.ack && (disk.status() & 4) != 0, "CE140F ACK stays up after a tone while BUSY holds the nibble");
        nibble(false, 0xd);
        check(!disk.ack, "CE140F ACK down after the nibble");
        // A strobe while XOUT is high is a bit of a code, handshaken in step
        // with the printer and never taken for a nibble; the tone over, the
        // transfer goes on.
        xout = true;
        nibble(false, 1);
        nibble(true, 1);
        check(!disk.ack && !p.ack, "CE140F handshakes a strobe under XOUT as a code bit, with the printer");
        nibble(false, 1);
        xout = false;
        nibble(false, 1);
        check(!disk.ack && (disk.status() & 4) != 0, "CE140F transfer goes on after a tone with a strobe in it");
        nibble(true, 1);
        check(disk.ack, "CE140F takes the next nibble");
        nibble(false, 1);
        // A tone of 50 ms or more between the bytes is no end of the packet:
        // the gap counts from the tone's end.
        // バイトの間の 50ms 以上の音は、パケットの終わりではない（切れ目は音の終わりから数える）。
        xout = true;
        nibble(false, 0);
        now += 60000;
        nibble(false, 0);
        xout = false;
        nibble(false, 0);
        nibble(false, 0);
        check((disk.status() & 4) != 0 && trace().find("ERROR") == std::string::npos,
              "CE140F keeps a packet across a long tone");
        for (BYTE v : {BYTE(0xd), BYTE(1)}) {
            nibble(true, v);
            check(disk.ack, "CE140F takes the next nibble");
            nibble(false, v);
        }
        now += 60000;
        nibble(false, 0);
        check((disk.status() & 8) == 0 && trace().find("ERROR") == std::string::npos,
              "CE140F nibbles across tones arrive intact");
        // Read the answer back as the ROM would, a tone now and then across a
        // nibble on offer, until the device lets go.
        bool held = true;
        int offered = 0;
        for (int i = 0; i < 10000 && (disk.status() & 4) != 0; i++) {
            nibble(false, 0);
            if (!disk.ack)
                continue;
            if (offered++ % 2 == 0) {
                xout = true;
                nibble(false, 0);
                xout = false;
                nibble(false, 0);
                held &= disk.ack;
            }
            nibble(true, 0);
            nibble(false, 0);
        }
        check(held, "CE140F keeps its answer's ACK across a tone");
        check((disk.status() & 4) == 0 && disk.canSnapshot(), "CE140F answers the packet and goes idle");
        // A BREAK while the answer goes out leaves the disk sending. The next
        // LPRINT's code ends that, and the line prints with the ACK all the
        // printer's.
        device(0x41);
        now += 10000;
        tick(false, false);
        for (BYTE v : {BYTE(0xd), BYTE(1), BYTE(0xd), BYTE(1)}) {
            nibble(true, v);
            nibble(false, v);
        }
        now += 60000;
        nibble(false, 0);
        for (int i = 0; i < 50 && !disk.ack; i++)
            nibble(false, 0);
        check(disk.ack && (disk.status() & 4) != 0, "CE140F sending its answer");
        size_t dropped = count("Transfer dropped");
        apart = false;
        device(0x20);
        bool sending = false;
        for (BYTE b : {BYTE('Y'), BYTE(0x0d), BYTE(0x0e)})
            for (int i = 0; i < 8; i++) {
                strobe(b >> i & 1);
                sending |= disk.ack;
            }
        check(!apart && count("Transfer dropped") == dropped + 1 && !sending && (disk.status() & 4) == 0 &&
                      printed() == "Y\n",
              "CE140F drops its answer for the printer's code");
    }
    /// <summary>
    /// パケットの間で打ち切られた SAVE、音をまたぐプリンタの行、RESET のあとのプリンタの状態。
    /// </summary>
    /// <remarks>
    /// プリンタのコードで SAVE が終わって状態保存できるようになること、音のあとも行が続くこと、
    /// RESET でサイクル数が数え直しになったあとも、待機中のプリンタの状態を読み込めて、時刻を持たないことを確かめる。
    /// </remarks>
    void droppedSaveAndReset() {
        // A SAVE broken off between its packets (BREAK, then LPRINT) is over
        // too, and no longer holds off snapshots; a file OPENed stays open.
        {
            std::vector<BYTE> name{0x10, 'X', ':'};
            for (char ch : std::string("DROP    .BAS"))
                name.push_back(BYTE(ch));
            check(disk.command(withChecksum(name)) == std::vector<BYTE>{0} && !disk.canSnapshot(),
                  "CE140F SAVE under way");
            size_t before = count("Transfer dropped");
            device(0x20);
            data(0x0e);
            check(count("Transfer dropped") == before + 1 && disk.canSnapshot() && p.status() == 1,
                  "CE140F SAVE between packets dropped for the printer's code");
        }
        // A tone in the middle of a line leaves the line going, as a tone
        // leaves a CE-140F transfer; a full code of another device ends it.
        device(0x20);
        data('A');
        for (int i = 0; i < 4; i++) {
            xout = !xout;
            tick(false, false);
        }
        check(p.status() == 3 && !p.ack, "CE126P line survives a tone");
        data('B');
        data(0x0d);
        data(0x0e);
        check(printed() == "AB\n", "CE126P prints the whole line across a tone");
        // After a RESET the cycle count starts over; a snapshot taken then, with
        // the printer idle, has to load again.
        now = 1000000000;
        device(0x20);
        data('C');
        data(0x0d);
        data(0x0e);
        printed();
        p.resetBus();
        now = 5000000;
        check(Ce126p::valid(p.save(), now), "CE126P idle state after a RESET loads again");
        auto idle = p.save();
        check(idle.lastActivity == 0, "CE126P idle state carries no time");
    }
    /// <summary>
    /// プリンタがないバスで、CE-140F が 0Fh（1ビット目が 1）には全ビット応答し、20h（1ビット目が 0）には応答しないこと。
    /// </summary>
    /// <remarks>取り外したプリンタが応答しないことも確かめる。</remarks>
    void noPrinterOnTheBus() {
        // With no printer on the bus the disk answers a code that starts with
        // 1, as 41h does (0Fh), all the way, and stays silent through one that
        // starts with 0 (20h), so the ROM finds no printer and passes LPRINT over at once.
        p.connected = false;
        tick(false, false);
        for (BYTE c : {BYTE(0x0f), BYTE(0x20)}) {
            xout = true;
            tick(false, false);
            bool answered = true, silent = true;
            for (int i = 0; i < 8; i++) {
                // DOUT shows the bit before BUSY rises, which is when the disk looks.
                now += 100;
                p.tick(now, xout, false, c >> i & 1);
                disk.tick(now, xout, false, (c >> i & 1) ? 4 : 0);
                answered &= disk.ack;
                silent &= !disk.ack;
                strobe(c >> i & 1);
            }
            xout = false;
            tick(false, false);
            check(c & 1 ? answered : silent,
                  c & 1 ? "CE140F answers every bit of 0Fh" : "CE140F stays silent through 20h");
        }
        check((disk.status() & 4) == 0 && disk.canSnapshot(), "CE140F idle after the printer's codes");
        xout = true;
        tick(false, false);
        check(!p.ack && p.status() == 0, "CE126P disconnected stays silent");
    }
};
// The CE-140F and the CE-126P on one bus: their handshakes and snapshots.
/// <summary>
/// CE-140F と CE-126P を同じバスにつないだときの、信号のやり取りと状態保存。
/// </summary>
/// <remarks>一時フォルダを作って CE-140F を接続し、<see cref="PrinterBusTest"/> の各段階を順に呼び、最後にフォルダを消す。</remarks>
void testCe140fBesidePrinter() {
    namespace fs = std::filesystem;
    auto path = fs::temp_directory_path() /
                ("pce500-native-bus-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    fs::create_directory(path);
    PrinterBusTest bus(path);
    check(bus.disk.mount(path.c_str(), false), "CE140F mount beside the printer");
    bus.printerAndDiskShareTheBus();
    bus.printerSnapshotAndTimeout();
    bus.xoutHeldHigh();
    bus.codeSnapshots();
    bus.tonesAcrossTransfer();
    bus.droppedSaveAndReset();
    bus.noPrinterOnTheBus();
    fs::remove(path);
}
// The CPU, the bus, the keyboard, the LCD controller and the timers of one machine;
// the LCD controller tried here then goes into the machine.
/// <summary>
/// 1台の CPU・バス・キーボード・LCD コントローラ・タイマー。試した LCD は最後に本体に入れる。
/// </summary>
/// <remarks>
/// 命令の実行とフラグ、ROM の書き込み禁止、RAM のミラー、内部メモリの折り返しとプリフィクス、キーの行の選択、
/// LCD の桁の折り返しと読み出し、2つのタイマーの周期を確かめる。
/// </remarks>
/// <param name="m">リセットした本体（P が C0100h、内蔵 RAM 32KB、カードなし）。後のテストが続けて使う。</param>
void testCpuBusBasics(Machine *m) {
    auto &c = m->cpu;
    m->mem[0xc0100] = 0x08;
    m->mem[0xc0101] = 0xff; // LD A,FF
    c.step();
    check(c.reg.r.a == 255 && c.reg.x.p == 0xc0102, "immediate load");
    m->mem[0xc0102] = 0x40;
    m->mem[0xc0103] = 1; // ADD A,1
    c.step();
    check(c.reg.r.a == 0 && c.reg.r.c && c.reg.r.z, "8-bit carry/zero");
    m->Set_8(0xc0000, 0x12);
    check(m->Get_8(0xc0000) == 0xff, "ROM write protection");
    m->Set_8(0x80042, 0x37);
    check(m->Get_8(0xb8042) == 0x37 && m->Get_8(0xa0042) == 0x37, "32KB RAM mirrors");
    m->Set_8(0x40000, 0x12);
    check(m->Get_8(0x40000) == 0xff, "absent RAM card");
    c.pre_1 = 0;
    c.imem[255] = 0x34;
    c.imem[0] = 0x12;
    c.imem[1] = 5;
    check(c.Get_i16(255, 0) == 0x1234 && c.Get_i20(255, 0) == 0x51234, "internal RAM read wraps at FF");
    c.Set_i20(255, 0xabcde, 0);
    check(c.imem[255] == 0xde && c.imem[0] == 0xbc && c.imem[1] == 0xa, "internal RAM write wraps");
    c.pre_1 = 1;
    c.imem[0xec] = 0xf0;
    check(c.Conv_imemAdr(0x30, 0) == 0x20, "BP address wraps");
    c.pre_1 = 2;
    c.imem[0xed] = 0x12;
    check(c.Conv_imemAdr(3, 0) == 0x15, "PX prefix");
    m->keys[5] = 0x40;
    c.imem[IMEM_KOL] = 0x20;
    c.imem[IMEM_KOH] = 0;
    m->scanKeys();
    check(c.imem[IMEM_KI] == 0x40 && (c.imem[IMEM_ISR] & 4), "keyboard selected row/IRQ");
    c.imem[IMEM_KOL] = 0;
    m->scanKeys();
    check(c.imem[IMEM_KI] == 0, "unselected keyboard row");
    Lcd l;
    l.command(0x3f);
    l.command(0xb8);
    l.command(0x7f);
    l.command(0x1a5);
    check(l.on && l.ram[63] == 0xa5 && l.column == 0, "LCD column wrap");
    l.command(0x40);
    check(l.command(0x300) == 0xa5, "LCD pipelined read");
    // The fast (MSEC) timer is 1/64 s: 12000 cycles at 768 kHz, not the 2 ms PockEmul uses.
    // That is with SCR bit 1 (MTS) set, as the ROM keeps it; cleared, it is a quarter of that.
    c.imem[IMEM_SCR] = 0;
    c.ticks2 = 0;
    c.imem[IMEM_ISR] = 0;
    for (int i = 0; i < 11; i++)
        c.AddState(255);
    check(!(c.imem[IMEM_ISR] & 1), "4 ms fast timer waits 3000 cycles");
    c.AddState(255);
    check(c.imem[IMEM_ISR] & 1, "4 ms fast timer (SCR bit 1 = 0)");
    c.imem[IMEM_SCR] = 2;
    c.ticks2 = 0;
    c.imem[IMEM_ISR] = 0;
    for (int i = 0; i < 47; i++)
        c.AddState(255);
    check(!(c.imem[IMEM_ISR] & 1), "fast timer waits a full 1/64 s");
    c.AddState(255);
    check(c.imem[IMEM_ISR] & 1, "fast timer");
    for (int i = 0; i < 2100; i++)
        c.AddState(255);
    check(c.imem[IMEM_ISR] & 2, "slow timer");
    m->lcd[0] = l;
}
// Snapshots: save, load, the layouts read, and the states refused. Returns the state saved,
// which the capacity checks after it save over.
/// <summary>
/// 状態保存：保存と読み込み、読める形式、断る状態。保存した状態を返す（後の容量の確認で使う）。
/// </summary>
/// <remarks>
/// e500_state_card の形式ごとの読み取り、プリンタとディスクの線の不一致・予約のバイト・別の ROM を断ること、
/// e500_state_same、形式4 の読み込み、プリフィクスの途中の状態、音の Low の半周期での保存と読み込みを確かめる。
/// </remarks>
/// <param name="m"><see cref="testCpuBusBasics"/> のあとの本体。</param>
/// <returns>保存した今の形式の状態（<see cref="testMemoryCapacities"/> が上書きして使う）。</returns>
std::vector<BYTE> testSnapshots(Machine *m) {
    auto &c = m->cpu;
    c.pre_1 = 1;
    c.pre_2 = 1;
    std::vector<BYTE> state(e500_state_size());
    check(e500_save(m, state.data(), int(state.size())) == 1, "save snapshot");
    // The card capacity is read natively, by layout: the current one and the
    // released v2 (offset 12, after the 8-byte magic and the internal size),
    // and -1 for anything else.
    // 状態のデータからカードの容量を読む（今の形式と形式2。知らない形式は -1）。
    check(e500_state_card(state.data(), int(state.size())) == m->cardKB, "card capacity read from a snapshot");
    // v5 appends the ROM (size and checksum, 8 bytes) and the prefix flag with 7 reserved bytes.
    // 形式5は末尾に ROM（容量とチェックサム、8バイト）と、プリフィクスの途中か（1バイト）、予約7バイトを足す。
    constexpr size_t V5Extra = 16;
    {
        std::vector<BYTE> v2(state.size() - V5Extra - sizeof(Ce126p::State) - sizeof(Ce140f::CodeState));
        std::copy_n(state.begin(), v2.size(), v2.begin());
        memcpy(v2.data(), "E500ST02", 8);
        v2[12] = 16;
        check(e500_state_card(v2.data(), int(v2.size())) == 16, "card capacity read from a v2 snapshot");
        memcpy(v2.data(), "E500ST99", 8);
        check(e500_state_card(v2.data(), int(v2.size())) == -1, "unknown snapshot layout refused");
        auto future = state;
        memcpy(future.data(), "E500ST06", 8);
        check(e500_state_card(future.data(), int(future.size())) == -1, "unknown magic refused");
        std::vector<BYTE> v4(state.begin(), state.end() - V5Extra);
        memcpy(v4.data(), "E500ST04", 8);
        check(e500_state_card(v4.data(), int(v4.size())) == m->cardKB, "card capacity read from a v4 snapshot");
    }
    m->Set_8(0xb8042, 0);
    c.reg.r.a = 99;
    m->lcd[0].on = 0;
    check(e500_load(m, state.data(), int(state.size())) == 1, "load snapshot");
    check(m->Get_8(0xb8042) == 0x37 && c.reg.r.a == 0 && m->lcd[0].on, "snapshot restores CPU/RAM/LCD");
    {
        // The printer and the disk see the same lines, and reserved bytes are zero.
        // プリンタとディスクの線の状態が食い違う状態や、予約のバイトが 0 でない状態は断る。
        size_t diskAt = state.size() - V5Extra - sizeof(Ce140f::CodeState), printerAt = diskAt - sizeof(Ce126p::State);
        auto odd = state;
        odd[printerAt + offsetof(Ce126p::State, oldXout)] ^= 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject printer and disk disagreeing on XOUT");
        odd = state;
        odd[diskAt + offsetof(Ce140f::CodeState, oldBusy)] ^= 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject printer and disk disagreeing on BUSY");
        odd = state;
        odd[printerAt + offsetof(Ce126p::State, reserved) + 5] = 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject a printer state with reserved bytes set");
        odd = state;
        odd[diskAt + offsetof(Ce140f::CodeState, reserved) + 1] = 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject a disk state with reserved bytes set");
        odd = state;
        odd[printerAt + offsetof(Ce126p::State, oldXout)] ^= 1;
        odd[diskAt + offsetof(Ce140f::CodeState, oldXout)] ^= 1;
        check(e500_load(m, odd.data(), int(odd.size())) == 1, "load printer and disk agreeing on XOUT");
        check(e500_load(m, state.data(), int(state.size())) == 1, "load snapshot again");
        // A v5 snapshot names its ROM: another ROM's or another size's is refused natively.
        // 形式5は ROM を記録する：別の ROM や別の容量の状態は、ネイティブ側で断る。
        size_t romAt = state.size() - V5Extra;
        odd = state;
        odd[romAt + 4] ^= 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject a snapshot of another ROM");
        odd = state;
        odd[romAt] = 128;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject a snapshot of another ROM size");
        odd = state;
        odd[romAt + 9] = 1;
        check(!e500_load(m, odd.data(), int(odd.size())), "reject a v5 snapshot with reserved bytes set");
        // Two states apart only in the time run are the same; one in the RAM is not.
        // 経過時間だけが違う状態は同じ、RAM が違えば違う（同じなら自動保存は書き直さない）。
        std::vector<BYTE> later(state.size());
        auto cycles = c.cycles;
        c.cycles += 12345;
        c.ticks2 = (c.ticks2 + 7) % (CpuHz / 64);
        check(e500_save(m, later.data(), int(later.size())) == 1 &&
                      e500_state_same(state.data(), later.data(), int(state.size())),
              "states apart only in time are the same");
        m->Set_8(0xb8042, 0x99);
        check(e500_save(m, later.data(), int(later.size())) == 1 &&
                      !e500_state_same(state.data(), later.data(), int(state.size())),
              "states apart in RAM differ");
        m->Set_8(0xb8042, 0x37);
        c.cycles = cycles;
        check(e500_load(m, state.data(), int(state.size())) == 1, "load snapshot after the comparison");
        // The released v4 layout still loads.
        std::vector<BYTE> v4(state.begin(), state.end() - V5Extra);
        memcpy(v4.data(), "E500ST04", 8);
        check(e500_load(m, v4.data(), int(v4.size())) == 1, "load a v4 snapshot");
        // Between steps the addressing is normal, unless a prefix's instruction is still to run.
        // 命令の合間はアドレッシングが通常（プリフィクスの途中を除く）。
        BYTE p1 = c.pre_1;
        c.pre_1 = 0;
        std::vector<BYTE> pre(state.size());
        check(e500_save(m, pre.data(), int(pre.size())) == 1 && !e500_load(m, pre.data(), int(pre.size())),
              "reject a stray prefix state");
        c.prefixed = true;
        check(e500_save(m, pre.data(), int(pre.size())) == 1 && e500_load(m, pre.data(), int(pre.size())) == 1 &&
                      c.prefixed && c.pre_1 == 0,
              "keep a pending prefix");
        c.prefixed = false;
        c.pre_1 = p1;
        check(e500_load(m, state.data(), int(state.size())) == 1, "load snapshot once more");
    }
    state[0] ^= 0xff;
    check(!e500_load(m, state.data(), int(state.size())), "reject invalid snapshot");
    check(m->Get_8(0xb8042) == 0x37, "failed load preserves machine");
    {
        // The tone's phase is not saved: loaded in the low half of a mode-2
        // tone, XOUT goes on low, and neither device sees it rise.
        // 音のモード2の Low の半周期で保存して読み込んでも、XOUT は Low から続き、機器は立ち上がりを見ない。
        BYTE scr = c.imem[IMEM_SCR];
        c.imem[IMEM_SCR] = 0x20;
        for (int i = 0; i < 300; i++)
            m->peripherals(1);
        check(!m->xout && !m->printer.ack, "mode-2 tone in its low half");
        std::vector<BYTE> tone(e500_state_size());
        check(e500_save(m, tone.data(), int(tone.size())) == 1 && e500_load(m, tone.data(), int(tone.size())) == 1,
              "snapshot in a tone's low half");
        m->peripherals(1);
        check(!m->xout && !m->printer.ack, "tone goes on low after a load, with no code begun");
        c.imem[IMEM_SCR] = scr;
        m->peripherals(1);
    }
    check(!e500_load(m, state.data(), 10), "reject truncated snapshot");
    return state;
}
// Every internal RAM and card capacity: mirrors, the card image, and an OFF snapshot.
/// <summary>
/// 内蔵 RAM とカードのすべての容量：ミラー、カードのイメージ、電源 OFF の状態保存。
/// </summary>
/// <remarks>容量ごとに e500_memory の読み書き、電源 OFF の状態の保存と読み込み、内蔵 RAM を消すリセットでカードが残ることを確かめる。</remarks>
/// <param name="m">確かめる本体（容量と RAM の中身を書き換える）。</param>
/// <param name="state">状態の保存先（<see cref="e500_state_size"/> バイト）。</param>
void testMemoryCapacities(Machine *m, std::vector<BYTE> &state) {
    auto &c = m->cpu;
    for (int kb : {8, 16, 32, 64, 128, 256}) {
        m->internalKB = m->cardKB = kb;
        m->mem.fill(0xff);
        int start = 0xc0000 - kb * 1024;
        m->Set_8(start, 0xa5);
        m->Set_8(0xbffff, 0x5a);
        check(m->Get_8(0x80000) == 0xa5 && m->Get_8(0xbffff) == 0x5a, "RAM capacity and mirroring");
        m->Set_8(0x40000, 0x73);
        m->Set_8(0x40000 + kb * 1024 - 1, 0x37);
        check(m->Get_8(0x7ffff) == 0x37, "card capacity/mirroring");
        std::vector<BYTE> bank(kb * 1024);
        check(e500_memory(m, 1, bank.data(), int(bank.size()), 0) == 1 && bank[0] == 0x73 && bank.back() == 0x37,
              "card image export");
        bank[0] = 0xc5;
        e500_memory(m, 1, bank.data(), int(bank.size()), 1);
        check(m->Get_8(0x40000) == 0xc5, "card image import");
        c.off = true;
        e500_save(m, state.data(), int(state.size()));
        m->Set_8(0x40000, 0);
        m->internalKB = m->cardKB = 32;
        check(e500_load(m, state.data(), int(state.size())) == 1 && m->internalKB == kb && m->cardKB == kb &&
                      m->Get_8(0x40000) == 0xc5 && c.off,
              "OFF snapshot retains capacities and card");
        e500_reset(m, 1);
        check(m->Get_8(0x40000) == 0xc5 && m->Get_8(0xbffff) == 0xff, "internal reset preserves card");
    }
}
// The tone output on XOUT as 48 kHz audio: 2 kHz, 4 kHz BEEP, and silence after it.
/// <summary>
/// XOUT の音を 48kHz の音声にする：2kHz、4kHz の BEEP、その後の無音。
/// </summary>
/// <remarks>4kHz の半周期が、長さの違う命令でもちょうど 6 サンプルになることも確かめる。</remarks>
/// <param name="m">確かめる本体（電源を入れ、音のモードを書き換える）。</param>
void testToneAudio(Machine *m) {
    auto &c = m->cpu;
    c.off = false;
    c.imem[IMEM_SCR] = 0x20;
    m->audio.clear();
    for (int i = 0; i < 100; i++)
        c.AddState(128);
    int16_t pcm[1000];
    int count = e500_audio(m, pcm, 1000), edges = 0;
    for (int i = 1; i < count; i++)
        edges += pcm[i] != pcm[i - 1];
    check(count == 800 && edges >= 65 && edges <= 68, "2kHz XOUT PCM generation");
    // Uneven instruction lengths must not drag the 4 kHz BEEP edges off the
    // sample grid: at 48 kHz every half period is exactly six samples wide.
    // At 768 kHz a sample is 16 cycles and a half period 96, so from phase 0
    // every 4 kHz edge lands right on the sample grid.
    c.imem[IMEM_SCR] = 0x30;
    m->audio.clear();
    m->samplePhase = 0;
    m->lastSoundMode = -1;
    for (int i = 0; i < 2250; i++)
        c.AddState(7);
    count = e500_audio(m, pcm, 1000);
    int run = 1, uneven = 0;
    for (int i = 1; i < count; i++) {
        if (pcm[i] == pcm[i - 1])
            run++;
        else {
            if (run != 6)
                uneven++;
            run = 1;
        }
    }
    check(count == 984 && uneven <= 1, "4kHz BEEP half periods stay six samples wide");
    c.imem[IMEM_SCR] = 0;
    m->audio.clear();
    for (int i = 0; i < 100; i++)
        c.AddState(128);
    count = e500_audio(m, pcm, 1000);
    check(std::all_of(pcm, pcm + count, [](int16_t v) { return v == -6000; }), "XOUT low after BEEP");
}
/// <summary>
/// すべてのテストを順に実行する。
/// </summary>
/// <remarks>
/// 本体を1台作ってリセットベクタを確かめ、testCpuBusBasics から testToneAudio までは同じ本体で続けて確かめる。
/// </remarks>
/// <returns>0：すべて通った（"PASS: 確認の数 ..." を表示）。1：失敗した（"FAIL: 確認の名前" を表示）。</returns>
int main() {
    try {
        testAmc();
        testDebugger();
        testGrayDuty();
        testScanAfterLongGap();
        auto m = std::make_unique<Machine>();
        auto &c = m->cpu;
        m->mem[0xffffd] = 0x00;
        m->mem[0xffffe] = 0x01;
        m->mem[0xfffff] = 0x0c;
        c.Reset();
        check(c.reg.x.p == 0xc0100, "reset vector");
        testCassetteRecorder();
        testCassetteToneCapture();
        testCassetteStreaming();
        testCassetteRemote();
        testUart();
        testCpuBusBasics(m.get());
        std::vector<BYTE> state = testSnapshots(m.get());
        testRomMaps();
        testMemoryCapacities(m.get(), state);
        testToneAudio(m.get());
        testCe140fDisk();
        testCe140fBesidePrinter();
        std::cout << "PASS: " << checks << " CPU, bus, keyboard, LCD, timer, snapshot and printer checks\n";
        return 0;
    } catch (const std::exception &e) {
        std::cerr << "FAIL: " << e.what() << "\n";
        return 1;
    }
}
