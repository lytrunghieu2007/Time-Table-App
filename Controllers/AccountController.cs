using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    public class AccountController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;

        public AccountController(TimetableContext context, LanguageService lang)
        {
            _context = context;
            _lang = lang;
        }

        private async Task LoadSchoolClassesAsync()
        {
            ViewBag.Classes = await _context.Classes
                .OrderBy(c => c.ClassCode)
                .ToListAsync();
        }

        // 1. ĐĂNG NHẬP (Hỗ trợ đăng nhập bằng Tên đăng nhập hoặc Email trường)
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string username, string password, string? returnUrl = null)
        {
            var identifier = (username ?? string.Empty).Trim();
            var hashedPassword = PasswordHelper.HashPassword(password ?? string.Empty);

            var user = await _context.Users
                .Include(u => u.SchoolClass)
                .FirstOrDefaultAsync(u =>
                    (u.Username.ToLower() == identifier.ToLower() ||
                     (u.SchoolEmail != null && u.SchoolEmail.ToLower() == identifier.ToLower()))
                    && u.Password == hashedPassword);

            if (user == null)
            {
                ViewBag.Error = _lang.T("Sai tên đăng nhập/email hoặc mật khẩu!", "Invalid username/email or password!");
                ViewBag.ReturnUrl = returnUrl;
                return View();
            }

            // Tự động đồng bộ ClassId nếu tài khoản sinh viên cũ chưa gắn ClassId
            if (user.Role == "Student" && user.ClassId == null && !string.IsNullOrWhiteSpace(user.ClassName))
            {
                var stRaw = user.ClassName.Trim();
                var stNorm = stRaw.Replace(',', '.');
                var allClasses = await _context.Classes.ToListAsync();
                var matched = allClasses.FirstOrDefault(c =>
                    string.Equals(c.ClassCode.Trim(), stRaw, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.ClassCode.Trim().Replace(',', '.'), stNorm, StringComparison.OrdinalIgnoreCase));

                if (matched != null)
                {
                    user.ClassId = matched.ClassId;
                    user.ClassName = matched.ClassCode;
                    user.SchoolClass = matched;
                    await _context.SaveChangesAsync();
                }
            }

            var effectiveClassName = user.SchoolClass?.ClassCode ?? user.ClassName ?? string.Empty;

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("FullName", string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName),
                new Claim("ClassName", effectiveClassName),
                new Claim("ClassId", user.ClassId?.ToString() ?? string.Empty),
                new Claim("TeacherId", user.TeacherId?.ToString() ?? string.Empty)
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            if (user.MustChangePassword)
            {
                TempData["Warning"] = _lang.T(
                    "Admin vừa cấp lại mật khẩu cho bạn. Vui lòng đổi sang mật khẩu mới của riêng bạn!",
                    "Your password was reset by Admin. Please set a new personal password!"
                );
                return RedirectToAction(nameof(ChangePassword));
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return RedirectToAction("Index", "Schedules");
        }

        // 2. ĐĂNG KÝ TÀI KHOẢN SINH VIÊN (Họ tên, Ngày sinh, Giới tính, Email trường, Chọn Lớp có tìm kiếm, MK 2 lần + Hoa không dấu)
        [HttpGet]
        public async Task<IActionResult> Register()
        {
            await LoadSchoolClassesAsync();
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(
            string fullName,
            DateTime? dateOfBirth,
            string gender,
            string schoolEmail,
            int? classId,
            string username,
            string password,
            string confirmPassword)
        {
            fullName = (fullName ?? string.Empty).Trim();
            schoolEmail = (schoolEmail ?? string.Empty).Trim();
            username = (username ?? string.Empty).Trim();

            ViewBag.FullName = fullName;
            ViewBag.DateOfBirth = dateOfBirth?.ToString("yyyy-MM-dd");
            ViewBag.Gender = gender;
            ViewBag.SchoolEmail = schoolEmail;
            ViewBag.ClassId = classId;
            ViewBag.Username = username;

            if (string.IsNullOrWhiteSpace(fullName))
            {
                ViewBag.Error = _lang.T("Vui lòng nhập họ và tên!", "Please enter your full name!");
                await LoadSchoolClassesAsync();
                return View();
            }

            if (!dateOfBirth.HasValue)
            {
                ViewBag.Error = _lang.T("Vui lòng chọn ngày tháng năm sinh!", "Please select your date of birth!");
                await LoadSchoolClassesAsync();
                return View();
            }

            if (string.IsNullOrWhiteSpace(schoolEmail) || !schoolEmail.Contains('@'))
            {
                ViewBag.Error = _lang.T("Vui lòng nhập email trường hợp lệ!", "Please enter a valid school email!");
                await LoadSchoolClassesAsync();
                return View();
            }

            if (!classId.HasValue)
            {
                ViewBag.Error = _lang.T("Vui lòng chọn lớp học từ danh sách của trường!", "Please select your class from the school list!");
                await LoadSchoolClassesAsync();
                return View();
            }

            var selectedClass = await _context.Classes.FindAsync(classId.Value);
            if (selectedClass == null)
            {
                ViewBag.Error = _lang.T("Lớp học đã chọn không tồn tại!", "Selected class does not exist!");
                await LoadSchoolClassesAsync();
                return View();
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                username = schoolEmail;
            }

            var pwError = PasswordHelper.ValidatePassword(password, confirmPassword, _lang);
            if (pwError != null)
            {
                ViewBag.Error = pwError;
                await LoadSchoolClassesAsync();
                return View();
            }

            if (await _context.Users.AnyAsync(u => u.Username.ToLower() == username.ToLower()))
            {
                ViewBag.Error = _lang.T("Tên đăng nhập này đã tồn tại!", "This username is already taken!");
                await LoadSchoolClassesAsync();
                return View();
            }

            if (await _context.Users.AnyAsync(u => u.SchoolEmail != null && u.SchoolEmail.ToLower() == schoolEmail.ToLower()))
            {
                ViewBag.Error = _lang.T("Email này đã được đăng ký!", "This email is already registered!");
                await LoadSchoolClassesAsync();
                return View();
            }

            var student = new User
            {
                Username = username,
                FullName = fullName,
                DateOfBirth = dateOfBirth.Value.Date,
                Gender = string.IsNullOrWhiteSpace(gender) ? "Nam" : gender,
                SchoolEmail = schoolEmail,
                ClassId = selectedClass.ClassId,
                ClassName = selectedClass.ClassCode,
                Role = "Student",
                Password = PasswordHelper.HashPassword(password),
                MustChangePassword = false
            };

            _context.Users.Add(student);
            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T(
                $"Đăng ký thành công tài khoản sinh viên {student.FullName} (Lớp {selectedClass.ClassCode})! Vui lòng đăng nhập.",
                $"Registered student {student.FullName} (Class {selectedClass.ClassCode}) successfully! Please log in."
            );
            return RedirectToAction(nameof(Login));
        }

        // 3. QUÊN MẬT KHẨU -> GỬI THÔNG BÁO ĐẾN ADMIN
        [HttpGet]
        public IActionResult ForgotPassword()
        {
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(string identifier)
        {
            identifier = (identifier ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(identifier))
            {
                ViewBag.Error = _lang.T("Vui lòng nhập Tên đăng nhập hoặc Email trường!", "Please enter your Username or School Email!");
                return View();
            }

            var user = await _context.Users.FirstOrDefaultAsync(u =>
                u.Username.ToLower() == identifier.ToLower() ||
                (u.SchoolEmail != null && u.SchoolEmail.ToLower() == identifier.ToLower()));

            if (user == null)
            {
                ViewBag.Error = _lang.T("Không tìm thấy tài khoản khớp với thông tin đã nhập!", "No account found matching the entered information!");
                return View();
            }

            if (user.Role == "Admin")
            {
                ViewBag.Error = _lang.T("Tài khoản Admin không sử dụng chức năng này!", "Admin accounts cannot use this request form!");
                return View();
            }

            var req = new PasswordResetRequest
            {
                UserId = user.Id,
                RequestedIdentifier = identifier,
                Status = "Pending",
                RequestedAt = DateTime.Now
            };
            _context.PasswordResetRequests.Add(req);

            // Gửi thông báo đến tất cả tài khoản Admin
            var admins = await _context.Users.Where(u => u.Role == "Admin").ToListAsync();
            foreach (var admin in admins)
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = admin.Id,
                    Title = "Yêu cầu cấp lại mật khẩu",
                    Message = $"{user.Role} {user.FullName ?? user.Username} ({user.SchoolEmail ?? user.Username}) yêu cầu reset mật khẩu.",
                    Type = "PasswordReset",
                    RelatedUrl = "/Account/ResetPasswordRequests",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T(
                "Đã gửi yêu cầu cấp lại mật khẩu đến Admin! Vui lòng liên hệ Admin để nhận mật khẩu mới.",
                "Password reset request sent to Admin! Please contact Admin to receive your new password."
            );
            return RedirectToAction(nameof(Login));
        }

        // 4. ADMIN XEM & RESET MẬT KHẨU CHO GV / SV
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> ResetPasswordRequests()
        {
            var list = await _context.PasswordResetRequests
                .Include(r => r.User)
                .OrderBy(r => r.Status == "Pending" ? 0 : 1)
                .ThenByDescending(r => r.RequestedAt)
                .ToListAsync();
            return View(list);
        }

        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessResetPassword(int requestId, string? customPassword)
        {
            var req = await _context.PasswordResetRequests
                .Include(r => r.User)
                .FirstOrDefaultAsync(r => r.Id == requestId);

            if (req == null || req.User == null) return NotFound();

            string newPlainPassword;
            if (!string.IsNullOrWhiteSpace(customPassword))
            {
                var err = PasswordHelper.ValidatePassword(customPassword, customPassword, _lang);
                if (err != null)
                {
                    TempData["Error"] = err;
                    return RedirectToAction(nameof(ResetPasswordRequests));
                }
                newPlainPassword = customPassword;
            }
            else
            {
                newPlainPassword = PasswordHelper.GetDefaultResetPassword(req.User.Role);
            }

            req.User.Password = PasswordHelper.HashPassword(newPlainPassword);
            req.User.MustChangePassword = true;
            req.Status = "Completed";
            req.HandledAt = DateTime.Now;
            if (int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId))
            {
                req.HandledByAdminId = adminId;
            }
            req.AdminNote = $"Reset lúc {DateTime.Now:dd/MM/yyyy HH:mm}";

            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T(
                $"Đã reset mật khẩu cho {req.User.FullName ?? req.User.Username} ({req.User.Username}) thành: {newPlainPassword}",
                $"Password reset for {req.User.FullName ?? req.User.Username} ({req.User.Username}) to: {newPlainPassword}"
            );
            return RedirectToAction(nameof(ResetPasswordRequests));
        }

        // 5. ĐỔI MẬT KHẨU CÁ NHÂN
        [Authorize]
        [HttpGet]
        public IActionResult ChangePassword()
        {
            return View();
        }

        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmPassword)
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return RedirectToAction(nameof(Login));
            }

            var user = await _context.Users.FindAsync(userId);
            if (user == null) return RedirectToAction(nameof(Login));

            if (user.Password != PasswordHelper.HashPassword(currentPassword ?? string.Empty))
            {
                ViewBag.Error = _lang.T("Mật khẩu hiện tại không đúng!", "Current password is incorrect!");
                return View();
            }

            var pwErr = PasswordHelper.ValidatePassword(newPassword, confirmPassword, _lang);
            if (pwErr != null)
            {
                ViewBag.Error = pwErr;
                return View();
            }

            user.Password = PasswordHelper.HashPassword(newPassword);
            user.MustChangePassword = false;
            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T("Đổi mật khẩu thành công!", "Password changed successfully!");
            return RedirectToAction("Index", "Schedules");
        }

        // 5b. TRANG CÁ NHÂN & THÔNG TIN LỚP HỌC (Dành cho tất cả tài khoản đã đăng nhập)
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Profile()
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return RedirectToAction(nameof(Login));
            }

            var user = await _context.Users
                .Include(u => u.SchoolClass)
                    .ThenInclude(c => c!.HomeroomTeacher)
                .Include(u => u.Teacher)
                    .ThenInclude(t => t!.TeacherSubjects)
                        .ThenInclude(ts => ts.Subject)
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null)
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return RedirectToAction(nameof(Login));
            }

            var vm = new UserProfileViewModel
            {
                CurrentUser = user,
                UpcomingPersonalEventCount = await _context.PersonalEvents
                    .CountAsync(e => e.UserId == user.Id && e.TargetDate >= DateTime.Today)
            };

            if (user.Role == "Student")
            {
                SchoolClass? studentClass = user.SchoolClass;
                if (studentClass == null && !string.IsNullOrWhiteSpace(user.ClassName))
                {
                    var classNameLower = user.ClassName.Trim().ToLower();
                    studentClass = await _context.Classes
                        .Include(c => c.HomeroomTeacher)
                        .FirstOrDefaultAsync(c => c.ClassCode.ToLower() == classNameLower);
                }

                vm.StudentClass = studentClass;

                var effectiveClassCode = (studentClass?.ClassCode ?? user.ClassName ?? string.Empty).Trim();
                if (studentClass != null)
                {
                    var codeLower = studentClass.ClassCode.ToLower();
                    vm.Classmates = await _context.Users
                        .Where(u => u.Role == "Student" &&
                                    (u.ClassId == studentClass.ClassId ||
                                     (u.ClassName != null && u.ClassName.ToLower() == codeLower)))
                        .OrderBy(u => u.FullName ?? u.Username)
                        .ToListAsync();

                    if (studentClass.MonitorUserId.HasValue)
                    {
                        vm.ClassMonitor = vm.Classmates.FirstOrDefault(u => u.Id == studentClass.MonitorUserId.Value)
                            ?? await _context.Users.FindAsync(studentClass.MonitorUserId.Value);
                        vm.IsMonitor = studentClass.MonitorUserId.Value == user.Id;
                    }

                    if (studentClass.SecretaryUserId.HasValue)
                    {
                        vm.ClassSecretary = vm.Classmates.FirstOrDefault(u => u.Id == studentClass.SecretaryUserId.Value)
                            ?? await _context.Users.FindAsync(studentClass.SecretaryUserId.Value);
                        vm.IsSecretary = studentClass.SecretaryUserId.Value == user.Id;
                    }
                }

                if (!string.IsNullOrWhiteSpace(effectiveClassCode))
                {
                    var allSchedules = await _context.Schedules
                        .Include(s => s.Subject)
                        .Include(s => s.Teacher)
                        .ToListAsync();

                    var classSchedules = allSchedules
                        .Where(s => s.GetClassList().Any(c => string.Equals(c, effectiveClassCode, StringComparison.OrdinalIgnoreCase)))
                        .ToList();

                    vm.ClassSubjects = classSchedules
                        .Where(s => s.Subject != null)
                        .GroupBy(s => s.SubjectId)
                        .Select(g =>
                        {
                            var subj = g.First().Subject!;
                            return new ProfileSubjectTeacherItem
                            {
                                SubjectCode = subj.SubjectCode,
                                SubjectName = subj.SubjectName,
                                Credits = subj.Credits,
                                TeacherNames = g.Where(x => x.Teacher != null)
                                    .Select(x => x.Teacher!.FullName)
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .OrderBy(n => n)
                                    .ToList()
                            };
                        })
                        .OrderBy(x => x.SubjectName)
                        .ToList();
                }
            }
            else if (user.Role == "Teacher" && user.Teacher != null)
            {
                var teacher = user.Teacher;
                vm.TeacherProfile = teacher;

                vm.AssignedSubjects = teacher.TeacherSubjects
                    .Where(ts => ts.Subject != null)
                    .Select(ts => ts.Subject!)
                    .OrderBy(s => s.SubjectName)
                    .ToList();

                var teacherSchedules = await _context.Schedules
                    .Include(s => s.Subject)
                    .Where(s => s.TeacherId == teacher.TeacherId)
                    .ToListAsync();

                if (!vm.AssignedSubjects.Any())
                {
                    vm.AssignedSubjects = teacherSchedules
                        .Where(s => s.Subject != null)
                        .Select(s => s.Subject!)
                        .DistinctBy(s => s.SubjectId)
                        .OrderBy(s => s.SubjectName)
                        .ToList();
                }

                vm.ClassesTaught = teacherSchedules
                    .SelectMany(s => s.GetClassList())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => c)
                    .ToList();

                var regularSchedules = teacherSchedules.Where(s => s.ScheduleType != "Makeup").ToList();
                vm.WeeklyScheduleSessions = regularSchedules.Count;
                vm.WeeklyTotalPeriods = regularSchedules.Sum(s => Math.Max(1, s.EndPeriod - s.StartPeriod + 1));

                vm.PendingMakeupCount = await _context.MakeupRequests
                    .CountAsync(m => m.TeacherId == teacher.TeacherId && m.Status == "Pending");

                var homeroomClasses = await _context.Classes
                    .Where(c => c.HomeroomTeacherId == teacher.TeacherId)
                    .OrderBy(c => c.ClassCode)
                    .ToListAsync();

                if (homeroomClasses.Any())
                {
                    var allStudents = await _context.Users
                        .Where(u => u.Role == "Student")
                        .ToListAsync();

                    foreach (var cls in homeroomClasses)
                    {
                        var clsStudents = allStudents.Where(u =>
                            u.ClassId == cls.ClassId ||
                            (u.ClassName != null && string.Equals(u.ClassName.Trim(), cls.ClassCode, StringComparison.OrdinalIgnoreCase))
                        ).ToList();

                        var monitor = cls.MonitorUserId.HasValue
                            ? allStudents.FirstOrDefault(u => u.Id == cls.MonitorUserId.Value)
                            : null;
                        var secretary = cls.SecretaryUserId.HasValue
                            ? allStudents.FirstOrDefault(u => u.Id == cls.SecretaryUserId.Value)
                            : null;

                        vm.HomeroomClasses.Add(new HomeroomClassSummary
                        {
                            ClassId = cls.ClassId,
                            ClassCode = cls.ClassCode,
                            Department = cls.Department,
                            StudentCount = clsStudents.Count,
                            MonitorName = monitor?.FullName ?? monitor?.Username,
                            SecretaryName = secretary?.FullName ?? secretary?.Username
                        });
                    }
                }
            }
            else if (user.Role == "Admin")
            {
                vm.TotalClasses = await _context.Classes.CountAsync();
                vm.TotalStudents = await _context.Users.CountAsync(u => u.Role == "Student");
                vm.TotalTeachers = await _context.Teachers.CountAsync();
                vm.TotalSubjects = await _context.Subjects.CountAsync();
                vm.TotalRooms = await _context.Rooms.CountAsync();
                vm.TotalPendingMakeup = await _context.MakeupRequests.CountAsync(m => m.Status == "Pending");
                vm.TotalPendingActivities = await _context.ClassActivityRequests.CountAsync(a => a.Status == "Pending");
                vm.TotalPendingPasswordResets = await _context.PasswordResetRequests.CountAsync(p => p.Status == "Pending");
            }

            return View(vm);
        }

        // 5c. CẬP NHẬT THÔNG TIN CÁ NHÂN
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateProfile(string fullName, DateTime? dateOfBirth, string? gender, string? schoolEmail)
        {
            if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return RedirectToAction(nameof(Login));
            }

            var user = await _context.Users
                .Include(u => u.SchoolClass)
                .Include(u => u.Teacher)
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null) return RedirectToAction(nameof(Login));

            fullName = (fullName ?? string.Empty).Trim();
            schoolEmail = (schoolEmail ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(fullName))
            {
                TempData["Error"] = _lang.T("Họ và tên không được để trống!", "Full name cannot be empty!");
                return RedirectToAction(nameof(Profile));
            }

            if (!string.IsNullOrWhiteSpace(schoolEmail))
            {
                if (!schoolEmail.Contains('@'))
                {
                    TempData["Error"] = _lang.T("Email không hợp lệ!", "Invalid email address!");
                    return RedirectToAction(nameof(Profile));
                }

                var emailLower = schoolEmail.ToLower();
                var emailTaken = await _context.Users.AnyAsync(u =>
                    u.Id != user.Id &&
                    ((u.SchoolEmail != null && u.SchoolEmail.ToLower() == emailLower) ||
                     u.Username.ToLower() == emailLower));

                if (emailTaken)
                {
                    TempData["Error"] = _lang.T("Email này đã được sử dụng bởi tài khoản khác!", "This email is already in use by another account!");
                    return RedirectToAction(nameof(Profile));
                }
            }

            user.FullName = fullName;
            user.DateOfBirth = dateOfBirth?.Date;
            user.Gender = string.IsNullOrWhiteSpace(gender) ? user.Gender : gender;
            user.SchoolEmail = string.IsNullOrWhiteSpace(schoolEmail) ? null : schoolEmail;

            // Đồng bộ hồ sơ Giảng viên nếu đây là tài khoản Giảng viên
            if (user.Role == "Teacher" && user.Teacher != null)
            {
                user.Teacher.FullName = fullName;
                user.Teacher.DateOfBirth = dateOfBirth?.Date;
                if (!string.IsNullOrWhiteSpace(schoolEmail))
                {
                    user.Teacher.Email = schoolEmail;
                }
            }

            await _context.SaveChangesAsync();

            // Làm mới Cookie đăng nhập để tên hiển thị trên thanh điều hướng cập nhật ngay lập tức
            var effectiveClassName = user.SchoolClass?.ClassCode ?? user.ClassName ?? string.Empty;
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("FullName", string.IsNullOrWhiteSpace(user.FullName) ? user.Username : user.FullName),
                new Claim("ClassName", effectiveClassName),
                new Claim("ClassId", user.ClassId?.ToString() ?? string.Empty),
                new Claim("TeacherId", user.TeacherId?.ToString() ?? string.Empty)
            };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            TempData["Success"] = _lang.T("Đã cập nhật thông tin cá nhân thành công!", "Personal profile updated successfully!");
            return RedirectToAction(nameof(Profile));
        }

        // 6. ĐĂNG XUẤT
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        // 7. KHÔNG ĐỦ QUYỀN
        public IActionResult AccessDenied(string? returnUrl = null)
        {
            TempData["AdminRequired"] = _lang.T(
                "Bạn không có quyền truy cập chức năng này. Vui lòng đăng nhập bằng tài khoản phù hợp!",
                "You do not have permission to access this feature. Please log in with an authorized account!"
            );
            return RedirectToAction(nameof(Login), new { returnUrl });
        }
    }
}
