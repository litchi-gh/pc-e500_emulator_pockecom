// SPDX-License-Identifier: GPL-2.0-or-later
// Cycle-timed cassette CI playback and CO capture. This transports physical
// levels, not decoded bytes; tape framing/checksums belong to the ROM driver.
#pragma once
#include <cstddef>
#include <cstdint>
#include <deque>
#include <limits>
#include <vector>

/// <summary>
/// カセットの信号の1区間：同じレベルが続く長さと、そのレベル。
/// </summary>
/// <remarks>
/// 再生する波形（CI）も、記録した波形（CO）も、この区間の並びで表す。バイトやヘッダーは解読しない。
/// </remarks>
struct CassettePulse {
    /// <summary>区間の長さ（CPU のサイクル数）。再生する区間では 1 以上。</summary>
    uint32_t cycles;
    /// <summary>区間のレベル。true で High。</summary>
    bool high;
};

/// <summary>
/// カセットデッキの信号。外から与えた波形を CPU のサイクルに合わせて CI に流し（再生）、
/// CO（XOUT）の切り替わりを区間の並びに記録する（録音）。
/// </summary>
/// <remarks>
/// 時刻はすべて CPU のサイクル数で、前に渡した時刻より前には戻せない（戻すと各関数は false を返して何も変えない）。
/// リモートを使う設定（<see cref="setRemote"/>）では、モーターが止まっている間テープは動かず、
/// 再生の位置も録音の長さも止まる。CPU の時間は止めない。
/// </remarks>
class CassetteSignals {
    /// <summary>input_：再生を待つ区間（先頭が今の区間）。output_：記録して、まだ read されていない区間。</summary>
    std::deque<CassettePulse> input_, output_;
    /// <summary>
    /// clock_：最後に進めた時刻（サイクル数）。remaining_：今の再生区間の残りのサイクル数。
    /// recorded_：録音中の、今のレベルが続いているサイクル数。
    /// </summary>
    uint64_t clock_ = 0, remaining_ = 0, recorded_ = 0;
    /// <summary>connected_：デッキがつながっているか。playing_：再生中か。recording_：録音中か。</summary>
    bool connected_ = false, playing_ = false, recording_ = false;
    /// <summary>
    /// inputHigh_：今の再生区間のレベル。outputHigh_：録音中の今のレベル。
    /// overflow_：記録が上限を超えて録音を止めたか。
    /// </summary>
    bool inputHigh_ = false, outputHigh_ = false, overflow_ = false;
    /// <summary>remote_：リモートを使う設定か。motor_：リモートのモーターが回っているか。</summary>
    bool remote_ = false, motor_ = false;
    /// <summary>input_ と output_ のそれぞれが持てる区間の数の上限。</summary>
    size_t limit_;

