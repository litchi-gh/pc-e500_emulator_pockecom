// SPDX-License-Identifier: GPL-2.0-or-later
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
namespace PokeCom;

/// <summary>音声の出力（48kHz・モノラル）。Windows は waveOut、Linux は ALSA。</summary>
/// <remarks>
/// 使い方：<see cref="Open"/> で開き、コマごとに <see cref="Submit"/> で本体の音を渡す。速さ 1x のときは
/// <see cref="Pace"/> の倍率で本体を進める。開けなかったときも例外は出さず、<see cref="Error"/> に理由が入る。
/// </remarks>
internal interface ISound : IDisposable
{
    /// <summary>消音するか。</summary>
    bool Muted {
        get; set;
    }
    /// <summary>音量（0〜1）。</summary>
    float Volume {
        get; set;
    }
    /// <summary>再生のエラー（なければ null）。</summary>
    string? Error {
        get;
    }
    /// <summary>サンプルを預ける。たまりすぎたら古いものから捨てる。</summary>
    /// <param name="samples">サンプル（48kHz、16 ビット符号付き）。</param>
    /// <param name="count"><paramref name="samples"/> の先頭から使うサンプル数。</param>
    void Submit(short[] samples, int count);
    /// <summary>預けたサンプルを捨てる（一時停止や ROM の切り替えのとき）。</summary>
    void Flush();
    /// <summary>
    /// 本体を進める速さの倍率（たまり具合を目標に戻す。消音中や出力がないときは 1）。UI スレッドから呼ぶ。
    /// </summary>
    double Pace();
    /// <summary>今のシステムの音声の出力を開く。</summary>
    /// <returns>Windows なら <see cref="WaveSound"/>、ほかは <see cref="AlsaSound"/>。開けなくても返す（理由は <see cref="Error"/>）。</returns>
    internal static ISound Open() => OperatingSystem.IsWindows() ? new WaveSound() : new AlsaSound();
}

/// <summary>Windows の音声（AudioOutput をそのまま使う）。</summary>
[SupportedOSPlatform("windows")]
internal sealed class WaveSound : ISound
{
    /// <summary>実際に音を出す waveOut の出力。</summary>
    readonly AudioOutput output = new();
    /// <summary>消音するか（<see cref="AudioOutput.Muted"/> をそのまま読み書きする）。</summary>
    public bool Muted {
        get => output.Muted; set => output.Muted = value;
    }
    /// <summary>音量（0〜1。<see cref="AudioOutput.Volume"/> をそのまま読み書きする）。</summary>
    public float Volume {
        get => output.Volume; set => output.Volume = value;
    }
    /// <summary>再生のエラー（なければ null。<see cref="AudioOutput.Error"/> のまま）。</summary>
    public string? Error => output.Error;
    /// <summary>サンプルを <see cref="AudioOutput.Submit"/> に預ける。</summary>
    /// <param name="samples">サンプル（48kHz）。</param>
    /// <param name="count">使うサンプル数。</param>
    public void Submit(short[] samples, int count) => output.Submit(samples, count);
    /// <summary>預けたサンプルを捨てる（<see cref="AudioOutput.Flush"/>）。</summary>
    public void Flush() => output.Flush();
    /// <summary>本体を進める速さの倍率を返す（<see cref="AudioOutput.Pace"/>）。</summary>
    /// <returns>倍率（1 の前後。消音中や出力がないときは 1）。</returns>
    public double Pace() => output.Pace();
    /// <summary>waveOut の出力を閉じる。</summary>
    public void Dispose() => output.Dispose();
}

