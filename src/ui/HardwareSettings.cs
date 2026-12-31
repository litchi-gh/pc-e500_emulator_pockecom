// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
namespace PokeCom;

// What the main window shows: everything, the case alone with no window frame
// around it, or the glass alone. A double-click on the case steps through them.
/// <summary>メインウィンドウの表示（ダブルクリックで順に切り替わる）。</summary>
internal enum WindowView
{
    /// <summary>タイトル・ボタン・案内・ステータスを含む、いつもの表示。</summary>
    Normal,
    /// <summary>ウィンドウの枠や帯のない、本体の絵だけ。</summary>
    Body,
    /// <summary>本体の絵もない、LCD の部分だけ。</summary>
    Screen
}

/// <summary>CE-126P の印字の送り先：USB のサーマルプリンタ（ESC/POS で直接）か、Windows のプリンタ。</summary>
/// <param name="Kind">種類（Usb か Windows）</param>
/// <param name="Id">USB なら機器のパス、Windows ならプリンタの名前</param>
/// <param name="Name">表示する名前</param>
internal sealed partial record PrintTarget(string Kind, string Id, string Name)
{
    /// <summary><see cref="Kind"/> の値：USB のサーマルプリンタ、Windows のプリンタ（Linux では CUPS のプリンタも）。</summary>
    internal const string Usb = "usb", Windows = "windows";
    /// <summary>一覧に出す名前。</summary>
    /// <value>"USB サーマルプリンタ: 名前" か "プリンタ: 名前"（表示中の言語）。</value>
    internal string Label => Kind == Usb
        ? L.T($"USB サーマルプリンタ: {Name}", $"USB thermal printer: {Name}")
        : L.T($"プリンタ: {Name}", $"Printer: {Name}");
    /// <summary>一覧に出す名前（<see cref="Label"/>）。</summary>
    /// <returns><see cref="Label"/> と同じ文字。</returns>
    public override string ToString() => Label;
}

