// SPDX-License-Identifier: GPL-2.0-or-later
// Memory, keyboard and LCD wiring adapted from PockEmul e500.cpp / Lcdc_e500.cpp.
// 本体（Machine）の実装と、デスクトップ側に公開する e500_* 関数（DLL の API）。
// メモリ・キーボード・LCD の配線は PockEmul の e500.cpp・Lcdc_e500.cpp から移植した。
#include "machine.h"
#include <new>
#include <cmath>
#include <algorithm>
#include <cstddef>

BYTE Lcd::command(int cmd) {
    if ((cmd & 0x300) == 0x300) {
        auto value = dataOut();
        column = (column + 1) & 63;
        return value;
    }
    if (cmd & 0x200)
        return on ? 0 : 0x20;
    if (cmd & 0x100) {
        ram[page * 64 + column] = cmd;
        column = (column + 1) & 63;
    } else if ((cmd & 0xc0) == 0xc0)
        start = cmd & 63;
    else if ((cmd & 0xf8) == 0xb8)
        page = cmd & 7;
    else if ((cmd & 0xc0) == 0x40)
        column = cmd & 63;
    else if ((cmd & 0xfe) == 0x3e)
        on = cmd & 1;
    return 0;
}
// LCD の I/O：アドレスの下位4ビットで、どちらのコントローラに、何を送るかが決まる。
// 0・2：両方へコマンド・データ、4・6：コントローラ2へ、8・10：コントローラ1へ、
// 5・9：状態の読み出し、7・11：データの読み出し。
BYTE Machine::display(int cmd, BYTE d) {
    // A data write changes the dots of its byte; a command that moves the start
    // line or turns the screen on or off changes the whole controller.
    // データを書いたらそのバイトのドット、開始行と表示の ON/OFF が変わったらコントローラ全体のドットを直す。
    bool changesDisplay = cmd == 0 || cmd == 2 || cmd == 4 || cmd == 6 || cmd == 8 || cmd == 10;
    if (changesDisplay)
        scanUntil(cpu.cycles); // 走査が通った行は、変える前の表示で数える
    auto writeData = [&](int c) {
        auto &controller = lcd[c];
        int page = controller.page, column = controller.column;
        controller.command(0x100 | d);
        dotsByte(c, page, column);
    };
    auto sendCommand = [&](int c) {
        auto &controller = lcd[c];
        BYTE oldStart = controller.start, oldOn = controller.on;
        controller.command(d);
        if (controller.start != oldStart || controller.on != oldOn)
            dotsController(c);
    };
    switch (cmd) {
        case 0:
            sendCommand(0);
            sendCommand(1);
            return 0;
        case 2:
            writeData(0);
            writeData(1);
            return 0;
        case 4: sendCommand(1); return 0;
        case 6: writeData(1); return 0;
        case 8: sendCommand(0); return 0;
        case 10: writeData(0); return 0;
        case 5: return lcd[1].command(0x200);
        case 9: return lcd[0].command(0x200);
        case 7: return lcd[1].command(0x300);
        case 11: return lcd[0].command(0x300);
        default: return 0;
    }
}
// メモリの読み出し。00000-0FFFF のうち 2000h 台（ミラーを含む）は LCD の I/O。
BYTE Machine::Get_8(UINT32 a) {
    a &= 0xfffff;
    if (a == watchAddr)
        watchHits++;
    a = mirror(a);
    if (!readBits.empty() && (readBits[a >> 3] >> (a & 7) & 1))
        readHit = a;
    if (isLcdPort(a))
        return display(a & 15, 0);
    return mem[a];
}
void Machine::Set_8(UINT32 a, BYTE d) {
    a = mirror(a);
    if (isLcdPort(a)) {
        display(a & 15, d);
        return;
    }
    if (isRam(a))
        mem[a] = d;
}
// キーボード：KOL・KOH で選ばれた行の押下状態を KI に入れる。何か押されていればキー割り込み。
// ON キー（行11 のビット1）は電源 OFF 中でも割り込みを起こし、電源を入れる。
void Machine::scanKeys() {
    int strobe = cpu.imem[IMEM_KOL] | (cpu.imem[IMEM_KOH] << 8);
    BYTE input = 0;
    for (int row = 0; row < 12; row++)
        if (strobe & (1 << row))
            input |= keys[row];
    cpu.imem[IMEM_KI] = input;
    if (input)
        cpu.imem[IMEM_ISR] |= 4;
    if (keys[11] & 2) {
        cpu.imem[IMEM_ISR] |= 8;
        cpu.imem[IMEM_SSR] |= 8;
        cpu.off = false;
    } else
        cpu.imem[IMEM_SSR] &= ~8;
}
// The SC62015 has two timers. The fast MSEC timer runs from the main clock and
// sets MTI (ISR bit 0); on the PC-E500 it fires every 16 ms, and it is modelled
// here as 1/64 s. The slow SEC timer runs from the 32.768 kHz sub-clock and sets
// STI (ISR bit 1) about every 0.5 s. The fast timer sets the pace of the ROM key
// handling, so its period is audible: a key click lasts one period and
// auto-repeat fires every four. Against a recording of a real PC-E500 that is a
// 13.5 ms click repeating every 62.5 ms; at the 500 Hz PockEmul uses they
// collapse to a 2 ms tick repeating every 16 ms.
/// <summary>
/// SC62015 のタイマーは 2 本。速い MSEC タイマー（ISR ビット 0）は約 16 ms、遅い SEC タイマー（ビット 1）は約 0.5 秒。
/// </summary>
/// <remarks>SecTimerCycles：遅いタイマーの周期（サイクル数）。MsecTimerCycles：速いタイマーの周期（1/64 秒）。</remarks>
static constexpr uint64_t SecTimerCycles = CpuHz / 2, MsecTimerCycles = CpuHz / 64;
// SCR bit 1 (MTS) picks the fast timer: 1 = the 16 ms above, 0 = a quarter of it
// (4 ms). Games that run their music from the fast timer set it to 4 ms.
/// <summary>速いタイマーの今の周期。SCR のビット 1（MTS）が 0 なら 4 ms（16 ms の 1/4）。</summary>
static uint64_t msecPeriod(const BYTE* imem) { return (imem[IMEM_SCR] & 2) ? MsecTimerCycles : MsecTimerCycles / 4; }
// Snapshots taken while the core ran at 1.024 MHz counted the timers up to these;
// they still load, with the counts folded into the periods above.
/// <summary>
/// CPU が 1.024 MHz で動いていたころに保存した状態は、タイマーをこの値まで数えていた（読み込むときに今の周期で割った余りにする）。
/// </summary>
static constexpr uint64_t OldSecTimerCycles = 512000, OldMsecTimerCycles = 16000;
/// <summary>
/// 命令にかかったサイクル数を加え、2つのタイマーの割り込み要因を立て、周辺機器を動かす。
/// </summary>
/// <remarks>CPU が命令ごとに呼ぶ（宣言は sc62015.h）。HALT・電源 OFF の間は <see cref="Machine::step"/> がまとめて呼ぶ。</remarks>
/// <param name="n">加えるサイクル数。</param>
void Csc62015::AddState(BYTE n) {
    cycles += n;
    ticks += n;
    ticks2 += n;
    if (ticks >= SecTimerCycles) {
        imem[IMEM_ISR] |= 2;
        ticks %= SecTimerCycles;
    }
    if (uint64_t period = msecPeriod(imem); ticks2 >= period) {
        imem[IMEM_ISR] |= 1;
        ticks2 %= period;
    }
    pPC->peripherals(n);
}
// The audio the desktop plays: 48 kHz, a tone's halves at ±ToneAmplitude.
/// <summary>
/// 音声：48 kHz、波形の High・Low は ±ToneAmplitude。
/// </summary>
/// <remarks>AudioRate：1 秒のサンプル数。ToneAmplitude：サンプルの振幅（16 ビット）。</remarks>
static constexpr uint64_t AudioRate = 48000;
static constexpr int16_t ToneAmplitude = 6000;
void Machine::peripherals(BYTE n) {
    bool cassetteActive = tape.playing() || tape.recording();
    updateCassetteInput();
    // 音のモードは SCR のビット4〜6。モードが変わったら波形の位相を最初からにする。
    int mode = soundMode();
    if (mode != lastSoundMode) {
        tonePhase = 0;
        lastSoundMode = mode;
    }
    // 48 kHz mono, sampled from the actual XOUT line (also handles software BEEP).
    // Each sample takes the level of the cycle it falls on. Holding one level for a
    // whole instruction moves every edge by up to an instruction, and a 4 kHz BEEP
    // half period is exactly six samples, so edges that land on the sample grid flip
    // side to side and detune the occasional beep into 5/7-sample half periods.
    for (BYTE i = 0; i < n; i++) {
        // The time at the end of this one of the instruction's n cycles.
        // 命令の n サイクルのうち、このサイクルが終わる時刻。
        uint64_t cycleEnd = cpu.cycles - n + i + 1;
        if (cassetteActive) {
            tape.advance(cycleEnd);
            updateCassetteInput();
        }
        tonePhase++;
        samplePhase += AudioRate;
        if (tape.recording())
            tape.observeOutput(cycleEnd, toneLevel(mode));
        if (samplePhase >= CpuHz) {
            samplePhase -= CpuHz;
            // At most a second of samples waits for the desktop.
            // 取り出されていないサンプルは 1 秒分まで。
            if (audio.size() < AudioRate)
                audio.push_back(cpu.off ? 0 : (toneLevel(mode) ? ToneAmplitude : -ToneAmplitude));
        }
    }
    // 11ピンバス：XOUT（音の出力と兼用）、BUSY（EOL のビット6）、データ（EOH）を周辺機器へ渡し、
    // ACK（EIL のビット7）とディスクのデータ線（EIH の上位4ビット）を返す。
    auto bus = busLevels(mode);
    xout = bus.xout;
    bool busy = bus.busy;
    disk.tick(cpu.cycles, xout, busy, cpu.imem[IMEM_EOH] & 15);
    printer.tick(cpu.cycles, xout, busy, (cpu.imem[IMEM_EOH] & 4) != 0);
    tape.setMotor(printer.connected && printer.remoteMotor, cpu.cycles, toneLevel(mode));
    updateCassetteInput();
    // ACK is wired-OR: any device holding it high pulls the line high.
    cpu.imem[IMEM_EIL] = (cpu.imem[IMEM_EIL] & 0x7f) | (disk.ack || printer.ack ? 0x80 : 0);
    cpu.imem[IMEM_EIH] = (cpu.imem[IMEM_EIH] & 15) | (disk.lines << 4);
    serial.tick(n, !cpu.halt && !cpu.off, cpu.imem);
}
/// <summary>
/// 内部メモリの KI を読む命令の前に、キーボードを読み直す。
/// </summary>
/// <remarks>CPU が内部メモリを読む前に呼ぶ（宣言は sc62015.h）。UART にも読む番地を伝える（RxD の読み出し）。</remarks>
/// <param name="d">読む先頭の内部メモリの番地（FFh の次は 00h）。</param>
/// <param name="len">読むバイト数。</param>
void Csc62015::Chk_imemAdr_Read(BYTE d, BYTE len) {
    for (int i = 0; i < len; i++) {
        if (BYTE(d + i) == IMEM_KI)
            pPC->scanKeys();
        pPC->serial.read(BYTE(d + i));
    }
}
/// <summary>
/// 内部メモリに書いたことを UART に伝える（UCR・TxD への書き込み）。
/// </summary>
/// <remarks>CPU が内部メモリに書いたときに呼ぶ（宣言は sc62015.h）。</remarks>
/// <param name="d">書いた先頭の内部メモリの番地（FFh の次は 00h）。</param>
/// <param name="len">書いたバイト数。</param>
/// <param name="data">書いた値（リトルエンディアン、下位から len バイト）。</param>
void Csc62015::Chk_imemAdr(BYTE d, BYTE len, UINT32 data) {
    for (int i = 0; i < len; i++)
        pPC->serial.write(BYTE(d + i), BYTE(data >> (8 * i)), imem);
}
// A prefix only marks itself (tools/prepare_core.py); the instruction after it
// runs on the next step, and after that the addressing goes back to normal.
/// <summary>
/// HALT・電源 OFF 中は時間だけを進める。そうでなければ PC の命令を1つ実行する。
/// </summary>
/// <remarks>
/// プリフィクスは印を付けるだけ。次の step で次の命令を実行し、そのあとアドレッシングを通常に戻す。
/// HALT・電源 OFF 中は 3 サイクル進める。割り込みは受け付けない（<see cref="Machine::step"/> が受け付ける）。
/// </remarks>
void Csc62015::step() {
    if (halt || off) {
        AddState(3);
        return;
    }
    bool afterPrefix = prefixed;
    prefixed = false;
    auto pc = reg.x.p;
    reg.r.pc++;
    OpExec(pPC->Get_PC(pc));
    if (afterPrefix && !prefixed) {
        pre_1 = 1;
        pre_2 = 1;
    }
}
// Halted or off, the machine only counts time; it did so 3 cycles a step, the
// whole of a step's work for each - most of what idling at a prompt cost. Time
// now goes on to the next timer expiry (which is what wakes it), at most 64
// cycles at a time so the devices still follow XOUT a tone at a time.
/// <summary>
/// HALT・電源 OFF の間は、次のタイマーの時刻まで（一度に 64 サイクルまで）まとめて進める。
/// </summary>
static constexpr uint64_t IdleChunk = 64;
void Machine::step(uint64_t budget) {
    if ((cpu.halt || cpu.off) && !cpu.prefixed) {
        uint64_t idle = std::min({budget, SecTimerCycles - cpu.ticks, msecPeriod(cpu.imem) - std::min(cpu.ticks2, msecPeriod(cpu.imem) - 1), IdleChunk});
        cpu.AddState(BYTE(std::max<uint64_t>(idle, 1)));
    } else
        cpu.step();
    // Keys change only between runs (e500_key) and the strobe only by an
    // instruction, so one scan after the step sees both; reading KI scans too.
    // キーは実行の合間にだけ、行の選択は命令によってだけ変わるので、走査は命令のあとの1回でよい。
    scanKeys();
    // An instruction and its prefix are one: no interrupt between them.
    // プリフィクスと次の命令は1つの命令として扱い、その間には割り込まない。
    if (cpu.prefixed)
        return;
    // 割り込み要因（ISR）があれば HALT を解き、IMR で許可されていれば割り込む。
    if (cpu.off)
        return;
    if (cpu.imem[IMEM_ISR])
        cpu.halt = false;
    BYTE mask = cpu.imem[IMEM_IMR];
    if ((mask & 0x80) && (mask & cpu.imem[IMEM_ISR] & 0x7f))
        acceptInterrupt(mask);
}
// PC・F・IMR をスタックに積み、IMR の全体許可を落として割り込みベクタへ飛ぶ。
void Machine::acceptInterrupt(BYTE mask) {
    cpu.reg.x.s = (cpu.reg.x.s - 5) & 0xfffff;
    Set_20(cpu.reg.x.s + 2, cpu.reg.x.p);
    Set_8(cpu.reg.x.s + 1, cpu.reg.x.f);
    Set_8(cpu.reg.x.s, mask);
    cpu.imem[IMEM_IMR] &= 0x7f;
    cpu.reg.x.p = Get_20(VECT_IR);
    // The RETI at its end counts the level down, as after IR.
    cpu.CallSubLevel++;
}
// The debugger's step. The frames are what a call stack view shows: a CALL,
// CALLF or interrupt (CallSubLevel rose) adds one at the S that holds its return
// address, and once S is above that the return address has been taken off, by a
// RET, RETF or RETI or by a stack set anew (an error unwinding to the prompt).
// デバッガの1命令。CALL・CALLF・割り込み（CallSubLevel が増えた）で記録を積み、
// S がその戻り先より上になったら（RET・RETF・RETI、エラーでスタックを戻したとき）外す。
void Machine::debugStep(uint64_t budget) {
    UINT32 site = cpu.reg.x.p & 0xfffff;
    int level = cpu.CallSubLevel;
    BYTE op = (cpu.halt || cpu.off) ? 0xff : mem[mirror(site)];
    step(budget);
    if (cpu.prefixed)
        step(budget);
    UINT32 sp = cpu.reg.x.s & 0xfffff;
    while (!frames.empty() && frames.back().sp < sp)
        frames.pop_back();
    if (cpu.CallSubLevel > level) {
        // A call that never returns (a jump back to the prompt) leaves its frame
        // until S passes it; a runaway one is capped, oldest first.
        if (frames.size() >= 4096)
            frames.erase(frames.begin());
        bool byCall = op == 0x04 || op == 0x05; // CALL, CALLF
        frames.push_back({site, cpu.reg.x.p & 0xfffff, sp, UINT32(byCall ? 0 : 1)});
    }
}
/// <summary>
/// LCD のドット：左右の端（0-63・176-239）はコントローラ2、中央はコントローラ1。
/// 右半分は桁の向きが逆になる。行は、左右とも表示開始行（start）の分だけ上下にずらして読む。
/// </summary>
struct DotSource {
    /// <summary>controller：コントローラ（0 = コントローラ1、1 = コントローラ2）。column：その桁（0〜63）。</summary>
    int controller, column;
};
/// <summary>
/// 画面の x 列のドットを出しているコントローラ（0 = コントローラ1、1 = コントローラ2）と、その桁。
/// </summary>
/// <param name="x">画面の列（0〜239）。</param>
/// <returns>コントローラと桁。</returns>
static inline DotSource dotSource(int x) {
    int controller = (x < 64 || x >= 176) ? 1 : 0;
    int column = x < 64 ? x : x < 120 ? x - 64 : x < 176 ? 175 - x : 239 - x;
    return {controller, column};
}
void Machine::pixels(BYTE *out) {
    for (int y = 0; y < 32; y++)
        for (int x = 0; x < 240; x++) {
            auto source = dotSource(x);
            auto &l = lcd[source.controller];
            int row = (y + l.start + (x >= 120 ? 32 : 0)) & 63;
            out[y * 240 + x] = l.on && l.dot(row, source.column);
        }
}
// Grey by blinking: a program can show a dot on in one frame of three, and
// the slow glass shows it a third dark. Sampling the dots once a screen frame
// cannot see that (it catches one frame or another, beating with the host's
// refresh), so every dot counts the cycles it was on, and the screen shows
// the share since it last looked. A RAM bit is one dot on the screen for any
// start line, so a write changes only its own eight dots.
// 点滅の灰色：ドットごとに点いていたサイクルを数え、前に見てからの割合で描く。
void Machine::setDot(int i, bool on) {
    if (dotOn[i] == (on ? 1 : 0))
        return;
    uint64_t now = cpu.cycles;
    if (dotOn[i])
        dotAccum[i] += now - dotSince[i];
    else
        dotSince[i] = now;
    dotOn[i] = on ? 1 : 0;
    auto &t = dotToggles[i];
    t[3] = t[2];
    t[2] = t[1];
    t[1] = t[0];
    t[0] = now;
}
void Machine::dotsByte(int c, int page, int column) {
    auto &l = lcd[c];
    if (c == 0 && column >= 56)
        return; // controller 1 has 56 columns on the screen
    // The screen column this byte shows in, in the left half and in the right.
    // このバイトが出る画面の列（左半分と右半分）。
    int leftX = c == 1 ? column : 64 + column, rightX = c == 1 ? 239 - column : 175 - column;
    BYTE dots = l.ram[page * 64 + column];
    for (int b = 0; b < 8; b++) {
        int y = (page * 8 + b - l.start) & 63; // the left half shows lines start.., the right half start+32..
        int i = y < 32 ? y * 240 + leftX : (y - 32) * 240 + rightX;
        setDot(i, l.on && ((dots >> b) & 1));
    }
}
void Machine::dotsController(int c) {
    for (int p = 0; p < 8; p++)
        for (int col = 0; col < 64; col++)
            dotsByte(c, p, col);
}
void Machine::dotsResync() {
    dotOn.fill(0);
    dotAccum.fill(0);
    dotsController(0);
    dotsController(1);
    dotAccum.fill(0);
    dutyFrom = cpu.cycles;
    for (auto &t : dotToggles)
        t.fill(0);
    for (int i = 0; i < 240 * 32; i++)
        dotAvg[i] = dotOn[i];
    scanReset();
}
// The share since the last look is enough for a dot drawn once, but a grey
// blinks over three or more program frames (45 to 75 ms), longer than a
// screen frame, so one look still catches it light or dark. A dot that turned
// four times within BlinkSeconds is blinking: its share is smoothed over
// SmoothSeconds, as the slow glass does. Other dots show their share at once,
// so text stays sharp and a thing passing by leaves no trail.
// 前に見てからの割合だけで描くと、3コマ以上かけて点滅する灰色は、見るたびに明るくなったり暗くなったりする。
// 速く点滅しているドット（BlinkSeconds の間に4回切り替わった）だけ、割合を SmoothSeconds の時間でならす。
// 通り過ぎるもの（2回の切り替え）は尾を引かない。
void Machine::duty(BYTE *out) {
    constexpr double BlinkSeconds = 0.2, SmoothSeconds = 0.05;
    uint64_t now = cpu.cycles;
    if (now < dutyFrom)
        dotsResync();
    uint64_t span = now - dutyFrom, blinkWindow = uint64_t(CpuHz * BlinkSeconds);
    // How far a blinking dot's average moves toward its share over the span.
    // 点滅しているドットの平均が、この間に今の割合へ近づく度合い。
    float smoothing = span == 0 ? 0.0f : float(1 - std::exp(-double(span) / (CpuHz * SmoothSeconds)));
    for (int i = 0; i < 240 * 32; i++) {
        uint64_t onCycles = dotAccum[i];
        if (dotOn[i]) {
            onCycles += now - dotSince[i];
            dotSince[i] = now;
        }
        float share = span == 0 ? float(dotOn[i]) : float(double(onCycles) / double(span));
        uint64_t fourthLastToggle = dotToggles[i][3];
        if (fourthLastToggle != 0 && now - fourthLastToggle < blinkWindow)
            dotAvg[i] += (share - dotAvg[i]) * smoothing;
        else
            dotAvg[i] = share;
        out[i] = (BYTE)std::min(255.0f, dotAvg[i] * 255 + 0.5f);
        dotAccum[i] = 0;
    }
    dutyFrom = now;
}
// The LCD's scan, as filmed on a PC-E500 and a PC-E650: a frame selects the 64
// commons in turn, the left half's 32 rows and then the right half's, and a row
// shows what it was driven with when selected until it is selected again. The
// start line is taken at the head of a frame (the beat of a start-line blink
// with the frame proves it), so a change in the middle of a frame shows from the
// next one; the dots and the display on/off are read as the row is selected.
// 液晶の走査：1 フレームで 64 本の行（左半分の 32 行、続いて右半分の 32 行）を順に選び、選ばれたときの点・消を数える。
// 表示開始ラインはフレームの先頭で取り込む（開始ラインを点滅させたときに出る、フレームとのうなりで確かめた）。
// ドットと表示の ON/OFF は選んだときに読む。
void Machine::scanUntil(uint64_t cyc) {
    if (cyc < scanFrame) { // 状態の読み込みなどで時間が戻ったら、そこから走査をやり直す
        scanFrame = scanNext = cyc;
        scanRow = 0;
    } else if (cyc > scanNext + 4 * scanCycles) {
        // 長く呼ばれなかった（4x の速さ、遅い画面の更新）。表示は scanNext から変わっていない（変える前に必ずここを呼ぶ）ので、
        // 追いかけずに、今の表示で最後の 1 フレーム（64 行すべて）を数える
        scanFrame = scanNext = cyc - scanCycles;
        scanRow = 0;
    }
    while (scanNext <= cyc) {
        if (scanRow == 0) {
            scanStart[0] = lcd[0].start;
            scanStart[1] = lcd[1].start;
        }
        int y = scanRow & 31, half = scanRow >> 5;
        bool counting = scanCount[scanRow] < 60000;
        if (counting)
            scanCount[scanRow]++;
        for (int x = half * 120; x < half * 120 + 120; x++) {
            auto source = dotSource(x);
            auto &l = lcd[source.controller];
            int row = (y + scanStart[source.controller] + half * 32) & 63;
            BYTE on = l.on && l.dot(row, source.column);
            int i = y * 240 + x;
            scanLast[i] = on;
            if (counting)
                scanLit[i] += on;
        }
        if (++scanRow >= 64) {
            scanRow = 0;
            scanFrame += scanCycles;
        }
        scanNext = scanFrame + scanCycles * uint64_t(scanRow) / 64;
    }
}
void Machine::scanReset() {
    scanLit.fill(0);
    scanCount.fill(0);
    scanFrame = scanNext = cpu.cycles;
    scanRow = 0;
    pixels(scanLast.data());
}
void Machine::pixelsScan(BYTE *out) {
    scanUntil(cpu.cycles);
    for (int y = 0; y < 32; y++)
        for (int x = 0; x < 240; x++) {
            int i = y * 240 + x;
            uint32_t n = scanCount[(x >= 120 ? 32 : 0) + y];
            out[i] = n ? BYTE(scanLit[i] * 255u / n) : BYTE(scanLast[i] ? 255 : 0);
        }
    scanLit.fill(0);
    scanCount.fill(0);
}

