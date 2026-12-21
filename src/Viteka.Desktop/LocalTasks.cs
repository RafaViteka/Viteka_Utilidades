using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Viteka.Core;

namespace Viteka.Desktop;

internal static class LocalTasks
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

    private static bool CanToggle(string name)=>Visible(name)&&
        !System.Text.RegularExpressions.Regex.IsMatch(name,"reinici|reboot|restart",System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static JsonElement Merge(JsonElement remote){
        if(!remote.TryGetProperty("inventory",out _)||!remote.GetProperty("server").GetString()!.Equals(Environment.MachineName,StringComparison.OrdinalIgnoreCase))return remote;
        var state=JsonNode.Parse(remote.GetRawText())!.AsObject();
        var rows=state["inventory"]!.AsArray();
        var seen=rows.Select(x=>x!["path"]!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int hidden=0;
        bool localRestart=false;
        try{
            dynamic folder=Folder();
            foreach(dynamic task in folder.GetTasks(1)){
                try{
                    string name=task.Name;
                    string path=Prefix+name;
                    if(!Visible(name)||!path.Equals((string)task.Path,StringComparison.OrdinalIgnoreCase)||!seen.Add(path))continue;
                    bool enabled=task.Enabled;
                    if(!CanToggle(name))localRestart=true;
                    string next="",token="";
                    try{
                        DateTime date=task.NextRunTime;
                        if(enabled&&date>DateTime.Now)next=date.ToString("dd/MM/yyyy HH:mm");
                        if(CanToggle(name))token=Revision(path,(string)task.Xml,enabled);
                    }catch(Exception){hidden++;}
                    rows.Add(JsonSerializer.SerializeToNode(new{path,enabled,token,next,local=true,state=enabled?"Habilitada":"Deshabilitada"}));
                }catch(Exception){hidden++;}
            }
        }catch(Exception){hidden++;}
        if(localRestart && state["error"] is not null)state["diagnostic"]="La sesión local encuentra una tarea de reinicio, pero el servicio no ha podido reconocerla. Revisa los permisos del servicio y la configuración de la tarea antes de modificarla.";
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
        if(!client.IsLocalServer||action is not ("enable" or "disable")||!AccessPolicy.CanConfigure(await client.RequireUserAsync()))throw new AccessDeniedException();
        dynamic folder=Folder();
        foreach(dynamic task in folder.GetTasks(1)){
            string name=task.Name;
            string path=Prefix+name;
            if(!CanToggle(name)||!path.Equals((string)task.Path,StringComparison.OrdinalIgnoreCase))continue;
            bool desired=action=="enable";
            if((bool)task.Enabled==desired||Revision(path,(string)task.Xml,(bool)task.Enabled)!=token)continue;
            async Task Record(string status)=>await client.UtilityAsync("activity.record",JsonSerializer.SerializeToElement(new{
                action="task.local."+action,operationId=Guid.NewGuid().ToString("N"),path,status
            }));
            await Record("pending");
            try{
                dynamic current=folder.GetTask(name);
                if((string)current.Path!=path||Revision(path,(string)current.Xml,(bool)current.Enabled)!=token)throw new InvalidOperationException();
                current.Enabled=desired;
                if((bool)folder.GetTask(name).Enabled!=desired)throw new InvalidOperationException();
            }catch{await Record("error");throw;}
            await Record("ok");
            return JsonSerializer.SerializeToElement(new{saved=true});
        }
        throw new InvalidOperationException();
    }
}
