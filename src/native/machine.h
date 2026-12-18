// SPDX-License-Identifier: GPL-2.0-or-later
// PC-E500 シリーズ本体（CPU・メモリ・LCD・キーボード・11ピンの周辺機器）をまとめたクラス。
// デスクトップ側からは machine.cpp の e500_* 関数（DLL の公開 API）を通して使う。
#pragma once
#include "sc62015.h"
#include <array>
#include <algorithm>
#include <deque>
#include <vector>
#include "ce140f.h"
#include "ce126p.h"
#include "serial.h"
#include "cassette.h"

/// <summary>
/// LCD コントローラ1個分（PC-E500 は2個で 240×32 ドットを表示する）。
/// </summary>
struct Lcd {
    /// <summary>表示 RAM（8ページ×64桁、1バイトが縦8ドット）。</summary>
    std::array<BYTE, 512> ram{};
    /// <summary>page：今のページ。column：今の桁（読み書きで1つ進む）。start：表示を始める行。on：表示中か。</summary>
    BYTE page = 0, column = 0, start = 0, on = 0;
    /// <summary>
    /// 表示 RAM の行 row（0〜63）・桁 column のドットが点いているか（表示の ON/OFF は見ない）。
    /// </summary>
    /// <param name="row">表示 RAM の行（0〜63）。ページは row / 8、ビットは row % 8。</param>
    /// <param name="column">桁（0〜63）。</param>
    /// <returns>点いていれば true。</returns>
    bool dot(int row, int column) const { return (ram[(row / 8) * 64 + column] >> (row % 8)) & 1; }
    /// <summary>
    /// データの読み出しが返す値：今の桁の1つ前のバイト（読み出しでは桁が先に進んでいる）。桁は動かさない。
    /// </summary>
    /// <returns>今のページの、今の桁の1つ前の表示 RAM のバイト。</returns>
    BYTE dataOut() const { return ram[page * 64 + ((column + 63) & 63)]; }
    /// <summary>
    /// コマンドかデータを1つ処理する。
    /// </summary>
    /// <param name="cmd">
    /// 下位8ビットが値。0x100：データの書き込み、0x200：状態の読み出し、0x300：データの読み出し、
    /// それ以外はコマンド（ページ・桁・開始行・表示の ON/OFF）。
    /// </param>
    /// <returns>読み出した値（読み出し以外は 0）。状態の読み出しは、表示中なら 0、表示 OFF なら 20h。</returns>
    BYTE command(int cmd);
};

