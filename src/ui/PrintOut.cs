// SPDX-License-Identifier: GPL-2.0-or-later
using System.Collections.Concurrent;
namespace PokeCom;

// One way in for the window, with the system's own part behind it: on Windows a USB
// printer written to directly and the Windows printers (PrintOutput.cs), on Linux
// /dev/usb/lp* and CUPS (LinuxPrint.cs). The rules are the same on both (PrintWorker).
// ウィンドウからはこの1つのインターフェイスで使う。実際に送る部分はシステムごとに分かれる：
// Windows は USB プリンタへの直接の書き込みと Windows のプリンタ（PrintOutput.cs）、
// Linux は /dev/usb/lp* と CUPS（LinuxPrint.cs）。送り方の決まりはどちらも同じ（PrintWorker）。
/// <summary>CE-126P の印字を、選んだプリンタへ送る役。</summary>
internal interface IPrintOut : IDisposable
{
    /// <summary>今の送り先（null なら送らない）。</summary>
    PrintTarget? Target {
        get;
    }
    /// <summary>送り出しの状態（エラーなら理由）。</summary>
    string Status {
        get;
    }
    /// <summary>USB の送り先が別の差し込み口（別のパス）で見つかったとき（設定に残すため。送り出しのスレッドから呼ぶ）。</summary>
    event Action<PrintTarget>? Moved;
    /// <summary>送り先を変える（前の送り先にたまった分は先に出す）。</summary>
    /// <param name="next">新しい送り先。null なら送るのをやめる。</param>
    void Select(PrintTarget? next);
    /// <summary>印字された1行を送る（送り先がなければ何もしない）。</summary>
    /// <param name="line">PC-E500 の文字コードの1行。</param>
    /// <param name="font">ROM の文字フォント（20h から、1文字6バイト）。</param>
    void Line(byte[] line, byte[] font);
    /// <summary>紙の全体を今の送り先へ送る。</summary>
    /// <param name="lines">紙の行（古い順、PC-E500 の文字コード）。</param>
    /// <param name="font">ROM の文字フォント（20h から、1文字6バイト）。</param>
    void Sheet(IReadOnlyList<byte[]> lines, byte[] font);
    /// <summary>たまった分をすぐに出し、終わるまで待つ（テストと、プログラムの終了時に使う）。</summary>
    /// <param name="timeout">待つ長さの上限（ミリ秒）。</param>
    /// <returns>出し終えたか、送り先がなければ <c>true</c>。時間切れか、閉じたあとなら <c>false</c>。</returns>
    bool Flush(int timeout);
}

