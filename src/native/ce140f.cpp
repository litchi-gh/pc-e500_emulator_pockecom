// SPDX-License-Identifier: GPL-2.0-or-later
// Native adaptation of the protocol documented by ffxx68/Sharp_ce140f_emul.
// CE-140F ドライブの実装（仕様は ce140f.h を参照）。
#include "ce140f.h"
#include <algorithm>
#include <cctype>
#include <cstdio>
#include <fstream>
#include <numeric>
#include <cstring>
#include <stdexcept>
#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
#else
#include <fcntl.h>
#include <unistd.h>
#endif
namespace fs = std::filesystem;
using Bytes = std::vector<uint8_t>;
// The status bytes of an error, each of which the ROM turns into a BASIC error.
// It takes anything below 10h, and FFh, for success (EC26Fh): with FFh
// for every error, OPEN of a file not there passed and LOAD waited forever.
/// <summary>
/// エラーを表す状態のバイト。ROM がそれぞれを BASIC のエラーにする。10h 未満と FFh は成功とみなされる。
/// （以前はどのエラーにも FFh を返していたので、ないファイルの OPEN が通り、LOAD は待ち続けた。）
/// </summary>
enum Status : uint8_t {
    /// <summary>使えないファイル名（8.3 形式でない、使えない文字、予約名、リンク）。</summary>
    BadName = 0x31,
    /// <summary>ファイルがない。</summary>
    NotFound = 0x32,
    /// <summary>ドライブかファイルが書き込み禁止。</summary>
    WriteProtected = 0x33,
    /// <summary>ファイルが大きすぎるか、ディスクの空きがない。</summary>
    DiskFull = 0x34,
    /// <summary>NAME の新しい名前が使えないか、もうある。</summary>
    NameError = 0x35,
    /// <summary>ファイルを開いたモードでは、そのコマンドを使えない。</summary>
    WrongMode = 0x3e,
    /// <summary>ほかのエラー（パケットの誤り、開いていないファイル、読み書きの失敗など）。</summary>
    IoError = 0x40
};
/// <summary>
/// コマンドの処理を打ち切るエラー。<see cref="Ce140f::command"/> が受け止め、状態のバイトを ROM へ返す。
/// </summary>
struct DiskError : std::runtime_error {
    /// <summary>ROM へ返す状態のバイト（<see cref="Status"/>）。</summary>
    uint8_t status;
    /// <summary>
    /// エラーを作る。
    /// </summary>
    /// <param name="s">ROM へ返す状態。</param>
    /// <param name="text">トレースに書く説明。</param>
    DiskError(Status s, const char *text) : std::runtime_error(text), status(s) {}
};
/// <summary>扱うファイルの上限（1MB）。</summary>
static constexpr size_t MaxFile = 1024 * 1024;
// The most of a text line sent in one answer to INPUT# (with the status byte in front),
// the rest with the next; and the most of a line LOAD sends (the rest is passed over).
// The ROM's line buffer holds 255 characters; 1100 at once it took (and refused the
// line), 1300 overran it.
/// <summary>
/// INPUT# の1回の応答で返す行の長さ（残りは次の応答）と、LOAD が返す行の長さ（残りは読み飛ばす）。
/// ROM の行バッファは 255 文字。ROM は 1100 文字の行を受け取ってから断り、1300 文字の行ではあふれた。
/// </summary>
static constexpr size_t MaxLine = 256, MaxLoadLine = 512;
// What differs between Windows and the others (Linux, macOS), in one place: links, the read-only
// mark, and putting a finished file in the place of the old one.
// Windows とほか（Linux・macOS）で違う所：リンクの判定、読み取り専用の扱い、書き終えたファイルの置き換え。
#ifdef _WIN32
/// <summary>
/// パスがシンボリックリンク・ジャンクションなど、別の場所を指すものか。
/// </summary>
/// <remarks>OneDrive の置き換え用のファイルのように、リパースポイントでも別の場所を指さないものは false。</remarks>
/// <param name="p">調べるパス。</param>
/// <returns>別の場所を指すなら true。調べられないときも true。パスがないか、リパースポイントでなければ false。</returns>
static bool reparse(const fs::path &p) {
    auto a = GetFileAttributesW(p.c_str());
    if (a == INVALID_FILE_ATTRIBUTES || !(a & FILE_ATTRIBUTE_REPARSE_POINT))
        return false;
    // OneDrive placeholders have reparse metadata but do not redirect the path.
    // Reject name-surrogate tags (symlinks/junctions), not ordinary cloud files.
    HANDLE h = CreateFileW(p.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                           FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (h == INVALID_HANDLE_VALUE)
        return true;
    FILE_ATTRIBUTE_TAG_INFO info{};
    bool ok = GetFileInformationByHandleEx(h, FileAttributeTagInfo, &info, sizeof(info));
    CloseHandle(h);
    return !ok || IsReparseTagNameSurrogate(info.ReparseTag);
}
/// <summary>
/// ファイルが読み取り専用か（なければ missing を立てる）。
/// </summary>
/// <param name="p">調べるファイル。</param>
/// <param name="missing">ファイルがない（属性を読めない）なら true が入る。</param>
/// <returns>読み取り専用の属性が付いていれば true。</returns>
static bool readOnlyFile(const fs::path &p, bool &missing) {
    auto a = GetFileAttributesW(p.c_str());
    missing = a == INVALID_FILE_ATTRIBUTES;
    return !missing && (a & FILE_ATTRIBUTE_READONLY);
}
/// <summary>
/// ファイルの読み取り専用の属性を付ける・外す。
/// </summary>
/// <param name="p">ファイル。</param>
/// <param name="on">付けるなら true。</param>
/// <returns>できたら true。</returns>
static bool setReadOnly(const fs::path &p, bool on) {
    auto a = GetFileAttributesW(p.c_str());
    return a != INVALID_FILE_ATTRIBUTES &&
           SetFileAttributesW(p.c_str(), on ? a | FILE_ATTRIBUTE_READONLY : a & ~FILE_ATTRIBUTE_READONLY);
}
/// <summary>
/// 書き終えたファイル from を to の場所に移す（to があれば上書きする。ディスクに書き終えてから戻る）。
/// </summary>
/// <param name="from">書き終えた一時ファイル。</param>
/// <param name="to">置き換える先。</param>
/// <returns>できたら true。</returns>
static bool replaceFile(const fs::path &from, const fs::path &to) {
    return MoveFileExW(from.c_str(), to.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
}
#else
/// <summary>
/// パスがシンボリックリンクか。
/// </summary>
/// <param name="p">調べるパス。</param>
/// <returns>シンボリックリンクなら true。</returns>
static bool reparse(const fs::path &p) {
    std::error_code e;
    return fs::is_symlink(fs::symlink_status(p, e));
}
/// <summary>
/// ファイルが読み取り専用（所有者が書けない）か（なければ missing を立てる）。
/// </summary>
/// <param name="p">調べるファイル。</param>
/// <param name="missing">ファイルがないか、状態を読めないなら true が入る。</param>
/// <returns>所有者の書き込みの許可がなければ true。</returns>
static bool readOnlyFile(const fs::path &p, bool &missing) {
    std::error_code e;
    auto s = fs::status(p, e);
    missing = e || !fs::exists(s);
    return !missing && (s.permissions() & fs::perms::owner_write) == fs::perms::none;
}
/// <summary>
/// ファイルを読み取り専用にする（所有者の書き込みの許可を外す）・戻す。
/// </summary>
/// <param name="p">ファイル。</param>
/// <param name="on">読み取り専用にするなら true。</param>
/// <returns>できたら true。</returns>
static bool setReadOnly(const fs::path &p, bool on) {
    std::error_code e;
    fs::permissions(p, fs::perms::owner_write, on ? fs::perm_options::remove : fs::perm_options::add, e);
    return !e;
}
/// <summary>
/// 書き終えたファイル from をディスクに書き出し（fsync）、to の場所に移す（to があれば上書きする）。
/// </summary>
/// <param name="from">書き終えた一時ファイル。</param>
/// <param name="to">置き換える先。</param>
/// <returns>できたら true。</returns>
static bool replaceFile(const fs::path &from, const fs::path &to) {
    int f = open(from.c_str(), O_RDONLY);
    if (f < 0)
        return false;
    bool flushed = fsync(f) == 0;
    close(f);
    std::error_code e;
    if (flushed)
        fs::rename(from, to, e);
    return flushed && !e;
}
#endif
/// <summary>
/// 数値を count バイトのリトルエンディアンにし、先頭に 0（成功）、末尾にチェックサムを付けた応答を作る。
/// </summary>
/// <param name="n">数値。</param>
/// <param name="count">数値のバイト数。</param>
/// <returns>0、数値（count バイト）、数値のバイトの和の下位8ビット。</returns>
static Bytes number(uint32_t n, int count) {
    Bytes b{0};
    uint8_t sum = 0;
    while (count--) {
        b.push_back(n & 255);
        sum += n & 255;
        n >>= 8;
    }
    b.push_back(sum);
    return b;
}
/// <summary>
/// 末尾にチェックサム（全バイトの和の下位8ビット）を付ける。
/// </summary>
/// <param name="b">応答のバイト列。</param>
/// <returns>b の末尾にチェックサムを足したもの。</returns>
static Bytes checked(Bytes b) {
    uint8_t sum = std::accumulate(b.begin(), b.end(), 0);
    b.push_back(sum);
    return b;
}
// The ROM sends a FILES pattern as the 8.3 fields padded with spaces - FILES
// "X:" is ????????.??? - so names are matched in that form, where a ? stands
// for a space as well, as on a DOS-style drive. A * fills the rest of its field
// with ?. Matched as written, ? needed a character and short names never showed.
/// <summary>
/// 8.3 の名前を、空白で埋めた「名前8文字.拡張子3文字」の形にする。* はその欄の残りを ? で埋める。
/// </summary>
/// <param name="s">名前かパターン（"PROG.BAS"、"*.BAS" など）。</param>
/// <returns>12 文字の名前（"PROG    .BAS" など）。長い欄は切り詰める。</returns>
static std::string padded(const std::string &s) {
    auto dot = s.find('.');
    std::string name = s.substr(0, dot), ext = dot == std::string::npos ? "" : s.substr(dot + 1);
    auto field = [](std::string f, size_t width) {
        auto star = f.find('*');
        if (star != std::string::npos)
            f = f.substr(0, star) + std::string(width > star ? width - star : 0, '?');
        f.resize(width, ' ');
        return f;
    };
    return field(name, 8) + "." + field(ext, 3);
}
/// <summary>
/// FILES のパターン（* と ?）がファイル名に合うか。どちらも空白で埋めた 8.3 の形で比べ、? は空白にも合う。
/// </summary>
/// <param name="pattern">FILES のパターン。</param>
/// <param name="name">フォルダ内のファイル名（大文字）。</param>
/// <returns>合えば true。</returns>
static bool wildcard(const std::string &pattern, const std::string &name) {
    auto p = padded(pattern), s = padded(name);
    for (size_t i = 0; i < p.size(); i++)
        if (p[i] != '?' && p[i] != s[i])
            return false;
    return true;
}
// Trimmed at a line's end, so the window never starts with half a line (or half a character).
// 古い分は行の切れ目で捨てる（ウィンドウの先頭が行や文字の途中にならないように）。
void Ce140f::note(const std::string &s) {
    log += s + "\n";
    if (log.size() > 16384) {
        auto cut = log.find('\n', log.size() - 12000);
        log.erase(0, cut == std::string::npos ? log.size() - 12000 : cut + 1);
    }
}
int Ce140f::trace(char *out, int length) {
    if (!out || length < 1)
        return 0;
    int n = std::min(length - 1, int(log.size()));
    memcpy(out, log.data(), n);
    out[n] = 0;
    return n;
}
// The lines' last levels stay, as on the printer: they are the bus's.
void Ce140f::resetBus() {
    phase = code.resume = Idle;
    ack = resumeAck = false;
    lines = 0;
    rx.clear();
    tx.clear();
    continuation = 0;
    nibble = 0;
    code.start();
}
// The machine's RESET leaves no file number in BASIC: a file the drive kept
// open, or a transfer, could never be closed, and would hold off every snapshot.
// 本体の RESET で BASIC のファイル番号はなくなるので、開いたファイルと転送も閉じる
// （残すと閉じる手段がなく、状態保存がずっと断られる）。フォルダの接続はそのまま。
// What PRINT# wrote is kept in memory and written once (CLOSE, a reset, a new
// folder, the end): written on every line, a long file cost the square of its
// size in disk writes, seconds of a stalled machine in a synced folder.
// PRINT# で書いた中身はメモリに持ち、CLOSE・リセット・フォルダの切り替え・終了のときに1回だけ書く。
void Ce140f::flush(File &f) {
    if (f.mode >= 2 && f.dirty) {
        write(f.name, f.bytes);
        f.dirty = false;
    }
}
void Ce140f::flushAll() {
    for (auto &f : files)
        try {
            flush(f);
        } catch (const std::exception &e) {
            note(std::string("ERROR: ") + e.what());
        }
}
Ce140f::~Ce140f() {
    if (mounted)
        flushAll();
}
void Ce140f::reset() {
    if (mounted)
        flushAll();
    resetBus();
    transfer = {};
    files = {};
    error = false;
}
// Our own code, once accepted, starts a transfer that no snapshot can carry.
bool Ce140f::canSnapshot() const {
    bool bus = phase == Idle || (code.resume == Idle && (phase == Device || (phase == Selected && code.value != 0x41)));
    return bus && continuation == 0 && transfer.mode == 0 &&
           std::all_of(files.begin(), files.end(), [](const File &f) { return f.mode == 0; });
}
Ce140f::CodeState Ce140f::saveCode() const {
    CodeState s{};
    // Idle keeps the last code's bits and device about; they mean nothing there.
    // The lines' levels go in all the same, so that XOUT high when it was taken
    // is not seen to rise on loading.
    // 待機中は、前回のコードのビットに意味がないので線の状態だけを入れる（読み込んだとき、
    // High だった XOUT を立ち上がりとみなさないため）。
    s.oldBusy = oldBusy;
    s.oldXout = oldXout;
    if (!canSnapshot() || phase == Idle)
        return s;
    s.phase = uint8_t(phase);
    s.bits = code.bits;
    s.device = code.value;
    s.ack = ack;
    s.lastActivity = lastActivity;
    return s;
}
bool Ce140f::validCode(const CodeState &s, uint64_t now) {
    // Reserved bytes are zero, so that a later format can give them a meaning.
    // 予約のバイトは 0（将来の形式で意味を持たせられるように）。
    bool fits = s.ack < 2 && s.oldBusy < 2 && s.oldXout < 2 && s.lastActivity <= now &&
                DeviceCode::valid(s.bits, s.device) && !s.reserved[0] && !s.reserved[1];
    if (s.phase == Idle)
        return fits && s.bits == 0 && s.device == 0 && !s.ack;
    // A code runs with XOUT high; only its eighth bit can see XOUT fall
    // before BUSY does, and wait in Device for that.
    if (s.phase == Device)
        return fits && (s.oldXout || s.bits == 8);
    if (s.phase == Selected)
        return fits && s.bits == 8 && s.device != 0x41;
    return false;
}
bool Ce140f::restoreCode(const CodeState &s, uint64_t now) {
    if (!validCode(s, now))
        return false;
    resetBus();
    oldBusy = s.oldBusy;
    oldXout = s.oldXout;
    if (!mounted)
        return true;
    phase = Phase(s.phase);
    code.bits = s.bits;
    code.value = s.device;
    ack = s.ack;
    lastActivity = s.lastActivity;
    return true;
}
// フォルダを検査して（リンクは拒否）ドライブとして接続する。
bool Ce140f::mount(const fs::path::value_type *path, bool protect) {
    // Mounted again (another folder, or the protection changed), the drive keeps
    // its place in a device code going by: the folder has nothing to do with the
    // bus, and losing the bits taken would fail the ROM's selection of 41h.
    // Unmounted before, it is idle, and saveCode gives only the lines' levels.
    // 以前も接続していればコードの受け取りの状態を、そうでなければ（待機なので）線の状態だけを持ち越す。
    // A folder that cannot be opened changes nothing: the drive stays on the
    // folder it had (or unmounted), its files and transfer as they were, so a
    // rejected setting does not cost the drive in use.
    // 開けないフォルダなら何も変えない（それまでのフォルダのまま、ファイルと転送もそのまま）。
    CodeState saved = saveCode();
    fs::path next;
    if (path && *path) {
        try {
            fs::path p = fs::absolute(path);
            fs::create_directories(p);
            if (!fs::is_directory(p) || reparse(p))
                throw std::runtime_error("Invalid disk directory");
            next = fs::canonical(p);
        } catch (const std::exception &e) {
            note(e.what());
            return false;
        }
    }
    reset();
    mounted = false;
    if (next.empty())
        return true;
    root = next;
    readOnly = protect;
    mounted = true;
    note("Mounted CE-140F drive X:");
    restoreCode(saved, saved.lastActivity);
    return true;
}
/// <summary>
/// 名前（拡張子の前）が Windows のデバイス名（CON・PRN・AUX・NUL・COM1〜9・LPT1〜9）か。
/// </summary>
/// <param name="stem">拡張子を除いた名前（大文字）。</param>
/// <returns>デバイス名なら true。COMP や LPTR のような名前は false。</returns>
static bool deviceName(const std::string &stem) {
    // Only the device names: COMP or LPTR is an ordinary name.
    bool numbered = stem.size() == 4 && (stem.substr(0, 3) == "COM" || stem.substr(0, 3) == "LPT") && stem[3] >= '1' &&
                    stem[3] <= '9';
    return stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || numbered;
}
// 8.3 形式・使える文字・予約名・リンクを検査し、フォルダの外を指せないようにする。
fs::path Ce140f::safePath(const std::string &n) const {
    // A name with no extension (SAVE "X:PROG") is a name like any other: refused,
    // it was made all the same with its dot dropped by Windows, and then neither
    // FILES nor INIT could see it.
    // 拡張子のない名前も受け付ける（以前は Windows が点を落として作り、FILES にも INIT にも出なかった）。
    auto dot = n.find('.');
    bool fits83;
    if (dot == std::string::npos)
        fits83 = !n.empty() && n.size() <= 8;
    else {
        size_t extension = n.size() - dot - 1;
        fits83 = dot != 0 && dot <= 8 && extension >= 1 && extension <= 3 && n.find('.', dot + 1) == std::string::npos;
    }
    if (!fits83)
        throw DiskError(BadName, "Invalid 8.3 filename");
    for (unsigned char c : n)
        if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.'))
            throw DiskError(BadName, "Unsafe filename");
    std::string stem = n.substr(0, dot);
    if (deviceName(stem))
        throw DiskError(BadName, "Reserved filename");
    auto p = root / fs::path(n);
    if (reparse(p) || reparse(root) || fs::canonical(root) != root)
        throw DiskError(BadName, "Reparse points are not disk files");
#ifndef _WIN32
    // A DOS disk has no small letters: prog.bas copied from a PC is PROG.BAS on
    // it. Windows finds the file itself; here the folder is looked through.
    // ディスクの名前に大文字・小文字の区別はない（prog.bas は PROG.BAS）。
    // Windows は区別せずにファイルを見つけるが、ほかの OS ではここでフォルダの中を探す。
    std::error_code gone;
    if (!fs::exists(fs::symlink_status(p, gone)))
        for (auto &e : fs::directory_iterator(root)) {
            auto name = e.path().filename().string();
            std::transform(name.begin(), name.end(), name.begin(),
                           [](unsigned char c) { return char(c >= 'a' && c <= 'z' ? c - 32 : c); });
            if (name != n)
                continue;
            if (reparse(e.path()))
                throw DiskError(BadName, "Reparse points are not disk files");
            return e.path();
        }
#endif
    return p;
}
std::string Ce140f::fileName(const Bytes &b, size_t at) const {
    if (at + 12 > b.size())
        throw DiskError(IoError, "Truncated filename");
    // The ROM pads the name and the extension with spaces ("A B     .BAS"). Only that
    // padding goes: a space inside a name is refused, for with it taken out
    // "A B.BAS" was AB.BAS, and SAVE or KILL went to another file.
    // 名前と拡張子の後ろの詰め物の空白だけを取る。名前の途中の空白は断る（取ると "A B.BAS" が
    // AB.BAS になり、SAVE や KILL が別のファイルに当たっていた）。
    std::string raw;
    for (size_t i = at; i < at + 12; i++)
        if (b[i])
            raw += char(toupper(b[i]));
    auto dot = raw.find('.');
    std::string base = raw.substr(0, dot), ext = dot == std::string::npos ? "" : raw.substr(dot + 1);
    auto trim = [](std::string &t) {
        while (!t.empty() && t.back() == ' ')
            t.pop_back();
    };
    trim(base);
    trim(ext);
    if (base.find(' ') != std::string::npos || ext.find(' ') != std::string::npos)
        throw DiskError(BadName, "Space in a file name");
    // "PROG    .   " is PROG, with no extension.
    return ext.empty() ? base : base + "." + ext;
}
Bytes Ce140f::read(const std::string &name) const {
    auto p = safePath(name);
    if (!fs::is_regular_file(p))
        throw DiskError(NotFound, "File not found");
    if (fs::file_size(p) > MaxFile)
        throw DiskError(IoError, "File too large to read");
    std::ifstream f(p, std::ios::binary);
    Bytes b((std::istreambuf_iterator<char>(f)), {});
    if (!f.eof() && f.fail())
        throw DiskError(IoError, "Disk read failed");
    return b;
}
bool Ce140f::protectedFile(const std::string &name) const {
    bool missing;
    return readOnlyFile(safePath(name), missing);
}
void Ce140f::requireWrite(const std::string &name) const {
    if (readOnly || protectedFile(name))
        throw DiskError(WriteProtected, "Write protected");
}
// 一時ファイルに書いてから置き換えるので、途中で失敗しても元のファイルは壊れない。
void Ce140f::write(const std::string &name, const Bytes &b) {
    requireWrite(name);
    if (b.size() > MaxFile)
        throw DiskError(DiskFull, "File too large");
    auto p = safePath(name), tmp = p;
    tmp += ".ce140f-tmp";
    if (reparse(tmp))
        throw DiskError(IoError, "Unsafe temporary file");
    {
        std::ofstream f(tmp, std::ios::binary | std::ios::trunc);
        f.write(reinterpret_cast<const char *>(b.data()), b.size());
        f.flush();
        if (!f)
            throw DiskError(fs::space(root).available < b.size() ? DiskFull : IoError, "Disk write failed");
    }
    if (!replaceFile(tmp, p))
        throw DiskError(IoError, "Disk commit failed");
}
/// <summary>
/// コマンドのパケットが n バイトに満たなければ例外を投げる。
/// </summary>
/// <param name="b">チェックサムを除いたパケット。</param>
/// <param name="n">必要なバイト数。</param>
/// <exception cref="DiskError">短ければ（40h）。</exception>
static void need(const Bytes &b, size_t n) {
    if (b.size() < n)
        throw DiskError(IoError, "Truncated command");
}
// The plain names in the folder, as FILES shows them, in capitals: prog.bas
// copied from a PC is PROG.BAS on the disk. An entry that cannot be read or
// named (a name outside the code page) is left out, not the whole listing.
// フォルダ内の普通のファイルのうち、ディスクの 8.3 形式の名前になるもの（大文字にして、フォルダの順）。
std::vector<std::string> Ce140f::diskNames() const {
    std::vector<std::string> names;
    for (auto &entry : fs::directory_iterator(root)) {
        try {
            if (!entry.is_regular_file() || reparse(entry.path()))
                continue;
            auto name = entry.path().filename().string();
            std::transform(name.begin(), name.end(), name.begin(), [](unsigned char c) { return char(toupper(c)); });
            safePath(name);
            names.push_back(name);
        } catch (...) {
        }
    }
    return names;
}
// パケットの2バイト目のファイル番号（#2〜#7）で開いているファイル。開いていなければ例外。
Ce140f::File &Ce140f::openFile(const Bytes &b) {
    need(b, 2);
    int n = int(b[1]) - 2;
    if (n < 0 || n >= 6 || !files[n].mode)
        throw DiskError(IoError, "File not open");
    return files[n];
}
// トレースにコマンドの番号と、パケットの先頭（48 バイトまで）を書く。
void Ce140f::noteCommand(int cmd, const Bytes &b) {
    char label[80];
    snprintf(label, sizeof(label), "CMD %02X (%zu bytes)", cmd, b.size());
    note(label);
    std::string hex;
    for (size_t i = 0; i < std::min(size_t(48), b.size()); i++) {
        char v[4];
        snprintf(v, sizeof(v), "%02X ", b[i]);
        hex += v;
    }
    note(hex);
}
Bytes Ce140f::command(const Bytes &packet) {
    if (!mounted)
        return {IoError};
    // チェックサムを確かめ、コマンド番号を決める（続きのパケットなら前のコマンドの続き）。
    if (packet.size() < 2 || uint8_t(std::accumulate(packet.begin(), packet.end() - 1, 0)) != packet.back()) {
        error = true;
        note("Checksum error");
        continuation = 0;
        return {IoError};
    }
    Bytes b(packet.begin(), packet.end() - 1);
    int cmd = continuation ? continuation : b[0];
    continuation = 0;
    noteCommand(cmd, b);
    try {
        error = false;
        switch (cmd) {
            case 0x03: return commandOpen(b);
            case 0x04: return commandClose(b);
            case 0x05: return commandFiles(b);
            case 0x06:
            case 0x07: return commandNextFile(cmd == 0x06);
            // 書き込みできるかの確認
            case 0x08:
                if (readOnly)
                    throw DiskError(WriteProtected, "Write protected");
                return {0};
            case 0x09: return commandInit();
            case 0x0a: return commandKill(b);
            case 0x0b:
            case 0x0d: return commandNameCopy(b, cmd == 0x0b);
            case 0x0c: return commandSet(b);
            // 0Eh LOAD の開始（サイズを返す）、17h 1バイトずつ、0Fh 残りをまとめて（256バイトごとにチェックサム）
            case 0x0e: return commandLoad(b);
            case 0x17: {
                if (transfer.position >= transfer.bytes.size())
                    throw DiskError(IoError, "Past the end of the file");
                return checked({0, transfer.bytes[transfer.position++]});
            }
            case 0x0f: return commandLoadBody();
            case 0x12: return commandLoadText();
            // 10h SAVE の開始、11h サイズの通知（続くパケットがデータ）、16h テキストの SAVE の開始
            case 0x10: return commandSave(b);
            case 0x11: return commandSaveSize(b);
            case 0x16:
                if (transfer.name.empty())
                    throw DiskError(IoError, "ASCII file not open");
                continuation = 0xfe;
                return {0};
            case 0xff: return commandSaveData(b);
            case 0xfe: return commandSaveText(b);
            // PRINT#：続くパケットを開いたファイルへ書く
            case 0x15: return commandPrint(b);
            case 0xfd: return commandPrintData(std::move(b));
            case 0x13:
            case 0x14:
            case 0x20: return commandInput(b, cmd == 0x20);
            // 1Ah EOF、1Bh LOF（ファイルの大きさ）、1Ch LOC（位置）、1Dh DSKF（空き容量）
            case 0x1a: {
                auto &f = openFile(b);
                return {uint8_t(f.position >= f.bytes.size())};
            }
            case 0x1b: {
                auto &f = openFile(b);
                return number(uint32_t(f.bytes.size()), 3);
            }
            case 0x1c: {
                auto &f = openFile(b);
                return number(uint32_t((f.position >> 8) + 1), 2);
            }
            case 0x1d: return number(uint32_t(std::min(uintmax_t(0xffffff), fs::space(root).available)), 3);
            default: throw DiskError(IoError, "Unsupported command");
        }
    } catch (const std::exception &e) {
        error = true;
        continuation = 0;
        note(std::string("ERROR: ") + e.what());
        // The ROM gives up the SAVE or LOAD with the error.
        // ROM はエラーで SAVE・LOAD をやめる。
        if (cmd == 0x11 || cmd == 0x17 || cmd == 0xfe || cmd == 0xff)
            transfer = {};
        auto known = dynamic_cast<const DiskError *>(&e);
        return {known ? known->status : uint8_t(IoError)};
    }
}
// 03h OPEN：ファイルを開く（1 読み出し、2 書き込み、3 追記）
Bytes Ce140f::commandOpen(const Bytes &b) {
    need(b, 17);
    int n = int(b[16]) - 2, mode = b[15];
    if (n < -1 || n >= 6 || mode < 1 || mode > 3)
        throw DiskError(WrongMode, "Invalid OPEN");
    auto name = fileName(b, 3);
    safePath(name);
    File f;
    f.name = name;
    f.mode = mode;
    for (auto &other : files)
        if (other.mode && other.name == name)
            flush(other);
    // APPEND to a file not there yet starts it, as on a disk.
    if (mode == 1 || (mode == 3 && fs::exists(safePath(name))))
        f.bytes = read(name);
    // OUTPUT does not empty the file now: a SAVE ,A or PRINT# stopped with BRK
    // left the old file at 0 bytes. The new contents replace it when written
    // (1Ah at the end of a text SAVE, CLOSE), through a temporary file.
    // OUTPUT で開いた時点では空にしない（BRK で止めると元のファイルが 0 バイトになっていた）。
    // 元のファイルは、書き出すとき（テキストの SAVE の終わり、CLOSE）に一時ファイル経由で新しい中身に置き換える。
    if (mode != 1) {
        requireWrite(name);
        if (mode == 3 && !fs::exists(safePath(name)))
            write(name, {});
        if (mode == 2)
            f.dirty = true;
        f.position = f.bytes.size();
    }
    if (n == -1)
        transfer = std::move(f);
    else
        files[n] = std::move(f);
    return {0};
}
// 04h CLOSE：ファイルを閉じる（FFh ならすべて）
Bytes Ce140f::commandClose(const Bytes &b) {
    need(b, 2);
    if (b[1] == 255) {
        for (auto &f : files)
            flush(f);
        files = {};
        transfer = {};
    } else if (b[1] == 1)
        transfer = {};
    else {
        int n = b[1] - 2;
        if (n < 0 || n >= 6)
            throw DiskError(IoError, "Invalid CLOSE");
        flush(files[n]);
        files[n] = {};
    }
    return {0};
}
// 05h FILES：パターンに合うファイルの一覧を作り、件数を返す
Bytes Ce140f::commandFiles(const Bytes &b) {
    listing.clear();
    listIndex = -1;
    std::string pattern = b.size() >= 15 ? fileName(b, 3) : "*.*";
    if (pattern.empty() || pattern == ".")
        pattern = "*.*";
    flushAll();
    for (auto &name : diskNames())
        if (wildcard(pattern, name) && listing.size() < 255)
            listing.push_back(name);
    std::sort(listing.begin(), listing.end());
    return checked({0, uint8_t(listing.size())});
}
// 06h・07h：FILES の次・前の1件を返す
Bytes Ce140f::commandNextFile(bool forward) {
    listIndex += forward ? 1 : -1;
    if (listIndex < 0 || listIndex >= int(listing.size()))
        return {0xff};
    auto name = listing[listIndex];
    auto dot = name.find('.');
    std::string s = "X:" + name.substr(0, dot);
    s.resize(10, ' ');
    s += "." + (dot == std::string::npos ? "" : name.substr(dot + 1));
    s.resize(15, ' ');
    Bytes out{0};
    out.insert(out.end(), s.begin(), s.end());
    return checked(out);
}
// 09h INIT（フォーマット）：フォルダ内の 8.3 形式のファイルを消す
Bytes Ce140f::commandInit() {
    if (readOnly)
        throw DiskError(WriteProtected, "Write protected");
    // Folder-backed virtual disk: format only disk-visible 8.3 files, never recurse.
    // Names compared as FILES shows them, in capitals: prog.bas copied from a PC is PROG.BAS on the disk.
    std::vector<std::string> names = diskNames();
    for (auto &n : names)
        requireWrite(n);
    for (auto &n : names)
        fs::remove(safePath(n));
    for (auto &f : files)
        f.dirty = false;
    files = {};
    transfer = {};
    return {0};
}
// 0Ah KILL：ファイルを消す
Bytes Ce140f::commandKill(const Bytes &b) {
    flushAll();
    auto n = fileName(b, 3);
    requireWrite(n);
    if (!fs::is_regular_file(safePath(n)) || !fs::remove(safePath(n)))
        throw DiskError(NotFound, "File not found");
    return {0};
}
// 0Bh NAME（名前の変更、rename）、0Dh COPY
Bytes Ce140f::commandNameCopy(const Bytes &b, bool rename) {
    flushAll();
    auto src = fileName(b, 3);
    auto dest = fileName(b, 17);
    // NAME reports a new name it cannot use as a NAME error, COPY as any other command does.
    if (rename)
        try {
            safePath(dest);
        } catch (const DiskError &e) {
            throw DiskError(NameError, e.what());
        }
    requireWrite(dest);
    if (rename) {
        requireWrite(src);
        if (!fs::is_regular_file(safePath(src)))
            throw DiskError(NotFound, "File not found");
        if (fs::exists(safePath(dest)))
            throw DiskError(NameError, "Destination exists");
        fs::rename(safePath(src), safePath(dest));
    } else
        write(dest, read(src));
    return {0};
}
// 0Ch SET：読み取り専用の属性を付け外しする
Bytes Ce140f::commandSet(const Bytes &b) {
    need(b, 17);
    if (readOnly)
        throw DiskError(WriteProtected, "Write protected");
    auto p = safePath(fileName(b, 3));
    if (!fs::is_regular_file(p))
        throw DiskError(NotFound, "File not found");
    if (!setReadOnly(p, (b[16] & 1) != 0))
        throw DiskError(IoError, "Attribute write failed");
    return {0};
}
// 0Eh LOAD の開始：ファイルを読み、サイズを返す
Bytes Ce140f::commandLoad(const Bytes &b) {
    flushAll();
    transfer = {};
    transfer.name = fileName(b, 3);
    transfer.bytes = read(transfer.name);
    transfer.mode = 1;
    auto out = number(uint32_t(transfer.bytes.size()), 3);
    out.insert(out.begin() + 1, 0x20);
    out.back() += 0x20;
    return out;
}
// 0Fh：LOAD の残りをまとめて返す（256バイトごとにチェックサム）
Bytes Ce140f::commandLoadBody() {
    Bytes out{0};
    uint8_t sum = 0;
    size_t count = 0;
    while (transfer.position < transfer.bytes.size()) {
        auto v = transfer.bytes[transfer.position++];
        out.push_back(v);
        sum += v;
        if (++count % 256 == 0) {
            out.push_back(sum);
            sum = 0;
        }
    }
    // A body that ends on a whole block has had its checksum already; sent
    // again, the ROM took it for the status and left a byte unread.
    // ちょうど 256 バイトの倍数で終わるときは、チェックサムはもう送ってある（重ねて送ると ROM が1バイト読み残す）。
    if (count == 0 || count % 256 != 0)
        out.push_back(sum);
    out.push_back(0);
    transfer.mode = 0;
    return out;
}
// A text file may end with a 1Ah (EOF), put there by a PC or another
// drive; the file ends there, and whatever follows is not read. Sent as a
// character as well as the closing 1Ah, it made the ROM report Disk full.
// A last line with no CR (a file from a PC often has none) gets one:
// the ROM drops a line that runs into the closing 1Ah.
// A file made on Linux, or by an editor that saves that way, ends its lines
// with LF alone: each is taken for the CR the ROM wants.
// 12h テキストファイルの LOAD：1行（CR まで）ずつ返す。ファイルの中に 1Ah があればそこで終わりとし、最後に 1Ah を返す。
// CR のない最後の行には CR を補う。LF だけの行末は CR にする
Bytes Ce140f::commandLoadText() {
    Bytes out{0};
    bool ended = false;
    while (transfer.position < transfer.bytes.size()) {
        auto v = transfer.bytes[transfer.position++];
        if (v == 0x1a) {
            transfer.position = transfer.bytes.size();
            break;
        }
        bool alone = v == 10 && (transfer.position < 2 || transfer.bytes[transfer.position - 2] != 13);
        if (v == 10 && !alone)
            continue;
        // A line too long for any BASIC line is cut at MaxLoadLine and the rest
        // of it passed over: the ROM still says Line buffer overflow. Sent whole,
        // a line of 1300 characters overran the ROM and damaged its RAM (and the
        // ROM does not take a line in parts).
        // BASIC の行になりえない長い行は MaxLoadLine で切り、残りは読み飛ばす（ROM は Line buffer overflow を出す）。
        // 切らずに返すと、1300 文字の行で ROM が使う RAM の中身が壊れていた（ROM は行を分けて受け取れない）。
        if (out.size() > MaxLoadLine && v != 13 && !alone)
            continue;
        out.push_back(alone ? 13 : v);
        if (out.back() == 13) {
            ended = true;
            break;
        }
    }
    if (!ended && out.size() > 1) {
        out.push_back(13);
        ended = true;
    }
    if (!ended) {
        out.push_back(0x1a);
        transfer.mode = 0;
    }
    out = checked(out);
    out.push_back(0);
    return out;
}
// 10h SAVE の開始
Bytes Ce140f::commandSave(const Bytes &b) {
    transfer = {};
    transfer.name = fileName(b, 3);
    safePath(transfer.name);
    requireWrite(transfer.name);
    transfer.mode = 2;
    return {0};
}
// 11h SAVE のサイズの通知（続くパケットがデータ）
Bytes Ce140f::commandSaveSize(const Bytes &b) {
    need(b, 5);
    expectedSize = b[2] | (b[3] << 8) | (b[4] << 16);
    if (expectedSize < 1)
        throw DiskError(IoError, "Invalid SAVE size");
    if (expectedSize > MaxFile)
        throw DiskError(DiskFull, "File too large");
    transfer.bytes.clear();
    continuation = 0xff;
    return {0};
}
// SAVE のデータの続き。予定のサイズに達したら書き込む
Bytes Ce140f::commandSaveData(const Bytes &b) {
    transfer.bytes.insert(transfer.bytes.end(), b.begin(), b.end());
    if (transfer.bytes.size() > size_t(expectedSize))
        throw DiskError(IoError, "SAVE overflow");
    if (transfer.bytes.size() == size_t(expectedSize)) {
        write(transfer.name, transfer.bytes);
        note("Saved " + transfer.name);
        transfer.mode = 0;
    } else
        continuation = 0xff;
    return {0};
}
// The 1Ah that ends the text is not written: a hardware CE-140F emulator
// (ffxx68's) leaves it out too, and when its LOAD meets one in a file it
// sends the end twice and the ROM fails, as this one did before.
// テキストの SAVE のデータの続き。1Ah で終わり（1Ah はファイルに書かない。ハードウェアの CE-140F エミュレータと同じ）
Bytes Ce140f::commandSaveText(const Bytes &b) {
    if (b[0] == 0x1a) {
        write(transfer.name, transfer.bytes);
        note("Saved ASCII " + transfer.name);
        transfer.mode = 0;
    }
    // Written once, at the end, not again with every line.
    else {
        transfer.bytes.insert(transfer.bytes.end(), b.begin(), b.end());
        if (transfer.bytes.size() > MaxFile)
            throw DiskError(DiskFull, "File too large");
    }
    return {0};
}
// 15h PRINT# の開始：書き込み先のファイルを決め、続くパケットを待つ
Bytes Ce140f::commandPrint(const Bytes &b) {
    auto &f = openFile(b);
    if (f.mode == 1)
        throw DiskError(WrongMode, "File is input only");
    printFile = b[1] - 2;
    continuation = 0xfd;
    return {0};
}
// PRINT# のデータ：開いたファイルに書き足す（末尾の 0 は除く）
Bytes Ce140f::commandPrintData(Bytes b) {
    auto &f = files[printFile];
    if (f.mode < 2)
        throw DiskError(WrongMode, "File not writable");
    if (!b.empty() && b.back() == 0)
        b.pop_back();
    // Checked first: a buffer over the limit could never be written, not even by CLOSE.
    // 先に確かめる：上限を超えてためると、CLOSE でも書けず、それまでの分も失う。
    if (f.bytes.size() + b.size() > MaxFile)
        throw DiskError(DiskFull, "File too large");
    f.bytes.insert(f.bytes.end(), b.begin(), b.end());
    f.dirty = true;
    f.position = f.bytes.size();
    return {0};
}
// 13h・14h（INPUT#・LINE INPUT#）は1行、20h（wholeRest）は残りすべて
Bytes Ce140f::commandInput(const Bytes &b, bool wholeRest) {
    auto &f = openFile(b);
    if (f.mode != 1)
        throw DiskError(WrongMode, "File not readable");
    Bytes out{0};
    // A line ends at LF, or at a CR with no LF after it (a file with CR line ends).
    // A very long line comes in parts of MaxLine, as LOAD's do (whole, it overran the ROM).
    // とても長い行は MaxLine ずつ返す（まとめて返すと ROM の行バッファがあふれた）。
    while (f.position < f.bytes.size()) {
        if (!wholeRest && out.size() > MaxLine)
            break;
        auto v = f.bytes[f.position++];
        out.push_back(v);
        bool lineEnd = v == 10 || (v == 13 && (f.position >= f.bytes.size() || f.bytes[f.position] != 10));
        if (!wholeRest && lineEnd)
            break;
    }
    out.push_back(0);
    out = checked(out);
    out.push_back(0);
    return out;
}
void Ce140f::finishTransmit(uint64_t now) {
    ack = false;
    lines = 0;
    phase = continuation ? Receive : Idle;
    rx.clear();
    nibble = 0;
    lastByte = now;
}
void Ce140f::tick(uint64_t now, bool xout, bool busy, uint8_t data) {
    if (!mounted) {
        oldBusy = busy;
        oldXout = xout;
        return;
    }
    bool rise = busy && !oldBusy, fall = !busy && oldBusy;
    // Every device code starts on the rise of XOUT, whoever it is for: the
    // CE-126P's codes and BEEP tones come through here too, in whatever phase a
    // transfer is. Nothing is reset until the code turns out to be 41h, so they
    // leave a transfer in progress as it was. The ROM sends nibbles with XOUT
    // low, so every strobe while it is high is a bit of the code.
    // The drive speaks up only for a code whose first bit is 1, as 41h's is: it
    // raises ACK when DOUT shows a 1 with XOUT high, as ffxx68's emulator of the
    // real drive does (and this one did up to 0.0.3), and then answers all eight
    // bits, since once a code has begun the ROM waits long for every ACK. A code
    // that starts with 0 - the printer's 20h - it lets go by in silence, so with
    // no printer the ROM finds no device and passes LPRINT over at once; answered,
    // the ROM went on to wait out the data phase (3 s for LPRINT, 9 s at PF1).
    // XOUT の立ち上がりで、どの段階からでもデバイスコードの受け取りへ移る（戻り先を resume に残す）。
    // ACK を返すのは、1ビット目が 1 のコード（41h と同じ）だけ。XOUT が High で DOUT が 1 に
    // なったら ACK を上げ、そのコードは8ビットすべてに応答する（ROM はコードを始めると ACK を
    // 長く待つので、途中でやめると止まったようになる）。1ビット目が 0 のコード（プリンタの 20h）
    // には応答しない。こうしないと、プリンタがないとき ROM はデータの段階まで進んで長く待つ。
    if (xout && !oldXout && phase != Device && phase != Selected) {
        resumeAck = ack;
        code.begin(phase, Device);
        ack = false;
        lastActivity = now;
    }
    if (rise || fall)
        lastActivity = now;
    switch (phase) {
        case Idle: break;
        case Device:
            // デバイスコード：BUSY の立ち上がりで1ビット取り、立ち下がりで次を待つ。8ビットで判定する。
            // XOUT falling before the eighth bit was a tone, not a code; a transfer in
            // progress goes on, its ACK back where its own handshake has it. Receiving,
            // that is up while the ROM holds BUSY for a nibble and down once it has
            // dropped it; sending, it is where the tone found it.
            // Back to receiving, the packet's 67 ms gap counts from the tone's end:
            // the ROM sent nothing under it, and the half packet is not complete.
            // 受信へ戻るときは、パケットの切れ目（約 67 ms）を音の終わりから数え直す（音の間は何も来ていないため）。
            if (code.tone(phase, xout)) {
                ack = phase == Receive ? busy : resumeAck;
                if (phase == Receive)
                    lastByte = now;
                break;
            }
            if (rise) {
                code.rise((data >> 2) & 1);
                ack = false;
            } else if (code.waiting())
                ack = (data & 4) != 0;
            if (fall) {
                // 1ビット目が 1 のコードだけ、次のビットのために ACK を上げる。
                if (!code.complete())
                    ack = (code.value & 1) != 0;
                else if (code.value == 0x41) {
                    resetBus();
                    code.bits = 8;
                    code.value = 0x41;
                    phase = Selected;
                    note("Device select 41");
                } else {
                    phase = Selected;
                    ack = false;
                }
            }
            break;
        case Selected:
            // XOUT と BUSY が下がったら：41h なら受け付けを知らせ、ほかの機器のコードなら転送を打ち切るか待機に戻る。
            if (!xout && !busy) {
                if (code.value == 0x41) {
                    ack = true;
                    phase = SelectedAck;
                    deadline = now + 9216;
                    note("Device 41 acknowledged");
                }
                // The ROM has turned to another device mid-transfer (after a BREAK,
                // say): the transfer is over, or the other device's data strobes
                // would be taken for our nibbles or answer handshakes. So too a SAVE
                // or LOAD between its packets: the ROM never puts another device's
                // code inside one, and left open it would hold off every snapshot.
                // Files OPENed from BASIC stay open: a program may print what it reads.
                // ほかの機器のコードが来たら、自分の転送は終わり。パケットの途中でも、SAVE/LOAD の
                // パケットの間でも打ち切る（残ると状態保存がずっと断られる）。OPEN したファイルは残す。
                else if (code.resume != Idle || transfer.mode != 0 || continuation) {
                    char message[48];
                    snprintf(message, sizeof(message), "Transfer dropped for device %02X", code.value);
                    note(message);
                    resetBus();
                    transfer = {};
                } else {
                    phase = Idle;
                    ack = false;
                }
            }
            break;
        // 受け付けの ACK を一定時間出したあと、パケットの受信へ。
        case SelectedAck:
            if (now >= deadline) {
                ack = false;
                phase = Receive;
                rx.clear();
                nibble = 0;
                lastByte = now;
            }
            break;
        case Receive:
            // ニブル受信：BUSY の立ち上がりで ACK を上げて4ビット取り、2つで1バイト。
            // 51200 サイクル（約 67 ms）途切れたらパケットの終わりとして処理し、応答の送信へ。
            if (rise) {
                ack = true;
                if (nibble == 0) {
                    low = data;
                    nibble = 1;
                } else {
                    rx.push_back(low | (data << 4));
                    nibble = 0;
                    lastByte = now;
                }
            }
            if (fall)
                ack = false;
            if (!busy && !nibble && !rx.empty() && now - lastByte >= 51200) {
                tx = command(rx);
                rx.clear();
                txNibble = 0;
                ack = false;
                phase = TransmitGap;
                deadline = now + 1024;
            }
            if (rx.size() > MaxFile) {
                error = true;
                resetBus();
            }
            break;
        // 応答の送信：間を置いてからデータ線に4ビットを出して ACK を上げ（Transmit）、
        // ROM の BUSY の立ち上がりで ACK を下げ（TransmitAck）、BUSY が下がったら次のニブルへ。
        // すべて返したら、続きのパケットを待つコマンドなら受信へ、そうでなければ待機へ戻る。
        case TransmitGap:
            if (!busy && now >= deadline) {
                if (txNibble >= int(tx.size() * 2))
                    finishTransmit(now);
                else {
                    lines = (tx[txNibble / 2] >> ((txNibble & 1) * 4)) & 15;
                    ack = true;
                    phase = Transmit;
                }
            }
            break;
        case Transmit:
            if (rise) {
                ack = false;
                phase = TransmitAck;
            }
            break;
        case TransmitAck:
            if (!busy) {
                ++txNibble;
                if (txNibble >= int(tx.size() * 2))
                    finishTransmit(now);
                else {
                    phase = TransmitGap;
                    deadline = now + 512;
                }
            }
            break;
    }
    // 5秒バスが動かなければタイムアウトとしてエラーにする。ただし、待機から始まって
    // 最初のビットを待つコードは、XOUT が High に保たれているだけなので、エラーにせず待機に戻る。
    // XOUT held high from idle with no bit is no stalled transfer: it is let go
    // with no error (see BusCode::unanswered).
    if (phase != Idle && now - lastActivity > CpuHz * 5) {
        if (phase == Device && code.unanswered()) {
            phase = Idle;
            ack = false;
        }
        // The transfer goes too: left behind, it held off every snapshot until something else ended it.
        else {
            note("Bus timeout");
            resetBus();
            transfer = {};
            error = true;
        }
    }
    oldBusy = busy;
    oldXout = xout;
}
