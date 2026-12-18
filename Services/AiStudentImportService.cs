using ClosedXML.Excel;
using ExcelDataReader;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TimetableApp.Services
{
    public class ParsedStudentRow
    {
        public int RowIndex { get; set; }
        public string StudentCode { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public DateTime? DateOfBirth { get; set; }
        public string? Gender { get; set; }
        public string? Email { get; set; }
        public string ClassName { get; set; } = string.Empty;
        public string? Department { get; set; }
        public string? SheetName { get; set; }

        // Trạng thái đối chiếu với DB (hiển thị trong bảng xem trước)
        public bool IsNewClass { get; set; }
        public int? ExistingUserId { get; set; }
        public string? ExistingClassName { get; set; }
        public string? NormalizedClassNote { get; set; }
        public string? WarningMessage { get; set; }
        public bool HasError { get; set; }
    }

    public class AiStudentImportResult
    {
        public bool UsedAiModel { get; set; }
        public string ParserInfo { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
        public int DetectedSheetCount { get; set; }
        public List<ParsedStudentRow> Rows { get; set; } = new();
    }

    public class ProvisionedStudentAccount
    {
        public string Username { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string? DateOfBirth { get; set; }
        public string ClassName { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string InitialPassword { get; set; } = string.Empty;
        public string ActionStatus { get; set; } = string.Empty; // Created | Updated | Skipped
    }

    public class AiStudentImportService
    {
        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly AiUsageGuardService _guard;

        static AiStudentImportService()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public AiStudentImportService(IConfiguration config, IHttpClientFactory httpClientFactory, AiUsageGuardService guard)
        {
            _config = config;
            _httpClientFactory = httpClientFactory;
            _guard = guard;
        }

        public byte[] BuildSampleStudentExcel()
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Lớp KTPM.KNU K24A");

            ws.Range("A1:G1").Merge().Value = "Lớp KTPM.KNU K24A";
            ws.Cell("A1").Style.Font.Bold = true;
            ws.Cell("A1").Style.Font.FontSize = 14;
            ws.Cell("A1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            string[] headers = { "STT", "Mã SV", "Họ và tên", "Ngày sinh", "Giới tính", "Lớp", "Email (tùy chọn)" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cell(2, c + 1).Value = headers[c];
                ws.Cell(2, c + 1).Style.Font.Bold = true;
                ws.Cell(2, c + 1).Style.Fill.BackgroundColor = XLColor.LightSteelBlue;
            }

            ws.Cell(3, 1).Value = 1;
            ws.Cell(3, 2).Value = "DTC255190001";
            ws.Cell(3, 3).Value = "Trần Đức Anh";
            ws.Cell(3, 4).Value = "13/08/2007";
            ws.Cell(3, 5).Value = "Nam";
            ws.Cell(3, 6).Value = "KTPM.KNU K24A";
            ws.Cell(3, 7).Value = "DTC255190001@ms.ictu.edu.vn";

            ws.Cell(4, 1).Value = 2;
            ws.Cell(4, 2).Value = "DTC255190006";
            ws.Cell(4, 3).Value = "Mụ Thu Hà";
            ws.Cell(4, 4).Value = "02/12/2007";
            ws.Cell(4, 5).Value = "Nữ";
            ws.Cell(4, 6).Value = "KTPM.KNU K24A";
            ws.Cell(4, 7).Value = "";

            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        public byte[] BuildProvisionedAccountsExcel(List<ProvisionedStudentAccount> accounts)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("TaiKhoanSinhVien");

            string[] headers = { "STT", "Mã SV / Tên đăng nhập", "Họ và tên", "Ngày sinh", "Lớp", "Email trường", "Mật khẩu ban đầu", "Trạng thái" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cell(1, c + 1).Value = headers[c];
                ws.Cell(1, c + 1).Style.Font.Bold = true;
                ws.Cell(1, c + 1).Style.Fill.BackgroundColor = XLColor.LightSteelBlue;
            }

            for (int i = 0; i < accounts.Count; i++)
            {
                var a = accounts[i];
                int r = i + 2;
                ws.Cell(r, 1).Value = i + 1;
                ws.Cell(r, 2).Value = a.Username;
                ws.Cell(r, 3).Value = a.FullName;
                ws.Cell(r, 4).Value = a.DateOfBirth ?? "";
                ws.Cell(r, 5).Value = a.ClassName;
                ws.Cell(r, 6).Value = a.Email ?? "";
                ws.Cell(r, 7).Value = a.InitialPassword;
                ws.Cell(r, 8).Value = a.ActionStatus switch
                {
                    "Created" => "Tạo tài khoản mới",
                    "Updated" => "Cập nhật thông tin",
                    _ => "Bỏ qua"
                };
            }

            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }

        public async Task<AiStudentImportResult> ParseStudentExcelAsync(
            byte[] fileBytes,
            string fileName,
            List<string> existingClasses,
            string? fallbackClassName = null,
            string? emailDomain = "ms.ictu.edu.vn",
            string? overrideApiKey = null,
            int userId = 0,
            string? userRole = "Admin")
        {
            // Kiểm tra Cache SHA-256 trước (0 token nếu đọc lại cùng file!)
            var ctxSig = $"{fallbackClassName ?? ""}|{emailDomain ?? ""}";
            var (cacheKey, shortHash) = _guard.ComputeSha256Key("excel_student", fileBytes, null, ctxSig);
            if (_guard.TryGetCached<AiStudentImportResult>(cacheKey, out var cached) && cached != null)
            {
                cached.ParserInfo = $"⚡ Trúng Cache SHA-256 ({shortHash}) — 0 token! Đã tải ngay {cached.Rows.Count} sinh viên từ '{fileName}'.";
                return cached;
            }

            List<(string SheetName, List<List<string>> Rows)> sheets;
            try
            {
                sheets = ReadAllSheetsSafely(fileBytes, fileName);
            }
            catch (Exception ex)
            {
                return new AiStudentImportResult
                {
                    ErrorMessage = $"Không thể đọc file '{fileName}'. Vui lòng kiểm tra file không bị đặt mật khẩu hoặc lỗi định dạng. (Chi tiết: {ex.Message})"
                };
            }

            if (!sheets.Any())
            {
                return new AiStudentImportResult
                {
                    ErrorMessage = "File Excel trống hoặc chưa có dữ liệu sinh viên nào."
                };
            }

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
                        var (usedModel, aiRows) = await ParseWithGeminiAsync(sheets, existingClasses, fallbackClassName, apiKey);
                        if (aiRows.Any())
                        {
                            aiOk = true;
                            FinalizeParsedRows(aiRows, existingClasses, fallbackClassName, emailDomain);
                            var aiRes = new AiStudentImportResult
                            {
                                UsedAiModel = true,
                                DetectedSheetCount = sheets.Count,
                                ParserInfo = $"✨ AI Gemini ({usedModel}) đã nhận diện {aiRows.Count} sinh viên từ {sheets.Count} sheet (đã lưu Cache SHA-256: {shortHash}).",
                                Rows = aiRows
                            };
                            _guard.StoreCached(cacheKey, aiRes);
                            return aiRes;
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

            var localRows = new List<ParsedStudentRow>();
            foreach (var (sheetName, rawTable) in sheets)
            {
                var sheetRows = ParseSheetLocally(sheetName, rawTable, fallbackClassName);
                localRows.AddRange(sheetRows);
            }

            FinalizeParsedRows(localRows, existingClasses, fallbackClassName, emailDomain);

            var localRes = new AiStudentImportResult
            {
                UsedAiModel = false,
                DetectedSheetCount = sheets.Count,
                ParserInfo = aiErrorNote ?? $"✅ Bộ đọc thông minh nội bộ (0 token, Cache SHA-256: {shortHash}) đã nhận diện {localRows.Count} sinh viên từ {sheets.Count} sheet của file '{fileName}' (tự ghép cột Họ đệm + Tên).",
                Rows = localRows
            };
            if (localRows.Any()) _guard.StoreCached(cacheKey, localRes);
            return localRes;
        }

        private static void FinalizeParsedRows(
            List<ParsedStudentRow> rows,
            List<string> existingClasses,
            string? fallbackClassName,
            string? emailDomain)
        {
            var canonicalPool = new List<string>();
            foreach (var c in existingClasses)
            {
                if (!string.IsNullOrWhiteSpace(c) && !canonicalPool.Contains(c.Trim(), StringComparer.OrdinalIgnoreCase))
                    canonicalPool.Add(c.Trim());
            }

            foreach (var r in rows)
            {
                if (!string.IsNullOrWhiteSpace(r.ClassName) &&
                    !canonicalPool.Contains(r.ClassName.Trim(), StringComparer.OrdinalIgnoreCase) &&
                    Regex.IsMatch(r.ClassName, @"K\d{2}[A-Z]\b", RegexOptions.IgnoreCase))
                {
                    canonicalPool.Add(r.ClassName.Trim());
                }
            }

            var cleanDomain = (emailDomain ?? string.Empty).Trim().TrimStart('@');
            var emptyAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                r.RowIndex = i + 1;
                r.StudentCode = Regex.Replace((r.StudentCode ?? string.Empty).Trim(), @"\s+", "");
                r.FullName = Regex.Replace((r.FullName ?? string.Empty).Trim(), @"\s+", " ");
                r.ClassName = CleanClassTitle(r.ClassName);

                if (string.IsNullOrWhiteSpace(r.ClassName) && !string.IsNullOrWhiteSpace(fallbackClassName))
                {
                    r.ClassName = fallbackClassName.Trim();
                }

                if (!string.IsNullOrWhiteSpace(r.ClassName))
                {
                    var rawCls = r.ClassName;
                    var normalized = AiExcelImportService.ResolveCanonicalClassName(rawCls, canonicalPool, emptyAliases);
                    if (!string.Equals(normalized, rawCls, StringComparison.OrdinalIgnoreCase))
                    {
                        r.NormalizedClassNote = $"{rawCls} → {normalized}";
                    }
                    r.ClassName = normalized;
                }

                if (string.IsNullOrWhiteSpace(r.Email) &&
                    !string.IsNullOrWhiteSpace(r.StudentCode) &&
                    !string.IsNullOrWhiteSpace(cleanDomain))
                {
                    r.Email = $"{r.StudentCode}@{cleanDomain}";
                }
                else if (!string.IsNullOrWhiteSpace(r.Email))
                {
                    r.Email = r.Email.Trim();
                }

                if (!string.IsNullOrWhiteSpace(r.Gender))
                {
                    var g = r.Gender.Trim().ToLowerInvariant();
                    if (g is "nam" or "m" or "male" or "trai") r.Gender = "Nam";
                    else if (g is "nữ" or "nu" or "f" or "female" or "gái") r.Gender = "Nữ";
                    else r.Gender = "Khác";
                }
            }
        }

        // =================== ĐỌC TẤT CẢ CÁC SHEET (.xlsx / .xls / .csv / HTML-.xls) ===================
        private static List<(string SheetName, List<List<string>> Rows)> ReadAllSheetsSafely(byte[] fileBytes, string fileName)
        {
            var result = new List<(string, List<List<string>>)>();

            // Kiểm tra trường hợp file HTML lưu đuôi .xls
            var headAscii = Encoding.UTF8.GetString(fileBytes, 0, Math.Min(fileBytes.Length, 512)).TrimStart();
            if (headAscii.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
                headAscii.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
                headAscii.Contains("<table", StringComparison.OrdinalIgnoreCase))
            {
                var htmlRows = ReadHtmlTable(Encoding.UTF8.GetString(fileBytes));
                if (htmlRows.Any()) result.Add((Path.GetFileNameWithoutExtension(fileName), htmlRows));
                return result;
            }

            using var ms = new MemoryStream(fileBytes);
            try
            {
                using IExcelDataReader reader = fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                    ? ExcelReaderFactory.CreateCsvReader(ms)
                    : ExcelReaderFactory.CreateReader(ms);

                int sheetIdx = 0;
                do
                {
                    sheetIdx++;
                    var sheetName = string.IsNullOrWhiteSpace(reader.Name) ? $"Sheet{sheetIdx}" : reader.Name.Trim();
                    var rows = new List<List<string>>();
                    int maxCols = 0;

                    while (reader.Read() && rows.Count < 1000)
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

                    if (rows.Count >= 2)
                    {
                        result.Add((sheetName, rows));
                    }
                } while (reader.NextResult());

                if (result.Any()) return result;
            }
            catch
            {
                if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                    throw;
            }

            ms.Position = 0;
            return ReadAllSheetsWithClosedXmlFallback(ms);
        }

        private static List<(string SheetName, List<List<string>> Rows)> ReadAllSheetsWithClosedXmlFallback(Stream stream)
        {
            var result = new List<(string, List<List<string>>)>();
            using var wb = new XLWorkbook(stream);

            foreach (var ws in wb.Worksheets)
            {
                var range = ws.RangeUsed();
                if (range == null) continue;

                var rows = new List<List<string>>();
                int rowCount = Math.Min(range.RowCount(), 1000);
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

                if (rows.Count >= 2)
                {
                    result.Add((ws.Name.Trim(), rows));
                }
            }

            return result;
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

        // =================== BỘ ĐỌC NỘI BỘ THÔNG MINH (HỖ TRỢ GỘP Ô HỌ ĐỆM + TÊN) ===================
        private static List<ParsedStudentRow> ParseSheetLocally(string sheetName, List<List<string>> rawTable, string? fallbackClassName)
        {
            // 1. Tìm dòng tiêu đề tốt nhất
            int headerIdx = 0;
            int bestScore = -1;
            int scanLimit = Math.Min(rawTable.Count, 20);

            string[] headerSignals =
            {
                "stt", "id", "mã sv", "ma sv", "msv", "mã sinh viên", "ma sinh vien", "student id",
                "họ và tên", "ho va ten", "họ tên", "ho ten", "họ đệm", "ho dem", "tên", "full name",
                "ngày sinh", "ngay sinh", "dob", "birth", "lớp", "lop", "class", "giới tính", "gioi tinh", "email"
            };

            for (int r = 0; r < scanLimit; r++)
            {
                int score = 0;
                int nonEmpty = 0;
                foreach (var cell in rawTable[r])
                {
                    var norm = cell.Trim().ToLowerInvariant();
                    if (string.IsNullOrEmpty(norm)) continue;
                    nonEmpty++;
                    if (headerSignals.Any(sig => norm == sig || norm.Contains(sig)))
                    {
                        score += 2;
                    }
                }
                if (nonEmpty >= 2 && score > bestScore)
                {
                    bestScore = score;
                    headerIdx = r;
                }
            }

            // 2. Lấy tên lớp dự phòng từ dòng banner phía trên header (VD: "Lớp KTPM.KNU K24A") hoặc tên Sheet
            string sheetFallbackClass = string.Empty;
            for (int r = 0; r < headerIdx; r++)
            {
                foreach (var cell in rawTable[r])
                {
                    var cleaned = CleanClassTitle(cell);
                    if (!string.IsNullOrWhiteSpace(cleaned) &&
                        (cell.Contains("lớp", StringComparison.OrdinalIgnoreCase) ||
                         cell.Contains("class", StringComparison.OrdinalIgnoreCase) ||
                         Regex.IsMatch(cleaned, @"K\d{2}", RegexOptions.IgnoreCase)))
                    {
                        sheetFallbackClass = cleaned;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(sheetFallbackClass)) break;
            }

            if (string.IsNullOrWhiteSpace(sheetFallbackClass) &&
                !Regex.IsMatch(sheetName, @"^Sheet\d*$", RegexOptions.IgnoreCase))
            {
                sheetFallbackClass = CleanClassTitle(sheetName);
            }
            if (string.IsNullOrWhiteSpace(sheetFallbackClass) && !string.IsNullOrWhiteSpace(fallbackClassName))
            {
                sheetFallbackClass = fallbackClassName.Trim();
            }

            // 3. Ánh xạ cột
            var headerRow = rawTable[headerIdx];
            int colCode = -1, colFullName = -1, colFirstName = -1, colDob = -1, colGender = -1, colEmail = -1, colClass = -1, colDept = -1;

            for (int c = 0; c < headerRow.Count; c++)
            {
                var h = headerRow[c].Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(h)) continue;

                if (colCode < 0 && (h == "id" || h.Contains("mã sv") || h.Contains("ma sv") || h == "msv" || h.Contains("mã sinh viên") || h.Contains("ma sinh vien") || h.Contains("student id") || h.Contains("student code") || h == "mã"))
                    colCode = c;
                else if (colFullName < 0 && (h.Contains("họ và tên") || h.Contains("ho va ten") || h.Contains("họ tên") || h.Contains("ho ten") || h.Contains("họ đệm") || h.Contains("ho dem") || h == "họ" || h.Contains("full name")))
                    colFullName = c;
                else if (colFirstName < 0 && (h == "tên" || h == "ten" || h.Contains("first name") || h.Contains("given name")))
                    colFirstName = c;
                else if (colDob < 0 && (h.Contains("ngày sinh") || h.Contains("ngay sinh") || h.Contains("năm sinh") || h.Contains("dob") || h.Contains("birth")))
                    colDob = c;
                else if (colGender < 0 && (h.Contains("giới tính") || h.Contains("gioi tinh") || h.Contains("phái") || h.Contains("gender") || h.Contains("sex")))
                    colGender = c;
                else if (colEmail < 0 && (h.Contains("email") || h.Contains("mail")))
                    colEmail = c;
                else if (colClass < 0 && (h == "lớp" || h == "lop" || h.Contains("tên lớp") || h.Contains("mã lớp") || h.Contains("class")))
                    colClass = c;
                else if (colDept < 0 && (h.Contains("khoa") || h.Contains("viện") || h.Contains("vien") || h.Contains("department")))
                    colDept = c;
            }

            // 4. PHÁT HIỆN TỰ ĐỘNG CỘT "HỌ VÀ TÊN" BỊ GỘP 2 CỘT (VD: D5:E6 = "Họ và tên", D = "Trần Đức", E = "Anh")
            if (colFullName >= 0 && colFirstName < 0 && colFullName + 1 < headerRow.Count)
            {
                int nextCol = colFullName + 1;
                bool nextHeaderEmpty = string.IsNullOrWhiteSpace(headerRow[nextCol]);
                bool nextColUnassigned = nextCol != colCode && nextCol != colDob && nextCol != colGender && nextCol != colEmail && nextCol != colClass && nextCol != colDept;

                if (nextHeaderEmpty && nextColUnassigned)
                {
                    int nameLikeCount = 0;
                    int checkedCount = 0;
                    for (int r = headerIdx + 1; r < Math.Min(rawTable.Count, headerIdx + 20); r++)
                    {
                        var val = GetCell(rawTable[r], nextCol);
                        if (string.IsNullOrWhiteSpace(val)) continue;
                        checkedCount++;
                        // Tên tiếng Việt thường là 1-2 từ, không chứa chữ số, không phải ngày tháng
                        if (!Regex.IsMatch(val, @"\d") && val.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 2)
                        {
                            nameLikeCount++;
                        }
                    }

                    if (checkedCount > 0 && nameLikeCount * 2 >= checkedCount)
                    {
                        colFirstName = nextCol;
                    }
                }
            }

            // 5. Đọc từng dòng dữ liệu sinh viên
            var list = new List<ParsedStudentRow>();
            for (int r = headerIdx + 1; r < rawTable.Count; r++)
            {
                var row = rawTable[r];
                var code = GetCell(row, colCode);
                var namePart1 = GetCell(row, colFullName);
                var namePart2 = colFirstName >= 0 ? GetCell(row, colFirstName) : string.Empty;
                var fullName = string.IsNullOrWhiteSpace(namePart2)
                    ? namePart1
                    : $"{namePart1} {namePart2}".Trim();

                // Bỏ qua dòng trống hoặc dòng lặp lại tiêu đề phụ
                if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(fullName))
                    continue;
                if (string.Equals(code, "ID", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "Mã SV", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fullName, "Họ và tên", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Bỏ qua dòng tổng kết cuối bảng (VD: "Tổng số: 11 sinh viên")
                if (string.IsNullOrWhiteSpace(code) &&
                    (fullName.StartsWith("Tổng", StringComparison.OrdinalIgnoreCase) ||
                     fullName.StartsWith("Ghi chú", StringComparison.OrdinalIgnoreCase) ||
                     fullName.StartsWith("Người lập", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var clsVal = GetCell(row, colClass);
                if (string.IsNullOrWhiteSpace(clsVal)) clsVal = sheetFallbackClass;

                var dobRaw = GetCell(row, colDob);
                var dob = ParseDate(dobRaw);

                list.Add(new ParsedStudentRow
                {
                    StudentCode = code,
                    FullName = fullName,
                    DateOfBirth = dob,
                    Gender = GetCell(row, colGender),
                    Email = GetCell(row, colEmail),
                    ClassName = clsVal,
                    Department = GetCell(row, colDept),
                    SheetName = sheetName
                });
            }

            return list;
        }

        // =================== GỌI AI GEMINI ĐỂ BÓC TÁCH THÔNG MINH ===================
        private async Task<(string UsedModel, List<ParsedStudentRow> Rows)> ParseWithGeminiAsync(
            List<(string SheetName, List<List<string>> Rows)> sheets,
            List<string> existingClasses,
            string? fallbackClassName,
            string apiKey)
        {
            var configuredModel = _config["AiSettings:GeminiModel"] ?? "gemini-3.8-flash";
            var sb = new StringBuilder();
            foreach (var (sheetName, rows) in sheets)
            {
                sb.AppendLine($"=== SHEET: {sheetName} ===");
                for (int i = 0; i < Math.Min(rows.Count, 250); i++)
                {
                    sb.AppendLine($"Row {i + 1}: " + string.Join(" | ", rows[i]));
                }
            }

            var knownClassesStr = existingClasses.Any() ? string.Join(", ", existingClasses) : "(chưa có)";
            var fallbackStr = string.IsNullOrWhiteSpace(fallbackClassName) ? "(không có)" : fallbackClassName;

            var prompt = $@"Bạn là trợ lý AI bóc tách danh sách sinh viên từ file Excel của trường đại học.
DANH SÁCH LỚP CHUẨN ĐÃ CÓ TRONG HỆ THỐNG: {knownClassesStr}
Lớp mặc định (nếu file không ghi rõ): {fallbackStr}

QUY TẮC BẮT BUỘC:
1. Nếu cột 'Họ và tên' bị tách làm 2 cột liền nhau (Họ đệm ở 1 cột, Tên ở cột kế bên — VD: 'Trần Đức' | 'Anh'), HÃY GHÉP LẠI THÀNH MỘT CHUỖI DUY NHẤT 'Trần Đức Anh' trong trường FullName.
2. StudentCode là Mã sinh viên / ID (VD: DTC255190001).
3. DateOfBirth chuẩn định dạng yyyy-MM-dd (chuyển từ dd/MM/yyyy nếu cần, VD: 13/08/2007 -> 2007-08-13), nếu không có để null.
4. ClassName lấy từ cột Lớp hoặc từ dòng tiêu đề/tên Sheet (bỏ chữ 'Lớp ' ở đầu) và chuẩn hóa khớp với tên lớp chuẩn đã có nếu là biến thể (VD: 'KTPM K24 KNU' -> 'KTPM.KNU K24A').
5. Gender là 'Nam', 'Nữ' hoặc null nếu không có. Email lấy từ file hoặc null nếu không có.
6. Bỏ qua các dòng tiêu đề, dòng trống, dòng tổng kết.
7. Trả về DUY NHẤT mảng JSON hợp lệ gồm các trường: StudentCode, FullName, DateOfBirth, Gender, Email, ClassName, Department.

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
                    var liveModels = await DiscoverAvailableModelsAsync(client, apiKey);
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

            if (string.IsNullOrWhiteSpace(text)) return (usedModel, new List<ParsedStudentRow>());

            text = text.Trim();
            if (text.StartsWith("```"))
            {
                text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", "");
                text = Regex.Replace(text, @"\s*```$", "");
            }

            var parsed = JsonSerializer.Deserialize<List<ParsedStudentRow>>(text, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new List<ParsedStudentRow>();

            return (usedModel, parsed);
        }

        private static async Task<List<string>> DiscoverAvailableModelsAsync(HttpClient client, string apiKey)
        {
            var found = new List<string>();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models");
                req.Headers.Add("x-goog-api-key", apiKey);
                var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return found;

                var body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("models", out var modelsArr)) return found;

                foreach (var item in modelsArr.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    bool supportsGen = false;
                    if (item.TryGetProperty("supportedGenerationMethods", out var methods))
                    {
                        foreach (var m in methods.EnumerateArray())
                        {
                            if (string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase))
                            {
                                supportsGen = true;
                                break;
                            }
                        }
                    }

                    if (!supportsGen) continue;
                    var shortName = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                        ? name.Substring(7)
                        : name;

                    if (shortName.Contains("gemini", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("embedding", StringComparison.OrdinalIgnoreCase) &&
                        !shortName.Contains("vision", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(shortName);
                    }
                }

                return found
                    .OrderByDescending(m => m.Contains("flash", StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(m => m)
                    .Take(5)
                    .ToList();
            }
            catch
            {
                return found;
            }
        }

        private static string GetCell(List<string> row, int col)
        {
            return col >= 0 && col < row.Count ? (row[col] ?? string.Empty).Trim() : string.Empty;
        }

        private static string CleanClassTitle(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim();
            s = Regex.Replace(s, @"^(danh\s+sách\s+sinh\s+viên\s+)?(lớp|lop|class)\s*[:\-]?\s*", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        private static DateTime? ParseDate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            raw = raw.Trim();

            string[] formats = { "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "yyyy-MM-dd", "yyyy/MM/dd", "dd.MM.yyyy" };
            if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                return dt.Date;

            if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var serial) && serial > 10000 && serial < 70000)
            {
                try { return DateTime.FromOADate(serial).Date; } catch { }
            }

            if (DateTime.TryParse(raw, new CultureInfo("vi-VN"), DateTimeStyles.None, out var viDt))
                return viDt.Date;

            return null;
        }
    }
}