// ---- DLL の公開 API（デスクトップ側の Core.cs から P/Invoke で呼ぶ） ----
#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif
// The most cycles one e500_run or e500_debug_run may be asked for.
/// <summary>
/// e500_run・e500_debug_run の1回で実行できるサイクル数の上限（768 kHz で約 13 秒分）。
/// </summary>
static constexpr int MaxRunCycles = 10240000;
// The breakpoints and the read watch keep a bit for every address of the 1MB space.
/// <summary>
/// ブレークポイントと読み出しウォッチの表の大きさ（バイト）。1MB の番地ごとに1ビットを持つ。
/// </summary>
static constexpr size_t AddressBitsSize = 0x100000 / 8;
/// <summary>
/// 本体を作る。rom：ROM イメージ、size：256KB（PC-E500）か 384KB（PC-E500S・E650・U6000）。失敗したら null。
/// </summary>
/// <remarks>
/// ROM を写し、CPU をリセットする（P はリセットベクタ FFFFDh が指す番地）。内蔵 RAM は機種の標準（PC-E500・E500S は 32KB、
/// PC-E650・U6000 は 64KB）、RAM カードはなし。RAM の中身は FFh。
/// 384KB のイメージは、先頭 128KB を 20000〜3FFFF に、残りの 256KB を C0000〜FFFFF に置き、機種コード（FFFF1h）で
/// 標準の内蔵 RAM を決める。容量を指定するなら <see cref="e500_create_config"/> を使う。
/// 使い終わったら <see cref="e500_destroy"/> で破棄する。
/// </remarks>
/// <param name="rom">ROM イメージ。関数の中で写すので、呼んだあとは捨ててよい。</param>
/// <param name="size">rom のバイト数。262144（256KB）か 393216（384KB）だけを受け付ける。</param>
/// <returns>本体。rom が null、size が違う、メモリが足りないときは null。</returns>
API Machine *e500_create(const BYTE *rom, int size) {
    constexpr int MainRomSize = 256 * 1024;
    constexpr int ExtendedRomSize = 128 * 1024;
    constexpr UINT32 MainRomStart = 0xc0000, ExtendedRomStart = 0x20000;
    if (!rom || (size != MainRomSize && size != MainRomSize + ExtendedRomSize))
        return nullptr;
    auto m = new (std::nothrow) Machine();
    if (!m)
        return nullptr;
    if (size == MainRomSize) {
        std::copy_n(rom, MainRomSize, m->mem.begin() + MainRomStart);
    } else {
        // Packed PC-E500S / PC-E650 / PC-U6000 image, in ascending memory-map order:
        //   file 00000-1FFFF -> CPU 20000-3FFFF (CE3)
        //   file 20000-5FFFF -> CPU C0000-FFFFF (CE2)
        std::copy_n(rom, ExtendedRomSize, m->mem.begin() + ExtendedRomStart);
        std::copy_n(rom + ExtendedRomSize, MainRomSize, m->mem.begin() + MainRomStart);
        m->romKB = 384;
        m->scanCycles = Machine::ScanFrameE650; // PC-E500S・E650・U6000 の液晶（E650 で測った）
        // The model code (FFFF1h, the last image byte but 14) tells them apart: the
        // E500S (3) carries one 62256 like the E500, the E650 (5) and U6000 (4) two.
        // 機種コード（FFFF1h）で分ける。E500S（3）は E500 と同じ 62256 が 1 個、E650（5）・U6000（4）は 2 個。
        constexpr BYTE ModelE500S = 3;
        BYTE modelCode = rom[size - 15];
        m->standardKB = modelCode == ModelE500S ? 32 : 64;
        m->internalKB = m->standardKB;
    }
    // FNV-1a of the image: a snapshot says which ROM it was taken with.
    constexpr uint32_t FnvOffsetBasis = 2166136261u, FnvPrime = 16777619u;
    uint32_t sum = FnvOffsetBasis;
    for (int i = 0; i < size; i++)
        sum = (sum ^ rom[i]) * FnvPrime;
    m->romSum = sum;
    m->cpu.Reset();
    return m;
}
/// <summary>
/// RAM の容量として正しいか（optional なら 0 = なしも可）。
/// </summary>
/// <param name="kb">容量（KB）。</param>
/// <param name="optional">RAM カードの容量なら true（0・2・4 も可）。</param>
/// <returns>8・16・32・64・128・256 のどれか（optional なら 0・2・4 も）なら true。</returns>
bool validCapacity(int kb, bool optional = false) {
    return (optional && (kb == 0 || kb == 2 || kb == 4)) || kb == 8 || kb == 16 || kb == 32 || kb == 64 || kb == 128 ||
           kb == 256;
}
// Internal RAM sits below C0000. The stock E500 carries one 62256 (32KB) and the
// E650/U6000 two of them (64KB, B0000-BFFFF); the well-known 628128 replacement
// swaps each 32KB SRAM for a 128KB part, so an E650/U6000 reaches 128KB or 256KB.
/// <summary>
/// 内蔵 RAM の容量が、その機種で使えるか。
/// </summary>
/// <param name="kb">内蔵 RAM の容量（KB）。</param>
/// <param name="standardKB">機種の標準の内蔵 RAM（KB、<see cref="Machine::standardKB"/>）。</param>
/// <returns>標準が 64KB の機種（PC-E650・U6000）なら 64・128・256、ほかは <see cref="validCapacity"/> と同じ。</returns>
bool validInternal(int kb, int standardKB) {
    return standardKB == 64 ? (kb == 64 || kb == 128 || kb == 256) : validCapacity(kb);
}
/// <summary>
/// 内蔵 RAM（ram KB）と RAM カード（card KB、0 でなし）を指定して本体を作る。
/// </summary>
/// <remarks>
/// ROM の置き方とリセットは <see cref="e500_create"/> と同じ。デスクトップ側（Core.cs）と Web 版は、本体をこの関数で作る。
/// 使い終わったら <see cref="e500_destroy"/> で破棄する。
/// </remarks>
/// <param name="rom">ROM イメージ。</param>
/// <param name="size">rom のバイト数（262144 か 393216）。</param>
/// <param name="ram">
/// 内蔵 RAM の容量（KB）。8・16・32・64・128・256。標準が 64KB の機種（PC-E650・U6000）では 64・128・256 だけ。
/// </param>
/// <param name="card">RAM カードの容量（KB）。0（なし）・2・4・8・16・32・64・128・256。</param>
/// <returns>本体。ROM か容量が正しくない、メモリが足りないときは null。</returns>
API Machine *e500_create_config(const BYTE *rom, int size, int ram, int card) {
    if (!validCapacity(ram) || !validCapacity(card, true))
        return nullptr;
    auto m = e500_create(rom, size);
    if (!m)
        return nullptr;
    if (!validInternal(ram, m->standardKB)) {
        delete m;
        return nullptr;
    }
    m->internalKB = ram;
    m->cardKB = card;
    return m;
}
/// <summary>
/// 内蔵 RAM（card=0）か RAM カード（card=1）の容量（KB）。
/// </summary>
/// <param name="m">本体。</param>
/// <param name="card">0 なら内蔵 RAM、0 以外なら RAM カード。</param>
/// <returns>容量（KB）。カードがなければ 0。m が null なら 0。</returns>
API int e500_capacity(Machine *m, int card) {
    return m ? (card ? m->cardKB : m->internalKB) : 0;
}
/// <summary>
/// リセットボタン：CPU・LCD・キー・音声・バスを初期化し、CE-140F の開いたファイルと転送を閉じる。
/// clearInternal なら内蔵 RAM も消す。
/// </summary>
/// <remarks>
/// CPU は作り直してリセットするので、サイクル数（<see cref="e500_cycles"/>）は 0 から数え直す。
/// RAM カードの中身、CE-140F の接続、CE-126P の接続と紙、UART の接続、カセットの記録した区間とモーターは残す。
/// カセットは録音を終え、再生を待つ区間を捨てる。CE-140F は閉じる前に書きかけのファイルを書き出す。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="clearInternal">0 以外なら、内蔵 RAM をすべて FFh にする。</param>
API void e500_reset(Machine *m, int clearInternal) {
    if (!m)
        return;
    m->tape.resetTimeline(m->cpu.cycles, 0);
    if (clearInternal) {
        auto internalEnd = m->mem.begin() + Machine::InternalEnd;
        std::fill(internalEnd - m->internalKB * 1024, internalEnd, 0xff);
    }
    m->cpu = Csc62015(m);
    m->lcd[0] = {};
    m->lcd[1] = {};
    m->keys.fill(0);
    m->audio.clear();
    m->samplePhase = m->tonePhase = 0;
    m->lastSoundMode = -1;
    m->disk.reset();
    m->printer.resetBus();
    m->serial.reset();
    m->cpu.Reset();
    m->dotsResync();
}
/// <summary>
/// 内蔵 RAM（card=0）か RAM カード（card=1）の全体を読む（write=0）・書く（write=1）。size は容量ぴったり。
/// </summary>
/// <remarks>
/// デスクトップ側が RAM カードのイメージと内蔵 RAM を保存・復元するのに使う。中身をそのまま写すだけで、CPU や LCD には触れない。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="card">0 なら内蔵 RAM、0 以外なら RAM カード。</param>
/// <param name="data">読むときは書き込み先、書くときは書く中身。</param>
/// <param name="size">data のバイト数。容量（KB × 1024）と同じであること。</param>
/// <param name="write">0 なら読む、0 以外なら書く。</param>
/// <returns>1：成功。0：m か data が null、size が容量と違う、カードがない。</returns>
API int e500_memory(Machine *m, int card, BYTE *data, int size, int write) {
    if (!m || !data)
        return 0;
    int length = (card ? m->cardKB : m->internalKB) * 1024;
    if (size != length || !length)
        return 0;
    auto start = m->mem.data() + (card ? Machine::CardStart : Machine::InternalEnd - length);
    if (write)
        memcpy(start, data, length);
    else
        memcpy(data, start, length);
    return 1;
}
/// <summary>
/// たまった音声のサンプルを最大 size 個取り出す。戻り値は取り出した数。
/// </summary>
/// <remarks>
/// 48kHz・モノラル・16 ビットで、XOUT が High なら +6000、Low なら -6000、電源 OFF の間は 0。
/// 取り出されないサンプルは 1 秒分（48000 個）までためて、それより後は捨てる。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="data">取り出し先（古い順）。</param>
/// <param name="size">取り出す数の上限。</param>
/// <returns>取り出したサンプルの数。m か data が null、size が負なら 0。</returns>
API int e500_audio(Machine *m, int16_t *data, int size) {
    if (!m || !data || size < 0)
        return 0;
    int n = std::min(size, int(m->audio.size()));
    for (int i = 0; i < n; i++) {
        data[i] = m->audio.front();
        m->audio.pop_front();
    }
    return n;
}
/// <summary>
/// CE-140F にフォルダを接続する（folder が null なら取り外す）。
/// </summary>
/// <remarks>
/// フォルダがなければ作る。接続し直すと、開いていたファイルと転送を閉じる（書きかけは書き出す）。
/// 開けないフォルダ（リンク、フォルダでないもの）なら何も変えない。詳しくは <see cref="Ce140f::mount"/>。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="folder">フォルダのパス（Windows では UTF-16、ほかでは UTF-8）。null か空文字列なら取り外す。</param>
/// <param name="readOnly">0 以外なら書き込み禁止にする。</param>
/// <returns>1：接続した（取り外しは常に 1）。0：m が null か、フォルダを開けない。</returns>
API int e500_disk_mount(Machine *m, const std::filesystem::path::value_type *folder, int readOnly) {
    if (!m)
        return 0;
    return m->disk.mount(folder, readOnly != 0);
}
// CE-140F の状態ビット（Ce140f::status）とトレースの取り出し。
/// <summary>
/// CE-140F の状態ビットを返す（Ce140f::status）。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>
/// 1：接続中、2：書き込み禁止、4：通信中、8：直前のコマンドがエラー、16：今は状態保存できない。
/// 未接続か、m が null なら 0。
/// </returns>
API int e500_disk_status(Machine *m) {
    return m ? m->disk.status() : 0;
}
/// <summary>
/// CE-140F のトレース（コマンドとエラーの記録）を文字列で取り出す。記録は消さない。
/// </summary>
/// <remarks>記録は 16KB を超えると古い行から捨てる。</remarks>
/// <param name="m">本体。</param>
/// <param name="out">書き込み先。終端に 0 を書く。</param>
/// <param name="length">out の大きさ（バイト）。記録の先頭から length - 1 バイトまで書く。</param>
/// <returns>書き込んだバイト数（終端の 0 を除く）。m か out が null、length が 1 未満なら 0。</returns>
API int e500_disk_trace(Machine *m, char *out, int length) {
    return m ? m->disk.trace(out, length) : 0;
}
// CE-126P の接続・取り外し、状態ビット（Ce126p::status）、印字された行の取り出し。
/// <summary>
/// CE-126P を接続する・取り外す。
/// </summary>
/// <remarks>
/// プリンタのバス上の状態を待機に戻す（紙は残す）。取り外すとカセットのリモートのモーターも止まり、
/// カセットのモーターと CI をすぐに更新する。本体を作った直後は接続されている。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="on">0 以外なら接続、0 なら取り外す。</param>
API void e500_printer_connect(Machine *m, int on) {
    if (m) {
        m->printer.connected = on != 0;
        m->printer.resetBus();
        if (!on)
            m->printer.remoteMotor = false;
        bool motor = m->printer.connected && m->printer.remoteMotor;
        m->tape.setMotor(motor, m->cpu.cycles, m->toneLevel(m->soundMode()));
        m->updateCassetteInput();
    }
}
/// <summary>
/// CE-126P の状態ビットを返す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>ビット0：接続中、ビット1：デバイスコードか行を受け取り中。未接続か、m が null なら 0。</returns>
API int e500_printer_status(Machine *m) {
    return m ? m->printer.status() : 0;
}
/// <summary>
/// CE-126P が印字した行を PC-E500 の文字コードで取り出し、取り出した分を紙から消す。
/// </summary>
/// <remarks>取り出されない紙は 64KB までためて、あふれたら古い行から捨てる。デスクトップ側は 0 が返るまで繰り返し呼ぶ。</remarks>
/// <param name="m">本体。</param>
/// <param name="out">取り出し先。</param>
/// <param name="length">out の大きさ（バイト）。</param>
/// <returns>取り出したバイト数（各行は '\n' で終わる）。m か out が null、length が 0 以下なら 0。</returns>
API int e500_printer_read(Machine *m, BYTE *out, int length) {
    return m ? m->printer.read(out, length) : 0;
}
// UART host endpoint. Injection is paced by configured frame length/baud rate.
/// <summary>
/// UART の先に PC の側をつなぐ・外す。送受信の途中と、PC から送って待っている文字は捨てる。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="on">0 以外ならつなぐ。</param>
/// <param name="cts">0 以外なら本体へ CTS を上げる（つなぐときだけ効く）。</param>
/// <param name="cd">0 以外なら本体へ CD を上げる（つなぐときだけ効く）。</param>
/// <param name="loopback">0 以外なら、本体が送った文字をそのまま本体の受信に戻す。</param>
API void e500_serial_connect(Machine *m, int on, int cts, int cd, int loopback) {
    if (m)
        m->serial.connect(on != 0, cts != 0, cd != 0, loopback != 0);
}
/// <summary>
/// PC の側から本体へ送る文字を、受信を待つ列に足す。
/// </summary>
/// <remarks>
/// 本体は RR が上がっている間に、UCR の設定の速さで1文字ずつ受け取る。列は 65536 文字まで。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="data">送る文字。</param>
/// <param name="length">文字の数。</param>
/// <param name="status">各文字を受け取ったときに USR のビット0〜2 に入れる値（下位3ビットだけ使う）。</param>
/// <returns>足した文字の数。つながっていない、m か data が null、length が負なら 0。</returns>
API int e500_serial_inject(Machine *m, const BYTE *data, int length, int status) {
    return m ? m->serial.inject(data, length, BYTE(status)) : 0;
}
/// <summary>
/// 本体が UART で送った文字を古い順に取り出し、取り出した分を消す。
/// </summary>
/// <remarks>つながっている間に送られた文字だけがたまる（65536 文字まで）。</remarks>
/// <param name="m">本体。</param>
/// <param name="out">取り出し先。</param>
/// <param name="length">取り出す数の上限。</param>
/// <returns>取り出した文字の数。m か out が null、length が負なら 0。</returns>
API int e500_serial_read(Machine *m, BYTE *out, int length) {
    return m ? m->serial.receive(out, length) : 0;
}
// Bit 0 plugged in, 1 sending, 2 receiving, 4-6 the machine's RS, RR, ER (serial.h).
/// <summary>
/// UART の状態ビットを返す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>
/// ビット0：つながっている、ビット1：本体が文字を送っている、ビット2：文字を受け取っている、
/// ビット4〜6：本体の RS・RR・ER（F1h のビット4〜6）。m が null なら 0。
/// </returns>
API int e500_serial_status(Machine *m) {
    return m ? m->serial.status(m->cpu.imem) : 0;
}
/// <summary>
/// PC の側から送り、本体がまだ受け取っていない文字の数を返す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>文字の数（受け取っている途中の文字を含む）。m が null なら 0。</returns>
API int e500_serial_pending(Machine *m) {
    return m ? m->serial.pending() : 0;
}
/// <summary>
/// PC の側から送って待っている文字と、受け取っている途中の文字を捨てる。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
API void e500_serial_clear(Machine *m) {
    if (m)
        m->serial.clearInput();
}
// Physical cassette host endpoint: durations are CPU cycles and levels 0/1.
// No tape bytes, headers or checksums are decoded on the emulator side.
/// <summary>
/// カセットを今の CPU のサイクル数まで進め、CI を SSR に入れ直す。カセットの API が状態を変えたあとに呼ぶ。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
static void tapeInput(Machine *m) {
    if (!m)
        return;
    m->tape.advance(m->cpu.cycles);
    m->updateCassetteInput();
}
/// <summary>
/// カセットデッキをつなぐ・外す。
/// </summary>
/// <remarks>
/// 外すと録音を終え（最後のレベルを記録する）、再生を止める。再生を待つ区間と記録した区間は残す。
/// カセットの時間はすべて CPU のサイクル数（768 kHz）で、レベルは 0 か 1。バイトやヘッダーは解読しない。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="on">0 以外ならつなぐ。</param>
/// <returns>1：成功。0：m が null か、デッキの時刻より CPU の時刻が前。</returns>
API int e500_tape_connect(Machine *m, int on) {
    if (!m)
        return 0;
    bool okay = m->tape.connect(on != 0, m->cpu.cycles);
    tapeInput(m);
    return okay ? 1 : 0;
}
/// <summary>
/// カセットのリモートを使うか（CE-126P のモーターのコード 10h・00h でデッキを動かし、止めるか）を設定する。
/// </summary>
/// <remarks>リモートを使うと、モーターが止まっている間はテープが動かず、再生の位置も録音の長さも止まる。</remarks>
/// <param name="m">本体。</param>
/// <param name="on">1 なら使う、0 なら使わない。ほかの値は断る。</param>
/// <returns>1：成功。0：m が null、on が 0・1 でない、再生中か録音中。</returns>
API int e500_tape_remote(Machine *m, int on) {
    if (!m || (on != 0 && on != 1))
        return 0;
    bool okay = m->tape.setRemote(on != 0, m->cpu.cycles);
    tapeInput(m);
    return okay ? 1 : 0;
}
/// <summary>
/// 再生する区間を、配列から置き換える・後ろに足す（<see cref="e500_tape_load"/>・<see cref="e500_tape_append"/> の共通部分）。
/// </summary>
/// <param name="m">本体。</param>
/// <param name="durations">区間の長さ（CPU のサイクル数、1 以上）。count 個。</param>
/// <param name="levels">区間のレベル（0 か 1）。count 個。</param>
/// <param name="count">区間の数（0〜1048576）。0 なら durations と levels は null でよい。</param>
/// <param name="append">true なら後ろに足し、false なら置き換える。</param>
/// <returns>1：成功。0：引数が正しくない、置き換えや追加ができない、メモリが足りない（どれも何も変えない）。</returns>
static int tapePulses(Machine *m, const uint32_t *durations, const BYTE *levels, int count, bool append) {
    if (!m || count < 0 || count > 1024 * 1024 || (count && (!durations || !levels)))
        return 0;
    try {
        std::vector<CassettePulse> pulses;
        pulses.reserve(size_t(count));
        for (int i = 0; i < count; i++) {
            if (!durations[i] || levels[i] > 1)
                return 0;
            pulses.push_back({durations[i], levels[i] != 0});
        }
        bool okay = append ? m->tape.appendInput(pulses) : m->tape.load(pulses);
        tapeInput(m);
        return okay ? 1 : 0;
    } catch (const std::bad_alloc &) {
        return 0;
    }
}
/// <summary>
/// 再生する波形（区間の並び）を置き換える。再生の位置は先頭に戻る。
/// </summary>
/// <remarks>
/// 再生は <see cref="e500_tape_play"/> で始める。CI は SCR のビット6 が立っているときだけ SSR のビット1 に出る。
/// 再生を待つ区間がある間は、状態保存と状態の読み込みを断る。count が 0 なら、待っている区間を空にする。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="durations">区間の長さ（CPU のサイクル数、1 以上）。count 個。</param>
/// <param name="levels">区間のレベル（0 か 1）。count 個。</param>
/// <param name="count">区間の数（0〜1048576）。</param>
/// <returns>1：成功。0：m が null、引数が正しくない、再生中か録音中、メモリが足りない（どれも何も変えない）。</returns>
API int e500_tape_load(Machine *m, const uint32_t *durations, const BYTE *levels, int count) {
    return tapePulses(m, durations, levels, count, false);
}
/// <summary>
/// 再生を待つ区間の後ろに区間を足す。再生中でも足せて、途切れずに続けて再生する。
/// </summary>
/// <param name="m">本体。</param>
/// <param name="durations">区間の長さ（CPU のサイクル数、1 以上）。count 個。</param>
/// <param name="levels">区間のレベル（0 か 1）。count 個。</param>
/// <param name="count">区間の数。待っている区間と合わせて 1048576 まで。</param>
/// <returns>1：成功。0：m が null、引数が正しくない、録音中、上限を超える、メモリが足りない（どれも何も変えない）。</returns>
API int e500_tape_append(Machine *m, const uint32_t *durations, const BYTE *levels, int count) {
    return tapePulses(m, durations, levels, count, true);
}
/// <summary>
/// 再生を始める。<see cref="e500_tape_stop"/> で止めたあとなら、途中の区間の残りから続ける。
/// </summary>
/// <remarks>最後の区間を再生し終えると、再生は自然に止まる。</remarks>
/// <param name="m">本体。</param>
/// <returns>1：始めた。0：m が null、デッキがつながっていない、再生中・録音中、再生する区間がない。</returns>
API int e500_tape_play(Machine *m) {
    if (!m)
        return 0;
    bool okay = m->tape.play(m->cpu.cycles);
    tapeInput(m);
    return okay ? 1 : 0;
}
/// <summary>
/// 録音（CO = XOUT のレベルの記録）を始める。今の XOUT のレベルが最初の区間になる。
/// </summary>
/// <remarks>
/// 記録した区間は <see cref="e500_tape_read"/> で取り出す。録音中も状態保存はでき、状態を読み込むと録音は終わる。
/// </remarks>
/// <param name="m">本体。</param>
/// <returns>1：始めた。0：m が null、デッキがつながっていない、再生中・録音中。</returns>
API int e500_tape_record(Machine *m) {
    if (!m)
        return 0;
    tapeInput(m);
    return m->tape.startRecording(m->cpu.cycles, m->toneLevel(m->soundMode())) ? 1 : 0;
}
/// <summary>
/// 録音と再生を止める。録音中なら最後のレベルの区間を記録する。再生の位置は残す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>1：成功（どちらもしていなくても 1）。0：m が null か、最後の区間が記録の上限を超えた。</returns>
API int e500_tape_stop(Machine *m) {
    if (!m)
        return 0;
    bool okay = m->tape.stopRecording(m->cpu.cycles);
    okay = m->tape.stopPlayback(m->cpu.cycles) && okay;
    tapeInput(m);
    return okay ? 1 : 0;
}
/// <summary>
/// カセットの状態ビットを返す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>
/// 1：つながっている、2：再生中、4：録音中、8：再生を待つ区間がある、16：記録が上限を超えて録音が止まった、
/// 32：取り出していない記録がある、64：リモートを使う、128：リモートのモーターが回っている。m が null なら 0。
/// </returns>
API int e500_tape_status(Machine *m) {
    if (!m)
        return 0;
    return (m->tape.connected() ? 1 : 0) | (m->tape.playing() ? 2 : 0) | (m->tape.recording() ? 4 : 0) |
           (m->tape.pendingInput() ? 8 : 0) | (m->tape.overflow() ? 16 : 0) | (m->tape.captured() ? 32 : 0) |
           (m->tape.remote() ? 64 : 0) | (m->tape.motor() ? 128 : 0);
}
/// <summary>
/// 録音で記録した区間を古い順に取り出し、取り出した分を消す。
/// </summary>
/// <remarks>記録した区間は、本体のリセットと状態の読み込みでは消えない。</remarks>
/// <param name="m">本体。</param>
/// <param name="durations">区間の長さ（CPU のサイクル数）の書き込み先。count 個。</param>
/// <param name="levels">区間のレベル（0 か 1）の書き込み先。count 個。</param>
/// <param name="count">取り出す数の上限。</param>
/// <returns>取り出した区間の数。m・durations・levels が null か、count が負なら 0。</returns>
API int e500_tape_read(Machine *m, uint32_t *durations, BYTE *levels, int count) {
    if (!m || !durations || !levels || count < 0)
        return 0;
    int copied = 0;
    CassettePulse pulse{};
    while (copied < count && m->tape.read(&pulse, 1)) {
        durations[copied] = pulse.cycles;
        levels[copied] = pulse.high ? 1 : 0;
        copied++;
    }
    return copied;
}
/// <summary>
/// CE-126P の1行の桁数（紙の幅を決める）。
/// </summary>
/// <returns>24。</returns>
API int e500_printer_columns() {
    return Ce126p::Columns;
}
/// <summary>
/// 本体を破棄する。
/// </summary>
/// <remarks>CE-140F の書きかけのファイル（PRINT# の書き込み先）は、破棄する前に書き出す。破棄したあとの m は使えない。</remarks>
/// <param name="m">e500_create・e500_create_config で作った本体。null なら何もしない。</param>
API void e500_destroy(Machine *m) {
    delete m;
}
/// <summary>
/// cycles サイクル分（最大 10,240,000 サイクル、768 kHz で約 13 秒分）実行する。戻り値：0 正常、1 CPU のエラーで停止、-1 引数の誤り。
/// </summary>
/// <remarks>
/// 実行の前にキーを読み直す。命令の途中では止めないので、cycles を少し超えて止まることがある。
/// HALT・電源 OFF の間も時間は進む。CPU のエラー（未定義の命令）は、リセットか状態の読み込みまで残り、その間は何も実行せずに 1 を返す。
/// デスクトップ側はこの関数を画面の更新ごとに呼ぶ。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="cycles">実行するサイクル数（0〜10240000）。</param>
/// <returns>0：実行した。1：CPU のエラーで止まっている。-1：m が null か、cycles が範囲の外。</returns>
API int e500_run(Machine *m, int cycles) {
    if (!m || cycles < 0 || cycles > MaxRunCycles)
        return -1;
    auto target = m->cpu.cycles + cycles;
    m->scanKeys();
    while (m->cpu.cycles < target && !m->cpu.fault)
        m->step(target - m->cpu.cycles);
    return m->cpu.fault ? 1 : 0;
}
/// <summary>
/// キーを押す（down=1）・離す（down=0）。row は行（0〜11）、bit はビット（0〜7）。
/// </summary>
/// <remarks>
/// すぐにキーを読み直す（KI と、キーの割り込み要因）。ON キー（行11 のビット1）は電源 OFF 中でも電源を入れる。
/// デスクトップ側はキーの番号を 8 で割った商を行、余りをビットにして渡す。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="row">キーボードの行（0〜11）。範囲の外なら何もしない。</param>
/// <param name="bit">行の中のビット（0〜7）。範囲の外なら何もしない。</param>
/// <param name="down">0 以外なら押す、0 なら離す。</param>
API void e500_key(Machine *m, int row, int bit, int down) {
    if (!m || row < 0 || row >= 12 || bit < 0 || bit >= 8)
        return;
    if (down)
        m->keys[row] |= 1 << bit;
    else
        m->keys[row] &= ~(1 << bit);
    m->scanKeys();
}
/// <summary>
/// すべてのキーを離す。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
API void e500_release_keys(Machine *m) {
    if (m) {
        m->keys.fill(0);
        m->scanKeys();
    }
}
/// <summary>
/// LCD の 240×32 ドットを取り出す。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="out">240×32 = 7680 バイトの書き込み先（y * 240 + x の順）。点いていれば 1、消えていれば 0。null なら何もしない。</param>
API void e500_pixels(Machine *m, BYTE *out) {
    if (m && out)
        m->pixels(out);
}
/// <summary>
/// LCD の 240×32 ドットの、前に呼んでから点いていた時間の割合（0〜255）。点滅で出す灰色もこの濃さになる。
/// </summary>
/// <remarks>呼ぶたびに数え直す。速く点滅しているドットの濃さは、液晶の遅い反応のように時間でならす。</remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="out">7680 バイトの書き込み先（y * 240 + x の順）。null なら何もしない。</param>
API void e500_pixels_duty(Machine *m, BYTE *out) {
    if (m && out)
        m->duty(out);
}
/// <summary>
/// LCD の 240×32 ドットが、前に呼んでから、液晶の走査で行が選ばれたときに点いていた割合（0〜255。Machine::pixelsScan）。
/// </summary>
/// <remarks>呼ぶたびに数え直す。実機に近い残像の表示に使う。</remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="out">7680 バイトの書き込み先（y * 240 + x の順）。null なら何もしない。</param>
API void e500_pixels_scan(Machine *m, BYTE *out) {
    if (m && out)
        m->pixelsScan(out);
}
/// <summary>
/// CPU のレジスタの値（id は REGNAME）。
/// </summary>
/// <param name="m">本体。</param>
/// <param name="id">
/// レジスタ：0 A、1 IL、2 BA、3 I、4 X、5 Y、6 PC（P の下位16ビット）、7 U、8 S、9 P、10 F。
/// </param>
/// <returns>レジスタの値。m が null か、id が範囲の外なら 0。</returns>
API UINT32 e500_reg(Machine *m, int id) {
    return m ? m->cpu.get_reg(REGNAME(id)) : 0;
}
/// <summary>
/// CPU の状態：1 電源 OFF、2 HALT 中、4 エラーで停止（本体がなければ 4）。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>状態のビットの組み合わせ（動いていれば 0）。m が null なら 4。</returns>
API int e500_status(Machine *m) {
    return m ? (m->cpu.off ? 1 : 0) | (m->cpu.halt ? 2 : 0) | (m->cpu.fault ? 4 : 0) : 4;
}
/// <summary>
/// LCD の表示シンボル（BUSY・RUN・DEG など）の点灯ビット。コントローラ1 の第63桁に並んでいる。
/// </summary>
/// <remarks>
/// コントローラ1 の表示開始行に合わせてページをずらして読む。どのビットがどのシンボルかは、デスクトップ側の LcdGlass が決めている。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="index">表示 RAM のページ（0〜7）。</param>
/// <returns>そのページの第63桁のバイト。m が null、index が範囲の外、コントローラ1 の表示が OFF なら 0。</returns>
API int e500_symbols(Machine *m, int index) {
    if (!m || index < 0 || index > 7 || !m->lcd[0].on)
        return 0;
    // The legends are in controller 1, so its own start line shifts their page.
    return m->lcd[0].ram[((index + m->lcd[0].start / 8) & 7) * 64 + 63];
}
/// <summary>
/// デバッガのウォッチ：アドレスを指定し、読まれた回数を数える。
/// </summary>
/// <remarks>
/// CPU の読み出し（命令の取り出しを含む）を、ミラーを実際の格納先に変換する前の番地で比べる。回数は 0 に戻す。
/// <see cref="e500_peek"/>・<see cref="e500_dump"/> の読み出しは数えない。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="address">見張る番地（0〜FFFFF）。範囲の外（-1 など）なら、どの読み出しにも当たらない。</param>
API void e500_watch(Machine *m, int address) {
    if (m) {
        m->watchAddr = address;
        m->watchHits = 0;
    }
}
/// <summary>
/// ウォッチの番地が、<see cref="e500_watch"/> のあとに読まれた回数を返す。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>読まれた回数。m が null なら 0。</returns>
API int e500_watch_hits(Machine *m) {
    return m ? (int)m->watchHits : 0;
}
// A look at the bus that changes nothing: the LCD answers its status, a data
// port shows the byte at the column without moving it, a write port reads 0,
// and the debugger's watch does not count the look as a read.
/// <summary>
/// バスの1バイトを、何も変えずに読む（LCD は状態を返し、データの読み出しは桁を進めず、書き込み用のポートは 0。ウォッチにも数えない）。
/// </summary>
/// <remarks>RAM はミラーを通して読む。読み出しウォッチにも当たらない。</remarks>
/// <param name="m">本体。</param>
/// <param name="address">番地（下位20ビットを使う）。</param>
/// <returns>読んだ値（0〜255）。m が null なら 0。</returns>
API int e500_peek(Machine *m, int address) {
    if (!m)
        return 0;
    UINT32 a = m->mirror(UINT32(address) & 0xfffff);
    if (Machine::isLcdPort(a)) {
        // The ports as Machine::display has them: 5 and 9 the status, 7 and 11 the data.
        // ポートは Machine::display と同じ：5・9 が状態、7・11 がデータ（5・7 はコントローラ2）。
        int port = a & 15;
        auto &l = m->lcd[port == 5 || port == 7 ? 1 : 0];
        if (port == 5 || port == 9)
            return l.on ? 0 : 0x20;
        if (port == 7 || port == 11)
            return l.dataOut();
        return 0;
    }
    return m->mem[a];
}
// Debugger reads. Get_8 answers the LCD controller inside 2000-3FFF, which
// advances its column counter, so a viewer has to read the bus behind it.
/// <summary>
/// デバッガの読み出し：LCD の I/O に触れずに、メモリの中身をそのまま length バイト読む。
/// </summary>
/// <remarks>
/// RAM はミラーを通して読む。LCD の I/O の番地は、LCD ではなくメモリの配列の中身（ふつうは FFh）を返す。
/// ウォッチにも読み出しウォッチにも数えない。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="address">先頭の番地（0〜FFFFF）。</param>
/// <param name="out">length バイトの書き込み先。</param>
/// <param name="length">読むバイト数（1 以上、address + length が 100000h 以下）。</param>
/// <returns>1：読んだ。0：m か out が null、範囲が正しくない。</returns>
API int e500_dump(Machine *m, int address, BYTE *out, int length) {
    if (!m || !out || address < 0 || length <= 0 || address > 0xfffff || length > 0x100000 - address)
        return 0;
    for (int i = 0; i < length; i++)
        out[i] = m->mem[m->mirror(address + i)];
    return 1;
}
// Debugger writes. Every byte has to land in RAM (internal or card, mirrors
// included) or nothing is written, so a binary that runs past the end of the
// card cannot half-load.
/// <summary>
/// デバッガの書き込み：範囲がすべて RAM のときだけ書く（一部でも RAM 以外なら何も書かずに 0）。
/// </summary>
/// <remarks>
/// RAM はミラーを通して書く。RAM の大きさを超えてミラーで自分の先頭に戻る範囲も断る（AME で RAM カードと内蔵 RAM が
/// つながっている境目は1回だけまたいでよい）。プログラムの読み込みとデバッガが使う。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="address">先頭の番地（0〜FFFFF）。</param>
/// <param name="data">書く中身（length バイト）。</param>
/// <param name="length">書くバイト数（1 以上、address + length が 100000h 以下）。</param>
/// <returns>1：書いた。0：m か data が null、範囲が正しくない、RAM 以外を含む、ミラーで折り返す（どれも何も書かない）。</returns>
API int e500_write(Machine *m, int address, const BYTE *data, int length) {
    if (!m || !data || address < 0 || length <= 0 || address > 0xfffff || length > 0x100000 - address)
        return 0;
    // Each byte must land on its own: past the end of the RAM it would wrap round
    // the mirror and overwrite the start of the same write.
    // 1バイトずつ別の場所に入ること（RAM の大きさを超えると、ミラーで折り返して自分の先頭を上書きする）。
    UINT32 previous = 0;
    for (int i = 0; i < length; i++) {
        UINT32 physical = m->mirror(address + i);
        if (!m->isRam(physical))
            return 0;
        if (i && physical != previous + 1) {
            // A joined logical range may cross CE1 -> CE0 once. This is
            // distinct RAM, not a card/internal mirror wrapping onto itself.
            bool joinedBoundary = (m->cpu.imem[IMEM_AMC] & 0x80) && UINT32(address + i) == m->amcBase() &&
                                  Machine::inCardArea(previous) && Machine::inInternalArea(physical);
            if (!joinedBoundary)
                return 0;
        }
        previous = physical;
    }
    for (int i = 0; i < length; i++)
        m->mem[m->mirror(address + i)] = data[i];
    return 1;
}
/// <summary>
/// CPU の内部メモリ（256バイト）を取り出す。
/// </summary>
/// <param name="m">本体。</param>
/// <param name="out">256 バイトの書き込み先（番地 00h〜FFh の順）。</param>
/// <returns>1：取り出した。0：m か out が null。</returns>
API int e500_imem(Machine *m, BYTE *out) {
    if (!m || !out)
        return 0;
    std::copy_n(m->cpu.imem, 256, out);
    return 1;
}
/// <summary>
/// 起動からの CPU のサイクル数。
/// </summary>
/// <remarks>1 秒は 768,000 サイクル。リセットで 0 に戻り、状態の読み込みで保存したときの値になる。</remarks>
/// <param name="m">本体。</param>
/// <returns>サイクル数。m が null なら 0。</returns>
API uint64_t e500_cycles(Machine *m) {
    return m ? m->cpu.cycles : 0;
}

