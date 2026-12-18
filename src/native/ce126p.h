// SPDX-License-Identifier: GPL-2.0-or-later
// CE-126P thermal printer on the 11-pin bus, as the PC-E500 ROM drives it.
// Protocol: https://github.com/litchi-gh/pc-e500_tools/blob/main/Analysis/CE-126P_PRINTER.md
//
// CE-126P（11ピン接続のサーマルプリンタ）のエミュレーション。
// ROM のプリンタドライバが 11ピンバスに出す信号（XOUT・BUSY・DOUT）を CPU の
// 命令ごとに受け取り、ACK を返しながらデバイスコードと印字データを解読する。
// 印字された行は内部の紙バッファにためておき、デスクトップ側が read で取り出す。
#pragma once
#include <cstdint>
#include <deque>
#include <string>
#include <vector>
#include "devicecode.h"

/// <summary>
/// CE-126P プリンタ本体。
/// </summary>
/// <remarks>
/// バス上の状態は3つの段階で進む。
/// - Idle：何も受け取っていない。
/// - Device：XOUT が High の間、デバイスコードを1ビットずつ受け取る（LSB から）。
///   0Fh（有無の確認）か 20h（行が続く）なら選択されて Data へ、それ以外なら Idle へ戻る。
/// - Data：XOUT が Low の間、印字データを1バイトずつ受け取る。0Dh で行を紙に送り、
///   0Eh・0Fh で選択を終える。
/// 行の途中で XOUT が立ち上がると Device に移り、8ビットそろう前に下がれば（音）行の受信に戻る。
/// </remarks>
class Ce126p {
public:
    /// <summary>1行の桁数（CE-126P は24桁）。</summary>
    static constexpr int Columns = 24;
    /// <summary>接続されているか。false の間は ACK を返さず、ROM は LPRINT を読み飛ばす（印字の途中なら Printer error）。</summary>
    bool connected = true;
    /// <summary>プリンタが出している ACK 信号（11ピンの ACK は各機器のワイヤード OR）。</summary>
    bool ack = false;
    // External cassette remote output. CPU reset/snapshots do not rewind it;
    // only a complete 10h/00h device code or disconnection changes the motor.
    /// <summary>
    /// カセットのリモート（モーター）の出力。デバイスコード 10h を受け取り終えると true、00h で false になる。
    /// </summary>
    /// <remarks>
    /// 本体のリセットと状態保存では変わらない（<see cref="resetBus"/> も変えない）。未接続になると false になる。
    /// </remarks>
    bool remoteMotor = false;
    /// <summary>
    /// CPU の命令ごとに呼ばれ、バスの信号の変化を処理する。
    /// </summary>
    /// <remarks>未接続の間は ACK とモーターを落とし、線の状態だけを追う。1秒バスが動かなければ選択を終える。</remarks>
    /// <param name="now">CPU のサイクル数（タイムアウトの判定に使う）。</param>
    /// <param name="xout">XOUT 信号（High でデバイスコード、Low でデータ）。</param>
    /// <param name="busy">BUSY 信号（ROM が1ビットごとに上げ下げするストローブ）。</param>
    /// <param name="dout">DOUT 信号（送られてくる1ビットの値）。</param>
    void tick(uint64_t now, bool xout, bool busy, bool dout);
    /// <summary>
    /// バス上の状態を待機（Idle）に戻す。送りかけの行も捨てる。紙バッファと、線の前回の状態は残す。
    /// </summary>
    /// <remarks>最後にバスが動いた時刻も 0 に戻す（RESET でサイクル数が 0 から数え直すため）。</remarks>
    void resetBus();
    // Printed lines in the PC-E500 character set, each ending in '\n'.
    /// <summary>
    /// 印字済みの行を PC-E500 の文字コードで取り出し、取り出した分を紙バッファから消す。
    /// </summary>
    /// <param name="out">取り出し先。</param>
    /// <param name="length">out の大きさ（バイト）。</param>
    /// <returns>取り出したバイト数（各行は '\n' で終わる）。out が null か length が 0 以下なら 0。</returns>
    int read(uint8_t *out, int length);
    // Bit 0: connected. Bit 1: busy on the bus - taking the bits of a code (any
    // device's) or a line's bytes; not while XOUT waits for a first bit.
    /// <summary>
    /// 状態のビット。bit 0：接続中。bit 1：デバイスコードのビットか行のバイトを受け取り中。
    /// </summary>
    /// <returns>状態のビット。未接続なら 0。</returns>
    int status() const {
        bool receiving = phase == Data || (phase == Device && !code.waiting());
        return connected ? (1 | (receiving ? 2 : 0)) : 0;
    }
    // Where the printer is on the bus, carried in a snapshot so that one taken
    // mid-code or mid-line resumes the ROM's driver against a printer that
    // remembers where it was.
    /// <summary>
    /// スナップショット（状態保存）に入れるバス上の状態。固定長のバイナリとしてそのまま保存する。
    /// 行の途中で保存しても、読み込めば続きを印字できる。
    /// </summary>
    struct State {
        /// <summary>
        /// phase：段階（0 Idle、1 Device、2 Data）。resume：コードのあと戻る段階。codeBits・codeValue：受け取り中の
        /// デバイスコード。bits・value：受け取り中の印字データ。ack・oldBusy・oldXout：ACK と線の前回の状態（0 か 1）。
        /// length：line の文字数。reserved：予約（すべて 0）。
        /// </summary>
        uint8_t phase, resume, codeBits, codeValue, bits, value, ack, oldBusy, oldXout, length, reserved[6];
        /// <summary>受け取り中の行（length より後ろは 0）。</summary>
        uint8_t line[Columns];
        /// <summary>最後にバスが動いたサイクル数（待機中は 0）。</summary>
        uint64_t lastActivity;
    };
    /// <summary>
    /// 今のバス上の状態を State にして返す。待機中なら、意味のない項目（時刻など）は 0 にする。
    /// </summary>
    /// <returns>スナップショットに入れる状態。紙バッファと接続は入らない。</returns>
    State save() const;
    // Whether the printer could be in this state by time now.
    /// <summary>
    /// State がプリンタのありうる状態か（各項目の範囲と、項目どうしの整合）を確かめる。
    /// </summary>
    /// <param name="s">確かめる状態。</param>
    /// <param name="now">読み込み先のサイクル数（待機中でなければ、lastActivity がこれより後なら不正）。</param>
    /// <returns>ありうる状態なら true。</returns>
    static bool valid(const State &s, uint64_t now);
    // False, changing nothing, for a state valid refuses.
    /// <summary>
    /// State を復元する。valid が断る状態なら何も変えずに false を返す。
    /// 接続されていなければ、復元したうえで待機に戻す。
    /// </summary>
    /// <param name="s">復元する状態（<see cref="save"/> の戻り値）。</param>
    /// <param name="now">読み込み先のサイクル数。</param>
    /// <returns>復元したら true。</returns>
    bool restore(const State &s, uint64_t now);
    // The line the ROM sent, decoded back from the printer's codes.
    /// <summary>
    /// ROM がプリンタ用に変換して送った文字コードを、PC-E500 の文字コードに戻す。
    /// </summary>
    /// <remarks>ROM（EA9C9h）の変換の逆。30h は 'O'、F0h は '0'、F1h〜F8h は元の記号のコードにし、ほかはそのまま返す。</remarks>
    /// <param name="code">プリンタに送られてきた文字コード。</param>
    /// <returns>PC-E500 の文字コード。</returns>
    static uint8_t toE500(uint8_t code);

private:
    /// <summary>バス上の段階（クラスの説明を参照）。</summary>
    enum Phase {
        /// <summary>何も受け取っていない。</summary>
        Idle,
        /// <summary>XOUT が High の間、デバイスコードを受け取っている。</summary>
        Device,
        /// <summary>選択されて、印字データを受け取っている。</summary>
        Data
    } phase = Idle;
    // The lines as last seen, kept up while unplugged and across resetBus:
    // they are the bus's, and a device plugged in under XOUT already high must
    // not take that for the start of a code.
    /// <summary>
    /// 前回の tick での BUSY と XOUT（立ち上がり・立ち下がりの検出用）。線の状態なので、
    /// 未接続の間も追い、resetBus でも残す（XOUT が High のまま接続しても、コードの始まりとみなさない）。
    /// </summary>
    bool oldBusy = false, oldXout = false;
    /// <summary>最後にバスが動いたサイクル数（1秒動かなければ選択を終える）。</summary>
    uint64_t lastActivity = 0;
    /// <summary>受け取り中のデバイスコード。code.resume は、Device に移る前の段階（音のあと戻る先、Idle か Data）。</summary>
    BusCode<Phase> code;
    /// <summary>受け取り中の印字データのビット数（0〜8）と、組み立て中のバイト。</summary>
    int bits = 0;
    uint8_t value = 0;
    /// <summary>受け取り中の行（0Dh で紙へ送る）。</summary>
    std::vector<uint8_t> line;
    /// <summary>印字済みでまだ read されていない紙（最大 64KB、あふれたら古い行から捨てる）。</summary>
    std::deque<uint8_t> paper;
    /// <summary>
    /// 受け取った1バイトの印字データを処理する（文字・0Dh・0Eh・0Fh）。
    /// </summary>
    /// <remarks>
    /// 0Dh：行末の空白を除き、文字コードを戻して紙に送る。0Eh・0Fh：選択を終えて待機に戻る。
    /// 20h 以上の文字：24桁まで行にためる（超えた分は捨てる）。ほかの値は無視する。
    /// </remarks>
    /// <param name="b">受け取ったバイト。</param>
    void byte(uint8_t b);
};
