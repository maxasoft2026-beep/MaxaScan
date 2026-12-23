using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;

namespace MaxaScan.App;

/// <summary>The window's settings, per user (%LOCALAPPDATA%\MaxaScan\settings.json). The Gemini key is encrypted (DPAPI).</summary>
public sealed class UserSettings
{
    public string? Language { get; set; }
    public int ThresholdPercent { get; set; } = 10;
    public string? GeminiKeyProtected { get; set; }
    public string GeminiModel { get; set; } = GeminiSearch.DefaultModel;
    /// <summary>Which AI answers the search questions: gemini, openai, claude or mistral (Ogi, 18.12.2026: a choice of AI).</summary>
    public string AiProvider { get; set; } = "gemini";
    /// <summary>Keys of the other AIs, encrypted like the Gemini key; and the model chosen for each.</summary>
    public Dictionary<string, string> AiKeysProtected { get; set; } = new();
    public Dictionary<string, string> AiModels { get; set; } = new();
    public bool RunInTray { get; set; } = true;
    public string View { get; set; } = "tiles";
    public string? LastSource { get; set; }
    public string? LastVolume { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }

    private static string File => Path.Combine(AppPaths.UserDir, "window.json");

    public static UserSettings Load()
    {
        var s = JsonStore.LoadOrNew<UserSettings>(File);
        // Google closed the 2.x models to new users (18.12.2026): move the old usual model to the new one.
        if (s.GeminiModel is "gemini-2.5-flash" or "gemini-2.5-flash-lite" or "") s.GeminiModel = GeminiSearch.DefaultModel;
        // 0.1.3–0.1.7 also wrote the key in plain text next to the encrypted one: save once more without it.
        try { if (System.IO.File.ReadAllText(File).Contains("\"GeminiKey\"")) s.Save(); } catch (IOException) { }
        return s;
    }
    public void Save() { try { JsonStore.Save(File, this); } catch (IOException) { } }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MaxaScan/gemini/v1");

    public string? KeyFor(string provider)
    {
        if (provider == "gemini") return GeminiKey;
        if (!AiKeysProtected.TryGetValue(provider, out var p)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    public void SetKey(string provider, string? key)
    {
        if (provider == "gemini") { GeminiKey = key; return; }
        if (string.IsNullOrWhiteSpace(key)) AiKeysProtected.Remove(provider);
        else AiKeysProtected[provider] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }

    public string ModelFor(string provider) =>
        provider == "gemini" ? GeminiModel : AiModels.TryGetValue(provider, out var m) && m.Length > 0 ? m : AiSearch.DefaultModel(provider);

    public void SetModel(string provider, string? model)
    {
        var m = string.IsNullOrWhiteSpace(model) ? AiSearch.DefaultModel(provider) : model.Trim();
        if (provider == "gemini") GeminiModel = m; else AiModels[provider] = m;
    }

    /// <summary>The key in plain text – only in memory, never written to the file (window.json keeps the encrypted one).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? GeminiKey
    {
        get
        {
            if (string.IsNullOrEmpty(GeminiKeyProtected)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(GeminiKeyProtected), Entropy, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { return null; }
        }
        set => GeminiKeyProtected = string.IsNullOrWhiteSpace(value) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), Entropy, DataProtectionScope.CurrentUser));
    }
}

/// <summary>
/// AI search: the question in words goes to Gemini and comes back as search filters. Only the question is sent –
/// never file names, paths or contents; the search itself runs on the index here (rule of 18.12.2026).
/// </summary>
/// <summary>The AIs the search can use (Ogi, 18.12.2026: a choice, as many free ones as possible).
/// Each needs the user's own key (Ollama runs on the computer and needs none); only the question is sent.</summary>
public static class AiSearch
{
    public sealed record Provider(string Id, string Name, bool Free, bool NeedsKey, string Url, string Model, string KeyFrom, string StepsEn, string StepsBg);

