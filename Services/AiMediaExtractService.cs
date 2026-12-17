using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TimetableApp.Services
{
    public class ExtractedMakeupSession
    {
        public List<string> Classes { get; set; } = new();
        public int? SubjectId { get; set; }
        public string SubjectName { get; set; } = string.Empty;
        public bool SubjectNotAssignedWarning { get; set; }
        public string TargetDate { get; set; } = string.Empty; // yyyy-MM-dd
        public int StartPeriod { get; set; } = 1;
        public int EndPeriod { get; set; } = 4;
        public int? RoomId { get; set; }
        public string RoomName { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
    }

    public class AiMakeupExtractResult
    {
        public bool Success { get; set; }
        public bool UsedAi { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public List<ExtractedMakeupSession> Sessions { get; set; } = new();
    }

    public class AiActivityExtractResult
    {
        public bool Success { get; set; }
        public bool UsedAi { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public string ActivityType { get; set; } = "Sinh hoạt lớp";
        public string Title { get; set; } = string.Empty;
        public string TargetDate { get; set; } = string.Empty; // yyyy-MM-dd
        public int StartPeriod { get; set; } = 4;
        public int EndPeriod { get; set; } = 5;
        public int? RoomId { get; set; }
        public string? CustomLocation { get; set; }
        public string ParticipantScope { get; set; } = "All"; // All | Selected
        public string? ParticipantNote { get; set; }
        public string? Description { get; set; }
    }

    public class AiPersonalEventExtractResult
    {
        public bool Success { get; set; }
        public bool UsedAi { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? Location { get; set; }
        public string TargetDate { get; set; } = string.Empty; // yyyy-MM-dd
        public int StartPeriod { get; set; } = 11;
        public int EndPeriod { get; set; } = 13;
        public string? Note { get; set; }
    }

    public class AiMediaExtractService
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;

        public AiMediaExtractService(IConfiguration config, IHttpClientFactory httpClientFactory)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
        }

        public bool HasConfiguredApiKey => !string.IsNullOrWhiteSpace(_config["AiSettings:GeminiApiKey"]);

        // =================== 1. BÓC TÁCH ĐƠN / ẢNH / TIN NHẮN DẠY BÙ ===================
        public async Task<AiMakeupExtractResult> ExtractMakeupSessionsAsync(
            byte[]? fileBytes,
            string? fileName,
            string? mimeType,
            string? rawText,
            List<string> knownClasses,
            List<(int Id, string Code, string Name)> teacherSubjects,
            List<(int Id, string Name)> knownRooms,
            List<(int Num, string Name, string? TimeRange)> periods)
        {
            var (binaryBytes, binaryMime, extractedText) = PrepareInput(fileBytes, fileName, mimeType, rawText);
            if (binaryBytes == null && string.IsNullOrWhiteSpace(extractedText))
            {
                return new AiMakeupExtractResult { ErrorMessage = "Vui lòng chọn ảnh / file PDF / Word hoặc dán nội dung tin nhắn!" };
            }

            var apiKey = _config["AiSettings:GeminiApiKey"]?.Trim();
            string? aiError = null;

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                try
                {
                    var periodDesc = string.Join(", ", periods.Select(p => $"Tiết {p.Num} ({p.TimeRange})"));
                    var classDesc = knownClasses.Any() ? string.Join(", ", knownClasses) : "(chưa có)";
                    var subjDesc = teacherSubjects.Any()
                        ? string.Join(", ", teacherSubjects.Select(s => $"{s.Name} ({s.Code})"))
                        : "(chưa phân công)";
                    var roomDesc = knownRooms.Any() ? string.Join(", ", knownRooms.Select(r => r.Name)) : "(chưa có)";

                    var prompt = $@"Bạn là trợ lý AI trích xuất lịch ĐĂNG KÝ DẠY BÙ từ ảnh chụp tin nhắn, file PDF hoặc văn bản 'Đơn xin đổi lịch dạy' của giảng viên đại học.
Ngày hiện tại của hệ thống: {DateTime.Today:yyyy-MM-dd} ({DateTime.Today.DayOfWeek}).
DANH MỤC CỦA TRƯỜNG:
- Danh sách Lớp chuẩn: {classDesc}
- Các Môn học giảng viên này phụ trách: {subjDesc}
- Danh sách Phòng học: {roomDesc}
- Khung tiết học: {periodDesc}

QUY TẮC BẮT BUỘC:
1. Nếu tài liệu là 'Đơn xin đổi lịch dạy' có 2 phần ('Lịch xin nghỉ' và 'Lịch đăng ký dạy bù'), CHỈ trích xuất các buổi trong phần 'Lịch đăng ký dạy bù' (KHÔNG lấy các buổi xin nghỉ), và lấy phần 'Lý do xin nghỉ' đưa vào trường Reason.
2. Nếu 1 buổi dạy bù cho nhiều lớp ghép (VD: 'CNTTQT K24B and KNU', 'KTPM K24A + CNTT K24B'), hãy tách thành mảng Classes khớp đúng tên Lớp chuẩn của trường (VD: [""CNTT.QT K24B"", ""KTPM.KNU K24A""]).
3. Tự động sửa lỗi gõ ngày tháng (VD: '01/12/026' -> '2026-12-01'; 'thứ 5 tuần này' / 'ngày mai' -> tính chính xác yyyy-MM-dd dựa trên ngày hiện tại).
4. StartPeriod và EndPeriod là số nguyên 1..15 (VD: '2-5' -> StartPeriod=2, EndPeriod=5; nếu chỉ có giờ như '13h00-16h40' hãy ánh xạ theo Khung tiết học ở trên).
5. Trả về DUY NHẤT mảng JSON hợp lệ gồm các object với trường: Classes (mảng string), SubjectName (string), TargetDate (yyyy-MM-dd), StartPeriod (int), EndPeriod (int), RoomName (string), Reason (string).";

                    var (usedModel, jsonText) = await CallGeminiMultimodalAsync(apiKey, prompt, extractedText, binaryBytes, binaryMime);
                    var rawItems = DeserializeList<AiRawMakeupDto>(jsonText);
                    if (rawItems.Any())
                    {
                        var mapped = rawItems.Select(x => MapMakeupSession(x, knownClasses, teacherSubjects, knownRooms)).ToList();
                        return new AiMakeupExtractResult
                        {
                            Success = true,
                            UsedAi = true,
                            Message = $"✨ AI Gemini ({usedModel}) đã đọc và nhận diện {mapped.Count} buổi dạy bù.",
                            Sessions = mapped
                        };
                    }
                }
                catch (Exception ex)
                {
                    aiError = ex.Message;
                }
            }

            // Dự phòng đọc nội bộ nếu có văn bản (dán text hoặc file .docx)
            if (!string.IsNullOrWhiteSpace(extractedText))
            {
                var localSessions = ExtractMakeupLocally(extractedText, knownClasses, teacherSubjects, knownRooms, periods);
                if (localSessions.Any())
                {
                    return new AiMakeupExtractResult
                    {
                        Success = true,
                        UsedAi = false,
                        Message = aiError != null
                            ? $"⚠️ Gemini tạm bận ({aiError}), bộ đọc nội bộ đã nhận diện {localSessions.Count} buổi dạy bù từ văn bản/Word."
                            : $"✅ Bộ đọc nội bộ đã nhận diện {localSessions.Count} buổi dạy bù từ nội dung văn bản/Word.",
                        Sessions = localSessions
                    };
                }
            }

            if (binaryBytes != null && string.IsNullOrWhiteSpace(apiKey))
            {
                return new AiMakeupExtractResult
                {
                    ErrorMessage = "Để đọc trực tiếp file Ảnh hoặc PDF, Admin cần lưu Gemini API Key tại mục AI Import Excel (hoặc bạn có thể dán nội dung tin nhắn / dùng file Word .docx để đọc ngay không cần API Key)."
                };
            }

            return new AiMakeupExtractResult
            {
                ErrorMessage = aiError != null
                    ? $"Không thể đọc bằng Gemini AI ({aiError}) và không trích xuất được buổi dạy bù từ văn bản."
                    : "Không nhận diện được thông tin buổi dạy bù rõ ràng. Bạn vui lòng kiểm tra lại ảnh/file hoặc điền thủ công."
            };
        }

        // =================== 2. BÓC TÁCH ẢNH / TIN NHẮN HOẠT ĐỘNG LỚP ===================
        public async Task<AiActivityExtractResult> ExtractClassActivityAsync(
            byte[]? fileBytes,
            string? fileName,
            string? mimeType,
            string? rawText,
            string classCode,
            List<(int Id, string Name)> knownRooms,
            List<(int Num, string Name, string? TimeRange)> periods)
        {
            var (binaryBytes, binaryMime, extractedText) = PrepareInput(fileBytes, fileName, mimeType, rawText);
            if (binaryBytes == null && string.IsNullOrWhiteSpace(extractedText))
            {
                return new AiActivityExtractResult { ErrorMessage = "Vui lòng chọn ảnh chụp tin nhắn / file hoặc dán nội dung thông báo!" };
            }

            var apiKey = _config["AiSettings:GeminiApiKey"]?.Trim();
            string? aiError = null;

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                try
                {
                    var periodDesc = string.Join(", ", periods.Select(p => $"Tiết {p.Num} ({p.TimeRange})"));
                    var roomDesc = knownRooms.Any() ? string.Join(", ", knownRooms.Select(r => r.Name)) : "(chưa có)";

                    var prompt = $@"Bạn là trợ lý AI trích xuất thông tin HOẠT ĐỘNG LỚP / HOẠT ĐỘNG ĐOÀN - TRƯỜNG từ ảnh chụp tin nhắn (Zalo, Messenger...) hoặc văn bản thông báo.
Ngày hiện tại của hệ thống: {DateTime.Today:yyyy-MM-dd} ({DateTime.Today.DayOfWeek}).
Lớp hiện tại: {classCode}.
Danh sách Phòng học trong hệ thống: {roomDesc}.
Khung tiết học: {periodDesc}.

QUY TẮC BẮT BUỘC:
1. ActivityType CHỈ chọn 1 trong 4 giá trị chính xác: 'Sinh hoạt lớp', 'Trao đổi học tập', 'Đại hội chi đoàn', 'Hoạt động CLB / Khác'.
2. Title: tên ngắn gọn rõ ràng của hoạt động (VD: 'Họp triển khai hoạt động tháng 12/2026').
3. TargetDate: yyyy-MM-dd (suy luận từ ngày hiện tại nếu ghi 'hôm nay', 'ngày mai', 'thứ 4 tuần này').
4. StartPeriod và EndPeriod (1..15): nếu tin nhắn ghi giờ (VD '19h00'), hãy ánh xạ sang khung tiết gần nhất trong Khung tiết học ở trên (VD 19h00 -> StartPeriod=12, EndPeriod=13).
5. Location: địa điểm tổ chức (VD: 'C6.402' hoặc 'Hội trường đa năng').
6. ParticipantScope: trả về 'Selected' nếu tin nhắn chỉ đích danh một số thành phần/cá nhân cụ thể (VD: 'Bí thư, Phó bí thư', 'Lớp trưởng', '2 bạn đại diện', 'những bạn có tên sau'); trả về 'All' nếu dành cho toàn bộ sinh viên trong lớp.
7. ParticipantNote: tóm tắt thành phần tham gia (VD: 'Bí thư, Phó bí thư các chi đoàn K23-K25').
8. Description: các ghi chú khác như trang phục, nội dung chuẩn bị (VD: 'Trang phục: Lịch sự').
9. Trả về DUY NHẤT 1 object JSON hợp lệ gồm: ActivityType, Title, TargetDate, StartPeriod, EndPeriod, Location, ParticipantScope, ParticipantNote, Description.";

                    var (usedModel, jsonText) = await CallGeminiMultimodalAsync(apiKey, prompt, extractedText, binaryBytes, binaryMime);
                    var dto = DeserializeObject<AiRawActivityDto>(jsonText);
                    if (dto != null && !string.IsNullOrWhiteSpace(dto.Title))
                    {
                        var res = MapActivityDto(dto, knownRooms);
                        res.Success = true;
                        res.UsedAi = true;
                        res.Message = $"✨ AI Gemini ({usedModel}) đã đọc thông báo hoạt động và tự điền form!";
                        return res;
                    }
                }
                catch (Exception ex)
                {
                    aiError = ex.Message;
                }
            }

            if (!string.IsNullOrWhiteSpace(extractedText))
            {
                var local = ExtractActivityLocally(extractedText, knownRooms, periods);
                local.Success = true;
                local.UsedAi = false;
                local.Message = aiError != null
                    ? $"⚠️ Gemini tạm bận ({aiError}), bộ đọc nội bộ đã tự điền thông tin từ nội dung tin nhắn."
                    : "✅ Bộ đọc nội bộ đã phân tích nội dung tin nhắn và tự điền form!";
                return local;
            }

            if (binaryBytes != null && string.IsNullOrWhiteSpace(apiKey))
            {
                return new AiActivityExtractResult
                {
                    ErrorMessage = "Để AI đọc trực tiếp ảnh chụp màn hình tin nhắn, Admin cần lưu Gemini API Key tại mục AI Import Excel (hoặc bạn có thể copy-paste đoạn tin nhắn vào ô văn bản để đọc ngay!)."
                };
            }

            return new AiActivityExtractResult
            {
                ErrorMessage = aiError != null
                    ? $"Không gọi được Gemini AI ({aiError}). Bạn có thể dán văn bản tin nhắn để dùng bộ đọc nội bộ."
                    : "Không nhận diện được thông tin hoạt động từ ảnh/tin nhắn."
            };
        }

        // =================== 3. BÓC TÁCH ẢNH / TIN NHẮN LỊCH TỰ DO CÁ NHÂN ===================
        public async Task<AiPersonalEventExtractResult> ExtractPersonalEventAsync(
            byte[]? fileBytes,
            string? fileName,
            string? mimeType,
            string? rawText,
            List<(int Num, string Name, string? TimeRange)> periods)
        {
            var (binaryBytes, binaryMime, extractedText) = PrepareInput(fileBytes, fileName, mimeType, rawText);
            if (binaryBytes == null && string.IsNullOrWhiteSpace(extractedText))
            {
                return new AiPersonalEventExtractResult { ErrorMessage = "Vui lòng chọn ảnh / dán ảnh (Ctrl+V) hoặc dán nội dung tin nhắn!" };
            }

            var apiKey = _config["AiSettings:GeminiApiKey"]?.Trim();
            string? aiError = null;

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                try
                {
                    var periodDesc = string.Join(", ", periods.Select(p => $"Tiết {p.Num} ({p.TimeRange})"));
                    var prompt = $@"Bạn là trợ lý AI trích xuất LỊCH CÁ NHÂN / SỰ KIỆN TỰ DO từ ảnh chụp tin nhắn hoặc văn bản.
Ngày hiện tại của hệ thống: {DateTime.Today:yyyy-MM-dd} ({DateTime.Today.DayOfWeek}).
Khung tiết học tham chiếu: {periodDesc}.

Trả về DUY NHẤT 1 object JSON hợp lệ gồm:
- Title: tiêu đề sự kiện/lịch cá nhân ngắn gọn
- Location: địa điểm (VD: 'Hội trường đa năng', 'Thư viện', 'Online', hoặc null nếu không có)
- TargetDate: ngày diễn ra yyyy-MM-dd (suy luận từ ngày hiện tại nếu ghi 'ngày mai', 'thứ 6 này')
- StartPeriod (1..15) và EndPeriod (1..15): quy đổi từ giờ hoặc buổi sang khung tiết tương ứng (VD 19h00 -> 12..13, sáng -> 1..4, chiều -> 6..9)
- Note: ghi chú thêm (trang phục, thành phần, nhắc việc...)";

                    var (usedModel, jsonText) = await CallGeminiMultimodalAsync(apiKey, prompt, extractedText, binaryBytes, binaryMime);
                    var dto = DeserializeObject<AiRawPersonalDto>(jsonText);
                    if (dto != null && !string.IsNullOrWhiteSpace(dto.Title))
                    {
                        int sp = Math.Clamp(dto.StartPeriod > 0 ? dto.StartPeriod : 11, 1, 13);
                        int ep = Math.Clamp(dto.EndPeriod >= sp ? dto.EndPeriod : sp, sp, 13);
                        return new AiPersonalEventExtractResult
                        {
                            Success = true,
                            UsedAi = true,
                            Message = $"✨ AI Gemini ({usedModel}) đã đọc và tự điền lịch cá nhân!",
                            Title = dto.Title.Trim(),
                            Location = string.IsNullOrWhiteSpace(dto.Location) ? null : dto.Location.Trim(),
                            TargetDate = NormalizeDateString(dto.TargetDate) ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
                            StartPeriod = sp,
                            EndPeriod = ep,
                            Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim()
                        };
                    }
                }
                catch (Exception ex)
                {
                    aiError = ex.Message;
                }
            }

            if (!string.IsNullOrWhiteSpace(extractedText))
            {
                var localAct = ExtractActivityLocally(extractedText, new List<(int, string)>(), periods);
                return new AiPersonalEventExtractResult
                {
                    Success = true,
                    UsedAi = false,
                    Message = aiError != null
                        ? $"⚠️ Gemini tạm bận ({aiError}), bộ đọc nội bộ đã tự điền lịch cá nhân từ văn bản."
                        : "✅ Bộ đọc nội bộ đã phân tích tin nhắn và tự điền lịch cá nhân!",
                    Title = localAct.Title,
                    Location = localAct.CustomLocation,
                    TargetDate = localAct.TargetDate,
                    StartPeriod = localAct.StartPeriod,
                    EndPeriod = localAct.EndPeriod,
                    Note = string.Join(" | ", new[] { localAct.ParticipantNote, localAct.Description }.Where(s => !string.IsNullOrWhiteSpace(s)))
                };
            }

            if (binaryBytes != null && string.IsNullOrWhiteSpace(apiKey))
            {
                return new AiPersonalEventExtractResult
                {
                    ErrorMessage = "Để đọc trực tiếp ảnh chụp màn hình, Admin cần lưu Gemini API Key (hoặc bạn dán nội dung chữ của tin nhắn để tự điền ngay không cần API Key!)."
                };
            }

            return new AiPersonalEventExtractResult
            {
                ErrorMessage = aiError != null
                    ? $"Không gọi được Gemini AI ({aiError})."
                    : "Không trích xuất được lịch từ ảnh/tin nhắn."
            };
        }

        // =================== CHUẨN BỊ ĐẦU VÀO (IMAGE / PDF / DOCX / TEXT) ===================
        private static (byte[]? BinaryBytes, string? MimeType, string? TextContent) PrepareInput(
            byte[]? fileBytes,
            string? fileName,
            string? mimeType,
            string? rawText)
        {
            var combinedText = (rawText ?? string.Empty).Trim();

            if (fileBytes == null || fileBytes.Length == 0)
            {
                return (null, null, combinedText);
            }

            var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
            if (ext == ".docx")
            {
                var docxText = ExtractDocxText(fileBytes);
                var merged = string.IsNullOrWhiteSpace(combinedText) ? docxText : $"{combinedText}\n\n{docxText}";
                return (null, null, merged);
            }
            if (ext == ".txt")
            {
                var txt = Encoding.UTF8.GetString(fileBytes).Trim();
                var merged = string.IsNullOrWhiteSpace(combinedText) ? txt : $"{combinedText}\n\n{txt}";
                return (null, null, merged);
            }

            string resolvedMime = !string.IsNullOrWhiteSpace(mimeType) ? mimeType : ext switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => "image/png"
            };

            return (fileBytes, resolvedMime, combinedText);
        }

        // Bóc tách toàn bộ đoạn văn + bảng từ file Word .docx bằng ZipArchive + XDocument (không cần thêm thư viện ngoài)
        public static string ExtractDocxText(byte[] docxBytes)
        {
            var sb = new StringBuilder();
            using var ms = new MemoryStream(docxBytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = zip.GetEntry("word/document.xml");
            if (entry == null) return string.Empty;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            var body = doc.Root?.Element(w + "body");
            if (body == null) return string.Empty;

            foreach (var elem in body.Elements())
            {
                if (elem.Name == w + "p")
                {
                    var line = string.Concat(elem.Descendants(w + "t").Select(t => t.Value)).Trim();
                    if (!string.IsNullOrWhiteSpace(line)) sb.AppendLine(line);
                }
                else if (elem.Name == w + "tbl")
                {
                    foreach (var tr in elem.Elements(w + "tr"))
                    {
                        var cells = tr.Elements(w + "tc")
                            .Select(tc => Regex.Replace(string.Concat(tc.Descendants(w + "t").Select(t => t.Value)), @"\s+", " ").Trim())
                            .ToList();
                        if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                        {
                            sb.AppendLine(string.Join(" | ", cells));
                        }
                    }
                }
            }
            return sb.ToString();
        }

        // =================== GỌI GEMINI MULTIMODAL (IMAGE / PDF / TEXT) ===================
        private async Task<(string UsedModel, string JsonText)> CallGeminiMultimodalAsync(
            string apiKey,
            string prompt,
            string? extraText,
            byte[]? binaryBytes,
            string? binaryMime)
        {
            var parts = new List<object>();
            var fullPrompt = string.IsNullOrWhiteSpace(extraText)
                ? prompt
                : $"{prompt}\n\nNỘI DUNG VĂN BẢN / TÀI LIỆU:\n{extraText}";

            parts.Add(new { text = fullPrompt });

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
                generationConfig = new { responseMimeType = "application/json" }
            };

            var configuredModel = _config["AiSettings:GeminiModel"] ?? "gemini-3.8-flash";
            var candidateModels = new List<string>
            {
                configuredModel,
                "gemini-3.8-flash",
                "gemini-2.5-flash",
                "gemini-2.5-flash-lite",
                "gemini-flash-latest"
            }
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(50);
            var jsonPayload = JsonSerializer.Serialize(payload);

            HttpResponseMessage? response = null;
            string usedModel = configuredModel;
            string lastError = string.Empty;
            bool discoveredDynamic = false;

            for (int i = 0; i < candidateModels.Count; i++)
            {
                var m = candidateModels[i];
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{m}:generateContent";

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    using var reqMsg = new HttpRequestMessage(HttpMethod.Post, url);
                    reqMsg.Headers.Add("x-goog-api-key", apiKey);
                    reqMsg.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                    response = await client.SendAsync(reqMsg);
                    if (response.IsSuccessStatusCode)
                    {
                        usedModel = m;
                        break;
                    }

                    var statusCode = (int)response.StatusCode;
                    var errBody = await response.Content.ReadAsStringAsync();
                    lastError = $"HTTP {statusCode} ({m}): {(errBody.Length > 150 ? errBody.Substring(0, 150) : errBody)}";

                    if (statusCode == 503 && attempt == 0)
                    {
                        await Task.Delay(1200);
                        continue;
                    }
                    break;
                }

                if (response != null && response.IsSuccessStatusCode) break;

                int code = response != null ? (int)response.StatusCode : 0;
                if (code == 401 || code == 403) break;

                if (i == candidateModels.Count - 1 && !discoveredDynamic)
                {
                    discoveredDynamic = true;
                    var live = await DiscoverLiveModelsAsync(client, apiKey);
                    foreach (var lm in live)
                    {
                        if (!candidateModels.Contains(lm, StringComparer.OrdinalIgnoreCase))
                            candidateModels.Add(lm);
                    }
                }
            }

            if (response == null || !response.IsSuccessStatusCode)
                throw new InvalidOperationException(lastError);

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString() ?? string.Empty;

            text = text.Trim();
            if (text.StartsWith("```"))
            {
                text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", "");
                text = Regex.Replace(text, @"\s*```$", "");
            }

            return (usedModel, text.Trim());
        }

        private static async Task<List<string>> DiscoverLiveModelsAsync(HttpClient client, string apiKey)
        {
            var found = new List<string>();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
                req.Headers.Add("x-goog-api-key", apiKey);
                var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return found;

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (!doc.RootElement.TryGetProperty("models", out var arr)) return found;

                foreach (var item in arr.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    bool ok = false;
                    if (item.TryGetProperty("supportedGenerationMethods", out var methods))
                    {
                        foreach (var m in methods.EnumerateArray())
                        {
                            if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                            {
                                ok = true;
                                break;
                            }
                        }
                    }
                    if (!ok) continue;

                    var shortName = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? name.Substring(7) : name;
                    if (shortName.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("embedding", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(shortName);
                    }
                }
                return found.OrderByDescending(m => m.Contains("flash", StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
            }
            catch { return found; }
        }

        // =================== ÁNH XẠ & BỘ ĐỌC NỘI BỘ DỰ PHÒNG ===================
        private static ExtractedMakeupSession MapMakeupSession(
            AiRawMakeupDto raw,
            List<string> knownClasses,
            List<(int Id, string Code, string Name)> teacherSubjects,
            List<(int Id, string Name)> knownRooms)
        {
            var resolvedClasses = ResolveMultipleClasses(raw.Classes ?? new List<string>(), knownClasses);
            var (subjId, subjName, subjWarn) = MatchSubject(raw.SubjectName, teacherSubjects);
            var (roomId, roomName) = MatchRoom(raw.RoomName, knownRooms);
            int sp = Math.Clamp(raw.StartPeriod > 0 ? raw.StartPeriod : 1, 1, 13);
            int ep = Math.Clamp(raw.EndPeriod >= sp ? raw.EndPeriod : sp, sp, 13);

            return new ExtractedMakeupSession
            {
                Classes = resolvedClasses,
                SubjectId = subjId,
                SubjectName = subjName,
                SubjectNotAssignedWarning = subjWarn,
                TargetDate = NormalizeDateString(raw.TargetDate) ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
                StartPeriod = sp,
                EndPeriod = ep,
                RoomId = roomId,
                RoomName = roomName,
                Reason = (raw.Reason ?? string.Empty).Trim()
            };
        }

        private static List<ExtractedMakeupSession> ExtractMakeupLocally(
            string text,
            List<string> knownClasses,
            List<(int Id, string Code, string Name)> teacherSubjects,
            List<(int Id, string Name)> knownRooms,
            List<(int Num, string Name, string? TimeRange)> periods)
        {
            var results = new List<ExtractedMakeupSession>();

            // Lấy lý do xin nghỉ nếu là mẫu "Đơn xin đổi lịch dạy"
            string globalReason = string.Empty;
            var reasonMatch = Regex.Match(text, @"Lý do(?: xin nghỉ)?\s*:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (reasonMatch.Success)
            {
                globalReason = reasonMatch.Groups[1].Value.Trim();
            }

            // Nếu văn bản có cả "Lịch xin nghỉ" và "Lịch đăng ký dạy bù", chỉ lấy phần dạy bù!
            string targetSection = text;
            var makeupSectionIdx = text.IndexOf("dạy bù", StringComparison.OrdinalIgnoreCase);
            var leaveSectionIdx = text.IndexOf("xin nghỉ", StringComparison.OrdinalIgnoreCase);
            if (makeupSectionIdx > 0 && leaveSectionIdx >= 0 && makeupSectionIdx > leaveSectionIdx)
            {
                targetSection = text.Substring(makeupSectionIdx);
            }

            // Kiểm tra từng dòng có chứa ngày tháng (VD dòng bảng Word/text hoặc tin nhắn)
            var lines = targetSection.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.Length < 8) continue;

                var dateStr = ExtractDateFromText(line);
                if (dateStr == null) continue;

                var (sp, ep) = ExtractPeriodOrTimeRange(line, periods);
                var matchedClasses = ExtractClassesFromText(line, knownClasses);
                var (roomId, roomName) = MatchRoomInText(line, knownRooms);
                var (subjId, subjName, subjWarn) = MatchSubjectInText(line, teacherSubjects);

                if (matchedClasses.Any() || roomId.HasValue || subjId.HasValue)
                {
                    results.Add(new ExtractedMakeupSession
                    {
                        Classes = matchedClasses,
                        SubjectId = subjId,
                        SubjectName = subjName,
                        SubjectNotAssignedWarning = subjWarn,
                        TargetDate = dateStr,
                        StartPeriod = sp,
                        EndPeriod = ep,
                        RoomId = roomId,
                        RoomName = roomName,
                        Reason = globalReason
                    });
                }
            }

            // Nếu là 1 đoạn tin nhắn ngắn trải nhiều dòng (không có bảng), gom toàn bộ văn bản thành 1 buổi
            if (!results.Any())
            {
                var dateStr = ExtractDateFromText(targetSection) ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
                var (sp, ep) = ExtractPeriodOrTimeRange(targetSection, periods);
                var matchedClasses = ExtractClassesFromText(targetSection, knownClasses);
                var (roomId, roomName) = MatchRoomInText(targetSection, knownRooms);
                var (subjId, subjName, subjWarn) = MatchSubjectInText(targetSection, teacherSubjects);

                if (matchedClasses.Any() || roomId.HasValue || subjId.HasValue)
                {
                    results.Add(new ExtractedMakeupSession
                    {
                        Classes = matchedClasses,
                        SubjectId = subjId,
                        SubjectName = subjName,
                        SubjectNotAssignedWarning = subjWarn,
                        TargetDate = dateStr,
                        StartPeriod = sp,
                        EndPeriod = ep,
                        RoomId = roomId,
                        RoomName = roomName,
                        Reason = !string.IsNullOrWhiteSpace(globalReason)
                            ? globalReason
                            : (targetSection.Length > 120 ? targetSection.Substring(0, 120) : targetSection)
                    });
                }
            }

            return results;
        }

        private static AiActivityExtractResult MapActivityDto(AiRawActivityDto dto, List<(int Id, string Name)> knownRooms)
        {
            var (roomId, roomName) = MatchRoom(dto.Location, knownRooms);
            int sp = Math.Clamp(dto.StartPeriod > 0 ? dto.StartPeriod : 4, 1, 13);
            int ep = Math.Clamp(dto.EndPeriod >= sp ? dto.EndPeriod : sp, sp, 13);
            var scope = string.Equals(dto.ParticipantScope, "Selected", StringComparison.OrdinalIgnoreCase) ? "Selected" : "All";

            string[] validTypes = { "Sinh hoạt lớp", "Trao đổi học tập", "Đại hội chi đoàn", "Hoạt động CLB / Khác" };
            var actType = validTypes.FirstOrDefault(t => string.Equals(t, dto.ActivityType, StringComparison.OrdinalIgnoreCase))
                ?? "Hoạt động CLB / Khác";

            return new AiActivityExtractResult
            {
                ActivityType = actType,
                Title = (dto.Title ?? string.Empty).Trim(),
                TargetDate = NormalizeDateString(dto.TargetDate) ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
                StartPeriod = sp,
                EndPeriod = ep,
                RoomId = roomId,
                CustomLocation = roomId.HasValue ? null : (string.IsNullOrWhiteSpace(dto.Location) ? null : dto.Location.Trim()),
                ParticipantScope = scope,
                ParticipantNote = string.IsNullOrWhiteSpace(dto.ParticipantNote) ? null : dto.ParticipantNote.Trim(),
                Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim()
            };
        }

        private static AiActivityExtractResult ExtractActivityLocally(
            string text,
            List<(int Id, string Name)> knownRooms,
            List<(int Num, string Name, string? TimeRange)> periods)
        {
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            string title = lines.FirstOrDefault(l =>
                !l.StartsWith("Thành phần", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("Thời gian", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("Địa điểm", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("Trang phục", StringComparison.OrdinalIgnoreCase)) ?? "Hoạt động lớp";
            title = Regex.Replace(title, @"^Thông báo\s*[:\-]?\s*", "", RegexOptions.IgnoreCase).Trim();
            if (title.Length > 100) title = title.Substring(0, 100).Trim();
            if (string.IsNullOrWhiteSpace(title)) title = "Hoạt động ngoài giờ";

            string lower = text.ToLowerInvariant();
            string actType = "Hoạt động CLB / Khác";
            if (lower.Contains("đại hội") || lower.Contains("chi đoàn") || lower.Contains("bí thư")) actType = "Đại hội chi đoàn";
            else if (lower.Contains("sinh hoạt lớp")) actType = "Sinh hoạt lớp";
            else if (lower.Contains("trao đổi") || lower.Contains("học tập") || lower.Contains("ôn thi")) actType = "Trao đổi học tập";

            string? location = null;
            var locMatch = Regex.Match(text, @"(?:Địa điểm|Phòng|Tại)\s*[:\-]?\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (locMatch.Success) location = locMatch.Groups[1].Value.Trim();

            var (roomId, matchedRoomName) = !string.IsNullOrWhiteSpace(location)
                ? MatchRoom(location, knownRooms)
                : MatchRoomInText(text, knownRooms);

            string? participantNote = null;
            var partMatch = Regex.Match(text, @"Thành phần\s*[:\-]?\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (partMatch.Success) participantNote = partMatch.Groups[1].Value.Trim();

            string scope = "All";
            var pCheck = (participantNote ?? text).ToLowerInvariant();
            if (pCheck.Contains("bí thư") || pCheck.Contains("phó bí thư") || pCheck.Contains("lớp trưởng") ||
                pCheck.Contains("ban cán sự") || pCheck.Contains("đại diện") || pCheck.Contains("chỉ ") ||
                Regex.IsMatch(pCheck, @"\b[1-5]\s*(bạn|sinh viên|người)\b"))
            {
                scope = "Selected";
            }

            var descParts = new List<string>();
            var dressMatch = Regex.Match(text, @"Trang phục\s*[:\-]?\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (dressMatch.Success) descParts.Add($"Trang phục: {dressMatch.Groups[1].Value.Trim()}");
            var contentMatch = Regex.Match(text, @"Nội dung\s*[:\-]?\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (contentMatch.Success) descParts.Add(contentMatch.Groups[1].Value.Trim());

            var dateStr = ExtractDateFromText(text) ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
            var (sp, ep) = ExtractPeriodOrTimeRange(text, periods);

            return new AiActivityExtractResult
            {
                ActivityType = actType,
                Title = title,
                TargetDate = dateStr,
                StartPeriod = sp,
                EndPeriod = ep,
                RoomId = roomId,
                CustomLocation = roomId.HasValue ? null : location,
                ParticipantScope = scope,
                ParticipantNote = participantNote,
                Description = descParts.Any() ? string.Join(" • ", descParts) : null
            };
        }

        // =================== HELPER MATCHING ===================
        private static List<string> ResolveMultipleClasses(List<string> rawClasses, List<string> knownClasses)
        {
            var result = new List<string>();
            var emptyAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in rawClasses)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var parts = Regex.Split(raw, @"\s*(?:,|;|\+|\band\b|&|và)\s*", RegexOptions.IgnoreCase)
                    .Select(p => p.Trim())
                    .Where(p => !string.IsNullOrWhiteSpace(p));

                foreach (var p in parts)
                {
                    var matched = ResolveSingleClassToken(p, knownClasses, emptyAliases);
                    if (!result.Contains(matched, StringComparer.OrdinalIgnoreCase))
                        result.Add(matched);
                }
            }
            return result;
        }

        private static string ResolveSingleClassToken(string raw, List<string> knownClasses, Dictionary<string, string> aliases)
        {
            var direct = AiExcelImportService.ResolveCanonicalClassName(raw, knownClasses, aliases);
            if (knownClasses.Contains(direct, StringComparer.OrdinalIgnoreCase)) return direct;

            // Khớp thông minh dạng viết dính: "CNTTQT K24B" -> "CNTT.QT K24B", "KNU" -> "KTPM.KNU K24A"
            var rawCompact = Regex.Replace(raw.ToUpperInvariant(), @"[^A-Z0-9]", "");
            var compactMatch = knownClasses.FirstOrDefault(k =>
                Regex.Replace(k.ToUpperInvariant(), @"[^A-Z0-9]", "") == rawCompact);
            if (compactMatch != null) return compactMatch;

            // Khớp từ khóa đặc trưng duy nhất (VD: "KNU" khớp duy nhất "KTPM.KNU K24A")
            if (rawCompact.Length >= 3)
            {
                var subMatches = knownClasses.Where(k =>
                    Regex.Replace(k.ToUpperInvariant(), @"[^A-Z0-9]", "").Contains(rawCompact)).ToList();
                if (subMatches.Count == 1) return subMatches[0];
            }

            return direct;
        }

        private static List<string> ExtractClassesFromText(string text, List<string> knownClasses)
        {
            var found = new List<string>();
            var upperCompactText = Regex.Replace(text.ToUpperInvariant(), @"[^A-Z0-9\s]", " ");

            foreach (var cls in knownClasses)
            {
                if (text.Contains(cls, StringComparison.OrdinalIgnoreCase))
                {
                    if (!found.Contains(cls, StringComparer.OrdinalIgnoreCase)) found.Add(cls);
                    continue;
                }
                // Khớp biến thể viết liền (VD: "CNTTQT K24B" cho "CNTT.QT K24B", "CNTTQT K23A" cho "CNTT K23A QT")
                var tokens = Regex.Split(cls.ToUpperInvariant(), @"[\s\.\-_]+").Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                if (tokens.Count >= 2 && tokens.All(t => upperCompactText.Contains(t)))
                {
                    if (!found.Contains(cls, StringComparer.OrdinalIgnoreCase)) found.Add(cls);
                }
            }

            // Kiểm tra token đặc trưng ngắn như "KNU" nếu đi sau "and" / "+" / "và"
            if (Regex.IsMatch(text, @"\bKNU\b", RegexOptions.IgnoreCase))
            {
                var knu = knownClasses.FirstOrDefault(c => c.Contains("KNU", StringComparison.OrdinalIgnoreCase));
                if (knu != null && !found.Contains(knu, StringComparer.OrdinalIgnoreCase)) found.Add(knu);
            }

            return found;
        }

        private static (int? Id, string Name, bool Warning) MatchSubject(string? rawName, List<(int Id, string Code, string Name)> teacherSubjects)
        {
            if (!teacherSubjects.Any()) return (null, rawName ?? string.Empty, true);
            if (string.IsNullOrWhiteSpace(rawName))
            {
                if (teacherSubjects.Count == 1) return (teacherSubjects[0].Id, teacherSubjects[0].Name, false);
                return (teacherSubjects[0].Id, teacherSubjects[0].Name, false);
            }

            var norm = rawName.Trim();
            var match = teacherSubjects.FirstOrDefault(s =>
                string.Equals(s.Name, norm, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.Code, norm, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(norm, StringComparison.OrdinalIgnoreCase) ||
                norm.Contains(s.Name, StringComparison.OrdinalIgnoreCase));

            if (match.Id > 0) return (match.Id, match.Name, false);
            return (null, norm, true);
        }

        private static (int? Id, string Name, bool Warning) MatchSubjectInText(string text, List<(int Id, string Code, string Name)> teacherSubjects)
        {
            foreach (var s in teacherSubjects)
            {
                if ((!string.IsNullOrWhiteSpace(s.Name) && text.Contains(s.Name, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(s.Code) && text.Contains(s.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    return (s.Id, s.Name, false);
                }
            }
            if (teacherSubjects.Count == 1) return (teacherSubjects[0].Id, teacherSubjects[0].Name, false);
            return (null, string.Empty, false);
        }

        private static (int? Id, string Name) MatchRoom(string? rawRoom, List<(int Id, string Name)> knownRooms)
        {
            if (string.IsNullOrWhiteSpace(rawRoom)) return (null, string.Empty);
            var norm = Regex.Replace(rawRoom.Trim(), @"^(phòng|phong|p\.?)\s*", "", RegexOptions.IgnoreCase).Trim();
            var exact = knownRooms.FirstOrDefault(r => string.Equals(r.Name.Trim(), norm, StringComparison.OrdinalIgnoreCase));
            if (exact.Id > 0) return (exact.Id, exact.Name);

            var contains = knownRooms.FirstOrDefault(r =>
                r.Name.Contains(norm, StringComparison.OrdinalIgnoreCase) ||
                norm.Contains(r.Name, StringComparison.OrdinalIgnoreCase));
            if (contains.Id > 0) return (contains.Id, contains.Name);

            return (null, rawRoom.Trim());
        }

        private static (int? Id, string Name) MatchRoomInText(string text, List<(int Id, string Name)> knownRooms)
        {
            foreach (var r in knownRooms.OrderByDescending(x => x.Name.Length))
            {
                if (!string.IsNullOrWhiteSpace(r.Name) && text.Contains(r.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return (r.Id, r.Name);
                }
            }
            return (null, string.Empty);
        }

        private static string? ExtractDateFromText(string text)
        {
            // Hỗ trợ cả lỗi gõ năm 3 chữ số trong đơn (VD: 01/12/026 -> 2026-12-01)
            var m = Regex.Match(text, @"\b(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})\b");
            if (m.Success)
            {
                int day = int.Parse(m.Groups[1].Value);
                int month = int.Parse(m.Groups[2].Value);
                int year = int.Parse(m.Groups[3].Value);
                if (year < 100) year += 2000;
                else if (year < 1000) year += 2000; // 026 -> 2026
                if (month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    return new DateTime(year, month, day).ToString("yyyy-MM-dd");
                }
            }

            if (Regex.IsMatch(text, @"\bngày mai\b", RegexOptions.IgnoreCase))
                return DateTime.Today.AddDays(1).ToString("yyyy-MM-dd");
            if (Regex.IsMatch(text, @"\bhôm nay\b", RegexOptions.IgnoreCase))
                return DateTime.Today.ToString("yyyy-MM-dd");

            return null;
        }

        private static string? NormalizeDateString(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();
            if (DateTime.TryParseExact(raw, new[] { "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                if (dt.Year < 1000) dt = new DateTime(dt.Year + 2000, dt.Month, dt.Day);
                return dt.ToString("yyyy-MM-dd");
            }
            return ExtractDateFromText(raw);
        }

        private static (int Start, int End) ExtractPeriodOrTimeRange(string text, List<(int Num, string Name, string? TimeRange)> periods)
        {
            // 1. Dạng "tiết 2-5" hoặc "tiết 6 đến 9" hoặc bảng "| 2-5 |"
            var pm = Regex.Match(text, @"(?:tiết\s*|\|\s*)(\d{1,2})\s*(?:-|–|→|đến|,)\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
            if (pm.Success)
            {
                int s = int.Parse(pm.Groups[1].Value);
                int e = int.Parse(pm.Groups[2].Value);
                if (s >= 1 && s <= 15 && e >= s && e <= 15) return (s, e);
            }

            // 2. Dạng giờ "19h00", "19:00", "13h30" -> ánh xạ theo bảng Periods
            var tm = Regex.Match(text, @"\b(\d{1,2})\s*[hH:]\s*(\d{2})\b");
            if (tm.Success)
            {
                int hour = int.Parse(tm.Groups[1].Value);
                int min = int.Parse(tm.Groups[2].Value);
                int totalMins = hour * 60 + min;

                int matchedPeriod = -1;
                int bestDiff = int.MaxValue;
                foreach (var p in periods)
                {
                    if (string.IsNullOrWhiteSpace(p.TimeRange)) continue;
                    var pMatch = Regex.Match(p.TimeRange, @"(\d{1,2}):(\d{2})");
                    if (!pMatch.Success) continue;
                    int pMins = int.Parse(pMatch.Groups[1].Value) * 60 + int.Parse(pMatch.Groups[2].Value);
                    int diff = Math.Abs(pMins - totalMins);
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        matchedPeriod = p.Num;
                    }
                }
                if (matchedPeriod > 0)
                {
                    int endP = Math.Min(matchedPeriod + 1, matchedPeriod <= 5 ? 5 : (matchedPeriod <= 10 ? 10 : 13));
                    return (matchedPeriod, endP);
                }
            }

            var lower = text.ToLowerInvariant();
            if (lower.Contains("tối")) return (11, 13);
            if (lower.Contains("chiều")) return (6, 9);
            return (1, 4);
        }

        private static List<T> DeserializeList<T>(string json)
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            if (json.TrimStart().StartsWith("["))
                return JsonSerializer.Deserialize<List<T>>(json, opts) ?? new List<T>();
            var single = JsonSerializer.Deserialize<T>(json, opts);
            return single != null ? new List<T> { single } : new List<T>();
        }

        private static T? DeserializeObject<T>(string json) where T : class
        {
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            if (json.TrimStart().StartsWith("["))
            {
                var list = JsonSerializer.Deserialize<List<T>>(json, opts);
                return list?.FirstOrDefault();
            }
            return JsonSerializer.Deserialize<T>(json, opts);
        }

        private class AiRawMakeupDto
        {
            public List<string>? Classes { get; set; }
            public string? SubjectName { get; set; }
            public string? TargetDate { get; set; }
            public int StartPeriod { get; set; }
            public int EndPeriod { get; set; }
            public string? RoomName { get; set; }
            public string? Reason { get; set; }
        }

        private class AiRawActivityDto
        {
            public string? ActivityType { get; set; }
            public string? Title { get; set; }
            public string? TargetDate { get; set; }
            public int StartPeriod { get; set; }
            public int EndPeriod { get; set; }
            public string? Location { get; set; }
            public string? ParticipantScope { get; set; }
            public string? ParticipantNote { get; set; }
            public string? Description { get; set; }
        }

        private class AiRawPersonalDto
        {
            public string? Title { get; set; }
            public string? Location { get; set; }
            public string? TargetDate { get; set; }
            public int StartPeriod { get; set; }
            public int EndPeriod { get; set; }
            public string? Note { get; set; }
        }
    }
}
