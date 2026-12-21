using Microsoft.Web.WebView2.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Viteka.Desktop;

internal sealed class PortalConsent(string root,string identity)
{
    private readonly string file=Path.Combine(root,"consent-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))+".dat");
    private record Choice(string Name,string Value,string Domain,string Path,DateTime Expires,CoreWebView2CookieSameSiteKind SameSite);
    private static bool Valid(Choice c)=>
        c.Domain.TrimStart('.') is "viteka-farmacias.atlassian.net" or "atlassian.net" or "atlassian.com" or "id.atlassian.com" or "soporte.viteka.es" &&
        c.Name.ToLowerInvariant() is "atl-cookie-consent" or "atl-cookie-consent-version" or "atl-cookie-consent-timestamp" or "atl-cookie-consent-v2" or "optanonconsent" or "optanonalertboxclosed" or "cookieconsent" or "cookieyes-consent" &&
        c.Expires.ToUniversalTime()>DateTime.UtcNow;
    internal void Restore(CoreWebView2CookieManager manager)
    {
        try{
            if(!File.Exists(file))return;
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            foreach(var c in JsonSerializer.Deserialize<Choice[]>(bytes)??[]){
                if(!Valid(c))continue;
                var cookie=manager.CreateCookie(c.Name,c.Value,c.Domain,c.Path);
                cookie.IsSecure=true;
                cookie.Expires=c.Expires;
                cookie.SameSite=c.SameSite;
                manager.AddOrUpdateCookie(cookie);
            }
        }catch(Exception){ /* A corrupt preference must not block login. */ }
    }
    internal async Task Save(CoreWebView2CookieManager manager)
    {
        try{
            var cookies=await manager.GetCookiesAsync("");
            var selected=cookies.Where(c=>!c.IsHttpOnly&&!c.IsSession)
                .Select(c=>new Choice(c.Name,c.Value,c.Domain,c.Path,c.Expires,c.SameSite)).Where(Valid).ToArray();
            if(selected.Length==0)return;
            var bytes=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(selected),null,DataProtectionScope.CurrentUser);
            File.WriteAllBytes(file+".tmp",bytes);
            File.Move(file+".tmp",file,true);
        }catch(Exception){ /* Keep previous preferences on shutdown. */ }
    }
}
