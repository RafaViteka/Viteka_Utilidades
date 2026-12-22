using System.IO;
using System.Globalization;
namespace Viteka.Desktop;

internal static partial class LocalTasks
{
    private const string Segment="VitekaCalendar_";
    private sealed record CalendarState(DateTime First,DateTime Tail,string[] Skipped);
    private static DateTime ReadTime(string text)=>System.Xml.XmlConvert.ToDateTime(text,System.Xml.XmlDateTimeSerializationMode.Local);
    private static string Stamp(DateTime date)=>date.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture);
    private static string Iso(DateTime day)=>day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    private static CalendarState ReadCalendar(dynamic def)
    {
        var root=System.Xml.Linq.XElement.Parse((string)def.XmlText);
        var ns=root.Name.Namespace;
        var triggers=root.Element(ns+"Triggers")?.Elements().ToArray();
        if(triggers==null||triggers.Length is <1 or >48)throw new InvalidDataException("Número de desencadenadores incompatible.");
        bool Managed(System.Xml.Linq.XElement e)=>((string?)e.Attribute("id"))?.StartsWith(Segment,StringComparison.Ordinal)==true;
        var t=triggers.SingleOrDefault(x=>!Managed(x))??throw new InvalidDataException("Falta el horario diario principal.");
        var daily=t.Element(ns+"ScheduleByDay");
        if(daily==null||((int?)daily.Element(ns+"DaysInterval")??1)!=1)
            throw new InvalidDataException("La programación de Windows no es diaria.");
        if((bool?)t.Element(ns+"Enabled")==false||t.Element(ns+"EndBoundary")!=null||t.Element(ns+"Repetition")!=null)
            throw new InvalidDataException("El desencadenador está desactivado o tiene repeticiones o una fecha final.");
        int logon=def.Principal.LogonType;
        if(logon is not (2 or 3 or 5))throw new InvalidDataException($"Windows requiere otras credenciales para editar esta tarea (tipo {logon}).");
        var raw=(string?)t.Element(ns+"StartBoundary")??"";
        var parsed=System.Xml.XmlConvert.ToDateTime(raw,System.Xml.XmlDateTimeSerializationMode.Local);
        var ranges=new List<(DateTime Start,DateTime End)>();
        foreach(var part in triggers.Where(Managed)){
            var start=ReadTime((string?)part.Element(ns+"StartBoundary")??"");
            var end=ReadTime((string?)part.Element(ns+"EndBoundary")??"");
            if(start.TimeOfDay!=parsed.TimeOfDay||end.TimeOfDay!=TimeSpan.Zero||end<=start||end>=parsed.Date||
               part.Element(ns+"ScheduleByDay")==null||((int?)part.Element(ns+"ScheduleByDay")?.Element(ns+"DaysInterval")??1)!=1||
               (bool?)part.Element(ns+"Enabled")==false||part.Element(ns+"Repetition")!=null||
               (string?)part.Attribute("id")!=Segment+end.ToString("yyyyMMdd",CultureInfo.InvariantCulture))
                throw new InvalidDataException("Se modificó el calendario fuera de Conecta.");
            ranges.Add((start,end));
        }
        var first=ranges.Count==0?parsed:ranges.Min(x=>x.Start);
        var skipped=new List<string>();
        var today=DateTime.Today;
        for(var day=today;day<parsed.Date&&day<=today.AddYears(2);day=day.AddDays(1))
            if(day+parsed.TimeOfDay>DateTime.Now&&!ranges.Any(x=>day>=x.Start.Date&&day<x.End))skipped.Add(Iso(day));
        return new CalendarState(first,parsed,skipped.ToArray());
    }

    private static void ScheduleDaily(dynamic folder,string token,string option)
    {
        dynamic entry=folder.GetTask(Daily);
        bool enabled=entry.Enabled;
        if((string)entry.Path!=Prefix+Daily ||
           Revision(Prefix+Daily,(string)entry.Xml,enabled)!=token)throw new InvalidOperationException();
        dynamic def=entry.Definition;
        var old=ReadCalendar((object)def);
        DateTime previous=old.First;
        var excluded=new SortedSet<DateTime>();
        var now=DateTime.Now;
        var limit=now.AddMinutes(1);
        var time=previous.TimeOfDay;
        if(option.StartsWith("days=",StringComparison.Ordinal)){
            var values=option[5..].Split(',');
            if(values.Length is <1 or >90)throw new ArgumentException();
            foreach(var value in values){
                var date=DateTime.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture);
                if(date+time<=limit||date>now.Date.AddYears(2))throw new ArgumentException();
                excluded.Add(date);
            }
        }
        else if(option is "24h" or "48h" or "72h")limit=DateTimeOffset.Now.AddHours(int.Parse(option[..2],CultureInfo.InvariantCulture)).LocalDateTime;
        else if(option=="resume"){}
        else if(TimeOnly.TryParseExact(option,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var clock)){
            time=clock.ToTimeSpan();
            foreach(string value in old.Skipped)excluded.Add(DateTime.ParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture));
            if(previous.Date>now.Date)limit=previous.Date;
        }
        else if(DateOnly.TryParseExact(option,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)
            &&day> DateOnly.FromDateTime(now)&&day<=DateOnly.FromDateTime(now.AddYears(2)))
            limit=day.ToDateTime(TimeOnly.MinValue);
        else throw new ArgumentException();
        var first=limit.Date+time;
        if(first<limit)first=first.AddDays(1);
        if(first<=now.AddMinutes(1)||TimeZoneInfo.Local.IsInvalidTime(first))throw new ArgumentException();
        dynamic triggers=def.Triggers;
        for(int i=triggers.Count;i>=1;i--){
            string? id=triggers.Item(i).Id;
            if(id?.StartsWith(Segment,StringComparison.Ordinal)==true)triggers.Remove(i);
        }
        // Keep the original open-ended trigger and add only bounded runs before it.
        var cursor=first;
        foreach(var skip in excluded){
            if(skip<cursor.Date)continue;
            if(cursor.Date<skip){
                if(triggers.Count>=48||TimeZoneInfo.Local.IsInvalidTime(cursor))throw new ArgumentException();
                dynamic part=triggers.Create(2);
                part.Id=Segment+skip.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
                part.StartBoundary=Stamp(cursor);
                part.EndBoundary=Stamp(skip);
                part.DaysInterval=(short)1;
                part.Enabled=true;
            }
            cursor=skip.AddDays(1)+time;
        }
        if(TimeZoneInfo.Local.IsInvalidTime(cursor))throw new ArgumentException();
        triggers.Item(1).StartBoundary=Stamp(cursor);
        var plan=ReadCalendar((object)def);
        dynamic check=folder.GetTask(Daily);
        bool keepEnabled=enabled||!option.Contains(':');
        def.Settings.Enabled=keepEnabled;
        if((bool)check.Enabled!=enabled||Revision(Prefix+Daily,(string)check.Xml,enabled)!=token)throw new InvalidOperationException();
        // TASK_UPDATE | TASK_IGNORE_REGISTRATION_TRIGGERS. Keep original account.
        folder.RegisterTaskDefinition(Daily,def,36,def.Principal.UserId,null,def.Principal.LogonType,null);
        dynamic saved=folder.GetTask(Daily);
        var actual=ReadCalendar((object)saved.Definition);
        if((bool)saved.Enabled!=keepEnabled||actual.Tail!=plan.Tail||actual.First!=plan.First||!actual.Skipped.SequenceEqual(plan.Skipped))throw new InvalidOperationException();
    }
}
