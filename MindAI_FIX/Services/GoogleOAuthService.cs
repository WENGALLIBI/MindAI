using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MindAI.Services;

public sealed class GoogleOAuthService
{
    private const string Scope = "openid email profile";
    private readonly string _dataFolder;

    public GoogleOAuthService(string dataFolder)
    {
        _dataFolder = dataFolder;
    }

    public async Task<GoogleUserInfo> SignInAsync()
    {
        var googleClient = LoadGoogleClient();

        using var listener = new HttpListener();
        var port = GetFreePort();

        // В Google OAuth для Desktop app loopback redirect разрешён.
        // Используем localhost и 127.0.0.1 как запасной вариант.
        var redirectUri = $"http://127.0.0.1:{port}/callback/";
        listener.Prefixes.Add(redirectUri);

        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new InvalidOperationException(
                "Не удалось запустить локальный OAuth-сервер. " +
                "Закройте другие копии программы и запустите приложение от обычного пользователя. " +
                "Детали: " + ex.Message);
        }

        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var authUrl = "https://accounts.google.com/o/oauth2/v2/auth?" +
            "client_id=" + Uri.EscapeDataString(googleClient.ClientId) +
            "&redirect_uri=" + Uri.EscapeDataString(redirectUri) +
            "&response_type=code" +
            "&scope=" + Uri.EscapeDataString(Scope) +
            "&state=" + Uri.EscapeDataString(state) +
            "&code_challenge=" + Uri.EscapeDataString(challenge) +
            "&code_challenge_method=S256" +
            "&access_type=offline" +
            "&prompt=select_account";

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        var ctxTask = listener.GetContextAsync();
        var done = await Task.WhenAny(ctxTask, Task.Delay(TimeSpan.FromMinutes(3)));
        if (done != ctxTask)
        {
            listener.Stop();
            throw new TimeoutException("Время входа через Google истекло. Нажмите «Войти через Google» ещё раз.");
        }

        var ctx = await ctxTask;
        var qs = ctx.Request.QueryString;
        var error = qs["error"];
        var code = qs["code"];
        var returnedState = qs["state"];

