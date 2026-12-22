using System.IO;
using System.Globalization;
namespace Viteka.Desktop;

internal static partial class LocalTasks
{
    // Move the existing calendar boundary. No helper process or new startup task.
    private static DateTime Boundary(dynamic def)
    {
        var root=System.Xml.Linq.XElement.Parse((string)def.XmlText);
        var ns=root.Name.Namespace;
        var triggers=root.Element(ns+"Triggers")?.Elements().ToArray();
        if(triggers==null||triggers.Length!=1)throw new InvalidDataException("La tarea debe tener un único desencadenador.");
        var t=triggers[0];
        var daily=t.Element(ns+"ScheduleByDay");
        if(daily==null||((int?)daily.Element(ns+"DaysInterval")??1)!=1)
            throw new InvalidDataException("La programación de Windows no es diaria.");
        if((bool?)t.Element(ns+"Enabled")==false||t.Element(ns+"EndBoundary")!=null||t.Element(ns+"Repetition")!=null)
            throw new InvalidDataException("El desencadenador está desactivado o tiene repeticiones o una fecha final.");
        int logon=def.Principal.LogonType;
        if(logon is not (2 or 3 or 5))throw new InvalidDataException($"Windows requiere otras credenciales para editar esta tarea (tipo {logon}).");
        var raw=(string?)t.Element(ns+"StartBoundary")??"";
        var parsed=System.Xml.XmlConvert.ToDateTime(raw,System.Xml.XmlDateTimeSerializationMode.Local);
        return parsed;
    }

    private static void ScheduleDaily(dynamic folder,string token,string option)
    {
        dynamic entry=folder.GetTask(Daily);
        bool enabled=entry.Enabled;
        if((string)entry.Path!=Prefix+Daily ||
           Revision(Prefix+Daily,(string)entry.Xml,enabled)!=token)throw new InvalidOperationException();
        dynamic def=entry.Definition;
        DateTime previous=Boundary((object)def);
        var now=DateTime.Now;
        var limit=now.AddMinutes(1);
        var time=previous.TimeOfDay;
        if(option is "24h" or "48h" or "72h")limit=DateTimeOffset.Now.AddHours(int.Parse(option[..2],CultureInfo.InvariantCulture)).LocalDateTime;
        else if(option=="resume"){}
        else if(TimeOnly.TryParseExact(option,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var clock)){
            time=clock.ToTimeSpan();
            if(previous.Date>now.Date)limit=previous.Date;
        }
        else if(DateOnly.TryParseExact(option,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)
            &&day> DateOnly.FromDateTime(now)&&day<=DateOnly.FromDateTime(now.AddYears(2)))
            limit=day.ToDateTime(TimeOnly.MinValue);
        else throw new ArgumentException();
        var first=limit.Date+time;
        if(first<limit)first=first.AddDays(1);
        if(first<=now.AddMinutes(1)||TimeZoneInfo.Local.IsInvalidTime(first))throw new ArgumentException();
        def.Triggers.Item(1).StartBoundary=first.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture);
        dynamic check=folder.GetTask(Daily);
        bool keepEnabled=enabled||!option.Contains(':');
        def.Settings.Enabled=keepEnabled;
        if((bool)check.Enabled!=enabled||Revision(Prefix+Daily,(string)check.Xml,enabled)!=token)throw new InvalidOperationException();
        // TASK_UPDATE | TASK_IGNORE_REGISTRATION_TRIGGERS. Keep original account.
        folder.RegisterTaskDefinition(Daily,def,36,def.Principal.UserId,null,def.Principal.LogonType,null);
        dynamic saved=folder.GetTask(Daily);
        if((bool)saved.Enabled!=keepEnabled||Boundary((object)saved.Definition)!=first)throw new InvalidOperationException();
    }
}
