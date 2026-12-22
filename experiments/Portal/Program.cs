using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CefSharp;
using CefSharp.Wpf;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed class PortalPolicy : CefSharp.Handler.RequestHandler
{
    internal static bool Allowed(string address) =>
        Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.IsDefaultPort &&
        uri.Host is "soporte.viteka.es" or "viteka-farmacias.atlassian.net" or "id.atlassian.com";

    protected override bool OnBeforeBrowse(IWebBrowser browser,IBrowser instance,IFrame frame,IRequest request,bool gesture,bool redirect)
        => frame.IsMain && request.Url!="about:blank" && !Allowed(request.Url);
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool smoke=args is ["--check"];
        string directory=Path.Combine(Path.GetTempPath(),"VitekaLab-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var app=new Application();
        var options=new CefSettings{RootCachePath=Path.Combine(directory,"cef"),CachePath=""};
        Cef.Initialize(options);
        var win=new Window{Title="Viteka · Comparar navegadores",Width=1160,Height=760,MinWidth=740,MinHeight=450,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=Brushes.WhiteSmoke};
        var layout=new DockPanel{Margin=new Thickness(16)};
        win.Content=layout;
        var header=new StackPanel{Background=new LinearGradientBrush(Color.FromRgb(5,49,44),Color.FromRgb(7,119,99),0)};
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(new TextBlock{Text="Portal de soporte · Prueba de carga sin credenciales",FontSize=21,
            Foreground=Brushes.White,Margin=new Thickness(16,12,16,6)});
        var tools=new WrapPanel{Margin=new Thickness(10)};
        header.Children.Add(tools);
        var grid=new Grid();
        layout.Children.Add(grid);
        var cef=new ChromiumWebBrowser{RequestHandler=new PortalPolicy(),IsEnabled=false,Focusable=false};
        var edge=new WebView2{IsEnabled=false,Focusable=false};
        TextBlock Column(string engine,FrameworkElement child){
            var box=new DockPanel{Margin=new Thickness(6)};
            Grid.SetColumn(box,grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(box);
            var heading=new TextBlock{Text=engine,FontSize=17,FontWeight=FontWeights.Bold,Foreground=Brushes.DarkSlateGray};
            var status=new TextBlock{Text="Iniciando…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,10)};
            foreach(var text in new[]{heading,status}){DockPanel.SetDock(text,Dock.Top);box.Children.Add(text);}
            box.Children.Add(child);
            return status;
        }
        var left=Column("WebView2",edge);
        var right=Column("Chromium · CefSharp",cef);
        var elapsed=new Stopwatch();
        bool doneEdge=false,doneCef=false,started=false;
        int result=smoke?1:0;
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        cef.IsBrowserInitializedChanged+=(_,_)=>{if(cef.IsBrowserInitialized)ready.TrySetResult(true);};
        var limit=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(35)};
        limit.Tick+=(_,_)=>{
            limit.Stop();
            if(!doneEdge)left.Text="Tiempo agotado · 35 s";
            if(!doneCef)right.Text="Tiempo agotado · 35 s";
            if(smoke)win.Close();
        };
        void Finish(){
            if(!doneEdge||!doneCef)return;
            limit.Stop();
            if(smoke){result=0;win.Close();}
        }
        cef.FrameLoadEnd+=(_,e)=>{
            if(!e.Frame.IsMain||!PortalPolicy.Allowed(e.Url))return;
            string detail=new Uri(e.Url).Host+" · HTTP "+e.HttpStatusCode+" · "+elapsed.ElapsedMilliseconds+" ms";
            win.Dispatcher.InvokeAsync(()=>{right.Text=detail;doneCef=true;Finish();});
        };
        cef.LoadError+=(_,e)=>{
            if(!e.Frame.IsMain||e.ErrorCode==CefErrorCode.Aborted)return;
            string error=e.ErrorCode.ToString();
            win.Dispatcher.InvokeAsync(()=>{right.Text=error;doneCef=true;Finish();});
        };
        void Route(string label,string url){
            var button=new Button{Content=label,Margin=new Thickness(6),Padding=new Thickness(16,8,16,8),Background=Brushes.White,Foreground=Brushes.DarkSlateGray};
            button.Click+=(_,_)=>{
                if(started){
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!,url.Contains("soporte.viteka")?"--alias":"--direct"){UseShellExecute=false});
                    win.Close();return;
                }
                started=true;
                left.Text=right.Text="Conectando…";
                elapsed.Restart();limit.Start();
                edge.CoreWebView2.Navigate(url);
                cef.Address=url;
            };
            tools.Children.Add(button);
        }
        win.Loaded+=async(_,_)=>{
            try{
                var environment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(directory,"edge"));
                await edge.EnsureCoreWebView2Async(environment);
                var core=edge.CoreWebView2;
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.NavigationStarting+=(_,e)=>e.Cancel=!PortalPolicy.Allowed(e.Uri);
                core.NewWindowRequested+=(_,e)=>e.Handled=true;
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.NavigationCompleted+=(_,e)=>{
                    if(!started||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)return;
                    left.Text=(e.IsSuccess?new Uri(core.Source).Host+" · HTTP "+e.HttpStatusCode:e.WebErrorStatus.ToString())+" · "+elapsed.ElapsedMilliseconds+" ms";
                    doneEdge=true;Finish();
                };
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(25));
                if(smoke){result=0;win.Close();return;}
                left.Text=right.Text="Elige una ruta para comparar ambos motores.";
                Route("Acceso directo a Atlassian","https://viteka-farmacias.atlassian.net/servicedesk/customer/portals");
                Route("Vía soporte.viteka.es","https://soporte.viteka.es/");
                if(args is ["--direct"] or ["--alias"])
                    ((Button)tools.Children[args[0]=="--direct"?0:1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }catch(Exception ex){
                left.Text="No se pudo iniciar la comparación · "+ex.GetType().Name;
                if(smoke)win.Close();
            }
        };
        app.Run(win);
        limit.Stop();
        edge.Dispose();cef.Dispose();
        Cef.Shutdown();
        try{Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        return result;
    }
}
