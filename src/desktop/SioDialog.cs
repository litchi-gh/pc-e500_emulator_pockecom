// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

// The PC end of the 15-pin serial port (COM:, src/native/serial.h): plug it in, give the machine a file
// or text to take (LOAD "COM:", INPUT # after OPEN "COM:"), and see or save what it sent (SAVE "COM:",
// PRINT #, LIST "COM:"). The speed and form are the machine's own (OPEN "COM:…"): this end follows them.
// The window follows the PC-G850 emulator's 11-pin SIO window, without its machine-code transfer (the
// PC-E500 has no monitor that takes Intel HEX).
// 15 ピンのシリアル（COM:）の PC の側：つなぎ、本体に受け取らせるファイルや文字を渡し（LOAD "COM:"、OPEN "COM:" のあとの INPUT #）、
// 本体が送ったもの（SAVE "COM:"、PRINT #）を見る・保存する。速さと形は本体の設定（OPEN "COM:…"）に合わせる。
// PC-G850 エミュレータの「11ピン通信」と同じ作り（PC-E500 には Intel HEX を受けるモニタがないので、機械語の転送はない）。
/// <summary>「15ピン通信」のウィンドウ。</summary>
internal sealed class SioDialog : ThemedForm
{
    readonly Func<Core?> read;
    readonly Func<bool> getConnected;
    readonly Action<bool> setConnected;
    readonly Func<List<byte>> received;
    readonly CheckBox connect=new(){AutoSize=true,Text=L.T("PC をつなぐ（CS・CD を上げ、本体の送るものを受け、渡したものを送る）","Plug in the PC (CS and CD up; takes what the machine sends and sends what it is given)")};
    readonly Label settings=new(){AutoSize=true,Font=Fonts.Small,ForeColor=Theme.SubText,Margin=new Padding(0,4,0,4)};
    readonly CheckBox asText=new(){AutoSize=true,Checked=true,Text=L.T("テキストとして送る（改行を本体の行末にし、最後に EOF のコードを付ける）","Send as text (newlines as the machine's end of line, its end-of-file code last)")};
    readonly TextBox outgoing=new(){Multiline=true,ScrollBars=ScrollBars.Vertical,Font=Fonts.Mono,Height=90,Width=560,AcceptsReturn=true};
    readonly Label pending=new(){AutoSize=true,Margin=new Padding(8,8,0,0)};
    readonly TextBox incoming=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Font=Fonts.Mono,Height=150,Width=560,WordWrap=false};
    readonly Label count=new(){AutoSize=true,Margin=new Padding(8,8,0,0)};
    readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    int shown=-1;
    readonly Func<SioComBridge?> com;
    readonly Func<string,int?,SioComBridge>? openCom;
    readonly Action? closeCom;
    readonly ComboBox ports=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=140};
    readonly FluentButton comButton=new(){Text=L.T("つなぐ","Open"),AutoSize=true,Margin=new Padding(6,0,0,0)};
    readonly CheckBox paced=new(){AutoSize=true,Text=L.T("1 行ごとに少し待つ（制御の線をつながずに実機へ送るとき）","Wait a little after each line (sending to a real machine without the control lines)")};
    readonly ComboBox speeds=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=190};
    static readonly int[] Speeds=[300,600,1200,2400,4800,9600];
    /// <summary>選んだ PC 側の速さ（本体の設定に合わせるなら null）。</summary>
    int? Speed()=>speeds.SelectedIndex>0?Speeds[speeds.SelectedIndex-1]:null;
    readonly Label comState=new(){AutoSize=true,MaximumSize=new Size(584,0),Margin=new Padding(0,4,0,0)};
    /// <summary>COM ポートの一覧を読み直す（選んでいたものは残す）。</summary>
    void FillPorts() {
        string? was=ports.SelectedItem as string??com()?.Name;
        ports.Items.Clear();
        string[] names;
        try{names=System.IO.Ports.SerialPort.GetPortNames().Distinct().OrderBy(n=>n.Length).ThenBy(n=>n,StringComparer.Ordinal).ToArray();}catch(Exception){names=[];}
        ports.Items.AddRange(names);
        if(was is not null && names.Contains(was))ports.SelectedItem=was;else if(names.Length>0)ports.SelectedIndex=0;
    }
    /// <param name="read">今のコア</param>
    /// <param name="getConnected">つないでいるか</param>
    /// <param name="setConnected">つなぐ・外す</param>
    /// <param name="received">本体が送ったバイト（メインウィンドウがためる）</param>
    /// <param name="com">PC の代わりにつないでいる COM ポート（なければ null）</param>
    /// <param name="openCom">COM ポートをつなぐ</param>
    /// <param name="closeCom">COM ポートを外す</param>
    internal SioDialog(Func<Core?> read,Func<bool> getConnected,Action<bool> setConnected,Func<List<byte>> received,
        Func<SioComBridge?>? com=null,Func<string,int?,SioComBridge>? openCom=null,Action? closeCom=null)
    {
        this.read=read;this.getConnected=getConnected;this.setConnected=setConnected;this.received=received;
        this.com=com??(()=>null);this.openCom=openCom;this.closeCom=closeCom;
        Text=L.T("15ピン通信（シリアル）","15-pin serial");FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;
        StartPosition=FormStartPosition.CenterParent;Font=Fonts.Ui;ClientSize=new Size(640,10);
        var body=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(16,16,16,8)};
        var top=new CardPanel{Title=L.T("つなぎ方","Connection"),Margin=new Padding(0,0,0,10)};var a=top.Stack(584);
        a.Controls.Add(connect);a.Controls.Add(settings);
        a.Controls.Add(new NoteLabel(L.T("速さ・形・行末・EOF は、本体の OPEN \"COM:…\" の設定に合わせます。本体の RR（受信可）が上がっている間だけ本体へ送ります。",
            "The speed, form, end of line and end-of-file code follow the machine's OPEN \"COM:…\". Bytes go to the machine only while its RR (ready to receive) is up."),584));
        body.Controls.Add(top);
        // A COM port in place of the PC: a real machine through a level converter, say (SioComBridge).
        // PC の代わりに COM ポートをつなぐ（レベル変換器の先の実機など。SioComBridge）。
        if(openCom is not null) {
            var port=new CardPanel{Title=L.T("COM ポート（実機などとつなぐ）","COM port (to a real machine, say)"),Margin=new Padding(0,0,0,10)};var p=port.Stack(584);
            var portRow=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0)};
            var refresh=new FluentButton{Text=L.T("更新","Refresh"),AutoSize=true,Margin=new Padding(6,0,0,0)};
            portRow.Controls.AddRange([ports,refresh,comButton]);
            var speedRow=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0,4,0,0)};
            speedRow.Controls.Add(new Label{AutoSize=true,Margin=new Padding(0,6,6,0),Text=L.T("PC 側の速さ","The PC's speed")});
            speeds.Items.Add(L.T("本体の設定に合わせる","As the machine's setting"));
            foreach(int s in Speeds)speeds.Items.Add($"{s} bps");
            speeds.SelectedIndex=this.com() is {FollowsMachine:false} open?Array.IndexOf(Speeds,open.Baud)+1:0;
            speedRow.Controls.Add(speeds);
            p.Controls.Add(portRow);p.Controls.Add(speedRow);p.Controls.Add(paced);p.Controls.Add(comState);
            p.Controls.Add(new NoteLabel(L.T("本体が送るものを COM ポートから出し、COM ポートに来たものを本体に渡します。ポートの速さは「PC 側の速さ」（つないだままでも変えられます）、語長・パリティ・ストップビットはつないだときの本体の設定です。どれも先の実機の設定と同じにしてください。フロー制御は RTS/CTS です。実機の 15 ピンは CMOS レベルなので、PC の RS-232C との間にはレベル変換器が要ります。",
                "What the machine sends goes out of the COM port, and what comes in goes to the machine. The port's speed is the PC's speed (it can change while open); its bits, parity and stop bits are the machine's setting when opened. Make them all the real machine's setting. The flow control is RTS/CTS. A real machine's 15 pins are CMOS level, so a level converter goes between it and a PC's RS-232C."),584));
            body.Controls.Add(port);
            refresh.Click+=(_,_)=>FillPorts();
            comButton.Click+=(_,_)=>Try(()=>{
                if(this.com() is not null){this.closeCom?.Invoke();Refresh2();return;}
                if(ports.SelectedItem is not string name)throw new InvalidOperationException(L.T("COM ポートを選んでください。","Choose a COM port."));
                var c=this.openCom!(name,Speed());c.Paced=paced.Checked;Refresh2();
            });
            paced.CheckedChanged+=(_,_)=>{if(this.com() is {} c)c.Paced=paced.Checked;};
            speeds.SelectedIndexChanged+=(_,_)=>{if(this.com() is {} c && read() is {} core){c.SetSpeed(Speed(),core);Refresh2();}};
            FillPorts();
        }
        var send=new CardPanel{Title=L.T("PC → 本体（LOAD \"COM:\"、INPUT #）","PC → machine (LOAD \"COM:\", INPUT #)"),Margin=new Padding(0,0,0,10)};var b=send.Stack(584);
        var sendRow=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0)};
        var file=new FluentButton{Text=L.T("ファイルを送る...","Send a file..."),AutoSize=true};
        var typed=new FluentButton{Text=L.T("下の文字を送る","Send the text below"),AutoSize=true,Margin=new Padding(6,0,0,0)};
        var drop=new FluentButton{Text=L.T("送るのをやめる","Stop sending"),AutoSize=true,Margin=new Padding(6,0,0,0)};
        sendRow.Controls.AddRange([file,typed,drop,pending]);
        b.Controls.Add(asText);b.Controls.Add(outgoing);b.Controls.Add(sendRow);
        body.Controls.Add(send);
        var recv=new CardPanel{Title=L.T("本体 → PC（SAVE \"COM:\"、PRINT #）","Machine → PC (SAVE \"COM:\", PRINT #)"),Margin=new Padding(0)};var c=recv.Stack(584);
        var recvRow=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0)};
        var save=new FluentButton{Text=L.T("保存...","Save..."),AutoSize=true};
        var clear=new FluentButton{Text=L.T("消す","Clear"),AutoSize=true,Margin=new Padding(6,0,0,0)};
        recvRow.Controls.AddRange([save,clear,count]);
        c.Controls.Add(incoming);c.Controls.Add(recvRow);
        body.Controls.Add(recv);
        var footer=new FooterBar();
        footer.Add(L.T("閉じる","Close"),(_,_)=>Close());
        Controls.Add(body);Controls.Add(footer);
        Load+=(_,_)=>{FitHeight(body,footer);Refresh2();timer.Start();};
        FormClosed+=(_,_)=>timer.Stop();
        timer.Tick+=(_,_)=>Refresh2();
        connect.CheckedChanged+=(_,_)=>Try(()=>{if(connect.Checked!=getConnected())setConnected(connect.Checked);Refresh2();});
        file.Click+=(_,_)=>Try(SendFile);
        typed.Click+=(_,_)=>Try(()=>Send(System.Text.Encoding.UTF8.GetBytes(outgoing.Text),asText.Checked));
        drop.Click+=(_,_)=>Try(()=>{read()?.SioClear();Refresh2();});
        save.Click+=(_,_)=>Try(SaveReceived);
        clear.Click+=(_,_)=>{received().Clear();shown=-1;Refresh2();};
        KeyPreview=true;KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){e.Handled=true;Close();}};
    }
    protected override void Dispose(bool disposing){if(disposing)timer.Dispose();base.Dispose(disposing);}
    void Try(Action action){try{action();}catch(Exception ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}}
    /// <summary>本体の線（ER・RR・RS）を読みやすく。</summary>
    static string Lines(Core core) {
        int l=core.SioLines;
        string On(int bit,string name)=>name+((l&bit)!=0?"↑":"↓");
        return $"{On(0x40,"ER")} {On(0x20,"RR")} {On(0x10,"RS")}";
    }
    /// <summary>つなぎ方、送っていない数、受け取ったものの表示を読み直す。</summary>
    void Refresh2() {
        var core=read();
        bool on=core is not null && getConnected();
        if(connect.Checked!=on)connect.Checked=on;
        connect.Enabled=core is not null;
        settings.Text=core is null?"":L.T("本体の設定: ","The machine's setting: ")+SioText.Settings(core)+"　"+Lines(core);
        pending.Text=core is null?"":L.T($"送っていないもの {core.SioPending} バイト",$"{core.SioPending} bytes still to send");
        if(openCom is not null) {
            var c=com();
            comButton.Text=c is null?L.T("つなぐ","Open"):L.T("外す","Close");
            ports.Enabled=c is null && core is not null;comButton.Enabled=core is not null;
            comState.Text=c is null?L.T("COM ポートにはつないでいません。","No COM port is open.")
                :L.T($"{c.Name} につないでいます（{c.Settings}）。COM から受けた {c.BytesIn} バイト、COM へ出した {c.BytesOut} バイト（出していないもの {c.Waiting} バイト）。",
                    $"{c.Name} is open ({c.Settings}). {c.BytesIn} bytes in from it, {c.BytesOut} out to it ({c.Waiting} waiting).")+(c.Error is string e?"\n× "+e:"");
            comState.ForeColor=c?.Error is not null?Color.Firebrick:ForeColor;
        }
        var got=received();
        if(got.Count!=shown && core is not null) {
            shown=got.Count;
            var (text,unknown)=SioText.FromMachine(got.ToArray(),SioText.EndOfFileCode(core),SioText.XonXoff(core));
            incoming.Text=text.Replace("\n","\r\n");incoming.SelectionStart=incoming.TextLength;incoming.ScrollToCaret();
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
        Refresh2();
    }
    void SendFile() {
        using var d=new OpenFileDialog{Filter=L.T("送れるファイル (*.bas;*.txt)|*.bas;*.txt|すべてのファイル|*.*","Files to send (*.bas;*.txt)|*.bas;*.txt|All files|*.*")};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        SendPath(d.FileName);
    }
    /// <summary>ファイルを送る（「テキストとして送る」なら本体の行末と EOF に合わせる）。</summary>
    internal void SendPath(string path) {
        if(new FileInfo(path).Length>0x10000)throw new InvalidDataException(L.T("64KB を超えるファイルは送れません。","Files larger than 64KB cannot be sent."));
        Send(File.ReadAllBytes(path),asText.Checked);
    }
    void SaveReceived() {
        using var d=new SaveFileDialog{Filter=L.T("テキスト (*.txt)|*.txt|BASIC (*.bas)|*.bas|そのままのバイト (*.bin)|*.bin|すべてのファイル|*.*",
            "Text (*.txt)|*.txt|BASIC (*.bas)|*.bas|The bytes as they came (*.bin)|*.bin|All files|*.*"),FileName="RECEIVED.txt"};
        if(d.ShowDialog(this)!=DialogResult.OK)return;
        // .txt and .bas as text in UTF-8 with the PC's newlines; anything else as the bytes the machine sent.
        // .txt と .bas は PC の改行の UTF-8 のテキストに、ほかは本体が送ったバイトのまま。
        var ext=Path.GetExtension(d.FileName).ToLowerInvariant();
        if(ext is ".txt" or ".bas" && read() is {} core) {
            var (text,_)=SioText.FromMachine(received().ToArray(),SioText.EndOfFileCode(core),SioText.XonXoff(core));
            AtomicFile.Write(d.FileName,new System.Text.UTF8Encoding(false).GetBytes(text.Replace("\n","\r\n")));
            return;
        }
        AtomicFile.Write(d.FileName,received().ToArray());
    }
    internal string TestReceived=>incoming.Text;
    internal void TestRefresh()=>Refresh2();
}
