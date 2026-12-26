using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Blitztext.Core;

public sealed class OpenAIException(string message) : Exception(message);

/// <summary>Spricht direkt mit OpenAI. Kurze Aussetzer werden wiederholt.</summary>
public sealed class OpenAIClient(HttpMessageHandler? handler = null, TimeSpan[]? retryDelays = null)
{
    // whisper-1 endet am 26.02.2027, gpt-4o-mini am 14.01.2027. Beide sind nur Rückfall.
    public const string TranscribeModel = "gpt-transcribe";
    public const string LegacyTranscribeModel = "whisper-1";
    public const string RewriteModel = "gpt-6-luna";
    public const string LegacyRewriteModel = "gpt-4o-mini";

    private const string BaseUrl = "https://api.openai.com/v1/";
    private readonly TimeSpan[] _delays = retryDelays ?? [TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(1.5)];
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    { Timeout = TimeSpan.FromSeconds(90) };

    public async Task<string> TranscribeAsync(
        string apiKey, byte[] wav, string language, IEnumerable<string> terms, CancellationToken ct = default)
    {
        var variants = TranscriptionVariants(language, terms);
        for (var i = 0; ; i++)
        {
            var fields = variants[i];
            using var response = await SendAsync(apiKey, () =>
            {
                var form = new MultipartFormDataContent();
                foreach (var (name, value) in fields) form.Add(new StringContent(value), $"\"{name}\"");
                var file = new ByteArrayContent(wav);
                file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                form.Add(file, "\"file\"", "\"audio.wav\"");
                return new HttpRequestMessage(HttpMethod.Post, BaseUrl + "audio/transcriptions") { Content = form };
            }, ct);

            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                if (i < variants.Count - 1 && ShouldTryNextVariant(response.StatusCode)) continue;
                throw new OpenAIException(Describe(response.StatusCode, body));
            }
            using var json = JsonDocument.Parse(body);
            return json.RootElement.GetProperty("text").GetString()?.Trim() ?? "";
        }
    }

    public async Task<string> RewriteAsync(string apiKey, string systemPrompt, string text, CancellationToken ct = default)
    {
        using var current = await SendChatAsync(apiKey, RewriteModel, systemPrompt, text, ct);
        var status = current.StatusCode;
        var body = await current.Content.ReadAsStringAsync(ct);
        if (ShouldTryNextVariant(status))
        {
            using var legacy = await SendChatAsync(apiKey, LegacyRewriteModel, systemPrompt, text, ct);
            // Scheitert auch der Rückfall, ist die Meldung zum aktuellen Modell die hilfreichere.
            if (legacy.IsSuccessStatusCode)
            {
                status = legacy.StatusCode;
                body = await legacy.Content.ReadAsStringAsync(ct);
            }
        }
        if (status != HttpStatusCode.OK) throw new OpenAIException(Describe(status, body));

        using var json = JsonDocument.Parse(body);
        var content = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content)) throw new OpenAIException("OpenAI hat keinen Text geliefert.");
        return content.Trim();
    }

    /// <summary>Prüft den Key, ohne Kosten zu verursachen.</summary>
    public async Task CheckKeyAsync(string apiKey, CancellationToken ct = default)
    {
        using var response = await SendAsync(apiKey, () => new HttpRequestMessage(HttpMethod.Get, BaseUrl + "models"), ct);
        // 403: gültiger, aber eingeschränkter Key ohne Recht auf die Modell-Liste.
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Forbidden) return;
        throw new OpenAIException(Describe(response.StatusCode, await response.Content.ReadAsStringAsync(ct)));
    }

    public static List<List<(string Name, string Value)>> TranscriptionVariants(string language, IEnumerable<string> terms)
    {
        // Diese Zeichen lehnt OpenAI in Begriffen ab und verwirft dann die ganze Anfrage.
        var clean = terms
            .Select(t => string.Join(' ', t.Split(['<', '>', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            .Where(t => t.Length > 0).ToList();

        List<(string, string)> plain = [("model", TranscribeModel), ("response_format", "json")];
        List<(string, string)> legacy = [("model", LegacyTranscribeModel), ("response_format", "json")];
        if (!string.IsNullOrWhiteSpace(language))
        {
            plain.Add(("languages[]", language.Trim()));
            legacy.Add(("language", language.Trim()));
        }
        if (clean.Count == 0) return [plain, legacy];
        legacy.Add(("prompt", "Eigennamen und Begriffe: " + string.Join(", ", clean)));
        return [[.. plain, .. clean.Select(t => ("keywords[]", t))], plain, legacy];
    }

    private Task<HttpResponseMessage> SendChatAsync(string apiKey, string model, string system, string text, CancellationToken ct)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new object[]
            {
                new { role = "system", content = system },
                new { role = "user", content = text },
            },
        };
        if (model == RewriteModel) payload["reasoning_effort"] = "none";
        var json = JsonSerializer.Serialize(payload);
        return SendAsync(apiKey, () => new HttpRequestMessage(HttpMethod.Post, BaseUrl + "chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(string apiKey, Func<HttpRequestMessage> create, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = create();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                var response = await _http.SendAsync(request, ct);
                if (attempt >= _delays.Length || !await IsTransientAsync(response, ct)) return response;
                response.Dispose();
            }
            catch (HttpRequestException) when (attempt < _delays.Length) { }
            catch (HttpRequestException)
            {
                throw new OpenAIException("Keine Verbindung zu OpenAI. Bitte Internet prüfen.");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new OpenAIException("OpenAI hat zu lange nicht geantwortet.");
            }
            await Task.Delay(_delays[attempt], ct);
        }
    }

    private static async Task<bool> IsTransientAsync(HttpResponseMessage response, CancellationToken ct) =>
        (int)response.StatusCode switch
        {
            408 or 500 or 502 or 503 or 504 => true,
            // Leeres Guthaben wird durch Warten nicht besser.
            429 => !(await response.Content.ReadAsStringAsync(ct)).Contains("insufficient_quota"),
            _ => false,
        };

    private static bool ShouldTryNextVariant(HttpStatusCode status) =>
        status is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound;

    private static string Describe(HttpStatusCode status, string body)
    {
        if (status == HttpStatusCode.Unauthorized) return "OpenAI lehnt den API-Key ab. Bitte in den Einstellungen prüfen.";
        if (body.Contains("insufficient_quota")) return "Das Guthaben bei OpenAI ist aufgebraucht.";
        try
        {
            using var json = JsonDocument.Parse(body);
            var message = json.RootElement.GetProperty("error").GetProperty("message").GetString();
            if (!string.IsNullOrWhiteSpace(message)) return $"OpenAI-Fehler: {message}";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return $"OpenAI-Fehler (Status {(int)status}).";
    }
}