    /// <summary>Free ones first. Most speak the same language as OpenAI ("chat/completions").</summary>
    public static readonly Provider[] Providers =
    [
        new("gemini", "Gemini (Google)", true, true, "", GeminiSearch.DefaultModel, "aistudio.google.com",
            "1. Open aistudio.google.com/apikey and sign in with a Google account.\n2. Press „Create API key“ and copy the key.\n3. Paste it below and press Save. Free: enough requests a day for search.",
            "1. Отворете aistudio.google.com/apikey и влезте с Google профил.\n2. Натиснете „Create API key“ и копирайте ключа.\n3. Поставете го отдолу и натиснете „Запази“. Безплатно: достатъчно заявки на ден за търсене."),
        new("groq", "Groq (Llama)", true, true, "https://api.groq.com/openai/v1/chat/completions", "llama-3.3-70b-versatile", "console.groq.com",
            "1. Open console.groq.com and sign in (Google or e-mail).\n2. API Keys → „Create API Key“, copy the key (it is shown once).\n3. Paste it below. Free, very fast.",
            "1. Отворете console.groq.com и влезте (с Google или имейл).\n2. API Keys → „Create API Key“, копирайте ключа (показва се само веднъж).\n3. Поставете го отдолу. Безплатно и много бързо."),
        new("mistral", "Mistral", true, true, "https://api.mistral.ai/v1/chat/completions", "mistral-small-latest", "console.mistral.ai",
            "1. Open console.mistral.ai and sign in.\n2. Choose the free plan „Experiment“ (a phone number is asked once).\n3. API Keys → „Create new key“, copy it and paste it below.",
            "1. Отворете console.mistral.ai и влезте.\n2. Изберете безплатния план „Experiment“ (пита веднъж за телефонен номер).\n3. API Keys → „Create new key“, копирайте го и го поставете отдолу."),
        new("cerebras", "Cerebras (Llama)", true, true, "https://api.cerebras.ai/v1/chat/completions", "llama-3.3-70b", "cloud.cerebras.ai",
            "1. Open cloud.cerebras.ai and sign in.\n2. „API Keys“ → copy the key that is there or make a new one.\n3. Paste it below. Free.",
            "1. Отворете cloud.cerebras.ai и влезте.\n2. „API Keys“ → копирайте наличния ключ или създайте нов.\n3. Поставете го отдолу. Безплатно."),
        new("openrouter", "OpenRouter (free models)", true, true, "https://openrouter.ai/api/v1/chat/completions", "meta-llama/llama-3.3-70b-instruct:free", "openrouter.ai",
            "1. Open openrouter.ai and sign in.\n2. Keys → „Create Key“, copy it and paste it below.\n3. Models ending in „:free“ cost nothing (the usual one here is free).",
            "1. Отворете openrouter.ai и влезте.\n2. Keys → „Create Key“, копирайте го и го поставете отдолу.\n3. Моделите, завършващи на „:free“, са безплатни (обичайният тук е безплатен)."),
        new("github", "GitHub Models", true, true, "https://models.github.ai/inference/chat/completions", "openai/gpt-4.1-mini", "github.com/settings/tokens",
            "1. Sign in to github.com → Settings → Developer settings → Personal access tokens → Fine-grained tokens.\n2. „Generate new token“, under Permissions give „Models: Read“ and nothing else.\n3. Copy the token and paste it below. Free with a GitHub account (limited requests a day).",
            "1. Влезте в github.com → Settings → Developer settings → Personal access tokens → Fine-grained tokens.\n2. „Generate new token“, в Permissions дайте само „Models: Read“.\n3. Копирайте ключа и го поставете отдолу. Безплатно с GitHub профил (ограничен брой заявки на ден)."),
        new("ollama", "Ollama (on this computer)", true, false, "http://localhost:11434/v1/chat/completions", "llama3.2", "ollama.com",
            "1. Install Ollama from ollama.com (a program on this computer).\n2. In a command window run:  ollama pull llama3.2\n3. No key is needed: the question does not leave the computer. Slower on computers without a strong graphics card.",
            "1. Инсталирайте Ollama от ollama.com (програма на този компютър).\n2. В команден прозорец изпълнете:  ollama pull llama3.2\n3. Не е нужен ключ: въпросът не излиза от компютъра. По-бавно на компютри без силна видеокарта."),
        new("openai", "ChatGPT (OpenAI)", false, true, "https://api.openai.com/v1/chat/completions", "gpt-4.1-mini", "platform.openai.com",
            "1. Open platform.openai.com and sign in.\n2. Add credit under Billing (paid per use – a search costs a fraction of a cent).\n3. API keys → „Create new secret key“, copy it and paste it below.",
            "1. Отворете platform.openai.com и влезте.\n2. Заредете сума в Billing (плаща се на заявка – едно търсене струва части от цента).\n3. API keys → „Create new secret key“, копирайте го и го поставете отдолу."),
        new("claude", "Claude (Anthropic)", false, true, "https://api.anthropic.com/v1/messages", "claude-haiku-5-5", "console.anthropic.com",
            "1. Open console.anthropic.com and sign in.\n2. Add credit under Billing (paid per use).\n3. API Keys → „Create Key“, copy it and paste it below.",
            "1. Отворете console.anthropic.com и влезте.\n2. Заредете сума в Billing (плаща се на заявка).\n3. API Keys → „Create Key“, копирайте го и го поставете отдолу."),
    ];

