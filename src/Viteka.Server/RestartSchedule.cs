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
        var tasks=new List<object>();
        foreach(string path in new[]{@"\",@"\Viteka"}) {
            try {
                foreach(dynamic item in service.GetFolder(path).GetTasks(1))
                    if(Regex.IsMatch((string)item.Name,@"^(Reinicio diario|Reinicio 9 de 10|Viteka_Reinicio_9_de_10(_desde_\d{4}-\d{2}-\d{2})?)$",RegexOptions.IgnoreCase)) tasks.Add(item);
            } catch(System.IO.DirectoryNotFoundException) {}
        }
        if(tasks.Count!=1)return new {error="Se requiere una única tarea de reinicio compatible.",server=Environment.MachineName};
        dynamic task=tasks.Single();
        string target=task.Path;
        dynamic folder=service.GetFolder(target[..Math.Max(1,target.LastIndexOf('\\'))]);
        dynamic def=task.Definition;
        string system=Environment.SystemDirectory;
        if(def.Actions.Count!=1||def.Settings.StartWhenAvailable||def.Triggers.Count<1||
           !string.Equals((string)def.Actions.Item(1).Path,Path.Combine(system,"shutdown.exe"),StringComparison.OrdinalIgnoreCase)||
           !Regex.IsMatch((string)def.Actions.Item(1).Arguments,"^/r +/f +/t +0 +/c +\"Reinicio\" *$",RegexOptions.IgnoreCase))throw new InvalidDataException();
        foreach(dynamic t in def.Triggers)
            if(t.Type!=2||!t.Enabled||!string.IsNullOrEmpty((string?)t.EndBoundary)||!string.IsNullOrEmpty((string?)t.Repetition.Interval)||
               !Regex.IsMatch((string)t.StartBoundary,@"T02:00:00(\.0+)?$")||!(t.DaysInterval==1||t.DaysInterval==10))throw new InvalidDataException();
        var raw=db.Transaction((c,tx)=>PharmacyDatabase.Get(c,tx,Key));
        var plan=raw==null?new Plan(target,"0",[],[],"",false):JsonSerializer.Deserialize<Plan>(raw,PharmacyDatabase.Json)!;
        var now=DateTime.Now;
        var first=now.Date.AddDays(now.Hour>=2?1:0);
        bool enabled=task.Enabled;
        string revision=plan.Revision+enabled+first.ToString("yyyyMMdd")+Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes((string)task.Xml)));
        var pending=plan.Dates.Where(x=>DateTime.ParseExact(x,"yyyy-MM-dd",null).AddHours(4)>now).ToArray();
        bool active=plan.Forever||pending.Length>0;
        bool legacy=false;
        foreach(dynamic item in folder.GetTasks(1))if(item.Name=="Viteka - Reactivar reinicio"&&item.Enabled&&(DateTime)item.NextRunTime>now)legacy=true;
        if(input.Action!="state" && (string)folder.GetTask(task.Name).Xml!=(string)task.Xml)throw new InvalidOperationException();
        if(plan.Path!=target||legacy||(!enabled&&!active)||plan.Forever&&enabled)
            return new {server=Environment.MachineName,error="Pausa externa, antigua o pendiente de revisión. Comprueba el Programador de tareas."};
        if(input.Action=="state")return new {server=Environment.MachineName,target,revision,active,enabled,dates=pending,plan.Forever,plan.Last,
            first=first.ToString("yyyy-MM-dd"),next=enabled?((DateTime)task.NextRunTime).ToString("dd/MM/yyyy HH:mm"):"Deshabilitado"};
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
