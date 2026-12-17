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

    public TeachersController(TimetableContext context, LanguageService lang)
    {
        _context = context;
        _lang = lang;
    }

    // GET: TEACHERS (Kèm danh sách Môn giảng dạy & Lớp chủ nhiệm)
    public async Task<IActionResult> Index()
    {
        var teachers = await _context.Teachers
            .Include(t => t.TeacherSubjects)
                .ThenInclude(ts => ts.Subject)
            .OrderBy(t => t.FullName)
            .ToListAsync();

        var teacherUsers = await _context.Users
            .Where(u => u.Role == "Teacher" && u.TeacherId != null)
            .ToDictionaryAsync(u => u.TeacherId!.Value, u => u.Username);

        var homeroomMap = await _context.Classes
            .Where(c => c.HomeroomTeacherId != null)
            .GroupBy(c => c.HomeroomTeacherId!.Value)
            .ToDictionaryAsync(g => g.Key, g => string.Join(", ", g.Select(c => c.ClassCode)));

        ViewBag.TeacherAccounts = teacherUsers;
        ViewBag.HomeroomMap = homeroomMap;
        return View(teachers);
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
