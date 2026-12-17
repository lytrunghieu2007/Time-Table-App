using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize(Roles = "Admin")]
    public class ClassesController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly AiStudentImportService _studentImport;
        private readonly IConfiguration _config;
        private readonly IWebHostEnvironment _env;

        public ClassesController(
            TimetableContext context,
            LanguageService lang,
            AiStudentImportService studentImport,
            IConfiguration config,
            IWebHostEnvironment env)
        {
            _context = context;
            _lang = lang;
            _studentImport = studentImport;
            _config = config;
            _env = env;
        }

        private void PopulateApiKeyState()
        {
            var savedKey = _config["AiSettings:GeminiApiKey"]?.Trim();
            ViewBag.HasSavedApiKey = !string.IsNullOrWhiteSpace(savedKey);
            if (!string.IsNullOrWhiteSpace(savedKey) && savedKey.Length > 8)
            {
                ViewBag.MaskedApiKey = $"{savedKey.Substring(0, 6)}...{savedKey.Substring(savedKey.Length - 4)}";
            }
        }

        private async Task SaveLocalApiKeyAsync(string apiKey)
        {
            var path = Path.Combine(_env.ContentRootPath, "appsettings.Local.json");
            var payload = new
            {
                AiSettings = new
                {
                    GeminiApiKey = apiKey.Trim(),
                    GeminiModel = _config["AiSettings:GeminiModel"] ?? "gemini-3.8-flash"
                }
            };
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            await System.IO.File.WriteAllTextAsync(path, json);
        }

        private async Task SyncUnlinkedStudentsAsync()
        {
            var unlinked = await _context.Users
                .Where(u => u.Role == "Student" && u.ClassId == null && u.ClassName != null && u.ClassName != "")
                .ToListAsync();

            if (!unlinked.Any()) return;

            var allClasses = await _context.Classes.ToListAsync();
            bool changed = false;
            foreach (var st in unlinked)
            {
                var stRaw = st.ClassName!.Trim();
                var stNorm = stRaw.Replace(',', '.');
                var matched = allClasses.FirstOrDefault(c =>
                    string.Equals(c.ClassCode.Trim(), stRaw, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.ClassCode.Trim().Replace(',', '.'), stNorm, StringComparison.OrdinalIgnoreCase));

                if (matched != null)
                {
                    st.ClassId = matched.ClassId;
                    st.ClassName = matched.ClassCode;
                    changed = true;
                }
            }

            if (changed)
            {
                await _context.SaveChangesAsync();
            }
        }

        // 1. DANH SÁCH LỚP HỌC + SĨ SỐ + GVCN + LỚP TRƯỞNG / BÍ THƯ
        public async Task<IActionResult> Index()
        {
            await SyncUnlinkedStudentsAsync();

            var classes = await _context.Classes
                .Include(c => c.HomeroomTeacher)
                .Include(c => c.Students)
                .OrderBy(c => c.ClassCode)
                .ToListAsync();

            return View(classes);
        }

        // 2. TẠO LỚP MỚI
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            ViewBag.Teachers = new SelectList(await _context.Teachers.OrderBy(t => t.FullName).ToListAsync(), "TeacherId", "FullName");
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(SchoolClass schoolClass)
        {
            schoolClass.ClassCode = (schoolClass.ClassCode ?? string.Empty).Trim();
            if (await _context.Classes.AnyAsync(c => c.ClassCode.ToLower() == schoolClass.ClassCode.ToLower()))
            {
                ModelState.AddModelError("ClassCode", _lang.T("Mã lớp này đã tồn tại!", "This class code already exists!"));
            }

            if (ModelState.IsValid)
            {
                _context.Classes.Add(schoolClass);
                await _context.SaveChangesAsync();
                await SyncUnlinkedStudentsAsync();
                TempData["Success"] = _lang.T($"Đã tạo lớp {schoolClass.ClassCode}!", $"Created class {schoolClass.ClassCode}!");
                return RedirectToAction(nameof(Index));
            }

            ViewBag.Teachers = new SelectList(await _context.Teachers.OrderBy(t => t.FullName).ToListAsync(), "TeacherId", "FullName", schoolClass.HomeroomTeacherId);
            return View(schoolClass);
        }

        // 3. QUẢN LÝ CHI TIẾT LỚP: SĨ SỐ, CHỈ ĐỊNH GVCN, LỚP TRƯỞNG & BÍ THƯ
        [HttpGet]
        public async Task<IActionResult> Manage(int id)
        {
            await SyncUnlinkedStudentsAsync();

            var schoolClass = await _context.Classes
                .Include(c => c.HomeroomTeacher)
                .Include(c => c.Students.OrderBy(s => s.FullName))
                .FirstOrDefaultAsync(c => c.ClassId == id);

            if (schoolClass == null) return NotFound();

            ViewBag.Teachers = new SelectList(
                await _context.Teachers.OrderBy(t => t.FullName).ToListAsync(),
                "TeacherId",
                "FullName",
                schoolClass.HomeroomTeacherId);

            return View(schoolClass);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignRoles(int classId, string classCode, string? department, int? homeroomTeacherId, int? monitorUserId, int? secretaryUserId)
        {
            var schoolClass = await _context.Classes
                .Include(c => c.Students)
                .FirstOrDefaultAsync(c => c.ClassId == classId);

            if (schoolClass == null) return NotFound();

            schoolClass.ClassCode = (classCode ?? schoolClass.ClassCode).Trim();
            schoolClass.Department = department?.Trim();
            schoolClass.HomeroomTeacherId = homeroomTeacherId;
            schoolClass.MonitorUserId = monitorUserId;
            schoolClass.SecretaryUserId = secretaryUserId;

            foreach (var st in schoolClass.Students)
            {
                st.ClassName = schoolClass.ClassCode;
            }

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T(
                $"Đã cập nhật thông tin lớp {schoolClass.ClassCode} (GVCN, Lớp trưởng, Bí thư)!",
                $"Updated class {schoolClass.ClassCode} (Homeroom teacher, Monitor, Secretary)!"
            );
            return RedirectToAction(nameof(Manage), new { id = classId });
        }

        // 4. XÓA LỚP
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var schoolClass = await _context.Classes.FindAsync(id);
            if (schoolClass != null)
            {
                _context.Classes.Remove(schoolClass);
                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T($"Đã xóa lớp {schoolClass.ClassCode}.", $"Deleted class {schoolClass.ClassCode}.");
            }
            return RedirectToAction(nameof(Index));
        }

        // =================== 5. AI IMPORT DANH SÁCH LỚP & TỰ CẤP TÀI KHOẢN SINH VIÊN ===================
        [HttpGet]
        public async Task<IActionResult> ImportStudents(int? targetClassId = null)
        {
            PopulateApiKeyState();
            if (targetClassId.HasValue)
            {
                ViewBag.TargetClass = await _context.Classes.FindAsync(targetClassId.Value);
            }
            ViewBag.TargetClassId = targetClassId;
            ViewBag.DefaultPassword = "Sv@123456";
            ViewBag.EmailDomain = "ms.ictu.edu.vn";
            ViewBag.MustChangePassword = true;
            ViewBag.DuplicateMode = "update";
            return View();
        }

        [HttpGet]
        public IActionResult DownloadStudentTemplate()
        {
            var bytes = _studentImport.BuildSampleStudentExcel();
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Mau_DanhSachSinhVien.xlsx");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ParseStudentsExcel(
            IFormFile? excelFile,
            int? targetClassId,
            string? defaultDepartment,
            string? defaultPassword,
            string? emailDomain,
            bool mustChangePassword = true,
            string duplicateMode = "update",
            string? geminiApiKey = null,
            bool saveApiKeyLocally = false)
        {
            await SyncUnlinkedStudentsAsync();
            PopulateApiKeyState();

            SchoolClass? targetClass = targetClassId.HasValue
                ? await _context.Classes.FindAsync(targetClassId.Value)
                : null;

            ViewBag.TargetClass = targetClass;
            ViewBag.TargetClassId = targetClassId;
            ViewBag.DefaultDepartment = defaultDepartment;
            ViewBag.DefaultPassword = string.IsNullOrWhiteSpace(defaultPassword) ? "Sv@123456" : defaultPassword.Trim();
            ViewBag.EmailDomain = emailDomain ?? "ms.ictu.edu.vn";
            ViewBag.MustChangePassword = mustChangePassword;
            ViewBag.DuplicateMode = duplicateMode;

            if (saveApiKeyLocally && !string.IsNullOrWhiteSpace(geminiApiKey))
            {
                try
                {
                    await SaveLocalApiKeyAsync(geminiApiKey);
                    PopulateApiKeyState();
                }
                catch { }
            }

            if (excelFile == null || excelFile.Length == 0)
            {
                ViewBag.Error = _lang.T("Vui lòng chọn file Excel danh sách sinh viên (.xlsx, .xls hoặc .csv)!", "Please select a student roster file (.xlsx, .xls, or .csv)!");
                return View("ImportStudents");
            }

            byte[] fileBytes;
            using (var ms = new MemoryStream())
            {
                await excelFile.CopyToAsync(ms);
                fileBytes = ms.ToArray();
            }

            var existingClassCodes = await _context.Classes
                .OrderBy(c => c.ClassCode)
                .Select(c => c.ClassCode)
                .ToListAsync();

            var result = await _studentImport.ParseStudentExcelAsync(
                fileBytes,
                excelFile.FileName,
                existingClassCodes,
                targetClass?.ClassCode,
                emailDomain,
                geminiApiKey);

            if (!string.IsNullOrEmpty(result.ErrorMessage))
            {
                ViewBag.Error = result.ErrorMessage;
                return View("ImportStudents");
            }

            if (!result.Rows.Any())
            {
                ViewBag.Error = _lang.T("Không tìm thấy dòng sinh viên hợp lệ nào trong file Excel!", "No valid student rows were detected in the uploaded file!");
                return View("ImportStudents");
            }

            await EnrichStudentPreviewAsync(result.Rows);

            ViewBag.ParserInfo = result.ParserInfo;
            ViewBag.UsedAiModel = result.UsedAiModel;
            ViewBag.PreviewRows = result.Rows;
            ViewBag.NewClassNames = result.Rows
                .Where(r => r.IsNewClass && !string.IsNullOrWhiteSpace(r.ClassName))
                .Select(r => r.ClassName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            ViewBag.NewStudentCount = result.Rows.Count(r => !r.HasError && !r.ExistingUserId.HasValue);
            ViewBag.ExistingStudentCount = result.Rows.Count(r => r.ExistingUserId.HasValue);

            return View("ImportStudents");
        }

        private async Task EnrichStudentPreviewAsync(List<ParsedStudentRow> rows)
        {
            var existingClasses = (await _context.Classes.Select(c => c.ClassCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var existingUsers = await _context.Users
                .Include(u => u.SchoolClass)
                .ToListAsync();

            var userByUsername = existingUsers
                .GroupBy(u => u.Username.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var seenInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rows)
            {
                var warnings = new List<string>();

                if (string.IsNullOrWhiteSpace(r.StudentCode))
                {
                    r.HasError = true;
                    warnings.Add(_lang.T("Thiếu Mã SV / ID", "Missing Student ID"));
                }
                if (string.IsNullOrWhiteSpace(r.FullName))
                {
                    r.HasError = true;
                    warnings.Add(_lang.T("Thiếu Họ và tên", "Missing Full Name"));
                }
                if (string.IsNullOrWhiteSpace(r.ClassName))
                {
                    r.HasError = true;
                    warnings.Add(_lang.T("Thiếu tên Lớp học", "Missing Class Name"));
                }
                else
                {
                    r.IsNewClass = !existingClasses.Contains(r.ClassName.Trim());
                }

                if (!string.IsNullOrWhiteSpace(r.StudentCode))
                {
                    if (!seenInFile.Add(r.StudentCode))
                    {
                        warnings.Add(_lang.T("Trùng Mã SV ngay trong file", "Duplicate Student ID inside file"));
                    }

                    if (userByUsername.TryGetValue(r.StudentCode, out var existingUser))
                    {
                        r.ExistingUserId = existingUser.Id;
                        r.ExistingClassName = existingUser.SchoolClass?.ClassCode ?? existingUser.ClassName;
                    }
                }

                if (warnings.Any())
                {
                    r.WarningMessage = string.Join(" • ", warnings);
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ConfirmImportStudents(
            List<ParsedStudentRow>? rows,
            List<int>? selectedIndices,
            string? defaultPassword,
            bool mustChangePassword = true,
            string duplicateMode = "update",
            string? defaultDepartment = null,
            int? targetClassId = null)
        {
            PopulateApiKeyState();
            SchoolClass? targetClass = targetClassId.HasValue
                ? await _context.Classes.FindAsync(targetClassId.Value)
                : null;

            ViewBag.TargetClass = targetClass;
            ViewBag.TargetClassId = targetClassId;
            ViewBag.DefaultDepartment = defaultDepartment;
            ViewBag.MustChangePassword = mustChangePassword;
            ViewBag.DuplicateMode = duplicateMode;

            var plainPw = string.IsNullOrWhiteSpace(defaultPassword) ? "Sv@123456" : defaultPassword.Trim();
            ViewBag.DefaultPassword = plainPw;

            var pwErr = PasswordHelper.ValidatePassword(plainPw, plainPw, _lang);
            if (pwErr != null)
            {
                ViewBag.Error = _lang.T($"Mật khẩu mặc định chưa hợp lệ: {pwErr}", $"Invalid default password: {pwErr}");
                if (rows != null && rows.Any())
                {
                    await EnrichStudentPreviewAsync(rows);
                    ViewBag.PreviewRows = rows;
                }
                return View("ImportStudents");
            }

            if (rows == null || !rows.Any())
            {
                ViewBag.Error = _lang.T("Không có dữ liệu sinh viên để lưu!", "No student data to import!");
                return View("ImportStudents");
            }

            var selectedSet = (selectedIndices ?? new List<int>()).ToHashSet();
            if (!selectedSet.Any())
            {
                ViewBag.Error = _lang.T("Vui lòng chọn ít nhất 1 sinh viên để lưu!", "Please select at least one student to import!");
                await EnrichStudentPreviewAsync(rows);
                ViewBag.PreviewRows = rows;
                return View("ImportStudents");
            }

            var classCache = (await _context.Classes.ToListAsync())
                .ToDictionary(c => c.ClassCode.Trim(), c => c, StringComparer.OrdinalIgnoreCase);

            var userByUsername = (await _context.Users.ToListAsync())
                .GroupBy(u => u.Username.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var usedEmails = userByUsername.Values
                .Where(u => !string.IsNullOrWhiteSpace(u.SchoolEmail))
                .GroupBy(u => u.SchoolEmail!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

            var hashedPw = PasswordHelper.HashPassword(plainPw);
            var provisioned = new List<ProvisionedStudentAccount>();
            int createdClasses = 0, createdAccounts = 0, updatedAccounts = 0, skippedCount = 0;

            for (int i = 0; i < rows.Count; i++)
            {
                if (!selectedSet.Contains(i)) continue;

                var r = rows[i];
                var code = (r.StudentCode ?? string.Empty).Trim();
                var fullName = (r.FullName ?? string.Empty).Trim();
                var className = (r.ClassName ?? string.Empty).Trim();
                var email = string.IsNullOrWhiteSpace(r.Email) ? null : r.Email.Trim();

                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(className))
                {
                    skippedCount++;
                    continue;
                }

                // 1. Tự động tạo Lớp mới nếu chưa có trong hệ thống
                if (!classCache.TryGetValue(className, out var schoolClass))
                {
                    schoolClass = new SchoolClass
                    {
                        ClassCode = className,
                        Department = !string.IsNullOrWhiteSpace(r.Department)
                            ? r.Department.Trim()
                            : (string.IsNullOrWhiteSpace(defaultDepartment) ? null : defaultDepartment.Trim())
                    };
                    _context.Classes.Add(schoolClass);
                    await _context.SaveChangesAsync();
                    classCache[schoolClass.ClassCode] = schoolClass;
                    createdClasses++;
                }

                // 2. Tạo mới hoặc cập nhật tài khoản Sinh viên
                if (userByUsername.TryGetValue(code, out var existingUser))
                {
                    if (string.Equals(duplicateMode, "update", StringComparison.OrdinalIgnoreCase) && existingUser.Role == "Student")
                    {
                        existingUser.FullName = fullName;
                        if (r.DateOfBirth.HasValue) existingUser.DateOfBirth = r.DateOfBirth.Value.Date;
                        if (!string.IsNullOrWhiteSpace(r.Gender)) existingUser.Gender = r.Gender.Trim();
                        if (!string.IsNullOrWhiteSpace(email) &&
                            (!usedEmails.TryGetValue(email, out var ownerId) || ownerId == existingUser.Id))
                        {
                            existingUser.SchoolEmail = email;
                            usedEmails[email] = existingUser.Id;
                        }
                        existingUser.ClassId = schoolClass.ClassId;
                        existingUser.ClassName = schoolClass.ClassCode;
                        updatedAccounts++;

                        provisioned.Add(new ProvisionedStudentAccount
                        {
                            Username = existingUser.Username,
                            FullName = existingUser.FullName ?? fullName,
                            DateOfBirth = existingUser.DateOfBirth?.ToString("dd/MM/yyyy"),
                            ClassName = schoolClass.ClassCode,
                            Email = existingUser.SchoolEmail,
                            InitialPassword = _lang.T("(Giữ MK hiện tại)", "(Keep existing)"),
                            ActionStatus = "Updated"
                        });
                    }
                    else
                    {
                        skippedCount++;
                        provisioned.Add(new ProvisionedStudentAccount
                        {
                            Username = existingUser.Username,
                            FullName = existingUser.FullName ?? fullName,
                            DateOfBirth = existingUser.DateOfBirth?.ToString("dd/MM/yyyy"),
                            ClassName = existingUser.ClassName ?? className,
                            Email = existingUser.SchoolEmail,
                            InitialPassword = "-",
                            ActionStatus = "Skipped"
                        });
                    }
                    continue;
                }

                string? safeEmail = null;
                if (!string.IsNullOrWhiteSpace(email) && !usedEmails.ContainsKey(email))
                {
                    safeEmail = email;
                }

                var newStudent = new User
                {
                    Username = code,
                    Password = hashedPw,
                    Role = "Student",
                    FullName = fullName,
                    DateOfBirth = r.DateOfBirth?.Date,
                    Gender = string.IsNullOrWhiteSpace(r.Gender) ? null : r.Gender.Trim(),
                    SchoolEmail = safeEmail,
                    ClassId = schoolClass.ClassId,
                    ClassName = schoolClass.ClassCode,
                    MustChangePassword = mustChangePassword
                };

                _context.Users.Add(newStudent);
                userByUsername[code] = newStudent;
                if (safeEmail != null) usedEmails[safeEmail] = -1;
                createdAccounts++;

                provisioned.Add(new ProvisionedStudentAccount
                {
                    Username = code,
                    FullName = fullName,
                    DateOfBirth = r.DateOfBirth?.ToString("dd/MM/yyyy"),
                    ClassName = schoolClass.ClassCode,
                    Email = safeEmail,
                    InitialPassword = plainPw,
                    ActionStatus = "Created"
                });
            }

            await _context.SaveChangesAsync();

            ViewBag.ImportCompleted = true;
            ViewBag.CreatedClassesCount = createdClasses;
            ViewBag.CreatedAccountsCount = createdAccounts;
            ViewBag.UpdatedAccountsCount = updatedAccounts;
            ViewBag.SkippedCount = skippedCount;
            ViewBag.ProvisionedAccounts = provisioned;
            ViewBag.ProvisionedJson = JsonSerializer.Serialize(provisioned);

            return View("ImportStudents");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ExportProvisionedAccounts(string? provisionedJson)
        {
            if (string.IsNullOrWhiteSpace(provisionedJson))
            {
                return RedirectToAction(nameof(ImportStudents));
            }

            List<ProvisionedStudentAccount> accounts;
            try
            {
                accounts = JsonSerializer.Deserialize<List<ProvisionedStudentAccount>>(provisionedJson)
                    ?? new List<ProvisionedStudentAccount>();
            }
            catch
            {
                return RedirectToAction(nameof(ImportStudents));
            }

            var bytes = _studentImport.BuildProvisionedAccountsExcel(accounts);
            var fileName = $"DanhSachTaiKhoanSV_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