// CardPath names the RAM card image file in the slot ("" for an empty slot).
// The file's size is the card's capacity.
/// <summary>ハードウェアと外観の設定（state/settings.json に保存する）。</summary>
/// <param name="InternalKB">内蔵 RAM の容量（KB）</param>
/// <param name="CardPath">RAM カードのイメージファイル（空ならカードなし）</param>
/// <param name="DiskEnabled">CE-140F を接続するか</param>
/// <param name="DiskReadOnly">CE-140F を書き込み禁止にするか</param>
/// <param name="DiskFolder">CE-140F として使うフォルダ</param>
/// <param name="Muted">消音するか</param>
/// <param name="Volume">音量（0〜100）</param>
/// <param name="LcdDotLines">LCD をリアル表示（ドットの間をあける）にするか（名前は以前の「ドット間の線」のまま）</param>
/// <param name="Appearance">外観（型番。選べるものは Appearances。Auto なら開いた ROM に合わせる）</param>
/// <param name="Language">表示言語（ja か en）</param>
/// <param name="PrinterConnected">CE-126P を接続するか</param>
/// <param name="LcdContrast">LCD のコントラスト（0〜100、50 が既定）</param>
/// <param name="View">ウィンドウの表示（通常・本体だけ・画面だけ）</param>
/// <param name="ViewZoom">本体だけ・画面だけの表示の拡大率（0 なら通常の表示から決める）</param>
/// <param name="ViewLeft">本体だけ・画面だけの表示のウィンドウの左端（画面の座標）</param>
/// <param name="ViewTop">同じく上端</param>
/// <param name="CheckUpdates">起動時に新しいバージョンを確認するか（1日に1回まで）</param>
/// <param name="UpdateCheckedAt">最後に新しいバージョンを確認した時刻（UTC）</param>
/// <param name="SkippedUpdate">「このバージョンは通知しない」にしたバージョンのタグ</param>
/// <param name="PrintTo">CE-126P の印字を送るプリンタ（null なら送らない）</param>
/// <param name="RomFile">「ROMを開く」で最後に開いた ROM（空なら rom フォルダから選ぶ）</param>
/// <param name="AutoPowerOff">本体の自動電源 OFF（放っておくと約10分で切れる）を働かせるか</param>
/// <param name="LcdAfterimage">LCD の残像（点いた・消えたドットを数コマかけて変える、フレーム補完）を使うか</param>
/// <param name="LoadRun">「プログラム読込」で BAS を読み込んだあと、そのまま実行するか（ファイルを選ぶウィンドウのチェック）</param>
/// <param name="Theme">見た目のテーマ（System は Windows に合わせる、Light、Dark）</param>
/// <param name="TopMost">メインウィンドウを常にほかのウィンドウより手前に出すか</param>
/// <param name="LcdAfterimageReal">残像を、見やすい残像（フレーム補完）ではなく、実機に近い残像にするか</param>
/// <param name="TapeAutoLoad">「プログラム読込」で WAV を選んだら、テープを入れたうえで CLOAD（CLOAD M）を打つか（false ならテープを入れるだけ）</param>
/// <param name="LoadFolder">「プログラム読込」で最後に開いたフォルダ（空なら CE-140F のフォルダ）</param>
/// <param name="LoadRunBasic">「読み込んだら実行する」とき、BASIC のプログラムを RUN するか</param>
/// <param name="LoadCallCode">「読み込んだら実行する」とき、機械語を CALL するか</param>
/// <param name="LoadAskCall">CALL する番地が推定のとき、先に聞くか</param>
/// <param name="Rotation">本体の絵を右へ回す角度（0・90・180・270 度）</param>
internal sealed record HardwareSettings(
    int InternalKB = 32,
    string CardPath = "",
    bool DiskEnabled = true,
    bool DiskReadOnly = false,
    string DiskFolder = "",
    bool Muted = false,
    int Volume = 50,
    bool LcdDotLines = false,
    string Appearance = HardwareSettings.Auto,
    string Language = "",
    bool PrinterConnected = true,
    int LcdContrast = LcdGlass.DefaultContrast,
    WindowView View = WindowView.Normal,
    float ViewZoom = 0,
    int ViewLeft = 0,
    int ViewTop = 0,
    bool CheckUpdates = true,
    DateTime UpdateCheckedAt = default,
    string SkippedUpdate = "",
    PrintTarget? PrintTo = null,
    string RomFile = "",
    bool AutoPowerOff = true,
    bool LcdAfterimage = true,
    bool LoadRun = false,
    string Theme = "System",
    bool TopMost = false,
    bool LcdAfterimageReal = false,
    bool TapeAutoLoad = true,
    string LoadFolder = "",
    bool LoadRunBasic = true,
    bool LoadCallCode = true,
    bool LoadAskCall = true,
    int Rotation = 0)
{
    /// <summary>選べる RAM の容量（KB）。機種ごとの一覧と直し方は RamSizes。</summary>
    internal static int[] Sizes => RamSizes.Sizes;
    /// <summary>機種に合う内蔵 RAM の容量の一覧（RamSizes.InternalSizes）。</summary>
    /// <param name="standardKB">機種の標準の内蔵 RAM の容量（KB。E650・U6000 は 64、ほかは 32）。</param>
    /// <returns>選べる容量（KB）。標準が 64KB なら 64・128・256、ほかは <see cref="Sizes"/>。</returns>
    internal static int[] InternalSizes(int standardKB) => RamSizes.InternalSizes(standardKB);
    /// <summary>機種に合わない内蔵 RAM の容量を、その機種の標準の容量にする（RamSizes.CoerceInternal）。</summary>
    /// <param name="standardKB">機種の標準の内蔵 RAM の容量（KB）。</param>
    /// <param name="kb">設定の容量（KB）。</param>
    /// <returns>合っていれば <paramref name="kb"/>、合わなければ <paramref name="standardKB"/>。</returns>
    internal static int CoerceInternal(int standardKB, int kb) => RamSizes.CoerceInternal(standardKB, kb);
    /// <summary>開いた ROM に外観を合わせる設定値。</summary>
    internal const string Auto = "Auto";
    /// <summary>選べる外観（型番）。</summary>
    internal static readonly string[] Appearances = PocketLayout.Looks.Select(l => l.Model).ToArray();
    /// <summary>選べるテーマ：システムに合わせる・ライト・ダーク。</summary>
    internal static readonly string[] Themes = ["System", "Light", "Dark"];
    /// <summary>設定ファイルを読む（なければ既定の設定）。古い値や受け付けない値は直し、JSON として読めなければ例外。</summary>
    /// <param name="path">設定ファイル</param>
    /// <returns>読んで直した設定。ファイルがなければ <see cref="Defaults"/>。</returns>
    /// <exception cref="InvalidDataException">ファイルの中身が null（"null" だけ）のとき。</exception>
    /// <exception cref="JsonException">JSON として読めないとき。</exception>
    /// <remarks>読めないファイルを既定の設定で置き換えるときは <see cref="LoadOrReset"/> を使う。開けないときの <see cref="IOException"/> もそのまま出る。</remarks>
    // With no file yet (the first start) the language is Windows' own, as with a stored one this build does not know.
    // 初めての起動（ファイルなし）では、表示言語を Windows の言語にする。
    internal static HardwareSettings Load(string path) {
        if (!File.Exists(path))
            return Defaults;
        var settings = JsonSerializer.Deserialize<HardwareSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException(L.T("設定ファイルが不正です。", "The settings file is invalid."));
        if (string.IsNullOrWhiteSpace(settings.Appearance))
            settings = settings with {
                Appearance = Auto
            };
        // The PC-E500PJ is called by its model number now, PC-E500BL(PJ).
        // PC-E500PJ は型番の PC-E500BL(PJ) に名前を変えた。
        if (settings.Appearance == "PC-E500PJ")
            settings = settings with {
                Appearance = "PC-E500BL(PJ)"
            };
        if (string.IsNullOrWhiteSpace(settings.CardPath))
            settings = settings with {
                CardPath = ""
            };
        if (string.IsNullOrWhiteSpace(settings.RomFile))
            settings = settings with {
                RomFile = ""
            };
        if (!L.Codes.Contains(settings.Language))
            settings = settings with {
                Language = L.Default
            };
        // A file from before the contrast setting takes the parameter's default; one out of range, the same.
        // コントラストのない古い設定ファイルは既定値になる。範囲外の値も既定値にする。
        if (settings.LcdContrast < 0 || settings.LcdContrast > 100)
            settings = settings with {
                LcdContrast = LcdGlass.DefaultContrast
            };
        // A check time in the future (a clock once set wrong) would hold off the daily check until then.
        // 未来の確認時刻（一度だけ時計がずれていたなど）は、その時まで毎日の確認を止めてしまうので捨てる。
        if (settings.UpdateCheckedAt > DateTime.UtcNow.AddDays(1))
            settings = settings with {
                UpdateCheckedAt = default
            };
        // A view this build does not know, or a zoom that is no number, starts normal.
        // 知らない表示や、数でない拡大率は、通常の表示から始める。
        if (!Enum.IsDefined(settings.View) || !float.IsFinite(settings.ViewZoom) || settings.ViewZoom < 0)
            settings = settings with {
                View = WindowView.Normal,
                ViewZoom = 0
            };
        // A value this build does not take (one a newer build wrote, or one edited by
        // hand) goes back to its default alone; the rest of the file is kept.
        // このバージョンで受け付けない値（新しいバージョンが書いたものや、手で書いたもの）は、
        // その項目だけ既定値にする（ほかの項目は残す）。
        if (!Sizes.Contains(settings.InternalKB))
            settings = settings with {
                InternalKB = 32
            };
        if (settings.Volume < 0 || settings.Volume > 100)
            settings = settings with {
                Volume = 50
            };
        if (settings.Appearance != Auto && !Appearances.Contains(settings.Appearance))
            settings = settings with {
                Appearance = Auto
            };
        if (!Themes.Contains(settings.Theme))
            settings = settings with {
                Theme = "System"
            };
        if (settings.Rotation is not (0 or 90 or 180 or 270))
            settings = settings with {
                Rotation = 0
            };
        return settings;
    }
    // A settings file that cannot be read stopped the program at every start until
    // the user found and deleted it by hand. Its content is now set aside beside it
    // and the program starts on the defaults. A file that only could not be opened
    // (held by a sync client, no right to read it) is left as it is: the program
    // starts on defaults marked Unread, which are never saved over settings that may be fine.
    // 中身の壊れた設定ファイルは別名で残し、既定の設定で始める。開けないだけのファイル（同期中、権限がないなど）は
    // そのまま残し、Unread の印を付けた既定の設定で始める（よい設定を上書きしないよう、その設定は保存しない）。
    /// <summary>設定ファイルを読む。中身が壊れていれば、ファイルを別名（.bad-日時）で残し、既定の設定にする。</summary>
    /// <param name="path">設定ファイル</param>
    /// <param name="problem">中身が壊れていたときの理由（なければ null）</param>
    /// <param name="kept">壊れたファイルを残した名前（残せなかった、または壊れていなければ null）</param>
    /// <returns>読んだ設定。壊れていれば <see cref="Defaults"/>。</returns>
    /// <remarks>
    /// 起動時に呼ぶ。中身が壊れているとき（<see cref="JsonException"/>、<see cref="InvalidDataException"/>、<see cref="NotSupportedException"/>）だけ既定にする。
    /// 開けないだけのとき（<see cref="IOException"/> など）は、良い設定を既定の設定で上書きしないよう、例外がそのまま出る。
    /// </remarks>
    internal static HardwareSettings LoadOrReset(string path, out string? problem, out string? kept) {
        problem = kept = null;
        try {
            return Load(path);
        } catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException) {
            problem = ex.Message;
            string aside = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try {
                File.Move(path, aside, true);
                kept = aside;
            } catch (Exception) { }
            return Defaults;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            problem = ex.Message;
            return Defaults with {
                Unread = true
            };
        }
    }
    /// <summary>起動時に設定ファイルを開けなかったか（既定の設定で動いていて、保存しない）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Unread {
        get; init;
    }
    /// <summary>設定ファイルを読めなかったことを、起動時に知らせる文。</summary>
    /// <param name="problem"><see cref="LoadOrReset"/> の problem。</param>
    /// <param name="kept"><see cref="LoadOrReset"/> の kept。</param>
    /// <param name="unread">設定の <see cref="Unread"/>。</param>
    /// <returns>知らせる文（表示中の言語）。</returns>
    internal static string StartNote(string problem, string? kept, bool unread) => unread
        ? L.T(
            "設定ファイル（state/settings.json）を開けないため、既定の設定で起動します。ファイルは上書きしないよう、このあいだに変えた設定は保存しません。開けるようになってから（同期の完了など）起動し直してください。\n",
            "The settings file (state/settings.json) cannot be opened, so the emulator starts with the default settings. Not to write over the file, settings changed meanwhile are not saved. Start again once it can be opened (after syncing, for example).\n") + problem
        : L.T(
            "設定ファイルを読めなかったため、既定の設定で起動します。\n",
            "The settings file could not be read, so the emulator starts with the default settings.\n") + problem + "\n\n"
            + (kept is not null
                ? L.T("元のファイルは別名で残しました: ", "The file was kept under another name: ") + kept
                : L.T(
                    "元のファイルを別名にできませんでした。次に設定を保存すると上書きされます。",
                    "The file could not be renamed; it will be overwritten when the settings are next saved."));
    /// <summary>「読み込んだら実行する」ときの、種類ごとの動作。</summary>
    internal ProgramLoader.RunKinds LoadKinds => new(LoadRunBasic, LoadCallCode, LoadAskCall);
    /// <summary>既定の設定（表示言語は Windows の言語）。</summary>
    internal static HardwareSettings Defaults => new() { Language = L.Default };
    // One options object: a new one each time rebuilt the serializer's metadata on every save.
    /// <summary>保存の形（字下げする）。</summary>
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    /// <summary>設定ファイルに書く（<see cref="Unread"/> なら書かない）。</summary>
    /// <remarks>一時ファイルに書いてから置き換える（AtomicFile）。書けなければ例外がそのまま出る。</remarks>
    /// <param name="path">設定ファイル（state/settings.json）。</param>
    internal void Save(string path) {
        if (!Unread)
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, Indented));
    }
}