    /// <summary>
    /// 記録した区間を output_ の末尾に足す。uint32_t に入らない長さは、いくつかの区間に分ける。
    /// </summary>
    /// <param name="duration">区間の長さ（サイクル数）。0 なら何も足さない。</param>
    /// <param name="high">区間のレベル。</param>
    /// <returns>足せたら true。上限を超えるなら何も足さず、overflow_ を立てて録音を止め、false。</returns>
    bool append(uint64_t duration, bool high) {
        constexpr auto largest = std::numeric_limits<uint32_t>::max();
        uint64_t count = duration / largest + (duration % largest != 0);
        if (count > limit_ - output_.size()) {
            overflow_ = true;
            recording_ = false;
            return false;
        }
        while (duration) {
            auto part = uint32_t(duration > largest ? largest : duration);
            output_.push_back({part, high});
            duration -= part;
        }
        return true;
    }

public:
    /// <summary>
    /// つながっていない、空のデッキを作る。
    /// </summary>
    /// <param name="pulseLimit">再生を待つ区間と記録した区間の、それぞれの上限（区間の数）。</param>
    explicit CassetteSignals(size_t pulseLimit = 1024 * 1024) : limit_(pulseLimit) {}
    /// <summary>デッキがつながっているか。</summary>
    /// <returns>つながっていれば true。</returns>
    bool connected() const { return connected_; }
    /// <summary>再生中か。</summary>
    /// <returns>再生中なら true（モーターが止まって待っている間も true）。</returns>
    bool playing() const { return playing_; }
    /// <summary>録音中か。</summary>
    /// <returns>録音中なら true。</returns>
    bool recording() const { return recording_; }
    /// <summary>リモートを使う設定か。</summary>
    /// <returns>リモートを使うなら true。</returns>
    bool remote() const { return remote_; }
    /// <summary>リモートのモーターが回っているか。</summary>
    /// <returns>モーターが回っていれば true。</returns>
    bool motor() const { return motor_; }
    /// <summary>テープが動いているか。</summary>
    /// <returns>つながっていて、リモートを使わないか、モーターが回っていれば true。</returns>
    bool moving() const { return connected_ && (!remote_ || motor_); }
    /// <summary>本体の CI に出ているレベル。</summary>
    /// <returns>テープが動いていて、再生中で、今の区間が High なら true。</returns>
    bool inputHigh() const { return moving() && playing_ && inputHigh_; }
    /// <summary>記録が上限を超えて、録音が止まったか。</summary>
    /// <returns>あふれていれば true（<see cref="startRecording"/> か <see cref="clearOutput"/> で落ちる）。</returns>
    bool overflow() const { return overflow_; }
    /// <summary>再生を待つ区間の数。</summary>
    /// <returns>今の区間を含めた、再生し終えていない区間の数。</returns>
    size_t pendingInput() const { return input_.size(); }
    /// <summary>記録して、まだ read されていない区間の数。</summary>
    /// <returns>区間の数。</returns>
    size_t captured() const { return output_.size(); }
    /// <summary>テープを使っている途中か。その間は状態保存を断る。</summary>
    /// <returns>再生中か、録音中か、再生を待つ区間があれば true。</returns>
    bool busy() const { return playing_ || recording_ || !input_.empty(); }