        var responseHtml = """
        <!doctype html>
        <html lang='ru'>
        <head>
          <meta charset='utf-8'>
          <meta name='viewport' content='width=device-width, initial-scale=1'>
          <title>MindAI — вход выполнен</title>
          <style>
            :root{--bg:#05060d;--bg2:#0a0f1e;--panel:rgba(12,15,28,.84);--line:rgba(255,255,255,.08);--text:#f6f7ff;--muted:#b9c1df;--accent:#8b5cf6;--accent2:#b794ff;--cyan:#7ce7db;--pink:#ff86d8}
            *{box-sizing:border-box} html,body{height:100%} body{margin:0;overflow:hidden;font-family:'Segoe UI',Arial,sans-serif;color:var(--text);
              background:radial-gradient(circle at 12% 20%, rgba(139,92,246,.26), transparent 28%), radial-gradient(circle at 88% 10%, rgba(124,231,219,.16), transparent 24%), radial-gradient(circle at 50% 120%, rgba(255,134,216,.08), transparent 30%), linear-gradient(180deg,var(--bg),var(--bg2));}
            .bg,.mesh,.orbs,.floaters,.sparkles{position:fixed;inset:0;pointer-events:none}.mesh{background-image:linear-gradient(rgba(255,255,255,.03) 1px, transparent 1px),linear-gradient(90deg, rgba(255,255,255,.03) 1px, transparent 1px);background-size:34px 34px;mask-image:radial-gradient(circle at center, #000 40%, transparent 86%);opacity:.24}.bg:before,.bg:after{content:'';position:absolute;border-radius:999px;filter:blur(80px)}.bg:before{width:34vw;height:34vw;left:-2vw;top:-5vw;background:rgba(139,92,246,.22);animation:drift 14s ease-in-out infinite}.bg:after{width:28vw;height:28vw;right:-2vw;bottom:-6vw;background:rgba(124,231,219,.14);animation:drift 18s ease-in-out infinite reverse}
            .orbs i,.floaters i,.sparkles i{position:absolute;display:block;border-radius:999px}.orbs i{width:9px;height:9px;background:linear-gradient(135deg,#fff,#cabdff);box-shadow:0 0 18px rgba(201,185,255,.44);opacity:.58;animation:orb 9s linear infinite}.orbs i:nth-child(1){left:14%;top:70%;animation-duration:11s}.orbs i:nth-child(2){left:28%;top:18%;animation-duration:8s}.orbs i:nth-child(3){left:64%;top:77%;animation-duration:13s}.orbs i:nth-child(4){left:81%;top:24%;animation-duration:10s}.orbs i:nth-child(5){left:54%;top:10%;animation-duration:12s}
            .floaters i{width:20px;height:20px;border:1px solid rgba(255,255,255,.15);background:rgba(255,255,255,.03);backdrop-filter:blur(6px);animation:floaty 16s linear infinite}.floaters i:nth-child(1){left:10%;bottom:-40px}.floaters i:nth-child(2){left:39%;bottom:-50px;animation-duration:19s}.floaters i:nth-child(3){left:66%;bottom:-42px;animation-duration:17s}.floaters i:nth-child(4){left:88%;bottom:-38px;animation-duration:22s}.floaters i:nth-child(5){left:54%;bottom:-60px;animation-duration:20s}
            .sparkles i{width:3px;height:3px;background:#fff;opacity:.45;animation:twinkle 4s ease-in-out infinite}.sparkles i:nth-child(1){left:20%;top:22%}.sparkles i:nth-child(2){left:72%;top:18%;animation-delay:1s}.sparkles i:nth-child(3){left:62%;top:70%;animation-delay:2s}.sparkles i:nth-child(4){left:30%;top:76%;animation-delay:.6s}
            .wrap{min-height:100%;display:grid;place-items:center;padding:30px}.card{position:relative;display:grid;grid-template-columns:minmax(340px,1fr) minmax(340px,1fr);gap:24px;align-items:center;width:min(1100px,100%);padding:30px;border-radius:34px;background:linear-gradient(180deg,rgba(18,20,38,.82),rgba(10,12,22,.94));border:1px solid var(--line);box-shadow:0 30px 120px rgba(0,0,0,.44);backdrop-filter:blur(18px);overflow:hidden}.card:before{content:'';position:absolute;inset:0;background:linear-gradient(120deg,rgba(255,255,255,.045),transparent 25%,transparent 70%,rgba(139,92,246,.09));pointer-events:none}
            .close{position:absolute;top:16px;right:16px;padding:11px 14px;border-radius:14px;border:1px solid var(--line);background:rgba(255,255,255,.04);color:#fff;font-weight:700;cursor:pointer;transition:.2s}.close:hover{background:rgba(255,255,255,.08);transform:translateY(-1px)}
            .left{position:relative;z-index:1;padding:8px 10px 8px 12px}.badge{display:inline-flex;align-items:center;gap:12px;padding:8px 14px;border-radius:999px;background:rgba(255,255,255,.05);border:1px solid var(--line);font-weight:700;font-size:13px}.logoBox{width:36px;height:36px;border-radius:12px;display:grid;place-items:center;background:linear-gradient(135deg,#b093ff,#7c5cff);font-size:23px;font-weight:900;box-shadow:0 10px 30px rgba(124,92,252,.32)} h1{margin:20px 0 10px;font-size:46px;line-height:1.02;letter-spacing:-.035em;background:linear-gradient(135deg,#fff 0%,#f4ecff 35%,#d6c9ff 65%,#97fff0 100%);-webkit-background-clip:text;background-clip:text;color:transparent}.sub{font-size:17px;line-height:1.72;color:var(--muted);max-width:560px}.ok{display:flex;gap:12px;align-items:flex-start;padding:16px 17px;border-radius:22px;background:rgba(139,92,246,.09);border:1px solid rgba(139,92,246,.22);margin-top:18px}.dot{width:14px;height:14px;border-radius:50%;margin-top:4px;background:linear-gradient(135deg,var(--accent2),var(--cyan));box-shadow:0 0 18px rgba(139,92,246,.65)} .chips{display:flex;gap:10px;flex-wrap:wrap;margin-top:18px}.chip{padding:10px 14px;border-radius:14px;background:rgba(255,255,255,.05);border:1px solid var(--line);font-size:13px;color:#edf0ff}.tip{font-size:13px;color:#97a0c7;margin-top:16px}
            .scene{position:relative;min-height:390px;display:grid;place-items:center}.scene-core{position:relative;width:360px;height:320px}.blob{position:absolute;inset:20px 40px auto auto;width:280px;height:280px;border-radius:50%;background:radial-gradient(circle at 35% 35%, rgba(139,92,246,.44), rgba(100,80,255,.08) 54%, transparent 70%);filter:blur(10px);animation:drift 9s ease-in-out infinite}.halo{position:absolute;left:60px;top:38px;width:240px;height:240px;border-radius:50%;border:1px solid rgba(255,255,255,.08);box-shadow:0 0 0 18px rgba(255,255,255,.02), 0 0 0 38px rgba(139,92,246,.03)}
            .toy{position:absolute;width:104px;height:104px;border-radius:30px;display:grid;place-items:center;background:linear-gradient(135deg,#b396ff,#7c5cff);box-shadow:0 18px 40px rgba(124,92,252,.36), inset 0 1px 0 rgba(255,255,255,.32);left:174px;top:20px;animation:ball 4.8s ease-in-out infinite}.toy .m{font-size:58px;font-weight:900;color:#fff}
            .cat{position:absolute;left:18px;top:52px;width:330px;height:260px;filter:drop-shadow(0 18px 36px rgba(0,0,0,.35))}.cat svg{width:100%;height:100%;overflow:visible}.pawR{transform-origin:216px 188px;animation:pawR 4.8s ease-in-out infinite}.pawL{transform-origin:130px 184px;animation:pawL 4.8s ease-in-out infinite}.tail{transform-origin:256px 196px;animation:tail 2.2s ease-in-out infinite}.blinkL,.blinkR{animation:blink 5s linear infinite}
            @keyframes drift{0%,100%{transform:translateY(0) translateX(0)}50%{transform:translateY(-18px) translateX(10px)}} @keyframes orb{0%{transform:translateY(0) scale(.8)}50%{transform:translateY(-28px) scale(1.15)}100%{transform:translateY(0) scale(.8)}} @keyframes floaty{0%{transform:translateY(0) rotate(0deg)}100%{transform:translateY(-110vh) rotate(360deg)}} @keyframes twinkle{0%,100%{opacity:.2;transform:scale(.6)}50%{opacity:1;transform:scale(1.4)}} @keyframes ball{0%,100%{transform:translate(0,0) rotate(-8deg)}18%{transform:translate(-18px,18px) rotate(0deg)}38%{transform:translate(16px,52px) rotate(14deg)}65%{transform:translate(-10px,26px) rotate(-4deg)}82%{transform:translate(6px,8px) rotate(-10deg)}} @keyframes pawR{0%,16%,100%{transform:rotate(0deg) translate(0,0)}28%{transform:rotate(-20deg) translate(14px,-16px)}42%{transform:rotate(10deg) translate(-6px,8px)}58%{transform:rotate(-28deg) translate(24px,-22px)}72%{transform:rotate(3deg) translate(0,0)}} @keyframes pawL{0%,100%{transform:rotate(0deg)}45%{transform:rotate(8deg) translate(3px,4px)}60%{transform:rotate(-8deg) translate(-2px,-2px)}} @keyframes tail{0%,100%{transform:rotate(10deg)}50%{transform:rotate(-12deg)}} @keyframes blink{0%,46%,100%{transform:scaleY(1)}48%,50%{transform:scaleY(.08)}}
            @media (max-width:920px){.card{grid-template-columns:1fr;padding:22px}.scene{order:-1;min-height:300px}.scene-core{transform:scale(.9)}h1{font-size:36px}.sub{font-size:15px}}
          </style>
        </head>
        <body>
          <div class='bg'></div><div class='mesh'></div>
          <div class='orbs'><i></i><i></i><i></i><i></i><i></i></div>
          <div class='floaters'><i></i><i></i><i></i><i></i><i></i></div>
          <div class='sparkles'><i></i><i></i><i></i><i></i></div>
          <div class='wrap'>
            <div class='card'>
              <button class='close' onclick='window.close()'>Закрыть ✕</button>
              <div class='left'>
                <div class='badge'><div class='logoBox'>M</div><span>MindAI • Google вход</span></div>
                <h1>Добро пожаловать в MindAI ✨</h1>
                <p class='sub'>Аккаунт Google успешно подключён. Теперь можно вернуться в приложение и продолжить работу с mind-картами, AI-ответами, файлами и конспектами.</p>
                <div class='ok'><div class='dot'></div><div><div style='font-weight:800;margin-bottom:4px'>Авторизация завершена</div><div style='color:var(--muted);font-size:14px;line-height:1.55'>Если MindAI уже открыт, просто вернитесь в него — вход завершится автоматически.</div></div></div>
                <div class='chips'><div class='chip'>🔒 Безопасный локальный вход</div><div class='chip'>🧠 AI и mind-карты готовы</div><div class='chip'>💾 Данные профиля сохранены</div></div>
                <div class='tip'>Подсказка: если окно не закрывается само, нажмите <b>«Закрыть»</b>.</div>
              </div>
              <div class='scene'>
                <div class='scene-core'>
                  <div class='blob'></div><div class='halo'></div>
                  <div class='toy'><div class='m'>M</div></div>
                  <div class='cat'>
                    <svg viewBox='0 0 360 280' xmlns='http://www.w3.org/2000/svg' aria-hidden='true'>
                      <defs>
                        <linearGradient id='fur' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='#fbf8ff'/><stop offset='100%' stop-color='#ddd3ff'/></linearGradient>
                        <linearGradient id='fur2' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='#d5c7ff'/><stop offset='100%' stop-color='#9b84ff'/></linearGradient>
                      </defs>
                      <ellipse cx='182' cy='232' rx='116' ry='18' fill='rgba(0,0,0,.20)'/>
                      <g class='tail'><path d='M278 188c37 15 48 49 18 62-22 10-38-5-34-21 4-12 19-14 19-14-15-4-25-16-26-33-1-11 4-21 12-29' fill='none' stroke='url(#fur2)' stroke-width='20' stroke-linecap='round'/></g>
                      <path d='M108 184c0-48 37-82 83-82h18c47 0 84 34 84 82v8c0 37-28 67-63 67h-58c-35 0-64-30-64-67z' fill='url(#fur)'/>
                      <path d='M134 103 150 66l24 32' fill='url(#fur)'/><path d='M244 103 229 66l-26 33' fill='url(#fur)'/>
                      <circle cx='171' cy='148' r='10' fill='#111827'/><circle cx='226' cy='148' r='10' fill='#111827'/>
                      <g class='blinkL'><rect x='162' y='146' width='18' height='3' rx='2' fill='#111827' opacity='0'/></g><g class='blinkR'><rect x='217' y='146' width='18' height='3' rx='2' fill='#111827' opacity='0'/></g>
                      <path d='M198 158 188 167 203 167Z' fill='#f472b6'/><path d='M186 169c8 7 16 7 23 0' fill='none' stroke='#6b7280' stroke-width='3' stroke-linecap='round'/>
                      <path d='M161 168c-22 0-35 5-48 12' fill='none' stroke='#c9c2ed' stroke-width='3' stroke-linecap='round'/><path d='M163 177c-20 2-32 8-42 16' fill='none' stroke='#c9c2ed' stroke-width='3' stroke-linecap='round'/><path d='M227 168c22 0 35 5 48 12' fill='none' stroke='#c9c2ed' stroke-width='3' stroke-linecap='round'/><path d='M225 177c20 2 32 8 42 16' fill='none' stroke='#c9c2ed' stroke-width='3' stroke-linecap='round'/>
                      <g class='pawL'><path d='M118 204c0-24 14-42 34-42 16 0 27 10 31 28l6 30h-65c-4-4-6-9-6-16z' fill='url(#fur2)' opacity='.95'/></g>
                      <g class='pawR'><path d='M201 194c4-18 18-30 34-30 19 0 30 13 30 31 0 13-10 23-24 23h-39z' fill='url(#fur)'/><circle cx='248' cy='212' r='4' fill='#b59dff'/><circle cx='238' cy='215' r='4' fill='#b59dff'/><circle cx='228' cy='216' r='4' fill='#b59dff'/></g>
                    </svg>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </body>
        </html>
        """;
        var bytes = Encoding.UTF8.GetBytes(responseHtml);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
        listener.Stop();

