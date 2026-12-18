// SPDX-License-Identifier: GPL-2.0-or-later
// Protocol reference: ../../../../Sharp_ce140f_emul/{main.cpp,commands.cpp,protocol.md}
//
// CE-140F（ポケットディスクドライブ、X: ドライブ）のエミュレーション。
// ディスクの代わりに PC のフォルダを使い、ROM がパケットで送るコマンド
// （SAVE・LOAD・FILES・OPEN など）をフォルダ上のファイル操作に置き換える。
#pragma once
#include <cstdint>
#include <filesystem>
#include <vector>
#include <array>
#include <string>
#include "devicecode.h"

/// <summary>
/// CE-140F ディスクドライブ本体。
/// </summary>
/// <remarks>
/// 11ピンバス上のやり取りは次の段階で進む。
/// - Device：XOUT が High の間、デバイスコードを1ビットずつ受け取る。ACK を返すのは
///   1ビット目が 1 のコード（41h と同じ）だけで、そのコードには8ビットすべてに応答する。
///   41h なら自分が選ばれる。
/// - Selected → SelectedAck：41h を受け付けたことを ACK で知らせる。
/// - Receive：XOUT が Low の間、ROM からパケットを4ビット（ニブル）ずつ受け取る。
///   しばらく途切れたらパケットの終わりとみなし、command で処理する。
/// - TransmitGap → Transmit → TransmitAck：応答を4ビットずつ ROM に返す。
/// 転送の途中で XOUT が立ち上がると、いったん Device に移る。8ビットそろう前に下がれば
/// 音（BEEP など）とみなして転送に戻り、ほかの機器のコードなら転送を打ち切る。
/// </remarks>
class Ce140f {
public:
    /// <summary>ドライブが出している ACK 信号（ワイヤード OR）。</summary>
    bool ack = false;
    /// <summary>応答を返すときに4本のデータ線へ出す値（EIH の上位4ビットになる）。</summary>
    uint8_t lines = 0;
    /// <summary>
    /// フォルダをドライブとして接続する。
    /// </summary>
    /// <remarks>
    /// 接続し直すとき（フォルダや書き込み禁止の変更）は、受け取っている途中のデバイスコードの
    /// 受信状態を保つ。開いていたファイルと転送は閉じる。
    /// 開けないフォルダなら何も変えない（それまでのフォルダ・ファイル・転送のまま）。
    /// path は Windows では UTF-16、Linux では UTF-8。フォルダがなければ作る。リンク（ジャンクションを含む）は断る。
    /// </remarks>
    /// <param name="path">フォルダのパス。null か空文字列なら取り外す。</param>
    /// <param name="protect">書き込み禁止にするか。</param>
    /// <returns>接続できたか（取り外しは常に true）。</returns>
    bool mount(const std::filesystem::path::value_type *path, bool protect);
    /// <summary>
    /// CPU の命令ごとに呼ばれ、バスの信号の変化を処理する。
    /// </summary>
    /// <remarks>
    /// 未接続の間は線の状態だけを追う。パケットを受け取り終えたら <see cref="command"/> で処理して応答を返す。
    /// 5秒バスが動かなければ転送を打ち切ってエラーにする。
    /// </remarks>
    /// <param name="now">CPU のサイクル数。</param>
    /// <param name="xout">XOUT 信号。</param>
    /// <param name="busy">BUSY 信号（ROM のストローブ）。</param>
    /// <param name="data">E ポート出力（EOH）の下位4ビット。ビット2がデバイスコードの1ビット。</param>
    void tick(uint64_t now, bool xout, bool busy, uint8_t data);
    // Busy (4) counts from the acknowledge of our own code, not while any code
    // passes - except a code (a tone) cutting into a transfer, which goes on.
    /// <summary>
    /// 状態のビット。1：接続中、2：書き込み禁止、4：通信中（自分のコードを受け付けてから。
    /// 音などのコードが転送に割り込んでいる間も含む）、8：エラー、16：今は状態保存できない。
    /// </summary>
    /// <returns>状態のビット。未接続なら 0。</returns>
    int status() const {
        if (!mounted)
            return 0;
        // A code going by counts as the phase it cut into.
        // デバイスコードを受け取っている間は、割り込まれた段階（resume）で判定する。
        Phase at = phase == Device || phase == Selected ? code.resume : phase;
        bool busy = at >= SelectedAck;
        return 1 | (readOnly ? 2 : 0) | (busy ? 4 : 0) | (error ? 8 : 0) | (!canSnapshot() ? 16 : 0);
    }
    /// <summary>
    /// トレース（コマンドとエラーの記録）を文字列で取り出す。記録は消さない。
    /// </summary>
    /// <param name="out">書き込み先。終端に 0 を書く。</param>
    /// <param name="length">out の大きさ（バイト）。書く文字は length - 1 バイトまで（先頭から）。</param>
    /// <returns>書き込んだバイト数（終端の 0 を除く）。out が null か length が 1 未満なら 0。</returns>
    int trace(char *out, int length);
    /// <summary>
    /// 今、状態保存してよいか。転送中・ファイルを開いている間は不可。
    /// デバイスコードを受け取っているだけなら、41h を受け取り終えるまでは可（その状態は saveCode で保存する）。
    /// </summary>
    /// <returns>保存してよければ true。</returns>
    bool canSnapshot() const;
    // A device code going by with no transfer of ours under way - the printer's,
    // or our own before it is accepted - goes into a snapshot, so that the
    // printer never holds one off and a restored machine finishes the code.
    /// <summary>
    /// スナップショットに入れる、デバイスコードの受信状態。自分の転送がないときだけ意味を持つ。
    /// </summary>
    struct CodeState {
        /// <summary>
        /// phase：段階（0 Idle、1 Device、2 Selected だけを保存する）。bits・device：受け取ったビット数とコード。
        /// ack・oldBusy・oldXout：ACK と線の前回の状態（0 か 1）。reserved：予約（すべて 0）。
        /// </summary>
        uint8_t phase, bits, device, ack, oldBusy, oldXout, reserved[2];
        /// <summary>最後にバスが動いたサイクル数（待機中は 0）。</summary>
        uint64_t lastActivity;
    };
    /// <summary>
    /// 今のデバイスコードの受信状態を返す。待機中か保存できない状態なら、空（待機）を返す。
    /// </summary>
    /// <returns>受信状態。空のときも、線の前回の状態（oldBusy・oldXout）は入れる。</returns>
    CodeState saveCode() const;
    // Whether a device code could leave the drive in this state by time now.
    /// <summary>
    /// CodeState が、デバイスコードの受信でありうる状態かを確かめる。
    /// </summary>
    /// <param name="s">確かめる状態。</param>
    /// <param name="now">読み込み先のサイクル数（lastActivity がこれより後なら不正）。</param>
    /// <returns>ありうる状態なら true。</returns>
    static bool validCode(const CodeState &s, uint64_t now);
    // False, changing nothing, for a state validCode refuses. Unmounted, the
    // drive has no part in the bus and keeps none of it.
    /// <summary>
    /// CodeState を復元する。validCode が断れば何も変えずに false。未接続なら待機に戻すだけ。
    /// </summary>
    /// <remarks>未接続でも、線の前回の状態（oldBusy・oldXout）は復元する。</remarks>
    /// <param name="s">復元する状態（<see cref="saveCode"/> の戻り値）。</param>
    /// <param name="now">読み込み先のサイクル数。</param>
    /// <returns>復元したら true。</returns>
    bool restoreCode(const CodeState &s, uint64_t now);
    /// <summary>
    /// バス上の状態と転送中のデータを捨て、待機に戻す。開いているファイルと、線の前回の状態は残す。
    /// </summary>
    void resetBus();
    /// <summary>
    /// 本体の RESET：resetBus に加えて、開いているファイルと転送を閉じ、エラーを消す。接続は残す。
    /// </summary>
    /// <remarks>閉じる前に、PRINT# で書いたがまだ書き出していない分をファイルに書き出す（失敗はトレースに残す）。</remarks>
    void reset();
    /// <summary>
    /// 書きかけのファイル（PRINT# の書き込み先）を書き出す。
    /// </summary>
    ~Ce140f();
    /// <summary>
    /// 受け取ったパケット（末尾はチェックサム）を1つ処理し、ROM へ返す応答を返す。
    /// </summary>
    /// <remarks>
    /// 続きのパケットを待つコマンド（SAVE のデータ、PRINT# など）のあとなら、パケットはそのコマンドの続きとして扱う。
    /// 処理のたびにトレースにコマンドを書く。
    /// </remarks>
    /// <param name="packet">コマンドのバイト列とチェックサム。</param>
    /// <returns>
    /// 応答のバイト列（エラーなら、ROM が BASIC のエラーにする状態の1バイト）。未接続か、チェックサムが合わなければ 40h の1バイト。
    /// </returns>
    std::vector<uint8_t> command(const std::vector<uint8_t> &packet);

private:
    /// <summary>バス上の段階（クラスの説明を参照）。</summary>
    enum Phase {
        /// <summary>何もしていない。</summary>
        Idle,
        /// <summary>XOUT が High の間、デバイスコードを受け取っている。</summary>
        Device,
        /// <summary>コードを8ビット受け取り、XOUT と BUSY が下がるのを待っている。</summary>
        Selected,
        /// <summary>41h を受け付けたことを ACK で知らせている。</summary>
        SelectedAck,
        /// <summary>パケットをニブルずつ受け取っている。</summary>
        Receive,
        /// <summary>応答のニブルをデータ線に出し、ACK を上げて ROM のストローブを待っている。</summary>
        Transmit,
        /// <summary>ROM のストローブを受け、BUSY が下がるのを待っている。</summary>
        TransmitAck,
        /// <summary>次のニブルを出すまでの間。</summary>
        TransmitGap
    } phase = Idle;
    /// <summary>
    /// mounted：接続中。readOnly：書き込み禁止。error：直前のコマンドがエラー。
    /// oldBusy・oldXout：前回の信号（線の状態なので、未接続の間も追い、resetBus でも残す）。
    /// resumeAck：Device に移る前の ACK。
    /// </summary>
    bool mounted = false, readOnly = false, error = false, oldBusy = false, oldXout = false, resumeAck = false;
    /// <summary>
    /// deadline：SelectedAck と TransmitGap を終える時刻。lastByte：最後にバイトを受け取った時刻。
    /// lastActivity：最後にバスが動いた時刻（5秒動かなければタイムアウト）。
    /// </summary>
    uint64_t deadline = 0, lastByte = 0, lastActivity = 0;
    /// <summary>受け取り中のデバイスコード。code.resume は、Device に移る前の段階（音のあと戻る先）。</summary>
    BusCode<Phase> code;
    /// <summary>
    /// nibble：受信中のニブルの位置（0 か 1）。txNibble：応答の何ニブル目まで返したか。
    /// continuation：続きのパケットを待つコマンド。
    /// </summary>
    int nibble = 0, txNibble = 0, continuation = 0;
    /// <summary>受信中のバイトの下位ニブル。</summary>
    uint8_t low = 0;
    /// <summary>受信中のパケットと、返す応答。</summary>
    std::vector<uint8_t> rx, tx;
    /// <summary>ドライブとして使うフォルダ。</summary>
    std::filesystem::path root;
    /// <summary>トレースの記録（16KB を超えたら古い分を捨てる）。</summary>
    std::string log;
    /// <summary>
    /// 開いているファイル。mode：0 閉じている、1 読み出し、2 書き込み、3 追記。
    /// dirty：PRINT# で書いたがまだファイルに書き出していない（CLOSE などで書き出す）。
    /// </summary>
    struct File {
        std::string name;
        std::vector<uint8_t> bytes;
        size_t position = 0;
        int mode = 0;
        bool dirty = false;
    };
    /// <summary>SAVE・LOAD で転送中のファイル。</summary>
    File transfer;
    /// <summary>OPEN で開いたファイル（ファイル番号 #2〜#7）。</summary>
    std::array<File, 6> files;
    /// <summary>PRINT# の書き込み先、SAVE の予定サイズ、FILES の一覧と今の位置。</summary>
    int printFile = 0, expectedSize = 0, listIndex = -1;
    std::vector<std::string> listing;
    /// <summary>
    /// 8.3 形式のファイル名を検査し、フォルダ内のパスにする（予約名やリンクは拒否）。
    /// </summary>
    /// <remarks>Windows 以外では、ファイルがなければ大文字・小文字を区別せずにフォルダの中を探す。</remarks>
    /// <param name="name">ファイル名（大文字。拡張子はなくてもよい）。</param>
    /// <returns>フォルダ内のパス。</returns>
    /// <exception cref="DiskError">名前が使えないか、リンクなら（状態 31h）。</exception>
    std::filesystem::path safePath(const std::string &name) const;
    /// <summary>
    /// パケットの offset から12バイトのファイル名を取り出す（名前と拡張子の後ろの空白を除き、大文字にする）。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。</param>
    /// <param name="offset">ファイル名の先頭の位置。</param>
    /// <returns>"NAME.EXT" の形の名前。拡張子が空白だけなら "NAME"。</returns>
    /// <exception cref="DiskError">パケットが短い（40h）か、名前の途中に空白がある（31h）とき。</exception>
    std::string fileName(const std::vector<uint8_t> &data, size_t offset) const;
    /// <summary>
    /// ファイルをまるごと読む（1MB まで）。
    /// </summary>
    /// <param name="name">ファイル名。</param>
    /// <returns>ファイルの中身。</returns>
    /// <exception cref="DiskError">ファイルがない（32h）、名前が使えない（31h）、大きすぎるか読めない（40h）とき。</exception>
    std::vector<uint8_t> read(const std::string &name) const;
    /// <summary>
    /// ファイルを一時ファイル経由で書き換える（書き込み禁止なら例外）。
    /// </summary>
    /// <param name="name">ファイル名。</param>
    /// <param name="bytes">書く中身（1MB まで）。</param>
    /// <exception cref="DiskError">書き込み禁止（33h）、大きすぎるか空きがない（34h）、書けない（40h）とき。</exception>
    void write(const std::string &name, const std::vector<uint8_t> &bytes);
    /// <summary>
    /// ファイルに読み取り専用の属性が付いているか。
    /// </summary>
    /// <param name="name">ファイル名。</param>
    /// <returns>付いていれば true。ファイルがなければ false。</returns>
    bool protectedFile(const std::string &name) const;
    /// <summary>
    /// 書き込めなければ例外を投げる（ドライブかファイルが書き込み禁止）。
    /// </summary>
    /// <param name="name">書き込むファイルの名前。</param>
    /// <exception cref="DiskError">書き込み禁止なら（33h）。</exception>
    void requireWrite(const std::string &name) const;
    /// <summary>
    /// トレースに1行書き足す。
    /// </summary>
    /// <param name="text">書く行（改行は付けなくてよい）。</param>
    void note(const std::string &text);
    /// <summary>
    /// 書きかけの中身をファイルに書き出す（失敗は例外）。
    /// </summary>
    /// <remarks>書き込みか追記で開いていて、まだ書き出していない分があるときだけ書く。</remarks>
    /// <param name="file">書き出すファイル。</param>
    void flush(File &file);
    /// <summary>
    /// 開いているファイルの書きかけをすべて書き出す（失敗はトレースに残す）。
    /// </summary>
    void flushAll();
    /// <summary>
    /// フォルダ内のファイルのうち、ディスクの 8.3 形式の名前になるものの名前（大文字、フォルダの順）。
    /// </summary>
    /// <returns>名前の一覧。読めない項目、リンク、フォルダは入れない。</returns>
    std::vector<std::string> diskNames() const;
    /// <summary>
    /// パケットのファイル番号（#2〜#7）で開いているファイル。開いていなければ例外。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。2バイト目がファイル番号。</param>
    /// <returns>開いているファイル。</returns>
    /// <exception cref="DiskError">パケットが短いか、その番号のファイルが開いていなければ（40h）。</exception>
    File &openFile(const std::vector<uint8_t> &data);
    /// <summary>
    /// トレースにコマンドの番号とパケットの先頭を書く。
    /// </summary>
    /// <param name="cmd">コマンドの番号。</param>
    /// <param name="data">チェックサムを除いたパケット（先頭 48 バイトまで書く）。</param>
    void noteCommand(int cmd, const std::vector<uint8_t> &data);
    // command の各コマンド。data はチェックサムを除いたパケットで、戻り値は ROM へ返す応答（エラーは例外）。
    /// <summary>
    /// 03h OPEN：ファイルを開く（1 読み出し、2 書き込み、3 追記）。
    /// </summary>
    /// <remarks>
    /// 4〜15 バイト目が名前、16 バイト目がモード、17 バイト目がファイル番号（1 は SAVE・LOAD の転送、2〜7 は #2〜#7）。
    /// 書き込みで開いても、書き出すまで元のファイルは消さない。ない名前を追記で開くと空のファイルを作る。
    /// </remarks>
    /// <param name="data">チェックサムを除いたパケット。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">番号かモードが違う（3Eh）、ファイルがない（32h）、書き込み禁止（33h）など。</exception>
    std::vector<uint8_t> commandOpen(const std::vector<uint8_t> &data);
    /// <summary>
    /// 04h CLOSE：ファイルを閉じる（FFh ならすべて）。
    /// </summary>
    /// <remarks>2 バイト目が番号：FFh はすべて、1 は転送、2〜7 は #2〜#7。閉じる前に書きかけを書き出す。</remarks>
    /// <param name="data">チェックサムを除いたパケット。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">番号が違う（40h）、書き出せないときなど。</exception>
    std::vector<uint8_t> commandClose(const std::vector<uint8_t> &data);
    /// <summary>
    /// 05h FILES：パターンに合うファイルの一覧を作り、件数を返す。
    /// </summary>
    /// <remarks>パケットが 15 バイトに満たないか、パターンが空なら *.*。一覧は名前の順で 255 件まで。</remarks>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目がパターン。</param>
    /// <returns>0、件数、チェックサムの3バイト。</returns>
    std::vector<uint8_t> commandFiles(const std::vector<uint8_t> &data);
    /// <summary>
    /// 06h・07h：FILES の次・前の1件を返す。
    /// </summary>
    /// <param name="forward">06h（次）なら true、07h（前）なら false。</param>
    /// <returns>
    /// 0、"X:" と空白で埋めた名前・拡張子（15 文字）、チェックサム。一覧の端を越えたら FFh の1バイト。
    /// </returns>
    std::vector<uint8_t> commandNextFile(bool forward);
    /// <summary>
    /// 09h INIT（フォーマット）：フォルダ内の 8.3 形式のファイルを消し、開いているファイルと転送を閉じる。
    /// </summary>
    /// <remarks>サブフォルダには入らない。消す前に、すべてが書き込めることを確かめる。</remarks>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">書き込み禁止（33h）のとき。</exception>
    std::vector<uint8_t> commandInit();
    /// <summary>
    /// 0Ah KILL：ファイルを消す。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目が名前。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">ファイルがない（32h）、書き込み禁止（33h）など。</exception>
    std::vector<uint8_t> commandKill(const std::vector<uint8_t> &data);
    /// <summary>
    /// 0Bh NAME（名前の変更）・0Dh COPY。
    /// </summary>
    /// <remarks>NAME では、新しい名前が使えないか、その名前のファイルがもうあれば、NAME のエラー（35h）にする。</remarks>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目が元の名前、18〜29 バイト目が新しい名前。</param>
    /// <param name="rename">0Bh NAME なら true、0Dh COPY なら false。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">元のファイルがない（32h）、書き込み禁止（33h）、名前が使えない（31h・35h）など。</exception>
    std::vector<uint8_t> commandNameCopy(const std::vector<uint8_t> &data, bool rename);
    /// <summary>
    /// 0Ch SET：読み取り専用の属性を付け外しする。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目が名前、17 バイト目のビット0 が 1 なら付ける。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">ドライブが書き込み禁止（33h）、ファイルがない（32h）、属性を書けない（40h）とき。</exception>
    std::vector<uint8_t> commandSet(const std::vector<uint8_t> &data);
    /// <summary>
    /// 0Eh LOAD の開始：ファイルを読み、サイズを返す。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目が名前。</param>
    /// <returns>0、20h、サイズ（3 バイト、リトルエンディアン）、チェックサムの6バイト。</returns>
    /// <exception cref="DiskError">ファイルがない（32h）など。</exception>
    std::vector<uint8_t> commandLoad(const std::vector<uint8_t> &data);
    /// <summary>
    /// 0Fh：LOAD の残りをまとめて返す（256バイトごとにチェックサム）。転送を終える。
    /// </summary>
    /// <returns>
    /// 0、残りのバイト（256 バイトごとにチェックサム）、最後のチェックサム（ちょうど 256 バイトの倍数で終わるときは付けない）、0。
    /// </returns>
    std::vector<uint8_t> commandLoadBody();
    /// <summary>
    /// 12h テキストファイルの LOAD：1行（CR まで）ずつ返す。ファイルの中に 1Ah があればそこで終わりとし、最後に 1Ah を返す。
    /// </summary>
    /// <remarks>CR のない最後の行には CR を補い、LF だけの行末は CR にする。MaxLoadLine を超える行の残りは読み飛ばす。</remarks>
    /// <returns>0、1行（CR で終わる）か終わりの 1Ah、チェックサム、0。</returns>
    std::vector<uint8_t> commandLoadText();
    /// <summary>
    /// 10h SAVE の開始：書き込むファイルの名前を決める。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。4〜15 バイト目が名前。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">名前が使えない（31h）、書き込み禁止（33h）など。</exception>
    std::vector<uint8_t> commandSave(const std::vector<uint8_t> &data);
    /// <summary>
    /// 11h SAVE のサイズの通知（続くパケットがデータ）。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。3〜5 バイト目がサイズ（リトルエンディアン）。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">サイズが 0（40h）か 1MB を超える（34h）とき。</exception>
    std::vector<uint8_t> commandSaveSize(const std::vector<uint8_t> &data);
    /// <summary>
    /// SAVE のデータの続き。予定のサイズに達したら書き込む。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット（すべてデータ）。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">予定のサイズを超えた（40h）か、書き込めないとき。</exception>
    std::vector<uint8_t> commandSaveData(const std::vector<uint8_t> &data);
    /// <summary>
    /// テキストの SAVE のデータの続き。1Ah で始まるパケットで終わり、ファイルに書く（1Ah は書かない）。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">1MB を超えた（34h）か、書き込めないとき。</exception>
    std::vector<uint8_t> commandSaveText(const std::vector<uint8_t> &data);
    /// <summary>
    /// 15h PRINT# の開始：書き込み先のファイルを決め、続くパケットを待つ。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。2 バイト目がファイル番号。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">ファイルが開いていない（40h）か、読み出しで開いている（3Eh）とき。</exception>
    std::vector<uint8_t> commandPrint(const std::vector<uint8_t> &data);
    /// <summary>
    /// PRINT# のデータ：開いたファイルに書き足す（末尾の 0 は除く）。ファイルに書き出すのは CLOSE などのとき。
    /// </summary>
    /// <param name="data">チェックサムを除いたパケット。</param>
    /// <returns>成功の応答（0 の1バイト）。</returns>
    /// <exception cref="DiskError">書き込みで開いていない（3Eh）か、1MB を超えた（34h）とき。</exception>
    std::vector<uint8_t> commandPrintData(std::vector<uint8_t> data);
    /// <summary>
    /// 13h・14h（INPUT#・LINE INPUT#）は1行を、20h（wholeRest）は残りすべてを返す。
    /// </summary>
    /// <remarks>行は LF か、後ろに LF のない CR で終わる。長い行は MaxLine バイトずつ返す。</remarks>
    /// <param name="data">チェックサムを除いたパケット。2 バイト目がファイル番号。</param>
    /// <param name="wholeRest">20h（残りすべて）なら true。</param>
    /// <returns>0、読んだバイト、0、チェックサム、0。</returns>
    /// <exception cref="DiskError">ファイルが開いていない（40h）か、読み出しで開いていない（3Eh）とき。</exception>
    std::vector<uint8_t> commandInput(const std::vector<uint8_t> &data, bool wholeRest);
    /// <summary>
    /// 応答を返し終えた：続きのパケットを待つコマンドなら受信へ、そうでなければ待機へ戻る。
    /// </summary>
    /// <param name="now">CPU のサイクル数（受信の切れ目を数え始める時刻）。</param>
    void finishTransmit(uint64_t now);
};