// ---- デバッガ（VS Code のデバッグサーバー e500dbg が使う） ----
/// <summary>
/// レジスタを書く（id は REGNAME。P・S などは 20 ビット、BA・I は 16 ビット、A・IL・F は 8 ビット）。
/// </summary>
/// <remarks>値はレジスタの幅に切り詰める。CLI（Session.cs）とデバッグサーバー e500dbg が使う。</remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="id">
/// レジスタ：0 A、1 IL、2 BA、3 I、4 X、5 Y、7 U、8 S、9 P、10 F。6（PC）と範囲の外は何もしない。
/// </param>
/// <param name="value">書く値。</param>
API void e500_set_reg(Machine *m, int id, UINT32 value) {
    if (!m || id < 0 || id > REG_F)
        return;
    switch (REGNAME(id)) {
        case REG_A:
        case REG_IL:
        case REG_F: value &= 0xff; break;
        case REG_BA:
        case REG_I: value &= 0xffff; break;
        case REG_PC: return;
        default: value &= 0xfffff; break;
    }
    m->cpu.set_reg(REGNAME(id), value);
}
/// <summary>
/// 番地ごとに1ビットの表（breakBits・readBits）で、番地 a のビットを立てる。
/// </summary>
/// <param name="bits">番地ごとに1ビットの表（<see cref="AddressBitsSize"/> バイト）。</param>
/// <param name="a">番地（0〜FFFFF）。</param>
static void markAddress(std::vector<BYTE> &bits, UINT32 a) {
    bits[a >> 3] |= BYTE(1 << (a & 7));
}
/// <summary>
/// ブレークポイントを list の count 個にする（0 個で全部外す）。
/// </summary>
/// <remarks>
/// 前のブレークポイントは置き換える。<see cref="e500_debug_run"/> だけが見る（<see cref="e500_run"/> は見ない）。
/// 1つ以上あるときは 128KB の表を持ち、全部外すと解放する。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="list">ブレークポイントの番地（下位20ビットを使う）。</param>
/// <param name="count">番地の数。list が null か count が 0 以下なら全部外す。</param>
API void e500_debug_breakpoints(Machine *m, const uint32_t *list, int count) {
    if (!m)
        return;
    if (!list || count <= 0) {
        m->breakBits.clear();
        m->breakBits.shrink_to_fit();
        return;
    }
    m->breakBits.assign(AddressBitsSize, 0);
    for (int i = 0; i < count; i++)
        markAddress(m->breakBits, list[i] & 0xfffff);
}
// Runs like e500_run, but looks for a breakpoint before every instruction
// (flags bit 0: not before the first, to go on from one) and keeps the frames.
// depth >= 0 stops once fewer frames than that are left: a step out, or the
// rest of a step over a call. 0 ran the cycles, 1 undefined instruction,
// 2 at a breakpoint (not yet run), 3 returned to the depth, 4 an instruction read
// a watched byte (it has run; e500_debug_read_hit says which), -1 bad arguments.
/// <summary>
/// e500_run と同じように実行し、命令ごとにその前でブレークポイントを見る（flags の bit0：最初の命令では見ない）。
/// depth が 0 以上なら、呼び出しの記録がそれより少なくなったら止まる（ステップアウト、CALL のステップオーバー）。
/// </summary>
/// <remarks>
/// 1命令ずつ呼び出しの記録（<see cref="e500_debug_frames"/>）を更新しながら進める。HALT・電源 OFF の間はブレークポイントを見ない。
/// 読み出しウォッチ（<see cref="e500_debug_watch_reads"/>）の番地を読んだ命令のあとで止まる。デバッグサーバー e500dbg が使う。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="cycles">実行するサイクル数の上限（0〜10240000）。</param>
/// <param name="flags">ビット0：最初の命令ではブレークポイントを見ない（ブレークポイントで止まったところから進めるとき）。</param>
/// <param name="depth">0 以上なら、呼び出しの記録がこの数より少なくなったら止まる。負なら見ない。</param>
/// <returns>
/// 戻り値 0：サイクルを実行した、1：未定義命令、2：ブレークポイント（その命令はまだ実行していない）、
/// 3：呼び出しの記録が depth より少なくなった、
/// 4：命令が読み出しウォッチの番地を読んだ（その命令は実行済み。番地は e500_debug_read_hit）、-1：引数が違う。
/// </returns>
API int e500_debug_run(Machine *m, int cycles, int flags, int depth) {
    if (!m || cycles < 0 || cycles > MaxRunCycles)
        return -1;
    auto target = m->cpu.cycles + cycles;
    m->scanKeys();
    bool first = true;
    m->readHit = Machine::NoAddress;
    while (m->cpu.cycles < target) {
        if (m->cpu.fault)
            return 1;
        bool running = !(m->cpu.halt || m->cpu.off) || m->cpu.prefixed;
        if (running && !(first && (flags & 1)) && m->isBreak(m->cpu.reg.x.p))
            return 2;
        first = false;
        m->debugStep(target - m->cpu.cycles);
        if (m->readHit != Machine::NoAddress) {
            // A read from elsewhere than the filter's place goes by unseen.
            if (m->readFilter == Machine::NoAddress || (m->cpu.reg.x.p & 0xfffff) == m->readFilter)
                return m->cpu.fault ? 1 : 4;
            m->readHit = Machine::NoAddress;
        }
        if (depth >= 0 && int(m->frames.size()) < depth)
            return m->cpu.fault ? 1 : 3;
    }
    return m->cpu.fault ? 1 : 0;
}
/// <summary>
/// 1命令だけ実行する（HALT 中なら時間を少し進める）。戻り値は 0、未定義命令なら 1。
/// </summary>
/// <remarks>
/// プリフィクスとその命令は1つとして実行し、呼び出しの記録を更新する。HALT・電源 OFF の間は 3 サイクルまで進める。
/// ブレークポイントは見ない。
/// </remarks>
/// <param name="m">本体。</param>
/// <returns>0：実行した。1：未定義命令で止まっている（またはこの命令で止まった）。-1：m が null。</returns>
API int e500_debug_step(Machine *m) {
    if (!m)
        return -1;
    if (m->cpu.fault)
        return 1;
    m->scanKeys();
    m->debugStep();
    return m->cpu.fault ? 1 : 0;
}
/// <summary>
/// 呼び出しの記録を out に（1つ 4 語：呼んだ番地・飛び先・S・割り込みなら 1）古い順に max 個まで書き、全部の数を返す。
/// </summary>
/// <remarks>
/// 記録は e500_debug_run・e500_debug_step・e500_debug_call が積み、戻り先が取り出されたら外す（4096 個を超えたら古いものから捨てる）。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="out">max × 4 個の書き込み先。null なら数だけを返す。</param>
/// <param name="max">書く記録の数の上限。</param>
/// <returns>記録の全部の数（書いた数ではない）。m が null なら 0。</returns>
API int e500_debug_frames(Machine *m, uint32_t *out, int max) {
    if (!m)
        return 0;
    int n = int(m->frames.size());
    for (int i = 0; out && i < n && i < max; i++) {
        auto &f = m->frames[i];
        out[i * 4] = f.site;
        out[i * 4 + 1] = f.target;
        out[i * 4 + 2] = f.sp;
        out[i * 4 + 3] = f.interrupt;
    }
    return n;
}
// Calls entry as CALLF (far) or CALL would from returnAddress: the return
// address goes on the S stack (3 bytes or the low 2), the CPU leaves HALT,
// and the call is the newest frame. The debug server stops at returnAddress.
/// <summary>
/// entry を呼ぶ：戻り先 returnAddress を S に積み（far なら 3 バイト、そうでなければ下位 2 バイト）、HALT を解いて飛ぶ。
/// </summary>
/// <remarks>
/// 実行はしない。続けて <see cref="e500_debug_run"/> で動かし、returnAddress に置いたブレークポイントで戻りを捕まえる。
/// 呼び出しの記録にも1つ積む。HALT していた本体なら、戻ったあとで <see cref="e500_debug_halt"/> で元に戻す。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="entry">呼ぶ番地（下位20ビットを使う）。</param>
/// <param name="returnAddress">戻り先の番地。far でなければ下位16ビットだけを積む。</param>
/// <param name="far">0 以外なら CALLF（RETF で戻る）、0 なら CALL（RET で戻る）として積む。</param>
/// <returns>1：飛んだ。0：m が null、電源 OFF、CPU のエラーで止まっている。</returns>
API int e500_debug_call(Machine *m, int entry, int returnAddress, int far) {
    if (!m || m->cpu.off || m->cpu.fault)
        return 0;
    auto &r = m->cpu.reg.x;
    if (far) {
        r.s = (r.s - 3) & 0xfffff;
        m->Set_20(r.s, UINT32(returnAddress) & 0xfffff);
    } else {
        r.s = (r.s - 2) & 0xfffff;
        m->Set_16(r.s, WORD(returnAddress));
    }
    r.p = UINT32(entry) & 0xfffff;
    m->cpu.halt = false;
    m->frames.push_back({UINT32(returnAddress) & 0xfffff, r.p, r.s, 0});
    return 1;
}
/// <summary>
/// 呼び出しの記録を消す。
/// </summary>
/// <param name="m">本体。null なら何もしない。</param>
API void e500_debug_clear_frames(Machine *m) {
    if (m)
        m->frames.clear();
}
/// <summary>
/// 読み出しウォッチを list の count 個の番地にする（0 個で全部外す）。番地は、ミラーを実際の格納先に変換して覚える。
/// after が 0 以上なら、読んだ命令のあとの P がその番地のときだけ止まる（BASIC の行の始まりだけを捕まえる）。
/// </summary>
/// <remarks>
/// 前のウォッチは置き換え、最後に当たった番地（<see cref="e500_debug_read_hit"/>）も消す。<see cref="e500_debug_run"/> だけが止まる。
/// </remarks>
/// <param name="m">本体。null なら何もしない。</param>
/// <param name="list">見張る番地（下位20ビットを使う）。</param>
/// <param name="count">番地の数。list が null か count が 0 以下なら全部外す。</param>
/// <param name="after">0 以上なら絞り込む P の番地（下位20ビット）。負なら絞らない。</param>
API void e500_debug_watch_reads(Machine *m, const uint32_t *list, int count, int after) {
    if (!m)
        return;
    m->readHit = Machine::NoAddress;
    m->readFilter = after < 0 ? Machine::NoAddress : UINT32(after) & 0xfffff;
    if (!list || count <= 0) {
        m->readBits.clear();
        m->readBits.shrink_to_fit();
        return;
    }
    m->readBits.assign(AddressBitsSize, 0);
    for (int i = 0; i < count; i++)
        markAddress(m->readBits, m->mirror(list[i] & 0xfffff));
}
/// <summary>
/// 最後の e500_debug_run を止めた読み出しの番地（実際の格納先。なければ -1）。
/// </summary>
/// <param name="m">本体。</param>
/// <returns>番地（0〜FFFFF）。当たっていないか、m が null なら -1。</returns>
API int e500_debug_read_hit(Machine *m) {
    return m && m->readHit != Machine::NoAddress ? int(m->readHit) : -1;
}
// Debugger writes to the internal RAM: 00h-EEh, the plain bytes and BP, PX, PY. The
// AMC (EFh) and the I/O from F0h act when written, so they are refused.
/// <summary>
/// デバッガから内部メモリに書く：00h〜EEh（普通の所と BP・PX・PY）だけ。
/// AMC（EFh）と F0h からの I/O は、書くとすぐに動作に反映されるので断る。
/// 範囲の外を含めば何も書かずに 0。
/// </summary>
/// <remarks>値をそのまま書くだけで、UART などには伝えない。CLI（Session.cs）が使う。</remarks>
/// <param name="m">本体。</param>
/// <param name="at">先頭の内部メモリの番地（00h〜EEh）。</param>
/// <param name="data">書く中身（length バイト）。</param>
/// <param name="length">書くバイト数（1 以上、at + length が EFh 以下）。</param>
/// <returns>1：書いた。0：m か data が null、範囲が正しくない。</returns>
API int e500_debug_write_imem(Machine *m, int at, const BYTE *data, int length) {
    if (!m || !data || at < 0 || length <= 0 || length > IMEM_AMC || at > IMEM_AMC - length)
        return 0;
    std::copy_n(data, length, m->cpu.imem + at);
    return 1;
}
/// <summary>
/// HALT の状態を戻す（e500_debug_call の前に HALT していた本体を、戻ったあとで元のとおり待たせる）。
/// </summary>
/// <param name="m">本体。null か電源 OFF なら何もしない。</param>
/// <param name="on">0 以外なら HALT にする、0 なら HALT を解く。</param>
API void e500_debug_halt(Machine *m, int on) {
    if (m && !m->cpu.off)
        m->cpu.halt = on != 0;
}

