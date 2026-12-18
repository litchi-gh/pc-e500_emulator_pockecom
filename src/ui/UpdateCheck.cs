// SPDX-License-Identifier: GPL-2.0-or-later
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace PokeCom;

/// <summary>リリースに付いているファイル。</summary>
/// <param name="Name">ファイルの名前</param>
/// <param name="Url">ダウンロードのアドレス（このリポジトリのリリースのものだけ）</param>
/// <param name="Size">大きさ（バイト）</param>
/// <param name="Sha256">GitHub が示す SHA-256（16 進の小文字。なければ null）</param>
internal sealed record ReleaseFile(string Name, string Url, long Size, string? Sha256);

/// <summary>公開されているバージョン（GitHub のリリース）。</summary>
/// <param name="Version">バージョン（v を除いた番号）</param>
/// <param name="Tag">リリースのタグ（v0.0.4 など）</param>
/// <param name="Name">リリースの名前</param>
/// <param name="Url">リリースのページ</param>
/// <param name="Notes">変更点（リリースの本文）</param>
/// <param name="Files">付いているファイル</param>
internal sealed record Release(
    Version Version,
    string Tag,
    string Name,
    string Url,
    string Notes,
    IReadOnlyList<ReleaseFile>? Files = null)
{
    /// <summary>名前が ending で終わるファイル（なければ null）。</summary>
    /// <param name="ending">名前の終わり（<see cref="UpdateCheck.WindowsSetup"/> など。大文字・小文字は区別しない）。</param>
    /// <returns>最初に見つかったファイル。<see cref="Files"/> が null か、見つからなければ null。</returns>
    internal ReleaseFile? File(string ending) =>
        Files?.FirstOrDefault(f => f.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
}

/// <summary>このコピーの更新のしかた。</summary>
internal enum UpdateWay
{
    /// <summary>リリースのページを開くだけ（zip 版など）。</summary>
    Page,
    /// <summary>新しいインストーラーを落として起動する（Windows のインストーラー版）。</summary>
    Installer,
    /// <summary>新しい tar.gz を落として、そのタグの install.sh で上書きする（Linux の install.sh 版）。</summary>
    Script,
    /// <summary>更新のコマンドを見せる（Linux の .deb 版。apt が管理するので書き換えない）。</summary>
    DebCommand,
}

// The emulator asks GitHub which release is the latest and says so when it is
// newer. Nothing happens unless the user asks: the installed Windows copy can
// fetch the new installer and start it (the user goes through it as usual),
// and a Linux copy put in by install.sh can fetch the new archive and run that
// release's install.sh over itself. Files come only from this repository's
// releases and must match the SHA-256 GitHub gives for them. The zip copy and
// the .deb are never touched: the page is opened, or the command shown.
/// <summary>新しいバージョンの確認と、頼まれたときの更新（このリポジトリのリリースのファイルだけを、SHA-256 を確かめて使う）。</summary>
internal static class UpdateCheck
{
    /// <summary>GitHub のリポジトリ（所有者/名前）。</summary>
    const string Repository = "litchi-gh/pc-e500_emulator_pockecom";
    /// <summary>リリースの一覧のページ。</summary>
    internal const string Releases = "https://github.com/" + Repository + "/releases";
    /// <summary>最新リリースを返す GitHub の API。</summary>
    const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    /// <summary>Windows のインストーラー、Linux の tar.gz、SHA-256 の一覧の名前の終わり。</summary>
    internal const string WindowsSetup = "-win-x64-setup.exe", LinuxArchive = "-linux-x64.tar.gz", Sums = "-SHA256.txt";
    /// <summary>.deb で入れたときの更新のコマンド（マニュアル 2 章と同じ）。</summary>
    internal const string DebCommand =
        "wget -qO- https://raw.githubusercontent.com/" + Repository + "/main/install.sh | sh -s -- --deb";
    /// <summary>今動いているバージョン（PcE500.Avalonia.csproj の Version）。</summary>
    internal static Version Current =>
        Normalize(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0));
    /// <summary>比べられるよう、バージョンを 3 つの数（major.minor.build）にそろえる。</summary>
    /// <param name="version">バージョン（2 つ〜4 つの数）。</param>
    /// <returns>major.minor.build のバージョン（build がなければ 0）。</returns>
    static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
    /// <summary>API の答え（JSON）を読む。下書き・プレリリース・バージョンとして読めないタグなら null。</summary>
    /// <param name="json">releases/latest の答え</param>
    /// <returns>
    /// 読んだリリース。ページのアドレスがこのリポジトリのリリースでなければリリースの一覧のページにし、
    /// このリポジトリのリリースのダウンロードでないファイルは除く。
    /// </returns>
    /// <exception cref="JsonException">JSON として読めないとき。</exception>
    internal static Release? Parse(string json) {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        // その名前の値が true か。
        bool Flag(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        // その名前の文字列の値（なければ ""）。
        string Text(string name) => StringOf(root, name);
        if (Flag("draft") || Flag("prerelease"))
            return null;
        string tag = Text("tag_name");
        // Only plain version tags: the tag also names the install.sh fetched for an update.
        if (!Regex.IsMatch(tag, @"^[vV]?\d+(\.\d+){1,3}$"))
            return null;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version))
            return null;
        // Only this repository's own pages are opened, whatever the answer says.
        string url = Text("html_url");
        // Compared once the address is normalised: a prefix test let
        // ".../releases/../../../other/repo" through to another repository's page.
        // 正規化したアドレスで比べる（前方一致だけでは "../" で別のリポジトリへ行けた）。
        url = Within(url, new Uri(Releases).AbsolutePath + "/") is string page ? page : Releases;
        var files = new List<ReleaseFile>();
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray()) {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;
                // A file is only ever fetched from this repository's releases.
                string downloads = new Uri(Releases).AbsolutePath + "/download/";
                if (Within(StringOf(asset, "browser_download_url"), downloads) is not string at)
                    continue;
                long size = asset.TryGetProperty("size", out var sizeValue)
                    && sizeValue.ValueKind == JsonValueKind.Number
                    && sizeValue.TryGetInt64(out long bytes) ? bytes : 0;
                var digest = Regex.Match(StringOf(asset, "digest"), "^sha256:([0-9a-fA-F]{64})$");
                string? sha256 = digest.Success ? digest.Groups[1].Value.ToLowerInvariant() : null;
                files.Add(new(StringOf(asset, "name"), at, size, sha256));
            }
        string notes = Text("body").Replace("\r\n", "\n").Replace("\n", "\r\n");
        return new(Normalize(version), tag, Text("name"), url, notes, files);
    }
    /// <summary>JSON のオブジェクトの文字列の値（なければ ""）。</summary>
    /// <param name="element">JSON のオブジェクト。</param>
    /// <param name="name">値の名前。</param>
    /// <returns>文字列の値。ないか文字列でなければ ""。</returns>
    static string StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    /// <summary>https の github.com のアドレスで、正規化したパスが path で始まるなら、その正規化したアドレス。</summary>
    /// <param name="url">調べるアドレス。</param>
    /// <param name="path">パスの始まり（"/所有者/名前/releases/" など）。</param>
    /// <returns>正規化したアドレス。条件に合わなければ null。</returns>
    static string? Within(string url, string path) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host == "github.com"
        && uri.AbsolutePath.StartsWith(path, StringComparison.Ordinal)
            ? uri.AbsoluteUri
            : null;
    /// <summary>今のバージョンより新しいか。</summary>
    /// <param name="release">比べるリリース。</param>
    /// <returns><see cref="Current"/> より新しければ <c>true</c>。</returns>
    internal static bool IsNewer(Release release) => release.Version > Current;
    /// <summary>最新リリースを問い合わせる（10 秒まで）。</summary>
    /// <returns>最新のリリース。下書き・プレリリース・バージョンとして読めないタグなら null。</returns>
    /// <exception cref="HttpRequestException">つながらない、または答えがおかしい</exception>
    /// <exception cref="TaskCanceledException">10 秒で答えがないとき。</exception>
    /// <exception cref="JsonException">答えが JSON として読めないとき。</exception>
    internal static async Task<Release?> FetchAsync() {
        using var http = Client(TimeSpan.FromSeconds(10));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return Parse(await http.GetStringAsync(Latest));
    }
    /// <summary>User-Agent にバージョンを付けた HTTP のクライアントを作る。</summary>
    /// <param name="timeout">1回の問い合わせを待つ長さ。</param>
    /// <returns>新しいクライアント。呼んだ側が Dispose する。</returns>
    static HttpClient Client(TimeSpan timeout) {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PockeCom-PC-E500/" + Current);
        return http;
    }
    /// <summary>リリースのページをブラウザで開く。</summary>
    /// <param name="url">開くアドレス（<see cref="Release.Url"/> か <see cref="Releases"/>）。</param>
    internal static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    // --- Updating, when asked ---------------------------------------------------------------
    /// <summary>このコピーの更新のしかた。</summary>
    /// <param name="release">新しいバージョン</param>
    /// <param name="programFolder">プログラムのフォルダ（AppFolders.Program()）</param>
    /// <param name="processFolder">動いている exe のフォルダ（開発中のビルドを見分ける。省くと今のプロセスのもの）</param>
    /// <returns>
    /// 2つのフォルダが違えば（開発中のビルド）<see cref="UpdateWay.Page"/>。Windows はインストール版でインストーラーがあれば
    /// <see cref="UpdateWay.Installer"/>。Linux はインストール版（.deb）なら <see cref="UpdateWay.DebCommand"/>、
    /// install.sh で入れたもの（フォルダ名が Emulator で、中に pokecom-e500 があり、書き込める）で tar.gz があれば <see cref="UpdateWay.Script"/>。
    /// ほかは <see cref="UpdateWay.Page"/>。
    /// </returns>
    internal static UpdateWay Way(Release release, string programFolder, string? processFolder = null) {
        programFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(programFolder));
        processFolder ??= Path.GetDirectoryName(Environment.ProcessPath) ?? ".";
        processFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(processFolder));
        // A build run from the source tree is never written over.
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(programFolder, processFolder, pathComparison))
            return UpdateWay.Page;
        bool installed = AppFolders.IsInstalled(programFolder);
        if (OperatingSystem.IsWindows())
            return installed && release.File(WindowsSetup) is not null ? UpdateWay.Installer : UpdateWay.Page;
        if (!OperatingSystem.IsLinux())
            return UpdateWay.Page;
        if (installed)
            return UpdateWay.DebCommand;
        // install.sh puts the program in <home>/Emulator and is run again over it.
        bool byInstallScript = Path.GetFileName(programFolder) == "Emulator"
            && System.IO.File.Exists(Path.Combine(programFolder, "pokecom-e500"))
            && release.File(LinuxArchive) is not null
            && System.IO.File.Exists("/bin/sh")
            && Writable(programFolder);
        return byInstallScript ? UpdateWay.Script : UpdateWay.Page;
    }
    /// <summary>フォルダに書き込めるか（小さなファイルを作って消してみる）。</summary>
    /// <param name="folder">フォルダ。</param>
    /// <returns>書けて消せれば <c>true</c>。</returns>
    static bool Writable(string folder) {
        string probe = Path.Combine(folder, $".update-{Environment.ProcessId}");
        try {
            System.IO.File.WriteAllText(probe, "");
            System.IO.File.Delete(probe);
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }
    // A new folder for each download, made for this user only (0700 on Linux and macOS):
    // /tmp is shared, and a folder of a fixed name there could be made by someone else
    // first, who could then swap the files before they are run.
    // ダウンロードごとに、自分だけが使える新しいフォルダを作る（/tmp は共有なので、決まった名前は使わない）。
    /// <summary>ダウンロードを置く新しいフォルダを作る（一時フォルダの中、利用者だけが使える）。</summary>
    /// <returns>作ったフォルダのフルパス（名前は "PockeComE500-update-" で始まる）。</returns>
    internal static string NewDownloadFolder() =>
        Directory.CreateTempSubdirectory(DownloadFolderPrefix).FullName;
    /// <summary>ダウンロードのフォルダの名前の始まり（前の更新のフォルダを探して消すのにも使う）。</summary>
    const string DownloadFolderPrefix = "PockeComE500-update-";
    /// <summary>SHA-256 の一覧（`ハッシュ *名前` の行）から、ファイルのハッシュを探す。</summary>
    /// <param name="name">ファイルの名前</param>
    /// <param name="sums">一覧の中身</param>
    /// <returns>見つかったハッシュ（16 進の小文字）。なければ null。</returns>
    internal static string? HashIn(string name, string sums) {
        foreach (var line in sums.Split('\n')) {
            var match = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (match.Success && match.Groups[2].Value.Trim() == name)
                return match.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }
    /// <summary>リリースのファイルを落とし、大きさと SHA-256 を確かめて置く。</summary>
    /// <param name="release">新しいバージョン</param>
    /// <param name="file">落とすファイル</param>
    /// <param name="folder">置くフォルダ（NewDownloadFolder で作ったもの）</param>
    /// <param name="progress">進み（0〜1）</param>
    /// <param name="cancel">やめるときの合図</param>
    /// <returns>置いたファイルのパス</returns>
    /// <exception cref="InvalidDataException">確かめる SHA-256 がない、または合わない</exception>
    /// <exception cref="HttpRequestException">ダウンロードできないとき。</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> でやめたとき。</exception>
    /// <remarks>ファイルに SHA-256 がなければ、リリースの SHA-256 の一覧（<see cref="Sums"/>）から探す。</remarks>
    internal static async Task<string> DownloadAsync(
        Release release, ReleaseFile file, string folder, IProgress<double>? progress, CancellationToken cancel) {
        using var http = Client(TimeSpan.FromMinutes(30));
        string? expected = file.Sha256;
        if (expected is null && release.File(Sums) is { } sums)
            expected = HashIn(file.Name, await http.GetStringAsync(sums.Url, cancel));
        if (expected is null)
            throw new InvalidDataException(L.T(
                $"{file.Name} を確かめる SHA-256 がリリースにありません。ダウンロードのページから入れてください。",
                $"The release gives no SHA-256 to check {file.Name} with. Get it from the download page."));
        using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        // The name is the release's own, kept to its last part.
        string target = Path.Combine(folder, Path.GetFileName(file.Name));
        return await SaveVerified(stream, file.Size, expected, target, progress, cancel);
    }
    /// <summary>ストリームの中身をファイルに書き、大きさと SHA-256 が合ったときだけ残す。</summary>
    /// <param name="source">中身</param>
    /// <param name="size">あるはずの大きさ（0 なら確かめない）</param>
    /// <param name="sha256">あるはずの SHA-256（16 進）</param>
    /// <param name="target">置くパス</param>
    /// <param name="progress">進み（0〜1）</param>
    /// <param name="cancel">やめるときの合図</param>
    /// <returns>置いたファイルのパス（<paramref name="target"/>）。</returns>
    /// <exception cref="InvalidDataException">大きさか SHA-256 が合わない（ファイルは残さない）</exception>
    /// <remarks>"target.part" に書いてから、合ったときだけ <paramref name="target"/> へ移す（同じ名前があれば上書き）。</remarks>
    internal static async Task<string> SaveVerified(
        Stream source, long size, string sha256, string target, IProgress<double>? progress, CancellationToken cancel) {
        string part = target + ".part";
        try {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None)) {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0) {
                    await to.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (size > 0)
                        progress?.Report(Math.Min(1, (double)done / size));
                }
            }
            string got = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (size > 0 && done != size || !string.Equals(got, sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T(
                    $"ダウンロードした {Path.GetFileName(target)} が、リリースのものと合いません（SHA-256 か大きさが違います）。使わずに消しました。",
                    $"The downloaded {Path.GetFileName(target)} does not match the release (its SHA-256 or size differs). It was deleted, not used."));
            System.IO.File.Move(part, target, true);
            return target;
        } finally {
            try {
                System.IO.File.Delete(part);
            } catch (IOException) { }
        }
    }
    /// <summary>落としたファイルに「インターネットから来た」印を付ける（Windows。SmartScreen がふつうどおり確かめる）。</summary>
    /// <param name="path">ファイル</param>
    /// <param name="url">取ってきたアドレス</param>
    internal static void MarkFromInternet(string path, string url) {
        if (!OperatingSystem.IsWindows())
            return;
        try {
            System.IO.File.WriteAllText(path + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }
    /// <summary>Windows：新しいインストーラーを落として、印を付けて起動する（利用者がいつもどおり進める）。</summary>
    /// <param name="release">新しいバージョン</param>
    /// <param name="progress">ダウンロードの進み（0〜1）</param>
    /// <param name="cancel">やめるときの合図</param>
    /// <exception cref="InvalidOperationException">リリースにインストーラーがないとき。</exception>
    /// <exception cref="InvalidDataException">SHA-256 がない、または合わないとき。</exception>
    /// <exception cref="OperationCanceledException">やめたとき（落としたものは消す）。</exception>
    /// <remarks>前の更新で落としたフォルダは先に消す。今回のインストーラーは、エミュレータを閉じたあとに動くので残す。</remarks>
    internal static async Task StartInstallerAsync(
        Release release, IProgress<double>? progress, CancellationToken cancel) {
        var file = release.File(WindowsSetup)
            ?? throw new InvalidOperationException(L.T("このリリースにはインストーラーがありません。", "This release has no installer."));
        // The installers of earlier updates (this user's temp folder on Windows) go first;
        // this one stays, as it runs after the emulator has closed.
        // 前の更新のインストーラー（Windows は利用者ごとの一時フォルダ）は消す。
        // 今回のものは、エミュレータを閉じたあとに動くので残す。
        if (OperatingSystem.IsWindows())
            foreach (var old in Directory.EnumerateDirectories(Path.GetTempPath(), DownloadFolderPrefix + "*"))
                DeleteFolder(old);
        string folder = NewDownloadFolder(), path;
        try {
            path = await DownloadAsync(release, file, folder, progress, cancel);
        } catch {
            DeleteFolder(folder);
            throw;
        }
        // Closed just as the download ended: the installer is not started.
        // ダウンロードが終わったところで更新のウィンドウが閉じられたら、インストーラーは起動しない。
        if (cancel.IsCancellationRequested) {
            DeleteFolder(folder);
            cancel.ThrowIfCancellationRequested();
        }
        MarkFromInternet(path, file.Url);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
    /// <summary>Linux：新しい tar.gz と、そのタグの install.sh を落として、今のフォルダに上書きで入れる。</summary>
    /// <param name="release">新しいバージョン</param>
    /// <param name="programFolder">プログラムのフォルダ（～/pockecom/Emulator）</param>
    /// <param name="progress">ダウンロードの進み（0〜1）</param>
    /// <param name="cancel">やめるときの合図（ダウンロードのあいだだけ使う）</param>
    /// <returns>install.sh の出力</returns>
    /// <exception cref="InvalidOperationException">install.sh が失敗した、またはリリースに Linux 用のファイルがない</exception>
    /// <exception cref="InvalidDataException">SHA-256 がない、または合わないとき。</exception>
    /// <remarks>
    /// install.sh には POCKECOM_HOME（<paramref name="programFolder"/> の親）と E500_LANG（表示中の言語）を渡す。
    /// 落としたものは、終わったら（失敗しても）消す。
    /// </remarks>
    internal static async Task<string> RunInstallScriptAsync(
        Release release, string programFolder, IProgress<double>? progress, CancellationToken cancel) {
        var file = release.File(LinuxArchive)
            ?? throw new InvalidOperationException(L.T(
                "このリリースには Linux 用のファイルがありません。",
                "This release has no Linux file."));
        string folder = NewDownloadFolder();
        try {
            string archive = await DownloadAsync(release, file, folder, progress, cancel);
            // The script of the same release, as the one-line install fetches it (that one from main).
            string script = Path.Combine(folder, "install.sh");
            string scriptUrl = $"https://raw.githubusercontent.com/{Repository}/{release.Tag}/install.sh";
            using (var http = Client(TimeSpan.FromSeconds(60)))
                await System.IO.File.WriteAllTextAsync(script, await http.GetStringAsync(scriptUrl, cancel), cancel);
            var start = new ProcessStartInfo("/bin/sh") {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in (string[])[script, "--emulator", archive])
                start.ArgumentList.Add(arg);
            string? home = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(programFolder));
            start.Environment["POCKECOM_HOME"] = home;
            start.Environment["E500_LANG"] = L.En ? "en" : "ja";
            using var process = Process.Start(start) ?? throw new InvalidOperationException("/bin/sh");
            var output = new StringBuilder();
            var reads = new[] { process.StandardOutput, process.StandardError }
                .Select(reader => CollectLines(reader, output))
                .ToArray();
            await process.WaitForExitAsync();
            await Task.WhenAll(reads);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(L.T(
                    "更新できませんでした（install.sh が失敗しました）。\n",
                    "The update failed (install.sh failed).\n") + output.ToString().Trim());
            return output.ToString().Trim();
        } finally {
            DeleteFolder(folder);
        }
    }
    /// <summary>ストリームの行を、終わるまで output に足す（標準出力と標準エラーが同時に書くので lock する）。</summary>
    /// <param name="reader">読むストリーム（標準出力か標準エラー）。</param>
    /// <param name="output">行を足す先。</param>
    /// <returns>ストリームが終わると終わるタスク。</returns>
    static async Task CollectLines(StreamReader reader, StringBuilder output) {
        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
            lock (output)
                output.AppendLine(line);
    }
    /// <summary>フォルダを中身ごと消す（使用中などで消せなければそのまま）。</summary>
    /// <param name="folder">消すフォルダ。</param>
    static void DeleteFolder(string folder) {
        try {
            Directory.Delete(folder, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
