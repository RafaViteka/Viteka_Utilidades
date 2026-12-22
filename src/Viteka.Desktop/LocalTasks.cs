using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Viteka.Core;

namespace Viteka.Desktop;

internal static partial class LocalTasks
{
    private const string Prefix=@"\Viteka\";
    private static dynamic Folder(){
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        scheduler.Connect();
        return scheduler.GetFolder(@"\Viteka");
    }
    private static string Revision(string path,string xml,bool enabled)=>
        "local-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+"|"+enabled+"|"+xml)));

    private static bool Visible(string name)=>name.Length>0&&!name.Contains('\\')&&!name.Contains('/')&&
        !name.StartsWith("Conecta-",StringComparison.OrdinalIgnoreCase)&&
        !name.Equals("Viteka - Reactivar reinicio",StringComparison.OrdinalIgnoreCase);

    private const string Daily="Reinicio diario";
    private static bool DailyAvailable(JsonElement remote, dynamic folder){
        if(!remote.TryGetProperty("allowLocalDaily",out var allowed)||!allowed.GetBoolean()||
           !Environment.MachineName.Equals(remote.GetProperty("server").GetString(),StringComparison.OrdinalIgnoreCase)||
           remote.GetProperty("inventory").EnumerateArray().Any(row=>string.Equals(row.GetProperty("path").GetString(),Prefix+Daily,StringComparison.OrdinalIgnoreCase)))return false;
        foreach(dynamic item in folder.GetTasks(1))
            if(string.Equals((string)item.Name,"Viteka - Reactivar reinicio",StringComparison.OrdinalIgnoreCase))return false;
        return true;
    }
    private static void SetChecked(dynamic folder,string name,string token,bool desired){
        dynamic current=folder.GetTask(name);
        string path=Prefix+name;
        if((string)current.Path!=path||(bool)current.Enabled==desired||Revision(path,(string)current.Xml,(bool)current.Enabled)!=token)throw new InvalidOperationException();
        current.Enabled=desired;
        if((bool)folder.GetTask(name).Enabled!=desired)throw new InvalidOperationException();
    }
    internal static int ChangeDaily(string mode,string token,string option=""){
        try{
            if(mode is not ("enable" or "disable" or "schedule"))return 1;
            dynamic folder=Folder();
            foreach(dynamic item in folder.GetTasks(1))
                if(string.Equals((string)item.Name,"Viteka - Reactivar reinicio",StringComparison.OrdinalIgnoreCase))return 1;
            if(mode=="schedule")ScheduleDaily((object)folder,token,option);
            else SetChecked((object)folder,Daily,token,mode=="enable");
            return 0;
        }catch{return 1;}
    }
    private static bool CanToggle(string name)=>Visible(name)&&
        !System.Text.RegularExpressions.Regex.IsMatch(name,"reinici|reboot|restart",System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static JsonElement Merge(JsonElement remote){
        if(!remote.TryGetProperty("inventory",out _)||!remote.GetProperty("server").GetString()!.Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase))return remote;
        var state=JsonNode.Parse(remote.GetRawText())!.AsObject();
        var rows=state["inventory"]!.AsArray();
        var seen=rows.Select(x=>x!["path"]!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int hidden=0;
        bool localRestart=false,manual=false;
        try{
            dynamic folder=Folder();
            bool available=DailyAvailable(remote,(object)folder);
            foreach(dynamic task in folder.GetTasks(1)){
                try{
                    string name=task.Name;
                    string path=Prefix+name;
                    if(!Visible(name)||!path.Equals((string)task.Path,StringComparison.OrdinalIgnoreCase)||!seen.Add(path))continue;
                    bool enabled=task.Enabled;
                    if(!CanToggle(name))localRestart=true;
                    string next="",token="",clock="",first="",reason="";
                    string[] skipped=[];
                    bool localDaily=name==Daily&&available;
                    try{
                        if(CanToggle(name)||localDaily)token=Revision(path,(string)task.Xml,enabled);
                        if(localDaily)manual=true;
                    }catch(Exception){hidden++;}
                    try{
                        DateTime date=task.NextRunTime;
                        if(enabled&&date>DateTime.Now)next=date.ToString("dd/MM/yyyy HH:mm");

                    }catch(Exception){hidden++;}
                    if(localDaily)try{
                        var calendar=ReadCalendar((object)task.Definition);
                        DateTime start=calendar.First;
                        skipped=calendar.Skipped;
                        clock=start.ToString("HH:mm");
                        first=start.ToString("yyyy-MM-dd");
                    }catch(System.IO.InvalidDataException ex){reason=ex.Message;}
                    catch(Exception ex){reason=$"Windows no pudo leer el horario (0x{ex.HResult:X8}).";}
                    rows.Add(JsonSerializer.SerializeToNode(new{path,enabled,token,next,skipped,clock,first,reason,localDaily,local=true,state=enabled?"Habilitada":"Deshabilitada"}));
                }catch(Exception){hidden++;}
            }
        }catch(Exception){hidden++;}
        if(manual){
            state.Remove("error");
            state.Remove("diagnostic");
        }else if(localRestart && state["error"] is not null)state["diagnostic"]="La sesión local encuentra una tarea de reinicio, pero el servicio no ha podido reconocerla. Revisa los permisos del servicio y la configuración de la tarea antes de modificarla.";
        else if(hidden>0||rows.Count==0)state["diagnostic"]=hidden>0?
            "Windows no permitió consultar todos los detalles. Comprueba los permisos de la carpeta Viteka.":
            "El servicio y la sesión de Windows no encontraron tareas visibles en la carpeta Viteka.";
        return JsonSerializer.SerializeToElement(state);
    }
    internal static async Task<JsonElement> Run(AccessServiceClient client,JsonElement request){
        string? action=request.GetProperty("action").GetString();
        string? token=request.GetProperty("revision").GetString();
        bool local=token?.StartsWith("local-",StringComparison.Ordinal)==true;
        if(!local){
            var result=await client.UtilityAsync("restart",request);
            if(action!="state"||!client.IsLocalServer||!AccessPolicy.CanConfigure(await client.RequireUserAsync()))return result;
            return await Task.Run(()=>Merge(result));
        }
        if(!client.IsLocalServer||action is not ("enable" or "disable" or "schedule")||!AccessPolicy.CanConfigure(await client.RequireUserAsync()))throw new AccessDeniedException();
        dynamic folder=Folder();
        foreach(dynamic task in folder.GetTasks(1)){
            string name=task.Name;
            string path=Prefix+name;
            if((!CanToggle(name)&&name!=Daily)||!path.Equals((string)task.Path,StringComparison.OrdinalIgnoreCase))continue;
            bool scheduling=action=="schedule";
            if(scheduling&&name!=Daily)continue;
            string option=scheduling?request.GetProperty("dates")[0].GetString()??"":"";
            bool desired=action=="enable";
            bool expected=scheduling?((bool)task.Enabled||!option.Contains(':')):desired;
            if((!scheduling&&(bool)task.Enabled==desired)||Revision(path,(string)task.Xml,(bool)task.Enabled)!=token)continue;
            if(name==Daily){
                var fresh=await client.UtilityAsync("restart",JsonSerializer.SerializeToElement(new{action="state",revision="",dates=Array.Empty<string>(),station=Environment.MachineName}));
                if(!DailyAvailable(fresh,(object)folder))throw new InvalidOperationException();
            }
            async Task Record(string status)=>await client.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{
                action="task.local."+action,operationId=Guid.NewGuid().ToString("N"),path,status
            }));
            await Record("pending");
            try{
                try{
                    if(scheduling)ScheduleDaily((object)folder,token!,option);
                    else SetChecked((object)folder,name,token!,desired);
                }
                catch(Exception ex) when(name==Daily&&ex.HResult==unchecked((int)0x80070005)){
                    var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=true,Verb="runas"};
                    start.ArgumentList.Add("--daily-state");
                    start.ArgumentList.Add(action!);
                    start.ArgumentList.Add(token!);
                    if(scheduling)start.ArgumentList.Add(option);
                    using var helper=System.Diagnostics.Process.Start(start)??throw new InvalidOperationException();
                    await helper.WaitForExitAsync();
                    if(helper.ExitCode!=0||(bool)folder.GetTask(name).Enabled!=expected)throw new InvalidOperationException();
                }
            }catch{await Record("error");throw;}
            await Record("ok");
            return JsonSerializer.SerializeToElement(new{saved=true});
        }
        throw new InvalidOperationException();
    }
}
