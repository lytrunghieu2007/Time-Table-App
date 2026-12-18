using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

public class TeachersController : Controller
{
    private readonly TimetableContext _context;
    private readonly LanguageService _lang;
    private readonly AuditLogService _audit;

    public TeachersController(TimetableContext context, LanguageService lang, AuditLogService audit)
    {
        _context = context;
        _lang = lang;
        _audit = audit;
    }

    // GET: TEACHERS (Tìm kiếm, lọc Khoa/Viện, Năm sinh & sắp xếp tên chuẩn A-B-C tiếng Việt)
    public async Task<IActionResult> Index(string? search, string? department, int? birthYear, string sortOrder = "name_asc")
    {
        var allTeachers = await _context.Teachers
            .Include(t => t.TeacherSubjects)
                .ThenInclude(ts => ts.Subject)
            .ToListAsync();

        var teacherUsers = await _context.Users
            .Where(u => u.Role == "Teacher" && u.TeacherId != null)
            .ToDictionaryAsync(u => u.TeacherId!.Value, u => u.Username);

        var homeroomMap = await _context.Classes
            .Where(c => c.HomeroomTeacherId != null)
            .GroupBy(c => c.HomeroomTeacherId!.Value)
            .ToDictionaryAsync(g => g.Key, g => string.Join(", ", g.Select(c => c.ClassCode)));

        // Danh sách tùy chọn cho bộ lọc (từ toàn bộ giảng viên)
        var departments = allTeachers
            .Where(t => !string.IsNullOrWhiteSpace(t.Department))
            .Select(t => t.Department.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var birthYears = allTeachers
            .Where(t => t.DateOfBirth.HasValue)
            .Select(t => t.DateOfBirth!.Value.Year)
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();

        IEnumerable<Teacher> filtered = allTeachers;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim();
            filtered = filtered.Where(t =>
                t.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Email.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Department.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (teacherUsers.TryGetValue(t.TeacherId, out var acc) && acc.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                t.TeacherSubjects.Any(ts => ts.Subject != null &&
                    (ts.Subject.SubjectName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     ts.Subject.SubjectCode.Contains(q, StringComparison.OrdinalIgnoreCase))));
        }

        if (!string.IsNullOrWhiteSpace(department))
        {
            var dep = department.Trim();
            filtered = filtered.Where(t => string.Equals(t.Department?.Trim(), dep, StringComparison.OrdinalIgnoreCase));
        }

        if (birthYear.HasValue)
        {
            if (birthYear.Value == -1)
            {
                filtered = filtered.Where(t => !t.DateOfBirth.HasValue);
            }
            else
            {
                filtered = filtered.Where(t => t.DateOfBirth.HasValue && t.DateOfBirth.Value.Year == birthYear.Value);
            }
        }

        List<Teacher> result = sortOrder switch
        {
            "name_desc" => filtered.OrderByVietnameseName(descending: true),
            "year_asc" => filtered
                .OrderBy(t => t.DateOfBirth.HasValue ? 0 : 1)
                .ThenBy(t => t.DateOfBirth)
                .ThenBy(t => t.FullName, VietnameseNameComparer.Instance)
                .ToList(),
            "year_desc" => filtered
                .OrderBy(t => t.DateOfBirth.HasValue ? 0 : 1)
                .ThenByDescending(t => t.DateOfBirth)
                .ThenBy(t => t.FullName, VietnameseNameComparer.Instance)
                .ToList(),
            _ => filtered.OrderByVietnameseName(descending: false)
        };

        ViewBag.TeacherAccounts = teacherUsers;
        ViewBag.HomeroomMap = homeroomMap;
        ViewBag.Departments = departments;
        ViewBag.BirthYears = birthYears;
        ViewBag.Search = search;
        ViewBag.SelectedDepartment = department;
        ViewBag.SelectedBirthYear = birthYear;
        ViewBag.SortOrder = sortOrder;
        ViewBag.TotalCount = allTeachers.Count;
        ViewBag.FilteredCount = result.Count;

        return View(result);
    }

    // GET: TEACHERS/Details/5
    public async Task<IActionResult> Details(int? id)
    {
        if (id == null) return NotFound();

        var teacher = await _context.Teachers
            .Include(t => t.TeacherSubjects)
                .ThenInclude(ts => ts.Subject)
            .FirstOrDefaultAsync(m => m.TeacherId == id);
        if (teacher == null) return NotFound();

        ViewBag.LinkedUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == teacher.TeacherId);
        ViewBag.HomeroomClasses = await _context.Classes
            .Where(c => c.HomeroomTeacherId == teacher.TeacherId)
            .OrderBy(c => c.ClassCode)
            .ToListAsync();
        return View(teacher);
    }

