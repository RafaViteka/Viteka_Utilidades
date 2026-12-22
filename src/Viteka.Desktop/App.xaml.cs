using System.Windows;
using Microsoft.Web.WebView2.Core;
namespace Viteka.Desktop;

public partial class App : Application
{
    internal static bool SmokeTest { get; private set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        // StartupUri's setter rejects null. Leave its default unset for the
        // monitor and assign the normal window only on the regular app path.
        if(e.Args is ["--check-update-notice"]){base.OnStartup(e);UpdateCompanion.CheckNotice();return;}
        if(e.Args is ["--watch-update",var manifest]) { UpdateCompanion.Run(manifest); return; }
        if(e.Args is ["--daily-state",var mode,var token]){Shutdown(LocalTasks.ChangeDaily(mode,token));return;}
        if(e.Args is ["--daily-state","schedule",var revision,var option]){Shutdown(LocalTasks.ChangeDaily("schedule",revision,option));return;}
        SmokeTest = e.Args.Contains("--smoke-ui");
        if (e.Args.Contains("--check-webview-runtime"))
        {
            try { CoreWebView2Environment.GetAvailableBrowserVersionString(); Shutdown(0); }
            catch (WebView2RuntimeNotFoundException) { Shutdown(2); }
            return;
        }
        if (SmokeTest) DispatcherUnhandledException += (_, args) => { WriteSmokeFailure(args.Exception, "dispatcher"); args.Handled = true; Shutdown(1); };
        try { WindowsShellIntegration.RegisterIdentity(); }
        catch (Exception exception) { if (SmokeTest) { WriteSmokeFailure(exception, "shell-startup"); Shutdown(1); return; } throw; }
        if(e.Args is ["--check-pause"]){
            base.OnStartup(e);
            try{
                var pause=new PauseWindow();
                pause.ContentRendered+=(_,_)=>pause.Close();
                pause.Show();
            }catch{Shutdown(1);}
            return;
        }
        if(e.Args is ["--viteka-tasks"]){
            base.OnStartup(e);
            try{MainWindow=new PauseWindow(); MainWindow.Show();}
            catch{MessageBox.Show("No se pudo abrir la ventana de pausa. Comprueba la instalación del servidor.");Shutdown(1);}
            return;
        }
        StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
        base.OnStartup(e);
    }
    private static void WriteSmokeFailure(Exception exception, string stage)
    {
        var report = Environment.GetEnvironmentVariable("VITEKA_UI_SMOKE_REPORT");
        if (!string.IsNullOrWhiteSpace(report)) System.IO.File.WriteAllText(report, System.Text.Json.JsonSerializer.Serialize(new { passed = false, stage, error = exception.ToString() }));
    }
}
