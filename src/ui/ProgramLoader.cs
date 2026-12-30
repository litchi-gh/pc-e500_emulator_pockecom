// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>
/// 「プログラム読込」：BASIC と機械語（BIN・Intel HEX）のファイルを本体に読み込み、WAV はカセットのテープとして入れる。機械語エリアの確保も行う。
/// </summary>
/// <param name="getCore">今の本体（なければ null）</param>
/// <param name="input">キー入力</param>
/// <param name="paused">一時停止中か</param>
/// <param name="driveFolder">CE-140F のフォルダ</param>
/// <param name="notify">メッセージを知らせる</param>
/// <param name="refreshed">メモリを書き換えたあと、画面を更新する</param>
/// <param name="ask">はい・いいえを聞く（タイトル、質問、取り消しも選べるか）</param>
/// <param name="askText">1 行を聞く（タイトル、質問、初めの値。やめたら null）</param>
/// <param name="cassette">本体のカセット（WAV をテープとして入れる）</param>
/// <param name="tapeAuto">WAV を入れたあと、CLOAD（CLOAD M）を打つか</param>
/// <remarks>
/// MainWindow が1つ持ち、UI のスレッドから使う。読み込みは1つずつ：機械語エリアの確保を待つ BIN は
/// <see cref="Finish"/>（コマごとに呼ぶ）が確保のあとで書き込む。
/// </remarks>
internal sealed class ProgramLoader(
    Func<Core?> getCore,
    IKeyInput input,
    Func<bool> paused,
    Func<string> driveFolder,
    Action<string> notify,
    Action refreshed,
    Func<string, string, bool, Task<ProgramLoader.Answer>> ask,
    Func<string, string, string, Task<string?>> askText,
    Cassette cassette,
    Func<bool> tapeAuto)
{
    /// <summary>質問の答え。</summary>
    /// <remarks><c>Cancel</c> は「取り消し」も選べる質問のときだけ返る。</remarks>
    internal enum Answer
    {
        Yes, No, Cancel
    }
    /// <summary>「読み込んだら実行する」ときの、種類ごとの動作（「設定」）。</summary>
    /// <param name="Basic">BASIC のプログラムは RUN する</param>
    /// <param name="Code">機械語は CALL する</param>
    /// <param name="AskGuessedCall">CALL する番地が推定なら、先に聞く</param>
    internal readonly record struct RunKinds(bool Basic, bool Code, bool AskGuessedCall);
    /// <summary>今の種類ごとの動作（読み込む前に MainWindow が設定から入れる）。</summary>
    internal RunKinds Kinds {
        get; set;
    } = new(true, true, true);
    // A question is answered, or a program made into tokens, while the machine may change (a ROM or a state
    // dropped on the window meanwhile): what was settled about that machine is not done to the next one.
    // 質問に答えるあいだや BASIC を中間コードにするあいだに、本体が替わることがある（ウィンドウに ROM や状態を落とすなど）。
    // 前の本体について決めたことは、次の本体にはしない。
    /// <summary>読み込みを始めたときの <see cref="Core.Generation"/>。</summary>
    int generation;
    /// <summary>読み込みの途中か（質問の答えや変換を待っている間も）。</summary>
    bool loading;
    /// <summary>読み込みを始めたときと同じ本体か確かめる。</summary>
    /// <param name="core">読み込みを始めたときの本体。</param>
    /// <exception cref="OperationCanceledException">本体が替わったとき。</exception>
    void CheckSame(Core core) {
        if (!ReferenceEquals(getCore(), core) || core.Generation != generation)
            throw new OperationCanceledException(L.T(
                "本体が替わった（ROM の切り替え、状態の読み込み、リセット）ので、読み込みをやめました。",
                "The machine changed (another ROM, a state loaded, a reset), so loading was cancelled."));
    }
    /// <summary>はい・いいえを聞く（答えるあいだに本体が替わったら、読み込みをやめる）。</summary>
    async Task<Answer> AskAbout(Core core, string title, string question, bool cancel) {
        var answer = await ask(title, question, cancel);
        CheckSame(core);
        return answer;
    }
    /// <summary>本体の CPU のクロック（Hz）。確保のあと BASIC キーを押すまで待つ長さ（1秒）に使う。</summary>
    const int CpuHz = 768000;
    // The LCD symbols at e500_symbols(0), as LcdGlass lights them: BUSY while a
    // program runs, RUN or PRO while BASIC is at its prompt.
    // e500_symbols(0) の表示シンボル（LcdGlass と同じ）：プログラムの実行中は BUSY、BASIC の入力待ちは RUN か PRO。
    /// <summary>e500_symbols(0) の BUSY のビットと、RUN・PRO のビット。</summary>
    const int SymbolBusy = 1, SymbolRunOrPro = 2 | 4;
    /// <summary>e500_disk_status の、CE-140F がつながっているビット。</summary>
    const int DiskConnected = 1;
    /// <summary>内蔵 RAM の終わり（次の番地から ROM）。</summary>
    const int InternalRamEnd = 0xc0000;
    /// <summary>内蔵 RAM の終わりのシステムの領域の始まり（機械語エリアはその手前の BFBFF まで）。</summary>
    const int SystemBytesStart = 0xbfc00;
    /// <summary>RAM カードの始まり。</summary>
    const int CardStart = 0x40000;
    /// <summary>機械語エリアについての質問のタイトル。</summary>
    internal static string MachineCodeTitle => L.T("機械語エリア", "Machine-code area");
    /// <summary>実行アドレスについての質問のタイトル。</summary>
    internal static string RunAddressTitle => L.T("実行アドレス", "Run address");
    /// <summary>読み込みをやめたときのメッセージ。</summary>
    static string Cancelled => L.T("読み込みをやめました。", "Loading was cancelled.");
    /// <summary>
    /// 確保が終わるのを待って書き込む BIN（名前、ヘッダー付きの中身（書くものがなければ null）、確保する大きさ、書いたあと打つ命令、
    /// 先に RAM に入れる BASIC のプログラム（.e500 のもの。なければ null））。
    /// </summary>
    (string Name, byte[]? Data, int Size, string? Command, byte[]? Basic)? pendingBin;
    /// <summary>待っている .e500 について、BUSY のあいだ BRK で止めることを知らせたか。</summary>
    bool toldBusy;
    /// <summary>表示シンボルのバイト 0（BUSY・RUN・PRO など）を読む。</summary>
    /// <param name="core">本体。</param>
    /// <returns>e500_symbols(0) の値。</returns>
    static int Symbols(Core core) => Native.e500_symbols(core.Handle, 0);
    /// <summary>プログラムの実行中か（BUSY が点いている）。</summary>
    /// <param name="symbols"><see cref="Symbols"/> の値。</param>
    /// <returns>BUSY が点いていれば <c>true</c>。</returns>
    static bool ProgramRunning(int symbols) => (symbols & SymbolBusy) != 0;
    /// <summary>BASIC の入力待ちか（RUN か PRO が点いている）。</summary>
    /// <param name="symbols"><see cref="Symbols"/> の値。</param>
    /// <returns>RUN か PRO が点いていれば <c>true</c>。</returns>
    static bool AtBasicPrompt(int symbols) => (symbols & SymbolRunOrPro) != 0;
    /// <summary>CALL を打てるか（BASIC の RUN か PRO の表示で、プログラムが動いていない）。</summary>
    /// <param name="core">本体。</param>
    /// <returns>打てれば <c>true</c>（一時停止中は <c>false</c>）。</returns>
    bool CanCall(Core core) {
        int symbols = Symbols(core);
        return !ProgramRunning(symbols) && AtBasicPrompt(symbols) && !paused();
    }
    /// <summary>C-CE を押してから、命令を1行打つ。</summary>
    /// <param name="command">打つ命令（RUN、CALL &amp;H番地 など）。</param>
    void TypeLine(string command) {
        input.Tap(Keyboard.Codes["C-CE"]);
        input.Paste(command + "\n");
    }
    /// <summary>CALL &amp;H番地 の命令。</summary>
    /// <param name="address">CALL する番地（20 ビット）。</param>
    /// <returns>命令の文字。</returns>
    static string CallCommand(int address) => $"CALL &H{address:X5}";
    // With "run after loading", a sure address is CALLed at once; a guess or one of
    // several CALLs is asked about first. Without it, the message says where to CALL.
    // 「読み込んだら実行する」なら、確かな番地はすぐ CALL し、推定や複数の CALL のうちの1つは先に聞く。
    // 実行しないときは、CALL する番地をメッセージで知らせる。
    /// <summary>BIN を書いたあとに CALL する番地（しなければ null）と、知らせる言葉を決める。</summary>
    /// <remarks>番地が推定のときは、実行するかを <c>ask</c> で聞く。</remarks>
    /// <param name="core">本体。</param>
    /// <param name="name">ファイル名（質問とメッセージに使う）。</param>
    /// <param name="file">ファイルの中身（ヘッダーを含む）。</param>
    /// <param name="start">書く先頭の番地。</param>
    /// <param name="length">書くバイト数。</param>
    /// <param name="run">「読み込んだら実行する」か。</param>
    /// <returns>CALL する番地（しないなら null）と、メッセージに足す文（先頭に空白。なければ ""）。</returns>
    async Task<(int? Call, string Note)> RunPlan(Core core, string name, byte[] file, int start, int length, bool run) {
        var located = EntryFinder.Locate(core, file, start, length);
        if (located is not { } entry)
            return (null, run
                ? L.T(
                    " 実行アドレスが分かりませんでした。CALL する番地を確かめてください。",
                    " Where to CALL it is not known; check the address.")
                : "");
        string where = entry.Sure
            ? L.T(
                $" 実行は CALL &H{entry.Address:X5}（{entry.Source}）。",
                $" To run it: CALL &H{entry.Address:X5} ({entry.Source}).")
            : L.T(
                $" 実行アドレスは書かれていません。CALL する番地は {entry.Address:X5}h のようです（{entry.Source}{EntryFinder.Others(entry)}）。",
                $" No run address is given; the address to CALL looks like {entry.Address:X5}h ({entry.Source}{EntryFinder.Others(entry)}).");
        if (!run)
            return (null, where);
        if (!entry.Sure && Kinds.AskGuessedCall) {
            string question = L.T(
                $"{name} には実行アドレスが書かれていません。\n\nCALL する番地は {entry.Address:X5}h のようです（{entry.Source}{EntryFinder.Others(entry)}）。\n\nCALL &H{entry.Address:X5} で実行しますか？",
                $"{name} gives no run address.\n\nThe address to CALL looks like {entry.Address:X5}h ({entry.Source}{EntryFinder.Others(entry)}).\n\nRun it with CALL &H{entry.Address:X5}?");
            if (await AskAbout(core, RunAddressTitle, question, false) != Answer.Yes)
                return (null, where);
        }
        if (!CanCall(core))
            return (null, where + L.T(" BASIC の RUN か PRO の表示で打ってください。", " Type it at BASIC's RUN or PRO prompt."));
        return (entry.Address, L.T(
            $" CALL &H{entry.Address:X5} で実行します（{entry.Source}）。",
            $" Running it with CALL &H{entry.Address:X5} ({entry.Source})."));
    }
    /// <summary>確保を待っている BIN があれば、やめる。</summary>
    /// <returns>やめた BIN の名前（なければ null）</returns>
    internal string? Drop() {
        string? name = pendingBin?.Name;
        pendingBin = null;
        return name;
    }
    // Asked only when the bytes go into the internal RAM below the system bytes and
    // not wholly into the area as it is; the area is taken from the BIN's start
    // up. Yes reserves (at BASIC's prompt) and loads once that is done; No loads
    // as before; Cancel loads nothing.
    /// <summary>機械語エリアの外に書く BIN なら、確保してから読み込むかを聞く。確保するなら確保を始めたことを知らせるメッセージを、
    /// このまま読み込むなら null を返す（やめたら例外）。</summary>
    /// <param name="core">本体。</param>
    /// <param name="name">ファイル名（質問とメッセージに使う）。</param>
    /// <param name="start">書く先頭の番地。</param>
    /// <param name="length">書くバイト数（0 以下なら何も聞かずに null）。</param>
    /// <returns>確保を始めたなら、そのメッセージ。このまま読み込むなら null。</returns>
    /// <exception cref="InvalidDataException">
    /// 範囲が本体の RAM（内蔵 RAM・RAM カード）にないとき。使用中の所に重なり、確保でもよけられないとき。
    /// </exception>
    /// <exception cref="OperationCanceledException">質問で読み込みをやめたとき。</exception>
    async Task<string?> MachineCodeOffer(Core core, string name, int start, int length) {
        if (length <= 0)
            return null;
        int bottom = InternalRamEnd - core.InternalKB * 1024, end = start + length;
        // Only the RAM really there: an address beyond it lands on a mirror of
        // another part (the program, the stacks), so such a file is refused.
        // 実際にある RAM だけ。範囲外の番地は別の場所（プログラムやスタック）の写しに当たるので断る。
        bool inInternal = start >= bottom && end <= InternalRamEnd;
        bool inCard = core.CardKB > 0 && start >= CardStart && end <= CardStart + core.CardKB * 1024;
        if (!inInternal && !inCard)
            throw new InvalidDataException(L.T(
                $"{name} は {start:X5}〜{end - 1:X5} に入るファイルですが、この本体の RAM にはその範囲がありません。デバッグ（Ctrl+D）の「BIN書込み」で書く場所を指定してください。",
                $"{name} goes to {start:X5}-{end - 1:X5}, which is not in this machine's RAM. Use BIN load in the debugger (Ctrl+D) and give the address."));
        // What is in use there (the program, the variables, the stacks, the work
        // areas, the system bytes) is not written over as it is: only a reservation,
        // which moves it out of the way first, can make the room.
        // 使用中の所（プログラム、変数、スタック、作業域、システム）にはそのまま書かない。
        // 書けるのは、機械語エリアを確保して、先にそれらをずらしたときだけ。
        var regions = inInternal ? RamLayout.Internal(core) : RamLayout.Card(core);
        bool clobbers = regions.Any(r =>
            r.Kind is not (RegionKind.Free or RegionKind.MachineCode) && r.Start < end && start < r.End);
        string inUse = L.T(
            $"{name} は {start:X5}〜{end - 1:X5} に入りますが、ここには使用中の所（BASIC のプログラム・変数・作業域など）があり、そのまま書くと壊れます。",
            $"{name} goes to {start:X5}-{end - 1:X5}, where parts in use (the BASIC program, variables, work areas) are; writing it there as it is would break them.");
        if (!inInternal || end > SystemBytesStart
            || MachineCodeArea.Read(core) is not { } area || start >= area.Start) {
            if (clobbers)
                throw new InvalidDataException(inUse + L.T(
                    " デバッグ（Ctrl+D）の「BIN書込み」なら書けます。",
                    " BIN load in the debugger (Ctrl+D) can still write it."));
            return null;
        }
        int size = SystemBytesStart - start, free = BasicImage.FreeBytes(core);
        int symbols = Symbols(core);
        bool tooLarge = size > MachineCodeArea.Largest(area.Size, free);
        bool canReserve = free >= 0 && !tooLarge && !ProgramRunning(symbols) && AtBasicPrompt(symbols) && !paused();
        if (clobbers) {
            if (!canReserve)
                throw new InvalidDataException(inUse + L.T(
                    tooLarge
                        ? " 空きが足りないため、機械語エリアとしても確保できません。"
                        : " BASIC の RUN か PRO の表示で読み込むと、先に機械語エリアを確保できます。",
                    tooLarge
                        ? " There is not enough free RAM to reserve it as the machine-code area either."
                        : " Load it at BASIC's RUN or PRO prompt to reserve the machine-code area first."));
            string reserve = inUse + L.T(
                $"\n\n機械語エリアを {size:X}h バイト（{start:X5}〜BFBFF）確保してから読み込みますか？",
                $"\n\nReserve {size:X}h bytes ({start:X5}-BFBFF) for machine code first, then load?");
            var yes = await AskAbout(core, MachineCodeTitle, reserve, false);
            if (yes != Answer.Yes)
                throw new OperationCanceledException(Cancelled);
            Reserve(size);
            return ReservingThenLoading(size, name);
        }
        string where = L.T(
            $"{name} は {start:X5}〜{end - 1:X5} に入りますが、ここは機械語エリアの外（BASIC の空き）です。BASIC のプログラムや変数に上書きされることがあります。",
            $"{name} goes to {start:X5}-{end - 1:X5}, outside the machine-code area (in BASIC's free space), where the BASIC program or variables can overwrite it.");
        string question = canReserve
            ? where + L.T(
                $"\n\n機械語エリアを {size:X}h バイト（{start:X5}〜BFBFF）確保してから読み込みますか？\n「いいえ」はこのまま読み込みます。",
                $"\n\nReserve {size:X}h bytes ({start:X5}-BFBFF) for machine code first, then load?\nNo loads it as it is.")
            : where + L.T(
                tooLarge
                    ? "\n\n空きが足りないため、ここまでは確保できません。このまま読み込みますか？"
                    : "\n\n確保は BASIC の RUN か PRO の表示でできます。このまま読み込みますか？",
                tooLarge
                    ? "\n\nThere is not enough free RAM to reserve that much. Load it as it is?"
                    : "\n\nReserving needs BASIC's RUN or PRO prompt. Load it as it is?");
        var answer = await AskAbout(core, MachineCodeTitle, question, canReserve);
        if (answer == Answer.Cancel || (!canReserve && answer == Answer.No))
            throw new OperationCanceledException(Cancelled);
        if (!canReserve || answer != Answer.Yes)
            return null;
        Reserve(size);
        return ReservingThenLoading(size, name);
    }
    /// <summary>確保してから読み込むことを知らせるメッセージ。</summary>
    /// <param name="size">確保する大きさ（バイト）。</param>
    /// <param name="name">ファイル名。</param>
    /// <returns>メッセージ（表示中の言語）。</returns>
    static string ReservingThenLoading(int size, string name) => L.T(
        $"機械語エリアを {size:X}h バイト確保してから、{name} を読み込みます。",
        $"Reserving {size:X}h bytes for machine code, then loading {name}.");
    // Once the typed reservation has gone through (nothing left to type), the BIN
    // goes in if the area came out as asked; otherwise nothing is written.
    /// <summary>確保を待っている BIN があれば、確保が終わったところで書き込む。</summary>
    /// <remarks>
    /// MainWindow がコマごとに呼ぶ。キー入力の待ち行列が空になってから、機械語エリアが足りていれば書き込み、
    /// 結果を <c>notify</c> で知らせる（足りなければ書かない）。
    /// </remarks>
    internal void Finish() {
        if (pendingBin is not { } job || getCore() is not { } core || !input.Idle)
            return;
        if (MachineCodeArea.Read(core) is not { Size: var got } || got < job.Size) {
            pendingBin = null;
            notify(L.T(
                $"機械語エリアを確保できなかったため、{job.Name} は読み込みませんでした。",
                $"The machine-code area was not reserved, so {job.Name} was not loaded."));
            return;
        }
        // A BASIC program goes in at the prompt only: the ROM may still be busy, or the old program's ARUN started it (BRK stops it).
        // BASIC のプログラムは入力待ちでだけ入れる（ROM がまだ BUSY のことや、前のプログラムが ARUN で動き出したことがある。BRK で止まる）。
        if (job.Basic is not null && !CanCall(core)) {
            // Told once: BUSY may only be the ROM tidying RAM, so it says what to do if a program started.
            // 一度だけ知らせる（BUSY は ROM が RAM を整えているだけのこともあるので、動き出したときにすることを言う）。
            if (!toldBusy && ProgramRunning(Symbols(core))) {
                toldBusy = true;
                notify(L.T(
                    $"{job.Name} は、BASIC の入力待ちに戻ってから読み込みます。プログラムが動き出したときは、BRK（Esc）で止めてください。",
                    $"{job.Name} goes in once BASIC is back at its prompt. If a program started, stop it with BRK (Esc)."));
            }
            return;
        }
        pendingBin = null;
        try {
            string wrote = L.T("機械語エリアを確保しました。", "Reserved the machine-code area.");
            if (job.Basic is { } basic)
                PutBasic(core, basic);
            if (job.Data is { } data) {
                var (address, length) = BinaryTransfer.Load(core, data, 0, true);
                refreshed();
                wrote = L.T(
                    $"機械語エリアを確保し、{job.Name} を {address:X5}-{address + length - 1:X5} に書き込みました。",
                    $"Reserved the machine-code area and wrote {job.Name} to {address:X5}-{address + length - 1:X5}.");
            }
            if (job.Basic is not null)
                wrote += L.T(" BASIC のプログラムも RAM に入れました。", " The BASIC program is in RAM too.");
            if (job.Command is string command) {
                if (CanCall(core)) {
                    TypeLine(command);
                    wrote += L.T($" {command} で実行します。", $" Running it with {command}.");
                } else
                    wrote += L.T(
                        $" 実行は {command}（BASIC の RUN か PRO の表示で）。",
                        $" To run it: {command} (at BASIC's RUN or PRO prompt).");
            }
            notify(wrote);
        } catch (Exception ex) { notify(ex.Message); }
    }
    /// <summary>機械語エリアを size バイトにする（ROM の確保の処理を呼ぶ命令を打ち込み、メインメニューから BASIC に戻す）。</summary>
    /// <param name="size">機械語エリアの大きさ（バイト。0 なら、確保してある分を BASIC に返す）。</param>
    /// <returns>結果のメッセージ</returns>
    /// <exception cref="InvalidOperationException">
    /// 本体がない、一時停止中、機械語エリアが読めない、大きすぎる（または負）、プログラムの実行中、BASIC の入力待ちでないとき。
    /// </exception>
    /// <remarks>キーを打ち込むだけで、確保が終わるのは本体がそれを処理したあと。今と同じ大きさなら何も打たない。</remarks>
    internal string Reserve(int size) {
        if (getCore() is not { } core)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        if (paused())
            throw new InvalidOperationException(L.T("一時停止を解除してください。", "Resume the machine first."));
        var read = MachineCodeArea.Read(core);
        int free = BasicImage.FreeBytes(core);
        if (read is not { } area || free < 0)
            throw new InvalidOperationException(L.T(
                "今の RAM からは機械語エリアを読めません。",
                "The machine-code area cannot be read from the RAM now."));
        int largest = MachineCodeArea.Largest(area.Size, free);
        if (size < 0 || size > largest)
            throw new InvalidOperationException(L.T(
                $"大きすぎます。いちばん大きくて {largest:X}h バイトです。",
                $"Too large: the most is {largest:X}h bytes."));
        if (size == area.Size)
            return L.T("機械語エリアの大きさは変わりません。", "The machine-code area stays the size it is.");
        int symbols = Symbols(core);
        if (ProgramRunning(symbols))
            throw new InvalidOperationException(L.T(
                "プログラムの実行中です。BRK（Esc）で止めてから行ってください。",
                "A program is running. Stop it with BRK (Esc) first."));
        if (!AtBasicPrompt(symbols))
            throw new InvalidOperationException(L.T(
                "BASIC の RUN モードか PRO モードにしてから行ってください（BASIC キー、PC の F7）。",
                "Switch to BASIC's RUN or PRO mode first (the BASIC key, F7 on the PC)."));
        input.Tap(Keyboard.Codes["C-CE"]);
        input.Paste(MachineCodeArea.Command(size) + "\n");
        // The ROM ends at the main menu; a second later, BASIC brings the prompt back.
        input.Queue.Enqueue((Keyboard.Codes["BASIC"], false, CpuHz));
        input.Tap(Keyboard.Codes["BASIC"]);
        return size == 0
            ? L.T("機械語エリアを返しています。", "Giving the machine-code area back.")
            : L.T(
                $"機械語エリアを {size:X}h バイト（{size} バイト）にしています。",
                $"Making the machine-code area {size:X}h bytes ({size} bytes).");
    }
    /// <summary>プログラムの実行中で読み込めないときのメッセージ。</summary>
    static string ProgramRunningOnLoad => L.T(
        "プログラムの実行中です。BRK（Esc）で止めてから読み込んでください。",
        "A program is running. Stop it with BRK (Esc) first.");
    /// <summary>読み込みについての質問のタイトル。</summary>
    static string LoadTitle => L.T("プログラム読込", "Load program");
    /// <summary>今、読み込めるか確かめる。</summary>
    /// <exception cref="InvalidOperationException">一時停止中、または前の読み込みのキー入力が残っているとき。</exception>
    void CheckReady() {
        if (paused())
            throw new InvalidOperationException(L.T(
                "一時停止を解除してから読み込んでください。",
                "Resume the machine before loading."));
        // One load at a time: the last one may still be typing (a reservation, a LOAD).
        // 読み込みは1つずつ（前の読み込みが、確保や LOAD をまだ打っていることがある）。
        if (pendingBin is not null || input.Queue.Count > 0)
            throw new InvalidOperationException(L.T(
                "前の読み込み（キー入力）が終わってから読み込んでください。",
                "Wait for the last load (keys still being typed) to finish."));
    }
    // Machine code (a SAVE M header, Intel HEX, or a BIN whose address is asked for) goes straight into memory,
    // in any mode. A BASIC program goes straight into RAM in the machine's own form: a text is made into it by
    // the ROM's own LOAD, on a machine out of sight (Session.Compile). Should the RAM be laid out as this does not know,
    // the ROM reads it from the CE-140F: it is put in the drive's folder and LOAD "X:..." is typed.
    // 機械語（SAVE M のヘッダー付き、Intel HEX、番地を聞く BIN）は、そのままメモリに書く（どのモードでも）。
    // BASIC のプログラムは本体の形で RAM に直接入れる。テキストは、見えない本体の ROM の LOAD でその形にする（Session.Compile）。
    // RAM の並びが想定と違うときは、CE-140F のフォルダに置いて LOAD "X:..." を打ち、ROM に読ませる。
    /// <summary>ファイルを本体に読み込む。</summary>
    /// <param name="path">読み込むファイル</param>
    /// <param name="run">読み込んだあと実行する（種類ごとの動作は <see cref="Kinds"/>）</param>
    /// <returns>結果のメッセージ</returns>
    /// <remarks>
    /// UI のスレッドから呼ぶ。読み込みは1つずつで、終わる前に呼ぶと例外。
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// 本体がない、一時停止中、前の読み込みが終わっていない、プログラムの実行中、BASIC のエラーで読めないとき。
    /// </exception>
    /// <exception cref="ArgumentException">BASIC のテキストとして読めないとき（<see cref="BasicSource.ForLoad"/>）。</exception>
    /// <exception cref="FileNotFoundException">ファイルがないとき。</exception>
    /// <exception cref="InvalidDataException">
    /// 1MB を超えるとき、読み込めない種類のファイル、書く範囲が RAM にないか使用中の所に重なるとき。
    /// </exception>
    /// <exception cref="OperationCanceledException">質問で読み込みをやめたとき、待つあいだに本体が替わったとき。</exception>
    internal async Task<string> Load(string path, bool run) {
        if (getCore() is not { } core)
            throw new InvalidOperationException(L.T("ROMが読み込まれていません。", "No ROM is loaded."));
        CheckReady();
        if (loading)
            throw new InvalidOperationException(L.T(
                "前の読み込みが終わってから読み込んでください。",
                "Wait for the last load to finish."));
        loading = true;
        generation = core.Generation;
        try {
            return await LoadFile(core, path, run);
        } finally { loading = false; }
    }
    /// <summary><see cref="Load"/> の中身：ファイルの種類を見分けて読み込む。</summary>
    /// <param name="core">本体。</param>
    /// <param name="path">読み込むファイル。</param>
    /// <param name="run">読み込んだあと実行するか。</param>
    /// <returns>結果のメッセージ。</returns>
    async Task<string> LoadFile(Core core, string path, bool run) {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException(L.T("ファイルが見つかりません。", "The file was not found."), path);
        if (string.Equals(info.Extension, ".wav", StringComparison.OrdinalIgnoreCase))
            return LoadTape(core, info);
        if (info.Length > 0x100000 + BinaryTransfer.HeaderLength)
            throw new InvalidDataException(L.T(
                "1MBを超えるファイルは読み込めません。",
                "Files larger than 1MB cannot be loaded."));
        byte[] data = File.ReadAllBytes(path);
        if (string.Equals(info.Extension, ".e500", StringComparison.OrdinalIgnoreCase))
            return await LoadPackage(core, info.Name, data, run);
        if (IntelHex.Named(info.Name) || IntelHex.Looks(data))
            data = IntelHex.ToBin(data, core.Dump);
        else if (string.Equals(info.Extension, ".bin", StringComparison.OrdinalIgnoreCase)
            && !BinaryTransfer.TryReadHeader(data, out _, out _)) {
            if (data.Length == 0)
                throw new InvalidDataException(L.T("ファイルが空です。", "The file is empty."));
            if (await AskAddress(core, info.Name, data.Length) is not int address)
                return Cancelled;
            data = BinaryTransfer.WithHeader(address, data);
        }
        if (BinaryTransfer.TryReadHeader(data, out int binStart, out int binLength))
            return await LoadMachineCode(core, info.Name, data, binStart, binLength, run && Kinds.Code);
        run = run && Kinds.Basic;
        byte[]? saved = BasicImage.IsSaved(data) ? data : null;
        string note = "";
        // One the machine saved in a form this does not read (with a password, say) is left to the ROM's LOAD.
        // 本体が保存した形でも、読めないもの（パスワード付きなど）は ROM の LOAD に任せる。
        if (saved is null && data is not [0xff, ..]) {
            byte[] text;
            try {
                text = BasicSource.ForLoad(data, out bool guessed);
                if (guessed)
                    note = " " + BasicSource.GuessNote;
            } catch (ArgumentException) when (info.Extension.ToLowerInvariant() is not (".bas" or ".txt")) {
                throw new InvalidDataException(L.T(
                    $"{info.Name} は読み込めない種類のファイルです。読み込めるのは、BASIC（.bas・.txt）、機械語（.bin・.hex・.ihx）、機械語と BASIC（.e500）、テープ（.wav）です（状態は .e500state、ROM は .rom を、ウィンドウに落とすか、それぞれのボタンで開いてください）。",
                    $"{info.Name} is not a kind of file that can be loaded: BASIC (.bas, .txt), machine code (.bin, .hex, .ihx), machine code and BASIC (.e500), or a tape (.wav). (A .e500state state or a .rom ROM can be dropped on the window, or opened with their buttons.)"));
            }
            if (ProgramRunning(Symbols(core)))
                throw new InvalidOperationException(ProgramRunningOnLoad);
            notify(L.T($"{info.Name} を読み込んでいます...", $"Loading {info.Name}..."));
            string rom = core.RomPath;
            int ram = core.InternalKB;
            // Only the ROM knows how each of its versions makes tokens of a line. Errors are the ROM's own.
            // 行を中間コードにする決まりは ROM だけが知っている（版によっても違う）。エラーも ROM のものが出る。
            saved = await Task.Run(() => Session.Compile(rom, ram, text));
            CheckSame(core);
            CheckReady();
            data = text;
        }
        if (saved is not null) {
            if (ProgramRunning(Symbols(core)))
                throw new InvalidOperationException(ProgramRunningOnLoad);
            if (BasicImage.Load(core, saved)) {
                refreshed();
                string loaded = L.T(
                    $"{info.Name} を RAM に直接読み込みました（{saved.Length}バイト）。",
                    $"Loaded {info.Name} straight into RAM ({saved.Length} bytes).") + note;
                if (!run)
                    return loaded;
                // RUN is typed at BASIC's prompt only; elsewhere it would be a stray key.
                if (!AtBasicPrompt(Symbols(core)))
                    return loaded + L.T(
                        " 実行は BASIC の RUN か PRO モードで RUN と打ってください。",
                        " To run it, type RUN in BASIC's RUN or PRO mode.");
                TypeLine("RUN");
                return L.T(
                    $"{info.Name} を RAM に直接読み込んで実行します。",
                    $"Loaded {info.Name} straight into RAM and running it.") + note;
            }
        }
        return await LoadThroughDrive(core, info, data, run) + note;
    }
    /// <summary>ヘッダーのない BIN を書き込む番地を聞く。</summary>
    /// <param name="core">本体。</param>
    /// <param name="name">ファイル名（BE000.bin のように番地だけなら、それを初めの値にする）。</param>
    /// <param name="length">バイト数。</param>
    /// <returns>番地。やめたら null。</returns>
    /// <exception cref="InvalidDataException">16 進の番地でないか、範囲外のとき。</exception>
    async Task<int?> AskAddress(Core core, string name, int length) {
        string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        string guess = stem.Length == 5 && stem.All(char.IsAsciiHexDigit) ? stem
            : MachineCodeArea.Read(core) is { Size: > 0 } area ? area.Start.ToString("X5")
            : "BE000";
        string? answer = await askText(LoadTitle, L.T(
            $"{name}（{length} バイト）には、書き込む番地が書かれていません（SAVE M のヘッダーがありません）。書き込む番地（16 進）",
            $"{name} ({length} bytes) does not say where it goes (it has no SAVE M header). Address to write it at (hex)"), guess);
        CheckSame(core);
        if (answer is null)
            return null;
        if (!DebugWindow.TryParse(answer, out int address) || address < 0 || address + length > 0x100000)
            throw new InvalidDataException(L.T(
                "番地は 00000〜FFFFF の 16 進で入力してください。",
                "Enter the address in hex, 00000 to FFFFF."));
        return address;
    }
    // A .e500 (ProgramPackage) is loaded without questions, as the PC-G850 emulator loads a .g850: its BASIC
    // program takes the place of the one in RAM (none in it: the program stays), the machine-code area is
    // made as big as it was when saved unless it already is, and the machine code goes in from the area's
    // start then. Whether it is run is the setting, as for any file: RUN when it has BASIC, else CALL as
    // for a BIN.
    // .e500（ProgramPackage）は、PC-G850 のエミュレータの .g850 と同じく聞かずに読み込む：BASIC は今のプログラムと置き換える
    // （入っていなければプログラムはそのまま）。機械語エリアは、保存したときの大きさに足りなければ広げ、そのあと機械語を書く。
    // 実行するかはほかのファイルと同じく設定で決める：BASIC があれば RUN、なければ BIN と同じく CALL。
    /// <summary>.e500 ファイル（機械語エリアと BASIC のプログラム）を読み込む。</summary>
    /// <param name="core">本体。</param>
    /// <param name="name">ファイル名。</param>
    /// <param name="data">ファイルの中身。</param>
    /// <param name="run">「読み込んだら実行する」か。</param>
    /// <returns>結果のメッセージ。</returns>
    /// <exception cref="InvalidDataException">.e500 の形でないとき、機械語エリアが読めないとき、空きが足りないとき。</exception>
    /// <exception cref="InvalidOperationException">BASIC の入力待ちでないとき、BASIC のプログラムを入れられないとき。</exception>
    async Task<string> LoadPackage(Core core, string name, byte[] data, bool run) {
        var p = ProgramPackage.Parse(data);
        int symbols = Symbols(core);
        if (ProgramRunning(symbols) || !AtBasicPrompt(symbols))
            throw new InvalidOperationException(L.T(
                "BASIC の RUN か PRO モードにしてから読み込んでください。プログラムの実行中なら BRK（Esc）で止めてください。",
                "Switch to BASIC's RUN or PRO mode before loading; stop a running program with BRK (Esc)."));
        if (MachineCodeArea.Read(core) is not { } area)
            throw new InvalidDataException(L.T(
                "機械語エリアを読めません（メモリが初期化されていない可能性があります）。",
                "The machine-code area cannot be read (the memory may not be set up yet)."));
        bool grow = p.AreaSize > area.Size;
        if (grow) {
            // Checked before anything is written: the new program takes the room the old one leaves.
            // 何も書かないうちに確かめる：新しいプログラムは、今のプログラムが空ける分を使う。
            int longer = p.Basic.Length == 0 ? 0 : Math.Max(0, p.Basic.Length - (BasicImage.Saved(core)?.Length ?? 0));
            int free = BasicImage.FreeBytes(core), most = free < 0 ? -1 : MachineCodeArea.Largest(area.Size, free - longer);
            if (p.AreaSize > most)
                throw new InvalidDataException(L.T(
                    $"空きが足りないため、機械語エリアを {p.AreaSize:X}h バイトにできません（いちばん大きくて {Math.Max(0, most):X}h バイト）。",
                    $"Not enough free RAM to make the machine-code area {p.AreaSize:X}h bytes (the most is {Math.Max(0, most):X}h)."));
        }
        string done = L.T($"{name} を読み込みました（", $"Loaded {name} (");
        if (p.Basic.Length > 0)
            done += L.T($"BASIC {p.Basic.Length} バイト", $"BASIC {p.Basic.Length} bytes");
        if (p.AreaSize > 0)
            done += (p.Basic.Length > 0 ? L.T("、", ", ") : "")
                + L.T($"機械語エリア {p.AreaStart:X5}〜BFBFF", $"machine-code area {p.AreaStart:X5}-BFBFF");
        done += L.T("）。", ").");
        // The whole area is written: the 00h left out at its end clears what an older program left there.
        // エリアを全部書く（省いてある終わりの 00h で、前のプログラムが残したバイトを消す）。
        byte[] areaBytes = new byte[p.AreaSize];
        p.Code.CopyTo(areaBytes, 0);
        byte[]? bin = p.AreaSize > 0 ? BinaryTransfer.WithHeader(p.AreaStart, areaBytes) : null;
        string? command = null, note = "";
        if (p.Basic.Length > 0) {
            if (run && Kinds.Basic)
                command = "RUN";
        } else if (p.Code.Length > 0) {
            var (call, said) = await RunPlan(core, name, bin!, p.AreaStart, p.Code.Length, run && Kinds.Code);
            command = call is int c ? CallCommand(c) : null;
            note = said;
        }
        if (grow) {
            // The BASIC program goes in after the reservation: in RAM before it, its ARUN would start it on the way
            // back to BASIC, with the machine code not written yet.
            // BASIC は確保のあとで入れる（先に入れると、BASIC に戻るときに ARUN で、機械語を書く前に動き出す）。
            Reserve(p.AreaSize);
            pendingBin = (name, bin, p.AreaSize, command, p.Basic.Length > 0 ? p.Basic : null);
            toldBusy = false;
            return done + L.T(
                $" 機械語エリアを {p.AreaSize:X}h バイトに広げてから、書き込みます。",
                $" Widening the machine-code area to {p.AreaSize:X}h bytes, then writing it.") + note;
        }
        if (p.Basic.Length > 0)
            PutBasic(core, p.Basic);
        if (p.AreaSize > 0) {
            core.Write(p.AreaStart, areaBytes);
            refreshed();
        }
        if (command is null)
            return done + note;
        TypeLine(command);
        // RunPlan's note already says which CALL is typed.
        return done + (p.Basic.Length > 0 ? L.T(" RUN で実行します。", " Running it with RUN.") : note);
    }
    /// <summary>.e500 の BASIC のプログラムを RAM に入れる（今のプログラムと置き換える）。</summary>
    /// <param name="core">本体。</param>
    /// <param name="basic">SAVE と同じ形のプログラム。</param>
    /// <exception cref="InvalidOperationException">入れられないとき。</exception>
    void PutBasic(Core core, byte[] basic) {
        if (!BasicImage.Load(core, basic))
            throw new InvalidOperationException(L.T(
                "BASIC のプログラムを RAM に入れられませんでした（今の RAM の並びが想定と違います）。",
                "The BASIC program could not be put in RAM (the RAM is not laid out as expected)."));
        refreshed();
    }
    /// <summary>SAVE M のヘッダーがある BIN を、ヘッダーのアドレスへ書く（先に機械語エリアを確保するなら、確保のあとで書く）。</summary>
    /// <param name="core">本体。</param>
    /// <param name="fileName">ファイル名。</param>
    /// <param name="data">ファイルの中身（ヘッダーを含む）。</param>
    /// <param name="binStart">ヘッダーの書く先頭の番地。</param>
    /// <param name="binLength">ヘッダーの書くバイト数。</param>
    /// <param name="run">「読み込んだら実行する」か。</param>
    /// <returns>結果のメッセージ。</returns>
    /// <exception cref="InvalidDataException">書く範囲が RAM にないか、使用中の所に重なるとき。</exception>
    /// <exception cref="OperationCanceledException">質問で読み込みをやめたとき。</exception>
    async Task<string> LoadMachineCode(Core core, string fileName, byte[] data, int binStart, int binLength, bool run) {
        // Machine code outside the machine-code area sits in BASIC's free space,
        // where the program, the variables or a later reservation can overwrite
        // it: offer to take the area down to its start first, then load.
        // 機械語エリアの外の機械語は BASIC の空きにあり、上書きされうるので、先に確保してから読み込むかを聞く。
        string? reserving = await MachineCodeOffer(core, fileName, binStart, binLength);
        // Where to CALL it is settled now, while the BASIC program is as it was.
        // CALL する番地はここで決める（BASIC のプログラムがまだそのままのうちに）。
        var (call, note) = await RunPlan(core, fileName, data, binStart, binLength, run);
        if (reserving is not null) {
            pendingBin = (fileName, data, SystemBytesStart - binStart, call is int c ? CallCommand(c) : null, null);
            return reserving;
        }
        var (address, length) = BinaryTransfer.Load(core, data, 0, true);
        refreshed();
        if (call is int callAddress)
            TypeLine(CallCommand(callAddress));
        return L.T(
            $"{fileName} を {address:X5}-{address + length - 1:X5} に書き込みました（{length}バイト）。",
            $"Wrote {fileName} to {address:X5}-{address + length - 1:X5} ({length} bytes).") + note;
    }
    // The ROM's own CLOAD reads the tape, as it would a real one. Which command
    // to type comes from the first header on it: CSAVE M is read by CLOAD M
    // only, CSAVE by CLOAD only, SAVE "CAS:" by LOAD "CAS:" (each skips the rest).
    // テープは ROM の CLOAD が読む（実物と同じ）。打つ命令は最初のヘッダで決める：CSAVE M は CLOAD M だけ、
    // CSAVE は CLOAD だけ、SAVE "CAS:" は LOAD "CAS:" だけが読む（ほかは読み飛ばす）。
    /// <summary>WAV をカセットのテープとして入れ、設定なら読み込む命令を打つ。</summary>
    /// <param name="core">本体。</param>
    /// <param name="info">WAV ファイル。</param>
    /// <returns>結果のメッセージ。</returns>
    /// <exception cref="InvalidDataException">WAV として読めないとき。</exception>
    string LoadTape(Core core, FileInfo info) {
        var wave = TapeWav.Read(File.ReadAllBytes(info.FullName));
        cassette.Insert(core, wave, info.Name);
        string inserted = L.T($"{info.Name} をテープとして入れました。", $"Put {info.Name} in as a tape.");
        var header = TapeReader.FirstHeader(wave);
        string? command = header switch {
            { Kind: 1 } => "CLOAD M",
            { Kind: 2 } => "CLOAD",
            // Without a name, LOAD "CAS:" passes over the files that have one.
            { Kind: 4, Extension: "BAS" } h => $"LOAD \"CAS:{h.Name}\"",
            _ => null
        };
        // A data file (OPEN ... FOR OUTPUT) is for the program's own OPEN ... FOR INPUT.
        // データのファイル（OPEN … FOR OUTPUT）は、プログラムの OPEN … FOR INPUT が読む。
        string how = command is not null ? L.T($" {command} で読み込めます。", $" {command} reads it.")
            : header is { Kind: 4 } data ? L.T(
                $" データのファイルです。プログラムの OPEN \"CAS:{data.Name}\" FOR INPUT で読んでください。",
                $" It is a data file: read it with OPEN \"CAS:{data.Name}\" FOR INPUT in a program.")
            : L.T(" CLOAD などで読み込んでください。", " Read it with CLOAD or the like.");
        if (!tapeAuto() || command is null)
            return inserted + how;
        int symbols = Symbols(core);
        if (ProgramRunning(symbols) || !AtBasicPrompt(symbols) || paused())
            return inserted + how + L.T(" BASIC の RUN か PRO の表示で打ってください。", " Type it at BASIC's RUN or PRO prompt.");
        input.Tap(Keyboard.Codes["C-CE"]);
        input.Paste(command + "\n");
        return L.T($"{info.Name} をテープとして入れ、{command} で読み込んでいます。", $"Put {info.Name} in as a tape; reading it with {command}.");
    }
    /// <summary>BASIC のプログラムを CE-140F のフォルダに置き、LOAD "X:..." を打つ。</summary>
    /// <remarks>フォルダに中身の違う同じ名前のファイルがあれば、上書きするかを聞く。</remarks>
    /// <param name="core">本体。</param>
    /// <param name="info">読み込むファイル。</param>
    /// <param name="data">ファイルの中身。</param>
    /// <param name="run">読み込んだあと実行するか（LOAD に ,R を付ける）。</param>
    /// <returns>結果のメッセージ。上書きしないと答えたら、やめたことのメッセージ。</returns>
    /// <exception cref="InvalidOperationException">CE-140F がない、プログラムの実行中、BASIC の入力待ちでないとき。</exception>
    async Task<string> LoadThroughDrive(Core core, FileInfo info, byte[] data, bool run) {
        // A BASIC program goes through the CE-140F, with the machine at its BASIC prompt.
        if ((Native.e500_disk_status(core.Handle) & DiskConnected) == 0)
            throw new InvalidOperationException(L.T(
                "今の RAM には直接読み込めないため、CE-140F を使います。「設定」で CE-140F を接続してください。",
                "It cannot go straight into the RAM as it is now, so it loads through the CE-140F. Connect the CE-140F in Settings."));
        int symbols = Symbols(core);
        if (ProgramRunning(symbols))
            throw new InvalidOperationException(ProgramRunningOnLoad);
        if (!AtBasicPrompt(symbols))
            throw new InvalidOperationException(L.T(
                "BASIC の RUN モードか PRO モードにしてから読み込んでください（BASIC キー、PC の F7）。",
                "Switch to BASIC's RUN or PRO mode first (the BASIC key, F7 on the PC)."));
        string name = DriveName(info.Name), target = Path.Combine(driveFolder(), name);
        if (!string.Equals(Path.GetFullPath(target), info.FullName, StringComparison.OrdinalIgnoreCase)) {
            if (File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(data)) {
                string question = L.T(
                    $"CE-140F のフォルダに、中身の違う {name} があります。上書きしますか？",
                    $"The CE-140F folder has another {name}. Overwrite it?");
                if (await AskAbout(core, LoadTitle, question, false) != Answer.Yes)
                    return Cancelled;
            }
            File.WriteAllBytes(target, data);
        }
        // C-CE first: whatever is on the line is not run together with the command.
        input.Tap(Keyboard.Codes["C-CE"]);
        // ,R runs the program once it is in (the ROM's own LOAD option).
        string command = $"LOAD \"X:{name}\"" + (run ? ",R" : "");
        input.Paste(command + "\n");
        return run
            ? L.T(
                $"{name} を CE-140F から読み込んで実行します（{command}）。",
                $"Loading and running {name} from the CE-140F ({command}).")
            : L.T($"{name} を CE-140F から読み込んでいます（{command}）。", $"Loading {name} from the CE-140F ({command}).");
    }
    // The CE-140F takes an 8.3 name of A-Z, 0-9, _ and -. A PC name is cut down to
    // that: "my prog.bas" is MYPROG.BAS; one with nothing left is LOAD.BAS.
    /// <summary>PC のファイル名を、CE-140F が受け付ける 8.3 の名前（英大文字・数字・_・-）にする。</summary>
    /// <param name="fileName">PC のファイル名</param>
    /// <returns>"MYPROG.BAS" の形の名前。拡張子がなければ .BAS、名前が残らなければ LOAD、デバイス名なら前に _ を付ける。</returns>
    internal static string DriveName(string fileName) {
        // 大文字にし、使える文字だけを max 文字まで残す。
        static string Keep(string text, int max) => new string(text.ToUpperInvariant()
            .Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-')
            .Take(max)
            .ToArray());
        string stem = Keep(Path.GetFileNameWithoutExtension(fileName), 8);
        string extension = Keep(Path.GetExtension(fileName).TrimStart('.'), 3);
        if (stem.Length == 0)
            stem = "LOAD";
        // The device names are refused by the drive.
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || IsNumberedDevice(stem))
            stem = "_" + stem;
        return extension.Length == 0 ? stem + ".BAS" : stem + "." + extension;
    }
    /// <summary>COM1〜COM9・LPT1〜LPT9 か。</summary>
    /// <param name="stem">名前（拡張子なし、大文字）。</param>
    /// <returns>そのデバイス名なら <c>true</c>。</returns>
    static bool IsNumberedDevice(string stem) =>
        stem.Length == 4
        && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
        && stem[3] is >= '1' and <= '9';
}