        if (!string.IsNullOrWhiteSpace(error)) throw new InvalidOperationException("Google вернул ошибку: " + error);
        if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Google не вернул код авторизации.");
        if (returnedState != state) throw new InvalidOperationException("Ошибка безопасности OAuth: state не совпал.");

        using var http = new HttpClient();
        var tokenFields = new Dictionary<string, string>
        {
            ["client_id"] = googleClient.ClientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        };

        if (!string.IsNullOrWhiteSpace(googleClient.ClientSecret))
            tokenFields["client_secret"] = googleClient.ClientSecret;

        var tokenResponse = await http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(tokenFields));
        var tokenJson = await tokenResponse.Content.ReadAsStringAsync();

        if (!tokenResponse.IsSuccessStatusCode)
        {
            if (tokenJson.Contains("redirect_uri_mismatch", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Google OAuth настроен как Web application или в Redirect URI нет loopback-адреса. " +
                    "Создайте OAuth Client типа Desktop app и положите скачанный JSON в google_oauth.json рядом с EXE.");
            throw new InvalidOperationException("Не удалось получить токен Google: " + tokenJson);
        }

        using var tokenDoc = JsonDocument.Parse(tokenJson);
        var accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString();
        if (string.IsNullOrWhiteSpace(accessToken)) throw new InvalidOperationException("Google не вернул access_token.");

        using var req = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        var userResponse = await http.SendAsync(req);
        var userJson = await userResponse.Content.ReadAsStringAsync();
        if (!userResponse.IsSuccessStatusCode) throw new InvalidOperationException("Не удалось получить профиль Google: " + userJson);

        using var userDoc = JsonDocument.Parse(userJson);
        var root = userDoc.RootElement;
        var email = root.GetProperty("email").GetString() ?? "";
        var name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? email : email;
        var picture = root.TryGetProperty("picture", out var picEl) ? picEl.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(email)) throw new InvalidOperationException("Google не вернул email.");
        return new GoogleUserInfo(name, email.ToLowerInvariant(), picture);
    }

    private GoogleClientSettings LoadGoogleClient()
    {
        var candidates = new List<string>
        {
            Path.Combine(_dataFolder, "google_oauth.json")
        };

        // Только защищённая папка пользователя. Из папки проекта/EXE секреты не читаем,
        // чтобы случайно не выложить рабочий google_oauth.json в GitHub.
        candidates.AddRange(Directory.GetFiles(_dataFolder, "client_secret*.json", SearchOption.TopDirectoryOnly));

        var path = candidates.FirstOrDefault(File.Exists);

        if (string.IsNullOrWhiteSpace(path))
        {
            var createPath = Path.Combine(_dataFolder, "google_oauth.json");
            Directory.CreateDirectory(_dataFolder);
            if (!File.Exists(createPath))
            {
                File.WriteAllText(createPath,
                    "{\n" +
                    "  \"installed\": {\n" +
                    "    \"client_id\": \"PASTE_CLIENT_ID_HERE\",\n" +
                    "    \"project_id\": \"PASTE_PROJECT_ID_HERE\",\n" +
                    "    \"auth_uri\": \"https://accounts.google.com/o/oauth2/auth\",\n" +
                    "    \"token_uri\": \"https://oauth2.googleapis.com/token\",\n" +
                    "    \"auth_provider_x509_cert_url\": \"https://www.googleapis.com/oauth2/v1/certs\",\n" +
                    "    \"client_secret\": \"PASTE_CLIENT_SECRET_HERE\",\n" +
                    "    \"redirect_uris\": [\"http://localhost\"]\n" +
                    "  }\n" +
                    "}\n", Encoding.UTF8);
            }
            throw new FileNotFoundException(
                "Не найден рабочий Google OAuth файл. Я создал безопасный шаблон здесь: " + createPath +
                ". Вставьте туда данные Desktop OAuth Client из Google Cloud Console. Этот файл НЕ нужно выкладывать в GitHub.",
                createPath);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;

        // Поддерживаем оба формата от Google:
        // installed — правильный вариант для Desktop app;
        // web — тоже читаем, чтобы показать понятную ошибку при redirect_uri_mismatch.
        if (root.TryGetProperty("installed", out var installed))
            root = installed;
        else if (root.TryGetProperty("web", out var web))
            root = web;

        var clientId = root.TryGetProperty("client_id", out var idEl) ? idEl.GetString() : null;
        var clientSecret = root.TryGetProperty("client_secret", out var secretEl) ? secretEl.GetString() : null;

        if (string.IsNullOrWhiteSpace(clientId) || clientId.Contains("PASTE_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("В google_oauth.json нужно указать настоящий client_id из Google Cloud Console.");

        if (string.IsNullOrWhiteSpace(clientSecret) || clientSecret.Contains("PASTE_", StringComparison.OrdinalIgnoreCase))
            clientSecret = "";

        return new GoogleClientSettings(clientId, clientSecret);
    }

    private static int GetFreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed record GoogleUserInfo(string Name, string Email, string Picture);
internal sealed record GoogleClientSettings(string ClientId, string ClientSecret);
