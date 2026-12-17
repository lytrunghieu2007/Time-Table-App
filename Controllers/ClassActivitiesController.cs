using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    [Authorize]
    public class ClassActivitiesController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly AiMediaExtractService _mediaExtract;

        public ClassActivitiesController(TimetableContext context, LanguageService lang, AiMediaExtractService mediaExtract)
        {
            _context = context;
            _lang = lang;
            _mediaExtract = mediaExtract;
        }

        private int GetUserId()
        {
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id);
            return id;
        }

        private static int ToVnDayOfWeek(DateTime date)
        {
            return date.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)date.DayOfWeek + 1;
        }

        private async Task<SchoolClass?> GetLeaderClassAsync(int userId)
        {
            return await _context.Classes
                .Include(c => c.HomeroomTeacher)
                .FirstOrDefaultAsync(c => c.MonitorUserId == userId || c.SecretaryUserId == userId);
        }

        private async Task<List<SchoolClass>> GetAuthorizedClassesForCreateAsync()
        {
            var userId = GetUserId();
            if (User.IsInRole("Admin"))
            {
                return await _context.Classes
                    .Include(c => c.HomeroomTeacher)
                    .OrderBy(c => c.ClassCode)
                    .ToListAsync();
            }

            if (User.IsInRole("Teacher"))
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                if (teacherId <= 0) return new List<SchoolClass>();
                return await _context.Classes
                    .Include(c => c.HomeroomTeacher)
                    .Where(c => c.HomeroomTeacherId == teacherId)
                    .OrderBy(c => c.ClassCode)
                    .ToListAsync();
            }

            if (User.IsInRole("Student"))
            {
                var leaderClass = await GetLeaderClassAsync(userId);
                return leaderClass != null ? new List<SchoolClass> { leaderClass } : new List<SchoolClass>();
            }

            return new List<SchoolClass>();
        }

        private async Task<List<User>> GetStudentsOfClassAsync(int classId, string classCode)
        {
            var codeLower = classCode.Trim().ToLower();
            return await _context.Users
                .Where(u => u.Role == "Student" &&
                            (u.ClassId == classId ||
                             (u.ClassName != null && u.ClassName.ToLower() == codeLower)))
                .OrderBy(u => u.FullName ?? u.Username)
                .ToListAsync();
        }

        private string ResolvePosterRoleLabel(SchoolClass targetClass, int userId)
        {
            if (User.IsInRole("Admin")) return "Admin";
            if (User.IsInRole("Teacher")) return "GVCN";
            if (targetClass.MonitorUserId == userId && targetClass.SecretaryUserId == userId) return "Lớp trưởng / Bí thư";
            if (targetClass.MonitorUserId == userId) return "Lớp trưởng";
            if (targetClass.SecretaryUserId == userId) return "Bí thư";
            return "Cán bộ lớp";
        }

        // 1. DANH SÁCH HOẠT ĐỘNG NGOÀI GIỜ CỦA LỚP
        public async Task<IActionResult> Index()
        {
            var userId = GetUserId();
            bool isAdmin = User.IsInRole("Admin");
            bool isTeacher = User.IsInRole("Teacher");
            bool isStudent = User.IsInRole("Student");

            var query = _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .Include(a => a.Room)
                .Include(a => a.CreatedByUser)
                .AsQueryable();

            bool isLeader = false;
            var managedClassIds = new List<int>();

            if (isStudent)
            {
                int.TryParse(User.FindFirstValue("ClassId"), out var classId);
                var leaderClass = await GetLeaderClassAsync(userId);
                isLeader = leaderClass != null;
                if (leaderClass != null) managedClassIds.Add(leaderClass.ClassId);

                if (classId > 0)
                {
                    query = query.Where(a => a.ClassId == classId);
                }
                else if (leaderClass != null)
                {
                    query = query.Where(a => a.ClassId == leaderClass.ClassId);
                }
                else
                {
                    query = query.Where(a => false);
                }
            }
            else if (isTeacher)
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                managedClassIds = await _context.Classes
                    .Where(c => c.HomeroomTeacherId == teacherId)
                    .Select(c => c.ClassId)
                    .ToListAsync();
                query = query.Where(a => managedClassIds.Contains(a.ClassId));
            }
            else if (isAdmin)
            {
                managedClassIds = await _context.Classes.Select(c => c.ClassId).ToListAsync();
            }

            var list = await query
                .OrderByDescending(a => a.TargetDate)
                .ThenByDescending(a => a.CreatedAt)
                .ToListAsync();

            // Sinh viên bình thường (không phải cán bộ lớp) chỉ thấy hoạt động toàn lớp hoặc hoạt động có tên mình tham gia
            if (isStudent && !isLeader)
            {
                list = list.Where(a => a.Status == "Approved" && a.IsStudentIncluded(userId)).ToList();
            }

            var allParticipantIds = list
                .SelectMany(a => a.GetParticipantUserIdList())
                .Distinct()
                .ToList();

            var userNameMap = allParticipantIds.Any()
                ? await _context.Users
                    .Where(u => allParticipantIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName)
                : new Dictionary<int, string>();

            bool canCreate = isAdmin || isLeader || (isTeacher && managedClassIds.Any());

            ViewBag.CanCreate = canCreate;
            ViewBag.IsLeader = isLeader;
            ViewBag.CanManage = canCreate;
            ViewBag.ManagedClassIds = managedClassIds;
            ViewBag.CurrentUserId = userId;
            ViewBag.ParticipantNameMap = userNameMap;

            return View(list);
        }

        // 2a. LỚP TRƯỞNG / BÍ THƯ / GVCN / ADMIN ĐĂNG KÝ HOẠT ĐỘNG (Hiệu lực ngay, không cần duyệt)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpGet]
        public async Task<IActionResult> Create(int? classId = null)
        {
            var allowedClasses = await GetAuthorizedClassesForCreateAsync();
            if (!allowedClasses.Any())
            {
                TempData["Error"] = _lang.T(
                    "Chỉ Lớp trưởng, Bí thư hoặc Giảng viên chủ nhiệm của lớp mới có quyền đăng ký hoạt động ngoài giờ!",
                    "Only Class Monitor, Secretary, or Homeroom Lecturer can register class activities!"
                );
                return RedirectToAction(nameof(Index));
            }

            var targetClass = (classId.HasValue
                ? allowedClasses.FirstOrDefault(c => c.ClassId == classId.Value)
                : null) ?? allowedClasses.First();

            await PopulateDropdownsAsync();
            ViewBag.AllowedClasses = allowedClasses;
            ViewBag.LeaderClass = targetClass;
            ViewBag.ClassStudents = await GetStudentsOfClassAsync(targetClass.ClassId, targetClass.ClassCode);

            return View(new ClassActivityRequest
            {
                ClassId = targetClass.ClassId,
                TargetDate = DateTime.Today.AddDays(1),
                StartPeriod = 4,
                EndPeriod = 5,
                ParticipantScope = "All"
            });
        }

        // 2b. LƯU HOẠT ĐỘNG NGOÀI GIỜ (TỰ ĐỘNG DUYỆT & LÊN THỜI KHÓA BIỂU NGAY LẬP TỨC)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(ClassActivityRequest req, List<int>? selectedParticipantIds)
        {
            var userId = GetUserId();
            var allowedClasses = await GetAuthorizedClassesForCreateAsync();
            if (!allowedClasses.Any())
            {
                return Forbid();
            }

            var targetClass = allowedClasses.FirstOrDefault(c => c.ClassId == req.ClassId) ?? allowedClasses.First();

            req.ClassId = targetClass.ClassId;
            req.SchoolClass = targetClass;
            req.CreatedByUserId = userId;
            req.TargetDate = req.TargetDate.Date;
            req.DayOfWeek = ToVnDayOfWeek(req.TargetDate);
            req.CustomLocation = string.IsNullOrWhiteSpace(req.CustomLocation) ? null : req.CustomLocation.Trim();
            req.ParticipantNote = string.IsNullOrWhiteSpace(req.ParticipantNote) ? null : req.ParticipantNote.Trim();
            req.ParticipantScope = string.Equals(req.ParticipantScope, "Selected", StringComparison.OrdinalIgnoreCase) ? "Selected" : "All";

            ModelState.Remove(nameof(ClassActivityRequest.DayOfWeek));
            ModelState.Remove(nameof(ClassActivityRequest.SchoolClass));

            if (!req.RoomId.HasValue && string.IsNullOrWhiteSpace(req.CustomLocation))
            {
                ModelState.AddModelError("RoomId", _lang.T(
                    "Vui lòng chọn Phòng học trống trong danh sách HOẶC nhập Địa điểm tổ chức (VD: Hội trường đa năng)!",
                    "Please select a Room OR enter a Custom Location (e.g. Multipurpose Hall)!"
                ));
            }

            if (req.ParticipantScope == "Selected")
            {
                var ids = (selectedParticipantIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
                if (!ids.Any())
                {
                    ModelState.AddModelError("ParticipantUserIds", _lang.T(
                        "Khi chọn chế độ 'Chỉ định sinh viên', vui lòng tick chọn ít nhất 1 sinh viên tham gia!",
                        "When choosing 'Selected Students', please check at least one participating student!"
                    ));
                }
                else
                {
                    req.ParticipantUserIds = string.Join(",", ids);
                }
            }
            else
            {
                req.ParticipantUserIds = null;
            }

            if (req.EndPeriod < req.StartPeriod)
            {
                ModelState.AddModelError("EndPeriod", _lang.T("Tiết kết thúc phải >= tiết bắt đầu!", "End period must be >= start period!"));
            }

            // Vẫn kiểm tra trùng phòng học (nếu đặt phòng trong trường) và trùng lịch lớp (nếu Toàn lớp)
            if (ModelState.IsValid)
            {
                var schedSameDay = (await _context.Schedules
                    .Where(s => s.DayOfWeek == req.DayOfWeek && s.StartPeriod <= req.EndPeriod && s.EndPeriod >= req.StartPeriod)
                    .ToListAsync())
                    .Where(s => (!s.StartDate.HasValue || req.TargetDate >= s.StartDate.Value.Date) &&
                                (!s.EndDate.HasValue || req.TargetDate <= s.EndDate.Value.Date))
                    .ToList();

                if (req.RoomId.HasValue && schedSameDay.Any(s => s.RoomId == req.RoomId.Value))
                {
                    ModelState.AddModelError("RoomId", _lang.T("Phòng học này đã có lịch học trong khung tiết bạn chọn. Vui lòng chọn phòng trống khác!", "This room is booked during the selected periods. Please pick a free room!"));
                }

                if (req.ParticipantScope == "All" &&
                    schedSameDay.Any(s => s.GetClassList().Any(c => string.Equals(c, targetClass.ClassCode, StringComparison.OrdinalIgnoreCase))))
                {
                    ModelState.AddModelError(string.Empty, _lang.T($"Lớp {targetClass.ClassCode} đang có lịch học trong khung tiết này!", $"Class {targetClass.ClassCode} already has a class in these periods!"));
                }

                if (req.RoomId.HasValue)
                {
                    var makeupBusy = await _context.MakeupRequests.AnyAsync(m =>
                        m.Status == "Pending" && m.TargetDate == req.TargetDate &&
                        m.StartPeriod <= req.EndPeriod && m.EndPeriod >= req.StartPeriod &&
                        m.RoomId == req.RoomId.Value);

                    if (makeupBusy)
                    {
                        ModelState.AddModelError("RoomId", _lang.T("Phòng này đang được giảng viên giữ chỗ dạy bù chờ duyệt. Vui lòng chọn phòng khác!", "This room is currently reserved for a pending makeup class. Please choose another room!"));
                    }

                    var actBusy = await _context.ClassActivityRequests.AnyAsync(a =>
                        (a.Status == "Pending" || a.Status == "Approved") && a.TargetDate == req.TargetDate &&
                        a.StartPeriod <= req.EndPeriod && a.EndPeriod >= req.StartPeriod &&
                        a.RoomId == req.RoomId.Value);

                    if (actBusy)
                    {
                        ModelState.AddModelError("RoomId", _lang.T("Phòng này đã có lớp khác đăng ký hoạt động ngoài giờ!", "Another class already booked this room for an activity!"));
                    }
                }
            }

            if (ModelState.IsValid)
            {
                var posterRole = ResolvePosterRoleLabel(targetClass, userId);

                // Hiệu lực ngay lập tức — Lớp trưởng, Bí thư và GVCN trực tiếp chịu trách nhiệm đăng ký mà không cần chờ duyệt
                req.Status = "Approved";
                req.CreatedAt = DateTime.Now;
                req.ApprovedByUserId = userId;
                req.ApprovedByRole = posterRole;
                req.ApprovedAt = DateTime.Now;
                _context.ClassActivityRequests.Add(req);

                var room = req.RoomId.HasValue ? await _context.Rooms.FindAsync(req.RoomId.Value) : null;
                var locDisplay = !string.IsNullOrWhiteSpace(req.CustomLocation) ? req.CustomLocation : (room?.RoomName ?? "-");

                // 1. Gửi thông báo ngay cho đúng các sinh viên tham gia
                List<User> targetStudents;
                if (req.ParticipantScope == "Selected")
                {
                    var ids = req.GetParticipantUserIdList();
                    targetStudents = await _context.Users.Where(u => ids.Contains(u.Id)).ToListAsync();
                }
                else
                {
                    targetStudents = await GetStudentsOfClassAsync(targetClass.ClassId, targetClass.ClassCode);
                }

                foreach (var st in targetStudents)
                {
                    _context.Notifications.Add(new AppNotification
                    {
                        UserId = st.Id,
                        Title = $"🎉 Hoạt động mới lớp {targetClass.ClassCode} ({posterRole})",
                        Message = $"'{req.Title}' ({req.ActivityType}) tại {locDisplay} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}).",
                        Type = "Info",
                        RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                        CreatedAt = DateTime.Now
                    });
                }

                // 2. Nếu Lớp trưởng / Bí thư đăng thì gửi thông báo để GVCN nắm tình hình lớp (không cần duyệt)
                if (User.IsInRole("Student") && targetClass.HomeroomTeacherId.HasValue)
                {
                    var gvcnUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == targetClass.HomeroomTeacherId.Value);
                    if (gvcnUser != null)
                    {
                        var scopeDesc = req.ParticipantScope == "Selected"
                            ? $"Chỉ định {targetStudents.Count} SV"
                            : "Toàn bộ lớp";
                        _context.Notifications.Add(new AppNotification
                        {
                            UserId = gvcnUser.Id,
                            Title = $"📢 {posterRole} lớp {targetClass.ClassCode} đã đăng hoạt động mới",
                            Message = $"'{req.Title}' ({scopeDesc}) tại {locDisplay} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}).",
                            Type = "Info",
                            RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                            CreatedAt = DateTime.Now
                        });
                    }
                }

                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T(
                    $"Đã đăng ký hoạt động '{req.Title}' lên Thời khóa biểu ngay lập tức và thông báo đến {targetStudents.Count} sinh viên tham gia!",
                    $"Published activity '{req.Title}' directly to the timetable and notified {targetStudents.Count} participating student(s)!"
                );
                return RedirectToAction(nameof(Index));
            }

            await PopulateDropdownsAsync(req);
            ViewBag.AllowedClasses = allowedClasses;
            ViewBag.LeaderClass = targetClass;
            ViewBag.ClassStudents = await GetStudentsOfClassAsync(targetClass.ClassId, targetClass.ClassCode);
            ViewBag.SelectedParticipantIds = selectedParticipantIds ?? new List<int>();
            return View(req);
        }

        // 2c. AI ĐỌC ẢNH TIN NHẮN / THÔNG BÁO HOẠT ĐỘNG (AJAX TRẢ JSON)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ExtractFromMedia(IFormFile? mediaFile, string? messageText, int? classId = null)
        {
            var allowedClasses = await GetAuthorizedClassesForCreateAsync();
            if (!allowedClasses.Any())
            {
                return Json(new AiActivityExtractResult { ErrorMessage = _lang.T("Chỉ Lớp trưởng, Bí thư hoặc GVCN mới dùng được tính năng này!", "Only Class Monitor, Secretary, or Homeroom Lecturer can use this!") });
            }

            var targetClass = (classId.HasValue
                ? allowedClasses.FirstOrDefault(c => c.ClassId == classId.Value)
                : null) ?? allowedClasses.First();

            byte[]? bytes = null;
            if (mediaFile != null && mediaFile.Length > 0)
            {
                if (mediaFile.Length > 8 * 1024 * 1024)
                {
                    return Json(new AiActivityExtractResult { ErrorMessage = _lang.T("File quá lớn (tối đa 8MB)!", "File too large (max 8MB)!") });
                }
                using var ms = new MemoryStream();
                await mediaFile.CopyToAsync(ms);
                bytes = ms.ToArray();
            }

            var rooms = (await _context.Rooms.OrderBy(r => r.RoomName).ToListAsync())
                .Select(r => (r.RoomId, r.RoomName))
                .ToList();
            var periods = (await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync())
                .Select(p => (p.PeriodNumber, p.PeriodName, p.TimeRange))
                .ToList();

            var result = await _mediaExtract.ExtractClassActivityAsync(
                bytes, mediaFile?.FileName, mediaFile?.ContentType, messageText,
                targetClass.ClassCode, rooms, periods);

            return Json(result);
        }

        // 3. HỦY / XÓA HOẠT ĐỘNG (Admin, GVCN lớp đó, hoặc Cán bộ lớp / Người đã đăng)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var req = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (req == null) return RedirectToAction(nameof(Index));

            var userId = GetUserId();
            bool allowed = User.IsInRole("Admin") || req.CreatedByUserId == userId;

            if (!allowed && User.IsInRole("Teacher"))
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                var cls = await _context.Classes.FindAsync(req.ClassId);
                allowed = cls != null && cls.HomeroomTeacherId == teacherId;
            }
            else if (!allowed && User.IsInRole("Student"))
            {
                var leaderClass = await GetLeaderClassAsync(userId);
                allowed = leaderClass != null && leaderClass.ClassId == req.ClassId;
            }

            if (!allowed) return Forbid();

            var title = req.Title;
            _context.ClassActivityRequests.Remove(req);
            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T($"Đã hủy/xóa hoạt động '{title}'.", $"Removed activity '{title}'.");
            return RedirectToAction(nameof(Index));
        }

        // Giữ lại Approve/Reject cho các yêu cầu Pending cũ (nếu tồn tại trước khi nâng cấp)
        [Authorize(Roles = "Admin,Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            var req = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .Include(a => a.Room)
                .FirstOrDefaultAsync(a => a.Id == id);

            if (req == null || req.Status != "Pending") return RedirectToAction(nameof(Index));

            bool isAdmin = User.IsInRole("Admin");
            if (!isAdmin)
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                var cls = await _context.Classes.FindAsync(req.ClassId);
                if (cls == null || cls.HomeroomTeacherId != teacherId) return Forbid();
            }

            req.Status = "Approved";
            req.ApprovedByUserId = GetUserId();
            req.ApprovedByRole = isAdmin ? "Admin" : "GVCN";
            req.ApprovedAt = DateTime.Now;

            var locDisplay = req.DisplayLocation;
            List<User> targetStudents = string.Equals(req.ParticipantScope, "Selected", StringComparison.OrdinalIgnoreCase)
                ? await _context.Users.Where(u => req.GetParticipantUserIdList().Contains(u.Id)).ToListAsync()
                : await GetStudentsOfClassAsync(req.ClassId, req.SchoolClass?.ClassCode ?? string.Empty);

            foreach (var st in targetStudents)
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = st.Id,
                    Title = $"🎉 Hoạt động lớp ({req.ApprovedByRole})",
                    Message = $"'{req.Title}' ({req.ActivityType}) tại {locDisplay} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}).",
                    Type = "Info",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T($"Đã xác nhận hoạt động '{req.Title}'!", $"Confirmed activity '{req.Title}'!");
            return RedirectToAction(nameof(Index));
        }

        private async Task PopulateDropdownsAsync(ClassActivityRequest? req = null)
        {
            var periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();
            var periodItems = periods.Select(p => new
            {
                p.PeriodNumber,
                DisplayText = $"{_lang.PeriodDisplay(p.PeriodName, p.PeriodNumber)} ({p.TimeRange})"
            }).ToList();

            ViewBag.Rooms = new SelectList(await _context.Rooms.OrderBy(r => r.RoomName).ToListAsync(), "RoomId", "RoomName", req?.RoomId);
            ViewBag.StartPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.StartPeriod ?? 4);
            ViewBag.EndPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.EndPeriod ?? 5);
        }
    }
}
