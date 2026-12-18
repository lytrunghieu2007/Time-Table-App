using ClosedXML.Excel;
using ExcelDataReader;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TimetableApp.Services
{
    public class ParsedScheduleRow
    {
        public int RowIndex { get; set; }
        public string ClassName { get; set; } = string.Empty;
        public string SubjectCode { get; set; } = string.Empty;
        public string SubjectName { get; set; } = string.Empty;
        public int Credits { get; set; } = 3;
        public string TeacherName { get; set; } = string.Empty;
        public string RoomName { get; set; } = string.Empty;
        public int DayOfWeek { get; set; } = 2;
        public int StartPeriod { get; set; } = 1;
        public int EndPeriod { get; set; } = 4;
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string? Note { get; set; }

        // Ghi chú chuẩn hóa tên lớp nếu phát hiện biến thể (VD: "KTPM K24 KNU → KTPM.KNU K24A")
        public string? NormalizedClassNote { get; set; }

        public bool IsNewClass { get; set; }
        public bool IsNewSubject { get; set; }
        public bool IsNewTeacher { get; set; }
        public bool IsNewRoom { get; set; }

        public string? WarningMessage { get; set; }
        public List<int> ConflictScheduleIds { get; set; } = new();
        public bool HasError { get; set; }
    }

    public class ExcelColumnMap
    {
        public int HeaderRowIndex { get; set; } = 0;
        public int ColClass { get; set; } = -1;
        public int ColSubjectCode { get; set; } = -1;
        public int ColSubject { get; set; } = -1;
        public int ColCredits { get; set; } = -1;
        public int ColTeacher { get; set; } = -1;
        public int ColRoom { get; set; } = -1;
        public int ColDay { get; set; } = -1;
        public int ColPeriod { get; set; } = -1;
        public int ColStartPeriod { get; set; } = -1;
        public int ColEndPeriod { get; set; } = -1;
        public int ColStudyDate { get; set; } = -1;
        public int ColStartDate { get; set; } = -1;
        public int ColEndDate { get; set; } = -1;
        public int ColNote { get; set; } = -1;
    }

    public class ExistingCatalogContext
    {
        public List<string> Classes { get; set; } = new();
        public List<string> Subjects { get; set; } = new();
        public List<string> Teachers { get; set; } = new();
        public List<string> Rooms { get; set; } = new();
        // Quy tắc quy đổi thủ công do Admin nhập (VD: "KTPM K24 KNU=KTPM.KNU K24A")
        public Dictionary<string, string> CustomAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public class AiExcelImportResult
    {
        public bool UsedAiModel { get; set; }
        public string ParserInfo { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public List<List<string>> RawTable { get; set; } = new();
        public List<string> DetectedHeaders { get; set; } = new();
        public ExcelColumnMap ColumnMap { get; set; } = new();
        public List<ParsedScheduleRow> Rows { get; set; } = new();
    }

    public class AiExcelImportService
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly AiUsageGuardService _guard;

        static AiExcelImportService()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public AiExcelImportService(IConfiguration config, IHttpClientFactory httpClientFactory, AiUsageGuardService guard)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
            _guard = guard;
        }

        public static Dictionary<string, string> ParseAliasRules(string? rawRules)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(rawRules)) return dict;

            var lines = rawRules.Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var sepIdx = line.IndexOf('=');
                if (sepIdx <= 0) sepIdx = line.IndexOf("->");
                if (sepIdx <= 0) continue;

                var left = line.Substring(0, sepIdx).Trim();
                var right = line.Substring(sepIdx + (line[sepIdx] == '=' ? 1 : 2)).Trim();
                if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
                {
                    dict[left] = right;
                }
            }
            return dict;
        }

        public byte[] BuildSampleExcel()
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("ThoiKhoaBieu");

            string[] headers = { "Lớp học", "Mã môn", "Môn học", "Số TC", "Giảng viên", "Phòng học", "Thứ", "Tiết học", "Ngày học", "Ghi chú" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cell(1, c + 1).Value = headers[c];
                ws.Cell(1, c + 1).Style.Font.Bold = true;
                ws.Cell(1, c + 1).Style.Fill.BackgroundColor = XLColor.LightSteelBlue;
            }

            ws.Cell(2, 1).Value = "KTPM-K25A";
            ws.Cell(2, 2).Value = "IT301";
            ws.Cell(2, 3).Value = "Lập trình Web với Blazor";
            ws.Cell(2, 4).Value = 3;
            ws.Cell(2, 5).Value = "TS. Nguyễn Văn An";
            ws.Cell(2, 6).Value = "A101";
            ws.Cell(2, 7).Value = "Thứ 2";
            ws.Cell(2, 8).Value = "1,2,3,4";
            ws.Cell(2, 9).Value = "14/12/2026";
            ws.Cell(2, 10).Value = "Lý thuyết";

            ws.Cell(3, 1).Value = "KTPM-K25A + KTPM-K25B";
            ws.Cell(3, 2).Value = "IT302";
            ws.Cell(3, 3).Value = "Cơ sở dữ liệu nâng cao";
            ws.Cell(3, 4).Value = 4;
            ws.Cell(3, 5).Value = "ThS. Trần Thị Bình";
            ws.Cell(3, 6).Value = "Hội trường B2";
            ws.Cell(3, 7).Value = "Thứ 4";
            ws.Cell(3, 8).Value = "6,7,8,9";
            ws.Cell(3, 9).Value = "16/12/2026";
            ws.Cell(3, 10).Value = "Lớp học ghép";

            ws.Cell(4, 1).Value = "KTPM-K25B";
            ws.Cell(4, 2).Value = "ENG201";
            ws.Cell(4, 3).Value = "Tiếng Anh chuyên ngành";
            ws.Cell(4, 4).Value = 2;
            ws.Cell(4, 5).Value = "ThS. Lê Minh Cường";
            ws.Cell(4, 6).Value = "C205";
            ws.Cell(4, 7).Value = "Thứ 6";
            ws.Cell(4, 8).Value = "11,12,13";
            ws.Cell(4, 9).Value = "18/12/2026";
            ws.Cell(4, 10).Value = "Buổi tối";

            ws.Columns().AdjustToContents();

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        public async Task<AiExcelImportResult> ParseExcelAsync(
            byte[] fileBytes,
            string fileName,
            ExistingCatalogContext catalog,
            string? overrideApiKey = null,
            int userId = 0,
            string? userRole = "Admin")
        {
            // Kiểm tra Cache SHA-256 theo file + quy tắc quy đổi lớp (tải lại đúng file cũ -> 0 token!)
            var aliasSig = string.Join(";", catalog.CustomAliases.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"));
            var (cacheKey, shortHash) = _guard.ComputeSha256Key("excel_schedule", fileBytes, null, aliasSig);
            if (_guard.TryGetCached<AiExcelImportResult>(cacheKey, out var cached) && cached != null)
            {
                NormalizeAllRowClasses(cached.Rows, catalog);
                cached.ParserInfo = $"⚡ Trúng Cache SHA-256 ({shortHash}) — 0 token! Đã nạp ngay {cached.Rows.Count} buổi học từ '{fileName}'.";
                return cached;
            }

            List<List<string>> rawTable;
            try
            {
                rawTable = ReadSpreadsheetSafely(fileBytes, fileName);
            }
            catch (Exception ex)
            {
                return new AiExcelImportResult
                {
                    ErrorMessage = $"Không thể đọc file '{fileName}'. Vui lòng kiểm tra file không bị đặt mật khẩu hoặc bị lỗi định dạng. (Chi tiết: {ex.Message})"
                };
            }

            if (rawTable.Count < 2)
            {
                return new AiExcelImportResult
                {
                    ErrorMessage = "File Excel trống hoặc chưa có dòng dữ liệu lịch học nào."
                };
            }

            var autoMap = DetectColumnMap(rawTable);
            var headers = BuildHeaderLabels(rawTable, autoMap.HeaderRowIndex);

            var apiKey = !string.IsNullOrWhiteSpace(overrideApiKey)
                ? overrideApiKey.Trim()
                : _config["AiSettings:GeminiApiKey"]?.Trim();

            string? aiErrorNote = null;
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                var (allowed, quota) = await _guard.TryReserveDailyQuotaAsync(userId, userRole);
                if (!allowed)
                {
                    aiErrorNote = $"Đã hết hạn mức AI hôm nay ({quota.UsedToday}/{quota.DailyLimit} lượt), đã tự chuyển sang bộ đọc nội bộ (0 token).";
                }
                else
                {
                    bool aiOk = false;
                    try
                    {
                        var (usedModel, aiRows) = await ParseWithGeminiAsync(rawTable, catalog, apiKey);
                        if (aiRows.Any())
                        {
                            aiOk = true;
                            NormalizeAllRowClasses(aiRows, catalog);
                            var aiResult = new AiExcelImportResult
                            {
                                UsedAiModel = true,
                                ParserInfo = $"✨ AI Gemini ({usedModel}) đã phân tích {aiRows.Count} buổi học từ '{fileName}' (đã lưu Cache SHA-256: {shortHash}).",
                                RawTable = rawTable,
                                DetectedHeaders = headers,
                                ColumnMap = autoMap,
                                Rows = aiRows
                            };
                            _guard.StoreCached(cacheKey, aiResult);
                            return aiResult;
                        }
                    }
                    catch (Exception ex)
                    {
                        aiErrorNote = $"Không gọi được Gemini API ({ex.Message}), đã tự động chuyển sang bộ đọc nội bộ.";
                    }
                    finally
                    {
                        if (!aiOk) await _guard.RefundDailyQuotaAsync(userId);
                    }
                }
            }

            var parsedRows = ApplyColumnMap(rawTable, autoMap);
            NormalizeAllRowClasses(parsedRows, catalog);
            var localRes = new AiExcelImportResult
            {
                UsedAiModel = false,
                ParserInfo = aiErrorNote ?? $"✅ Bộ đọc thông minh nội bộ (0 token, Cache SHA-256: {shortHash}) đã nhận diện {parsedRows.Count} buổi học từ '{fileName}' và tự chuẩn hóa biến thể tên lớp.",
                RawTable = rawTable,
                DetectedHeaders = headers,
                ColumnMap = autoMap,
                Rows = parsedRows
            };
            if (parsedRows.Any()) _guard.StoreCached(cacheKey, localRes);
            return localRes;
        }

        public AiExcelImportResult ReparseWithCustomMap(List<List<string>> rawTable, ExcelColumnMap customMap, ExistingCatalogContext catalog)
        {
            var headers = BuildHeaderLabels(rawTable, customMap.HeaderRowIndex);
            var rows = ApplyColumnMap(rawTable, customMap);
            NormalizeAllRowClasses(rows, catalog);
            return new AiExcelImportResult
            {
                UsedAiModel = false,
                ParserInfo = $"✅ Đã đọc lại {rows.Count} buổi học theo ánh xạ cột & quy tắc chuẩn hóa lớp bạn chọn.",
                RawTable = rawTable,
                DetectedHeaders = headers,
                ColumnMap = customMap,
                Rows = rows
            };
        }

        // =================== CHUẨN HÓA BIẾN THỂ TÊN LỚP (VD: "KTPM K24 KNU" -> "KTPM.KNU K24A") ===================
        public static void NormalizeAllRowClasses(List<ParsedScheduleRow> rows, ExistingCatalogContext catalog)
        {
            // Gom danh sách tên lớp chuẩn: ưu tiên danh sách lớp đã có trong DB trước, sau đó đến các lớp đầy đủ hơn trong file Excel
            var canonicalPool = new List<string>();
            foreach (var c in catalog.Classes)
            {
                if (!string.IsNullOrWhiteSpace(c) && !canonicalPool.Contains(c.Trim(), StringComparer.OrdinalIgnoreCase))
                    canonicalPool.Add(c.Trim());
            }

            // Thêm các lớp xuất hiện trong file có dạng chi tiết hơn (VD có hậu tố A/B như K24A, K24B) vào pool chuẩn hóa
            foreach (var r in rows)
            {
                foreach (var part in SplitClassTokens(r.ClassName))
                {
                    if (!canonicalPool.Contains(part, StringComparer.OrdinalIgnoreCase) &&
                        Regex.IsMatch(part, @"K\d{2}[A-Z]\b", RegexOptions.IgnoreCase))
                    {
                        canonicalPool.Add(part);
                    }
                }
            }

            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.ClassName)) continue;

                var parts = SplitClassTokens(r.ClassName);
                var normalizedParts = new List<string>();
                var notes = new List<string>();

                foreach (var rawCls in parts)
                {
                    var matched = ResolveCanonicalClassName(rawCls, canonicalPool, catalog.CustomAliases);
                    if (!string.Equals(matched, rawCls, StringComparison.OrdinalIgnoreCase))
                    {
                        notes.Add($"{rawCls} → {matched}");
                    }
                    if (!normalizedParts.Contains(matched, StringComparer.OrdinalIgnoreCase))
                    {
                        normalizedParts.Add(matched);
                    }
                }

                r.ClassName = string.Join(", ", normalizedParts);
                if (notes.Any())
                {
                    r.NormalizedClassNote = string.Join("; ", notes);
                }
            }
        }

        private static List<string> SplitClassTokens(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
            return raw
                .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .ToList();
        }

        private static List<string> TokenizeClassWords(string className)
        {
            return Regex.Split(className.ToUpperInvariant(), @"[\s\.\-_\/]+")
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();
        }

        public static string ResolveCanonicalClassName(string rawCls, List<string> canonicalPool, Dictionary<string, string> customAliases)
        {
            var trimmed = rawCls.Trim();

            // 1. Khớp quy tắc quy đổi thủ công do Admin nhập (VD: "KTPM K24 KNU = KTPM.KNU K24A")
            if (customAliases.TryGetValue(trimmed, out var manualTarget))
            {
                return manualTarget;
            }

            // 2. Khớp chính xác không phân biệt hoa thường
            var exact = canonicalPool.FirstOrDefault(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            var inputTokens = TokenizeClassWords(trimmed);
            if (inputTokens.Count < 2) return trimmed;

            // 3. Khớp chính xác tập từ (bỏ qua dấu chấm/khoảng trắng và thứ tự từ, VD: "CNTT K23A QT" == "CNTT.QT K23A")
            var inputSorted = inputTokens.OrderBy(t => t).ToList();
            var orderMatch = canonicalPool.FirstOrDefault(c =>
            {
                var ct = TokenizeClassWords(c).OrderBy(t => t).ToList();
                return ct.SequenceEqual(inputSorted);
            });
            if (orderMatch != null) return orderMatch;

            // 4. Khớp thông minh theo khóa học thiếu chữ cái phân lớp (VD: "KTPM K24 KNU" khớp duy nhất với "KTPM.KNU K24A")
            var fuzzyMatches = canonicalPool.Where(candidate =>
            {
                var candTokens = TokenizeClassWords(candidate);
                if (candTokens.Count != inputTokens.Count) return false;

                var remaining = new List<string>(candTokens);
                foreach (var tok in inputTokens)
                {
                    // Khớp đúng nguyên từ
                    int exactIdx = remaining.FindIndex(x => x == tok);
                    if (exactIdx >= 0)
                    {
                        remaining.RemoveAt(exactIdx);
                        continue;
                    }

                    // Khớp mã khóa (VD: "K24" khớp với "K24A" hoặc "K24B")
                    if (Regex.IsMatch(tok, @"^K\d{2}$"))
                    {
                        int cohortIdx = remaining.FindIndex(x => Regex.IsMatch(x, $@"^{tok}[A-Z]$"));
                        if (cohortIdx >= 0)
                        {
                            remaining.RemoveAt(cohortIdx);
                            continue;
                        }
                    }

                    return false;
                }
                return remaining.Count == 0;
            }).ToList();

            // Chỉ tự động gộp nếu khớp DUY NHẤT 1 lớp chuẩn (tránh nhầm lẫn nếu có cả K24A lẫn K24B cùng chuyên ngành)
            if (fuzzyMatches.Count == 1)
            {
                return fuzzyMatches[0];
            }

            return trimmed;
        }

        // =================== ĐỌC FILE EXCEL AN TOÀN (.xlsx, .xls, .csv, HTML-xls) ===================
        private static List<List<string>> ReadSpreadsheetSafely(byte[] fileBytes, string fileName)
        {
            var headAscii = Encoding.UTF8.GetString(fileBytes, 0, Math.Min(fileBytes.Length, 512)).TrimStart();
            if (headAscii.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                headAscii.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                headAscii.Contains("<table", StringComparison.OrdinalIgnoreCase))
            {
                var htmlRows = ReadHtmlTable(Encoding.UTF8.GetString(fileBytes));
                if (htmlRows.Any()) return htmlRows;
            }

            using var ms = new MemoryStream(fileBytes);
            bool isCsv = fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

            try
            {
                using var reader = isCsv
                    ? ExcelReaderFactory.CreateCsvReader(ms)
                    : ExcelReaderFactory.CreateReader(ms);

                var rows = new List<List<string>>();
                int rowLimit = 500;
                int maxCols = 0;

                while (reader.Read() && rows.Count < rowLimit)
                {
                    int colCount = Math.Min(reader.FieldCount, 30);
                    if (colCount > maxCols) maxCols = colCount;

                    var rowVals = new List<string>(colCount);
                    bool hasAny = false;
                    for (int c = 0; c < colCount; c++)
                    {
                        var val = reader.GetValue(c);
                        string text = val switch
                        {
                            null => string.Empty,
                            DateTime dt => dt.ToString("yyyy-MM-dd"),
                            double d => d.ToString(CultureInfo.InvariantCulture),
                            _ => val.ToString()?.Trim() ?? string.Empty
                        };
                        text = text.Trim();
                        if (!string.IsNullOrEmpty(text)) hasAny = true;
                        rowVals.Add(text);
                    }
                    if (hasAny) rows.Add(rowVals);
                }

                foreach (var r in rows)
                {
                    while (r.Count < maxCols) r.Add(string.Empty);
                }
                if (rows.Any()) return rows;
            }
            catch
            {
                if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                    throw;
            }

            ms.Position = 0;
            return ReadWithClosedXmlFallback(ms);
        }

        private static List<List<string>> ReadWithClosedXmlFallback(Stream stream)
        {
            var rows = new List<List<string>>();
            using var wb = new XLWorkbook(stream);
            var ws = wb.Worksheets.First();
            var range = ws.RangeUsed();
            if (range == null) return rows;

            int rowCount = Math.Min(range.RowCount(), 500);
            int colCount = Math.Min(range.ColumnCount(), 30);

            for (int r = 1; r <= rowCount; r++)
            {
                var rowVals = new List<string>(colCount);
                bool hasAny = false;
                for (int c = 1; c <= colCount; c++)
                {
                    string text = string.Empty;
                    try
                    {
                        var cell = range.Cell(r, c);
                        if (cell.Value.IsDateTime)
                            text = cell.Value.GetDateTime().ToString("yyyy-MM-dd");
                        else
                            text = cell.HasFormula ? cell.CachedValue.ToString().Trim() : cell.GetFormattedString().Trim();
                    }
                    catch
                    {
                        try { text = range.Cell(r, c).Value.ToString().Trim(); } catch { text = string.Empty; }
                    }
                    if (!string.IsNullOrEmpty(text)) hasAny = true;
                    rowVals.Add(text);
                }
                if (hasAny) rows.Add(rowVals);
            }
            return rows;
        }

        private static List<List<string>> ReadHtmlTable(string html)
        {
            var rows = new List<List<string>>();
            var trMatches = Regex.Matches(html, @"<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            int maxCols = 0;
            foreach (Match tr in trMatches)
            {
                var tdMatches = Regex.Matches(tr.Groups[1].Value, @"<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (tdMatches.Count == 0) continue;
                var row = new List<string>();
                bool hasAny = false;
                foreach (Match td in tdMatches)
                {
                    var plain = Regex.Replace(td.Groups[1].Value, @"<[^>]+>", " ");
                    plain = WebUtility.HtmlDecode(plain);
                    plain = Regex.Replace(plain, @"\s+", " ").Trim();
                    if (!string.IsNullOrEmpty(plain)) hasAny = true;
                    row.Add(plain);
                }
                if (hasAny)
                {
                    if (row.Count > maxCols) maxCols = row.Count;
                    rows.Add(row);
                }
            }
            foreach (var r in rows)
            {
                while (r.Count < maxCols) r.Add(string.Empty);
            }
            return rows;
        }

        private static ExcelColumnMap DetectColumnMap(List<List<string>> rawTable)
        {
            int bestHeaderIdx = 0;
            int bestScore = -1;
            int scanLimit = Math.Min(rawTable.Count, 25);

            string[] headerSignals =
            {
                "lớp", "lop", "class",
                "môn", "mon", "học phần", "hoc phan", "subject",
                "giảng viên", "giang vien", "gv", "teacher", "lecturer",
                "phòng", "phong", "địa điểm", "dia diem", "room",
                "thứ", "thu", "day",
                "tiết", "tiet", "period",
                "ngày học", "ngay hoc", "số tc", "so tc"
            };

            for (int r = 0; r < scanLimit; r++)
            {
                int score = 0;
                foreach (var cell in rawTable[r])
                {
                    var lower = cell.ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(lower) || lower.Length > 45) continue;
                    if (headerSignals.Any(sig => lower.Contains(sig))) score++;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestHeaderIdx = r;
                }
            }

            var headers = rawTable[bestHeaderIdx].Select(h => h.ToLowerInvariant()).ToList();

            int FindCol(params string[] keywords)
            {
                for (int i = 0; i < headers.Count; i++)
                {
                    if (keywords.Any(k => headers[i].Contains(k))) return i;
                }
                return -1;
            }

            int colSubjCode = FindCol("mã môn", "ma mon", "mã hp", "ma hp", "subject code", "mã học phần");
            int colSubj = -1;
            for (int i = 0; i < headers.Count; i++)
            {
                if (i == colSubjCode) continue;
                if (headers[i].Contains("tên lớp học phần") || headers[i].Contains("lớp học phần") ||
                    headers[i].Contains("tên môn") || headers[i].Contains("ten mon") ||
                    headers[i].Contains("môn học") || headers[i].Contains("mon hoc") ||
                    headers[i].Contains("tên học phần") || headers[i].Contains("học phần") ||
                    headers[i].Contains("subject") || headers[i] == "môn")
                {
                    colSubj = i;
                    break;
                }
            }

            int colClass = -1;
            for (int i = 0; i < headers.Count; i++)
            {
                if ((headers[i].Contains("lớp") || headers[i].Contains("lop") || headers[i].Contains("class")) &&
                    !headers[i].Contains("học phần") && !headers[i].Contains("hoc phan"))
                {
                    colClass = i;
                    break;
                }
            }
            if (colClass < 0)
                colClass = FindCol("lớp học phần", "lop hoc phan", "lớp", "class");

            int colStartDate = FindCol("từ ngày", "tu ngay", "start date", "ngày bđ", "bắt đầu");
            int colEndDate = FindCol("đến ngày", "den ngay", "end date", "ngày kt", "kết thúc");
            int colStudyDate = -1;
            for (int i = 0; i < headers.Count; i++)
            {
                if (i == colStartDate || i == colEndDate) continue;
                if (headers[i].Contains("ngày học") || headers[i].Contains("ngay hoc") ||
                    headers[i] == "ngày" || headers[i] == "date")
                {
                    colStudyDate = i;
                    break;
                }
            }

            var map = new ExcelColumnMap
            {
                HeaderRowIndex = bestHeaderIdx,
                ColClass = colClass,
                ColSubjectCode = colSubjCode,
                ColSubject = colSubj,
                ColCredits = FindCol("số tc", "so tc", "tín chỉ", "tin chi", "credits"),
                ColTeacher = FindCol("giảng viên", "giang vien", "gv", "cán bộ", "teacher", "lecturer"),
                ColRoom = FindCol("phòng", "phong", "địa điểm", "dia diem", "room"),
                ColDay = FindCol("thứ", "thu", "day"),
                ColStartPeriod = FindCol("từ tiết", "tu tiet", "tiết bđ", "tiết đầu", "start period"),
                ColEndPeriod = FindCol("đến tiết", "den tiet", "tiết kt", "tiết cuối", "end period"),
                ColPeriod = FindCol("tiết", "tiet", "period", "ca học", "ca"),
                ColStudyDate = colStudyDate,
                ColStartDate = colStartDate,
                ColEndDate = colEndDate,
                ColNote = FindCol("ghi chú", "ghi chu", "note")
            };

            if (map.ColStartPeriod >= 0 && map.ColEndPeriod >= 0)
                map.ColPeriod = -1;

            return map;
        }

        private static List<string> BuildHeaderLabels(List<List<string>> rawTable, int headerRowIdx)
        {
            var labels = new List<string>();
            if (rawTable.Count == 0) return labels;
            int idx = Math.Clamp(headerRowIdx, 0, rawTable.Count - 1);
            var row = rawTable[idx];
            for (int c = 0; c < row.Count; c++)
            {
                string colLetter = GetExcelColumnLetter(c);
                string title = string.IsNullOrWhiteSpace(row[c]) ? "(Trống)" : row[c];
                labels.Add($"Cột {colLetter}: {title}");
            }
            return labels;
        }

        private static string GetExcelColumnLetter(int zeroBasedIndex)
        {
            int dividend = zeroBasedIndex + 1;
            string colName = string.Empty;
            while (dividend > 0)
            {
                int modulo = (dividend - 1) % 26;
                colName = Convert.ToChar('A' + modulo) + colName;
                dividend = (dividend - modulo) / 26;
            }
            return colName;
        }

        private static (string SubjectName, string ClassNames) SplitCombinedCourseSection(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return (string.Empty, string.Empty);

            int openIdx = raw.LastIndexOf('(');
            int closeIdx = raw.LastIndexOf(')');
            if (openIdx > 0 && closeIdx > openIdx)
            {
                var subjectPart = raw.Substring(0, openIdx).Trim();
                var insideParens = raw.Substring(openIdx + 1, closeIdx - openIdx - 1).Trim();

                var rawParts = insideParens
                    .Split(new[] { '+', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim())
                    .Where(p => !string.IsNullOrEmpty(p))
                    .ToList();

                var cleanedClasses = new List<string>();
                foreach (var part in rawParts)
                {
                    var cleaned = Regex.Replace(part, @"^(?:[A-Za-z0-9]+\.)+\d{4}\.", "").Trim();
                    if (string.IsNullOrWhiteSpace(cleaned)) cleaned = part;
                    if (!cleanedClasses.Contains(cleaned, StringComparer.OrdinalIgnoreCase))
                        cleanedClasses.Add(cleaned);
                }

                return (subjectPart, string.Join(", ", cleanedClasses));
            }

            return (raw.Trim(), string.Empty);
        }

        private static bool IsWeekBannerRow(List<string> row)
        {
            var firstNonEmpty = row.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(firstNonEmpty)) return true;

            var upper = firstNonEmpty.ToUpperInvariant();
            return upper.StartsWith("TUẦN") || upper.StartsWith("TUAN") || upper.StartsWith("WEEK");
        }

        private static List<ParsedScheduleRow> ApplyColumnMap(List<List<string>> rawTable, ExcelColumnMap map)
        {
            string GetVal(List<string> row, int col) => (col >= 0 && col < row.Count) ? row[col].Trim() : string.Empty;

            var results = new List<ParsedScheduleRow>();
            int startRow = Math.Clamp(map.HeaderRowIndex + 1, 1, rawTable.Count);
            string lastClass = string.Empty;
            int lastDay = 2;

            for (int r = startRow; r < rawTable.Count; r++)
            {
                var row = rawTable[r];
                if (IsWeekBannerRow(row)) continue;

                var cls = GetVal(row, map.ColClass);
                var subjCode = GetVal(row, map.ColSubjectCode);
                var subj = GetVal(row, map.ColSubject);
                var creditsRaw = GetVal(row, map.ColCredits);
                var teacher = GetVal(row, map.ColTeacher);
                var room = GetVal(row, map.ColRoom);
                var dayRaw = GetVal(row, map.ColDay);
                var periodRaw = GetVal(row, map.ColPeriod);

                if (string.IsNullOrWhiteSpace(subj) && string.IsNullOrWhiteSpace(teacher) && string.IsNullOrWhiteSpace(room))
                    continue;

                if ((map.ColClass == map.ColSubject || string.IsNullOrWhiteSpace(cls)) && subj.Contains('(') && subj.Contains(')'))
                {
                    var (extractedSubj, extractedClasses) = SplitCombinedCourseSection(subj);
                    if (!string.IsNullOrWhiteSpace(extractedSubj)) subj = extractedSubj;
                    if (!string.IsNullOrWhiteSpace(extractedClasses)) cls = extractedClasses;
                }
                else if (!string.IsNullOrWhiteSpace(cls) && cls.Contains('(') && cls.Contains(')') && cls == subj)
                {
                    var (extractedSubj, extractedClasses) = SplitCombinedCourseSection(cls);
                    subj = extractedSubj;
                    cls = extractedClasses;
                }

                if (!string.IsNullOrWhiteSpace(cls))
                    lastClass = cls;
                else if (!string.IsNullOrWhiteSpace(lastClass) && !string.IsNullOrWhiteSpace(subj))
                    cls = lastClass;

                DateTime? studyDate = ParseDate(GetVal(row, map.ColStudyDate));
                DateTime? startDate = studyDate ?? ParseDate(GetVal(row, map.ColStartDate));
                DateTime? endDate = studyDate ?? ParseDate(GetVal(row, map.ColEndDate));

                int parsedDay;
                if (!string.IsNullOrWhiteSpace(dayRaw))
                {
                    parsedDay = ParseDayOfWeek(dayRaw);
                    lastDay = parsedDay;
                }
                else if (studyDate.HasValue)
                {
                    parsedDay = studyDate.Value.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)studyDate.Value.DayOfWeek + 1;
                    lastDay = parsedDay;
                }
                else
                {
                    parsedDay = lastDay;
                }

                var item = new ParsedScheduleRow
                {
                    RowIndex = r + 1,
                    ClassName = cls,
                    SubjectCode = subjCode,
                    SubjectName = subj,
                    Credits = ExtractFirstInt(creditsRaw, 3, 1, 10),
                    TeacherName = teacher,
                    RoomName = string.IsNullOrWhiteSpace(room) ? "Chưa xếp phòng" : room,
                    DayOfWeek = parsedDay,
                    StartDate = startDate,
                    EndDate = endDate,
                    Note = GetVal(row, map.ColNote)
                };

                if (map.ColStartPeriod >= 0 && map.ColEndPeriod >= 0)
                {
                    item.StartPeriod = ExtractFirstInt(GetVal(row, map.ColStartPeriod), 1, 1, 15);
                    item.EndPeriod = ExtractFirstInt(GetVal(row, map.ColEndPeriod), item.StartPeriod, 1, 15);
                }
                else
                {
                    var (sp, ep) = ParsePeriodRange(periodRaw);
                    item.StartPeriod = sp;
                    item.EndPeriod = ep;
                }

                results.Add(item);
            }

            return results;
        }

        private async Task<List<string>> DiscoverAvailableGeminiModelsAsync(HttpClient client, string apiKey)
        {
            var found = new List<string>();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
                req.Headers.Add("x-goog-api-key", apiKey);
                var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return found;

                var json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("models", out var modelsArr)) return found;

                foreach (var m in modelsArr.EnumerateArray())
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
                        ? name.Substring(7)
                        : name;

                    if (shortName.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("embedding", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("tts", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("image", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(shortName);
                    }
                }

                // Ưu tiên các bản flash mới nhất
                return found
                    .OrderByDescending(m => m.Contains("flash", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(m => m, StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .ToList();
            }
            catch
            {
                return found;
            }
        }

        private async Task<(string UsedModel, List<ParsedScheduleRow> Rows)> ParseWithGeminiAsync(List<List<string>> rawTable, ExistingCatalogContext catalog, string apiKey)
        {
            var configuredModel = _config["AiSettings:GeminiModel"] ?? "gemini-3.8-flash";
            var sb = new StringBuilder();
            for (int i = 0; i < rawTable.Count; i++)
            {
                sb.AppendLine($"Row {i + 1}: " + string.Join(" | ", rawTable[i]));
            }

            var knownClassesStr = catalog.Classes.Any() ? string.Join(", ", catalog.Classes) : "(chưa có)";
            var knownTeachersStr = catalog.Teachers.Any() ? string.Join(", ", catalog.Teachers) : "(chưa có)";
            var knownSubjectsStr = catalog.Subjects.Any() ? string.Join(", ", catalog.Subjects) : "(chưa có)";
            var aliasStr = catalog.CustomAliases.Any()
                ? string.Join("; ", catalog.CustomAliases.Select(kv => $"'{kv.Key}' = '{kv.Value}'"))
                : "(không có)";

            var prompt = $@"Bạn là trợ lý AI bóc tách thời khóa biểu từ file Excel của trường đại học.
DANH SÁCH CHUẨN ĐÃ CÓ TRONG HỆ THỐNG:
- Lớp chuẩn: {knownClassesStr}
- Môn chuẩn: {knownSubjectsStr}
- Giảng viên chuẩn: {knownTeachersStr}
- Quy tắc quy đổi tên lớp do Admin đặt: {aliasStr}

QUY TẮC BẮT BUỘC:
1. Nếu tên lớp trong Excel là biến thể viết tắt, đảo thứ tự từ, khác dấu chấm/khoảng trắng hoặc thiếu chữ cái phân lớp (VD: 'KTPM K24 KNU' chính là 'KTPM.KNU K24A'), HÃY CHUẨN HÓA VỀ ĐÚNG TÊN LỚP CHUẨN ĐÃ CÓ TRONG HỆ THỐNG (hoặc tên đầy đủ thống nhất trong file) để không tạo trùng lớp!
2. Nếu cột 'Tên lớp học phần' có dạng 'Tên môn(MãĐợt.Lớp1 + Lớp2)', hãy tách SubjectName là tên môn và ClassName là 'Lớp1, Lớp2' (bỏ tiền tố đợt học như K24.VDTQT.K2.D1.2627.).
3. Nếu có cột 'Ngày học' cụ thể cho từng buổi, gán StartDate và EndDate cùng bằng ngày đó (yyyy-MM-dd).
4. Nếu cột tiết học dạng '6,7,8,9,10' thì StartPeriod = 6, EndPeriod = 10. Bỏ qua các dòng tiêu đề 'TUẦN: ...'.
5. Trả về DUY NHẤT mảng JSON hợp lệ gồm các trường: ClassName, SubjectCode, SubjectName, Credits, TeacherName, RoomName, DayOfWeek (2-8, 8=Chủ nhật), StartPeriod (1-15), EndPeriod (1-15), StartDate, EndDate, Note.

Dữ liệu Excel:
{sb}";

            var payload = new
            {
                contents = new[]
                {
                    new { parts = new[] { new { text = prompt } } }
                },
                generationConfig = new
                {
                    responseMimeType = "application/json"
                }
            };

            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(45);
            var jsonPayload = JsonSerializer.Serialize(payload);

            // Thử model cấu hình + danh sách dự phòng; nếu gặp 404/503/429 sẽ tự thử lại & chuyển sang model dự phòng đang hoạt động!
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

            HttpResponseMessage? response = null;
            string usedModel = configuredModel;
            string lastError = string.Empty;
            bool discoveredDynamic = false;

            for (int i = 0; i < candidateModels.Count; i++)
            {
                var m = candidateModels[i];
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{m}:generateContent";

                // Thử tối đa 2 lần cho cùng 1 model nếu gặp lỗi quá tải tạm thời 503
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
                    lastError = $"HTTP {statusCode} ({m}): {(errBody.Length > 180 ? errBody.Substring(0, 180) : errBody)}";

                    // Nếu quá tải tạm thời (503) ở lần thử đầu, đợi 1.2 giây thử lại 1 lần rồi mới chuyển model khác
                    if (statusCode == 503 && attempt == 0)
                    {
                        await Task.Delay(1200);
                        continue;
                    }

                    break;
                }

                if (response != null && response.IsSuccessStatusCode)
                {
                    break;
                }

                int code = response != null ? (int)response.StatusCode : 0;

                // Lỗi xác thực key sai (401/403) -> dừng ngay
                if (code == 401 || code == 403)
                {
                    break;
                }

                // Với 404 / 503 / 429 / 500 -> tự hỏi danh sách model sống (/v1beta/models) và thử tiếp model khác!
                if (i == candidateModels.Count - 1 && !discoveredDynamic)
                {
                    discoveredDynamic = true;
                    var liveModels = await DiscoverAvailableGeminiModelsAsync(client, apiKey);
                    foreach (var lm in liveModels)
                    {
                        if (!candidateModels.Contains(lm, StringComparer.OrdinalIgnoreCase))
                            candidateModels.Add(lm);
                    }
                }
            }

            if (response == null || !response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(lastError);
            }

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (string.IsNullOrWhiteSpace(text)) return (usedModel, new List<ParsedScheduleRow>());

            text = text.Trim();
            if (text.StartsWith("```"))
            {
                text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", "");
                text = Regex.Replace(text, @"\s*```$", "");
            }

            var parsed = JsonSerializer.Deserialize<List<ParsedScheduleRow>>(text, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new List<ParsedScheduleRow>();

            for (int i = 0; i < parsed.Count; i++)
            {
                parsed[i].RowIndex = i + 1;
                if (string.IsNullOrWhiteSpace(parsed[i].RoomName))
                    parsed[i].RoomName = "Chưa xếp phòng";
                if (parsed[i].Credits < 1 || parsed[i].Credits > 10)
                    parsed[i].Credits = 3;
            }
            return (usedModel, parsed);
        }

        private static int ParseDayOfWeek(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 2;
            var lower = raw.Trim().ToLowerInvariant();
            if (lower == "cn" || lower.Contains("chủ nhật") || lower.Contains("chu nhat") || lower.Contains("sun")) return 8;
            if (lower.Contains("mon")) return 2;
            if (lower.Contains("tue")) return 3;
            if (lower.Contains("wed")) return 4;
            if (lower.Contains("thu") && !lower.Contains("thứ") && !lower.Contains("thu ")) return 5;
            if (lower.Contains("fri")) return 6;
            if (lower.Contains("sat")) return 7;
            var m = Regex.Match(raw, @"\d+");
            if (m.Success && int.TryParse(m.Value, out int d) && d >= 2 && d <= 8) return d;
            return 2;
        }

        private static (int Start, int End) ParsePeriodRange(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return (1, 4);
            var nums = Regex.Matches(raw, @"\d+")
                .Select(m => int.TryParse(m.Value, out int n) ? n : -1)
                .Where(n => n >= 1 && n <= 15)
                .ToList();

            return nums.Count >= 1 ? (nums.Min(), nums.Max()) : (1, 4);
        }

        private static int ExtractFirstInt(string raw, int fallback, int min, int max)
        {
            var m = Regex.Match(raw ?? string.Empty, @"\d+");
            return m.Success && int.TryParse(m.Value, out int val) ? Math.Clamp(val, min, max) : fallback;
        }

        private static DateTime? ParseDate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();

            string[] formats =
            {
                "yyyy-MM-dd",
                "dd/MM/yyyy", "d/M/yyyy",
                "MM/dd/yyyy", "M/d/yyyy",
                "dd-MM-yyyy", "yyyy/MM/dd"
            };

            if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt.Date;
            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt2))
                return dt2.Date;
            return null;
        }
    }
}
