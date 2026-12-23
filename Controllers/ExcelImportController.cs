using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize(Roles = "Admin")]
    public class ExcelImportController : Controller
    {
        private readonly TimetableContext _context;
        private readonly AiExcelImportService _importService;
        private readonly GeminiApiClientService _gemini;
        private readonly LanguageService _lang;
        private readonly IConfiguration _config;
        private readonly IWebHostEnvironment _env;
        private readonly AuditLogService _audit;

        public ExcelImportController(
            TimetableContext context,
            AiExcelImportService importService,
            GeminiApiClientService gemini,
            LanguageService lang,
            IConfiguration config,
            IWebHostEnvironment env,
            AuditLogService audit)
        {
            _context = context;
            _importService = importService;
            _gemini = gemini;
            _lang = lang;
            _config = config;
            _env = env;
            _audit = audit;
        }

        private static bool DatesOverlap(DateTime? startA, DateTime? endA, DateTime? startB, DateTime? endB)
        {
            var sA = startA?.Date ?? DateTime.MinValue;
            var eA = endA?.Date ?? DateTime.MaxValue;
            var sB = startB?.Date ?? DateTime.MinValue;
            var eB = endB?.Date ?? DateTime.MaxValue;
            return sA <= eB && sB <= eA;
        }

        private static List<string> SplitClassNames(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
            return raw
                .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void PopulateApiKeyState()
        {
            var savedKey = _gemini.GetActiveApiKey();
            ViewBag.HasSavedApiKey = !string.IsNullOrWhiteSpace(savedKey);
            ViewBag.ActiveGeminiModel = _gemini.GetConfiguredModel();
            if (!string.IsNullOrWhiteSpace(savedKey))
            {
                ViewBag.MaskedApiKey = GeminiApiClientService.MaskApiKey(savedKey);
            }
        }

        private async Task SaveLocalApiKeyAsync(string apiKey)
        {
            await _gemini.SaveLocalApiKeyAsync(apiKey);
        }

        [HttpGet]
        public IActionResult Index()
        {
            PopulateApiKeyState();
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveApiKey(string? apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                await _gemini.SaveLocalApiKeyAsync(string.Empty);
                TempData["Success"] = _lang.T("Đã xóa Gemini API Key đã lưu trên máy.", "Cleared saved Gemini API Key.");
            }
            else
            {
                await _gemini.SaveLocalApiKeyAsync(apiKey);
                TempData["Success"] = _lang.T("🔑 Đã lưu Gemini API Key trên máy (nạp nóng 0ms vào hệ thống, không đẩy lên Git)!", "🔑 Saved & activated Gemini API Key locally!");
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TestApiKey(string? apiKey, bool saveApiKey = false)
        {
            if (saveApiKey && !string.IsNullOrWhiteSpace(apiKey))
            {
                await _gemini.SaveLocalApiKeyAsync(apiKey);
            }

            var testRes = await _gemini.TestConnectionAsync(apiKey);
            return Json(new
            {
                success = testRes.Success,
                usedModel = testRes.UsedModel,
                latencyMs = testRes.LatencyMs,
                maskedKey = testRes.MaskedKey,
                saved = saveApiKey && !string.IsNullOrWhiteSpace(apiKey),
                message = testRes.Message
            });
        }

        [HttpGet]
        public IActionResult DownloadTemplate()
        {
            var bytes = _importService.BuildSampleExcel();
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Mau_Lich_Hoc_TimeTableApp.xlsx");
        }

        private async Task<ExistingCatalogContext> BuildCatalogContextAsync(string? aliasRules)
        {
            return new ExistingCatalogContext
            {
                Classes = await _context.Classes.OrderBy(c => c.ClassCode).Select(c => c.ClassCode).ToListAsync(),
                Subjects = await _context.Subjects.OrderBy(s => s.SubjectName).Select(s => s.SubjectName).ToListAsync(),
                Teachers = await _context.Teachers.OrderBy(t => t.FullName).Select(t => t.FullName).ToListAsync(),
                Rooms = await _context.Rooms.OrderBy(r => r.RoomName).Select(r => r.RoomName).ToListAsync(),
                CustomAliases = AiExcelImportService.ParseAliasRules(aliasRules)
            };
        }

        private async Task ValidateRowsAndPopulateViewBagAsync(AiExcelImportResult result)
        {
            PopulateApiKeyState();

            var existingClasses = (await _context.Classes.Select(c => c.ClassCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingSubjects = (await _context.Subjects.Select(s => s.SubjectName).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingTeachers = (await _context.Teachers.Select(t => t.FullName).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingRooms = (await _context.Rooms.Select(r => r.RoomName).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var existingSchedules = await _context.Schedules
                .Include(s => s.Room)
                .Include(s => s.Teacher)
                .Include(s => s.Subject)
                .ToListAsync();

            var newClassesSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newSubjectsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newTeachersSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newRoomsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var seenRowsInFile = new List<ParsedScheduleRow>();

            foreach (var row in result.Rows)
            {
                row.HasError = false;
                row.WarningMessage = null;
                row.ConflictScheduleIds = new List<int>();

                if (string.IsNullOrWhiteSpace(row.ClassName) || string.IsNullOrWhiteSpace(row.SubjectName))
                {
                    row.HasError = true;
                    row.WarningMessage = _lang.T("Thiếu tên lớp hoặc tên môn học.", "Missing class or subject name.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(row.RoomName))
                {
                    row.RoomName = "Chưa xếp phòng";
                }

                var splitClasses = SplitClassNames(row.ClassName);
                row.IsNewClass = splitClasses.Any(c => !existingClasses.Contains(c));
                foreach (var c in splitClasses.Where(c => !existingClasses.Contains(c)))
                    newClassesSet.Add(c);

                row.IsNewSubject = !existingSubjects.Contains(row.SubjectName.Trim());
                if (row.IsNewSubject) newSubjectsSet.Add(row.SubjectName.Trim());

                if (!string.IsNullOrWhiteSpace(row.TeacherName))
                {
                    row.IsNewTeacher = !existingTeachers.Contains(row.TeacherName.Trim());
                    if (row.IsNewTeacher) newTeachersSet.Add(row.TeacherName.Trim());
                }

                row.IsNewRoom = !existingRooms.Contains(row.RoomName.Trim());
                if (row.IsNewRoom) newRoomsSet.Add(row.RoomName.Trim());

                // KIỂM TRA TRÙNG TOÀN DIỆN (LỚP HỌC + GIẢNG VIÊN + PHÒNG HỌC) VỚI LỊCH HIỆN CÓ TRONG DB
                var warnings = new List<string>();

                var overlappingDb = existingSchedules.Where(s =>
                    s.DayOfWeek == row.DayOfWeek &&
                    s.StartPeriod <= row.EndPeriod &&
                    s.EndPeriod >= row.StartPeriod &&
                    DatesOverlap(s.StartDate, s.EndDate, row.StartDate, row.EndDate)).ToList();

                // 1. Trùng lịch Lớp học (bất kể thứ tự lớp ghép!)
                foreach (var existing in overlappingDb)
                {
                    var exClasses = existing.GetClassList();
                    var dupClasses = splitClasses.Where(tc => exClasses.Any(ec => string.Equals(ec, tc, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (dupClasses.Any())
                    {
                        if (!row.ConflictScheduleIds.Contains(existing.ScheduleId))
                            row.ConflictScheduleIds.Add(existing.ScheduleId);

                        warnings.Add(_lang.T(
                            $"Trùng lịch lớp [{string.Join(", ", dupClasses)}] với môn '{existing.Subject?.SubjectName}' (Tiết {existing.StartPeriod}-{existing.EndPeriod}, Phòng {existing.Room?.RoomName})",
                            $"Class conflict [{string.Join(", ", dupClasses)}] with '{existing.Subject?.SubjectName}' (P{existing.StartPeriod}-P{existing.EndPeriod}, Room {existing.Room?.RoomName})"
                        ));
                    }
                }

                // 2. Trùng Giảng viên
                if (!string.IsNullOrWhiteSpace(row.TeacherName))
                {
                    var teacherClash = overlappingDb.FirstOrDefault(s =>
                        s.Teacher != null &&
                        string.Equals(s.Teacher.FullName.Trim(), row.TeacherName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        !row.ConflictScheduleIds.Contains(s.ScheduleId));

                    if (teacherClash != null)
                    {
                        row.ConflictScheduleIds.Add(teacherClash.ScheduleId);
                        warnings.Add(_lang.T(
                            $"Trùng GV {row.TeacherName} (đã dạy lớp {teacherClash.ClassName}, Tiết {teacherClash.StartPeriod}-{teacherClash.EndPeriod})",
                            $"Lecturer conflict: {row.TeacherName} already teaches {teacherClash.ClassName} (P{teacherClash.StartPeriod}-P{teacherClash.EndPeriod})"
                        ));
                    }
                }

                // 3. Trùng Phòng học
                if (!string.Equals(row.RoomName, "Chưa xếp phòng", StringComparison.OrdinalIgnoreCase))
                {
                    var roomClash = overlappingDb.FirstOrDefault(s =>
                        s.Room != null &&
                        string.Equals(s.Room.RoomName.Trim(), row.RoomName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                        !row.ConflictScheduleIds.Contains(s.ScheduleId));

                    if (roomClash != null)
                    {
                        row.ConflictScheduleIds.Add(roomClash.ScheduleId);
                        warnings.Add(_lang.T(
                            $"Trùng phòng {row.RoomName} với lớp {roomClash.ClassName} (Tiết {roomClash.StartPeriod}-{roomClash.EndPeriod})",
                            $"Room {row.RoomName} overlaps with {roomClash.ClassName} (P{roomClash.StartPeriod}-P{roomClash.EndPeriod})"
                        ));
                    }
                }

                // 4. Trùng với chính một dòng khác nằm phía trên trong cùng file Excel
                var inFileClash = seenRowsInFile.FirstOrDefault(prev =>
                    prev.DayOfWeek == row.DayOfWeek &&
                    prev.StartPeriod <= row.EndPeriod &&
                    prev.EndPeriod >= row.StartPeriod &&
                    DatesOverlap(prev.StartDate, prev.EndDate, row.StartDate, row.EndDate) &&
                    SplitClassNames(prev.ClassName).Any(pc => splitClasses.Any(tc => string.Equals(pc, tc, StringComparison.OrdinalIgnoreCase))));

                if (inFileClash != null)
                {
                    warnings.Add(_lang.T(
                        $"Trùng ngay trong file Excel với dòng #{inFileClash.RowIndex} ({inFileClash.SubjectName})",
                        $"Overlaps within Excel file with row #{inFileClash.RowIndex} ({inFileClash.SubjectName})"
                    ));
                }

                if (warnings.Any())
                {
                    row.WarningMessage = string.Join(" | ", warnings.Distinct());
                }

                seenRowsInFile.Add(row);
            }

            ViewBag.ParserInfo = result.ParserInfo;
            ViewBag.UsedAiModel = result.UsedAiModel;
            ViewBag.PreviewRows = result.Rows;
            ViewBag.ConflictRowCount = result.Rows.Count(r => !r.HasError && !string.IsNullOrEmpty(r.WarningMessage));
            ViewBag.ReadyRowCount = result.Rows.Count(r => !r.HasError && string.IsNullOrEmpty(r.WarningMessage));
            ViewBag.DetectedHeaders = result.DetectedHeaders;
            ViewBag.ColumnMap = result.ColumnMap;
            ViewBag.RawRowCount = result.RawTable.Count;
            ViewBag.RawPreviewSample = result.RawTable.Take(6).ToList();
            ViewBag.NewClasses = newClassesSet.OrderBy(x => x).ToList();
            ViewBag.NewSubjects = newSubjectsSet.OrderBy(x => x).ToList();
            ViewBag.NewTeachers = newTeachersSet.OrderBy(x => x).ToList();
            ViewBag.NewRooms = newRoomsSet.OrderBy(x => x).ToList();
            ViewBag.SerializedRawTable = JsonSerializer.Serialize(result.RawTable);
            ViewBag.SerializedRows = JsonSerializer.Serialize(result.Rows);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = int.MaxValue, MultipartBodyLengthLimit = 52428800)]
        public async Task<IActionResult> Preview(IFormFile? excelFile, string? apiKey, bool saveApiKey = false, string? aliasRules = null)
        {
            ViewBag.AliasRules = aliasRules;

            if (saveApiKey && !string.IsNullOrWhiteSpace(apiKey))
            {
                await SaveLocalApiKeyAsync(apiKey);
            }

            if (excelFile == null || excelFile.Length == 0)
            {
                PopulateApiKeyState();
                ViewBag.Error = _lang.T("Vui lòng chọn file Excel (.xlsx, .xls hoặc .csv) để tải lên!", "Please select an Excel (.xlsx, .xls, or .csv) file!");
                return View("Index");
            }

            var ext = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls" && ext != ".csv")
            {
                PopulateApiKeyState();
                ViewBag.Error = _lang.T("Định dạng file không hợp lệ! Vui lòng chọn file .xlsx, .xls hoặc .csv.", "Unsupported file format! Please upload .xlsx, .xls, or .csv.");
                return View("Index");
            }

            try
            {
                using var ms = new MemoryStream();
                await excelFile.CopyToAsync(ms);
                var catalog = await BuildCatalogContextAsync(aliasRules);
                int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid);
                var result = await _importService.ParseExcelAsync(ms.ToArray(), excelFile.FileName, catalog, apiKey, uid, User.FindFirstValue(ClaimTypes.Role));

                if (!string.IsNullOrEmpty(result.ErrorMessage))
                {
                    PopulateApiKeyState();
                    ViewBag.Error = result.ErrorMessage;
                    return View("Index");
                }

                await ValidateRowsAndPopulateViewBagAsync(result);
                return View("Index");
            }
            catch (Exception ex)
            {
                PopulateApiKeyState();
                ViewBag.Error = _lang.T($"Có lỗi khi đọc file Excel: {ex.Message}.", $"Error reading Excel file: {ex.Message}.");
                return View("Index");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = int.MaxValue, MultipartBodyLengthLimit = 52428800)]
        public async Task<IActionResult> Remap(string serializedRawTable, ExcelColumnMap columnMap, string? aliasRules)
        {
            ViewBag.AliasRules = aliasRules;
            if (string.IsNullOrWhiteSpace(serializedRawTable))
            {
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var rawTable = JsonSerializer.Deserialize<List<List<string>>>(serializedRawTable) ?? new List<List<string>>();
                var catalog = await BuildCatalogContextAsync(aliasRules);
                var result = _importService.ReparseWithCustomMap(rawTable, columnMap, catalog);
                await ValidateRowsAndPopulateViewBagAsync(result);
                return View("Index");
            }
            catch (Exception ex)
            {
                PopulateApiKeyState();
                ViewBag.Error = _lang.T($"Không thể ánh xạ lại cột: {ex.Message}", $"Could not remap columns: {ex.Message}");
                return View("Index");
            }
        }

        // conflictMode: "skip" (Bỏ qua dòng trùng - mặc định) | "overwrite" (Xóa lịch cũ bị trùng & thay bằng lịch Excel) | "keep" (Vẫn nhập tất cả)
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = int.MaxValue, MultipartBodyLengthLimit = 52428800)]
        public async Task<IActionResult> ConfirmImport(string serializedRows, string conflictMode = "skip", bool autoCreateTeacherAccounts = true)
        {
            if (string.IsNullOrWhiteSpace(serializedRows))
            {
                return RedirectToAction(nameof(Index));
            }

            try
            {
                var rows = JsonSerializer.Deserialize<List<ParsedScheduleRow>>(serializedRows) ?? new List<ParsedScheduleRow>();
                int addedSchedules = 0;
                int replacedSchedules = 0;
                int skippedConflicts = 0;
                int addedClasses = 0;
                int addedSubjects = 0;
                int addedTeachers = 0;
                int addedRooms = 0;
                DateTime? redirectDate = null;

                // Nếu chọn chế độ "overwrite": xóa các lịch cũ bị trùng trước khi ghi lịch mới từ Excel
                if (conflictMode == "overwrite")
                {
                    var idsToRemove = rows
                        .Where(r => !r.HasError && r.ConflictScheduleIds.Any())
                        .SelectMany(r => r.ConflictScheduleIds)
                        .Distinct()
                        .ToList();

                    if (idsToRemove.Any())
                    {
                        var oldSchedules = await _context.Schedules
                            .Where(s => idsToRemove.Contains(s.ScheduleId))
                            .ToListAsync();
                        replacedSchedules = oldSchedules.Count;
                        _context.Schedules.RemoveRange(oldSchedules);
                        await _context.SaveChangesAsync();
                    }
                }

                var classCache = (await _context.Classes.Select(c => c.ClassCode).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var subjectCache = (await _context.Subjects.ToListAsync())
                    .GroupBy(s => s.SubjectName.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var teacherCache = (await _context.Teachers.ToListAsync())
                    .GroupBy(t => t.FullName.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var roomCache = (await _context.Rooms.ToListAsync())
                    .GroupBy(r => r.RoomName.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var existingUsernames = (await _context.Users.Select(u => u.Username).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var activeSchedules = await _context.Schedules.ToListAsync();
                var teacherSubjectCache = (await _context.TeacherSubjects.Select(ts => $"{ts.TeacherId}|{ts.SubjectId}").ToListAsync())
                    .ToHashSet();

                var activeSemId = (await _context.Semesters.FirstOrDefaultAsync(s => s.IsActive))?.SemesterId;

                foreach (var r in rows)
                {
                    if (r.HasError) continue;

                    var splitClasses = SplitClassNames(r.ClassName);
                    if (!splitClasses.Any()) continue;

                    int day = Math.Clamp(r.DayOfWeek, 2, 8);
                    int sp = Math.Clamp(r.StartPeriod, 1, 15);
                    int ep = Math.Clamp(Math.Max(sp, r.EndPeriod), 1, 15);

                    // Kiểm tra trùng thời gian thực với danh sách activeSchedules (khi chế độ là "skip")
                    if (conflictMode == "skip")
                    {
                        bool hasClassOverlap = activeSchedules.Any(s =>
                            s.DayOfWeek == day &&
                            s.StartPeriod <= ep &&
                            s.EndPeriod >= sp &&
                            DatesOverlap(s.StartDate, s.EndDate, r.StartDate, r.EndDate) &&
                            s.GetClassList().Any(ec => splitClasses.Any(tc => string.Equals(ec, tc, StringComparison.OrdinalIgnoreCase))));

                        if (hasClassOverlap || !string.IsNullOrEmpty(r.WarningMessage))
                        {
                            skippedConflicts++;
                            continue;
                        }
                    }

                    // 1. Tự động thêm Lớp mới
                    foreach (var clsCode in splitClasses)
                    {
                        if (classCache.Add(clsCode))
                        {
                            _context.Classes.Add(new SchoolClass { ClassCode = clsCode });
                            addedClasses++;
                        }
                    }

                    // 2. Tự động thêm Môn học mới
                    var subjKey = r.SubjectName.Trim();
                    if (!subjectCache.TryGetValue(subjKey, out var subject))
                    {
                        var code = !string.IsNullOrWhiteSpace(r.SubjectCode)
                            ? r.SubjectCode.Trim().ToUpperInvariant()
                            : $"MH{Random.Shared.Next(100, 999)}";

                        subject = new Subject
                        {
                            SubjectCode = code,
                            SubjectName = subjKey,
                            Credits = Math.Clamp(r.Credits > 0 ? r.Credits : 3, 1, 10)
                        };
                        _context.Subjects.Add(subject);
                        await _context.SaveChangesAsync();
                        subjectCache[subjKey] = subject;
                        addedSubjects++;
                    }

                    // 3. Tự động thêm Giảng viên mới
                    var teacherKey = string.IsNullOrWhiteSpace(r.TeacherName) ? "Giảng viên chưa phân công" : r.TeacherName.Trim();
                    if (!teacherCache.TryGetValue(teacherKey, out var teacher))
                    {
                        string genEmail = $"gv{Random.Shared.Next(1000, 9999)}@school.edu.vn";
                        while (existingUsernames.Contains(genEmail))
                            genEmail = $"gv{Random.Shared.Next(1000, 9999)}@school.edu.vn";

                        teacher = new Teacher
                        {
                            FullName = teacherKey,
                            Email = genEmail,
                            Department = "Chưa phân khoa"
                        };
                        _context.Teachers.Add(teacher);
                        await _context.SaveChangesAsync();
                        teacherCache[teacherKey] = teacher;
                        addedTeachers++;

                        if (autoCreateTeacherAccounts && teacherKey != "Giảng viên chưa phân công")
                        {
                            existingUsernames.Add(genEmail);
                            _context.Users.Add(new User
                            {
                                Username = genEmail,
                                FullName = teacher.FullName,
                                SchoolEmail = genEmail,
                                Role = "Teacher",
                                TeacherId = teacher.TeacherId,
                                Password = PasswordHelper.HashPassword("Gv@123456"),
                                MustChangePassword = true
                            });
                        }
                    }

                    // 4. Tự động thêm Phòng học mới
                    var roomKey = string.IsNullOrWhiteSpace(r.RoomName) ? "Chưa xếp phòng" : r.RoomName.Trim();
                    if (!roomCache.TryGetValue(roomKey, out var room))
                    {
                        room = new Room { RoomName = roomKey, Capacity = 50 };
                        _context.Rooms.Add(room);
                        await _context.SaveChangesAsync();
                        roomCache[roomKey] = room;
                        addedRooms++;
                    }

                    var newSched = new Schedule
                    {
                        ClassName = string.Join(", ", splitClasses),
                        DayOfWeek = day,
                        StartPeriod = sp,
                        EndPeriod = ep,
                        StartDate = r.StartDate,
                        EndDate = r.EndDate,
                        SubjectId = subject.SubjectId,
                        TeacherId = teacher.TeacherId,
                        RoomId = room.RoomId,
                        SemesterId = activeSemId,
                        ScheduleType = "Regular",
                        Note = r.Note
                    };

                    _context.Schedules.Add(newSched);
                    activeSchedules.Add(newSched);

                    // Tự động cập nhật phân công Giảng viên - Môn học từ file Excel
                    if (teacherSubjectCache.Add($"{teacher.TeacherId}|{subject.SubjectId}"))
                    {
                        _context.TeacherSubjects.Add(new TeacherSubject { TeacherId = teacher.TeacherId, SubjectId = subject.SubjectId });
                    }

                    if (r.StartDate.HasValue)
                    {
                        if (!redirectDate.HasValue || Math.Abs((r.StartDate.Value - DateTime.Today).TotalDays) < Math.Abs((redirectDate.Value - DateTime.Today).TotalDays))
                        {
                            redirectDate = r.StartDate.Value;
                        }
                    }

                    addedSchedules++;
                }

                await _context.SaveChangesAsync();

                await _audit.LogAsync("ImportExcel", "Schedule", null,
                    $"Import Excel TKB: +{addedSchedules} lịch, +{addedClasses} lớp, +{addedSubjects} môn, +{addedTeachers} GV, +{addedRooms} phòng (ghi đè {replacedSchedules}, bỏ qua trùng {skippedConflicts}).");

                var notes = new List<string>();
                if (replacedSchedules > 0) notes.Add(_lang.T($"đã ghi đè {replacedSchedules} lịch cũ", $"replaced {replacedSchedules} old"));
                if (skippedConflicts > 0) notes.Add(_lang.T($"bỏ qua {skippedConflicts} buổi bị trùng", $"skipped {skippedConflicts} conflicts"));
                if (autoCreateTeacherAccounts && addedTeachers > 0) notes.Add(_lang.T("MK mặc định GV mới: Gv@123456", "Default PW for new lecturers: Gv@123456"));

                var extraNote = notes.Any() ? $" ({string.Join("; ", notes)})" : string.Empty;

                TempData["Success"] = _lang.T(
                    $"✅ Import hoàn tất: +{addedSchedules} buổi học, +{addedClasses} lớp mới, +{addedSubjects} môn mới, +{addedTeachers} giảng viên mới, +{addedRooms} phòng mới!{extraNote}",
                    $"✅ Import complete: +{addedSchedules} sessions, +{addedClasses} new classes, +{addedSubjects} new subjects, +{addedTeachers} new lecturers, +{addedRooms} new rooms!{extraNote}"
                );
                return RedirectToAction("Index", "Schedules", new { weekDate = redirectDate?.ToString("yyyy-MM-dd") });
            }
            catch (Exception ex)
            {
                TempData["Error"] = _lang.T($"Lỗi khi lưu dữ liệu Excel: {ex.Message}", $"Error saving Excel data: {ex.Message}");
                return RedirectToAction(nameof(Index));
            }
        }
    }
}
