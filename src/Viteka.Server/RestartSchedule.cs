using System.Text.Json;
using System.Text.RegularExpressions;
using Viteka.Core;
namespace Viteka.Server;

internal sealed class RestartSchedule(PharmacyDatabase db)
{
    internal record Request(string Action,string Revision,string[] Dates,string Station);
    record Plan(string Path,string Revision,string[] Dates,string[] Helpers,string Last,bool Forever);
    const string Key="restart.plan";
    readonly object gate=new();
    public object Handle(AccessUserView actor,Request input,string ip)
    {
        if(!AccessPolicy.CanManageUsers(actor)) throw new AccessDeniedException();
        if(!OperatingSystem.IsWindows())throw new ArgumentException("Requiere servidor Windows.");
        lock(gate) {
            try {return ReadOrChange(actor,input,ip);}
            catch(AccessDeniedException){throw;}
            catch(Exception) {throw new ArgumentException("Comprueba la tarea de reinicio y sus permisos en el servidor. Actualiza el estado antes de continuar.");}
        }
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    object ReadOrChange(AccessUserView actor,Request input,string ip)
    {
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        service.Connect();
        var raw=db.Transaction((c,tx)=>PharmacyDatabase.Get(c,tx,Key));
        var stored=raw==null?null:JsonSerializer.Deserialize<Plan>(raw,PharmacyDatabase.Json);
        var tasks=new List<object>();
        var inventory=new List<object>();
        var blocked=false;
        var legacyPause=false;
        var privileged=AccessPolicy.CanConfigure(actor);
        var toggle=input.Action is "enable" or "disable";
        if(toggle&&!privileged)throw new AccessDeniedException();
        string Token(string path,string xml,bool enabled)=>Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path+"|"+enabled+"|"+xml)));
        string? selected=null;
        void Scan(dynamic current)
        {
            foreach(dynamic item in current.GetTasks(1))
            {
                string path=item.Path;
                string name=item.Name;
                bool on=item.Enabled;
                bool known=Regex.IsMatch(name,@"\A(Reinicio diario|Reinicio 9 de 10|Viteka_Reinicio_9_de_10(_desde_\d{4}-\d{2}-\d{2})?)\z",RegexOptions.IgnoreCase);
                bool helper=name.Equals("Viteka - Reactivar reinicio",StringComparison.OrdinalIgnoreCase);
                if(helper && (on && (DateTime)item.NextRunTime>DateTime.Now || !on && item.Definition.RegistrationInfo.Source=="Viteka.PausaReinicio.3"))legacyPause=true;
                if(helper||name.StartsWith("Conecta-",StringComparison.OrdinalIgnoreCase))continue;
                if(privileged||known){
                    bool protectedPlan=stored!=null&&string.Equals(stored.Path,path,StringComparison.OrdinalIgnoreCase)
                        &&(stored.Forever||stored.Dates.Any(x=>DateTime.ParseExact(x,"yyyy-MM-dd",null).AddHours(4)>DateTime.Now));
                    string token=privileged&&!protectedPlan?Token(path,(string)item.Xml,on):"";
                    if(toggle&&token.Length>0&&input.Revision==token)selected=name;
                    DateTime next=on?(DateTime)item.NextRunTime:DateTime.MinValue;
                    inventory.Add(new{path,token,enabled=on,state=on?"Habilitada":"Deshabilitada",next=next>DateTime.Now?next.ToString("dd/MM/yyyy HH:mm"):""});
                }
                if(!known && !Regex.IsMatch(name,@"reinici|reboot|restart",RegexOptions.IgnoreCase))continue;
                if(helper||name.StartsWith("Conecta-",StringComparison.OrdinalIgnoreCase))continue;
                if(!on && stored?.Path!=path)continue;
                dynamic actions=item.Definition.Actions;
                bool restart=actions.Count==1 && actions.Item(1).Type==0 &&
                    string.Equals((string)actions.Item(1).Path,Path.Combine(Environment.SystemDirectory,"shutdown.exe"),StringComparison.OrdinalIgnoreCase)
                    && Regex.IsMatch((string)actions.Item(1).Arguments,"^/r +/f +/t +0 +/c +\"Reinicio\" *$",RegexOptions.IgnoreCase);
                if(!restart){if(known&&on)blocked=true;continue;}
                if(!Regex.IsMatch(path,@"\A\\[\p{L}\p{N} _().\\-]+\z")){blocked=true;continue;}
                tasks.Add(item);
                if(!known&&!privileged)inventory.Add(new{path,token="",enabled=on,state=on?"Habilitada":"Deshabilitada",next=""});
            }
        }
        object Report(string error)=>new{error,server=Environment.MachineName,inventory,allowLocalDaily=privileged&&stored==null&&!legacyPause&&!blocked&&tasks.Count==0};
        try{Scan((object)service.GetFolder(@"\Viteka"));}
        catch(Exception e) when(!toggle && (e.HResult==unchecked((int)0x80070002)||e.HResult==unchecked((int)0x80070003)))
        {return Report(@"No existe la carpeta \Viteka en el servidor.");}
        catch(System.UnauthorizedAccessException) when(!toggle){return Report(@"Sin acceso a \Viteka.");}
        if(toggle){
            if(selected==null||legacyPause||selected.Contains('\\')||selected.Contains('/'))throw new InvalidOperationException();
            dynamic root=service.GetFolder(@"\Viteka");
            dynamic entry=root.GetTask(selected);
            bool desiredState=input.Action=="enable";
            string fullPath=@"\Viteka\"+selected;
            if((string)entry.Path!=fullPath||(bool)entry.Enabled==desiredState||
                Token(fullPath,(string)entry.Xml,(bool)entry.Enabled)!=input.Revision)throw new InvalidOperationException();
            var who=new AuditActor(actor.Id,actor.Name);
            string operation=Guid.NewGuid().ToString("N");
            string detail=fullPath+" · "+actor.Name+" · "+ip;
            db.Record(who,"task."+input.Action,"pending",detail,operation);
            try{
                entry.Enabled=desiredState;
                if((bool)root.GetTask(selected).Enabled!=desiredState)throw new InvalidOperationException();
            }catch{db.Complete(operation,who,"error",detail);throw;}
            db.Complete(operation,who,"ok",detail);
            return new{saved=true};
        }
        if(blocked)return Report("Hay una carpeta sin acceso o una tarea con configuración incompatible. Revisa las tareas detectadas.");
        if(legacyPause)return Report("Existe una pausa de la herramienta anterior. Se conserva sin cambios.");
        if(tasks.Count==0)return Report("Sin reinicio programado compatible activo en Viteka.");
        if(tasks.Count>1)return Report("Hay varios reinicios activos o con pausa registrada. Revisa las coincidencias antes de realizar cambios.");
        dynamic task=tasks.Single();
        string target=task.Path;
        dynamic folder=service.GetFolder(target[..Math.Max(1,target.LastIndexOf('\\'))]);
        dynamic def=task.Definition;
        string system=Environment.SystemDirectory;
        if(def.Actions.Count!=1||def.Settings.StartWhenAvailable||def.Triggers.Count<1||
           !string.Equals((string)def.Actions.Item(1).Path,Path.Combine(system,"shutdown.exe"),StringComparison.OrdinalIgnoreCase)||
           !Regex.IsMatch((string)def.Actions.Item(1).Arguments,"^/r +/f +/t +0 +/c +\"Reinicio\" *$",RegexOptions.IgnoreCase))return Report("El reinicio detectado requiere revisar sus acciones o el calendario de las 02:00.");
        foreach(dynamic t in def.Triggers)
            if(t.Type!=2||!t.Enabled||!string.IsNullOrEmpty((string?)t.EndBoundary)||!string.IsNullOrEmpty((string?)t.Repetition.Interval)||
               !Regex.IsMatch((string)t.StartBoundary,@"T02:00:00(\.0+)?$")||!(t.DaysInterval==1||t.DaysInterval==10))return Report("El reinicio detectado requiere revisar sus acciones o el calendario de las 02:00.");
        var plan=stored??new Plan(target,"0",[],[],"",false);
        var now=DateTime.Now;
        var first=now.Date.AddDays(now.Hour>=2?1:0);
        bool enabled=task.Enabled;
        string revision=plan.Revision+enabled+first.ToString("yyyyMMdd")+Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes((string)task.Xml)));
        DateTime upcoming=enabled?(DateTime)task.NextRunTime:DateTime.MinValue;
        var pending=plan.Dates.Where(x=>DateTime.ParseExact(x,"yyyy-MM-dd",null).AddHours(4)>now).ToArray();
        bool active=plan.Forever||pending.Length>0;
        bool legacy=false;
        foreach(dynamic item in folder.GetTasks(1))if(item.Name=="Viteka - Reactivar reinicio"&&item.Enabled&&(DateTime)item.NextRunTime>now)legacy=true;
        if(input.Action!="state" && (string)folder.GetTask(task.Name).Xml!=(string)task.Xml)throw new InvalidOperationException();
        if(plan.Path!=target||legacy||(!enabled&&!active)||plan.Forever&&enabled)
            return Report("Pausa externa o pendiente de revisión. Comprueba el Programador de tareas.");
        if(input.Action=="state")return new {server=Environment.MachineName,inventory,target,revision,active,enabled,dates=pending,plan.Forever,plan.Last,
            first=first.ToString("yyyy-MM-dd"),
            nextDay=upcoming>now&&upcoming.Hour==2&&upcoming.Minute==0?upcoming.ToString("yyyy-MM-dd"):"",
            next=enabled?((DateTime)task.NextRunTime).ToString("dd/MM/yyyy HH:mm"):"Deshabilitado"};
        if(input.Revision!=revision||now.TimeOfDay.TotalMinutes is >=119 and <=130||task.State==2||task.State==4)throw new InvalidOperationException();
        var cancel=input.Action=="resume";
        var forever=input.Action=="forever";
        if(active!=cancel||input.Action is not ("resume" or "forever" or "pause"))throw new InvalidOperationException();
        var days=cancel||forever?Array.Empty<DateTime>():input.Dates.Distinct().Select(x=>DateTime.ParseExact(x,"yyyy-MM-dd",null)).Order().ToArray();
        if(!cancel&&!forever&&(days.Length is 0 or >90||days.First()<first||days.Last()>first.AddYears(2)))throw new ArgumentException();
        var actorId=new AuditActor(actor.Id,actor.Name);
        var note=$"{actor.Name} · {input.Station[..Math.Min(64,input.Station.Length)]} ({ip}) · {now:dd/MM/yyyy HH:mm}";
        string id=Guid.NewGuid().ToString("N");
        var helpers=new List<string>();
        void Create(DateTime time,bool restore){
            string name="Conecta-"+id+"-"+helpers.Count;
            dynamic h=service.NewTask(0);
            h.RegistrationInfo.Description="Viteka Conecta "+id;
            h.Settings.StartWhenAvailable=restore;
            h.Settings.AllowDemandStart=false;
            h.Settings.DisallowStartIfOnBatteries=false;
            h.Settings.StopIfGoingOnBatteries=false;
            h.Settings.DeleteExpiredTaskAfter="PT1H";
            dynamic trigger=h.Triggers.Create(1);
            trigger.StartBoundary=time.ToString("yyyy-MM-ddTHH:mm:ss");
            trigger.EndBoundary=(restore?time.AddHours(20):time.AddMinutes(29)).ToString("yyyy-MM-ddTHH:mm:ss");
            dynamic action=h.Actions.Create(0);
            action.Path=Path.Combine(system,"schtasks.exe");
            action.Arguments="/Change /TN \""+target+"\" "+(restore?"/ENABLE":"/DISABLE");
            folder.RegisterTaskDefinition(name,h,2,"SYSTEM",null,5);
            helpers.Add(name);
            dynamic registered=folder.GetTask(name);
            if(!registered.Enabled||registered.Definition.Actions.Count!=1||
                registered.Definition.Actions.Item(1).Arguments!=action.Arguments||
                registered.Definition.Triggers.Count!=1||
                Math.Abs(((DateTime)registered.NextRunTime-time).TotalSeconds)>1)throw new InvalidOperationException();
        }
        var dates=days.Select(x=>x.ToString("yyyy-MM-dd")).ToArray();
        db.Record(actorId,"restart."+input.Action,"pending",note+" · "+string.Join(", ",dates),id);
        try {
            if(cancel){
                if(!enabled){
                    task.Enabled=true;
                    if(!folder.GetTask(task.Name).Enabled)throw new InvalidOperationException();
                    enabled=true;
                }
                var owned=new List<string>();
                foreach(dynamic item in folder.GetTasks(1))
                    if(plan.Helpers.Contains((string)item.Name)){
                        if(item.Definition.RegistrationInfo.Description!="Viteka Conecta "+plan.Revision)throw new InvalidOperationException();
                        owned.Add((string)item.Name);
                    }
                foreach(var name in owned)folder.DeleteTask(name,0);
            }
            foreach(var day in days){
                if(!days.Contains(day.AddDays(1)))Create(day.AddHours(4),true);
                if(day!=first&&!days.Contains(day.AddDays(-1)))Create(day.AddMinutes(90),false);
            }
            bool desired=cancel||!forever&&days.First()!=first;
            if(DateTime.Now.Date!=now.Date||DateTime.Now.TimeOfDay.TotalMinutes is >=119 and <=130)throw new InvalidOperationException();
            if((bool)folder.GetTask(task.Name).Enabled!=enabled)throw new InvalidOperationException();
            if(enabled!=desired)task.Enabled=desired;
            if((bool)folder.GetTask(task.Name).Enabled!=desired)throw new InvalidOperationException();
            var updated=new Plan(target,id,dates,helpers.ToArray(),note,forever);
            db.Transaction((c,tx)=>{PharmacyDatabase.Set(c,tx,Key,updated);return true;});
            db.Complete(id,actorId,"ok",note+" · "+string.Join(", ",dates));
            return new {saved=true};
        }catch{
            if(!cancel&&folder.GetTask(task.Name).Enabled)foreach(var name in helpers)folder.DeleteTask(name,0);
            db.Complete(id,actorId,"error",note);
            throw;
        }
    }
}
