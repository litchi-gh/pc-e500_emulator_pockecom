// SPDX-License-Identifier: GPL-2.0-or-later
namespace PokeCom;

/// <summary>新しい版のお知らせ（変更点、ダウンロードのページ、更新のしかた。インストール版はインストーラーを起動できる）。</summary>
internal sealed class UpdateDialog : ThemedForm
{
    /// <summary>「この版は通知しない」を押したか。</summary>
    internal bool Skip {get;private set;}
    /// <summary>新しいインストーラーを起動したか（エミュレータを終わらせる）。</summary>
    internal bool Started {get;private set;}
    CancellationTokenSource? download;
    /// <summary>ウィンドウを作る。</summary>
    /// <param name="release">新しい版</param>
    /// <param name="way">更新のしかた（Installer なら「インストール」のボタンを出す）</param>
    internal UpdateDialog(Release release,UpdateWay way=UpdateWay.Page)
    {
        bool install=way==UpdateWay.Installer;
        Text=L.T("新しいバージョンのお知らせ","New version");FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;ShowInTaskbar=false;
        StartPosition=FormStartPosition.CenterParent;Font=Fonts.Ui;ClientSize=new Size(install?700:620,480);
        var body=new Panel{Dock=DockStyle.Fill,Padding=new Padding(16,16,16,8)};
        var heading=new Label{Text=L.T($"新しいバージョン {release.Tag} が公開されています（今のバージョンは {UpdateCheck.Current}）。",$"Version {release.Tag} is out (this is {UpdateCheck.Current})."),Dock=DockStyle.Top,Height=30,Font=Fonts.UiBold};
        var card=new CardPanel{Title=L.T("変更点","Changes"),Dock=DockStyle.Fill};
        var notes=new TextBox{Text=release.Notes.Length>0?release.Notes:release.Name,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,BorderStyle=BorderStyle.None};
        card.Controls.Add(notes);
        // The installed copy updates by running the new installer, the zip copy by unpacking over itself.
        string how=install
            ?L.T("「インストール」を押すと、新しいインストーラー（-setup.exe）をダウンロードして、リリースのものと同じか（SHA-256）を確かめてから起動します。エミュレータは状態を保存して終わります。ROM・RAM・設定はそのまま残ります。","Install downloads the new installer (-setup.exe), checks that it is the release's own (SHA-256) and starts it. The emulator saves its state and quits. ROMs, RAM and settings stay.")
            :L.T("更新：エミュレータを終了して、ダウンロードした zip を今の PC-E500.exe のフォルダに上書きで展開します。ROM・RAM・設定はそのまま残ります。インストーラー版（-setup.exe）なら、次からはこの画面から更新できます。","To update: quit the emulator and unpack the downloaded zip over the folder of PC-E500.exe. ROMs, RAM and settings stay. With the installer version (-setup.exe), updates can be started from here.");
        var howLabel=new NoteLabel(how,ClientSize.Width-32){Dock=DockStyle.Bottom,Padding=new Padding(0,8,0,0)};
        body.Controls.Add(card);body.Controls.Add(howLabel);body.Controls.Add(heading);
        var footer=new FooterBar();
        var close=footer.Add(L.T("閉じる","Close"),(_,_)=>Close(),DialogResult.Cancel);
        var skip=footer.Add(L.T("このバージョンは通知しない","Skip this version"));
        var open=footer.Add(L.T("ダウンロードのページを開く","Open the download page"));
        Controls.Add(body);Controls.Add(footer);
        open.Click+=(_,_)=>{try{UpdateCheck.Open(release.Url);Close();}catch(Exception ex){MessageBox.Show(ex.Message,"PC-E500",MessageBoxButtons.OK,MessageBoxIcon.Error);}};
        skip.Click+=(_,_)=>{Skip=true;Close();};
        AcceptButton=open;CancelButton=close;
        if(install) {
            var go=footer.Add(L.T("インストール","Install"));
            go.Click+=async (_,_)=>{
                go.Enabled=open.Enabled=skip.Enabled=false;
                download=new CancellationTokenSource();
                // The button shows how far the download is.
                var progress=new Progress<double>(p=>go.Text=$"{p:P0}");
                try {
                    await UpdateCheck.StartInstallerAsync(release,progress,download.Token);
                    Started=true;Close();
                } catch(OperationCanceledException) {
                } catch(Exception ex) {
                    if(!IsDisposed)MessageBox.Show(this,ex.Message,"PC-E500",MessageBoxButtons.OK,MessageBoxIcon.Error);
                } finally {
                    download.Dispose();download=null;
                    if(!IsDisposed && !Started){go.Text=L.T("インストール","Install");go.Enabled=open.Enabled=skip.Enabled=true;}
                }
            };
            AcceptButton=go;
        }
        // Closed while downloading, the download stops.
        FormClosing+=(_,_)=>download?.Cancel();
        // The notes open unselected, with the button ready.
        ActiveControl=(Control)AcceptButton;Shown+=(_,_)=>notes.Select(0,0);
    }
}
