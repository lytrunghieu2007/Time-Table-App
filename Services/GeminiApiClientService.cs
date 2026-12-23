using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TimetableApp.Services
{
    public class GeminiConnectionTestResult
    {
        public bool Success { get; set; }
        public string UsedModel { get; set; } = string.Empty;
        public long LatencyMs { get; set; }
        public string MaskedKey { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>
    /// Dịch vụ kết nối Gemini REST API tập trung cho toàn hệ thống:
    /// - Quản lý nạp/lưu nóng API Key (0ms, không bị trễ FileSystemWatcher).
    /// - Chuỗi model ưu tiên tốc độ cao trên Free Tier (gemini-3.5-flash-lite, gemini-flash-lite-latest, gemini-3.1-flash-lite, gemini-3-flash-preview...).
    /// - Timeout riêng cho từng lần gọi model (CancellationTokenSource) để 1 model quá tải không làm sập toàn bộ chuỗi fallback.
    /// - Tự động ghi nhớ model phản hồi nhanh nhất gần đây.
    /// </summary>
    public class GeminiApiClientService
    {
        public const string DefaultRecommendedModel = "gemini-3.5-flash-lite";

        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IWebHostEnvironment _env;
        private readonly AiUsageGuardService _guard;

        private readonly object _keyLock = new();
        private string? _runtimeApiKey;
        private string? _runtimeModel;
        private string? _lastWorkingModel;
        private DateTime _lastWorkingModelAt = DateTime.MinValue;

        // Các model cũ đã ngừng cung cấp trên Google AI Studio (trả về HTTP 404)
        private static readonly HashSet<string> RetiredModels = new(StringComparer.OrdinalIgnoreCase)
        {
            "gemini-1.5-flash",
            "gemini-1.5-pro",
            "gemini-2.0-flash",
            "gemini-2.0-flash-lite",
            "gemini-2.5-flash",
            "gemini-2.5-flash-lite"
        };

        public GeminiApiClientService(
            IConfiguration config,
            IHttpClientFactory httpClientFactory,
            IWebHostEnvironment env,
            AiUsageGuardService guard)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
            _env = env;
            _guard = guard;
            LoadFromLocalFileOrConfig();
        }

        private string LocalSettingsPath => Path.Combine(_env.ContentRootPath, "appsettings.Local.json");

        private void LoadFromLocalFileOrConfig()
        {
            lock (_keyLock)
            {
                try
                {
                    if (File.Exists(LocalSettingsPath))
                    {
                        var json = File.ReadAllText(LocalSettingsPath);
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("AiSettings", out var ai))
                        {
                            if (ai.TryGetProperty("GeminiApiKey", out var k))
                                _runtimeApiKey = k.GetString()?.Trim();
                            if (ai.TryGetProperty("GeminiModel", out var m))
                                _runtimeModel = m.GetString()?.Trim();
                        }
                    }
                }
                catch
                {
                    // Fallback về IConfiguration bên dưới
                }

                if (string.IsNullOrWhiteSpace(_runtimeApiKey))
                    _runtimeApiKey = _config["AiSettings:GeminiApiKey"]?.Trim();

                if (string.IsNullOrWhiteSpace(_runtimeModel))
                    _runtimeModel = _config["AiSettings:GeminiModel"]?.Trim();
            }
        }

        public string GetActiveApiKey(string? overrideApiKey = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideApiKey))
                return overrideApiKey.Trim();

            lock (_keyLock)
            {
                if (_runtimeApiKey != null)
                    return _runtimeApiKey;
            }

            LoadFromLocalFileOrConfig();
            lock (_keyLock)
            {
                return _runtimeApiKey ?? string.Empty;
            }
        }

        public string GetConfiguredModel()
        {
            lock (_keyLock)
            {
                var m = _runtimeModel ?? _config["AiSettings:GeminiModel"]?.Trim();
                if (string.IsNullOrWhiteSpace(m) || RetiredModels.Contains(m))
                    return DefaultRecommendedModel;
                return m;
            }
        }

        public static string MaskApiKey(string? key)
        {
            var k = (key ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(k)) return string.Empty;
            if (k.Length <= 10) return $"{k[..Math.Min(3, k.Length)]}***";
            return $"{k[..6]}...{k[^4..]}";
        }

        public async Task SaveLocalApiKeyAsync(string? apiKey, string? preferredModel = null)
        {
            var cleanKey = (apiKey ?? string.Empty).Trim();
            var cleanModel = string.IsNullOrWhiteSpace(preferredModel)
                ? GetConfiguredModel()
                : preferredModel.Trim();

            if (RetiredModels.Contains(cleanModel) || string.Equals(cleanModel, "gemini-3.8-flash", StringComparison.OrdinalIgnoreCase))
            {
                cleanModel = DefaultRecommendedModel;
            }

            if (string.IsNullOrEmpty(cleanKey))
            {
                if (File.Exists(LocalSettingsPath))
                {
                    File.Delete(LocalSettingsPath);
                }
                lock (_keyLock)
                {
                    _runtimeApiKey = string.Empty;
                    _lastWorkingModel = null;
                }
            }
            else
            {
                var payload = new
                {
                    AiSettings = new
                    {
                        GeminiApiKey = cleanKey,
                        GeminiModel = cleanModel
                    }
                };
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(LocalSettingsPath, json);

                lock (_keyLock)
                {
                    _runtimeApiKey = cleanKey;
                    _runtimeModel = cleanModel;
                }
            }

            (_config as IConfigurationRoot)?.Reload();
            _guard.InvalidateCacheGeneration();
        }

        private List<string> BuildCandidateModels()
        {
            var list = new List<string>();

            lock (_keyLock)
            {
                if (!string.IsNullOrWhiteSpace(_lastWorkingModel) &&
                    (DateTime.UtcNow - _lastWorkingModelAt) < TimeSpan.FromMinutes(20))
                {
                    list.Add(_lastWorkingModel);
                }
            }

            var configured = GetConfiguredModel();
            // Nếu model cấu hình là gemini-3.8-flash (thường bị 503/timeout cao điểm trên Free Tier),
            // ưu tiên các bản 3.5-flash-lite / flash-lite-latest siêu nhanh trước rồi vẫn giữ 3.8-flash làm dự phòng.
            if (!string.IsNullOrWhiteSpace(configured) &&
                !RetiredModels.Contains(configured) &&
                !string.Equals(configured, "gemini-3.8-flash", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(configured);
            }

            string[] verifiedFastModels =
            {
                "gemini-3.5-flash-lite",
                "gemini-flash-lite-latest",
                "gemini-3.1-flash-lite",
                "gemini-3-flash-preview",
                "gemini-3.5-flash",
                "gemini-3.8-flash"
            };

            foreach (var m in verifiedFastModels)
            {
                if (!list.Contains(m, StringComparer.OrdinalIgnoreCase))
                    list.Add(m);
            }

            return list;
        }

        public async Task<(string UsedModel, string JsonText)> GenerateJsonAsync(
            string apiKey,
            string prompt,
            byte[]? binaryBytes = null,
            string? binaryMime = null,
            int perModelTimeoutSeconds = 22)
        {
            var cleanKey = (apiKey ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(cleanKey))
                throw new InvalidOperationException("Chưa cấu hình Gemini API Key.");

            var parts = new List<object> { new { text = prompt } };
            if (binaryBytes != null && binaryBytes.Length > 0 && !string.IsNullOrWhiteSpace(binaryMime))
            {
                parts.Add(new
                {
                    inline_data = new
                    {
                        mime_type = binaryMime,
                        data = Convert.ToBase64String(binaryBytes)
                    }
                });
            }

            var payload = new
            {
                contents = new[] { new { parts } },
                generationConfig = new
                {
                    temperature = 0.1,
                    responseMimeType = "application/json"
                }
            };

            var jsonPayload = JsonSerializer.Serialize(payload);
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(120); // Tổng thời gian tối đa cho toàn bộ chuỗi fallback

            var candidateModels = BuildCandidateModels();
            var errorSummaries = new List<string>();
            bool discoveredDynamic = false;

            for (int i = 0; i < candidateModels.Count; i++)
            {
                var model = candidateModels[i];
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";

                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(perModelTimeoutSeconds));
                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Headers.Add("x-goog-api-key", cleanKey);
                    req.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                    using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
                    var body = await resp.Content.ReadAsStringAsync();

                    if (resp.IsSuccessStatusCode)
                    {
                        var extracted = ExtractJsonTextFromResponse(body);
                        if (!string.IsNullOrWhiteSpace(extracted))
                        {
                            lock (_keyLock)
                            {
                                _lastWorkingModel = model;
                                _lastWorkingModelAt = DateTime.UtcNow;
                            }
                            return (model, extracted);
                        }
                        errorSummaries.Add($"{model}: phản hồi rỗng");
                    }
                    else
                    {
                        int code = (int)resp.StatusCode;
                        var shortErr = ExtractShortApiError(body, code);
                        errorSummaries.Add($"HTTP {code} ({model}): {shortErr}");

                        // Nếu lỗi xác thực API Key không hợp lệ (400 API_KEY_INVALID / 401 / 403 PERMISSION_DENIED) -> dừng ngay
                        if (code == 401 ||
                            (code == 400 && body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)) ||
                            (code == 403 && body.Contains("API_KEY", StringComparison.OrdinalIgnoreCase)))
                        {
                            throw new InvalidOperationException($"API Key không hợp lệ hoặc đã bị thu hồi (HTTP {code}: {shortErr})");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    errorSummaries.Add($"Quá thời gian {perModelTimeoutSeconds}s ({model})");
                }
                catch (HttpRequestException hex)
                {
                    errorSummaries.Add($"Lỗi kết nối mạng ({model}): {hex.Message}");
                }

                // Nếu đã thử hết danh sách tĩnh mà vẫn chưa thành công -> hỏi động /v1beta/models 1 lần
                if (i == candidateModels.Count - 1 && !discoveredDynamic)
                {
                    discoveredDynamic = true;
                    var dynamicModels = await DiscoverLiveFlashModelsAsync(client, cleanKey);
                    foreach (var dm in dynamicModels)
                    {
                        if (!candidateModels.Contains(dm, StringComparer.OrdinalIgnoreCase))
                        {
                            candidateModels.Add(dm);
                        }
                    }
                }
            }

            var joinedErrors = errorSummaries.Any()
                ? string.Join(" | ", errorSummaries.TakeLast(3))
                : "Không nhận được phản hồi từ máy chủ Google Gemini.";
            throw new InvalidOperationException(joinedErrors);
        }

        public async Task<GeminiConnectionTestResult> TestConnectionAsync(string? overrideApiKey = null)
        {
            var key = GetActiveApiKey(overrideApiKey);
            if (string.IsNullOrWhiteSpace(key))
            {
                return new GeminiConnectionTestResult
                {
                    Success = false,
                    Message = "Chưa có Gemini API Key. Vui lòng dán mã API Key từ Google AI Studio vào ô bên trên rồi thử lại."
                };
            }

            var sw = Stopwatch.StartNew();
            try
            {
                var (usedModel, jsonText) = await GenerateJsonAsync(
                    key,
                    "Trả về đúng 1 JSON object hợp lệ: {\"ok\": true, \"status\": \"ready\"}",
                    perModelTimeoutSeconds: 12);
                sw.Stop();

                return new GeminiConnectionTestResult
                {
                    Success = true,
                    UsedModel = usedModel,
                    LatencyMs = sw.ElapsedMilliseconds,
                    MaskedKey = MaskApiKey(key),
                    Message = $"Kết nối Gemini AI thành công! Model đang hoạt động: {usedModel} ({sw.ElapsedMilliseconds} ms) — Key: {MaskApiKey(key)}."
                };
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new GeminiConnectionTestResult
                {
                    Success = false,
                    LatencyMs = sw.ElapsedMilliseconds,
                    MaskedKey = MaskApiKey(key),
                    Message = $"Kết nối thất bại ({sw.ElapsedMilliseconds} ms): {ex.Message}"
                };
            }
        }

        private static string ExtractJsonTextFromResponse(string responseBody)
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                return string.Empty;
            }

            var firstCand = candidates[0];
            if (!firstCand.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                return string.Empty;
            }

            string? chosenText = null;
            foreach (var part in parts.EnumerateArray())
            {
                // Bỏ qua phần suy luận nội bộ (thought=true) trên các dòng Gemini 3
                if (part.TryGetProperty("thought", out var thoughtProp) && thoughtProp.ValueKind == JsonValueKind.True)
                    continue;

                if (part.TryGetProperty("text", out var textProp))
                {
                    var t = textProp.GetString();
                    if (!string.IsNullOrWhiteSpace(t))
                        chosenText = t;
                }
            }

            if (string.IsNullOrWhiteSpace(chosenText)) return string.Empty;

            var clean = chosenText.Trim();
            if (clean.StartsWith("```"))
            {
                clean = Regex.Replace(clean, @"^```[a-zA-Z]*\s*", "");
                clean = Regex.Replace(clean, @"\s*```$", "");
            }
            return clean.Trim();
        }

        private static string ExtractShortApiError(string errBody, int statusCode)
        {
            if (string.IsNullOrWhiteSpace(errBody)) return $"Mã lỗi {statusCode}";
            try
            {
                using var doc = JsonDocument.Parse(errBody);
                if (doc.RootElement.TryGetProperty("error", out var errObj) &&
                    errObj.TryGetProperty("message", out var msgProp))
                {
                    var msg = msgProp.GetString() ?? errBody;
                    return msg.Length > 160 ? msg[..160] + "..." : msg;
                }
            }
            catch
            {
                // Không phải JSON chuẩn
            }
            return errBody.Length > 160 ? errBody[..160] + "..." : errBody;
        }

        private static async Task<List<string>> DiscoverLiveFlashModelsAsync(HttpClient client, string apiKey)
        {
            var found = new List<string>();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
                req.Headers.Add("x-goog-api-key", apiKey);
                using var resp = await client.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) return found;

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("models", out var arr)) return found;

                foreach (var m in arr.EnumerateArray())
                {
                    var name = m.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    bool supportsGen = false;
                    if (m.TryGetProperty("supportedGenerationMethods", out var methods))
                    {
                        supportsGen = methods.EnumerateArray().Any(x => x.GetString() == "generateContent");
                    }
                    if (!supportsGen) continue;

                    var shortName = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                        ? name[7..]
                        : name;

                    if (RetiredModels.Contains(shortName)) continue;

                    if (shortName.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                        shortName.Contains("flash", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("tts", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("image", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("embedding", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("banana", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("omni", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(shortName);
                    }
                }

                return found
                    .OrderByDescending(m => m.Contains("lite", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
                    .Take(4)
                    .ToList();
            }
            catch
            {
                return found;
            }
        }
    }
}
