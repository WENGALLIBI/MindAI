using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using MindAI.Models;
using MindAI.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UglyToad.PdfPig;

// Явные алиасы — устраняют конфликты имён с DocumentFormat.OpenXml.Wordprocessing
using WpfColor         = System.Windows.Media.Color;
using WpfColors        = System.Windows.Media.Colors;
using WpfFontFamily    = System.Windows.Media.FontFamily;
using WpfTextAlignment = System.Windows.TextAlignment;

namespace MindAI;

public partial class MainWindow : Window
{
    private readonly AppStorage _storage;
    private readonly GeminiService _gemini = new();
    private GoogleOAuthService? _googleOAuth;
    private string _currentTheme = "dark";

    public MainWindow()
    {
        InitializeComponent();
        _storage = new AppStorage();
        _googleOAuth = new GoogleOAuthService(_storage.DataFolder);
        Loaded += async (_, _) => await InitBrowserAsync();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private async Task InitBrowserAsync()
    {
        var userData = Path.Combine(_storage.DataFolder, "WebView2UserData");
        var env = await CoreWebView2Environment.CreateAsync(null, userData);
        await Browser.EnsureCoreWebView2Async(env);
        Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        Browser.CoreWebView2.Settings.IsZoomControlEnabled = false;
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = true;
        await Browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync("""
            window.addEventListener('wheel', e => { if (e.ctrlKey) e.preventDefault(); }, { passive:false });
            window.addEventListener('keydown', e => { if (e.ctrlKey && ['+','-','=','0'].includes(e.key)) e.preventDefault(); });
        """);
        Browser.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        var index = Path.Combine(AppContext.BaseDirectory, "WebApp", "index.html");
        Browser.CoreWebView2.Navigate(new Uri(index).AbsoluteUri + "?v=" + DateTimeOffset.Now.ToUnixTimeSeconds());
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? requestId = null;
        try
        {
            var req = JObject.Parse(e.WebMessageAsJson);
            requestId = req.Value<string>("requestId") ?? Guid.NewGuid().ToString("N");
            var action = req.Value<string>("action") ?? "";
            var data = req["data"] as JObject ?? new JObject();
            object result = action switch
            {
                "session"            => _storage.Session(),
                "login"              => _storage.Login(data.Value<string>("email") ?? "", data.Value<string>("password") ?? ""),
                "register"           => _storage.Register(data.Value<string>("name") ?? "", data.Value<string>("email") ?? "", data.Value<string>("password") ?? ""),
                "logout"             => _storage.Logout(),
                "googleLogin"        => await GoogleLoginAsync(),
                "getMaps"            => _storage.GetMaps(),
                "createMap"          => _storage.CreateMap(data.Value<string>("title") ?? "Новая mind-карта"),
                "saveMap"            => _storage.SaveMap(data.ToObject<MindMap>() ?? new MindMap()),
                "deleteMap"          => _storage.DeleteMap(data.Value<int>("id")),
                "shareMap"           => _storage.ShareMap(data.Value<int>("mapId"), data.Value<string>("email") ?? "", data.Value<string>("accessRole") ?? "Editor"),
                "revokeMapAccess"    => _storage.RevokeMapAccess(data.Value<int>("mapId"), data.Value<int>("userId")),
                "getMapCollaborators"=> _storage.GetMapCollaborators(data.Value<int>("mapId")),
                "getMapUpdates"      => _storage.GetMapUpdates(data.Value<int>("mapId"), data.Value<int>("knownVersion")),
                "updatePresence"     => _storage.UpdatePresence(data.Value<int>("mapId"), data["x"]?.Type == JTokenType.Null ? null : data.Value<double?>("x"), data["y"]?.Type == JTokenType.Null ? null : data.Value<double?>("y"), data.Value<string>("nodeId") ?? "", data.Value<string>("action") ?? "смотрит карту"),
                "getPresence"        => _storage.GetPresence(data.Value<int>("mapId")),
                "generateAi"         => await GenerateAiAsync(data.Value<string>("text") ?? ""),
                "generateAiFromFile" => await GenerateAiFromFileAsync(data.ToObject<ImportedAiFile>() ?? new ImportedAiFile()),
                "generateSummary"    => await GenerateSummaryAsync(data.ToObject<ImportedAiFile>() ?? new ImportedAiFile()),
                "generateIdeas"      => await GenerateIdeasAsync(data.Value<string>("text") ?? ""),
                "testAi"             => await TestAiAsync(),
                "getAiSettings"      => _storage.GetAiSettings(),
                "saveAiSettings"     => _storage.SaveAiSettings(data.Value<string>("apiKey") ?? "", data.Value<string>("model") ?? "gemini-2.5-flash-lite"),
                "getUsers"           => _storage.GetUsers(),
                "getStats"           => _storage.GetStats(),
                "importAnyFile"      => ImportAnyFile(),
                "exportPng"          => await ExportPngAsync(data.Value<string>("title") ?? "mind-map"),
                "exportPdf"          => await ExportPdfAsync(data.Value<string>("title") ?? "mind-map"),
                "exportMapPngFull"   => ExportMapPngFull(data),
                "exportMapPdfFull"   => ExportMapPdfFull(data),
                "exportMarkdown"     => ExportMarkdown(data),
                "exportTextOutline"  => ExportTextOutline(data),
                "minimize"           => WindowAction("minimize"),
                "maximize"           => WindowAction("maximize"),
                "close"              => WindowAction("close"),
                "setTheme"           => SetTitleBarTheme(data.Value<string>("theme") ?? "dark"),
                "openHelp"           => OpenHelp(),
                // Профиль
                "getUserProfile"     => _storage.GetUserProfile(),
                "updateProfile"      => _storage.UpdateProfile(data.Value<string>("name") ?? "", data.Value<string>("email") ?? ""),
                "changePassword"     => _storage.ChangePassword(data.Value<string>("oldPassword") ?? "", data.Value<string>("newPassword") ?? ""),
                "exportAllMaps"      => _storage.ExportAllMaps(),
                // AI история
                "saveAiHistory"      => _storage.SaveAiHistory(data.Value<string>("query") ?? "", data.Value<string>("result") ?? ""),
                "getAiHistory"       => _storage.GetAiHistory(),
                "deleteAiHistory"    => _storage.DeleteAiHistory(data.Value<int>("id")),
                // Напоминания
                "getReminders"       => _storage.GetReminders(),
                "saveReminder"       => _storage.SaveReminder(data.Value<string>("text") ?? "", data.Value<string>("remindAt") ?? ""),
                "toggleReminder"     => _storage.ToggleReminder(data.Value<int>("id")),
                "deleteReminder"     => _storage.DeleteReminder(data.Value<int>("id")),
                // Admin
                "getAdminStats"      => _storage.GetAdminStats(),
                "setUserRole"        => _storage.SetUserRole(data.Value<int>("targetId"), data.Value<string>("role") ?? ""),
                "setUserStatus"      => _storage.SetUserStatus(data.Value<int>("targetId"), data.Value<string>("status") ?? ""),
                "getUserMapsAdmin"   => _storage.GetUserMapsAdmin(data.Value<int>("targetId")),
                "getLogs"            => _storage.GetLogs(data.Value<int>("filterUserId"), data.Value<string>("dateFrom") ?? "", data.Value<string>("dateTo") ?? ""),
                "backupDatabase"     => _storage.BackupDatabase(),
                "getQuotas"          => _storage.GetQuotas(data.Value<int>("userId")),
                "setQuota"           => _storage.SetQuota(data.Value<int>("userId"), data.Value<int>("mapLimit"), data.Value<int>("nodeLimit")),
                _                    => new { ok = false, error = "Неизвестная команда: " + action }
            };
            Reply(requestId, result);
        }
        catch (Exception ex)
        {
            Reply(requestId ?? Guid.NewGuid().ToString("N"), new { ok = false, error = ex.Message });
        }
    }

    // ── Адаптация цвета TitleBar под тему ──────────────────────────
    private object SetTitleBarTheme(string theme)
    {
        _currentTheme = theme;
        Dispatcher.Invoke(() =>
        {
            switch (theme)
            {
                case "light":
                    TitleBarGrid.Background = new SolidColorBrush(WpfColor.FromRgb(240, 240, 248));
                    RootBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(240, 240, 248));
                    RootBorder.BorderBrush  = new SolidColorBrush(WpfColor.FromRgb(216, 216, 232));
                    AppTitle.Foreground     = new SolidColorBrush(WpfColor.FromRgb(17, 17, 32));
                    LogoBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(124, 92, 252));
                    // кнопки окна
                    BtnMinimize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(96, 96, 160));
                    BtnMaximize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(96, 96, 160));
                    BtnClose.Foreground     = new SolidColorBrush(WpfColor.FromRgb(96, 96, 160));
                    break;

                case "rose":
                    TitleBarGrid.Background = new SolidColorBrush(WpfColor.FromRgb(254, 240, 245));
                    RootBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(254, 240, 245));
                    RootBorder.BorderBrush  = new SolidColorBrush(WpfColor.FromRgb(255, 196, 216));
                    AppTitle.Foreground     = new SolidColorBrush(WpfColor.FromRgb(58, 0, 24));
                    LogoBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(224, 23, 90));
                    BtnMinimize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(158, 48, 96));
                    BtnMaximize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(158, 48, 96));
                    BtnClose.Foreground     = new SolidColorBrush(WpfColor.FromRgb(158, 48, 96));
                    break;

                default: // dark
                    TitleBarGrid.Background = new SolidColorBrush(WpfColor.FromRgb(3, 3, 9));
                    RootBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(3, 3, 9));
                    RootBorder.BorderBrush  = new SolidColorBrush(WpfColor.FromRgb(30, 30, 46));
                    AppTitle.Foreground     = new SolidColorBrush(WpfColor.FromRgb(232, 232, 240));
                    LogoBorder.Background   = new SolidColorBrush(WpfColor.FromRgb(124, 92, 252));
                    BtnMinimize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(107, 107, 133));
                    BtnMaximize.Foreground  = new SolidColorBrush(WpfColor.FromRgb(107, 107, 133));
                    BtnClose.Foreground     = new SolidColorBrush(WpfColor.FromRgb(107, 107, 133));
                    break;
            }
        });
        return new { ok = true };
    }

    private async Task<object> GoogleLoginAsync()
    {
        if (_googleOAuth == null) return new { ok = false, error = "Google OAuth не готов." };
        var googleUser = await _googleOAuth.SignInAsync();
        return _storage.LoginWithGoogle(googleUser.Name, googleUser.Email);
    }

    private object WindowAction(string action)
    {
        if (action == "minimize") WindowState = WindowState.Minimized;
        if (action == "maximize") ToggleMaximize();
        if (action == "close")    Close();
        return new { ok = true };
    }

    private async Task<object> TestAiAsync()
    {
        var settings = _storage.AiSettingsRaw();
        var text = await _gemini.TestAsync(settings.ApiKey, settings.Model);
        return new { ok = true, text };
    }

    private async Task<object> GenerateAiAsync(string text)
    {
        var settings = _storage.AiSettingsRaw();
        var result = await _gemini.GenerateMindMapAsync(settings.ApiKey, settings.Model, text);
        return new { ok = true, title = result.Title, nodes = result.Nodes, edges = result.Edges };
    }

    private async Task<object> GenerateAiFromFileAsync(ImportedAiFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Text) && string.IsNullOrWhiteSpace(file.Base64))
            return new { ok = false, error = "Сначала импортируйте файл." };
        var settings = _storage.AiSettingsRaw();
        var result = await _gemini.GenerateMindMapFromFileAsync(settings.ApiKey, settings.Model, file);
        return new { ok = true, title = result.Title, nodes = result.Nodes, edges = result.Edges };
    }

    private async Task<object> GenerateIdeasAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new { ok = false, error = "Введите тему для идей." };
        var settings = _storage.AiSettingsRaw();
        var md = await _gemini.GenerateIdeasAsync(settings.ApiKey, settings.Model, text);
        return new { ok = true, markdown = md };
    }

    private async Task<object> GenerateSummaryAsync(ImportedAiFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Text) && string.IsNullOrWhiteSpace(file.Base64))
            return new { ok = false, error = "Сначала импортируйте файл или вставьте текст." };
        var settings = _storage.AiSettingsRaw();
        var md = await _gemini.GenerateSummaryAsync(settings.ApiKey, settings.Model, file);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            SafeName(Path.GetFileNameWithoutExtension(file.FileName)) + "_конспект.md");
        await File.WriteAllTextAsync(path, md, Encoding.UTF8);
        _storage.SaveImportedFile(file.FileName, file.MimeType,
            string.IsNullOrWhiteSpace(file.Text) ? "[binary file]" : file.Text);
        return new { ok = true, markdown = md, path };
    }

    private object ImportAnyFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт файла для Gemini",
            Filter = "Все поддерживаемые|*.txt;*.md;*.csv;*.json;*.xml;*.html;*.css;*.js;*.cs;*.xaml;*.sql;*.pdf;*.docx;*.png;*.jpg;*.jpeg;*.webp|Текст|*.txt;*.md;*.csv;*.json;*.xml;*.html;*.css;*.js;*.cs;*.xaml;*.sql|PDF|*.pdf|Word|*.docx|Изображения|*.png;*.jpg;*.jpeg;*.webp|Все файлы|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return new { ok = false, cancelled = true };
        var info = new FileInfo(dialog.FileName);
        if (info.Length > 10_000_000) return new { ok = false, error = "Файл слишком большой. Ограничение: 10 МБ." };
        var ext  = info.Extension.ToLowerInvariant();
        var file = new ImportedAiFile { FileName = info.Name, MimeType = Mime(ext) };
        if (ext == ".pdf")  file.Text   = ExtractPdf(dialog.FileName);
        else if (ext == ".docx") file.Text = ExtractDocx(dialog.FileName);
        else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp")
            file.Base64 = Convert.ToBase64String(File.ReadAllBytes(dialog.FileName));
        else file.Text = File.ReadAllText(dialog.FileName, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(file.Text) && string.IsNullOrWhiteSpace(file.Base64))
            return new { ok = false, error = "Не удалось прочитать файл." };
        _storage.SaveImportedFile(file.FileName, file.MimeType, file.Text);
        return new { ok = true, file.FileName, file.MimeType, file.Text, file.Base64, file.IsBinary };
    }

    private async Task<object> ExportMarkdownAsync(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var nodes = data["nodes"]?.ToObject<List<MindNode>>() ?? new List<MindNode>();
        var path  = DesktopPath(title, ".md");
        await File.WriteAllLinesAsync(path, BuildMarkdown(title, nodes), Encoding.UTF8);
        return new { ok = true, path };
    }

    private async Task<object> ExportJsonAsync(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var path  = DesktopPath(title, ".json");
        await File.WriteAllTextAsync(path, data.ToString(Formatting.Indented), Encoding.UTF8);
        return new { ok = true, path };
    }

    private async Task<object> ExportTxtAsync(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var nodes = data["nodes"]?.ToObject<List<MindNode>>() ?? new List<MindNode>();
        var path  = DesktopPath(title, ".txt");
        var lines = BuildMarkdown(title, nodes)
            .Select(x => x.Replace("# ", "").Replace("- ", "• ")).ToList();
        await File.WriteAllLinesAsync(path, lines, Encoding.UTF8);
        return new { ok = true, path };
    }

    private async Task<object> ExportHtmlAsync(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var nodes = data["nodes"]?.ToObject<List<MindNode>>() ?? new List<MindNode>();
        var path  = DesktopPath(title, ".html");
        var body  = string.Join("\n", BuildMarkdown(title, nodes)
            .Select(line => line.StartsWith("# ") ? $"<h1>{Esc(line[2..])}</h1>" : $"<p>{Esc(line)}</p>"));
        var html  = $"<!doctype html><html lang='ru'><meta charset='utf-8'><title>{Esc(title)}</title><body style='font-family:Segoe UI,Arial;background:#030309;color:#e5e7eb;padding:40px'>{body}</body></html>";
        await File.WriteAllTextAsync(path, html, Encoding.UTF8);
        return new { ok = true, path };
    }

    private object ExportDocx(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var nodes = data["nodes"]?.ToObject<List<MindNode>>() ?? new List<MindNode>();
        var path  = DesktopPath(title, ".docx");
        using var doc  = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());
        var body = main.Document.Body!;
        body.Append(MakePara(title, "Title"));
        foreach (var line in BuildMarkdown(title, nodes).Skip(2))
            body.Append(MakePara(line, line.StartsWith("- ") ? "ListParagraph" : "Normal"));
        main.Document.Save();
        return new { ok = true, path };
    }

    private async Task<object> ExportSvgAsync(JObject data)
    {
        var title = data.Value<string>("title") ?? "mind-map";
        var svg   = data.Value<string>("svg") ?? "";
        if (string.IsNullOrWhiteSpace(svg)) return new { ok = false, error = "SVG не получен." };
        var path = DesktopPath(title, ".svg");
        await File.WriteAllTextAsync(path, svg, Encoding.UTF8);
        return new { ok = true, path };
    }

    private async Task<object> ExportPngAsync(string title)
    {
        if (Browser.CoreWebView2 == null) return new { ok = false, error = "WebView2 ещё не готов." };
        var path = DesktopPath(title, ".png");
        await using var fs = File.Create(path);
        await Browser.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        return new { ok = true, path };
    }

    // ── Экспорт в Markdown с иерархией ──
    private static Dictionary<string, List<MindNode>> BuildTree(MindMap map)
    {
        var childMap = map.Nodes.ToDictionary(n => n.Id, _ => new List<MindNode>());
        var byId = map.Nodes.ToDictionary(n => n.Id, n => n);

        foreach (var edge in map.Edges)
        {
            if (string.IsNullOrWhiteSpace(edge.SourceId) || string.IsNullOrWhiteSpace(edge.TargetId)) continue;
            if (!byId.TryGetValue(edge.SourceId, out var parent) || !byId.TryGetValue(edge.TargetId, out var child)) continue;
            if (!childMap[parent.Id].Any(x => x.Id == child.Id)) childMap[parent.Id].Add(child);
            if (string.IsNullOrWhiteSpace(child.ParentId)) child.ParentId = parent.Id;
        }

        foreach (var node in map.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.ParentId)) continue;
            if (!byId.ContainsKey(node.ParentId)) continue;
            if (!childMap[node.ParentId].Any(x => x.Id == node.Id)) childMap[node.ParentId].Add(node);
        }

        foreach (var kv in childMap)
            kv.Value.Sort((a, b) => a.Y.CompareTo(b.Y) != 0 ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));

        return childMap;
    }

    private static List<MindNode> ResolveRoots(MindMap map, Dictionary<string, List<MindNode>> childMap)
    {
        var hasParent = new HashSet<string>(map.Nodes.Where(n => !string.IsNullOrWhiteSpace(n.ParentId)).Select(n => n.Id));
        foreach (var edge in map.Edges)
        {
            if (!string.IsNullOrWhiteSpace(edge.TargetId)) hasParent.Add(edge.TargetId);
        }

        var roots = map.Nodes.Where(n => n.IsRoot || !hasParent.Contains(n.Id)).ToList();
        if (roots.Count == 0 && map.Nodes.Count > 0) roots.Add(map.Nodes[0]);
        roots = roots.DistinctBy(n => n.Id).OrderBy(n => n.Y).ThenBy(n => n.X).ToList();
        return roots;
    }

    private object ExportTextOutline(JObject data)
    {
        try
        {
            var title = data.Value<string>("title") ?? "mind-map";
            var map   = data["map"]?.ToObject<MindMap>();
            if (map == null || map.Nodes.Count == 0) return new { ok = false, error = "Карта пуста." };

            var childMap = BuildTree(map);
            var roots = ResolveRoots(map, childMap);
            var lines = new List<string> { title, new string('=', title.Length), "" };
            var visited = new HashSet<string>();

            void AddNode(MindNode node, int depth)
            {
                if (!visited.Add(node.Id)) return;
                var indent = new string(' ', depth * 2);
                var bullet = depth == 0 ? "• " : "- ";
                lines.Add($"{indent}{bullet}{node.Label}");
                if (!string.IsNullOrWhiteSpace(node.Notes))
                    lines.Add($"{indent}  Примечание: {node.Notes.Trim()}");
                foreach (var child in childMap.GetValueOrDefault(node.Id, new List<MindNode>()))
                    AddNode(child, depth + 1);
            }

            foreach (var root in roots) AddNode(root, 0);
            var path = DesktopPath(SafeName(title + "-outline"), ".txt");
            File.WriteAllLines(path, lines, Encoding.UTF8);
            return new { ok = true, path };
        }
        catch (Exception ex) { return new { ok = false, error = ex.Message }; }
    }

    private object ExportMarkdown(JObject data)
    {
        try
        {
            var title = data.Value<string>("title") ?? "mind-map";
            var map   = data["map"]?.ToObject<MindMap>();
            if (map == null || map.Nodes.Count == 0) return new { ok = false, error = "Карта пуста." };

            var childMap = BuildTree(map);
            var roots = ResolveRoots(map, childMap);
            var lines = new List<string> { $"# {title}", "" };
            var visited = new HashSet<string>();

            void AddMd(MindNode node, int depth)
            {
                if (!visited.Add(node.Id)) return;
                if (depth == 0) lines.Add($"## {node.Label}");
                else lines.Add($"{new string(' ', (depth - 1) * 2)}- **{node.Label}**");
                if (!string.IsNullOrWhiteSpace(node.Notes))
                    lines.Add($"{new string(' ', depth * 2)}  _{node.Notes.Trim()}_");
                foreach (var child in childMap.GetValueOrDefault(node.Id, new List<MindNode>()))
                    AddMd(child, depth + 1);
            }

            foreach (var root in roots)
            {
                AddMd(root, 0);
                lines.Add("");
            }

            var path = DesktopPath(SafeName(title), ".md");
            File.WriteAllLines(path, lines, Encoding.UTF8);
            return new { ok = true, path };
        }
        catch (Exception ex) { return new { ok = false, error = ex.Message }; }
    }

    // ── Экспорт всей карты PNG ──
    private object ExportMapPngFull(JObject data)
    {
        try
        {
            var title = data.Value<string>("title") ?? "mind-map";
            var map   = data["map"]?.ToObject<MindMap>();
            if (map == null || map.Nodes.Count == 0)
                return new { ok = false, error = "Нет данных карты для экспорта." };

            var (bmp, _, _) = RenderFullMapBitmap(map);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            var path = DesktopPath(title, ".png");
            using var fs = File.Create(path);
            encoder.Save(fs);
            return new { ok = true, path };
        }
        catch (Exception ex)
        {
            return new { ok = false, error = "Ошибка экспорта PNG: " + ex.Message };
        }
    }

    // ── Экспорт всей карты PDF ──
    private object ExportMapPdfFull(JObject data)
    {
        try
        {
            var title = data.Value<string>("title") ?? "mind-map";
            var map   = data["map"]?.ToObject<MindMap>();
            if (map == null || map.Nodes.Count == 0)
                return new { ok = false, error = "Нет данных карты для экспорта." };

            var (bmp, pixelWidth, pixelHeight) = RenderFullMapBitmap(map);

            var jpegSource = new FormatConvertedBitmap(bmp, PixelFormats.Bgr24, null, 0);
            var jpeg = new JpegBitmapEncoder { QualityLevel = 96 };
            jpeg.Frames.Add(BitmapFrame.Create(jpegSource));
            using var imageStream = new MemoryStream();
            jpeg.Save(imageStream);
            var imageBytes = imageStream.ToArray();

            // PDF: 1pt = 1px при 72dpi; наш рендер 144dpi → делим на 2
            var pageW = Math.Min(14400, Math.Max(900, pixelWidth  * 0.5));
            var pageH = Math.Min(14400, Math.Max(600, pixelHeight * 0.5));
            var path  = DesktopPath(title, ".pdf");
            WriteSingleImagePdf(path, imageBytes, pixelWidth, pixelHeight, pageW, pageH);
            return new { ok = true, path };
        }
        catch (Exception ex)
        {
            return new { ok = false, error = "Ошибка экспорта PDF: " + ex.Message };
        }
    }

    // ── Основной рендерер карты ──────────────────────────────────
    // Рисует ВСЕ узлы карты независимо от их координат.
    // Автоматически масштабирует результат если карта слишком большая.
    private (RenderTargetBitmap Bitmap, int Width, int Height) RenderFullMapBitmap(MindMap map)
    {
        if (!map.Nodes.Any()) throw new InvalidOperationException("Карта пуста");

        const double NODE_W  = 190;   // ширина узла (совпадает с CSS)
        const double NODE_H  = 70;    // высота узла
        const double PADDING = 100;   // отступ по всем сторонам
        const double BASE_DPI = 96;   // базовый DPI для FormattedText

        // 1. Вычисляем ТОЧНЫЕ границы всех узлов
        double minX = map.Nodes.Min(n => n.X);
        double minY = map.Nodes.Min(n => n.Y);
        double maxX = map.Nodes.Max(n => n.X) + NODE_W;
        double maxY = map.Nodes.Max(n => n.Y) + NODE_H;

        // Контент карты в логических пикселях
        double contentW = maxX - minX;
        double contentH = maxY - minY;

        // 2. Ограничение размера битмапа (WPF / GDI лимит ~8000px)
        const double MAX_BITMAP = 7800;
        double logicalW = contentW + PADDING * 2;
        double logicalH = contentH + PADDING * 2;
        double scale = 1.0;
        if (logicalW > MAX_BITMAP || logicalH > MAX_BITMAP)
            scale = Math.Min(MAX_BITMAP / logicalW, MAX_BITMAP / logicalH);

        double renderW = Math.Max(800,  logicalW  * scale);
        double renderH = Math.Max(500,  logicalH  * scale);

        // 3. Смещение: все узлы сдвигаются на (PADDING - minX, PADDING - minY) * scale
        double ox = (PADDING - minX) * scale;
        double oy = (PADDING - minY) * scale;
        double nW = NODE_W * scale;
        double nH = NODE_H * scale;

        // 4. Цвета темы
        var bgColor = _currentTheme switch
        {
            "light" => WpfColor.FromRgb(240, 240, 248),
            "rose"  => WpfColor.FromRgb(254, 240, 245),
            _       => WpfColor.FromRgb(5,   5,   9)
        };
        var dotColor = _currentTheme switch
        {
            "light" => WpfColor.FromRgb(180, 180, 200),
            "rose"  => WpfColor.FromRgb(220, 160, 190),
            _       => WpfColor.FromRgb(30,  30,  46)
        };
        var edgeColor = _currentTheme switch
        {
            "light" => WpfColor.FromRgb(150, 130, 220),
            "rose"  => WpfColor.FromRgb(200, 80,  130),
            _       => WpfColor.FromRgb(124, 92,  252)
        };
        var accentColor = _currentTheme == "rose"
            ? WpfColor.FromRgb(224, 23, 90)
            : WpfColor.FromRgb(124, 92, 252);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // Фон
            dc.DrawRectangle(new SolidColorBrush(bgColor), null,
                new Rect(0, 0, renderW, renderH));

            // Точечная сетка
            double step = 28 * scale;
            step = Math.Max(14, Math.Min(40, step)); // не слишком частая/редкая
            var dotBrush = new SolidColorBrush(dotColor);
            for (double x = step; x < renderW; x += step)
                for (double y = step; y < renderH; y += step)
                    dc.DrawEllipse(dotBrush, null, new Point(x, y), 1.2, 1.2);

            // Рёбра
            double strokeW = Math.Max(1.0, 2.5 * scale);
            var edgePen = new Pen(new SolidColorBrush(edgeColor) { Opacity = 0.8 }, strokeW);
            edgePen.LineJoin = PenLineJoin.Round;

            foreach (var edge in map.Edges)
            {
                var a = map.Nodes.FirstOrDefault(n => n.Id == edge.SourceId);
                var b = map.Nodes.FirstOrDefault(n => n.Id == edge.TargetId);
                if (a == null || b == null) continue;

                // Центры узлов в координатах рендера
                var p1 = new Point(a.X * scale + ox + nW / 2, a.Y * scale + oy + nH / 2);
                var p2 = new Point(b.X * scale + ox + nW / 2, b.Y * scale + oy + nH / 2);
                double dx = Math.Max(40 * scale, Math.Abs(p2.X - p1.X) * 0.45);
                var c1 = new Point(p1.X + (p2.X >= p1.X ? dx : -dx), p1.Y);
                var c2 = new Point(p2.X - (p2.X >= p1.X ? dx : -dx), p2.Y);

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(p1, false, false);
                    ctx.BezierTo(c1, c2, p2, true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, edgePen, geo);

                // Подпись ребра
                if (!string.IsNullOrWhiteSpace(edge.Label))
                {
                    double fs = Math.Max(9, 12 * scale);
                    var lblColor = _currentTheme == "dark"
                        ? WpfColor.FromRgb(200, 180, 255) : WpfColor.FromRgb(90, 60, 180);
                    var ftE = new FormattedText(edge.Label,
                        CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                        new Typeface(new WpfFontFamily("Segoe UI"),
                            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                        fs, new SolidColorBrush(lblColor), BASE_DPI)
                    { TextAlignment = WpfTextAlignment.Center };
                    double mx = (p1.X + p2.X) / 2 - ftE.Width / 2;
                    double my = (p1.Y + p2.Y) / 2 - ftE.Height - 4;
                    var bgRect = new Rect(mx - 4, my - 2, ftE.Width + 8, ftE.Height + 4);
                    dc.DrawRoundedRectangle(new SolidColorBrush(bgColor), null, bgRect, 5, 5);
                    dc.DrawText(ftE, new Point(mx, my));
                }
            }

            // Узлы
            double r18 = Math.Max(8, 18 * scale); // радиус скругления

            foreach (var node in map.Nodes)
            {
                var rect = new Rect(node.X * scale + ox, node.Y * scale + oy, nW, nH);

                // Тень
                var shadowR = new Rect(rect.X + 3 * scale, rect.Y + 4 * scale, rect.Width, rect.Height);
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(WpfColor.FromArgb(50, 0, 0, 0)), null, shadowR, r18, r18);

                // Заливка и обводка
                var fillClr  = ParseColor(node.Color, WpfColors.White);
                var brush    = new SolidColorBrush(fillClr);
                bool isRoot  = node.IsRoot;
                double bw    = isRoot ? Math.Max(2, 3 * scale) : Math.Max(1, 1.5 * scale);
                var borderClr = isRoot
                    ? accentColor
                    : WpfColor.FromArgb(140, 200, 200, 200);
                var borderPen = new Pen(new SolidColorBrush(borderClr), bw);

                var shape = (node.Shape ?? "rounded").ToLowerInvariant();
                switch (shape)
                {
                    case "ellipse":
                        dc.DrawEllipse(brush, borderPen,
                            new Point(rect.X + nW / 2, rect.Y + nH / 2), nW / 2, nH / 2);
                        break;
                    case "diamond":
                    {
                        var g = new StreamGeometry();
                        using (var c = g.Open())
                        {
                            c.BeginFigure(new Point(rect.X + nW / 2, rect.Y),     true, true);
                            c.LineTo(new Point(rect.Right, rect.Y + nH / 2),       true, false);
                            c.LineTo(new Point(rect.X + nW / 2, rect.Bottom),      true, false);
                            c.LineTo(new Point(rect.X, rect.Y + nH / 2),           true, false);
                        }
                        g.Freeze();
                        dc.DrawGeometry(brush, borderPen, g);
                        break;
                    }
                    case "hexagon":
                    {
                        var g = new StreamGeometry();
                        using (var c = g.Open())
                        {
                            c.BeginFigure(new Point(rect.X + nW * .2, rect.Y),    true, true);
                            c.LineTo(new Point(rect.X + nW * .8, rect.Y),          true, false);
                            c.LineTo(new Point(rect.Right, rect.Y + nH / 2),       true, false);
                            c.LineTo(new Point(rect.X + nW * .8, rect.Bottom),     true, false);
                            c.LineTo(new Point(rect.X + nW * .2, rect.Bottom),     true, false);
                            c.LineTo(new Point(rect.X, rect.Y + nH / 2),           true, false);
                        }
                        g.Freeze();
                        dc.DrawGeometry(brush, borderPen, g);
                        break;
                    }
                    default:
                        dc.DrawRoundedRectangle(brush, borderPen, rect, r18, r18);
                        break;
                }

                // Текст — автоконтраст
                double luminance = (fillClr.R * 0.299 + fillClr.G * 0.587 + fillClr.B * 0.114) / 255.0;
                var textClr = luminance > 0.45
                    ? WpfColor.FromRgb(10,  10,  20)
                    : WpfColor.FromRgb(245, 245, 250);
                double fontSize = Math.Max(9, (isRoot ? 14.0 : 12.0) * scale);
                double textPad  = Math.Max(8, 10 * scale);
                var ft = new FormattedText(
                    node.Label ?? "Узел",
                    CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                    new Typeface(new WpfFontFamily("Segoe UI"), FontStyles.Normal,
                        isRoot ? FontWeights.ExtraBold : FontWeights.Bold, FontStretches.Normal),
                    fontSize,
                    new SolidColorBrush(textClr), BASE_DPI)
                {
                    MaxTextWidth  = nW - textPad * 2,
                    TextAlignment = WpfTextAlignment.Center,
                    MaxLineCount  = 4
                };
                double ty = rect.Y + (nH - ft.Height) / 2;
                dc.DrawText(ft, new Point(rect.X + textPad, ty));
            }
        }

        int bmpW = (int)Math.Ceiling(renderW);
        int bmpH = (int)Math.Ceiling(renderH);
        var bmp = new RenderTargetBitmap(bmpW, bmpH, BASE_DPI, BASE_DPI, PixelFormats.Pbgra32);
        bmp.Render(visual);
        return (bmp, bmpW, bmpH);
    }

    private static void WriteSingleImagePdf(string path, byte[] jpgBytes,
        int imageWidth, int imageHeight, double pageW, double pageH)
    {
        using var fs     = File.Create(path);
        var offsets      = new List<long> { 0 };
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        void A(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            fs.Write(bytes, 0, bytes.Length);
        }
        void Obj(int number, string body)
        {
            offsets.Add(fs.Position);
            A($"{number} 0 obj\n{body}\nendobj\n");
        }

        A("%PDF-1.4\n%");
        fs.WriteByte(0xFF); fs.WriteByte(0xFF); fs.WriteByte(0xFF); fs.WriteByte(0xFF);
        A("\n");
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pageW)} {N(pageH)}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>");

        offsets.Add(fs.Position);
        A($"4 0 obj\n<< /Type /XObject /Subtype /Image /Width {imageWidth} /Height {imageHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpgBytes.Length} >>\nstream\n");
        fs.Write(jpgBytes, 0, jpgBytes.Length);
        A("\nendstream\nendobj\n");

        var content = $"q\n{N(pageW)} 0 0 {N(pageH)} 0 0 cm\n/Im0 Do\nQ\n";
        Obj(5, $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");

        var xref = fs.Position;
        A($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++) A($"{offsets[i]:0000000000} 00000 n \n");
        A($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
    }

    private static WpfColor ParseColor(string? value, WpfColor fallback)
    {
        try { return (WpfColor)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(value) ? "#FFFFFF" : value)!; }
        catch { return fallback; }
    }

    private async Task<object> ExportPdfAsync(string title)
    {
        if (Browser.CoreWebView2 == null) return new { ok = false, error = "WebView2 ещё не готов." };
        var path = DesktopPath(title, ".pdf");
        var ok   = await Browser.CoreWebView2.PrintToPdfAsync(path);
        return ok ? new { ok = true, path } : (object)new { ok = false, error = "Не удалось создать PDF." };
    }

    private static Paragraph MakePara(string text, string style)
        => new(new ParagraphProperties(new ParagraphStyleId { Val = style }),
               new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));

    private static List<string> BuildMarkdown(string title, List<MindNode> nodes)
    {
        var lines = new List<string> { "# " + title, "" };
        foreach (var root in nodes.Where(n => n.IsRoot || string.IsNullOrWhiteSpace(n.ParentId)))
            AddNode(lines, nodes, root, 0);
        return lines;
    }
    private static void AddNode(List<string> lines, List<MindNode> all, MindNode node, int level)
    {
        lines.Add(new string(' ', level * 2) + "- " + node.Label +
            (string.IsNullOrWhiteSpace(node.Notes) ? "" : " — " + node.Notes));
        foreach (var child in all.Where(n => n.ParentId == node.Id))
            AddNode(lines, all, child, level + 1);
    }

    private static string ExtractPdf(string path)
    {
        var sb = new StringBuilder();
        using var doc = PdfDocument.Open(path);
        foreach (var page in doc.GetPages()) sb.AppendLine(page.Text);
        return sb.ToString();
    }
    private static string ExtractDocx(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart?.Document.Body?.InnerText ?? "";
    }

    private static string Mime(string ext) => ext switch
    {
        ".pdf"  => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".png"  => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".json" => "application/json",
        ".html" => "text/html",
        ".csv"  => "text/csv",
        _       => "text/plain"
    };

    private static string DesktopPath(string title, string ext)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktop) || !Directory.Exists(desktop))
            desktop = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var exportDir = Path.Combine(desktop, "MindAI_Exports");
        Directory.CreateDirectory(exportDir);
        var baseName = SafeName(title);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "mind-map";
        var path = Path.Combine(exportDir, baseName + ext);
        var i = 1;
        while (File.Exists(path))
            path = Path.Combine(exportDir, $"{baseName}_{i++}{ext}");
        return path;
    }
    private static string SafeName(string title)
        => Regex.Replace(string.IsNullOrWhiteSpace(title) ? "mind-map" : title,
               "[^a-zA-Zа-яА-Я0-9_-]+", "_").Trim('_');
    private static string Esc(string s)
        => System.Net.WebUtility.HtmlEncode(s);


    private object OpenHelp()
    {
        try
        {
            var helpDir  = Path.Combine(AppContext.BaseDirectory, "WebApp", "Help");
            var helpHtml = Path.Combine(helpDir, "index.html");
            var helpPdf  = Path.Combine(helpDir, "MindAI_Справка.pdf");
            var target = File.Exists(helpHtml) ? helpHtml : helpPdf;
            if (!File.Exists(target))
                return new { ok = false, error = "Файл справки не найден. Проверьте папку WebApp\\Help рядом с exe." };

            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
            return new { ok = true, path = target };
        }
        catch (Exception ex)
        {
            return new { ok = false, error = "Не удалось открыть справку: " + ex.Message };
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1 || (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.H))
        {
            e.Handled = true;
            OpenHelp();
        }
    }

    private void Reply(string requestId, object payload)
    {
        var json = JsonConvert.SerializeObject(new { requestId, payload });
        Browser.CoreWebView2?.PostWebMessageAsJson(json);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else DragMove();
    }
    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal : WindowState.Maximized;
}
