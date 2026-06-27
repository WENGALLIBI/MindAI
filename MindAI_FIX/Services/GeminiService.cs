using System.Net;
using System.Net.Http;
using System.Text;
using MindAI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MindAI.Services;

public class GeminiService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private static readonly string[] FallbackModels =
    {
        "gemini-2.5-flash-lite",
        "gemini-2.5-flash",
        "gemini-2.0-flash"
    };

    public async Task<AiResult> GenerateMindMapAsync(string apiKey, string model, string inputText)
    {
        var prompt = $$"""
Ты — AI-движок приложения MindAI. На основе текста пользователя создай профессиональную mind-карту для учебного проекта.
Верни СТРОГО JSON без markdown, без ``` и без пояснений.
Формат:
{
  "title": "Короткое название темы",
  "children": [
    {
      "title": "Главный раздел",
      "note": "краткое пояснение 1-2 предложения",
      "children": [
        { "title": "Подраздел", "note": "короткая заметка" }
      ]
    }
  ]
}
Правила:
- русский язык;
- 6-10 главных веток;
- у каждой главной ветки 2-5 подразделов;
- названия короткие, понятные, без длинных предложений;
- структура должна быть логичной для визуальной mind-карты;
- если тема учебная — добавь ветки: цель, основные понятия, алгоритм/этапы, применение, плюсы/минусы, вывод.

Текст пользователя:
{{inputText}}
""";
        var json = await GenerateTextAsync(apiKey, model, prompt, null, 0.28);
        return TreeToMap(JObject.Parse(ExtractJson(json)));
    }


    public async Task<AiResult> GenerateMindMapFromFileAsync(string apiKey, string model, ImportedAiFile file)
    {
        var prompt = $$"""
Ты — AI-движок MindAI. Проанализируй файл "{{file.FileName}}" и создай по нему mind-карту.
Верни строго JSON без markdown:
{
  "title": "Название темы",
  "children": [{ "title": "Раздел", "note": "краткое пояснение", "children": [{ "title": "Подраздел", "note": "заметка" }] }]
}
Правила: русский язык, 6-10 главных веток, структура должна отражать содержание файла.

Извлечённый текст файла:
{{file.Text}}
""";
        var json = await GenerateTextAsync(apiKey, model, prompt, file.IsBinary ? file : null, 0.28);
        return TreeToMap(JObject.Parse(ExtractJson(json)));
    }

    public async Task<string> GenerateSummaryAsync(string apiKey, string model, ImportedAiFile file)
    {
        var prompt = $$"""
Ты — учебный ассистент MindAI. Сделай готовый красивый документ-конспект на русском языке по файлу "{{file.FileName}}".

Оформи строго в Markdown:
# Название темы
## 1. Краткая суть
## 2. Основные понятия
## 3. Подробный конспект
## 4. Структура для mind-карты
## 5. Практическое применение
## 6. Важные выводы
## 7. Вопросы для повторения
## 8. Мини-тест с ответами

Требования:
- пиши понятно, как для студента;
- не выдумывай факты, которых нет в материале;
- если файл — изображение, опиши, что на нём, и сделай конспект по содержимому;
- добавь структурированные списки и подзаголовки.

Извлечённый текст файла:
{{file.Text}}
""";
        return await GenerateTextAsync(apiKey, model, prompt, file.IsBinary ? file : null, 0.42);
    }

    public async Task<string> GenerateIdeasAsync(string apiKey, string model, string topic)
    {
        var prompt = $$"""
Сгенерируй 12 сильных идей для mind-карты по теме: {{topic}}
Верни ответ в Markdown: короткие пункты, без воды, на русском языке.
""";
        return await GenerateTextAsync(apiKey, model, prompt, null, 0.55);
    }

    public async Task<string> TestAsync(string apiKey, string model)
    {
        var text = await GenerateTextAsync(apiKey, model, "Ответь одной короткой фразой на русском: MindAI работает.", null, 0.1);
        return text.Length > 120 ? text[..120] : text;
    }

    private static async Task<string> GenerateTextAsync(string apiKey, string model, string prompt, ImportedAiFile? inlineFile, double temperature)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Сначала вставьте Gemini API ключ в настройках AI.");

        var orderedModels = BuildModelQueue(model);
        Exception? lastError = null;

        foreach (var m in orderedModels)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    return await SendGeminiRequestAsync(apiKey, m, prompt, inlineFile, temperature);
                }
                catch (Exception ex) when (IsTemporary(ex))
                {
                    lastError = ex;
                    await Task.Delay(TimeSpan.FromSeconds(1.5 * attempt));
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    break;
                }
            }
        }

        throw new InvalidOperationException("AI временно недоступен. Последняя ошибка: " + lastError?.Message);
    }

    private static async Task<string> SendGeminiRequestAsync(string apiKey, string model, string prompt, ImportedAiFile? inlineFile, double temperature)
    {
        var parts = new List<object> { new { text = prompt } };
        if (inlineFile != null && !string.IsNullOrWhiteSpace(inlineFile.Base64))
            parts.Add(new { inline_data = new { mime_type = inlineFile.MimeType, data = inlineFile.Base64 } });

        var body = new
        {
            contents = new[] { new { role = "user", parts = parts.ToArray() } },
            generationConfig = new { temperature, topP = 0.9, maxOutputTokens = 16000 }
        };

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json")
        };
        using var res = await Http.SendAsync(req);
        var response = await res.Content.ReadAsStringAsync();

        if (!res.IsSuccessStatusCode)
        {
            var msg = TryReadErrorMessage(response);
            if (res.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout)
                throw new HttpRequestException($"{(int)res.StatusCode}: {msg}", null, res.StatusCode);
            throw new InvalidOperationException($"Ошибка Gemini API ({(int)res.StatusCode}): {msg}");
        }

        var obj = JObject.Parse(response);
        var text = obj["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.ToString();
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Gemini не вернул текстовый ответ.");
        return text.Trim();
    }

    private static List<string> BuildModelQueue(string model)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(model)) list.Add(model.Trim());
        foreach (var m in FallbackModels) if (!list.Contains(m, StringComparer.OrdinalIgnoreCase)) list.Add(m);
        return list;
    }

    private static bool IsTemporary(Exception ex)
    {
        if (ex is HttpRequestException hre && hre.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout) return true;
        return ex.Message.Contains("503") || ex.Message.Contains("429") || ex.Message.Contains("UNAVAILABLE", StringComparison.OrdinalIgnoreCase);
    }

    private static string TryReadErrorMessage(string response)
    {
        try { return JObject.Parse(response)["error"]?["message"]?.ToString() ?? response; }
        catch { return response; }
    }

    private static string ExtractJson(string text)
    {
        text = text.Trim();
        var firstBrace = text.IndexOf('{');
        var lastBrace = text.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace) return text[firstBrace..(lastBrace + 1)];
        return text;
    }

    private static AiResult TreeToMap(JObject tree)
    {
        var title = tree.Value<string>("title") ?? "AI mind-карта";
        var nodes = new List<MindNode>();
        var edges = new List<MindEdge>();
        var colors = new[] { "#ffffff", "#e5e5e5", "#d4d4d4", "#c4c4c4", "#a3a3a3", "#8a8a8a", "#737373", "#f5f5f5" };
        var root = new MindNode { Label = title, Notes = "Сгенерировано AI", X = 880, Y = 520, IsRoot = true, Color = "#ffffff", Shape = "root" };
        nodes.Add(root);
        var children = tree["children"] as JArray ?? new JArray();
        var count = Math.Max(1, children.Count);
        for (var i = 0; i < children.Count; i++)
        {
            var angle = Math.PI * 2 * i / count;
            AddBranch(children[i] as JObject ?? new JObject(), root, 1, angle, 360, i, nodes, edges, colors);
        }
        return new AiResult(title, nodes, edges);
    }

    private static void AddBranch(JObject item, MindNode parent, int level, double angle, double radius, int colorIndex, List<MindNode> nodes, List<MindEdge> edges, string[] colors)
    {
        var label = item.Value<string>("title") ?? "Раздел";
        var note = item.Value<string>("note") ?? "";
        var node = new MindNode
        {
            Label = label,
            Notes = note,
            X = parent.X + Math.Cos(angle) * radius,
            Y = parent.Y + Math.Sin(angle) * radius,
            Color = colors[colorIndex % colors.Length],
            ParentId = parent.Id,
            Shape = level == 1 ? "rounded" : "pill"
        };
        nodes.Add(node);
        edges.Add(new MindEdge { SourceId = parent.Id, TargetId = node.Id, Color = node.Color });
        var children = item["children"] as JArray ?? new JArray();
        for (var i = 0; i < children.Count; i++)
        {
            var nextAngle = angle + (i - (children.Count - 1) / 2.0) * 0.31;
            AddBranch(children[i] as JObject ?? new JObject(), node, level + 1, nextAngle, Math.Max(140, radius * 0.58), colorIndex + i + level, nodes, edges, colors);
        }
    }
}

public record AiResult(string Title, List<MindNode> Nodes, List<MindEdge> Edges);