    // GET: TEACHERS/Create (Admin tạo Giảng viên + Tài khoản đăng nhập + Phân công môn dạy)
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create()
    {
        ViewBag.AllSubjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
        return View();
    }

    // POST: TEACHERS/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create(
        [Bind("TeacherId,FullName,DateOfBirth,Email,Department")] Teacher teacher,
        string? password,
        string? confirmPassword,
        List<int>? selectedSubjectIds)
    {
        teacher.FullName = (teacher.FullName ?? string.Empty).Trim();
        teacher.Email = (teacher.Email ?? string.Empty).Trim();
        teacher.Department = (teacher.Department ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(teacher.Email) || !teacher.Email.Contains('@'))
        {
            ModelState.AddModelError("Email", _lang.T("Vui lòng nhập email hợp lệ để tạo tài khoản giảng viên!", "Please enter a valid email for the lecturer account!"));
        }

        var pwError = PasswordHelper.ValidatePassword(password, confirmPassword, _lang);
        if (pwError != null)
        {
            ModelState.AddModelError(string.Empty, pwError);
        }

        if (await _context.Users.AnyAsync(u => u.Username.ToLower() == teacher.Email.ToLower() || (u.SchoolEmail != null && u.SchoolEmail.ToLower() == teacher.Email.ToLower())))
        {
            ModelState.AddModelError("Email", _lang.T("Email này đã được dùng cho một tài khoản khác!", "This email is already used by another account!"));
        }

        if (ModelState.IsValid)
        {
            _context.Add(teacher);
            await _context.SaveChangesAsync();

            var userAccount = new User
            {
                Username = teacher.Email,
                FullName = teacher.FullName,
                DateOfBirth = teacher.DateOfBirth,
                SchoolEmail = teacher.Email,
                Role = "Teacher",
                TeacherId = teacher.TeacherId,
                Password = PasswordHelper.HashPassword(password!),
                MustChangePassword = false
            };
            _context.Users.Add(userAccount);

            if (selectedSubjectIds != null)
            {
                foreach (var sid in selectedSubjectIds.Distinct())
                {
                    _context.TeacherSubjects.Add(new TeacherSubject
                    {
                        TeacherId = teacher.TeacherId,
                        SubjectId = sid
                    });
                }
            }

            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T(
                $"Đã thêm giảng viên {teacher.FullName} và tạo tài khoản đăng nhập ({teacher.Email})!",
                $"Added lecturer {teacher.FullName} and created login account ({teacher.Email})!"
            );
            return RedirectToAction(nameof(Index));
        }

        ViewBag.AllSubjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
        ViewBag.SelectedSubjectIds = selectedSubjectIds ?? new List<int>();
        return View(teacher);
    }

    // POST: Admin cấp tài khoản cho giảng viên cũ chưa có tài khoản
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CreateAccountForExisting(int teacherId, string password, string confirmPassword)
    {
        var teacher = await _context.Teachers.FindAsync(teacherId);
        if (teacher == null) return NotFound();

        if (await _context.Users.AnyAsync(u => u.TeacherId == teacherId))
        {
            TempData["Error"] = _lang.T("Giảng viên này đã có tài khoản!", "This lecturer already has an account!");
            return RedirectToAction(nameof(Index));
        }

        var pwErr = PasswordHelper.ValidatePassword(password, confirmPassword, _lang);
        if (pwErr != null)
        {
            TempData["Error"] = pwErr;
            return RedirectToAction(nameof(Index));
        }

        var loginName = string.IsNullOrWhiteSpace(teacher.Email) ? $"gv{teacher.TeacherId}" : teacher.Email.Trim();
        if (await _context.Users.AnyAsync(u => u.Username.ToLower() == loginName.ToLower()))
        {
            TempData["Error"] = _lang.T("Tên đăng nhập/Email này đã tồn tại!", "This username/email already exists!");
            return RedirectToAction(nameof(Index));
        }

        _context.Users.Add(new User
        {
            Username = loginName,
            FullName = teacher.FullName,
            DateOfBirth = teacher.DateOfBirth,
            SchoolEmail = teacher.Email,
            Role = "Teacher",
            TeacherId = teacher.TeacherId,
            Password = PasswordHelper.HashPassword(password)
        });
        await _context.SaveChangesAsync();

        TempData["Success"] = _lang.T($"Đã tạo tài khoản ({loginName}) cho giảng viên {teacher.FullName}!", $"Created account ({loginName}) for lecturer {teacher.FullName}!");
        return RedirectToAction(nameof(Index));
    }

    // GET: TEACHERS/Edit/5
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(int? id)
    {
        if (id == null) return NotFound();

        var teacher = await _context.Teachers
            .Include(t => t.TeacherSubjects)
            .FirstOrDefaultAsync(t => t.TeacherId == id);
        if (teacher == null) return NotFound();

        ViewBag.AllSubjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
        ViewBag.SelectedSubjectIds = teacher.TeacherSubjects.Select(ts => ts.SubjectId).ToList();
        return View(teacher);
    }

    // POST: TEACHERS/Edit/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Edit(int? id, [Bind("TeacherId,FullName,DateOfBirth,Email,Department")] Teacher teacher, List<int>? selectedSubjectIds)
    {
        if (id != teacher.TeacherId) return NotFound();

        if (ModelState.IsValid)
        {
            try
            {
                _context.Update(teacher);

                var linkedUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == teacher.TeacherId);
                if (linkedUser != null)
                {
                    linkedUser.FullName = teacher.FullName;
                    linkedUser.DateOfBirth = teacher.DateOfBirth;
                    linkedUser.SchoolEmail = teacher.Email;
                }

                // Cập nhật lại các môn giảng viên này phụ trách
                var oldLinks = await _context.TeacherSubjects
                    .Where(ts => ts.TeacherId == teacher.TeacherId)
                    .ToListAsync();
                _context.TeacherSubjects.RemoveRange(oldLinks);

                if (selectedSubjectIds != null)
                {
                    foreach (var sid in selectedSubjectIds.Distinct())
                    {
                        _context.TeacherSubjects.Add(new TeacherSubject
                        {
                            TeacherId = teacher.TeacherId,
                            SubjectId = sid
                        });
                    }
                }

                await _context.SaveChangesAsync();
                await _audit.LogAsync("UpdateTeacherProfile", "Teacher", teacher.TeacherId.ToString(),
                    $"Admin cập nhật hồ sơ Giảng viên {teacher.FullName} (Email: {teacher.Email}, Khoa/Viện: {teacher.Department}).");
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!TeacherExists(teacher.TeacherId)) return NotFound();
                throw;
            }
            return RedirectToAction(nameof(Index));
        }

        ViewBag.AllSubjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
        ViewBag.SelectedSubjectIds = selectedSubjectIds ?? new List<int>();
        return View(teacher);
    }

    // GET: TEACHERS/Delete/5
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(int? id)
    {
        if (id == null) return NotFound();

        var teacher = await _context.Teachers.FirstOrDefaultAsync(m => m.TeacherId == id);
        if (teacher == null) return NotFound();

        return View(teacher);
    }

    // POST: TEACHERS/Delete/5
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> DeleteConfirmed(int? id)
    {
        var teacher = await _context.Teachers.FindAsync(id);
        if (teacher != null)
        {
            var linkedUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == teacher.TeacherId);
            if (linkedUser != null)
            {
                _context.Users.Remove(linkedUser);
            }
            _context.Teachers.Remove(teacher);
        }

        await _context.SaveChangesAsync();
        return RedirectToAction(nameof(Index));
    }

    private bool TeacherExists(int? id)
    {
        return _context.Teachers.Any(e => e.TeacherId == id);
    }
}
