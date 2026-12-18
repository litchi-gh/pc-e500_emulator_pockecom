// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
namespace PokeCom;

/// <summary>
/// 音声の出力（Windows の waveOut、48kHz・モノラル）。
/// UI スレッドは Submit でサンプルを預けるだけで、デバイスへの書き込みは専用のスレッドが行う。
/// </summary>
internal sealed class AudioOutput : IDisposable
{
    /// <summary>音の形式（WAVEFORMATEX）。</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        /// <summary>形式の種類（1 は PCM）とチャンネル数。</summary>
        public ushort tag, channels;
        /// <summary>1秒のサンプル数と、1秒のバイト数。</summary>
        public uint rate, bytes;
        /// <summary>1サンプルのバイト数、1サンプルのビット数、続く追加の情報のバイト数。</summary>
        public ushort align, bits, extra;
    }
    /// <summary>デバイスに渡すバッファ1つ（WAVEHDR）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        /// <summary>サンプルのある所。</summary>
        public IntPtr data;
        /// <summary>サンプルのバイト数と、録音で使うバイト数（再生では使わない）。</summary>
        public uint length, recorded;
        /// <summary>呼び出し側が自由に使える値（ここでは使わない）。</summary>
        public UIntPtr user;
        /// <summary>WHDR_ のフラグ（再生し終えると <see cref="WHDR_DONE"/>）と、繰り返す回数（使わない）。</summary>
        public uint flags, loops;
        /// <summary>Windows が使う。</summary>
        public IntPtr next;
        /// <summary>Windows が使う。</summary>
        public UIntPtr reserved;
    }
    /// <summary>再生のデバイスを開く。</summary>
    /// <param name="handle">開いたデバイスのハンドル。</param>
    /// <param name="device">デバイスの番号（<see cref="uint.MaxValue"/> は WAVE_MAPPER、既定のデバイス）。</param>
    /// <param name="format">音の形式。</param>
    /// <param name="callback">通知を受けるコールバック（使わないので <see cref="IntPtr.Zero"/>）。</param>
    /// <param name="instance">通知に付ける値（<see cref="IntPtr.Zero"/>）。</param>
    /// <param name="flags">開き方のフラグ（<c>0</c>）。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")]
    static extern uint waveOutOpen(
        out IntPtr handle, uint device, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    /// <summary>バッファを再生に使えるよう準備する。</summary>
    /// <param name="handle">デバイスのハンドル。</param>
    /// <param name="header">バッファのヘッダー（<see cref="Header"/>）のある所。</param>
    /// <param name="size">ヘッダーの大きさ（バイト）。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);
    /// <summary>準備したバッファをデバイスの再生の列に加える（ストリームを始め直すときは長く待たされることがある）。</summary>
    /// <param name="handle">デバイスのハンドル。</param>
    /// <param name="header">バッファのヘッダーのある所。</param>
    /// <param name="size">ヘッダーの大きさ（バイト）。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);
    /// <summary>再生し終えたバッファの準備を解く（このあとメモリを放せる）。</summary>
    /// <param name="handle">デバイスのハンドル。</param>
    /// <param name="header">バッファのヘッダーのある所。</param>
    /// <param name="size">ヘッダーの大きさ（バイト）。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    /// <summary>再生を止め、列のバッファをすべて再生し終えた扱いにする。</summary>
    /// <param name="handle">デバイスのハンドル。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr handle);
    /// <summary>デバイスを閉じる。</summary>
    /// <param name="handle">デバイスのハンドル。</param>
    /// <returns>MMRESULT（成功なら <c>0</c>）。</returns>
    [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr handle);
    /// <summary>Windows のタイマーの細かさを上げる（<see cref="timeEndPeriod"/> と対で呼ぶ）。</summary>
    /// <param name="period">細かさ（ミリ秒）。</param>
    /// <returns>成功なら <c>0</c>（TIMERR_NOERROR）。</returns>
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    /// <summary><see cref="timeBeginPeriod"/> で上げたタイマーの細かさを戻す。</summary>
    /// <param name="period"><see cref="timeBeginPeriod"/> に渡したのと同じ値（ミリ秒）。</param>
    /// <returns>成功なら <c>0</c>。</returns>
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    /// <summary>ヘッダーの flags：デバイスがバッファを再生し終えた（WHDR_DONE）。</summary>
    const uint WHDR_DONE = 1;

    // waveOutWrite is not the quick hand-off its name suggests. winmm sits on the
    // Windows audio engine, and a write that has to start or restart a stream blocks
    // whoever called it: measured on this machine at 94 ms on average and 1.4 s at
    // worst, 18 times in 26 seconds. That used to happen on the UI thread, which is
    // also the thread that steps the CPU, reads the keyboard and repaints the LCD, so
    // every one of those blocks froze the whole machine - a key pressed during one
    // did not reach the ROM until it ended. Nothing but this thread touches the
    // device now. Submit copies samples under a lock and returns.
    // Cushion is what the device holds - 4 x 256 samples is 21 ms, the delay from
    // the machine driving XOUT to the click being heard. Staging has to hold a whole
    // frame on top of that, because one 15.6 ms frame hands over 740 samples in one
    // go: capping the total at Cushion+1 chunks left the staging queue 256 samples,
    // so two thirds of every frame was thrown away, the device kept running dry, and
    // only 1.15 s of the 26 s produced ever reached it.
    // Cushion is what the device is kept holding. 8 x 256 samples is 42 ms, and that
    // number is not a taste setting: below about 32 ms this device runs dry between
    // frames, and every write that has to restart a stopped stream blocks its caller.
    // At the 21 ms this had before, waveOutWrite took 91 ms on average and 1.4 s at
    // worst, and only 6% of the audio the machine produced ever reached the speaker.
    // At 42 ms it never runs dry, waveOutWrite returns in under a millisecond, and
    // 97% gets through. Slack is what may queue behind the cushion while a late
    // frame catches up; past that the oldest samples go, because anything kept here
    // is delay that nothing ever drains.
    /// <summary>
    /// 1回にデバイスへ渡すサンプル数、デバイスに持たせておくチャンクの数、その後ろに待たせてよいチャンクの数、
    /// たまってよい最大のサンプル数。
    /// </summary>
    const int Chunk = 256, Cushion = 8, Slack = 8, MaxBuffered = Chunk * (Cushion + Slack);
    /// <summary><see cref="queued"/>・<see cref="inFlight"/>・<see cref="primed"/> を守るロック。</summary>
    readonly object gate = new();
    /// <summary>預けられ、まだデバイスに渡していないサンプル。</summary>
    readonly Queue<short> queued = new();
    /// <summary>デバイスに渡し、まだ再生し終えていないバッファ（書き込み用のスレッドだけが使う）。</summary>
    readonly List<(IntPtr Header, IntPtr Data)> pending = [];
    /// <summary>書き込み用のスレッドを起こす合図。</summary>
    readonly ManualResetEventSlim work = new(false);
    /// <summary>書き込み用のスレッド（<see cref="Pump"/>）。</summary>
    readonly Thread worker;
    /// <summary>開いたデバイス（開けなければ <see cref="IntPtr.Zero"/>）。</summary>
    IntPtr device;
    /// <summary>直流分を除くフィルターの、前の入力と前の出力。</summary>
    double previous, filtered;
    /// <summary>デバイスに最初の分（<see cref="Cushion"/> チャンク）を渡し始めたか。</summary>
    bool primed;
    /// <summary>書き込み用のスレッドを続けるかどうかと、デバイスを止めてやり直すかどうか。</summary>
    volatile bool running = true, resetWanted;
    /// <summary>デバイスが持っているバッファの数。</summary>
    volatile int outstanding;
    // A chunk taken from the queue but not yet handed to the device. Counted, or
    // a burst landing in that moment filled the queue to the cap again, one chunk over.
    // 取り出してまだデバイスに渡していないチャンクの数（数えないと、その間に上限を1チャンク超える）。
    int inFlight;
    // Kept for the smoke test: it is the only way to see the starvation collapse,
    // which is silent from the outside apart from the audio being wrong.
    // Written by the writer thread, read by the UI thread.
    // 書き込み用のスレッドが書き、UI のスレッドが読む。
    /// <summary><see cref="Delivered"/> の中身。</summary>
    long delivered;
    /// <summary><see cref="Restarts"/> の中身。</summary>
    int restarts;
    /// <summary><see cref="Error"/> の中身。</summary>
    volatile string? error;
    /// <summary>デバイスに渡したサンプル数（テスト用）。どのスレッドから読んでもよい。</summary>
    internal long Delivered => Interlocked.Read(ref delivered);
    /// <summary>デバイスが空になり、最初から渡し直した回数（テスト用）。どのスレッドから読んでもよい。</summary>
    internal int Restarts => Volatile.Read(ref restarts);
    /// <summary>消音するか。</summary>
    internal bool Muted;
    /// <summary>音量（0〜1）。</summary>
    internal float Volume = 0.5f;
    /// <summary>再生のエラー（なければ null）。書き込み用のスレッドが書き換える。</summary>
    internal string? Error {
        get => error;
        private set => error = value;
    }
    // What the device is holding, and everything buffered ahead of it.
    /// <summary>デバイスが持っているバッファの数（1つ <see cref="Chunk"/> サンプル）。</summary>
    internal int PendingCount => outstanding;
    /// <summary>まだ再生していないサンプル数の合計（預けた分、取り出し中の分、デバイスが持つ分）。</summary>
    internal int BufferedSamples {
        get {
            lock (gate)
                return queued.Count + (outstanding + inFlight) * Chunk;
        }
    }
    // What the pace keeps buffered: the cushion in the device, and two chunks
    // waiting behind it, well under the cap so a stalled frame still fits.
    /// <summary>速さの調整で保つサンプル数。</summary>
    const int Target = Chunk * (Cushion + 2);
    /// <summary>たまり具合から本体の速さを決める。</summary>
    readonly AudioPace pace = new();
    /// <summary>本体を進める速さの倍率（たまり具合を目標に戻す。消音中や出力がないときは 1）。UI スレッドから呼ぶ。</summary>
    /// <returns>倍率（0.98〜1.02）。</returns>
    internal double Pace() => device == IntPtr.Zero || Muted ? 1 : pace.Rate(BufferedSamples, Target);

    /// <summary>デバイスを開き、書き込み用のスレッドを始める。</summary>
    /// <remarks>開けなくても例外は投げず、<see cref="Error"/> に理由を入れる（そのあと預けた音は捨てる）。</remarks>
    internal AudioOutput() {
        // A default Windows timer only fires every ~15.6 ms, which is both the audio
        // cushion this has to keep and the emulator's input latency.
        timeBeginPeriod(1);
        var format = new Format { tag = 1, channels = 1, rate = 48000, bytes = 96000, align = 2, bits = 16 };
        uint result = waveOutOpen(out device, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (result != 0) {
            device = IntPtr.Zero;
            Error = L.T(
                $"音声出力を開けません (MMRESULT {result})",
                $"Could not open the audio output (MMRESULT {result})");
        }
        worker = new Thread(Pump) { IsBackground = true, Name = "PokeCom audio" };
        worker.Start();
    }

    // Called from the UI thread once a frame. Everything buffered is delay, and a
    // stalled frame hands over a burst of catch-up audio in one go while the device
    // only ever takes the cushion, so the rest would sit here adding permanent lag
    // that nothing drains. Drop the oldest samples instead: a few skipped
    // milliseconds once beats hearing every click late for the rest of the session.
    /// <summary>サンプルを預ける。たまりすぎたら古いものから捨てる。</summary>
    /// <param name="samples">サンプル（48kHz）</param>
    /// <param name="count">使うサンプル数</param>
    /// <remarks>UI のスレッドからコマごとに呼ぶ。写してすぐ戻る。消音中は預けた分も捨てる。</remarks>
    internal void Submit(short[] samples, int count) {
        if (device == IntPtr.Zero)
            return;
        lock (gate) {
            if (Muted) {
                queued.Clear();
                return;
            }
            for (int i = 0; i < count; i++)
                queued.Enqueue(samples[i]);
            while (queued.Count > 0 && queued.Count + (outstanding + inFlight) * Chunk > MaxBuffered)
                queued.Dequeue();
        }
        work.Set();
    }

    /// <summary>預けたサンプルを捨て、デバイスを止めてやり直す（一時停止や ROM の切り替えのとき）。</summary>
    internal void Flush() {
        lock (gate)
            queued.Clear();
        pace.Reset();
        resetWanted = true;
        work.Set();
    }

    /// <summary>書き込み用のスレッド：再生が終わったバッファを片付け、デバイスが持つ量が足りなければ書き足す。</summary>
    void Pump() {
        while (running) {
            if (resetWanted) {
                resetWanted = false;
                if (device != IntPtr.Zero)
                    waveOutReset(device);
                Reap();
                previous = filtered = 0;
                primed = false;
            }
            Reap();
            bool wrote = false;
            if (pending.Count == 0 && primed) {
                primed = false;
                Interlocked.Increment(ref restarts);
            }
            while (device != IntPtr.Zero && pending.Count < Cushion && Take() is { } chunk) {
                Write(chunk);
                wrote = true;
            }
            if (wrote)
                continue;
            work.Reset();
            if (running)
                work.Wait(4);
        }
    }

    // Hold the first chunks back until there is a cushion to hand over: the device
    // goes silent the moment its queue runs out, and every one of those gaps clicks.
    /// <summary>預けたサンプルから1チャンク取り出す（最初は十分たまるまで待つ）。</summary>
    /// <returns><see cref="Chunk"/> サンプル。足りなければ null。</returns>
    short[]? Take() {
        lock (gate) {
            if (!primed) {
                if (queued.Count < Chunk * Cushion)
                    return null;
                primed = true;
            }
            if (queued.Count < Chunk)
                return null;
            var samples = new short[Chunk];
            for (int i = 0; i < Chunk; i++)
                samples[i] = queued.Dequeue();
            inFlight++;
            return samples;
        }
    }

    /// <summary>1チャンクを、直流分を除いて音量を掛け、デバイスに書く。</summary>
    /// <remarks>書けなければメモリを放し、<see cref="Error"/> に理由を入れる。書けたら <see cref="Error"/> を消す。</remarks>
    /// <param name="samples">1チャンクのサンプル。</param>
    void Write(short[] samples) {
        var data = Marshal.AllocHGlobal(samples.Length * 2);
        var header = Marshal.AllocHGlobal(Marshal.SizeOf<Header>());
        short[] pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++) {
            double sample = samples[i];
            filtered = 0.995 * (filtered + sample - previous);
            previous = sample;
            pcm[i] = (short)Math.Clamp(filtered * Volume, -32767, 32767);
        }
        Marshal.Copy(pcm, 0, data, pcm.Length);
        Marshal.StructureToPtr(new Header { data = data, length = (uint)pcm.Length * 2 }, header, false);
        uint size = (uint)Marshal.SizeOf<Header>();
        uint result = waveOutPrepareHeader(device, header, size);
        if (result == 0) {
            result = waveOutWrite(device, header, size);
            if (result != 0)
                waveOutUnprepareHeader(device, header, size);
        }
        if (result != 0) {
            Marshal.FreeHGlobal(data);
            Marshal.FreeHGlobal(header);
            Error = L.T($"音声再生に失敗 (MMRESULT {result})", $"Audio playback failed (MMRESULT {result})");
            lock (gate)
                inFlight--;
            return;
        }
        // A write that goes through again clears an earlier failure (a device that came back).
        Error = null;
        pending.Add((header, data));
        lock (gate) {
            inFlight--;
            outstanding = pending.Count;
        }
        Interlocked.Add(ref delivered, pcm.Length);
    }

    /// <summary>再生が終わったバッファを解放する。</summary>
    void Reap() {
        for (int i = pending.Count - 1; i >= 0; i--) {
            var buffer = pending[i];
            if ((Marshal.PtrToStructure<Header>(buffer.Header).flags & WHDR_DONE) == 0)
                continue;
            waveOutUnprepareHeader(device, buffer.Header, (uint)Marshal.SizeOf<Header>());
            Marshal.FreeHGlobal(buffer.Data);
            Marshal.FreeHGlobal(buffer.Header);
            pending.RemoveAt(i);
        }
        outstanding = pending.Count;
    }

    /// <summary>スレッドを止め、デバイスを閉じる。</summary>
    // The device and the buffers belong to the worker until it has ended. A write
    // can block for over a second, and tearing them down beside a worker still
    // inside it freed buffers the device was playing and disposed the event the
    // worker waits on, which threw on that thread and took the process down as it
    // closed. A worker that does not end in time is left the device: the process
    // is exiting, and Windows closes it then.
    // デバイスとバッファは、書き込み用のスレッドが終わるまでそのスレッドのもの。時間内に終わらなければ
    // ここでは片付けず、プロセスの終了時に Windows が閉じるのに任せる。
    public void Dispose() {
        running = false;
        work.Set();
        lock (gate)
            queued.Clear();
        if (worker.Join(3000)) {
            if (device != IntPtr.Zero) {
                waveOutReset(device);
                Reap();
                waveOutClose(device);
                device = IntPtr.Zero;
            }
            work.Dispose();
        }
        timeEndPeriod(1);
    }
}