// Writing to a printer can take its time - a USB write waits for the head, a
// print job for the spooler, and a PDF printer asks for a file name - so it is
// done on a thread of its own, never on the one that runs the machine. A USB
// printer is fed after printing has paused for three seconds, to bring the last
// line out to the cutter, and let go of until the next line. An ordinary
// printer gets the lines gathered since its last job as one job at the same
// pause, so a program's output is one printout, not a sheet per line. Lines
// printed while the target cannot be reached are dropped, as on the device.
// 印字の送り出し：専用のスレッドで送る（エミュレータを止めない）。USB は、印字が3秒止まったら紙を送って機器を放す。
// ふつうのプリンタは、印字が3秒止まったら、それまでの行をまとめて1つの印刷にする。送れない間の行は捨てる。
/// <summary>印字の送り出しの、どのシステムでも同じ部分（機器の開き方とふつうのプリンタでの印刷は、システムごとのクラスにある）。</summary>
internal abstract class PrintWorker : IPrintOut
{
    /// <summary>印字が止まってから、USB は紙を送り、ふつうのプリンタは印刷するまでの時間（ミリ秒）。</summary>
    const int IdleMs = 3000;
    // A program that prints more often than the pause never paused: nothing came
    // out until it ended. A page's worth, or half a minute, prints all the same.
    // 3秒より短い間隔で印字し続けても、1ページ分（60行）か30秒で印刷する。
    /// <summary>1つの印刷にまとめる最大の行数と、最初の行からの最大の秒数。</summary>
    const int JobLines = 60, JobSeconds = 30;
    // A USB write that the printer does not take (out of paper, cover open) gives up
    // after this, instead of holding the thread - and every later line - for good.
    /// <summary>USB の書き込みを待つ時間の上限（ミリ秒）。</summary>
    internal int WriteTimeout = 10000;
    // Replaceable for the tests, which must not spend the user's paper.
    /// <summary>USB の機器を開く処理（テストでは差し替える）。</summary>
    internal Func<string, Stream> OpenUsb;
    /// <summary>送り出しのスレッドにさせる仕事の待ち行列。</summary>
    readonly BlockingCollection<Action> queue = new();
    /// <summary>送り出しのスレッド（<see cref="Run"/>）。</summary>
    readonly Thread worker;
    /// <summary>ウィンドウで選んだ送り先（どのスレッドからも読む）。</summary>
    volatile PrintTarget? target;
    /// <inheritdoc/>
    public PrintTarget? Target => target;
    /// <inheritdoc/>
    public string Status { get; private set; } = L.T("送り先なし", "No printer");
    /// <inheritdoc/>
    public event Action<PrintTarget>? Moved;
    /// <summary>送り先へ送った行の数。</summary>
    internal int Sent {
        get; private set;
    }
    /// <summary>最後の送り出しが失敗したか。</summary>
    internal bool Failed {
        get; private set;
    }
    // Worker's own state.
    /// <summary>送り出しのスレッドが使っている送り先。</summary>
    PrintTarget? current;
    /// <summary>開いている USB プリンタ。手放している間は null。</summary>
    Stream? device;
    /// <summary>USB プリンタに印字したあと、まだ紙を送っていないか。</summary>
    bool unfed;
    // After a write that timed out, lines are dropped at once until printing pauses or the
    // target changes: tried one by one, each waited WriteTimeout and held the queue for minutes.
    // 時間切れのあとは、印字が止まるか送り先が替わるまで、開き直さずに行をすぐ捨てる
    // （1行ずつ試すと1行ごとに WriteTimeout 待ち、送り先の切り替えも何分も待たされた）。
    /// <summary>USB の書き込みが時間切れになり、行を捨てているか。</summary>
    bool jammed;
    // Linux cannot cancel a write that has started: it goes on in the background, and each
    // reopen left one more, all printed late once the paper was back.
    // Linux では始まった書き込みを取り消せず、裏で続く。開き直すたびに増え、紙を戻すとまとめて遅れて印字された。
    // Kept per printer: selecting another one and back still finds it.
    // 送り先ごとに持つ。別の送り先を選んで戻っても忘れない。
    /// <summary>送り先の ID ごとの、時間切れになった USB の書き込み。終わるまで、その送り先は開き直さない。</summary>
    readonly Dictionary<string, Task> stuck = [];
    /// <summary>ふつうのプリンタへ1つの印刷として出す、たまった行。</summary>
    readonly List<byte[]> job = [];
    /// <summary>たまった行を描くフォント。</summary>
    byte[] jobFont = [];
    /// <summary>最後に行を受けた時刻と、たまった印刷の最初の行の時刻（UTC）。</summary>
    DateTime last, jobStarted;
    /// <summary>送り出しのスレッドを始める（送り先はまだない。<see cref="Select"/> で決める）。</summary>
    /// <param name="openUsb">USB の機器を書き込み用に開く処理。</param>
    protected PrintWorker(Func<string, Stream> openUsb) {
        OpenUsb = openUsb;
        worker = new Thread(Run) { IsBackground = true, Name = "PokeCom printer" };
        // STA: a printer that asks where to save (a PDF printer) shows a dialog.
        if (OperatingSystem.IsWindows())
            worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }
    /// <summary>USB の送り先を開く。</summary>
    /// <param name="at">送り先。</param>
    /// <returns>書き込み用のストリーム。</returns>
    protected virtual Stream Open(PrintTarget at) => OpenUsb(at.Id);
    /// <summary>行を、ふつうのプリンタで1つの印刷として出す。失敗なら例外を投げる。</summary>
    /// <param name="printer">送り先。</param>
    /// <param name="lines">印刷する行。</param>
    /// <param name="font">ROM の文字フォント。</param>
    protected abstract void Print(PrintTarget printer, byte[][] lines, byte[] font);
    /// <summary>別のパスで見つかった送り先に替え、<see cref="Moved"/> で知らせる（送り出しのスレッドから呼ぶ）。</summary>
    /// <param name="to">見つかった送り先。</param>
    protected void MoveTo(PrintTarget to) {
        current = to;
        target = to;
        Moved?.Invoke(to);
    }
    /// <inheritdoc/>
    public void Select(PrintTarget? next) {
        target = next;
        Post(() => {
            Settle();
            current = next;
            Status = next is null ? L.T("送り先なし", "No printer") : L.T("待機中: ", "Ready: ") + next.Label;
            Failed = false;
        });
    }
    /// <inheritdoc/>
    public void Line(byte[] line, byte[] font) {
        if (target is not null)
            Post(() => Send([line], font));
    }
    /// <inheritdoc/>
    public void Sheet(IReadOnlyList<byte[]> lines, byte[] font) {
        byte[][] copy = [.. lines];
        if (copy.Length > 0)
            Post(() => {
                // Lines waiting for a job go out first: the sheet holds them too, and added
                // to the same job they printed twice.
                Settle();
                Send(copy, font);
                Settle();
            });
    }
    /// <inheritdoc/>
    public bool Flush(int timeout) {
        using var done = new ManualResetEventSlim();
        return Post(() => {
            Settle();
            done.Set();
        }) && done.Wait(timeout);
    }
    /// <summary>送り出しのスレッドに仕事を渡す。</summary>
    /// <param name="work">させる仕事。</param>
    /// <returns>渡せたか（閉じたあとなら <c>false</c>）。</returns>
    bool Post(Action work) {
        try {
            queue.Add(work);
            return true;
        } catch (InvalidOperationException) { return false; }
    }
    /// <summary>
    /// 送り出しのスレッドの本体：仕事を順にこなし、印字が止まって <see cref="IdleMs"/> たつか、
    /// たまった行が行数か時間の上限に達したら出し切る。
    /// </summary>
    void Run() {
        try {
            while (!queue.IsCompleted) {
                if (queue.TryTake(out var work, 200))
                    work();
                else if ((unfed || jammed || job.Count > 0) && (DateTime.UtcNow - last).TotalMilliseconds >= IdleMs)
                    Settle();
                bool jobFull = job.Count >= JobLines;
                if (jobFull || (job.Count > 0 && (DateTime.UtcNow - jobStarted).TotalSeconds >= JobSeconds))
                    Settle();
            }
        } catch (InvalidOperationException) { }
        Settle();
    }
    /// <summary>行を送り先へ送る（USB はすぐ印字し、ふつうのプリンタは1つの印刷にするためにためる）。</summary>
    /// <remarks>USB に書けなければ状態に理由を入れ、プリンタを手放す（その行は捨てる）。</remarks>
    /// <param name="lines">送る行。</param>
    /// <param name="font">ROM の文字フォント（空なら ASCII の文字で送る）。</param>
    void Send(IReadOnlyList<byte[]> lines, byte[] font) {
        if (current is null)
            return;
        last = DateTime.UtcNow;
        if (current.Kind == PrintTarget.Windows) {
            if (job.Count == 0)
                jobStarted = last;
            job.AddRange(lines);
            jobFont = font;
            return;
        }
        if (jammed || (stuck.TryGetValue(current.Id, out var old) && !old.IsCompleted)) {
            // Selecting the printer again showed "Ready" while its old write still hangs.
            // 選び直すと「待機中」に戻るが、前の書き込みがまだ止まっているので、捨てていることを示す。
            if (!Failed)
                Fail(new IOException(NotTaking()));
            return;
        }
        try {
            if (device is null) {
                device = Open(current);
                Write(ThermalRaster.Reset);
            }
            foreach (var line in lines) {
                Write(font.Length > 0 ? ThermalRaster.Line(line, font) : ThermalRaster.PlainText(line));
                Sent++;
            }
            unfed = true;
            Failed = false;
            Status = L.T($"印字しました（{Sent}行）: ", $"Printed ({Sent} lines): ") + current.Label;
        } catch (Exception ex) {
            // A device that failed is let go of: kept, every later line went to the dead handle.
            Fail(ex);
            unfed = false;
            Drop();
        }
    }
    /// <summary>開いている USB プリンタにバイトを書く（<see cref="WriteTimeout"/> まで待つ）。</summary>
    /// <param name="bytes">書くバイト。</param>
    /// <exception cref="IOException">時間内に受け付けられないとき（紙切れ、カバーが開いているなど）や、書けないとき。</exception>
    void Write(byte[] bytes) {
        using var cancel = new CancellationTokenSource(WriteTimeout);
        var write = device!.WriteAsync(bytes, 0, bytes.Length, cancel.Token);
        try {
            // WaitAsync too: Linux cannot cancel a write that has started, only stop waiting for it.
            // Linux では始まった書き込みを取り消せないので、待つのをやめる（WaitAsync）。
            write.WaitAsync(cancel.Token).GetAwaiter().GetResult();
            device.Flush();
        } catch (OperationCanceledException) {
            jammed = true;
            stuck[current!.Id] = write;
            throw new IOException(NotTaking());
        }
    }
    /// <summary>プリンタが書き込みを受け付けないときの理由の文。</summary>
    static string NotTaking() => L.T(
        "プリンタが受け付けません（紙切れ、カバーが開いている、など）。",
        "The printer is not taking data (out of paper, cover open...).");
    /// <summary>印字が止まったときの後始末：USB は紙を送って機器を放し、ふつうのプリンタはためた行を印刷する。</summary>
    void Settle() {
        jammed = false;
        FeedAndRelease();
        PrintJob();
    }
    /// <summary>USB プリンタに印字したあとなら紙を <see cref="ThermalRaster.FeedDots"/> ドット送り、プリンタを閉じる。</summary>
    void FeedAndRelease() {
        try {
            if (device is not null && unfed)
                Write(ThermalRaster.Feed(ThermalRaster.FeedDots));
        } catch (Exception ex) {
            Fail(ex);
        } finally {
            unfed = false;
            Drop();
        }
    }
    /// <summary>USB プリンタを閉じる（閉じるときの失敗は無視する）。</summary>
    void Drop() {
        try {
            device?.Dispose();
        } catch (Exception) { }
        device = null;
    }
    /// <summary>たまった行を、ふつうのプリンタへ1つの印刷として出す（<see cref="Print"/>）。失敗すれば状態に理由を入れる。</summary>
    void PrintJob() {
        if (job.Count == 0 || current is not { Kind: PrintTarget.Windows } printer)
            return;
        var lines = job.ToArray();
        job.Clear();
        try {
            Print(printer, lines, jobFont);
            Sent += lines.Length;
            Failed = false;
            Status = L.T($"印刷しました（{lines.Length}行）: ", $"Printed ({lines.Length} lines): ") + printer.Label;
        } catch (Exception ex) { Fail(ex); }
    }
    /// <summary>失敗したことを記録し、状態を「印刷できません」に理由を続けた文にする。</summary>
    /// <param name="ex">起きた例外。</param>
    void Fail(Exception ex) {
        Failed = true;
        Status = L.T("印刷できません: ", "Could not print: ") + ex.Message;
    }
    /// <summary>送り出しを止める（たまった分は出してから）。</summary>
    /// <remarks>仕事の受け付けを終え、送り出しのスレッドの終わりを最大5秒待つ。</remarks>
    public void Dispose() {
        queue.CompleteAdding();
        worker.Join(5000);
    }
}

/// <summary>このシステムのプリンタの送り出しと、送り先の一覧。</summary>
internal static class PrintOut
{
    /// <summary>このシステムの送り出しを始める。</summary>
    /// <returns>Windows なら <see cref="PrintOutput"/>、それ以外なら <see cref="LinePrinter"/>。</returns>
    internal static IPrintOut Open() => OperatingSystem.IsWindows() ? new PrintOutput() : new LinePrinter();
    /// <summary>今つながっている送り先の一覧（このシステムで見つかるもの）。</summary>
    /// <returns>見つかった送り先。なければ空のリスト。</returns>
    internal static List<PrintTarget> Find() =>
        OperatingSystem.IsWindows() ? PrintTarget.FindWindows() : LinePrinter.Find();
}
