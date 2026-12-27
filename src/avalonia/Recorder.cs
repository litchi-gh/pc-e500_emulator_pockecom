using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PokeCom;

/// <summary>画面の録画：本体の絵を 1280×720、60 コマ／秒で描き、本体の音と一緒に MP4 にする（Web 版と同じ大きさ）。</summary>
/// <remarks>
/// コマの時刻は本体の音のサンプルの数で決める（音と絵がずれない。一時停止の間は録らない）。
/// 書くのは別のスレッド（<see cref="IVideoEncoder"/>）。書くのが追いつかないコマは飛ばす。
/// <see cref="Audio"/> と <see cref="Capture"/> は UI スレッドから呼ぶ。
/// </remarks>
internal sealed class Recorder
{
    internal const int Width = 1280, Height = 720, Fps = 60, Rate = 48000;
    /// <summary>録画の長さの上限（秒）。</summary>
    internal const int MaxSeconds = 600;
    /// <summary>本体のまわりの色（Web 版と同じ）。</summary>
    static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x1e, 0x20, 0x24));
    /// <summary>描いて書き待ちにできるコマの数（これを超えたコマは飛ばす）。</summary>
    const int Frames = 8;
    /// <summary>録画のファイル（一時フォルダ。保存先が決まったら移す）。</summary>
    internal string TempPath { get; } = Path.Combine(Path.GetTempPath(), $"pc-e500-{Guid.NewGuid():N}.mp4");
    /// <summary>canvas は1コマの絵、body はケースの絵（変わったときだけ描き直す。描くのに時間がかかるため）。</summary>
    readonly RenderTargetBitmap canvas = new(new PixelSize(Width, Height)), body = new(new PixelSize(Width, Height));
    /// <summary>body に描いたときの <see cref="PocketView.CaseVersion"/>（まだ描いていなければ null）。</summary>
    int? bodyVersion;
    /// <summary>書くスレッドへ渡すもの：コマ（絵と番号）、音、終わり（どちらも null で、番号は動画のコマの数）。</summary>
    readonly BlockingCollection<(byte[]? Pixels, short[]? Sound, long Frame)> queue = [];
    /// <summary>書き終えて空いた絵の入れ物。</summary>
    readonly ConcurrentBag<byte[]> free = [];
    /// <summary>作った絵の入れ物の数。</summary>
    int made;
    /// <summary>受け取った音のサンプルの数と、最後に描いたコマの番号。</summary>
    long samples, frame = -1;
    readonly Thread worker;
    /// <summary>書くスレッドで起きた例外（なければ null）。</summary>
    Exception? failed;

    /// <summary>録画した長さ（秒）。</summary>
    internal double Seconds => samples / (double)Rate;
    /// <summary>書くのに失敗したか（<see cref="Stop"/> がその例外を投げる）。</summary>
    internal bool Failed => failed is not null;
    /// <summary>上限の長さになったか。</summary>
    internal bool Full => Seconds >= MaxSeconds;

    Recorder(TaskCompletionSource opened) {
        worker = new Thread(() => Work(opened)) {
            IsBackground = true,
            Name = "Recorder"
        };
        worker.Start();
    }
    /// <summary>録画を始める（MP4 のファイルを作り終えるまで待つ）。</summary>
    /// <returns>始めた録画。</returns>
    /// <exception cref="Exception">ファイルを作れないとき（Media Foundation や ffmpeg の失敗）。</exception>
    internal static async Task<Recorder> Start() {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new Recorder(opened);
        await opened.Task;
        return recorder;
    }
    /// <summary>本体の音を加える（録画の時刻が進む）。</summary>
    /// <param name="data">音のサンプル。</param>
    /// <param name="count">使うサンプルの数。</param>
    internal void Audio(short[] data, int count) {
        if (count <= 0 || queue.IsAddingCompleted)
            return;
        queue.Add((null, data[..count], 0));
        samples += count;
    }
    /// <summary>音の時刻が次のコマに進んでいれば、本体の絵を1コマ描いて書き待ちにする。</summary>
    /// <param name="view">本体の絵。</param>
    internal unsafe void Capture(PocketView view) {
        long now = samples * Fps / Rate;
        if (now <= frame || queue.IsAddingCompleted)
            return;
        frame = now;
        if (!free.TryTake(out var pixels)) {
            if (made == Frames)
                return;
            pixels = new byte[Width * Height * 4];
            made++;
        }
        var size = new Size(Width, Height);
        if (bodyVersion != view.CaseVersion) {
            bodyVersion = view.CaseVersion;
            using var g = body.CreateDrawingContext();
            g.FillRectangle(Background, new Rect(size));
            view.RenderFrame(g, size, true);
        }
        using (var g = canvas.CreateDrawingContext()) {
            g.DrawImage(body, new Rect(size));
            view.RenderFrame(g, size, false);
        }
        fixed (byte* at = pixels)
            canvas.CopyPixels(new PixelRect(0, 0, Width, Height), (IntPtr)at, pixels.Length, Width * 4);
        queue.Add((pixels, null, now));
    }
    /// <summary>録画を終え、ファイルを仕上げる。</summary>
    /// <returns>仕上げたファイル（<see cref="TempPath"/>）。</returns>
    /// <exception cref="Exception">書くのに失敗したとき（途中のファイルは消す）。</exception>
    internal async Task<string> Stop() {
        // The video lasts as long as the sound: the last picture fills the frames not drawn.
        queue.Add((null, null, (samples * Fps + Rate - 1) / Rate));
        queue.CompleteAdding();
        await Task.Run(worker.Join);
        canvas.Dispose();
        body.Dispose();
        if (failed is not null) {
            File.Delete(TempPath);
            throw failed;
        }
        return TempPath;
    }
    /// <summary>書くスレッド：ファイルを作り、渡されたコマと音を順に書いて仕上げる。</summary>
    /// <param name="opened">ファイルを作れたら（作れなければ例外で）終わる。</param>
    void Work(TaskCompletionSource opened) {
        IVideoEncoder encoder;
        try {
            encoder = VideoEncoder.Open(TempPath, Width, Height, Fps, Rate);
        } catch (Exception ex) {
            queue.CompleteAdding();
            failed = ex;
            opened.SetException(ex);
            return;
        }
        opened.SetResult();
        using (encoder)
            try {
                long frames = 0;
                foreach (var (pixels, sound, number) in queue.GetConsumingEnumerable()) {
                    if (pixels is not null) {
                        encoder.Video(pixels, number);
                        free.Add(pixels);
                    } else if (sound is not null)
                        encoder.Audio(sound);
                    else
                        frames = number;
                }
                encoder.Finish(frames);
            } catch (Exception ex) {
                failed = ex;
                // Only the UI thread ends the adding; what still comes is thrown away.
                foreach (var _ in queue.GetConsumingEnumerable()) { }
            }
    }
}
