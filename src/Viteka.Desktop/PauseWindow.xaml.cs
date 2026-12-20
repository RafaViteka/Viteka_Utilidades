using System.Text.Json;
using System.Windows;
using Viteka.Core;

namespace Viteka.Desktop;

public partial class PauseWindow : Window
{
    private readonly AccessServiceClient client=new();
    private DateTime first;
    private DateTime? next;
    private string revision="";
    private bool active;
    public PauseWindow(){
        InitializeComponent();
        Night.Checked+=(_,_)=>Describe();
        Until.Checked+=(_,_)=>Describe();
        Forever.Checked+=(_,_)=>Describe();
        Last.SelectedDateChanged+=(_,_)=>Describe();
        Closed+=(_,_)=>client.Dispose();
        Loaded+=(_,_)=>UserName.Focus();
    }
    private void ExitWindow(object sender,RoutedEventArgs args)=>Close();
    private async void Authenticate(object sender,RoutedEventArgs args){
        Body.IsEnabled=false;
        try{
            var payload=new{name=UserName.Text.Trim(),password=Secret.Password};
            Secret.Clear();
            await client.HandleAsync("auth.login",JsonSerializer.SerializeToElement(new{command="auth.login",payload}));
            if(!AccessPolicy.CanManageUsers(await client.RequireUserAsync())){
                Message.Text="Se requiere una cuenta de administración.";return;
            }
            Enter.IsDefault=false;
            Login.Visibility=Visibility.Collapsed;
            Refresh.Visibility=Visibility.Visible;
            await ReadState();
        }catch{Message.Text="Comprueba el usuario, la contraseña y la conexión al servidor.";}
        finally{Body.IsEnabled=true;}
    }
    private Task<JsonElement> Request(string action,string[] dates)=>client.UtilityAsync("restart",
        JsonSerializer.SerializeToElement(new{action,revision,dates,station=Environment.MachineName}));
    private async void Reload(object sender,RoutedEventArgs args){
        Body.IsEnabled=false;
        try{await ReadState();}finally{Body.IsEnabled=true;}
    }
    private async Task ReadState(){
        Choices.Visibility=Apply.Visibility=Visibility.Collapsed;
        Heading.Text="Pausa del reinicio";
        Server.Text="Consultando horario…";
        try{
            var s=await Request("state",[]);
            Server.Text=s.GetProperty("server").GetString();
            if(s.TryGetProperty("error",out var error)){Message.Text=error.GetString();return;}
            if(!s.GetProperty("target").GetString()!.StartsWith(@"\Viteka\",StringComparison.OrdinalIgnoreCase)){
                Message.Text="La tarea está fuera de Viteka.";return;
            }
            revision=s.GetProperty("revision").GetString()!;
            active=s.GetProperty("active").GetBoolean();
            first=DateTime.ParseExact(s.GetProperty("first").GetString()!,"yyyy-MM-dd",null);
            next=DateTime.TryParseExact(s.GetProperty("nextDay").GetString(),"yyyy-MM-dd",null,System.Globalization.DateTimeStyles.None,out var date)?date:null;
            Server.Text+="  ·  02:00 h  ·  "+(active?"Pausa registrada":"Próxima ejecución "+s.GetProperty("next").GetString());
            Heading.Text=active?"Reinicio en pausa":"¿Hasta cuándo quieres pausar el reinicio?";
            Apply.Content=active?"Reactivar reinicio":"Confirmar pausa";
            Cancel.Content=active?"Mantener pausa":"Cancelar";
            Night.Content=next==first?"Solo esta noche":"Solo el próximo";
            Last.DisplayDateStart=first;
            Last.DisplayDateEnd=first.AddDays(89);
            if(!active)Choices.Visibility=Visibility.Visible;
            Apply.Visibility=Visibility.Visible;
            Describe();
            if(active)Message.Text=(s.GetProperty("forever").GetBoolean()?"Pausa indefinida.":"Madrugadas en pausa · "+string.Join(", ",s.GetProperty("dates").EnumerateArray().Select(x=>x.GetString())))+" Reactivar recupera el horario sin reiniciar el equipo.";
        }catch{Message.Text="No se pudo consultar la tarea. Actualiza el estado antes de continuar.";}
    }
    private void Describe(){
        CalendarBox.Visibility=Until.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        Apply.IsEnabled=true;
        if(active)return;
        if(Forever.IsChecked==true){Message.Text="La pausa se mantendrá hasta que vuelvas a abrir el icono y reactives el horario.";return;}
        var end=Until.IsChecked==true?Last.SelectedDate:next;
        Apply.IsEnabled=end.HasValue&&end.Value>=first&&(Until.IsChecked!=true||end.Value<first.AddDays(90));
        Message.Text=Apply.IsEnabled?$"Se omitirán las 02:00 del {(Until.IsChecked==true?first:end):dd/MM/yyyy} al {end:dd/MM/yyyy}. El horario se reactivará a las 04:00 sin reiniciar el equipo.":Until.IsChecked==true?"Elige la última madrugada, hasta 90 días.":"Windows no indica un próximo reinicio.";
    }
    private async void Change(object sender,RoutedEventArgs args){
        if(!active&&Until.IsChecked==true&&!Last.SelectedDate.HasValue)return;
        var action=active?"resume":Forever.IsChecked==true?"forever":"pause";
        string[] dates=action!="pause"?[]:Until.IsChecked==true?
            Enumerable.Range(0,(Last.SelectedDate!.Value-first).Days+1).Select(i=>first.AddDays(i).ToString("yyyy-MM-dd")).ToArray():
            [next!.Value.ToString("yyyy-MM-dd")];
        if(MessageBox.Show(this,Server.Text+"\n"+Message.Text,Apply.Content.ToString()!,MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
        Body.IsEnabled=false;
        try{
            var result=await Request(action,dates);
            if(!result.GetProperty("saved").GetBoolean())throw new InvalidOperationException();
            await ReadState();
            Message.Text=(action=="resume"?"Pausa cancelada. ":"Pausa confirmada. ")+Message.Text;
        }catch{Apply.Visibility=Visibility.Collapsed;Message.Text="No se pudo confirmar el cambio. Actualiza el estado del servidor.";}
        finally{Body.IsEnabled=true;}
    }
}
