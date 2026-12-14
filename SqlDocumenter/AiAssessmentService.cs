using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace SqlDocumenter;

/// <summary>
/// Calls an OpenAI-compatible chat completion endpoint (OpenAI, Ollama, LM Studio, etc.)
/// to assess stored procedures and functions.
/// </summary>
public sealed class AiAssessmentService
{
    private readonly string _endpoint;
    private readonly string _model;
    private readonly string? _apiKey;
    private readonly HttpClient _http;

    public string ModelName => _model;

    public AiAssessmentService(IConfiguration config)
    {
        var section = config.GetSection("AiAssessment");
        _endpoint = section["Endpoint"]?.TrimEnd('/') ?? throw new InvalidOperationException("AiAssessment:Endpoint not configured");
        _model = section["Model"] ?? "gpt-4o-mini";
        _apiKey = section["ApiKey"];

        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
    }

    public AiAssessmentService(string endpoint, string model, string? apiKey = null)
    {
        _endpoint = endpoint.TrimEnd('/');
        _model = model;
        _apiKey = apiKey;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_apiKey}");
    }

    public async Task<string> AssessAsync(string prompt)
    {
        var requestBody = new
        {
            model = _model,
            messages = new[]
            {
                new { role = "system", content = "You are a senior SQL Server database architect. Provide concise, actionable assessments." },
                new { role = "user", content = prompt }
            },
            temperature = 0.3,
            max_tokens = 1024
        };

        var json = JsonSerializer.Serialize(requestBody);

        // Build chat completions URL, avoiding double /v1 if endpoint already includes it.
        var baseUrl = _endpoint.TrimEnd('/');
        var url = baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? $"{baseUrl}/chat/completions"
            : $"{baseUrl}/v1/chat/completions";
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await _http.PostAsync(url, content);

        if (!response.IsSuccessStatusCode && !url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            // Fallback: try without /v1 prefix (e.g., some Ollama setups)
            url = $"{baseUrl}/chat/completions";
            response.Dispose();
            using var retryContent = new StringContent(json, Encoding.UTF8, "application/json");
            response = await _http.PostAsync(url, retryContent);
        }

        response.EnsureSuccessStatusCode();
        var responseBody = await response.Content.ReadAsStringAsync();

        // Parse OpenAI-compatible response format
        using var doc = JsonDocument.Parse(responseBody);
        if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
        {
            var message = choices[0].GetProperty("message");
            return message.GetProperty("content").GetString() ?? "(empty response)";
        }

        // Fallback: try "response" field (some implementations)
        if (doc.RootElement.TryGetProperty("response", out var resp))
            return resp.GetString() ?? responseBody;

        return responseBody;
    }
}