// ---- 状態保存（スナップショット） ----
// 固定長のバイナリ。形式は先頭8バイトの magic（E500ST01・02・04・05）で区別する。
// Fixed-layout snapshot, local little-endian Windows x64 format v1.
/// <summary>
/// 形式1（magic は E500ST01）：32KB の内蔵 RAM だけを持つ、最初の形式。読み込みだけに使う。
/// </summary>
struct LegacySnapshot {
    char magic[8];
    SCREG reg;
    BYTE imem[256], ram[32768];
    Lcd lcd[2];
    BYTE pre1, pre2, halt, off;
    uint64_t cycles, ticks, ticks2;
};

// Format v2: the machine without the printer, which v3 appends.
/// <summary>
/// 形式2：内蔵 RAM とカードの容量、CPU、512KB のメモリ（40000-BFFFF）、LCD、タイマー。
/// </summary>
/// <remarks>magic は E500ST02。カードの容量はオフセット 12 にあり、あとの形式も同じ位置に置く。</remarks>
struct SnapshotV2 {
    char magic[8];
    uint32_t internalKB, cardKB;
    SCREG reg;
    BYTE imem[256], memory[0x80000];
    Lcd lcd[2];
    BYTE pre1, pre2, halt, off;
    uint64_t cycles, ticks, ticks2;
};
// v4 adds the printer and the CE-140F's view of a device code going by (v3 was
// never released). The card capacity stays at offset 12, where the desktop reads it.
/// <summary>
/// 形式4：形式2 に、プリンタとディスクのバス上の状態を加えたもの。
/// </summary>
/// <remarks>magic は E500ST04。</remarks>
struct Snapshot : SnapshotV2 {
    Ce126p::State printer;
    Ce140f::CodeState disk;
};
// v5 says which ROM it was taken with, so the native load itself refuses
// another model's or another ROM's machine, and keeps a prefix whose
// instruction has yet to run (a prefix no longer runs it within its own step).
/// <summary>
/// 形式5：形式4 に、ROM（容量とチェックサム）と、プリフィクスの途中かを加えたもの。
/// </summary>
/// <remarks>magic は E500ST05。今の形式で、e500_save はこの形式で書く。</remarks>
struct SnapshotV5 : Snapshot {
    /// <summary>romKB：ROM の容量（KB）。romSum：ROM のチェックサム（<see cref="Machine::romSum"/>）。</summary>
    uint32_t romKB, romSum;
    /// <summary>prefixed：プリフィクスの命令がまだ実行されていなければ 1。reserved：予約（すべて 0）。</summary>
    BYTE prefixed, reserved[7];
};
/// <summary>
/// 今の形式のスナップショットの大きさ（バイト）。
/// </summary>
/// <remarks><see cref="e500_save"/> に渡す領域は、この大きさにする。</remarks>
/// <returns>形式5（E500ST05）の大きさ。</returns>
API int e500_state_size() {
    return sizeof(SnapshotV5);
}
// The card capacity a snapshot was taken with, read here so that the desktop
// knows nothing of the layouts: -1 for data in no layout this build reads.
/// <summary>
/// 状態のデータに記録された RAM カードの容量（KB、なしは 0）。知らない形式なら -1。
/// 形式ごとのデータの配置はここだけで扱い、デスクトップ側には持たせない。
/// </summary>
/// <remarks>
/// 形式は大きさと magic で決める（E500ST01・02・04・05）。デスクトップ側は、読み込む前にカードのイメージを用意するのに使う。
/// 本体は要らない。
/// </remarks>
/// <param name="data">状態のデータ。</param>
/// <param name="size">data のバイト数。</param>
/// <returns>
/// カードの容量（KB）。形式1 は常に 0。data が null、大きさか magic が知らない形式、容量が正しくないなら -1。
/// </returns>
API int e500_state_card(const BYTE *data, int size) {
    if (!data)
        return -1;
    if (size == int(sizeof(LegacySnapshot)))
        return memcmp(data, "E500ST01", 8) ? -1 : 0;
    const char *magic = size == int(sizeof(SnapshotV5))   ? "E500ST05"
                        : size == int(sizeof(Snapshot))   ? "E500ST04"
                        : size == int(sizeof(SnapshotV2)) ? "E500ST02"
                                                          : nullptr;
    if (!magic || memcmp(data, magic, 8))
        return -1;
    uint32_t card;
    memcpy(&card, data + offsetof(SnapshotV2, cardKB), sizeof(card));
    return validCapacity(int(card), true) ? int(card) : -1;
}
// Whether two current snapshots hold the same machine, apart from the time it
// has run (the cycle count and the timers' progress): a machine left off, or
// halted with nothing changing, need not be written again.
/// <summary>
/// 2つの状態が、動いた時間（サイクル数とタイマーの経過）のほかは同じか。同じなら書き直さなくてよい。
/// </summary>
/// <remarks>
/// サイクル数と2つのタイマーの経過だけを 0 にして、残りをバイトごとに比べる。デスクトップ側の自動保存が使う。
/// </remarks>
/// <param name="a">今の形式の状態（e500_save の出力）。</param>
/// <param name="b">比べる、今の形式の状態。</param>
/// <param name="size">a・b のバイト数。<see cref="e500_state_size"/> と同じであること。</param>
/// <returns>1：同じ。0：違う、a か b が null、size が今の形式の大きさでない。</returns>
API int e500_state_same(const BYTE *a, const BYTE *b, int size) {
    if (!a || !b || size != int(sizeof(SnapshotV5)))
        return 0;
    auto x = std::make_unique<SnapshotV5>(), y = std::make_unique<SnapshotV5>();
    memcpy(x.get(), a, sizeof(SnapshotV5));
    memcpy(y.get(), b, sizeof(SnapshotV5));
    x->cycles = y->cycles = x->ticks = y->ticks = x->ticks2 = y->ticks2 = 0;
    return memcmp(x.get(), y.get(), sizeof(SnapshotV5)) == 0;
}
// A tape being played (or waiting to be) is not in a snapshot, so it holds one
// off; recording is not: saving leaves it running, and restoring ends it first.
/// <summary>カセットが再生中か、再生を待つ区間があるか（状態の保存と読み込みを断る理由）。</summary>
/// <param name="m">本体（null でない）。</param>
/// <returns>再生中か、再生を待つ区間があれば true。</returns>
static bool tapePlaying(const Machine *m) {
    return m->tape.playing() || m->tape.pendingInput() != 0;
}
// The one place that says when a snapshot may be taken or restored; the
// desktop asks these too instead of keeping its own copy of the rule. The
// printer, and the CE-140F's part in its codes, go into the snapshot, so the
// printer never holds one off.
/// <summary>
/// 状態保存してよいか（CPU のエラー中や CE-140F の転送中・ファイルを開いている間は不可）。
/// </summary>
/// <remarks>
/// ほかにも、UART が文字を送受信している間（<see cref="SerialPort::quiescent"/>）と、カセットが再生中か
/// 再生を待つ区間がある間は不可。録音中は保存できる（録音は続く）。<see cref="e500_save"/> も同じ規則で断る。
/// </remarks>
/// <param name="m">本体。</param>
/// <returns>1：保存してよい。0：保存できない状態か、m が null。</returns>
API int e500_can_save(Machine *m) {
    return m && !m->cpu.fault && m->disk.canSnapshot() && m->serial.quiescent(m->cpu.imem) && !tapePlaying(m);
}
// Restoring cannot resume a CE-140F transfer or open file.
/// <summary>
/// 状態を読み込んでよいか（CE-140F の転送中・ファイルを開いている間は不可）。
/// </summary>
/// <remarks>
/// ほかにも、UART が文字を送受信している間と、カセットが再生中か再生を待つ区間がある間は不可。
/// 録音中なら、録音を終えてから読み込む（<see cref="restoreSnapshot"/>）。
/// CPU のエラー中でも読み込める。<see cref="e500_load"/> も同じ規則で断る。
/// </remarks>
/// <param name="m">本体。</param>
/// <returns>1：読み込んでよい。0：読み込めない状態か、m が null。</returns>
API int e500_can_load(Machine *m) {
    return m && m->disk.canSnapshot() && m->serial.quiescent(m->cpu.imem) && !tapePlaying(m);
}
/// <summary>
/// 状態を out に保存する。size は e500_state_size と同じであること。保存できない状態なら 0。
/// </summary>
/// <remarks>
/// 今の形式（E500ST05）で、CPU・内部メモリ・RAM（40000〜BFFFF）・LCD・タイマー・プリンタとディスクのバス上の状態・ROM の
/// 容量とチェックサムを書く。キー、音声、UART、カセット、CE-140F のフォルダ、プリンタの紙は入らない。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="out">書き込み先（size バイト）。</param>
/// <param name="size">out のバイト数。<see cref="e500_state_size"/> と同じであること。</param>
/// <returns>1：保存した。0：out が null、size が違う、<see cref="e500_can_save"/> が断る状態（m が null を含む）。</returns>
API int e500_save(Machine *m, BYTE *out, int size) {
    if (!out || size != sizeof(SnapshotV5) || !e500_can_save(m))
        return 0;
    auto holder = std::make_unique<SnapshotV5>();
    auto &s = *holder;
    memcpy(s.magic, "E500ST05", 8);
    s.romKB = uint32_t(m->romKB);
    s.romSum = m->romSum;
    s.prefixed = m->cpu.prefixed;
    memset(s.reserved, 0, sizeof(s.reserved));
    s.internalKB = m->internalKB;
    s.cardKB = m->cardKB;
    s.reg = m->cpu.reg;
    memcpy(s.imem, m->cpu.imem, 256);
    memcpy(s.memory, m->mem.data() + Machine::CardStart, sizeof(s.memory));
    s.lcd[0] = m->lcd[0];
    s.lcd[1] = m->lcd[1];
    s.pre1 = m->cpu.pre_1;
    s.pre2 = m->cpu.pre_2;
    s.halt = m->cpu.halt;
    s.off = m->cpu.off;
    s.cycles = m->cpu.cycles;
    s.ticks = m->cpu.ticks;
    s.ticks2 = m->cpu.ticks2;
    s.printer = m->printer.save();
    s.disk = m->disk.saveCode();
    memcpy(out, &s, sizeof(s));
    return 1;
}
// Reads data in any layout this build knows into s, an older one brought up to
// the current layout; false for a size or magic it does not know.
/// <summary>
/// 状態のデータを今の形式の s に読む。古い形式（ST01・ST02・ST04）は今の形式に直す。知らない形式なら false。
/// </summary>
/// <remarks>
/// 古い形式には ROM の記録がないので、m の ROM の容量とチェックサムを入れる。プリンタとディスクの状態がない形式には、
/// 待機の状態を入れる。中身が正しいかは <see cref="snapshotFits"/> で確かめる。
/// </remarks>
/// <param name="m">読み込み先の本体（ROM の記録に使う。変えない）。</param>
/// <param name="data">状態のデータ。</param>
/// <param name="size">data のバイト数（形式を決める）。</param>
/// <param name="s">読んだ状態の書き込み先。</param>
/// <returns>読めたら true。大きさか magic が知らない形式なら false。</returns>
static bool readSnapshot(const Machine *m, const BYTE *data, int size, SnapshotV5 &s) {
    // Older formats have no ROM to compare (the desktop's file checks it) and no prefix pending.
    s.romKB = uint32_t(m->romKB);
    s.romSum = m->romSum;
    s.prefixed = 0;
    memset(s.reserved, 0, sizeof(s.reserved));
    // Older formats come from before what they lack, which was idle when they could be taken.
    s.printer = Ce126p().save();
    s.disk = Ce140f().saveCode();
    if (size == sizeof(LegacySnapshot)) {
        LegacySnapshot old;
        memcpy(&old, data, sizeof(old));
        if (memcmp(old.magic, "E500ST01", 8))
            return false;
        // The 32KB of internal RAM ends at C0000, as it does now.
        // 32KB の内蔵 RAM は、今と同じく C0000 の手前で終わる。
        constexpr size_t LegacyRamOffset = Machine::InternalEnd - sizeof(old.ram) - Machine::CardStart;
        memcpy(s.magic, "E500ST05", 8);
        s.internalKB = 32;
        s.cardKB = 0;
        s.reg = old.reg;
        memcpy(s.imem, old.imem, 256);
        memset(s.memory, 0xff, sizeof(s.memory));
        memcpy(s.memory + LegacyRamOffset, old.ram, 32768);
        s.lcd[0] = old.lcd[0];
        s.lcd[1] = old.lcd[1];
        s.pre1 = old.pre1;
        s.pre2 = old.pre2;
        s.halt = old.halt;
        s.off = old.off;
        s.cycles = old.cycles;
        s.ticks = old.ticks;
        s.ticks2 = old.ticks2;
    } else if (size == sizeof(SnapshotV2)) {
        memcpy(static_cast<SnapshotV2 *>(&s), data, sizeof(SnapshotV2));
        if (memcmp(s.magic, "E500ST02", 8))
            return false;
        memcpy(s.magic, "E500ST05", 8);
    } else if (size == sizeof(Snapshot)) {
        memcpy(static_cast<Snapshot *>(&s), data, sizeof(Snapshot));
        if (memcmp(s.magic, "E500ST04", 8))
            return false;
        memcpy(s.magic, "E500ST05", 8);
    } else if (size == sizeof(s))
        memcpy(&s, data, sizeof(s));
    else
        return false;
    return true;
}
// Whether s is a state this machine can be in: its ROM, its RAM, and every
// field in range, so that the restore that follows cannot fail.
/// <summary>
/// s がこの本体のありうる状態か（同じ ROM、使える RAM の容量、各項目の範囲、2つの機器の線の一致）。
/// </summary>
/// <param name="m">読み込み先の本体。</param>
/// <param name="s">確かめる状態（<see cref="readSnapshot"/> が読んだもの）。</param>
/// <returns>ありうる状態なら true。</returns>
static bool snapshotFits(const Machine *m, const SnapshotV5 &s) {
    // Between steps the addressing is normal unless a prefix's instruction is
    // still to run; any other value would send every later access astray.
    // プリフィクスの途中の状態でなければ、アドレッシングは通常（1）。ほかの値なら、あとの読み書きの番地がずれる。
    bool prefixOk =
            s.prefixed ? (s.prefixed == 1 && s.pre1 <= 3 && s.pre2 <= 3 && !s.halt) : (s.pre1 == 1 && s.pre2 == 1);
    if (memcmp(s.magic, "E500ST05", 8) || s.romKB != uint32_t(m->romKB) || s.romSum != m->romSum || !prefixOk ||
        std::any_of(std::begin(s.reserved), std::end(s.reserved), [](BYTE b) { return b != 0; }) ||
        !validInternal(s.internalKB, m->standardKB) || !validCapacity(s.cardKB, true) || s.halt > 1 || s.off > 1 ||
        s.reg.x.p > 0xfffff || s.ticks >= OldSecTimerCycles || s.ticks2 >= OldMsecTimerCycles ||
        s.cycles > UINT64_MAX - MaxRunCycles)
        return false;
    for (auto &l : s.lcd)
        if (l.page > 7 || l.column > 63 || l.start > 63 || l.on > 1)
            return false;
    // The two devices see the same lines, so their levels agree (an older
    // snapshot has none, all zero).
    // 2つの機器は同じ線を見ているので、線の状態は一致していなければならない。
    return Ce126p::valid(s.printer, s.cycles) && Ce140f::validCode(s.disk, s.cycles) &&
           s.printer.oldXout == s.disk.oldXout && s.printer.oldBusy == s.disk.oldBusy;
}
// Puts the machine in state s, which snapshotFits has passed.
/// <summary>
/// snapshotFits を通った状態 s に本体を戻す。hasLineLevels：s が線の状態を持つ形式（ST04・ST05）か。
/// </summary>
/// <remarks>
/// キーを離し、音声と UART の途中を捨て、カセットの時刻を合わせ直し（録音を終え、再生を待つ区間を捨てる）、
/// CPU のエラーを消し、LCD のドットを数え直す。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="s">戻す状態。hasLineLevels が false なら、線の状態をここで書き入れる。</param>
/// <param name="hasLineLevels">s が線の状態を持つ形式（ST04・ST05）なら true。</param>
static void restoreSnapshot(Machine *m, SnapshotV5 &s, bool hasLineLevels) {
    m->tape.resetTimeline(m->cpu.cycles, s.cycles);
    m->internalKB = s.internalKB;
    m->cardKB = s.cardKB;
    m->cpu.reg = s.reg;
    memcpy(m->cpu.imem, s.imem, 256);
    memcpy(m->mem.data() + Machine::CardStart, s.memory, sizeof(s.memory));
    m->lcd[0] = s.lcd[0];
    m->lcd[1] = s.lcd[1];
    m->cpu.pre_1 = s.pre1;
    m->cpu.pre_2 = s.pre2;
    m->cpu.prefixed = s.prefixed != 0;
    m->cpu.halt = s.halt;
    m->cpu.off = s.off;
    m->cpu.fault = false;
    m->cpu.cycles = s.cycles;
    m->cpu.ticks = s.ticks % SecTimerCycles;
    m->cpu.ticks2 = s.ticks2 % MsecTimerCycles;
    m->keys.fill(0);
    m->audio.clear();
    m->samplePhase = 0;
    m->serial.reset();
    // An older snapshot has no levels for the lines: the tone starts from its
    // beginning and they are taken from the loaded ports, so XOUT high in it is
    // not seen to rise on the first step. A current one has them, and the tone
    // goes on from the saved level.
    // 古い形式には線の状態がないので、音は最初から始め、線の状態は読み込んだポートから決める。
    // 今の形式では、保存した XOUT の値から音を続ける（どちらも、偽の立ち上がりを作らないため）。
    if (!hasLineLevels) {
        m->lastSoundMode = m->soundMode();
        m->tonePhase = 0;
        auto bus = m->busLevels(m->lastSoundMode);
        s.printer.oldXout = s.disk.oldXout = bus.xout;
        s.printer.oldBusy = s.disk.oldBusy = bus.busy;
    } else
        m->restartTone(s.printer.oldXout != 0);
    m->disk.restoreCode(s.disk, s.cycles);
    m->printer.restore(s.printer, s.cycles);
    m->scanKeys();
    m->dotsResync();
}
/// <summary>
/// 状態を読み込む。古い形式（ST01・ST02・ST04）は今の形式に直してから読む。
/// すべて検査してから書き換えるので、不正なデータなら何も変えずに 0 を返す。
/// </summary>
/// <remarks>
/// 読める形式は ST01・ST02・ST04・ST05。ST05 は ROM の容量とチェックサムが違えば断る。内蔵 RAM と RAM カードの容量は、
/// 状態に記録された値になる。読み込むと、キーを離し、音声と UART の途中を捨て、カセットの録音を終えて再生を待つ区間を捨て、
/// CPU のエラーを消す。
/// </remarks>
/// <param name="m">本体。</param>
/// <param name="data">状態のデータ（e500_save の出力か、古い形式）。</param>
/// <param name="size">data のバイト数（形式を決める）。</param>
/// <returns>
/// 1：読み込んだ。0：data が null、<see cref="e500_can_load"/> が断る状態（m が null を含む）、知らない形式、
/// この本体でありえない状態（別の ROM、使えない容量、範囲の外の値）。0 のときは何も変えない。
/// </returns>
API int e500_load(Machine *m, const BYTE *data, int size) {
    if (!data || !e500_can_load(m))
        return 0;
    auto holder = std::make_unique<SnapshotV5>();
    auto &s = *holder;
    // Checked before anything changes, so a bad one leaves the machine as it was;
    // the restores below then cannot fail.
    if (!readSnapshot(m, data, size, s) || !snapshotFits(m, s))
        return 0;
    bool hasLineLevels = size == int(sizeof(Snapshot)) || size == int(sizeof(SnapshotV5));
    restoreSnapshot(m, s, hasLineLevels);
    return 1;
}
