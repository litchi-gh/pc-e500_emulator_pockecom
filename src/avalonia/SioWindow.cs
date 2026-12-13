// SPDX-License-Identifier: GPL-2.0-or-later
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
namespace PokeCom;

// The PC end of the 15-pin serial port (COM:, src/native/serial.h): plug it in, give the machine a file
// or text to take (LOAD "COM:", INPUT # after OPEN "COM:"), and see or save what it sent (SAVE "COM:",
// PRINT #). The speed and form are the machine's own (OPEN "COM:…"): this end follows them. As in the
// PC-G850 emulator, the Linux window has no COM port bridge (the Windows one does).
// 15 ピンのシリアルの PC の側：つなぎ、本体に受け取らせるファイルや文字を渡し、本体が送ったものを見る・保存する。速さと形は本体の設定に合わせる。
// PC-G850 エミュレータと同じく、Linux の窓には COM ポートの中継はない（Windows の窓にはある）。
/// <summary>「15ピン通信」のウィンドウ。</summary>
internal sealed class SioWindow : AppWindow
{
    readonly Func<Core?> read;
    readonly Func<bool> getConnected;
    readonly Action<bool> setConnected;
    readonly Func<List<byte>> received;
    readonly CheckBox connect=new(){Content=new TextBlock{Text=L.T("PC をつなぐ（CS・CD を上げ、本体の送るものを受け、渡したものを送る）","Plug in the PC (CS and CD up; takes what the machine sends and sends what it is given)"),TextWrapping=TextWrapping.Wrap}};
    readonly TextBlock settings=Ui.Note("",600);
    readonly CheckBox asText=new(){IsChecked=true,Content=new TextBlock{Text=L.T("テキストとして送る（改行を本体の行末にし、最後に EOF のコードを付ける）","Send as text (newlines as the machine's end of line, its end-of-file code last)"),TextWrapping=TextWrapping.Wrap}};
    readonly TextBox outgoing=new(){AcceptsReturn=true,FontFamily=Ui.Mono,Height=90,TextWrapping=TextWrapping.NoWrap};
    readonly TextBlock pending=Ui.Label(""),count=Ui.Label("");
    readonly TextBox incoming=new(){IsReadOnly=true,AcceptsReturn=true,FontFamily=Ui.Mono,Height=150,TextWrapping=TextWrapping.NoWrap};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(250)};
    int shown=-1;
    bool filling;
    /// <param name="read">今のコア</param>
    /// <param name="getConnected">つないでいるか</param>
    /// <param name="setConnected">つなぐ・外す</param>
    /// <param name="received">本体が送ったバイト（メインウィンドウがためる）</param>
    internal SioWindow(Func<Core?> read,Func<bool> getConnected,Action<bool> setConnected,Func<List<byte>> received) : base(L.T("15ピン通信（シリアル）","15-pin serial"),680) {
        this.read=read;this.getConnected=getConnected;this.setConnected=setConnected;this.received=received;
        var body=new StackPanel{Spacing=10,Children={
            Ui.CardOf(L.T("つなぎ方","Connection"),Ui.Stack(connect,settings,Ui.Note(L.T("速さ・形・行末・EOF は、本体の OPEN \"COM:…\" の設定に合わせます。本体の RR（受信可）が上がっている間だけ本体へ送ります。",
                "The speed, form, end of line and end-of-file code follow the machine's OPEN \"COM:…\". Bytes go to the machine only while its RR (ready to receive) is up."),600))),
            Ui.CardOf(L.T("PC → 本体（LOAD \"COM:\"、INPUT #）","PC → machine (LOAD \"COM:\", INPUT #)"),Ui.Stack(asText,outgoing,Ui.Row(
                Ui.Button(L.T("ファイルを送る...","Send a file..."),()=>_=TryAsync(SendFile)),
                Ui.Button(L.T("下の文字を送る","Send the text below"),()=>_=TryAsync(()=>{Send(System.Text.Encoding.UTF8.GetBytes(outgoing.Text??""),asText.IsChecked==true);return Task.CompletedTask;})),
                Ui.Button(L.T("送るのをやめる","Stop sending"),()=>{read()?.SioClear();Refresh();}),pending))),
            Ui.CardOf(L.T("本体 → PC（SAVE \"COM:\"、PRINT #）","Machine → PC (SAVE \"COM:\", PRINT #)"),Ui.Stack(incoming,Ui.Row(
                Ui.Button(L.T("保存...","Save..."),()=>_=TryAsync(SaveReceived)),
                Ui.Button(L.T("消す","Clear"),()=>{received().Clear();shown=-1;Refresh();}),count)))}};
        Fill(body,Ui.Footer(null,Ui.Button(L.T("閉じる","Close"),Close)));
        connect.IsCheckedChanged+=(_,_)=>{if(filling)return;_=TryAsync(()=>{if((connect.IsChecked==true)!=getConnected())setConnected(connect.IsChecked==true);Refresh();return Task.CompletedTask;});};
        timer.Tick+=(_,_)=>Refresh();
        Opened+=(_,_)=>{Refresh();timer.Start();};Closed+=(_,_)=>timer.Stop();
        Refresh();
    }
    async Task TryAsync(Func<Task> action){try{await action();}catch(Exception ex){await Ask.Message(this,ex.Message,Title??"");}}
    /// <summary>本体の線（ER・RR・RS）を読みやすく。</summary>
    static string Lines(Core core) {
        int l=core.SioLines;
        string On(int bit,string name)=>name+((l&bit)!=0?"↑":"↓");
        return $"{On(0x40,"ER")} {On(0x20,"RR")} {On(0x10,"RS")}";
    }
    /// <summary>つなぎ方、送っていない数、受け取ったものの表示を読み直す。</summary>
    void Refresh() {
        var core=read();
        bool on=core is not null && getConnected();
        filling=true;try{if((connect.IsChecked==true)!=on)connect.IsChecked=on;}finally{filling=false;}
        connect.IsEnabled=core is not null;
        settings.Text=core is null?"":L.T("本体の設定: ","The machine's setting: ")+SioText.Settings(core)+"　"+Lines(core);
        pending.Text=core is null?"":L.T($"送っていないもの {core.SioPending} バイト",$"{core.SioPending} bytes still to send");
        var got=received();
        if(got.Count!=shown && core is not null) {
            shown=got.Count;
            var (text,unknown)=SioText.FromMachine(got.ToArray(),SioText.EndOfFileCode(core),SioText.XonXoff(core));
            incoming.Text=text;incoming.CaretIndex=text.Length;
            count.Text=L.T($"{got.Count} バイト",$"{got.Count} bytes")+(unknown>0?L.T($"（表せない {unknown} バイトは「?」）",$" ({unknown} shown as ?)"):"");
        }
    }
    /// <summary>本体へ送るバイトを渡す（つないでいなければ、つなぐ）。</summary>
    internal void Send(byte[] data,bool text) {
        var core=read()??throw new InvalidOperationException(L.T("ROMが読み込まれていません。","No ROM is loaded."));
        if(!getConnected())setConnected(true);
        if(text)data=SioText.ForMachine(core,new System.Text.UTF8Encoding(false).GetString(data));
        if(data.Length==0)return;
        int n=core.SioSend(data);
        if(n<data.Length)throw new InvalidOperationException(L.T($"{data.Length} バイトのうち {n} バイトしか入れられませんでした。",$"Only {n} of {data.Length} bytes could be queued."));
        Refresh();
    }
    async Task SendFile() {
        if(await Ui.OpenFile(this,null,Ui.Type(L.T("BASIC・テキスト","BASIC and text"),"*.bas","*.txt"),Ui.Type(L.T("すべてのファイル","All files"),"*")) is not string path)return;
        if(new FileInfo(path).Length>0x10000)throw new InvalidDataException(L.T("64KB を超えるファイルは送れません。","Files larger than 64KB cannot be sent."));
        Send(File.ReadAllBytes(path),asText.IsChecked==true);
    }
    async Task SaveReceived() {
        if(await Ui.SaveFile(this,null,"RECEIVED.txt","txt",Ui.Type(L.T("テキスト","Text"),"*.txt","*.bas"),Ui.Type(L.T("そのままのバイト","The bytes as they came"),"*.bin")) is not string path)return;
        // .txt and .bas as text in UTF-8; anything else as the bytes the machine sent.
        // .txt と .bas は UTF-8 のテキストに、ほかは本体が送ったバイトのまま。
        if(Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".bas" && read() is {} core) {
            var (text,_)=SioText.FromMachine(received().ToArray(),SioText.EndOfFileCode(core),SioText.XonXoff(core));
            AtomicFile.Write(path,new System.Text.UTF8Encoding(false).GetBytes(text));
            return;
        }
        AtomicFile.Write(path,received().ToArray());
    }
    /// <summary>テスト用：受け取ったものの表示。</summary>
    internal string TestReceived=>incoming.Text??"";
    internal void TestRefresh()=>Refresh();
}
