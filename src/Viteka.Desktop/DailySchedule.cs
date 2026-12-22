using System.Globalization;
namespace Viteka.Desktop;

internal static partial class LocalTasks
{
    // Move the existing calendar boundary. No helper process or new startup task.
    private static DateTime Boundary(dynamic def)
    {
        if(def.Triggers.Count!=1 || def.Principal.LogonType is not (2 or 3 or 5))throw new InvalidOperationException();
        dynamic trigger=def.Triggers.Item(1);
        if(trigger.Type!=2 || trigger.DaysInterval!=1 || !trigger.Enabled ||
           !string.IsNullOrEmpty((string?)trigger.EndBoundary) ||
           !string.IsNullOrEmpty((string?)trigger.Repetition.Interval))throw new InvalidOperationException();
        return DateTime.ParseExact((string)trigger.StartBoundary,["yyyy-MM-ddTHH:mm","yyyy-MM-ddTHH:mm:ss","yyyy-MM-ddTHH:mm:ss.FFFFFFF"],CultureInfo.InvariantCulture,DateTimeStyles.None);
    }

    private static void ScheduleDaily(dynamic folder,string token,string option)
    {
        dynamic entry=folder.GetTask(Daily);
        if((string)entry.Path!=Prefix+Daily || !(bool)entry.Enabled ||
           Revision(Prefix+Daily,(string)entry.Xml,true)!=token)throw new InvalidOperationException();
        dynamic def=entry.Definition;
        DateTime previous=Boundary((object)def);
        var now=DateTime.Now;
        var limit=now.AddMinutes(1);
        var time=previous.TimeOfDay;
        if(option=="24h")limit=DateTimeOffset.Now.AddHours(24).LocalDateTime;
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
        if(!(bool)check.Enabled||Revision(Prefix+Daily,(string)check.Xml,true)!=token)throw new InvalidOperationException();
        // TASK_UPDATE | TASK_IGNORE_REGISTRATION_TRIGGERS. Keep original account.
        folder.RegisterTaskDefinition(Daily,def,36,def.Principal.UserId,null,def.Principal.LogonType,null);
        dynamic saved=folder.GetTask(Daily);
        if(!(bool)saved.Enabled||Boundary((object)saved.Definition)!=first)throw new InvalidOperationException();
    }
}
