// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
namespace PokeCom;

// Where the program and its data live. The zip keeps everything beside the
// executable, as it always has. An installed copy - the installer leaves a
// marker file beside the executable - may sit in Program Files, where a user
// cannot write, so its data lives per user in %LocalAppData%\PockeComE500,
// the same whether it was installed for one user or for all.
/// <summary>
/// プログラムとデータのフォルダ。zip 版はすべてを exe の横に置き、インストール版（exe の横に目印のファイルがある）は
/// データを利用者ごとの %LocalAppData%\PockeComE500 に置く（Program Files には書き込めないため）。
/// </summary>
internal static class AppFolders
{
    /// <summary>インストーラーが exe の横に置く目印のファイルと、インストール版のデータのフォルダ名。</summary>
    internal const string Marker = "PockeComE500.installed", Name = "PockeComE500";
    /// <summary>データのフォルダの中の、利用者が使うフォルダ。</summary>
    internal static readonly string[] Folders = ["rom", "ram", "drive-x", "state"];
    /// <summary>インストール版か（exe のフォルダに目印のファイルがあるか）。</summary>
    internal static bool Installed => IsInstalled(AppContext.BaseDirectory);
    /// <summary>フォルダに目印のファイルがあるか。</summary>
    /// <param name="programFolder">プログラムのフォルダ。</param>
    /// <returns><see cref="Marker"/> のファイルがあれば true（インストール版）。</returns>
    internal static bool IsInstalled(string programFolder) => File.Exists(Path.Combine(programFolder, Marker));
    // A development build runs from src/avalonia/bin, so it walks up to the
    // folder that holds rom/ - or the app/ folder that does.
    /// <summary>
    /// プログラムのフォルダ（manual がある）。インストール版は exe のフォルダ、
    /// それ以外は rom フォルダを持つフォルダか app フォルダ。
    /// </summary>
    /// <remarks>
    /// exe の横に rom か manual があればそこ。上のフォルダへ探しに行くのは、src/avalonia/bin の下で動く開発中のビルドだけ。
    /// </remarks>
    /// <returns>プログラムのフォルダの絶対パス。見つからなければ exe のフォルダ。</returns>
    internal static string Program() {
        string here = AppContext.BaseDirectory;
        // A release (the zip, or the app folder) has its rom or manual folder
        // beside the executable. Only a development build looks further up: a
        // zip copy walking up picked any rom folder above it for its data.
        // 配布物（zip、app フォルダ）は exe の横に rom か manual がある。上へ探しに行くのは開発中のビルドだけ
        // （zip 版が上へ探すと、関係のない上のフォルダの rom をデータの場所にしてしまった）。
        if (Installed || Directory.Exists(Path.Combine(here, "rom")) || Directory.Exists(Path.Combine(here, "manual")))
            return here;
        char sep = Path.DirectorySeparatorChar;
        if (!here.Contains($"{sep}src{sep}avalonia{sep}bin{sep}", StringComparison.OrdinalIgnoreCase))
            return here;
        for (var dir = new DirectoryInfo(here); dir is not null; dir = dir.Parent) {
            if (Directory.Exists(Path.Combine(dir.FullName, "rom")))
                return dir.FullName;
            if (Directory.Exists(Path.Combine(dir.FullName, "app", "rom")))
                return Path.Combine(dir.FullName, "app");
        }
        return AppContext.BaseDirectory;
    }
    /// <summary>データのフォルダ（rom・ram・drive-x・state を持つ）。</summary>
    /// <param name="programFolder">プログラムのフォルダ</param>
    /// <param name="localAppData">%LocalAppData%（テストでは別の場所を渡す）</param>
    /// <returns>インストール版なら %LocalAppData%\PockeComE500、そうでなければ <paramref name="programFolder"/> そのもの。フォルダは作らない。</returns>
    internal static string Data(string programFolder, string? localAppData = null) {
        if (!IsInstalled(programFolder))
            return programFolder;
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, Name);
    }
    // One running copy per data folder: two would each write their own RAM, card and
    // autosave over the other's every few seconds, and the one closed last would
    // leave its older RAM (a program typed in the other one lost). The lock is a
    // file held open without sharing (on Linux and macOS .NET locks it as well) and
    // goes with the process. A copy started again (a new language, an update) waits
    // a little for the old one to let go.
    // プログラムはデータのフォルダごとに1つだけ動かす（2つ動かすと、互いの RAM・カード・自動保存を上書きし合い、
    // 後に閉じた方の古い RAM が残る）。ロックは共有なしで開いたファイル。起動し直したプロセスは、前のプロセスが
    // ロックを手放すのを待つ。
    /// <summary>起動し直したプロセス（言語の変更、更新のあと）に付ける環境変数。あれば、前のプロセスが閉じ終わるのを長く待つ。</summary>
    internal const string Restarted = "POCKECOM_E500_RESTARTED";
    /// <summary>データのフォルダを使う権利を取る（ほかのプロセスが持っていれば null）。プロセスが終わるまで持っておく。</summary>
    /// <param name="data">データのフォルダ</param>
    /// <returns>手放すときに Dispose するオブジェクト。ほかのプロセスが動いていれば null</returns>
    /// <remarks>
    /// state\running.lock を共有なしで開く。ほかのプロセスが開いている間は、環境変数 <see cref="Restarted"/> があれば 20 秒、
    /// なければ 2 秒まで待つ。書けないフォルダではロックを取らずに、Dispose しても何もしないオブジェクトを返す。
    /// </remarks>
    internal static IDisposable? Hold(string data) {
        // A copy started again waits for the old one to close; one started by hand
        // says so soon. 起動し直したプロセスは長く待ち、手で起動したプロセスはもう動いていることをすぐ知らせる。
        var wait = TimeSpan.FromSeconds(Environment.GetEnvironmentVariable(Restarted) is null ? 2 : 20);
        string folder = Path.Combine(data, "state"), path = Path.Combine(folder, "running.lock");
        var until = DateTime.UtcNow + wait;
        while (true) {
            try {
                Directory.CreateDirectory(folder);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            // A folder this user cannot write (a copy unzipped where it is read-only, a
            // lock file left by sudo) starts without the lock, as it did before there was one.
            // 書けないフォルダ（読み取り専用の場所、sudo で作られたロック）は、ロックなしで以前どおり起動する。
            catch (UnauthorizedAccessException) {
                return new Unlocked();
            } catch (IOException) when (DateTime.UtcNow < until) {
                Thread.Sleep(200);
            } catch (IOException) {
                return null;
            }
        }
    }
    /// <summary>ロックを取れないフォルダで、ロックなしで起動するときに、ロックの代わりに返すオブジェクト。</summary>
    sealed class Unlocked : IDisposable
    {
        /// <summary>何もしない（手放すロックがない）。</summary>
        public void Dispose() {
        }
    }
    /// <summary>もう動いているときに示すメッセージ。</summary>
    internal static string AlreadyRunning => L.T(
        "PC-E500 Emulator はもう動いています（同じデータのフォルダで2つ動かすと、RAM のファイルを上書きし合います）。",
        "PC-E500 Emulator is already running (two on the same data folder would write over each other's RAM files).");
    // An installed copy starts with an empty data folder: the folders are made
    // at once, so that the rom folder is there to put a ROM in.
    /// <summary>データのフォルダと、その中の rom・ram・drive-x・state を作る（なければ）。</summary>
    /// <param name="data">データのフォルダ。</param>
    /// <returns>データのフォルダ</returns>
    internal static string Prepare(string data) {
        foreach (var folder in Folders)
            Directory.CreateDirectory(Path.Combine(data, folder));
        return data;
    }
    // For the Start menu's "data folder" shortcut and the installer's last page:
    // the folder of whoever runs it, even when installed for all users.
    /// <summary>データのフォルダ（または、その中の rom などのフォルダ）をエクスプローラーで開く。</summary>
    /// <param name="sub">データのフォルダの中の、開くフォルダの名前（空ならデータのフォルダ）</param>
    /// <remarks><see cref="Folders"/> にない名前ならデータのフォルダを開く。フォルダがなければ作ってから開く。</remarks>
    internal static void Open(string sub = "") {
        string data = Prepare(Data(Program()));
        string folder = Folders.Contains(sub) ? Path.Combine(data, sub) : data;
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }
}
