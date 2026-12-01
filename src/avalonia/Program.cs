// SPDX-License-Identifier: GPL-2.0-or-later
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
namespace PokeCom;

/// <summary>Avalonia 版（Ubuntu 向け。Windows でも動く）の入口。</summary>
internal static class Program
{
    /// <summary>起動の引数（ROM、--shot ファイル、--script ファイル）。</summary>
    internal static string[] Args=[];
    /// <summary>データのフォルダを使う権利（もう動いているものがあれば null。テストの起動では取らない）。</summary>
    internal static IDisposable? Hold;
    /// <summary>ほかのものが同じデータのフォルダで動いている。</summary>
    internal static bool Busy;
    [STAThread]
    static int Main(string[] args) {
        Args=args;
        try {
            if(!args.Contains("--shot") && !args.Contains("--script")) {
                Hold=AppFolders.Hold(AppFolders.Data(AppFolders.Program()));
                Busy=Hold is null;
            }
            return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        finally {Hold?.Dispose();}
    }
}

/// <summary>アプリケーション：テーマを決め、メインウィンドウを開く。</summary>
internal sealed class App : Application
{
    public override void Initialize() {
        Styles.Add(new FluentTheme());
        // Menus and dialogs too: their own default has no Japanese face on Ubuntu.
        Resources["ContentControlThemeFontFamily"]=Paint.Ui;
        RequestedThemeVariant=MainWindow.SavedTheme() switch{"Light"=>ThemeVariant.Light,"Dark"=>ThemeVariant.Dark,_=>SystemTheme.Read()};
    }
    public override void OnFrameworkInitializationCompleted() {
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow=Program.Busy
                ?new Avalonia.Controls.Window{Title="PC-E500",SizeToContent=Avalonia.Controls.SizeToContent.WidthAndHeight,CanResize=false,
                    Content=new Avalonia.Controls.TextBlock{Text=AppFolders.AlreadyRunning,Margin=new Thickness(24),MaxWidth=460,TextWrapping=Avalonia.Media.TextWrapping.Wrap}}
                :new MainWindow(Program.Args);
        base.OnFrameworkInitializationCompleted();
    }
}