    /// <summary>
    /// テープを時刻 now まで進める。再生中なら区間を消費し、録音中なら今のレベルの長さを数える。
    /// </summary>
    /// <remarks>
    /// テープが動いていない間は時刻だけを進める。最後の区間を再生し終えたら再生を止め、CI を Low にする。
    /// </remarks>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>進めたら true。now が前の時刻より前なら、何も変えずに false。</returns>
    bool advance(uint64_t now) {
        if (now < clock_)
            return false;
        uint64_t elapsed = now - clock_;
        clock_ = now;
        if (!moving())
            return true;
        if (recording_)
            recorded_ += elapsed;
        if (!playing_)
            return true;
        while (elapsed >= remaining_) {
            elapsed -= remaining_;
            input_.pop_front();
            if (input_.empty()) {
                playing_ = false;
                inputHigh_ = false;
                remaining_ = 0;
                return true;
            }
            remaining_ = input_.front().cycles;
            inputHigh_ = input_.front().high;
        }
        remaining_ -= elapsed;
        return true;
    }
    // The user's remote-cable preference and the external motor are not CPU
    // snapshot state. A stopped motor freezes tape position, never CPU time.
    /// <summary>
    /// リモートを使うか（CE-126P のモーターのコードでデッキを動かすか）を設定する。
    /// </summary>
    /// <remarks>この設定とモーターの状態は、CPU の状態保存には入らない。</remarks>
    /// <param name="enabled">リモートを使うなら true。</param>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>設定できたら true。再生中・録音中か、now が前の時刻より前なら、何も変えずに false。</returns>
    bool setRemote(bool enabled, uint64_t now) {
        if (playing_ || recording_ || now < clock_)
            return false;
        advance(now);
        remote_ = enabled;
        return true;
    }
    /// <summary>
    /// リモートのモーターを回す・止める。あわせて、その時刻の CO のレベルを録音に伝える。
    /// </summary>
    /// <remarks>
    /// 本体が命令ごとに呼ぶ（Machine::peripherals）ほか、プリンタの接続を変えたときにも呼ぶ（e500_printer_connect）。
    /// モーターの状態は、CE-126P が受けたモーターのコード（10h で回す、00h で止める）で決まる。
    /// </remarks>
    /// <param name="running">モーターを回すなら true。</param>
    /// <param name="now">CPU のサイクル数。</param>
    /// <param name="level">今の CO（XOUT）のレベル。</param>
    /// <returns>
    /// できたら true。now が前の時刻より前なら何も変えずに false。録音があふれたときも false（モーターは変わる）。
    /// </returns>
    bool setMotor(bool running, uint64_t now, bool level) {
        if (!advance(now))
            return false;
        motor_ = running;
        return observeOutput(now, level);
    }
    /// <summary>
    /// デッキをつなぐ・外す。外すと録音を終え（最後のレベルを記録する）、再生を止める。再生を待つ区間は残す。
    /// </summary>
    /// <param name="enabled">つなぐなら true。</param>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>できたら true。now が前の時刻より前なら、何も変えずに false。</returns>
    bool connect(bool enabled, uint64_t now) {
        if (!advance(now))
            return false;
        if (!enabled) {
            stopRecording(now);
            playing_ = false;
            inputHigh_ = false;
        }
        connected_ = enabled;
        return true;
    }
    /// <summary>
    /// 再生する波形を pulses に置き換える。再生の位置は先頭に戻る。
    /// </summary>
    /// <param name="pulses">再生する区間の並び。空なら、待っている区間を空にする。</param>
    /// <returns>
    /// 置き換えたら true。再生中・録音中、上限より多い、長さ 0 の区間を含む、のどれかなら何も変えずに false。
    /// </returns>
    bool load(const std::vector<CassettePulse> &pulses) {
        if (playing_ || recording_ || pulses.size() > limit_)
            return false;
        for (auto pulse : pulses)
            if (!pulse.cycles)
                return false;
        input_.assign(pulses.begin(), pulses.end());
        remaining_ = 0;
        return true;
    }
    /// <summary>
    /// 再生を待つ区間の後ろに pulses を足す。再生中でも足せて、途切れずに続けて再生する。
    /// </summary>
    /// <param name="pulses">足す区間の並び。</param>
    /// <returns>足せたら true。録音中、上限を超える、長さ 0 の区間を含む、のどれかなら何も変えずに false。</returns>
    bool appendInput(const std::vector<CassettePulse> &pulses) {
        if (recording_ || pulses.size() > limit_ - input_.size())
            return false;
        for (auto pulse : pulses)
            if (!pulse.cycles)
                return false;
        input_.insert(input_.end(), pulses.begin(), pulses.end());
        return true;
    }
    /// <summary>
    /// 再生を始める。<see cref="stopPlayback"/> で止めたあとなら、途中の区間の残りから続ける。
    /// </summary>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>
    /// 始めたら true。now が前の時刻より前、つながっていない、再生中・録音中、再生する区間がない、のどれかなら false。
    /// </returns>
    bool play(uint64_t now) {
        if (!advance(now) || !connected_ || playing_ || recording_ || input_.empty())
            return false;
        playing_ = true;
        if (!remaining_)
            remaining_ = input_.front().cycles;
        inputHigh_ = input_.front().high;
        return true;
    }
    /// <summary>
    /// 再生を止め、CI を Low にする。再生の位置（待っている区間と今の区間の残り）は残す。
    /// </summary>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>止めたら true。now が前の時刻より前なら、何も変えずに false。</returns>
    bool stopPlayback(uint64_t now) {
        if (!advance(now))
            return false;
        playing_ = false;
        inputHigh_ = false;
        return true;
    }
    /// <summary>
    /// 録音を始める。記録した区間は、read で取り出すまで前の録音の分も残る。
    /// </summary>
    /// <param name="now">CPU のサイクル数。</param>
    /// <param name="level">今の CO（XOUT）のレベル。最初の区間のレベルになる。</param>
    /// <returns>
    /// 始めたら true（<see cref="overflow"/> も落とす）。now が前の時刻より前、つながっていない、再生中・録音中なら false。
    /// </returns>
    bool startRecording(uint64_t now, bool level) {
        if (!advance(now) || !connected_ || playing_ || recording_)
            return false;
        recording_ = true;
        overflow_ = false;
        recorded_ = 0;
        outputHigh_ = level;
        return true;
    }
    /// <summary>
    /// 時刻 now の CO（XOUT）のレベルを伝える。録音中でテープが動いていて、レベルが変わっていれば、
    /// それまでのレベルの区間を記録する。
    /// </summary>
    /// <remarks>録音中は、本体が命令のサイクルごとに呼ぶ。</remarks>
    /// <param name="now">CPU のサイクル数。</param>
    /// <param name="level">CO のレベル。</param>
    /// <returns>できたら true。now が前の時刻より前か、記録が上限を超えた（録音は止まる）なら false。</returns>
    bool observeOutput(uint64_t now, bool level) {
        if (!advance(now))
            return false;
        if (recording_ && moving() && level != outputHigh_) {
            if (!append(recorded_, outputHigh_))
                return false;
            recorded_ = 0;
            outputHigh_ = level;
        }
        return true;
    }
    /// <summary>
    /// 録音を終える。録音中なら、最後のレベルの区間を記録する。
    /// </summary>
    /// <param name="now">CPU のサイクル数。</param>
    /// <returns>
    /// 終えたら true（録音中でなくても true）。now が前の時刻より前なら何も変えずに false。
    /// 最後の区間が上限を超えたときも false（録音は終わる）。
    /// </returns>
    bool stopRecording(uint64_t now) {
        if (!advance(now))
            return false;
        bool okay = !recording_ || append(recorded_, outputHigh_);
        recording_ = false;
        recorded_ = 0;
        return okay;
    }
    /// <summary>
    /// 記録した区間を古い順に取り出し、取り出した分を消す。
    /// </summary>
    /// <param name="destination">取り出し先。null なら何もしない。</param>
    /// <param name="count">取り出す区間の数の上限。</param>
    /// <returns>取り出した区間の数。</returns>
    size_t read(CassettePulse *destination, size_t count) {
        if (!destination)
            return 0;
        size_t copied = 0;
        while (copied < count && !output_.empty()) {
            destination[copied++] = output_.front();
            output_.pop_front();
        }
        return copied;
    }
    /// <summary>
    /// 再生を待つ区間をすべて捨て、再生を止める。
    /// </summary>
    void clearInput() {
        input_.clear();
        playing_ = false;
        inputHigh_ = false;
        remaining_ = 0;
    }
    /// <summary>
    /// 記録した区間をすべて捨て、<see cref="overflow"/> を落とす。
    /// </summary>
    void clearOutput() {
        output_.clear();
        overflow_ = false;
    }
    // CPU reset/state load must not rewind already captured external output.
    /// <summary>
    /// CPU の時刻が変わる（本体のリセット、状態の読み込み）ときに、テープの時刻を合わせ直す。
    /// </summary>
    /// <remarks>
    /// oldTime で録音を終え（最後の区間を記録する）、再生を待つ区間を捨て、時刻を newTime にする。
    /// 記録した区間、デッキの接続、リモートの設定とモーターの状態は残す。
    /// </remarks>
    /// <param name="oldTime">変わる前の CPU のサイクル数。</param>
    /// <param name="newTime">変わったあとの CPU のサイクル数。</param>
    void resetTimeline(uint64_t oldTime, uint64_t newTime) {
        stopRecording(oldTime);
        clearInput();
        clock_ = newTime;
        recorded_ = 0;
    }
};
