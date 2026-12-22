using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Viteka.Desktop;

internal sealed record UpdateHandoff(string Installer,string Sha256,long Size,string Log,int ParentPid,string ReadyFile,string ErrorFile,string Version);
internal static class UpdateCompanion
{
    // On Windows GetFullPath expands DOS short names. Normalize both sides and
    // compare without case; AppContext.BaseDirectory can retain a short alias.
    private static bool SamePath(string first,string second)=>string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),StringComparison.OrdinalIgnoreCase);
    internal static async Task<string> PrepareAsync(string installer,string hash,long size,string log,string version,CancellationToken ct)
    {
        var destination=Path.Combine(Path.GetDirectoryName(installer)!,"Monitor");Directory.CreateDirectory(destination);
        await Task.Run(()=>{
            foreach(var file in Directory.EnumerateFiles(AppContext.BaseDirectory))File.Copy(file,Path.Combine(destination,Path.GetFileName(file)),true);
            // Self-contained runtime: no separately installed .NET is required by the monitor.
            var runtimes=Path.Combine(AppContext.BaseDirectory,"runtimes");if(Directory.Exists(runtimes))foreach(var file in Directory.EnumerateFiles(runtimes,"*",SearchOption.AllDirectories)){
                var target=Path.Combine(destination,Path.GetRelativePath(AppContext.BaseDirectory,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,true);
            }
        },ct);
        var manifest=Path.Combine(destination,"handoff.json");var value=new UpdateHandoff(installer,hash,size,log,Environment.ProcessId,Path.Combine(destination,"ready"),Path.Combine(destination,"error"),version);
        await File.WriteAllTextAsync(manifest,JsonSerializer.Serialize(value),ct);
        var start=new ProcessStartInfo(Path.Combine(destination,"Viteka.Desktop.exe")){UseShellExecute=false};start.ArgumentList.Add("--watch-update");start.ArgumentList.Add(manifest);
        using var process=Process.Start(start)??throw new IOException("No se pudo abrir la ventana de instalación.");
        var deadline=DateTimeOffset.UtcNow.AddMinutes(5);
        while(!File.Exists(value.ReadyFile)){
            ct.ThrowIfCancellationRequested();
            if(process.HasExited)throw new Viteka.Core.UpdateOperationException(new(DateTimeOffset.UtcNow,"handoff","MONITOR",$"VU-UPD-HANDOFF-MONITOR-{process.ExitCode:X8}"));
            if(File.Exists(value.ErrorFile))throw new IOException("No se inició la instalación. La aplicación sigue abierta.");
            if(DateTimeOffset.UtcNow>=deadline){try{process.Kill();}catch(InvalidOperationException){}throw new IOException("No se recibió confirmación del instalador. Puedes volver a intentarlo.");}
            await Task.Delay(250,ct);
        }
        return manifest;
    }
    private static void PresentResult(Window window,Button close)
    {
        close.Visibility=Visibility.Visible;
        if(window.WindowState==WindowState.Minimized)window.WindowState=WindowState.Normal;
        // The installer can relaunch Conecta after this process receives the exit code.
        // Keep only the final notice above it until the user dismisses it.
        window.Topmost=true;
        window.Activate();
        close.Focus();
    }

    internal static void CheckNotice()
    {
        var close=new Button{Visibility=Visibility.Collapsed,Content="Cerrar"};
        var notice=new Window{Content=close,Width=320,Height=140};
        var client=new Window{Width=400,Height=260};
        Application.Current.MainWindow=notice;
        notice.Show();
        notice.WindowState=WindowState.Minimized;
        client.Show();
        PresentResult(notice,close);
        client.Activate();
        notice.Dispatcher.InvokeAsync(()=>{
            bool valid=notice.IsVisible && notice.Topmost && notice.WindowState==WindowState.Normal && close.IsVisible;
            Application.Current.Shutdown(valid?0:1);
        },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    internal static void Run(string manifest)
    {
        var text=new TextBlock{Text="Preparando instalación…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,14)};
        var progress=new ProgressBar{IsIndeterminate=true,Height=8};var close=new Button{Content="Cerrar",Visibility=Visibility.Collapsed,Margin=new Thickness(0,18,0,0)};
        var panel=new StackPanel{Margin=new Thickness(28)};panel.Children.Add(new TextBlock{Text="Actualizar Viteka Conecta",FontSize=21,FontWeight=FontWeights.Bold});panel.Children.Add(text);panel.Children.Add(progress);panel.Children.Add(close);
        var window=new Window{Title="Actualización de Viteka",Width=520,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=new SolidColorBrush(Color.FromRgb(250,246,236)),Content=panel};
        bool active=true;window.Closing+=(_,e)=>{if(active)e.Cancel=true;};close.Click+=(_,_)=>window.Close();
        window.Loaded+=async(_,_)=>{
            UpdateHandoff? handoff=null;using var installGate=new Semaphore(1,1,"Global\\"+Viteka.Core.ProductProfile.ShellAppId+"Install");var locked=false;
            try{
                var full=Path.GetFullPath(manifest);if(!SamePath(Path.GetDirectoryName(full)!,AppContext.BaseDirectory)||new FileInfo(full).Length>8192)throw new InvalidDataException("La ubicación del manifiesto de actualización no es válida.");
                handoff=JsonSerializer.Deserialize<UpdateHandoff>(await File.ReadAllTextAsync(full))??throw new InvalidDataException();
                if(!installGate.WaitOne(0))throw new IOException("Ya hay una actualización en curso.");locked=true;
                var folder=Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!.FullName;
                if(!SamePath(handoff.Installer,Path.Combine(folder,"Viteka-Setup.exe"))||!SamePath(handoff.Log,Path.Combine(folder,"instalacion.log"))||!SamePath(handoff.ReadyFile,Path.Combine(AppContext.BaseDirectory,"ready"))||!SamePath(handoff.ErrorFile,Path.Combine(AppContext.BaseDirectory,"error")))throw new InvalidDataException("Las rutas del paquete de actualización no son válidas.");
                using(var file=new FileStream(handoff.Installer,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(file.Length!=handoff.Size||Convert.ToHexString(await SHA256.HashDataAsync(file)).ToLowerInvariant()!=handoff.Sha256.ToLowerInvariant())throw new InvalidDataException("La verificación del paquete no coincide.");
                    text.Text="Esperando el permiso de Windows. La instalación continuará sin asistente.";
                    // Windows approves the installer; the original client then closes while this copy monitors it.
                    var start=new ProcessStartInfo(handoff.Installer,DesktopUpdates.SilentArguments(handoff.Log)){UseShellExecute=true,Verb="runas"};
                    using var installer=Process.Start(start)??throw new IOException("No se pudo iniciar el instalador.");
                    await File.WriteAllTextAsync(handoff.ReadyFile,"ready");
                    text.Text="Instalando "+handoff.Version+"… Viteka volverá a abrirse al finalizar.";
                    await installer.WaitForExitAsync();
                    if(installer.ExitCode!=0)throw new IOException("La instalación no terminó correctamente (código "+installer.ExitCode+"). Reabre Viteka y consulta el historial y el registro de instalación.");
                    await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"result.json"),JsonSerializer.Serialize(new{success=true,exitCode=installer.ExitCode}));
                }
                text.Text="Viteka Conecta se ha actualizado a la versión "+handoff.Version+". Pulsa Cerrar para continuar.";progress.IsIndeterminate=false;progress.Value=100;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or JsonException or CryptographicException){
                text.Text=e is System.ComponentModel.Win32Exception?"Se canceló el permiso de Windows o no se pudo iniciar el instalador. La instalación no se ha confirmado.":e.Message;
                // Notify the caller even when validating/reading the manifest
                // failed before it could be deserialized.
                try{await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory,"error"),"No se confirmó la instalación.");}catch(Exception markerError)when(markerError is IOException or UnauthorizedAccessException){}
                progress.Visibility=Visibility.Collapsed;
            }
            finally{if(locked)installGate.Release();active=false;PresentResult(window,close);}
        };
        Application.Current.MainWindow=window;window.Show();
    }
}
