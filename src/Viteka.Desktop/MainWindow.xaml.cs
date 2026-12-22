using System.IO;
using System.Text.Json;
using System.Diagnostics;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Viteka.Core;
namespace Viteka.Desktop;

public partial class MainWindow : Window
{

    private TaskCompletionSource<bool>? portalClosed;
    private void ApplyPortalLayout(bool show,double sidebar=220){

        NavigationWidth.Width=show?new GridLength(Math.Clamp(sidebar,60,400)):new GridLength(1,GridUnitType.Star);
        PortalWidth.Width=show?new GridLength(1,GridUnitType.Star):new GridLength(0);
        PortalHost.Visibility=show?Visibility.Visible:Visibility.Collapsed;
    }
    private void ClosePortal(object? sender,RoutedEventArgs e){portalClosed?.TrySetResult(true);}
    private async Task ShowPortal(string id, Action opened)
    {
        if(portalClosed is not null)throw new InvalidOperationException("Cierra el portal abierto antes de elegir otro perfil.");
        var user=await Access.RequireUserAsync();
        var directory=Path.Combine(store.DirectoryPath,"Support",Guid.NewGuid().ToString("N"));
        using var web=new Microsoft.Web.WebView2.Wpf.WebView2();
        var panel=new System.Windows.Controls.DockPanel{Margin=new Thickness(18,16,18,16)};
        web.Margin=new Thickness(0,10,0,0);
        var consent=new PortalConsent(store.DirectoryPath,$"{user.Id}:{id}");
        var template=(System.Windows.Controls.ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
          <Border x:Name="body" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" CornerRadius="9" Padding="{TemplateBinding Padding}" Background="{TemplateBinding Background}">
            <ContentPresenter VerticalAlignment="Center" HorizontalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="body" Property="Opacity" Value="0.8"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="body" Property="Opacity" Value="0.55"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
        var fill=new System.Windows.Controls.Button{Content="Rellenar perfil",ToolTip="Volver a completar el campo visible",Template=template,
            Background=new SolidColorBrush(Color.FromRgb(184,227,106)),Foreground=Brushes.DarkSlateGray,Height=34,FontWeight=FontWeights.SemiBold,Padding=new Thickness(14,0,14,0)};
        const string direct="https://viteka-farmacias.atlassian.net/servicedesk/customer/portals";
        var bar=new System.Windows.Controls.WrapPanel{Background=new LinearGradientBrush(Color.FromRgb(5,49,44),Color.FromRgb(7,119,99),0)};
        var tools=new System.Windows.Controls.Border{Background=bar.Background,CornerRadius=new CornerRadius(14,14,0,0),Padding=new Thickness(10,6,10,2),Child=bar};
        bar.Background=Brushes.Transparent;
        System.Windows.Controls.DockPanel.SetDock(tools,System.Windows.Controls.Dock.Top);
        var status=new System.Windows.Controls.TextBlock{Text="Iniciando navegador…",Margin=new Thickness(12,6,12,6),Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap};
        var info=new System.Windows.Controls.Border{Background=new SolidColorBrush(Color.FromRgb(5,49,44)),Child=status};
        System.Windows.Controls.DockPanel.SetDock(info,System.Windows.Controls.Dock.Top);
        info.CornerRadius=new CornerRadius(0,0,14,14);info.Padding=new Thickness(4,0,4,3);panel.Children.Add(tools);panel.Children.Add(info);panel.Children.Add(web);
        fill.Margin=new Thickness(5);

        var closed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        portalClosed=closed;
        PortalHost.Content=panel;
        ApplyPortalLayout(true);
        fill.IsEnabled=false;
        opened();
        System.Windows.Threading.DispatcherTimer? poll=null;
        try{
        var env=await CoreWebView2Environment.CreateAsync(null,directory);
        var options=env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled=true;
        await web.EnsureCoreWebView2Async(env,options);
        var core=web.CoreWebView2;
        consent.Restore(core.CookieManager);
        core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.IsPasswordAutosaveEnabled=false;
        core.Settings.IsGeneralAutofillEnabled=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.NewWindowRequested+=(_,args)=>args.Handled=true;
        core.PermissionRequested+=(_,args)=>args.State=CoreWebView2PermissionState.Deny;
        void Tool(string text,string hint,Action click){
            var button=new System.Windows.Controls.Button{Content=text,ToolTip=hint,Template=template,FontSize=16,Padding=new Thickness(11,0,11,0),Margin=new Thickness(3,5,3,5),Height=34,Background=new SolidColorBrush(Color.FromArgb(42,255,255,255)),Foreground=Brushes.White};
            button.Click+=(_,_)=>click();
            bar.Children.Add(button);
        }
        Tool("←","Atrás",()=>{if(core.CanGoBack)core.GoBack();});
        Tool("→","Adelante",()=>{if(core.CanGoForward)core.GoForward();});
        Tool("↻","Recargar",()=>core.Reload());
        bar.Children.Add(new System.Windows.Controls.TextBlock{Text="Portal de soporte",Foreground=Brushes.White,FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(16,0,24,0),VerticalAlignment=VerticalAlignment.Center});
        bar.Children.Add(fill);
        Tool("×","Cerrar portal",()=>ClosePortal(this,new RoutedEventArgs()));
        core.DownloadStarting+=(_,args)=>{args.Cancel=true;status.Text="Descarga bloqueada en el portal integrado.";};
        var timer=new Stopwatch();
        string host="";
        core.NavigationStarting+=(_,args)=>{
            fill.IsEnabled=false;
            if(!Uri.TryCreate(args.Uri,UriKind.Absolute,out var url)||url.Scheme!="https"||!url.IsDefaultPort||url.Host is not ("soporte.viteka.es" or "viteka-farmacias.atlassian.net" or "id.atlassian.com")){
                args.Cancel=true;status.Text="Redirección bloqueada por la política del portal.";return;
            }
            if(!args.IsRedirected)timer.Restart();
            host=url.Host;
            status.Text="Conectando con "+host+"…";
        };
        const string probe="""
        (()=>{
          const {origin,pathname}=location;
          const jira=origin==='https://viteka-farmacias.atlassian.net' && /^\/servicedesk\/customer\/user\/login\/?$/.test(pathname);
          const identity=origin==='https://id.atlassian.com' && /^\/login(\/|$)/.test(pathname);
          if(!(jira||identity)||window!==window.top)return '';
          const visible=selector=>Array.from(document.querySelectorAll(selector)).find(e=>e.getClientRects().length&&!e.disabled&&!e.readOnly&&getComputedStyle(e).visibility==='visible');
          const password=visible('input[type=password]:not([autocomplete=new-password])');
          const email=visible('input[type=email],input#user-email,input[name=user-email],input[autocomplete=email],input[autocomplete=username],input[name=username],input[name=email],input#username,input#email');
          const field=password||email;
          if(!field||field.value)return '';
          const kind=password?'password':'email';
          /*apply*/
          return kind;
        })()
        """;
        bool busyFill=false;
        var completed=new HashSet<string>();
        poll=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(650)};
        var deadline=DateTime.UtcNow.AddMinutes(3);
        async Task Populate(bool manual){
            if(busyFill||closed.Task.IsCompleted||!fill.IsEnabled)return;
            busyFill=true;
            try{
                string? kind=JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(probe));
                if(kind is not ("email" or "password")){
                    if(manual)status.Text="Abre el formulario de acceso y deja vacío el campo que quieras completar.";
                    return;
                }
                if(!manual&&completed.Contains(kind))return;
                if((await Access.RequireUserAsync()).Id!=user.Id)throw new AccessDeniedException();
                var data=await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="use",id}));
                if(closed.Task.IsCompleted||!fill.IsEnabled)return;
                string script=probe.Replace("/*apply*/","if(kind!=="+JsonSerializer.Serialize(kind)+")return '';const value="+data.GetProperty(kind).GetRawText()+
                    ";Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(field,value);for(const type of ['input','change'])field.dispatchEvent(new Event(type,{bubbles:true}));if(field.value!==value)return '';");
                if(await core.ExecuteScriptAsync(script)!=JsonSerializer.Serialize(kind))return;
                completed.Add(kind);
                status.Text=kind=="email"?"Correo completado · Pulsa Siguiente para continuar.":"Contraseña completada · Confirma el acceso en Atlassian.";
                if(kind=="password")poll.Stop();
            }catch{poll.Stop();status.Text="No se pudo completar el perfil. Comprueba los permisos y vuelve a intentarlo.";}
            finally{busyFill=false;}
        }
        poll.Tick+=async(_,_)=>{if(DateTime.UtcNow>deadline||closed.Task.IsCompleted)poll.Stop();else await Populate(false);};

        fill.Click+=async(_,_)=>await Populate(true);
        core.NavigationCompleted+=(_,args)=>{
            if(args.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled)return;
            bool ok=args.IsSuccess&&args.HttpStatusCode<400;
            if(ok&&!closed.Task.IsCompleted&&!completed.Contains("password"))poll.Start();
            fill.IsEnabled=ok;
            status.Text=host+" · "+(ok?"Conectado":(args.HttpStatusCode>=400?"HTTP "+args.HttpStatusCode:args.WebErrorStatus.ToString())+" · Comprueba la conexión y vuelve a intentarlo.");
        };
        if((await Access.RequireUserAsync()).Id!=user.Id)throw new AccessDeniedException();
        if(!closed.Task.IsCompleted)core.Navigate(direct);
        while(await Task.WhenAny(closed.Task,Task.Delay(5000))!=closed.Task)
            await consent.Save(core.CookieManager);
        await consent.Save(core.CookieManager);
        await core.Profile.ClearBrowsingDataAsync();
        }finally{
        poll?.Stop();
        if(portalClosed==closed)portalClosed=null;
        PortalHost.Content=null;
        if(!closing&&Browser.CoreWebView2 is not null)
            await Browser.CoreWebView2.ExecuteScriptAsync("window.dispatchEvent(new Event('viteka-portal-closed'))");
        PortalHost.Visibility=Visibility.Collapsed;
        if(!closing)ApplyPortalLayout(false);
        web.Dispose();
        try{Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    private const string Origin = "https://app.viteka.local";
    private readonly LocalStateStore store = App.SmokeTest ? new LocalStateStore(Path.Combine(Path.GetTempPath(), "VitekaUiSmoke-" + Guid.NewGuid().ToString("N"))) : LocalStateStore.ForCurrentUser();
    private readonly WindowsShellIntegration shell;
    private NixFarmaConnectionController? nixfarma;
    private bool smokeStarted;
    private readonly CancellationTokenSource lifetime = new();
    private AccessServiceClient? access;
    private DesktopUpdates? updates;
    private System.Windows.Threading.DispatcherTimer? maintenance;
    private LocalStateStore? profile;
    private string? profileId;
    private AccessServiceClient Access => access ?? throw new InvalidOperationException();
    private LocalStateStore Preferences => profile ?? store;
    private bool closing;
    public MainWindow()
    {
        InitializeComponent();
        if(ProductProfile.IsReview){Title="Viteka Conecta · Pruebas";ProductCaption.Text="Conecta · Pruebas";}
        shell = new WindowsShellIntegration(this);
        StateChanged += (_, _) => MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        // Install the monitor work-area hook before maximizing; keep restore/minimize controls available.
        SourceInitialized += (_, _) => WindowState = WindowState.Maximized;

        Loaded += async (_, _) => await InitializeBrowser();
        Closed += (_, _) => { closing = true; portalClosed?.TrySetResult(true); lifetime.Cancel(); maintenance?.Stop(); Browser.Dispose(); shell.Dispose(); updates?.Dispose(); access?.Dispose(); lifetime.Dispose(); };
    }
    private async Task InitializeBrowser()
    {
        try
        {
            access ??= new AccessServiceClient();
            nixfarma ??= new NixFarmaConnectionController(this, store.DirectoryPath, Access);
            updates ??= new DesktopUpdates(store.DirectoryPath, () => Access.RequireUserAsync(), Post, () => Access.IsLocalServer,
                () => Access.SaveResume(store.DirectoryPath), () => AccessServiceClient.DiscardResume(store.DirectoryPath),
                async (action,version)=>{await Access.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{action,version,operationId=Guid.NewGuid().ToString()}));}, async()=> (await Access.UtilityAsync("review.identity")).GetProperty("id").GetString()!);
            if (!App.SmokeTest && AccessServiceClient.HasResume(store.DirectoryPath))
            {
                // Reapertura tras una actualización: se recupera la sesión sin volver a pedir la contraseña.
                LoadingMessage.Text = "Reiniciando tras la actualización. Recuperando tu sesión…";
                try
                {
                    if (!await Access.TryResumeAsync(store.DirectoryPath, lifetime.Token))
                        LoadingMessage.Text = "Preparando tu espacio de trabajo…";
                    else await Access.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{action="update.running",version=typeof(MainWindow).Assembly.GetName().Version?.ToString(3),operationId=Guid.NewGuid().ToString()}));
                }
                catch (OperationCanceledException) { return; }
                if (closing) return;
            }
            var files = Path.Combine(AppContext.BaseDirectory, "Web");
            if (!File.Exists(Path.Combine(files, "index.html"))) throw new FileNotFoundException();
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(store.DirectoryPath, "WebView2"));
            if (closing) return;
            await Browser.EnsureCoreWebView2Async(environment);
            var core = Browser.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("app.viteka.local", files, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false; // Angular handles Ctrl+wheel consistently; native toolbar remains outside page zoom.
            Browser.ZoomFactorChanged += (_, _) =>
            {
                var percent = (int)Math.Round(Browser.ZoomFactor * 100);

                if (!closing) core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "zoom-changed", percent }));
            };
            try { SetZoom(store.Load().ZoomPercent, false); } catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { SetZoom(100, false); }

            core.NavigationStarting += (_, e) => { if (!Trusted(e.Uri)) e.Cancel = true; };
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.WebMessageReceived += ReceiveMessage;
            core.NavigationCompleted += async (_, e) =>
            {
                if (e.IsSuccess)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                    if (!App.SmokeTest && maintenance is null)
                    {
                        maintenance = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                        maintenance.Tick += async (_, _) => await ScheduledUpdateCheck(); maintenance.Start();
                        _ = ScheduledUpdateCheck();
                    }
                    if (App.SmokeTest && !smokeStarted) { smokeStarted = true; await RunNativeSmoke(); }
                }
                else { LoadingMessage.Text = "No se pudo cargar la interfaz. Cierra y vuelve a abrir Viteka."; if (App.SmokeTest) FinishSmoke(false, "navigation"); }
            };
            core.ProcessFailed += (_, _) => { NativeCaption.Visibility=Visibility.Visible; LoadingPanel.Visibility = Visibility.Visible; LoadingMessage.Text = "La interfaz se ha detenido. Cierra y vuelve a abrir Viteka."; };
            core.Navigate(Origin + "/index.html?v=" + typeof(MainWindow).Assembly.GetName().Version?.ToString(3));
        }
        catch (WebView2RuntimeNotFoundException)
        { LoadingMessage.Text = "Necesitas el runtime Microsoft Edge WebView2 para abrir la interfaz. Instálalo y vuelve a abrir Viteka."; RuntimeHelp.Visibility = Visibility.Visible; if (App.SmokeTest) FinishSmoke(false, "runtime"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException or System.Runtime.InteropServices.COMException)
        { LoadingMessage.Text = "No se pudo preparar la interfaz. Reinstala la versión completa o comprueba los permisos de tu carpeta de usuario."; if (App.SmokeTest) FinishSmoke(false, "initialization"); }
    }
    private async Task WaitForScript(string expression)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (await Browser.CoreWebView2.ExecuteScriptAsync(expression) == "true") return;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("UI condition timed out.");
    }
    private async Task WaitForPreference(bool enabled)
    {
        for (var attempt = 0; attempt < 50; attempt++) { if (Preferences.Load().OpenFavoritesOnStart == enabled) return; await Task.Delay(100); }
        throw new InvalidOperationException("Preference bridge timed out.");
    }
    private async Task FillSmoke(string name, string value)
    {
        await Browser.CoreWebView2.ExecuteScriptAsync($"(()=>{{const field=document.querySelector('input[name=\"{name}\"]');field.value={JsonSerializer.Serialize(value)};field.dispatchEvent(new Event('input',{{bubbles:true}}));}})()");
    }
    private async Task LoginSmoke(string name, string password, string replacement)
    {
        await WaitForScript("document.querySelector('input[name=\"loginName\"]') !== null");
        await FillSmoke("loginName", name); await FillSmoke("loginPassword", password);
        await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.auth-card form button[type=submit]').click()");
        await WaitForScript("document.querySelector('h1')?.textContent === 'Cambia tu contraseña'");
        await FillSmoke("initialCurrent", password); await FillSmoke("initialNew", replacement); await FillSmoke("initialRepeat", replacement);
        await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.auth-card form button[type=submit]').click()");
        await WaitForScript("document.querySelector('.priority-grid') !== null");
    }
    private async Task DeniedSmoke(string command, object? payload = null)
    {
        var script = "(()=>{window.smokeReply=null;const id=crypto.randomUUID();const listener=e=>{if(e.data.id===id){window.smokeReply=e.data;chrome.webview.removeEventListener('message',listener);}};chrome.webview.addEventListener('message',listener);chrome.webview.postMessage({id,command:" + JsonSerializer.Serialize(command) + ",payload:" + JsonSerializer.Serialize(payload) + "});})()";
        await Browser.CoreWebView2.ExecuteScriptAsync(script);
        await WaitForScript("window.smokeReply !== null");
        if (await Browser.CoreWebView2.ExecuteScriptAsync("window.smokeReply.ok === false") != "true") throw new InvalidOperationException("Privilege boundary failed: " + command);
    }
    private async Task RunNativeSmoke()
    {
        var stage = "window-startup";
        try
        {
            if (WindowState != WindowState.Maximized || !shell.WithinWorkArea()) throw new InvalidOperationException(shell.Diagnostics());
            if(ProductProfile.IsReview){
                if(!Title.Contains("Pruebas",StringComparison.Ordinal))throw new InvalidOperationException("Review window must identify itself.");
                var identity=await Access.UtilityAsync("review.identity");if(!ReviewIdentity.Valid(identity.GetProperty("id").GetString()))throw new InvalidOperationException("Review PC identity is missing.");
            }
            stage = "login";
            await LoginSmoke("Viteka", "jupiter", "SmokeSuperPassword1");
            var superId = (await Access.RequireUserAsync()).Id;
            stage="portal-layout";
            stage="portal-consent";
            var jar=Browser.CoreWebView2.CookieManager;
            const string site="https://viteka-farmacias.atlassian.net/";
            var prefs=new PortalConsent(store.DirectoryPath,"smoke");
            foreach(string key in new[]{"atl-cookie-consent","fake-login"}){
                var example=jar.CreateCookie(key,"test","viteka-farmacias.atlassian.net","/");
                example.IsSecure=true;
                example.Expires=DateTime.UtcNow.AddDays(1);
                jar.AddOrUpdateCookie(example);
            }
            await prefs.Save(jar);
            foreach(var cookie in await jar.GetCookiesAsync(site))jar.DeleteCookie(cookie);
            prefs.Restore(jar);
            var recovered=await jar.GetCookiesAsync(site);
            if(!recovered.Any(c=>c.Name=="atl-cookie-consent")||recovered.Any(c=>c.Name=="fake-login"))throw new InvalidOperationException("Consent isolation");
            ApplyPortalLayout(true,220);
            PageGrid.UpdateLayout();
            if(Math.Abs(Browser.ActualWidth-220)>2||PortalHost.ActualWidth<200||
                Browser.ActualWidth+PortalHost.ActualWidth>PageGrid.ActualWidth+2)throw new InvalidOperationException("Portal overlap");
            ApplyPortalLayout(false);
            PageGrid.UpdateLayout();
            if(Math.Abs(Browser.ActualWidth-PageGrid.ActualWidth)>2)throw new InvalidOperationException("Home width");
            stage="portal-permissions";
            var testLabel="Demo-"+Guid.NewGuid().ToString("N");
            await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="save",id="",label=testLabel,roles=new[]{"SuperAdministrator"},users=Array.Empty<string>(),email="demo@example.invalid",password="demo-only"}));
            var portalList=await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="list"}));
            var demo=portalList.GetProperty("accounts").EnumerateArray().Single(a=>a.GetProperty("label").GetString()==testLabel);
            if(!demo.GetProperty("allowed").GetBoolean()||demo.TryGetProperty("cipher",out _)||demo.TryGetProperty("password",out _))throw new InvalidOperationException();
            var demoId=demo.GetProperty("id").GetString();
            var detail=await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="use",id=demoId}));
            if(detail.GetProperty("email").GetString()!="demo@example.invalid")throw new InvalidOperationException();
            await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="delete",id=demoId}));
            await WaitForScript($"document.querySelector('footer')?.dataset.version === ({JsonSerializer.Serialize(typeof(MainWindow).Assembly.GetName().Version?.ToString(3))}) === true");
            await WaitForScript("Math.round(document.querySelector('aside').getBoundingClientRect().width) === 220");
            stage = "window-controls";
            if (Icon is null || !shell.HasNativeIcons || WindowState != WindowState.Maximized || !shell.WithinWorkArea()) throw new InvalidOperationException(shell.Diagnostics());
            MaximizeWindow(this, new RoutedEventArgs()); await Task.Delay(200);
            if (WindowState != WindowState.Normal || !shell.WithinWorkArea()) throw new InvalidOperationException(shell.Diagnostics());
            MaximizeWindow(this, new RoutedEventArgs()); await Task.Delay(200);
            if (WindowState != WindowState.Maximized || !shell.WithinWorkArea()) throw new InvalidOperationException(shell.Diagnostics());
            MaximizeWindow(this, new RoutedEventArgs()); await Task.Delay(200);
            if (WindowState != WindowState.Normal || !shell.WithinWorkArea()) throw new InvalidOperationException(shell.Diagnostics());
            stage = "zoom";
            shell.SmokeCtrlWheel();
            for (var attempt = 0; attempt < 50 && Math.Round(Browser.ZoomFactor * 100) != 110; attempt++) await Task.Delay(100);
            if (Math.Round(Browser.ZoomFactor * 100) != 110 || Preferences.Load().ZoomPercent != 110) throw new InvalidOperationException();
            ResetZoom(this, new RoutedEventArgs());
            stage = "oracle-migration";
            var secret = "fixture-" + Guid.NewGuid().ToString("N"); var dsn = "Viteka_" + Guid.NewGuid().ToString("N")[..16];
            var setup = new NixFarmaConfigurationWindow(null) { Owner = this };
            setup.ContentRendered += (_, _) => setup.CompleteSmoke(dsn, "fixture-user", secret);
            if (setup.ShowDialog() != true || setup.Settings is null) throw new InvalidOperationException("Native configuration dialog failed.");
            var legacy = new NixFarmaConnectionStore(store.DirectoryPath); legacy.Save(setup.Settings);
            if (legacy.Load()?.Password != secret || System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(legacy.FilePath)).Contains(secret)) throw new InvalidOperationException("Legacy DPAPI roundtrip failed.");
            var state = await (nixfarma ?? throw new InvalidOperationException()).HandleAsync("nixfarma.status", lifetime.Token);
            if (JsonSerializer.Serialize(state).Contains(secret) || legacy.Exists) throw new InvalidOperationException("Protected migration failed.");
            var result = await Access.OracleAsync("test");
            if (result.GetProperty("success").GetBoolean() || result.GetProperty("code").GetString() != "dsn_missing") throw new InvalidOperationException("Service ODBC missing-DSN diagnostic failed.");
            var schemaProbe = await Access.UtilityAsync("tenencia.schema");
            if (schemaProbe.GetProperty("code").GetString() != "dsn_missing") throw new InvalidOperationException("Tenencia schema probe must diagnose the missing DSN.");
            await Access.OracleAsync("forget");
            stage = "pharmacy-profile";
            var savedPharmacy = await Access.UtilityAsync("pharmacy.save", JsonSerializer.SerializeToElement(new { name = "Farmacia de prueba", province = "29", town = "Málaga", email = "fixture@example.test", phone = "", address = "", postcode = "29001" }));
            if (savedPharmacy.GetProperty("profile").GetProperty("province").GetString() != "29") throw new InvalidOperationException("Central pharmacy profile failed.");
            var pendingTenencia = await Access.UtilityAsync("tenencia.query");
            if (pendingTenencia.GetProperty("code").GetString() != "not_configured" || pendingTenencia.GetProperty("rows").GetArrayLength() != 83) throw new InvalidOperationException("Excel groups must remain visible without an Oracle connection.");
            stage = "catalog-audit-declaration";
            var declaration=await Access.UtilityAsync("declaration.state");
            var group=declaration.GetProperty("groups")[0];var selection=new Dictionary<string,string[]>{{group.GetProperty("id").GetString()!,[group.GetProperty("codes")[0].GetString()!]}};
            await Access.UtilityAsync("declaration.save",JsonSerializer.SerializeToElement(new{listVersion=declaration.GetProperty("listVersion").GetString(),selections=selection}));
            var restored=await Access.UtilityAsync("declaration.state");if(restored.GetProperty("selections").GetProperty(group.GetProperty("id").GetString()!).GetArrayLength()!=1)throw new InvalidOperationException("Declaration draft did not persist centrally.");
            var audit=await Access.UtilityAsync("audit.query");if(!audit.GetProperty("rows").EnumerateArray().Any(r=>r.GetProperty("action").GetString()=="declaration.save"))throw new InvalidOperationException("Central audit did not retain the confirmed operation.");
            var dataState=await Access.UtilityAsync("catalog.data.state");if(dataState.GetProperty("canPrepare").GetBoolean())throw new InvalidOperationException("A pharmacy fixture must never have an editorial signing key.");
            stage = "sidebar";
            await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.menu-toggle').click()");
            await WaitForScript("document.querySelector('.layout')?.classList.contains('collapsed') === true");
            for (var attempt = 0; attempt < 50 && !Preferences.Load().SidebarCollapsed; attempt++) await Task.Delay(100);
            if (!Preferences.Load().SidebarCollapsed) throw new InvalidOperationException();
            await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('.menu-toggle').click()");
            stage = "navigation";
            foreach (var section in new[] { "Aplicaciones", "Favoritos", "Configuración" })
            {
                await Browser.CoreWebView2.ExecuteScriptAsync($"[...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==={JsonSerializer.Serialize(section)}).click()");
                await WaitForScript($"document.querySelector('h1')?.textContent === {JsonSerializer.Serialize(section)}");
            }
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.setting-row')].find(b=>b.querySelector('strong')?.textContent==='Auditoría').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Auditoría'");
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==='Configuración').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Configuración'");
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.setting-row')].find(b=>b.querySelector('strong')?.textContent==='Actualizaciones').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Actualizaciones' && [...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==='Configuración')?.getAttribute('aria-current') === 'page'");
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==='Configuración').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Configuración'");
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.setting-row')].find(b=>b.querySelector('strong')?.textContent==='Usuarios').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Usuarios'");
            stage = "tenencia-navigation";
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==='Aplicaciones').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Aplicaciones'");
            await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.resource')].find(b=>b.querySelector('strong')?.textContent==='Tenencia obligatoria').click()");
            await WaitForScript("document.querySelector('h1')?.textContent === 'Tenencia obligatoria' && document.querySelectorAll('viteka-tenencia .group-button').length === 83");
            stage = "preference";
            // Seed a legacy preference; the new UI deliberately no longer offers this option.
            Preferences.SetOpenFavorites(true);Preferences.SetTheme("dark");
            Browser.CoreWebView2.Reload();
            await WaitForScript("document.querySelector('.priority-grid') !== null && [...document.querySelectorAll('nav button')].some(b=>b.textContent.trim()==='Inicio' && b.getAttribute('aria-current')==='page') && document.documentElement.dataset.theme === 'dark'");
            if(!Preferences.Load().OpenFavoritesOnStart||Preferences.Load().Theme!="dark")throw new InvalidOperationException("Startup must retain preferences while opening Inicio.");
            Preferences.SetOpenFavorites(false);
            await WaitForScript("document.querySelector('.priority-grid') !== null");
            var screenshot = Environment.GetEnvironmentVariable("VITEKA_UI_SMOKE_SCREENSHOT");
            if (!string.IsNullOrEmpty(screenshot)) { using var file = File.Create(screenshot); await Browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file); }
            stage = "normal-user-guards";
            await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[aria-label=\"Cerrar sesión\"]').click()");
            await LoginSmoke("usuario", "0000", "SmokeUserPassword1");
            await WaitForScript("![...document.querySelectorAll('nav button')].some(b=>b.textContent.includes('Usuarios')||b.textContent.includes('Mi cuenta'))");
            await DeniedSmoke("nixfarma.status"); await DeniedSmoke("update.install");
            await DeniedSmoke("tenencia.query"); await DeniedSmoke("tenencia.schema"); await DeniedSmoke("pharmacy.state");
            foreach (var action in new[] { "tenencia.query", "tenencia.schema", "pharmacy.state" })
            {
                try { await Access.UtilityAsync(action); throw new InvalidOperationException("Service accepted a forbidden utility action."); } catch (AccessDeniedException) { }
            }
            await DeniedSmoke("restart",new{action="state",revision="",dates=Array.Empty<string>()});
            await DeniedSmoke("portal",new{action="save",id="",label="Test",roles=new[]{"User"},users=Array.Empty<string>(),email="test@example.invalid",password="demo"});
            await DeniedSmoke("portal",new{action="use",id="no-access"});
            await DeniedSmoke("audit.query",new{});
            await DeniedSmoke("catalog.data.state",new{});
            await DeniedSmoke("users.create", new { name = "forbidden", role = "SuperAdministrator", password = "SmokeForbiddenPassword1", utilityIds = Array.Empty<string>() });
            stage = "administrator-guards";
            await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[aria-label=\"Cerrar sesión\"]').click()");
            await LoginSmoke("F. titular", "1234", "SmokeAdminPassword1");
            await WaitForScript("[...document.querySelectorAll('nav button')].some(b=>b.textContent.includes('Configuración'))");
            await DeniedSmoke("nixfarma.status"); await DeniedSmoke("users.password", new { id = superId, password = "SmokeForbiddenPassword1" });
            var sharedPharmacy = await Access.UtilityAsync("pharmacy.state"); if (sharedPharmacy.GetProperty("profile").GetProperty("province").GetString() != "29") throw new InvalidOperationException("Pharmacy profile must be shared across accounts.");
            try { await Access.UtilityAsync("tenencia.schema"); throw new InvalidOperationException("Titular must not inspect technical metadata."); } catch (AccessDeniedException) { }
            FinishSmoke(true, "complete");
        }
        catch (Exception error)
        {
            var detail = error.Message;
            try { detail += "; UI: " + await Browser.CoreWebView2.ExecuteScriptAsync("document.querySelector('[role=alert]')?.textContent||document.querySelector('.error')?.textContent||''"); } catch (InvalidOperationException) { }
            FinishSmoke(false, stage, detail);
        }
    }
    private async Task OpenAccountSmoke()
    {
        await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('nav button')].find(b=>b.textContent.trim()==='Configuración').click()");
        await WaitForScript("document.querySelector('h1')?.textContent === 'Configuración'");
        await Browser.CoreWebView2.ExecuteScriptAsync("[...document.querySelectorAll('.setting-row')].find(b=>b.querySelector('strong')?.textContent==='Mi cuenta').click()");
        await WaitForScript("document.querySelector('h1')?.textContent === 'Mi cuenta'");
    }
    private void FinishSmoke(bool passed, string stage, string? error = null)
    {
        var report = Environment.GetEnvironmentVariable("VITEKA_UI_SMOKE_REPORT");
        if (!string.IsNullOrEmpty(report)) File.WriteAllText(report, JsonSerializer.Serialize(new { passed, stage, error }));
        if (passed) CloseWindow(this, new RoutedEventArgs()); else Application.Current.Shutdown(1);
    }
    private void Post(object message)
    { if (!closing && Browser.CoreWebView2 is { } core) core.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
    private async Task ScheduledUpdateCheck()
    {
        try { if (updates is not null) await updates.CheckAsync(false, lifetime.Token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException or ObjectDisposedException) { }
    }
    private void SynchronizeProfile(object result)
    {
        var document = JsonSerializer.SerializeToElement(result);
        if (!document.TryGetProperty("user", out var user) || user.ValueKind == JsonValueKind.Null) { profile = null; profileId = null; return; }
        var id = user.GetProperty("id").GetString();
        if (id == profileId) return;
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
        profile = new LocalStateStore(Path.Combine(store.DirectoryPath, "Profiles", id!)); profileId = id;
        if (!File.Exists(profile.StatePath))
        {
            var prior = store.Load(); profile.SetTheme(prior.Theme); profile.SetSidebar(prior.SidebarCollapsed); profile.SetZoom(prior.ZoomPercent);
            if (user.GetProperty("role").GetString() != "User") profile.SetOpenFavorites(prior.OpenFavoritesOnStart);
        }
        SetZoom(profile.Load().ZoomPercent, false);
    }
    private static bool Trusted(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "app.viteka.local" && uri.Port == 443 && uri.UserInfo.Length == 0;
    private void Reply(string id, object? result = null, string? error = null)
    { if (!closing) Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, ok = error is null, result, error })); }
    private async void ReceiveMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closing || !Trusted(e.Source) || e.WebMessageAsJson.Length > 8 * 1024 * 1024) return;
        string? id = null;
        string? command = null;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var identifier) || identifier.ValueKind != JsonValueKind.String || !Guid.TryParse(identifier.GetString(), out _)) return;
            id = identifier.GetString()!;
            command = root.GetProperty("command").GetString();
            if (command is "auth.state" or "auth.login" or "auth.logout" or "auth.password" or "users.list" or "users.create" or "users.modify" or "users.password" or "utilities.list")
            {
                if (command is "auth.login" or "auth.logout") { portalClosed?.TrySetResult(true); profile = null; profileId = null; }
                var result = await Access.HandleAsync(command, root);
                if (command.StartsWith("auth.", StringComparison.Ordinal) || command == "users.modify") SynchronizeProfile(result);
                Reply(id, result); return;
            }
            AccessUserView? actor = null;
            if (command is not ("app.state" or "window.appearance" or "window.zoom")) actor = await Access.RequireUserAsync();
            if (command is "pharmacy.state" or "pharmacy.save" or "tenencia.state" or "tenencia.query" or "tenencia.schema" || command?.StartsWith("tenencia.catalog.", StringComparison.Ordinal) == true)
            {
                if (actor is null) throw new AccessSessionException();
                if (command.StartsWith("pharmacy.", StringComparison.Ordinal) && !AccessPolicy.CanManageUsers(actor) || command == "tenencia.schema" && !AccessPolicy.CanConfigure(actor) || command.StartsWith("tenencia.catalog.", StringComparison.Ordinal) && !AccessPolicy.CanConfigureTenencia(actor) || command is "tenencia.state" or "tenencia.query" && !AccessPolicy.CanUse(actor, Viteka.Contracts.UtilityCatalog.TenenciaId,Viteka.Contracts.UtilityCatalog.Items)) throw new AccessDeniedException();
                Reply(id, await Access.UtilityAsync(command, root.TryGetProperty("payload", out var payload) ? payload : null)); return;
            }
            if(command=="portal.view"){
                if(portalClosed is null){Reply(id,new{available=false});return;}
                var view=root.GetProperty("payload");
                string mode=view.GetProperty("mode").GetString()??"";
                double width=view.TryGetProperty("width",out var w)?w.GetDouble():220;
                if(mode=="close")ClosePortal(this,new RoutedEventArgs());
                else if(mode is "show" or "hide")ApplyPortalLayout(mode=="show",width*Browser.ZoomFactor);
                else throw new ArgumentException();
                Reply(id,new{available=true});return;
            }
            if(command=="portal.compare"){
                if(!ProductProfile.IsReview||actor is null||!AccessPolicy.CanConfigure(actor))throw new AccessDeniedException();
                string lab=Path.Combine(AppContext.BaseDirectory,"PortalLab","PortalLab.exe");
                if(!File.Exists(lab))throw new FileNotFoundException();
                using var comparison=Process.Start(new ProcessStartInfo(lab){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(lab)!});
                Reply(id,new{opened=comparison!=null});return;
            }
            if(command=="portal"){
                var portalData=root.GetProperty("payload");
                var portalAction=portalData.GetProperty("action").GetString();
                if(portalAction=="open"){
                    var accountId=portalData.GetProperty("id").GetString()!;
                    var accounts=await Access.UtilityAsync("portal",JsonSerializer.SerializeToElement(new{action="list"}));
                    if(!accounts.GetProperty("accounts").EnumerateArray().Any(a=>a.GetProperty("allowed").GetBoolean()&&a.GetProperty("id").GetString()==accountId))throw new AccessDeniedException();
                    bool shown=false;
                    try{await ShowPortal(accountId,()=>{shown=true;Reply(id,new{opened=true});});}
                    catch when(!shown){throw;}catch{MessageBox.Show("No se pudo abrir o limpiar el navegador de soporte.");}
                    return;
                }
                if(portalAction is not ("list" or "save" or "delete"))throw new AccessDeniedException();
                Reply(id,await Access.UtilityAsync("portal",portalData));return;
            }
            if(command=="tasks.shortcut"){
                if(actor is null||!AccessPolicy.CanManageUsers(actor))throw new AccessDeniedException();
                string desktopPath=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if(string.IsNullOrEmpty(desktopPath))throw new IOException();
                string linkPath=Path.Combine(desktopPath,"Viteka Conecta - Omitir reinicio de esta noche.lnk");
                string executablePath=Environment.ProcessPath??throw new IOException();
                dynamic wsh=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
                dynamic shortcut=wsh.CreateShortcut(linkPath);
                if(File.Exists(linkPath)){
                    if(!string.Equals((string)shortcut.TargetPath,executablePath,StringComparison.OrdinalIgnoreCase)||
                        (string)shortcut.Arguments!="--viteka-tasks")throw new IOException();
                }else{
                    shortcut.TargetPath=executablePath;
                    shortcut.Arguments="--viteka-tasks";
                    shortcut.WorkingDirectory=AppContext.BaseDirectory;
                    shortcut.IconLocation=executablePath+",0";
                    shortcut.Save();
                }
                Reply(id,new{created=File.Exists(linkPath)});return;
            }
            if(command=="restart"){
                var data=root.GetProperty("payload");
                Reply(id,await LocalTasks.Run(Access,JsonSerializer.SerializeToElement(new{
                    action=data.GetProperty("action"),revision=data.GetProperty("revision"),dates=data.GetProperty("dates"),station=Environment.MachineName
                })));return;
            }
            if(command?.StartsWith("catalog.data.",StringComparison.Ordinal)==true || command is "audit.settings" or "audit.query" or "activity.record" or "declaration.state" or "declaration.save" or "cotejo.state" or "cotejo.save" or "cotejo.draft" or "cotejo.clear" or "cotejo.history" or "cotejo.delete" or "tenencia.policy.state" or "tenencia.policy.save"){
                Reply(id,await Access.UtilityAsync(command!,root.TryGetProperty("payload",out var extra)?extra:null));return;
            }
            switch (command)
            {
                case "nixfarma.status":
                case "nixfarma.configure":
                case "nixfarma.test":
                case "nixfarma.forget":
                    if (actor is null || !AccessPolicy.CanConfigure(actor)) throw new AccessDeniedException();
                    if (updates?.IsBusy == true) { Reply(id, error: "Espera a que termine la actualización."); break; }
                    Reply(id, await (nixfarma ?? throw new InvalidOperationException()).HandleAsync(command, lifetime.Token));
                    break;
                case "app.state":
                    var state = Preferences.Load();
                    string? reviewId=null;if(ProductProfile.IsReview){reviewId=(await Access.UtilityAsync("review.identity")).GetProperty("id").GetString();}
                    Reply(id, new { reviewMode=ProductProfile.IsReview,reviewDeviceId=reviewId,version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3), openFavorites = state.OpenFavoritesOnStart, sidebarCollapsed = state.SidebarCollapsed, theme = state.Theme, zoomPercent = (int)Math.Round(Browser.ZoomFactor * 100) });
                    break;
                case "settings.start":
                    var enabled = root.GetProperty("payload").GetProperty("enabled").GetBoolean();
                    Preferences.SetOpenFavorites(enabled);
                    Reply(id, new { openFavorites = enabled });
                    break;
                case "window.zoom":
                    var percent = root.GetProperty("payload").GetProperty("percent").GetInt32();
                    if (percent is < 50 or > 200) { Reply(id, error: "El zoom debe estar entre 50 y 200 %."); break; }
                    SetZoom(percent);
                    Reply(id, new { percent });
                    break;
                case "settings.sidebar":
                    Preferences.SetSidebar(root.GetProperty("payload").GetProperty("collapsed").GetBoolean());
                    Reply(id, new { saved = true });
                    break;
                case "settings.theme":
                    var theme = root.GetProperty("payload").GetProperty("theme").GetString();
                    if (theme is not ("auto" or "light" or "dark")) { Reply(id, error: "Apariencia no válida."); break; }
                    Preferences.SetTheme(theme);
                    Reply(id, new { saved = true });
                    break;
                case "window.control":
                    var operation=root.GetProperty("payload").GetProperty("operation").GetString();
                    Reply(id,new{accepted=true});
                    switch(operation){
                        case "minimize": SystemCommands.MinimizeWindow(this);break;
                        case "maximize": MaximizeWindow(this,new RoutedEventArgs());break;
                        case "close": Close();break;
                        case "move":
                            if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed)
                                try{ DragMove(); }catch(InvalidOperationException){}
                            break;
                    }
                    break;
                case "window.appearance":
                    bool integrated=root.GetProperty("payload").TryGetProperty("integrated",out var integratedFlag)&&integratedFlag.GetBoolean();
                    NativeCaption.Visibility=integrated?Visibility.Collapsed:Visibility.Visible;
                    System.Windows.Shell.WindowChrome.GetWindowChrome(this).CaptionHeight=integrated?0:48;
                    var dark = root.GetProperty("payload").GetProperty("dark").GetBoolean();
                    Application.Current.Resources["ChromeBackground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#0B1716" : "#FAF6EC"));
                    Application.Current.Resources["ChromeForeground"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? "#F6F7EE" : "#153B35"));
                    Reply(id, new { applied = true });
                    break;
                case "resource.open":
                    var resourceId = root.GetProperty("payload").GetProperty("id").GetString() ?? "";
                    if(resourceId=="support")throw new AccessDeniedException();
                    if (resourceId == "anydesk")
                    {
                        var executable = PortalResources.FindAnyDesk();
                        if (executable is null) { Reply(id, new { opened = false }); break; }
                        using var remote = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
                        Reply(id, new { opened = remote is not null });
                    }
                    else
                    {
                        var target = PortalResources.Target(resourceId);
                        if (target is null) { Reply(id, error: "Acceso no disponible."); break; }
                        using var resource = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                        Reply(id, new { opened = true });
                    }
                    break;
                case "catalog.package.open":
                    if(actor is null||!AccessPolicy.CanConfigure(actor))throw new AccessDeniedException();
                    var packageUrl=root.GetProperty("payload").GetProperty("url").GetString()??"";
                    if(!Uri.TryCreate(packageUrl,UriKind.Absolute,out var packageUri)||packageUri.Scheme!="https"||packageUri.Host!="github.com"||!packageUri.AbsolutePath.StartsWith("/RafaViteka/Viteka_Utilidades/releases/download/",StringComparison.Ordinal)||!packageUri.AbsolutePath.EndsWith(".vcat",StringComparison.Ordinal))throw new ArgumentException("Origen de listado no permitido.");
                    using(Process.Start(new ProcessStartInfo(packageUrl){UseShellExecute=true})){} Reply(id,new{opened=true});break;
                case "catalog.file.read":
                    if(actor is null||!AccessPolicy.CanConfigure(actor))throw new AccessDeniedException();
                    var openCatalog=new Microsoft.Win32.OpenFileDialog{Filter="Listado firmado Viteka (*.vcat)|*.vcat",Multiselect=false};
                    if(openCatalog.ShowDialog(this)!=true){Reply(id,new{package=(object?)null});break;}
                    if(new FileInfo(openCatalog.FileName).Length>6*1024*1024)throw new ArgumentException("Paquete demasiado grande.");
                    var catalogJson=JsonDocument.Parse(await File.ReadAllBytesAsync(openCatalog.FileName));
                    using(catalogJson){Reply(id,new{package=catalogJson.RootElement.Clone()});}break;
                case "tenencia.print":
                    if(actor is null||!AccessPolicy.CanUse(actor,Viteka.Contracts.UtilityCatalog.TenenciaId,Viteka.Contracts.UtilityCatalog.Items))throw new AccessDeniedException();
                    await Access.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{action="print.requested",operationId=id}));
                    Browser.CoreWebView2.ShowPrintUI(); Reply(id,new{requested=true});break;
                case "file.save":
                case "file.pdf":
                    {
                        if(actor is null || !AccessPolicy.CanUse(actor,Viteka.Contracts.UtilityCatalog.TenenciaId,Viteka.Contracts.UtilityCatalog.Items))throw new AccessDeniedException();
                        // Exportaciones (Excel, CSV y PDF): el usuario elige dónde guardarlas; las descargas del navegador siguen bloqueadas.
                        var payload = root.GetProperty("payload");
                        var name = payload.GetProperty("name").GetString() ?? "";
                        var pdf = command == "file.pdf";
                        var catalogFile=name.EndsWith(".vcat",StringComparison.Ordinal);if(catalogFile&&!AccessPolicy.CanConfigure(actor))throw new AccessDeniedException();
                        if (!System.Text.RegularExpressions.Regex.IsMatch(name, pdf ? @"^[\w\-. ]{1,80}\.pdf$" : @"^[\w\-. ]{1,80}\.(csv|xlsx|txt|doc|vcat)$")) { Reply(id, error: "Nombre de archivo no válido."); break; }
                        var extension = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
                        byte[]? bytes = null;
                        if (!pdf)
                        {
                            var data = payload.GetProperty("base64").GetString() ?? "";
                            if (data.Length > 7 * 1024 * 1024) { Reply(id, error: "Archivo demasiado grande."); break; }
                            bytes = Convert.FromBase64String(data);
                        }
                        var dialog = new Microsoft.Win32.SaveFileDialog
                        {
                            FileName = name,
                            DefaultExt = "." + extension,
                            AddExtension = true,
                            OverwritePrompt = true,
                            Filter = extension switch { "vcat"=>"Listado firmado (*.vcat)|*.vcat", "xlsx" => "Libro de Excel (*.xlsx)|*.xlsx", "csv" => "CSV para Excel (*.csv)|*.csv", "txt" => "Documento de texto (*.txt)|*.txt", "doc" => "Documento de Word (*.doc)|*.doc", _ => "Documento PDF (*.pdf)|*.pdf" },
                            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        };
                        if (dialog.ShowDialog(this) != true) { Reply(id, new { saved = false }); break; }
                        if(!AccessPolicy.CanUse(await Access.RequireUserAsync(),Viteka.Contracts.UtilityCatalog.TenenciaId,Viteka.Contracts.UtilityCatalog.Items))throw new AccessDeniedException();
                        if (pdf)
                        {
                            var settings = Browser.CoreWebView2.Environment.CreatePrintSettings();
                            settings.ShouldPrintBackgrounds = true; settings.ShouldPrintHeaderAndFooter = false;
                            settings.MarginTop = settings.MarginBottom = 0.4; settings.MarginLeft = settings.MarginRight = 0.4;
                            var ok = await Browser.CoreWebView2.PrintToPdfAsync(dialog.FileName, settings);
                            if (!ok) { Reply(id, error: "No se pudo crear el PDF."); break; }
                        }
                        else await File.WriteAllBytesAsync(dialog.FileName, bytes!);
                        if(!AccessPolicy.CanUse(await Access.RequireUserAsync(),Viteka.Contracts.UtilityCatalog.TenenciaId,Viteka.Contracts.UtilityCatalog.Items))throw new AccessDeniedException();
                        if(!catalogFile)await Access.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{action="export."+extension+".saved",operationId=id}));
                        Reply(id, new { saved = true, file = Path.GetFileName(dialog.FileName) });
                        break;
                    }
                case "review.copyId":
                    if(!ProductProfile.IsReview)throw new AccessDeniedException();
                    Clipboard.SetText((await Access.UtilityAsync("review.identity")).GetProperty("id").GetString()!);Reply(id,new{copied=true});break;
                case "clipboard.copy":
                    var email = PortalResources.Email(root.GetProperty("payload").GetProperty("id").GetString() ?? "");
                    if (email is null) { Reply(id, error: "Correo no disponible."); break; }
                    Clipboard.SetText(email);
                    Reply(id, new { copied = true });
                    break;
                case "update.state":
                case "update.history":
                case "update.check":
                case "update.cancel":
                case "update.install":
                case "update.publication":
                    if (command == "update.install" && nixfarma?.IsBusy == true) { Reply(id, error: "Espera a que termine la prueba de conexión antes de actualizar."); break; }
                    Reply(id, await (updates ?? throw new InvalidOperationException()).HandleAsync(command, lifetime.Token));
                    break;
                default: Reply(id, error: "Acción no disponible."); break;
            }
        }
        catch (AccessSessionException) { profile = null; profileId = null; Post(new { type = "session-ended" }); if (id is not null) Reply(id, error: "AUTH_REQUIRED"); }
        catch (AccessDeniedException error) { if (id is not null) Reply(id, error: error.Message); }
        catch (UpdateOperationException error) { if (id is not null) Reply(id, error: error.Message); }
        catch (ArgumentException error) { if (id is not null) Reply(id, error: error.Message); }
        catch (Exception error) when (command=="update.install" && error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or System.Security.Cryptography.CryptographicException or HttpRequestException or JsonException)
        {
            var failure=UpdateDiagnostics.Capture(error,"preparing");UpdateDiagnostics.Save(store.DirectoryPath,failure);
            Post(new{type="update-phase",phase="failed"});if(id is not null)Reply(id,error:UpdateDiagnostics.Describe(failure));
        }
        catch (HttpRequestException) { if (id is not null) Reply(id, error: "No se pudo contactar con el servicio de usuarios. Revisa que esté iniciado en el servidor y que su identidad esté configurada."); }
        catch (OperationCanceledException) { if (id is not null) Reply(id, error: "El servidor no respondió a tiempo. Comprueba que el equipo servidor está encendido y conectado a la misma red."); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { if (id is not null) Reply(id, new { cancelled = true }); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException or KeyNotFoundException or HttpRequestException or OperationCanceledException or System.Runtime.InteropServices.ExternalException)
        { if (id is not null) Reply(id, error: "No se pudo completar la operación. La aplicación y tus archivos se conservan."); }
    }
    private void SetZoom(int percent, bool save = true)
    {
        percent = Math.Clamp(percent, 50, 200);
        Browser.ZoomFactor = percent / 100d;

        if (save) Preferences.SetZoom(percent);
    }
    private void ChangeZoom(int percent)
    {
        try { SetZoom(percent); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { MessageBox.Show(this, "El zoom se ha aplicado, pero no se pudo guardar la preferencia.", "Viteka Conecta"); }
    }
    private void ZoomIn(object sender, RoutedEventArgs e) => ChangeZoom((int)Math.Round(Browser.ZoomFactor * 100) + 10);
    private void ZoomOut(object sender, RoutedEventArgs e) => ChangeZoom((int)Math.Round(Browser.ZoomFactor * 100) - 10);
    private void ResetZoom(object sender, RoutedEventArgs e) => ChangeZoom(100);
    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeWindow(object sender, RoutedEventArgs e) { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
    private void OpenRuntimeHelp(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/#download-section") { UseShellExecute = true }); }
        catch (Win32Exception) { LoadingMessage.Text = "Instala el runtime Microsoft Edge WebView2 desde la web oficial de Microsoft."; }
    }
}