    public static Provider Get(string id) => Providers.FirstOrDefault(p => p.Id == id) ?? Providers[0];
    public static string DefaultModel(string provider) => Get(provider).Model;
    public static string NameOf(string provider) => Get(provider).Name;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<AiReply> ToFilterAsync(string question, string? context, string provider, string? key, string model, CancellationToken ct = default)
    {
        var p = Get(provider);
        if (p.Id == "gemini") return await GeminiSearch.ToFilterAsync(question, context, key ?? "", model, ct);
        var prompt = GeminiSearch.Prompt(question, context);
        if (p.Id == "claude")
        {
            var body = new
            {
                model, max_tokens = 1500, temperature = 0.2,
                messages = new[] { new { role = "user", content = prompt + "\nAnswer with the JSON object only." } },
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, p.Url) { Content = Json(body) };
            req.Headers.Add("x-api-key", key);
            req.Headers.Add("anthropic-version", "2023-06-01");
            using var doc = await SendAsync(req, p, ct);
            return GeminiSearch.FromJson(doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString() ?? "{}");
        }
        // The OpenAI way (OpenAI, Groq, Mistral, Cerebras, OpenRouter, GitHub Models, Ollama). Some models do not
        // take "answer in JSON"; then the request is sent again without it (the answer is read for JSON anyway).
        foreach (var strict in new[] { true, false })
        {
            object body = strict
                ? new { model, temperature = 0.2, response_format = new { type = "json_object" }, messages = new[] { new { role = "user", content = prompt } } }
                : new { model, temperature = 0.2, messages = new[] { new { role = "user", content = prompt + "\nAnswer with the JSON object only." } } };
            using var req = new HttpRequestMessage(HttpMethod.Post, p.Url) { Content = Json(body) };
            if (!string.IsNullOrEmpty(key)) req.Headers.Add("Authorization", "Bearer " + key);
            try
            {
                using var doc = await SendAsync(req, p, ct);
                return GeminiSearch.FromJson(doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "{}");
            }
            catch (BadRequest) when (strict) { }
        }
        throw new InvalidOperationException(p.Name + ": no answer");
    }

    private sealed class BadRequest(string message) : InvalidOperationException(message);

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static async Task<JsonDocument> SendAsync(HttpRequestMessage req, Provider p, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, ct); }
        catch (HttpRequestException) when (p.Id == "ollama") { throw new InvalidOperationException(Loc.T("AiOllamaOff")); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            var shortText = text.Length > 200 ? text[..200] : text;
            if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest) throw new BadRequest($"{p.Name}: 400 {shortText}");
            if ((int)resp.StatusCode is 503 or 429) throw new InvalidOperationException(Loc.F("AiBusy", p.Name));
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"{p.Name}: {(int)resp.StatusCode} {shortText}");
            return JsonDocument.Parse(text);
        }
    }
}

/// <summary>What the AI said: its answer in words, and the search it suggests (if any).</summary>
public sealed record AiReply(SearchFilter Filter, string? Answer, bool Search);

public static class GeminiSearch
{
    /// <summary>The usual model. Google said on 18.12.2026 that 2.5 is closed to new users and pointed to 3.5 flash-lite.</summary>
    public const string DefaultModel = "gemini-3.5-flash-lite";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private sealed class Answer
    {
        public string? Reply { get; set; }
        public bool? Search { get; set; }
        public string? Name { get; set; }
        public List<string>? Extensions { get; set; }
        public double? MinSizeMB { get; set; }
        public double? MaxSizeMB { get; set; }
        public string? ModifiedAfter { get; set; }
        public string? ModifiedBefore { get; set; }
        public string? PathContains { get; set; }
        public string? Owner { get; set; }
        public string? Type { get; set; }
        public string? Kind { get; set; }
        public string? Sort { get; set; }
    }