// libasound is on every Ubuntu desktop, and its "default" device goes to
// PipeWire. A thread of its own writes: snd_pcm_writei blocks until the device
// has room, which paces it. The buffer is 60 ms; what waits behind it is capped,
// the oldest going, so a late frame never becomes lasting delay.
/// <summary>
/// Linux の音声（ALSA の既定の出力。Ubuntu では PipeWire につながる）。書き込みは専用のスレッドで行う。
/// </summary>
internal sealed class AlsaSound : ISound
{
    /// <summary>ALSA のライブラリの名前。</summary>
    const string Lib = "libasound.so.2";
    /// <summary>ALSA の snd_pcm_open：PCM デバイスを開く。</summary>
    /// <param name="pcm">開いた PCM のハンドル。</param>
    /// <param name="name">デバイスの名前（"default" など）。</param>
    /// <param name="stream">向き（0 は再生）。</param>
    /// <param name="mode">開き方（0 はブロックする）。</param>
    /// <returns>0 以上なら成功、負ならエラー番号。</returns>
    [DllImport(Lib)]
    static extern int snd_pcm_open(out IntPtr pcm, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int stream, int mode);
    /// <summary>ALSA の snd_pcm_set_params：形式、チャンネル数、サンプリング周波数、遅延をまとめて決める。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <param name="format">サンプルの形式（<see cref="FormatS16Le"/>）。</param>
    /// <param name="access">並べ方（<see cref="AccessInterleaved"/>）。</param>
    /// <param name="channels">チャンネル数。</param>
    /// <param name="rate">サンプリング周波数（Hz）。</param>
    /// <param name="resample">ALSA に周波数の変換を任せるなら 1。</param>
    /// <param name="latency">デバイスのバッファの長さ（マイクロ秒）。</param>
    /// <returns>0 以上なら成功、負ならエラー番号。</returns>
    [DllImport(Lib)]
    static extern int snd_pcm_set_params(
        IntPtr pcm, int format, int access, uint channels, uint rate, int resample, uint latency);
    /// <summary>ALSA の snd_pcm_writei：サンプルを書く（デバイスに空きができるまで待つ）。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <param name="buffer">書くサンプル。</param>
    /// <param name="frames">書くフレーム数（モノラルなのでサンプル数）。</param>
    /// <returns>書いたフレーム数。負ならエラー番号。</returns>
    [DllImport(Lib)] static extern nint snd_pcm_writei(IntPtr pcm, short[] buffer, nuint frames);
    /// <summary>ALSA の snd_pcm_recover：サンプルが足りなくなったデバイスや、中断したデバイスを立て直す。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <param name="error">snd_pcm_writei が返したエラー番号。</param>
    /// <param name="silent">1 ならメッセージを出さない。</param>
    /// <returns>0 なら立て直せた、負ならエラー番号。</returns>
    [DllImport(Lib)] static extern int snd_pcm_recover(IntPtr pcm, int error, int silent);
    /// <summary>ALSA の snd_pcm_drop：デバイスにたまったサンプルを捨てて止める。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <returns>0 なら成功、負ならエラー番号。</returns>
    [DllImport(Lib)] static extern int snd_pcm_drop(IntPtr pcm);
    /// <summary>ALSA の snd_pcm_prepare：止めたデバイスを、また書ける状態にする。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <returns>0 なら成功、負ならエラー番号。</returns>
    [DllImport(Lib)] static extern int snd_pcm_prepare(IntPtr pcm);
    /// <summary>ALSA の snd_pcm_close：PCM デバイスを閉じる。</summary>
    /// <param name="pcm">PCM のハンドル。</param>
    /// <returns>0 なら成功、負ならエラー番号。</returns>
    [DllImport(Lib)] static extern int snd_pcm_close(IntPtr pcm);
    /// <summary>ALSA の snd_strerror：エラー番号の説明の文字列。</summary>
    /// <param name="error">エラー番号（負の値）。</param>
    /// <returns>UTF-8 の文字列へのポインタ（ALSA のもの。解放しない）。</returns>
    [DllImport(Lib)] static extern IntPtr snd_strerror(int error);
    // The values snd_pcm_set_params takes for 16-bit little-endian samples, interleaved.
    // snd_pcm_set_params に渡す値（16 ビット・リトルエンディアン、インターリーブ）。
    /// <summary>FormatS16Le は SND_PCM_FORMAT_S16_LE、AccessInterleaved は SND_PCM_ACCESS_RW_INTERLEAVED の値。</summary>
    const int FormatS16Le = 2, AccessInterleaved = 3;
    /// <summary>
    /// Rate はサンプリング周波数（Hz）、Chunk は1回に書くサンプル数、Latency はデバイスのバッファ（マイクロ秒、60 ms）、
    /// MaxQueued は書く前にためておく上限（サンプル。超えたら古いものから捨てる）、Primer は書き始める前にためる量（サンプル）。
    /// </summary>
    const int Rate = 48000, Chunk = 256, Latency = 60000, MaxQueued = Chunk * 16, Primer = Chunk * 8;
    /// <summary><see cref="queued"/> を守るロック。</summary>
    readonly object gate = new();
    /// <summary>デバイスに書くのを待っているサンプル。</summary>
    readonly Queue<short> queued = new();
    /// <summary>書き込みのスレッドを起こす合図（サンプルが来たとき、止めるとき）。</summary>
    readonly AutoResetEvent work = new(false);
    /// <summary>書き込みのスレッド（デバイスを開けなかったときは null）。</summary>
    readonly Thread? worker;
    /// <summary>ALSA の PCM のハンドル（開けなかったときは <see cref="IntPtr.Zero"/>）。</summary>
    readonly IntPtr pcm;
    /// <summary>running は書き込みのスレッドを続けるか、resetWanted はデバイスのサンプルを捨ててやり直すよう頼まれたか。</summary>
    volatile bool running = true, resetWanted;
    /// <summary>直流を除くフィルターの、1つ前の入力と出力。</summary>
    double lastInput, lastOutput;
    // The device holds its 60 ms; the pace keeps the primer waiting behind it.
    /// <summary>たまり具合から、本体を進める速さの倍率を決めるもの。</summary>
    readonly AudioPace pace = new();
    /// <summary>消音するか（消音中に預けられたサンプルは捨てる）。</summary>
    public bool Muted {
        get; set;
    }
    /// <summary>音量（0〜1。初めは 0.5）。書き込みのスレッドがサンプルにかける。</summary>
    public float Volume { get; set; } = 0.5f;
    // Written by the writer thread, read by the UI thread.
    // 書き込みのスレッドが書き、UI のスレッドが読む。
    /// <summary><see cref="Error"/> の中身。</summary>
    volatile string? error;
    /// <summary><see cref="Delivered"/> の中身。</summary>
    long delivered;
    /// <summary><see cref="Underruns"/> の中身。</summary>
    int underruns;
    /// <summary>開けなかったときや再生に失敗したときの理由（なければ null）。書き込みのスレッドが書き換える。</summary>
    public string? Error {
        get => error;
        private set => error = value;
    }
    /// <summary>デバイスに渡したサンプル数（テスト用）。どのスレッドから読んでもよい。</summary>
    internal long Delivered => Interlocked.Read(ref delivered);
    /// <summary>デバイスのサンプルが足りなくなり、立て直した回数（テスト用）。どのスレッドから読んでもよい。</summary>
    internal int Underruns => Volatile.Read(ref underruns);
    /// <summary>
    /// ALSA の既定の出力を 16 ビット・モノラル・48kHz で開き、書き込みのスレッドを始める。
    /// </summary>
    /// <remarks>
    /// 開けなかったときは例外を出さず、理由を <see cref="Error"/> に入れる。そのときは書き込みのスレッドを作らず、
    /// <see cref="Submit"/> は何もしない。libasound がないとき（<see cref="DllNotFoundException"/>）も同じ。
    /// </remarks>
    internal AlsaSound() {
        try {
            int result = snd_pcm_open(out pcm, "default", 0, 0);
            // S16_LE, interleaved, one channel.
            if (result >= 0)
                result = snd_pcm_set_params(pcm, FormatS16Le, AccessInterleaved, 1, Rate, 1, Latency);
            if (result < 0)
                throw new InvalidOperationException(Marshal.PtrToStringUTF8(snd_strerror(result)));
        } catch (Exception ex) {
            Error = L.T("音声出力を開けません: ", "Could not open the audio output: ") + ex.Message;
            if (pcm != IntPtr.Zero)
                snd_pcm_close(pcm);
            pcm = IntPtr.Zero;
            return;
        }
        worker = new Thread(Pump) { IsBackground = true, Name = "PokeCom audio" };
        worker.Start();
    }
    /// <summary>サンプルを待ち行列に入れ、書き込みのスレッドを起こす。</summary>
    /// <remarks>
    /// 消音中は待ち行列を空にし、渡されたサンプルも捨てる。<see cref="MaxQueued"/> を超えた分は古いものから捨てる。
    /// デバイスを開けなかったときは何もしない。どのスレッドから呼んでもよい。
    /// </remarks>
    /// <param name="samples">サンプル（48kHz）。</param>
    /// <param name="count"><paramref name="samples"/> の先頭から使うサンプル数。</param>
    public void Submit(short[] samples, int count) {
        if (pcm == IntPtr.Zero)
            return;
        lock (gate) {
            if (Muted) {
                queued.Clear();
                return;
            }
            for (int i = 0; i < count; i++)
                queued.Enqueue(samples[i]);
            while (queued.Count > MaxQueued)
                queued.Dequeue();
        }
        work.Set();
    }
    /// <summary>
    /// 待ち行列を捨て、書き込みのスレッドにデバイスのサンプルも捨てさせる（一時停止や ROM の切り替えのとき）。
    /// </summary>
    /// <remarks>次に書くのは、また <see cref="Primer"/> だけたまってから。</remarks>
    public void Flush() {
        lock (gate)
            queued.Clear();
        pace.Reset();
        resetWanted = true;
        work.Set();
    }
    /// <summary>
    /// 本体を進める速さの倍率を返す。待ち行列が <see cref="Primer"/> より多ければ 1 より小さく、少なければ大きい。
    /// </summary>
    /// <remarks>UI スレッドから呼ぶ（<see cref="AudioPace"/> は1つのスレッドから使う）。</remarks>
    /// <returns>倍率（1 ± 0.02）。デバイスを開けなかったときと消音中は 1。</returns>
    public double Pace() {
        int waiting;
        lock (gate)
            waiting = queued.Count;
        return pcm == IntPtr.Zero || Muted ? 1 : pace.Rate(waiting, Primer);
    }
    /// <summary>
    /// 書き込みのスレッドの本体：待ち行列から <see cref="Chunk"/> ずつ取り出し、直流分を除いて音量をかけ、デバイスに書く。
    /// </summary>
    /// <remarks>
    /// 初めと、サンプルが足りなくなったあとは、<see cref="Primer"/> だけたまるまで書かない。snd_pcm_writei がデバイスの空きを
    /// 待つので、書く速さはデバイスが決める。立て直せないエラーのときは <see cref="Error"/> に理由を入れ、200 ミリ秒待つ。
    /// <see cref="Dispose"/> が running を false にすると終わる。
    /// </remarks>
    void Pump() {
        bool primed = false;
        var chunk = new short[Chunk];
        while (running) {
            if (resetWanted) {
                resetWanted = false;
                snd_pcm_drop(pcm);
                snd_pcm_prepare(pcm);
                lastInput = lastOutput = 0;
                primed = false;
            }
            bool take;
            lock (gate) {
                // A cushion before the first write, so that the device does not run dry at once.
                if (!primed && queued.Count >= Primer)
                    primed = true;
                take = primed && queued.Count >= Chunk;
                if (take)
                    for (int i = 0; i < Chunk; i++)
                        chunk[i] = queued.Dequeue();
            }
            if (!take) {
                work.WaitOne(4);
                continue;
            }
            // A first-order high-pass filter takes off the level the samples sit at, then the volume.
            // 1 次のハイパスフィルターで直流分を除いてから、音量をかける。
            for (int i = 0; i < Chunk; i++) {
                double sample = chunk[i];
                lastOutput = 0.995 * (lastOutput + sample - lastInput);
                lastInput = sample;
                chunk[i] = (short)Math.Clamp(lastOutput * Volume, -32767, 32767);
            }
            nint wrote = snd_pcm_writei(pcm, chunk, Chunk);
            if (wrote < 0) {
                // Run dry (or suspended): started again, with a cushion.
                Interlocked.Increment(ref underruns);
                primed = false;
                int result = snd_pcm_recover(pcm, (int)wrote, 1);
                Error = result < 0
                    ? L.T("音声再生に失敗: ", "Audio playback failed: ") + Marshal.PtrToStringUTF8(snd_strerror(result))
                    : null;
                if (result < 0)
                    Thread.Sleep(200);
            } else {
                Error = null;
                Interlocked.Add(ref delivered, wrote);
            }
        }
    }
    /// <summary>書き込みのスレッドを止め、デバイスを閉じる。</summary>
    /// <remarks>
    /// スレッドが 2 秒で終わらなかったとき（とデバイスを開けなかったとき）は、デバイスを閉じずにそのまま戻る。
    /// </remarks>
    public void Dispose() {
        running = false;
        work.Set();
        if (worker is null || !worker.Join(2000))
            return;
        snd_pcm_drop(pcm);
        snd_pcm_close(pcm);
        work.Dispose();
    }
}