/// <summary>
/// PC-E500 シリーズの本体。
/// </summary>
/// <remarks>
/// 1MB のメモリ空間（ROM・内蔵 RAM・RAM カード・LCD）、SC62015 CPU、キーボードの行列、
/// 11ピンにつながる CE-140F と CE-126P、音声（XOUT から作る 48kHz の波形）を持つ。
/// デスクトップ側と Web 版は、machine.cpp の e500_* 関数を通して使う。
/// </remarks>
class Machine {
public:
    // The memory map: the RAM card (CE1) at 40000-7FFFF, the internal RAM (CE0)
    // below C0000, and the main ROM from C0000.
    /// <summary>
    /// メモリの配置：RAM カード（CE1）は 40000〜7FFFF、内蔵 RAM（CE0）は C0000 の下、本体の ROM は C0000 から。
    /// </summary>
    static constexpr UINT32 CardStart = 0x40000, InternalStart = 0x80000, InternalEnd = 0xc0000;
    /// <summary>ウォッチなどの「番地なし」。</summary>
    static constexpr UINT32 NoAddress = 0xffffffff;
    /// <summary>メモリ空間（20ビット）。RAM と ROM の中身をそのまま持つ。</summary>
    std::array<BYTE, 0x100000> mem;
    /// <summary>キーボードの行列（12行×8ビット）。押されているキーのビットが 1。</summary>
    std::array<BYTE, 12> keys{};
    /// <summary>LCD コントローラ。lcd[0] がコントローラ1（画面の中央）、lcd[1] がコントローラ2（画面の左右の端）。</summary>
    Lcd lcd[2]; // controller 1, controller 2
    /// <summary>CPU（SC62015）。</summary>
    Csc62015 cpu;
    /// <summary>内蔵 RAM と RAM カードの容量（KB、カードなしは 0）。</summary>
    int internalKB = 32, cardKB = 0;
    /// <summary>ROM の容量（KB）。PC-E500 は 256、PC-E500S・PC-E650・PC-U6000 は 384。</summary>
    int romKB = 256;
    /// <summary>標準の内蔵 RAM（KB）。62256 が 1 個の PC-E500・E500S は 32、2 個の PC-E650・U6000 は 64。</summary>
    int standardKB = 32;
    /// <summary>ROM の中身のチェックサム（FNV-1a）。状態ファイルが同じ ROM のものかを確かめるのに使う。</summary>
    uint32_t romSum = 0;
    /// <summary>11ピンにつながる周辺機器：CE-140F ディスクドライブ。</summary>
    Ce140f disk;
    /// <summary>11ピンにつながる周辺機器：CE-126P プリンタ。</summary>
    Ce126p printer;
    /// <summary>UART（シリアル）と、その先につながる PC の側。</summary>
    SerialPort serial;
    /// <summary>カセットの信号（CI の再生と、CO の記録）。</summary>
    CassetteSignals tape;
    /// <summary>音声（48kHz・モノラル）。デスクトップ側が e500_audio で取り出す。</summary>
    std::deque<int16_t> audio;
    /// <summary>音声のサンプルの位置と、音のモードで XOUT を切り替える位相。</summary>
    uint64_t samplePhase = 0, tonePhase = 0;
    /// <summary>前回の音のモード（SCR のビット4〜6）。変わったら位相を戻す。</summary>
    int lastSoundMode = -1;
    /// <summary>今の XOUT 信号。</summary>
    bool xout = false;
    /// <summary>デバッガのウォッチ：このアドレスを読んだ回数を数える。</summary>
    UINT32 watchAddr = NoAddress;
    /// <summary>ウォッチの番地が読まれた回数。</summary>
    UINT32 watchHits = 0;
    // The debugger API (e500_debug_*, used by the VS Code debug server) only:
    // the emulator's own run (e500_run) never looks at these, so it costs it nothing.
    /// <summary>デバッガのブレークポイント（1MB の番地ごとに1ビット。設定したときだけ確保する）。</summary>
    std::vector<BYTE> breakBits;
    /// <summary>
    /// 呼び出しの記録1つ：呼んだ番地、飛び先、戻り先を積んだあとの S、割り込みか。
    /// </summary>
    struct CallFrame {
        /// <summary>site：呼んだ命令の番地。target：飛び先。sp：戻り先を積んだあとの S。interrupt：割り込みなら 1。</summary>
        UINT32 site, target, sp, interrupt;
    };
    /// <summary>デバッガが数える呼び出しの記録（CALL・CALLF・割り込みで積み、戻り先が取り出されたら外す）。</summary>
    std::vector<CallFrame> frames;
    /// <summary>
    /// 読み出しウォッチ（1MB の実際の格納先の番地ごとに1ビット）と、最後に引っかかった番地（なければ 0xffffffff）。
    /// BASIC のデバッグで、インタプリタが行の最初のバイトを読んだところで止めるのに使う。
    /// </summary>
    std::vector<BYTE> readBits;
    /// <summary>最後に読み出しウォッチに引っかかった、実際の格納先の番地（なければ <see cref="NoAddress"/>）。</summary>
    UINT32 readHit = NoAddress;
    /// <summary>
    /// 読み出しウォッチの絞り込み：読んだ命令のあとの P がこの番地のときだけ止まる（NoAddress なら絞らない）。
    /// インタプリタが BASIC の行を読み始めるのは、いつも文を取り出す同じ1か所なので、その場所だけに絞る。
    /// </summary>
    UINT32 readFilter = NoAddress;
    /// <summary>
    /// a がブレークポイントか。
    /// </summary>
    /// <param name="a">番地（下位20ビットを見る）。</param>
    /// <returns>ブレークポイントなら true。ブレークポイントが1つもなければ false。</returns>
    bool isBreak(UINT32 a) const {
        a &= 0xfffff;
        return !breakBits.empty() && (breakBits[a >> 3] >> (a & 7) & 1);
    }
    /// <summary>
    /// デバッガの1命令を実行する（プリフィクスとその命令は合わせて1つと数える）。呼び出しの記録も更新する。
    /// budget は HALT 中に進めてよいサイクル数。
    /// </summary>
    /// <remarks>e500_debug_run・e500_debug_step から呼ぶ。</remarks>
    /// <param name="budget">HALT・電源 OFF の間に、1回で進めてよいサイクル数の上限。</param>
    void debugStep(uint64_t budget = 3);
    /// <summary>
    /// 本体を作る。メモリはすべて FFh（ROM は e500_create が入れる）。
    /// </summary>
    Machine() : cpu(this) { mem.fill(0xff); }
    /// <summary>アドレスが内蔵 RAM の領域（80000〜BFFFF）か。</summary>
    /// <param name="a">20ビットの番地。</param>
    /// <returns>領域の中なら true（容量は見ない）。</returns>
    static bool inInternalArea(UINT32 a) { return a >= InternalStart && a < InternalEnd; }
    /// <summary>アドレスが RAM カードの領域（40000〜7FFFF）か（カードの有無は見ない）。</summary>
    /// <param name="a">20ビットの番地。</param>
    /// <returns>領域の中なら true。</returns>
    static bool inCardArea(UINT32 a) { return a >= CardStart && a < InternalStart; }
    /// <summary>アドレスが LCD の I/O か（00000〜0FFFF のうち 2000h 台。ミラーを含む）。</summary>
    /// <param name="a">20ビットの番地。</param>
    /// <returns>10000 未満で、ビット13 が 1、ビット14 が 0 なら true。</returns>
    static bool isLcdPort(UINT32 a) { return a < 0x10000 && (a & 0x6000) == 0x2000; }
    /// <summary>アドレスが RAM（内蔵 RAM の領域、またはカードがあるならカードの領域）か。</summary>
    /// <param name="a">20ビットの番地（<see cref="mirror"/> したあとの番地を渡す）。</param>
    /// <returns>RAM なら true。</returns>
    bool isRam(UINT32 a) const { return inInternalArea(a) || (cardKB && inCardArea(a)); }
    // AMC AM5..0 describes CE0 capacity in 2KB units; bit6 is reserved.
    /// <summary>
    /// AMC（内部メモリ EFh）の AM5..0 が示す CE0 の容量から、CE0 の始まりの番地を求める。
    /// </summary>
    /// <remarks>AME（AMC のビット7）が立っていると、この番地の手前に RAM カード（CE1）の終わりがつながる。ビット6 は見ない。</remarks>
    /// <returns>C0000 から (AM5..0 + 1) × 2KB を引いた番地。</returns>
    UINT32 amcBase() const { return InternalEnd - ((UINT32(cpu.imem[IMEM_AMC]) & 63) + 1) * 2048; }
    /// <summary>
    /// アドレスを実際の格納先に変換する。RAM の容量より広い領域は、容量ごとに同じ中身が繰り返し見える（ミラー）。
    /// </summary>
    /// <remarks>
    /// AME が立っていれば、内蔵 RAM の領域のうち <see cref="amcBase"/> より下は RAM カードの領域として扱う。
    /// ROM や何もない番地は、そのまま返す。
    /// </remarks>
    /// <param name="a">番地（下位20ビットを使う）。</param>
    /// <returns><see cref="mem"/> の添字になる、実際の格納先の番地。</returns>
    UINT32 mirror(UINT32 a) {
        a &= 0xfffff;
        if (inInternalArea(a)) {
            // Sharp ESR-L Instruction Manual pp.8-9: AME links the end of
            // CE1 to the start of populated CE0. Decode the entire CE0 hole,
            // then apply the card's ordinary physical mirroring. The CPU
            // knows the CE0 size, not the inserted CE1 card's capacity.
            if ((cpu.imem[IMEM_AMC] & 0x80) && a < amcBase())
                a = CardStart + ((a - amcBase()) & 0x3ffff);
            else
                return (a & (internalKB * 1024 - 1)) | (InternalEnd - internalKB * 1024);
        }
        if (cardKB && inCardArea(a))
            return (a & (cardKB * 1024 - 1)) | CardStart;
        return a;
    }
    /// <summary>
    /// 音のモード（SCR のビット4〜6）から、今の XOUT の値を決める。
    /// </summary>
    /// <remarks>1・5：常に High、2・3：2 kHz・4 kHz で切り替え、6・7：SSR のビット1（シリアル送信など）。ほかは Low。</remarks>
    /// <param name="mode">音のモード（0〜7）。</param>
    /// <returns>XOUT が High なら true。</returns>
    bool toneLevel(int mode) const {
        switch (mode) {
            case 1:
            case 5: return true;
            case 2: return ((tonePhase / (CpuHz / 4000)) & 1) == 0;
            case 3: return ((tonePhase / (CpuHz / 8000)) & 1) == 0;
            case 6:
            case 7: return (cpu.imem[IMEM_SSR] & 2) != 0;
            default: return false;
        }
    }
    /// <summary>音のモード（SCR のビット4〜6）。</summary>
    /// <returns>0〜7。</returns>
    int soundMode() const { return (cpu.imem[IMEM_SCR] >> 4) & 7; }
    /// <summary>11ピンバスの XOUT と BUSY の値。</summary>
    struct BusLevels {
        /// <summary>xout：XOUT が High か。busy：BUSY が High か。</summary>
        bool xout, busy;
    };
    // The one place the lines are read from the ports: every step, and an older
    // snapshot's load, which has no levels of its own.
    /// <summary>
    /// 今の XOUT（音のモード mode の波形）と BUSY（EOL のビット6）。peripherals と状態の読み込みで共通。
    /// </summary>
    /// <param name="mode">音のモード（<see cref="soundMode"/>）。</param>
    /// <returns>XOUT と BUSY の値。</returns>
    BusLevels busLevels(int mode) const { return {toneLevel(mode), (cpu.imem[IMEM_EOL] & 0x40) != 0}; }
    // The tone's phase is not in a snapshot: a mode-2 or mode-3 wave starts
    // over in the half that has XOUT where it was saved, so the devices, which
    // saved that level, see no edge that never happened.
    /// <summary>
    /// 状態を読み込んだあと、音の波形を始め直す。位相は保存しないので、モード2・3では
    /// XOUT が保存したときの値（level）から続くように、半周期ずらして始める。
    /// </summary>
    /// <param name="level">保存したときの XOUT の値。</param>
    void restartTone(bool level) {
        int mode = soundMode();
        lastSoundMode = mode;
        tonePhase = 0;
        // Half a period of the mode-2 (2 kHz) or mode-3 (4 kHz) wave, at the clock the core runs at.
        if (toneLevel(mode) != level)
            tonePhase = mode == 2 ? CpuHz / 4000 : mode == 3 ? CpuHz / 8000 : 0;
    }
    /// <summary>
    /// LCD の I/O（アドレスの下位4ビット）を2つのコントローラへ振り分ける。
    /// </summary>
    /// <remarks>
    /// 0・2：両方へコマンド・データ、4・6：コントローラ2へ、8・10：コントローラ1へ、5・9：状態の読み出し、
    /// 7・11：データの読み出し。表示を変える前に走査を進め、変わったドットの点いていた時間を直す。
    /// </remarks>
    /// <param name="cmd">ポート（アドレスの下位4ビット、0〜15）。</param>
    /// <param name="d">書く値（読み出しでは使わない）。</param>
    /// <returns>読み出した値。書き込みと、使っていないポートは 0。</returns>
    BYTE display(int cmd, BYTE d);
    /// <summary>
    /// メモリを1バイト読む（ミラーと LCD の I/O を含む）。Get_16・Get_24・Get_20 はリトルエンディアン。
    /// </summary>
    /// <remarks>ウォッチの回数を数え、読み出しウォッチの番地なら <see cref="readHit"/> に残す。LCD のデータの読み出しは桁を進める。</remarks>
    /// <param name="a">番地（下位20ビットを使う）。</param>
    /// <returns>読んだ値。</returns>
    BYTE Get_8(UINT32 a);
    /// <summary>命令を取り出す読み出し。<see cref="Get_8"/> と同じ。</summary>
    /// <param name="a">番地。</param>
    /// <returns>読んだ値。</returns>
    BYTE Get_PC(UINT32 a) { return Get_8(a); }
    /// <summary>メモリから 16 ビットを読む（リトルエンディアン）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <returns>読んだ値。</returns>
    WORD Get_16(UINT32 a) { return Get_8(a) | (Get_8(a + 1) << 8); }
    /// <summary>メモリから 24 ビット（3 バイト）を読む（リトルエンディアン）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <returns>読んだ値。</returns>
    UINT32 Get_24(UINT32 a) { return Get_16(a) | (Get_8(a + 2) << 16); }
    /// <summary>メモリから 3 バイトを読み、下位 20 ビットを返す（番地の読み出し）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <returns>読んだ値の下位20ビット。</returns>
    UINT32 Get_20(UINT32 a) { return Get_24(a) & 0xfffff; }
    /// <summary>
    /// メモリに1バイト書く（RAM 以外は無視、LCD の I/O は LCD へ）。
    /// </summary>
    /// <param name="a">番地（下位20ビットを使う）。</param>
    /// <param name="d">書く値。</param>
    void Set_8(UINT32 a, BYTE d);
    /// <summary>メモリに 16 ビットを書く（リトルエンディアン）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <param name="d">書く値。</param>
    void Set_16(UINT32 a, WORD d) {
        Set_8(a, d);
        Set_8(a + 1, d >> 8);
    }
    /// <summary>メモリに 24 ビット（3 バイト）を書く（リトルエンディアン）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <param name="d">書く値（下位24ビット）。</param>
    void Set_24(UINT32 a, UINT32 d) {
        Set_16(a, d);
        Set_8(a + 2, d >> 16);
    }
    /// <summary>メモリに 20 ビットを 3 バイトで書く（リトルエンディアン、3 バイト目は下位4ビットだけ）。</summary>
    /// <param name="a">先頭の番地。</param>
    /// <param name="d">書く値（下位20ビット）。</param>
    void Set_20(UINT32 a, UINT32 d) {
        Set_16(a, d);
        Set_8(a + 2, (d >> 16) & 15);
    }
    /// <summary>
    /// CPU が選んでいるキーの行を読み、KI レジスタと割り込み要因を更新する。
    /// </summary>
    /// <remarks>
    /// KOL・KOH で選ばれた行の押下状態を KI に入れ、何か押されていれば ISR のビット2 を立てる。
    /// ON キー（行11 のビット1）が押されていれば ISR のビット3 と SSR のビット3 を立て、電源を入れる。
    /// </remarks>
    void scanKeys();
    /// <summary>
    /// 1命令を実行し、割り込みがあれば受け付ける。HALT・電源 OFF の間は、次のタイマーまでまとめて時間を進める（budget サイクルまで）。
    /// </summary>
    /// <remarks>HALT・電源 OFF の間は、budget、次のタイマーまで、64 サイクルのうち最も短い時間（1 サイクル以上）を進める。</remarks>
    /// <param name="budget">HALT・電源 OFF の間に、1回で進めてよいサイクル数の上限。</param>
    void step(uint64_t budget = 3);
    /// <summary>
    /// LCD の 240×32 ドットを out に書く（1 なら点灯）。
    /// </summary>
    /// <param name="out">240×32 バイトの書き込み先（y * 240 + x の順）。</param>
    void pixels(BYTE *out);
    /// <summary>
    /// 前に呼んでから今までに、ドットが点いていた時間の割合を out に書く（0〜255）。呼ぶたびに数え直す。
    /// ドットを速く点滅させる灰色（実機の液晶は遅く反応して、平均の濃さに見える）を、画面のコマの周期によらずに出す。
    /// </summary>
    /// <param name="out">240×32 バイトの書き込み先（y * 240 + x の順）。</param>
    void duty(BYTE *out);
    /// <summary>
    /// 今の表示 RAM から、点いていた時間を数え直す（リセット、状態の読み込みの後）。
    /// </summary>
    /// <remarks>走査で数えた回数も 0 に戻す（<see cref="scanReset"/>）。</remarks>
    void dotsResync();
    /// <summary>
    /// 前に呼んでから、液晶の走査で行が選ばれたときに点いていた割合を out に書く（0〜255）。その間に選ばれなかった
    /// 行は、最後に選ばれたときの点・消。実機に近い残像に使う。
    /// </summary>
    /// <param name="out">240×32 バイトの書き込み先（y * 240 + x の順）。</param>
    void pixelsScan(BYTE *out);
    /// <summary>
    /// 液晶の走査（実機を撮って測った）。1 フレームで 64 本の行（左半分の 32 行、続いて右半分の 32 行）を順に選ぶ。
    /// 表示開始ラインはフレームの先頭で取り込むので、フレームの途中で書き替えた値は次のフレームから使われる。
    /// 1 フレームは PC-E500 で 10,988 サイクル（69.4 Hz）、PC-E650 で 10,608 サイクル（72.0 Hz）。
    /// </summary>
    static constexpr uint64_t ScanFrameE500 = 10988, ScanFrameE650 = 10608;
    /// <summary>
    /// scanCycles：1 フレームのサイクル数。scanFrame：今のフレームが始まったサイクル数。scanNext：次の行を選ぶサイクル数。
    /// </summary>
    uint64_t scanCycles = ScanFrameE500, scanFrame = 0, scanNext = 0;
    /// <summary>次に選ぶ行（0〜63。0〜31 が左半分、32〜63 が右半分）。</summary>
    int scanRow = 0;
    /// <summary>今のフレームの先頭で取り込んだ、2つのコントローラの表示開始ライン。</summary>
    BYTE scanStart[2]{};
    /// <summary>ドットごとの、選ばれたときに点いていた回数。</summary>
    std::array<uint16_t, 240 * 32> scanLit{};
    /// <summary>ドットごとの、最後に選ばれたときの点・消（1 か 0）。</summary>
    std::array<BYTE, 240 * 32> scanLast{};
    /// <summary>行ごとの、選ばれた回数（60000 で数えるのをやめる）。</summary>
    std::array<uint16_t, 64> scanCount{};
    /// <summary>
    /// cyc までに走査が選んだ行を、今の表示で数える。表示を変える前（display）と、読む前に呼ぶ。
    /// </summary>
    /// <remarks>
    /// 時間が戻っていれば（状態の読み込みなど）、そこから数え直す。4 フレームより長く呼ばれなかったら、
    /// 追いかけずに最後の 1 フレームだけを数える。
    /// </remarks>
    /// <param name="cyc">CPU のサイクル数。</param>
    void scanUntil(uint64_t cyc);
    /// <summary>
    /// 走査で数えた回数を 0 に戻して、今の時刻から数え直す（リセット、状態の読み込みの後）。
    /// </summary>
    void scanReset();
    // 点いていた時間：ドットごとに、今点いているか、点いた時刻、それまでに点いていたサイクル数。
    // 表示 RAM の1ビットは、開始行に応じて画面のちょうど1つのドットに出るので、書いたビットのドットだけを直す。
    /// <summary>ドットごとに、今点いているか（1 か 0）。</summary>
    std::array<BYTE, 240 * 32> dotOn{};
    /// <summary>dotSince：点いた時刻（サイクル数）。dotAccum：前に見てから、消えるまでに点いていたサイクル数。</summary>
    std::array<uint64_t, 240 * 32> dotSince{}, dotAccum{};
    /// <summary>前に <see cref="duty"/> で見た時刻（サイクル数）。</summary>
    uint64_t dutyFrom = 0;
    // 速く点滅しているドット（4回前の切り替えが近い）の濃さは、液晶の遅い反応のように時間でならす。
    /// <summary>ドットごとの、最近4回の切り替えの時刻（[0] が最新、0 はまだない）。</summary>
    std::array<std::array<uint64_t, 4>, 240 * 32> dotToggles{};
    /// <summary>ドットごとの、ならした濃さ（0〜1）。</summary>
    std::array<float, 240 * 32> dotAvg{};
    /// <summary>
    /// 画面のドット i を点ける・消す。変わったときだけ、点いていた時間と切り替えの時刻を記録する。
    /// </summary>
    /// <param name="i">ドットの位置（y * 240 + x）。</param>
    /// <param name="on">点けるなら true。</param>
    void setDot(int i, bool on);
    /// <summary>
    /// コントローラ c（0 = コントローラ1、1 = コントローラ2）の表示 RAM の1バイトのドットを直す。
    /// </summary>
    /// <remarks>コントローラ1 の桁 56〜63 は画面に出ないので何もしない。</remarks>
    /// <param name="c">コントローラ（0 か 1）。</param>
    /// <param name="page">ページ（0〜7）。</param>
    /// <param name="column">桁（0〜63）。</param>
    void dotsByte(int c, int page, int column);
    /// <summary>
    /// コントローラ c の全ドットを直す（開始行、表示の ON/OFF が変わったとき）。
    /// </summary>
    /// <param name="c">コントローラ（0 = コントローラ1、1 = コントローラ2）。</param>
    void dotsController(int c);
    /// <summary>
    /// 命令を実行するたびに CPU から呼ばれる。音声のサンプルを作り、11ピンの周辺機器を動かす。
    /// </summary>
    /// <remarks>
    /// サイクルごとにカセットを進めて CI を更新し、録音中なら CO を記録し、48kHz のサンプルを音声に足す（1 秒分まで）。
    /// そのあと CE-140F・CE-126P・カセットのモーター・UART を進め、ACK とディスクのデータ線を EIL・EIH に返す。
    /// </remarks>
    /// <param name="cycles">その命令にかかったサイクル数。</param>
    void peripherals(BYTE cycles);
    /// <summary>
    /// カセットの入力（CI）を SSR のビット1に入れる。SCR のビット6が立っているときだけ High になりうる。
    /// </summary>
    void updateCassetteInput() {
        bool high = (cpu.imem[IMEM_SCR] & 0x40) && tape.inputHigh();
        cpu.imem[IMEM_SSR] = (cpu.imem[IMEM_SSR] & ~2) | (high ? 2 : 0);
    }

private:
    /// <summary>
    /// 割り込みを受け付ける：PC・F・IMR（mask）をスタックに積み、IMR の全体許可を落として割り込みベクタへ飛ぶ。
    /// </summary>
    /// <param name="mask">受け付けたときの IMR の値（スタックに積む）。</param>
    void acceptInterrupt(BYTE mask);
};
