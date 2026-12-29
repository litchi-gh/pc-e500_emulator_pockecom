// SPDX-License-Identifier: GPL-2.0-or-later
using System.Text.Json;
namespace PokeCom;

// A binding is the machine's key by its name in Keyboard.Matrix, with SHIFT+ or
// CTRL+ in front for a key pressed with one of them ("UP", "SPACE", "SHIFT+A").
/// <summary>プリセット1つ：名前と、操作（GamePad の操作の名前）ごとの本体のキー（"UP"、"SHIFT+A" など）。</summary>
internal sealed class PadPreset
{
    /// <summary>プリセットの名前（一覧に出す名前。設定の中で重ならない）。</summary>
    public string Name { get; set; } = "";
    /// <summary>操作の名前（"Up"、"A"、"Button3" など）から、本体のキーの割り当て（"UP"、"SHIFT+A" など）への表。</summary>
    public Dictionary<string, string> Map { get; set; } = new();
    /// <summary>写しを作る（表も別のものにする）。</summary>
    /// <param name="name">写しの名前（null なら同じ名前）。</param>
    /// <returns>新しいプリセット。</returns>
    internal PadPreset Copy(string? name = null) => new() { Name = name ?? Name, Map = new(Map) };
}

/// <summary>コントローラーの設定（state/controller.json に保存する）。</summary>
internal sealed class PadConfig
{
    /// <summary>コントローラーを使うか。</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>ファイルがあったのに読めず、代わりに既定の設定を使ったか（保存しない。ファイルには書かない）。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool Unread {
        get; set;
    }
    /// <summary>使うコントローラー（PadDevice.Id。"" なら最初に見つかったもの）。</summary>
    public string Device { get; set; } = "";
    /// <summary>使うプリセットの名前。</summary>
    public string Active { get; set; } = "";
    /// <summary>プリセットの一覧。</summary>
    public List<PadPreset> Presets { get; set; } = new();

    // A DirectInput pad's buttons are numbers, and which number sits where differs
    // from maker to maker; the window learns it by asking for each place in turn.
    /// <summary>DirectInput のパッドの、絵の位置（PadLayout.Positions）ごとのボタンの番号。パッドの VID:PID ごと。</summary>
    public Dictionary<string, Dictionary<string, int>> Layouts { get; set; } = new();

    /// <summary>今使うプリセット（名前が見つからなければ最初のもの）。</summary>
    internal PadPreset Current => Presets.FirstOrDefault(p => p.Name == Active) ?? Presets[0];
    /// <summary>深い写しを作る（設定ウィンドウが、編集する分と渡す分を元と分けるため）。<see cref="Unread"/> は写さない。</summary>
    /// <returns>プリセットとボタンの位置の表も別のものにした写し。</returns>
    internal PadConfig Copy() => new() {
        Enabled = Enabled,
        Device = Device,
        Active = Active,
        Presets = Presets.Select(p => p.Copy()).ToList(),
        Layouts = Layouts.ToDictionary(x => x.Key, x => new Dictionary<string, int>(x.Value))
    };
    /// <summary>ボタンの位置を覚える名前（joy:VID:PID[:番号] の VID:PID。XInput は null）。</summary>
    /// <param name="device">コントローラー（null なら null を返す）。</param>
    /// <returns>"VID:PID"。DirectInput でないか、Id の形が違えば null。</returns>
    internal static string? LayoutKey(PadDevice? device) =>
        device is { Kind: PadKind.DirectInput } && device.Id.Split(':') is { Length: >= 3 } idParts
            ? $"{idParts[1]}:{idParts[2]}"
            : null;
    // Most DirectInput pads number the face buttons left, bottom, right, top and the
    // shoulders LB, RB, LT, RT. ELECOM's go X, Y, A, B: left, top, bottom, right.
    /// <summary>よくある並び（1 左・2 下・3 右・4 上、5〜8 肩、9・10 中央、11・12 スティック押し込み、13 中央下）。</summary>
    /// <returns>位置の名前（<see cref="PadLayout.Positions"/>）からボタンの番号への新しい表。</returns>
    internal static Dictionary<string, int> StandardLayout() => new() {
        ["Left"] = 1, ["Bottom"] = 2, ["Right"] = 3, ["Top"] = 4,
        ["LB"] = 5, ["RB"] = 6, ["LT"] = 7, ["RT"] = 8,
        ["Back"] = 9, ["Start"] = 10, ["LS"] = 11, ["RS"] = 12, ["Home"] = 13
    };
    /// <summary>ELECOM の USB ベンダー ID（レイアウトの名前 VID:PID の先頭）。</summary>
    const string ElecomVendorPrefix = "056E:";
    /// <summary>パッドのボタンの位置：位置合わせしたもの、なければメーカーの並び、なければよくある並び。</summary>
    /// <param name="device">コントローラー（XInput や null なら、よくある並び）。</param>
    /// <returns>位置の名前からボタンの番号への表。位置合わせしたものは <see cref="Layouts"/> の表そのもの（写しではない）。</returns>
    internal Dictionary<string, int> LayoutFor(PadDevice? device) {
        if (LayoutKey(device) is not string key)
            return StandardLayout();
        if (Layouts.TryGetValue(key, out var learned))
            return learned;
        var layout = StandardLayout();
        if (key.StartsWith(ElecomVendorPrefix, StringComparison.OrdinalIgnoreCase)) {
            layout["Left"] = 1;
            layout["Top"] = 2;
            layout["Bottom"] = 3;
            layout["Right"] = 4;
        }
        return layout;
    }

    /// <summary>割り当ての文字（"SHIFT+A" など）を、本体のキーコードと一緒に押す SHIFT・CTRL（なければ -1）にする。</summary>
    /// <param name="binding">割り当ての文字（"UP"、"SHIFT+A"、"CTRL+C" など。キーの名前は Keyboard.Codes のもの）。</param>
    /// <param name="code">本体のキーコード（読めなければ 0）。</param>
    /// <param name="modifier">一緒に押す SHIFT か CTRL のキーコード（なければ -1）。</param>
    /// <returns>読めたか（知らないキーなら false）</returns>
    internal static bool Parse(string binding, out int code, out int modifier) {
        modifier = -1;
        code = -1;
        string key = binding;
        if (key.StartsWith("SHIFT+", StringComparison.Ordinal) && key.Length > 6) {
            modifier = Keyboard.Codes["SHIFT"];
            key = key[6..];
        } else if (key.StartsWith("CTRL+", StringComparison.Ordinal) && key.Length > 5) {
            modifier = Keyboard.Codes["CTRL"];
            key = key[5..];
        }
        return Keyboard.Codes.TryGetValue(key, out code);
    }
    /// <summary>割り当てを作る（modifier は "" か SHIFT か CTRL）。</summary>
    /// <param name="modifier">一緒に押すキーの名前（"" なら付けない）。</param>
    /// <param name="key">本体のキーの名前。</param>
    /// <returns>"SHIFT+A" や "UP" の形の文字。</returns>
    internal static string Binding(string modifier, string key) => modifier.Length > 0 ? modifier + "+" + key : key;

    // Two to start from: games on the machine are driven by the cursor keys or by
    // 2/4/6/8. A DirectInput pad's buttons have no fixed layout; the first two
    // get SPACE and ENTER, as A and B do.
    /// <summary>最初に用意するプリセット（テンキー・カーソルキー。最初のものが既定）。</summary>
    /// <returns>新しいプリセットの一覧（名前は表示中の言語）。</returns>
    internal static List<PadPreset> Builtin() {
        // 十字キーと左スティックに4方向のキーを、A・B・Start・Back・Button1・Button2 に決まったキーを割り当て、rest で足す・上書きする。
        static PadPreset Make(
            string name, string up, string down, string left, string right, params (string, string)[] rest) {
            var map = new Dictionary<string, string> {
                ["Up"] = up, ["Down"] = down, ["Left"] = left, ["Right"] = right,
                ["LStickUp"] = up, ["LStickDown"] = down, ["LStickLeft"] = left, ["LStickRight"] = right,
                ["A"] = "SPACE", ["B"] = "ENTER", ["Start"] = "ENTER", ["Back"] = "ON/BRK",
                ["Button1"] = "SPACE", ["Button2"] = "ENTER"
            };
            foreach (var (control, key) in rest)
                map[control] = key;
            return new() {
                Name = name, Map = map
            };
        }
        // The number keys first: they are the default.
        return [
            Make(L.T(BuiltinNames[0].Ja,BuiltinNames[0].En),"8","2","4","6",("X","5"),("Y","0"),("Button3","5"),("Button4","0")),
            Make(L.T(BuiltinNames[1].Ja,BuiltinNames[1].En),"UP","DOWN","LEFT","RIGHT",("X","SHIFT"),("Y","2ndF")),
        ];
    }
    /// <summary>最初に用意するプリセットの名前（日本語と英語）。</summary>
    internal static readonly (string Ja, string En)[] BuiltinNames = [
        ("テンキー 2・4・6・8", "Number keys 2/4/6/8"),
        ("カーソルキー", "Cursor keys")];
    /// <summary>既定の設定（最初に用意するプリセットを持ち、最初のものを使う）。</summary>
    /// <returns>新しい設定。</returns>
    internal static PadConfig Defaults() {
        var list = Builtin();
        return new() {
            Presets = list, Active = list[0].Name
        };
    }

    // The file keeps the name in the language it was made in; the two presets that
    // come with the emulator are shown in the language now in use. A preset the
    // user has already given that name is left alone.
    /// <summary>最初に用意したプリセットの名前を今の表示言語にする（もう一方の言語の名前のものだけ。同じ名前がすでにあれば変えない）。</summary>
    /// <returns>この設定そのもの（続けて呼べるように）。</returns>
    internal PadConfig NameBuiltins() {
        foreach (var (ja, en) in BuiltinNames) {
            string want = L.T(ja, en), other = L.En ? ja : en;
            if (Presets.Any(p => p.Name == want))
                continue;
            if (Presets.FirstOrDefault(p => p.Name == other) is not { } preset)
                continue;
            preset.Name = want;
            if (Active == other)
                Active = want;
        }
        return this;
    }

    /// <summary>読み込んだ値を直す：プリセットがなければ既定のものにし、名前が重なるものと空のもの、知らないキーの割り当てを除く。</summary>
    /// <remarks><see cref="Load"/> が読んだあとに呼ぶ。プリセットが1つも残らなければ最初に用意するものにし、使うプリセットがなければ最初のものにする。</remarks>
    /// <returns>この設定そのもの（続けて呼べるように）。</returns>
    internal PadConfig Repair() {
        Presets ??= new();
        Device ??= "";
        Active ??= "";
        Layouts = (Layouts ?? new())
            .Where(x => x.Key is not null && x.Value is not null)
            .ToDictionary(x => x.Key, x => ValidButtons(x.Value));
        var names = new HashSet<string>();
        var kept = new List<PadPreset>();
        foreach (var p in Presets) {
            if (p is null || string.IsNullOrWhiteSpace(p.Name) || !names.Add(p.Name.Trim()))
                continue;
            p.Name = p.Name.Trim();
            p.Map = (p.Map ?? new())
                .Where(x => x.Key is not null && x.Value is not null && Parse(x.Value, out _, out _))
                .ToDictionary(x => x.Key, x => x.Value);
            kept.Add(p);
        }
        Presets = kept.Count > 0 ? kept : Builtin();
        if (!Presets.Any(p => p.Name == Active))
            Active = Presets[0].Name;
        return this;
    }
    /// <summary>位置ごとのボタンの番号から、名前のないものと 1〜32 の外のものを除く。</summary>
    /// <param name="layout">読み込んだ表。</param>
    /// <returns>正しいものだけの新しい表。</returns>
    static Dictionary<string, int> ValidButtons(Dictionary<string, int> layout) =>
        layout.Where(p => p.Key is not null && p.Value is >= 1 and <= 32).ToDictionary(p => p.Key, p => p.Value);
    /// <summary>設定ファイルを読む（なければ既定。壊れていれば別名で残して既定）。</summary>
    /// <remarks>
    /// JSON として読めなければ、ファイルを「元の名前.bad-日時」に移して既定にする（呼んだ側が起動時に知らせる）。
    /// 別名にできなければ、利用者のプリセットのただ1つの写しなので上書きもしない（<see cref="Unread"/>）。
    /// 今は開けないだけ（ロック中、同期の途中）ならファイルはそのままにし、<see cref="Unread"/> を立てた既定の設定を返す
    /// （呼んだ側は上書き保存しないこと）。
    /// </remarks>
    /// <param name="path">設定ファイル（state/controller.json）。</param>
    /// <param name="problem">壊れていたときの理由（なければ null）。</param>
    /// <param name="kept">壊れたファイルを残した名前（別名にできなければ null）。</param>
    /// <returns>読んで直した設定（上の場合は既定）。</returns>
    internal static PadConfig Load(string path, out string? problem, out string? kept) {
        problem = kept = null;
        if (!File.Exists(path))
            return Defaults();
        try {
            return (JsonSerializer.Deserialize<PadConfig>(File.ReadAllText(path)) ?? Defaults()).Repair();
        } catch (JsonException e) {
            problem = e.Message;
            string aside = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try {
                File.Move(path, aside, true);
                kept = Path.GetFileName(aside);
            } catch (Exception) { }
            var defaults = Defaults();
            defaults.Unread = kept is null;
            return defaults;
        }
        // A file that cannot be read now (locked, not synced yet) is left as it is; the emulator still starts.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            var defaults = Defaults();
            defaults.Unread = true;
            return defaults;
        }
    }
    /// <summary>保存の形：字下げし、日本語などをそのまま書く。</summary>
    static readonly JsonSerializerOptions Indented = new() {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    /// <summary>設定ファイルに書く（一時ファイルに書いてから置き換える、AtomicFile）。</summary>
    /// <param name="path">設定ファイル（state/controller.json）。</param>
    internal void Save(string path) => AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, Indented));
    /// <summary>保存するときと同じ形の JSON の文字。</summary>
    internal string Json => JsonSerializer.Serialize(this, Indented);
}