    public static string Prompt(string question, string? context = null)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var about = context is null ? "" : $"""

            What the disk scan shows about the folder the user is looking at (names, sizes, dates; no file contents):
            {context}

            """;
        return $$"""
            You are an expert on Windows, programs and files, helping a user who looks at their disk with the program MaxaScan.
            Today is {{today}}. The question may be in Bulgarian or English: write "reply" in the language of the question.
            {{about}}
            1) "reply": answer the question in words, like a knowledgeable person would: what this folder or these files are,
               which program or part of Windows makes them, why they are big, and whether they may be deleted and how
               safely (e.g. "Disk Cleanup", the program's own setting) – be concrete and correct; say when you are not sure.
               3–10 sentences, plain text, no markdown. If the question only asks for a list of files, a short sentence is enough.
            2) "search": true if a list of matching files helps the user, else false. Then the filters below
               (all null when "search" is false).
            Answer ONLY with JSON:
            {"reply": text, "search": true or false,
             "name": text the file name contains or a wildcard like "*.pdf" (or null),
             "extensions": ["pdf","mp4"] or null,
             "minSizeMB": number or null, "maxSizeMB": number or null,
             "modifiedAfter": "YYYY-MM-DD" or null, "modifiedBefore": "YYYY-MM-DD" or null,
             "pathContains": text or null, "owner": user name or null,
             "type": one of documents, images, video, audio, archives, installers, databases, system, code, or null,
             "kind": "files", "folders" or null,
             "sort": "size", "date" or "name"}
            If the question names a folder (a path like C:\\Windows\\Temp or a folder name), put it in "pathContains"
            and leave "name" null; "what is in folder X" means all files in it, sorted by size.
            Question: {{question}}
            """;
    }

    /// <summary>The AI's JSON answer: its words and the search filters (the JSON may be wrapped in ``` by some models).</summary>
    public static AiReply FromJson(string json)
    {
        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start >= 0 && end > start) json = json[start..(end + 1)];
        Answer a;
        try { a = JsonSerializer.Deserialize<Answer>(json, JsonStore.Options) ?? new Answer(); }
        catch (JsonException) { return new AiReply(new SearchFilter(), json.Trim(), false); }   // plain words instead of JSON
        return new AiReply(ToFilter(a), string.IsNullOrWhiteSpace(a.Reply) ? null : a.Reply.Trim(), a.Search ?? true);
    }

    public static async Task<AiReply> ToFilterAsync(string question, string? context, string key, string model, CancellationToken ct = default)
    {
        var prompt = Prompt(question, context);
        var body = new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0.2 },
        };
        var busy = false;
        // The chosen model, then the usual ones. A closed model (404) often names its successor: that one is tried next.
        // Busy (503/429/500) or too slow: the next model. At most 20 s a try, so the window never seems to hang.
        var queue = new List<string> { model, DefaultModel, "gemini-flash-lite-latest", "gemini-flash-latest" };
        var tried = new HashSet<string>();
        for (var i = 0; i < queue.Count && tried.Count < 5; i++)
        {
            var m = queue[i];
            if (string.IsNullOrWhiteSpace(m) || !tried.Add(m)) continue;
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{m}:generateContent")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("x-goog-api-key", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(40));
            HttpResponseMessage resp;
            try { resp = await Http.SendAsync(req, cts.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { busy = true; continue; }
            using (resp)
            {
                var text = await resp.Content.ReadAsStringAsync(ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    var next = System.Text.RegularExpressions.Regex.Match(text, @"use models/([A-Za-z0-9.\-]+)");
                    if (next.Success) queue.Insert(i + 1, next.Groups[1].Value);
                    continue;
                }
                if ((int)resp.StatusCode is 503 or 429 or 500) { busy = true; continue; }
                if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Gemini: {(int)resp.StatusCode} {Short(text)}");
                using var doc = JsonDocument.Parse(text);
                // The answer may come in several parts, some of them the model's own thinking: take the text ones.
                var parts = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
                var json = string.Concat(parts.EnumerateArray()
                    .Where(x => !(x.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                    .Select(x => x.TryGetProperty("text", out var t) ? t.GetString() : ""));
                return FromJson(json.Length > 0 ? json : "{}");
            }
        }
        throw new InvalidOperationException(busy ? Loc.F("AiBusy", "Gemini") : "Gemini: model not found");
    }

    private static string Short(string s) => s.Length > 200 ? s[..200] : s;

    private static SearchFilter ToFilter(Answer a)
    {
        DateTime? D(string? s) => DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var d) ? d : null;
        return new SearchFilter
        {
            Text = string.IsNullOrWhiteSpace(a.Name) ? null : a.Name,
            Extensions = a.Extensions is { Count: > 0 } ? a.Extensions : null,
            MinSize = a.MinSizeMB is { } mn ? (long)(mn * 1024 * 1024) : null,
            MaxSize = a.MaxSizeMB is { } mx ? (long)(mx * 1024 * 1024) : null,
            ModifiedAfter = D(a.ModifiedAfter),
            ModifiedBefore = D(a.ModifiedBefore),
            PathContains = string.IsNullOrWhiteSpace(a.PathContains) ? null : a.PathContains,
            Owner = string.IsNullOrWhiteSpace(a.Owner) ? null : a.Owner,
            Category = a.Type?.ToLowerInvariant() switch
            {
                "documents" => 1, "images" => 2, "video" => 3, "audio" => 4, "archives" => 5,
                "installers" => 6, "databases" => 7, "system" => 8, "code" => 9, _ => null,
            },
            Folders = a.Kind switch { "files" => false, "folders" => true, _ => null },
            Sort = a.Sort,
        };
    }
}
