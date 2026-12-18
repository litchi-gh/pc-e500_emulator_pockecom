// SPDX-License-Identifier: GPL-2.0-or-later
// The device code as every device on the 11-pin bus takes it, shared by the
// CE-126P and the CE-140F so that the two cannot drift apart.
//
// 11ピンバスのデバイスコードの受け取り（CE-126P と CE-140F で共通）。
// ROM は XOUT を High にしてから、1ビットごとに BUSY を上げ下げし、DOUT に LSB から
// 8ビットのコードを出す。応答する機器は ACK を High にしてビットを待ち、BUSY の立ち上がりで
// 1ビット取って ACK を下げ、立ち下がりで次のビットのために ACK を上げる。
// 8ビットそろう前に XOUT が下がったら、コードではなく音（BEEP など）だったとみなす。
#pragma once
#include <cstdint>

// The CPU runs one execution cycle per three periods of the 2.304 MHz clock:
// 768,000 cycles a second, as on the real machine. Everything that turns
// cycles into time (timers, tones, audio, timeouts) is derived from this.
/// <summary>
/// 1秒あたりの CPU の実行サイクル数（実機と同じ 2.304 MHz ÷ 3 = 768 kHz）。
/// </summary>
/// <remarks>
/// サイクル数を時間に直すもの（タイマー、音、音声、タイムアウト、UART の1文字の長さ）は、すべてこの値から求める。
/// </remarks>
constexpr uint64_t CpuHz = 768000;

/// <summary>
/// デバイスコード1つ分の受け取りの状態。どの段階に移るか・ACK をどうするかは各機器が決める。
/// </summary>
struct DeviceCode {
    /// <summary>受け取ったビット数（0〜8）と、組み立て中のコード（LSB から）。</summary>
    uint8_t bits = 0, value = 0;
    /// <summary>
    /// XOUT の立ち上がりで、新しいコードの受け取りを始める。
    /// </summary>
    /// <remarks><see cref="bits"/> と <see cref="value"/> を 0 に戻す。</remarks>
    void start() {
        bits = 0;
        value = 0;
    }
    /// <summary>
    /// BUSY の立ち上がり：1ビット取る（8ビットそろっていれば無視）。
    /// </summary>
    /// <param name="bit">DOUT の値。取ったビットは <see cref="value"/> の、<see cref="bits"/> 番目のビットに入る。</param>
    void rise(bool bit) {
        if (bits < 8)
            value |= uint8_t(bit) << bits++;
    }
    /// <summary>
    /// 8ビットそろったか。
    /// </summary>
    /// <returns><see cref="bits"/> が 8 なら true。</returns>
    bool complete() const { return bits == 8; }
    /// <summary>
    /// まだ1ビットも来ていないか（XOUT が High のまま待っている）。
    /// </summary>
    /// <returns><see cref="bits"/> が 0 なら true。</returns>
    bool waiting() const { return bits == 0; }
    /// <summary>
    /// 保存した状態としてありうるか（受け取ったビットより上の桁が立っていない）。
    /// </summary>
    /// <remarks>スナップショットを読み込むとき、CE-126P と CE-140F が状態を確かめるのに使う。</remarks>
    /// <param name="bits">受け取ったビット数。</param>
    /// <param name="value">組み立て中のコード。</param>
    /// <returns>
    /// <paramref name="bits"/> が 8 以下で、8 未満なら <paramref name="value"/> の <paramref name="bits"/> 番目より上のビットが
    /// すべて 0 のとき true。
    /// </returns>
    static bool valid(uint8_t bits, uint8_t value) { return bits <= 8 && (bits == 8 || (value >> bits) == 0); }
};

// Going into a code and back out of it, the same on both devices: a code
// starts on the rise of XOUT from whatever the device was doing, and a tone -
// XOUT down before the eighth bit - goes back to that.
/// <summary>
/// デバイスコードの段階への出入り（2つの機器で共通）。
/// </summary>
/// <typeparam name="Phase">機器の段階の型で、Phase{}（最初の値）が待機であること。</typeparam>
template <class Phase> struct BusCode : DeviceCode {
    /// <summary>Device に移る前の段階（音のあと戻る先）。</summary>
    Phase resume{};
    /// <summary>
    /// XOUT の立ち上がり：今の段階を resume に残し、device に移ってコードの受け取りを始める。
    /// </summary>
    /// <param name="phase">機器の今の段階（device に書き換える）。</param>
    /// <param name="device">機器のデバイスコードの段階。</param>
    void begin(Phase &phase, Phase device) {
        resume = phase;
        phase = device;
        start();
    }
    /// <summary>
    /// 8ビットそろう前に XOUT が下がった（音）なら、phase を resume に戻して true を返す。
    /// </summary>
    /// <param name="phase">機器の今の段階。</param>
    /// <param name="xout">XOUT 信号。</param>
    /// <returns>
    /// 音だったら true（<paramref name="phase"/> は <see cref="resume"/> に戻る）。XOUT が High のまま、
    /// または8ビットそろっていれば false で、何も変えない。
    /// </returns>
    bool tone(Phase &phase, bool xout) {
        if (xout || complete())
            return false;
        phase = resume;
        return true;
    }
    // XOUT held high from idle with no bit (a tone mode, a program setting the
    // line) is no code: the ROM sends its first bit right after the ACK it
    // waits a few polls for. Past the device's timeout it is let go quietly,
    // with no error and no ACK held up on the wired-OR line.
    /// <summary>
    /// 待機から始まったコードが、まだ1ビットも来ていないか。この状態のまま機器の
    /// タイムアウトを過ぎたら、エラーにせず待機に戻る（ACK も下げる）。
    /// </summary>
    /// <returns>1ビットも来ておらず、<see cref="resume"/> が待機（Phase{}）なら true。</returns>
    bool unanswered() const { return waiting() && resume == Phase{}; }
};
