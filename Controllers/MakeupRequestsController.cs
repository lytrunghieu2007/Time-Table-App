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
    [Authorize(Roles = "Admin,Teacher")]
    public class MakeupRequestsController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly AiMediaExtractService _mediaExtract;

        // Khóa đồng bộ đảm bảo First-Come-First-Served (ai gửi trước giữ chỗ trước) ngay cả khi 2 GV bấm cùng lúc
        private static readonly SemaphoreSlim _fcfsLock = new(1, 1);

        public MakeupRequestsController(TimetableContext context, LanguageService lang, AiMediaExtractService mediaExtract)
        {
            _context = context;
            _lang = lang;
            _mediaExtract = mediaExtract;
        }

        private static int ToVnDayOfWeek(DateTime date)
        {
            return date.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)date.DayOfWeek + 1;
        }

        private async Task<List<Subject>> GetTeacherAssignedSubjectsAsync(int teacherId)
        {
            if (teacherId <= 0) return new List<Subject>();

            var assigned = await _context.TeacherSubjects
                .Where(ts => ts.TeacherId == teacherId && ts.Subject != null)
                .Select(ts => ts.Subject!)
                .OrderBy(s => s.SubjectName)
                .ToListAsync();

            // Dự phòng nếu bảng phân công chưa có bản ghi nào nhưng GV đã có lịch dạy trong Schedules
            if (!assigned.Any())
            {
                assigned = await _context.Schedules
                    .Where(s => s.TeacherId == teacherId && s.Subject != null)
                    .Select(s => s.Subject!)
                    .Distinct()
                    .OrderBy(s => s.SubjectName)
                    .ToListAsync();
            }

            return assigned;
        }

        private async Task PopulateFormDropdownsAsync(MakeupRequest? req = null, int? teacherId = null)
        {
            var classes = await _context.Classes.OrderBy(c => c.ClassCode).Select(c => c.ClassCode).ToListAsync();
            if (!classes.Any())
            {
                classes = await _context.Schedules.Select(s => s.ClassName).Distinct().OrderBy(c => c).ToListAsync();
            }

            var periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();
            var periodItems = periods.Select(p => new
            {
                p.PeriodNumber,
                DisplayText = $"{_lang.PeriodDisplay(p.PeriodName, p.PeriodNumber)} ({p.TimeRange})"
            }).ToList();

            List<Subject> subjects;
            if (teacherId.HasValue)
            {
                subjects = await GetTeacherAssignedSubjectsAsync(teacherId.Value);
                ViewBag.IsSubjectFilteredByTeacher = true;
            }
            else
            {
                subjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
                ViewBag.IsSubjectFilteredByTeacher = false;
            }

            var subjectItems = subjects.Select(s => new
            {
                s.SubjectId,
                DisplayText = string.IsNullOrWhiteSpace(s.SubjectCode)
                    ? s.SubjectName
                    : $"{s.SubjectName} ({s.SubjectCode})"
            }).ToList();

            ViewBag.HasAssignedSubjects = subjects.Any();
            ViewBag.AssignedSubjectCount = subjects.Count;
            ViewBag.ClassList = classes;
            ViewBag.Classes = new SelectList(classes, req?.ClassName);
            ViewBag.Subjects = new SelectList(subjectItems, "SubjectId", "DisplayText", req?.SubjectId);
            ViewBag.Rooms = new SelectList(await _context.Rooms.OrderBy(r => r.RoomName).ToListAsync(), "RoomId", "RoomName", req?.RoomId);
            ViewBag.StartPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.StartPeriod ?? 1);
            ViewBag.EndPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.EndPeriod ?? 4);
        }

        // 1. DANH SÁCH YÊU CẦU DẠY BÙ (Admin thấy tất cả để duyệt; Giảng viên thấy lịch sử đăng ký của mình)
        public async Task<IActionResult> Index()
        {
            var query = _context.MakeupRequests
                .Include(m => m.Teacher)
                .Include(m => m.Subject)
                .Include(m => m.Room)
                .AsQueryable();

            if (User.IsInRole("Teacher"))
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                query = query.Where(m => m.TeacherId == teacherId);
            }

            var list = await query
                .OrderBy(m => m.Status == "Pending" ? 0 : 1)
                .ThenBy(m => m.CreatedAt) // Ưu tiên hiển thị theo thứ tự gửi trước (FCFS)
                .ToListAsync();

            return View(list);
        }

        // 2a. GIẢNG VIÊN ĐĂNG KÝ DẠY BÙ (GET)
        [Authorize(Roles = "Teacher")]
        [HttpGet]
        public async Task<IActionResult> Create(string? className = null, DateTime? targetDate = null, int startPeriod = 1, int endPeriod = 4)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            var req = new MakeupRequest
            {
                ClassName = className ?? string.Empty,
                TargetDate = (targetDate ?? DateTime.Today.AddDays(1)).Date,
                StartPeriod = startPeriod,
                EndPeriod = endPeriod
            };
            await PopulateFormDropdownsAsync(req, teacherId);
            return View(req);
        }

        // 2b. GIẢNG VIÊN GỬI YÊU CẦU DẠY BÙ (POST - Hỗ trợ ghép nhiều lớp & giữ chỗ FCFS)
        [Authorize(Roles = "Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(MakeupRequest req)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            if (teacherId <= 0)
            {
                ModelState.AddModelError(string.Empty, _lang.T("Tài khoản chưa được liên kết hồ sơ Giảng viên!", "Account is not linked to a Lecturer profile!"));
                await PopulateFormDropdownsAsync(req, 0);
                return View(req);
            }

            req.TeacherId = teacherId;
            var reqClasses = req.GetClassList();
            req.ClassName = string.Join(", ", reqClasses);
            req.TargetDate = req.TargetDate.Date;
            req.DayOfWeek = ToVnDayOfWeek(req.TargetDate);

            // DayOfWeek được tính tự động từ TargetDate trên server -> xóa lỗi ModelState cũ (giá trị mặc định 0)
            ModelState.Remove(nameof(MakeupRequest.DayOfWeek));

            if (!reqClasses.Any())
            {
                ModelState.AddModelError(nameof(MakeupRequest.ClassName), _lang.T(
                    "Vui lòng chọn ít nhất 1 lớp học để đăng ký dạy bù!",
                    "Please select at least one class for the makeup session!"
                ));
            }

            // Kiểm tra bảo mật phía server: giảng viên chỉ được đăng ký dạy bù cho đúng môn mình phụ trách
            var allowedSubjects = await GetTeacherAssignedSubjectsAsync(teacherId);
            if (!allowedSubjects.Any(s => s.SubjectId == req.SubjectId))
            {
                ModelState.AddModelError("SubjectId", _lang.T(
                    "Bạn chỉ được đăng ký dạy bù cho các môn học bạn phụ trách giảng dạy!",
                    "You can only request makeup classes for subjects assigned to you!"
                ));
            }

            if (req.EndPeriod < req.StartPeriod)
            {
                ModelState.AddModelError("EndPeriod", _lang.T("Tiết kết thúc phải lớn hơn hoặc bằng tiết bắt đầu!", "End period must be >= start period!"));
            }

            if (!ModelState.IsValid)
            {
                await PopulateFormDropdownsAsync(req, teacherId);
                return View(req);
            }

            await _fcfsLock.WaitAsync();
            try
            {
                // BƯỚC 1: KIỂM TRA CÓ GIẢNG VIÊN KHÁC ĐANG CHỜ DUYỆT (PENDING) CÙNG LỚP (KỂ CẢ LỚP GHÉP) HOẶC CÙNG PHÒNG KHÔNG (FCFS!)
                var pendingConflict = await _context.MakeupRequests
                    .Include(m => m.Teacher)
                    .Where(m => m.Status == "Pending"
                             && m.TargetDate == req.TargetDate
                             && m.StartPeriod <= req.EndPeriod
                             && m.EndPeriod >= req.StartPeriod)
                    .ToListAsync();

                string? pendingConflictClass = null;
                foreach (var pending in pendingConflict)
                {
                    var pClasses = pending.GetClassList();
                    pendingConflictClass = reqClasses.FirstOrDefault(rc =>
                        pClasses.Any(pc => string.Equals(pc, rc, StringComparison.OrdinalIgnoreCase)));
                    if (pendingConflictClass != null) break;
                }

                if (pendingConflictClass != null)
                {
                    // Thông báo chính xác theo yêu cầu nghiệp vụ khi đã có thầy giáo khác chọn trước và đang chờ Admin phê duyệt
                    ModelState.AddModelError(string.Empty, _lang.T(
                        $"Đã có giảng viên chọn buổi học này cho lớp {pendingConflictClass} vì đang chờ admin phê duyệt nên chưa hiện lịch học. Xin vui lòng chọn buổi khác.",
                        $"Another lecturer has already selected this session for class {pendingConflictClass} and is awaiting Admin approval, so it is not visible on the timetable yet. Please choose another slot."
                    ));
                    await PopulateFormDropdownsAsync(req, teacherId);
                    return View(req);
                }

                var roomPending = pendingConflict.FirstOrDefault(m => m.RoomId == req.RoomId);
                if (roomPending != null)
                {
                    ModelState.AddModelError(string.Empty, _lang.T(
                        "Phòng học này đã có giảng viên khác giữ chỗ dạy bù và đang chờ admin phê duyệt. Xin vui lòng chọn phòng hoặc buổi khác.",
                        "This room is currently reserved by another lecturer awaiting Admin approval. Please pick another room or slot."
                    ));
                    await PopulateFormDropdownsAsync(req, teacherId);
                    return View(req);
                }

                // BƯỚC 2: KIỂM TRA TRÙNG LỊCH HỌC CHÍNH THỨC (Regular + Makeup đã duyệt) CHO TẤT CẢ CÁC LỚP ĐÃ CHỌN
                var schedulesSameDay = await _context.Schedules
                    .Include(s => s.Subject)
                    .Where(s => s.DayOfWeek == req.DayOfWeek
                             && s.StartPeriod <= req.EndPeriod
                             && s.EndPeriod >= req.StartPeriod)
                    .ToListAsync();

                var activeSameDate = schedulesSameDay.Where(s =>
                    (!s.StartDate.HasValue || req.TargetDate >= s.StartDate.Value.Date) &&
                    (!s.EndDate.HasValue || req.TargetDate <= s.EndDate.Value.Date)).ToList();

                Schedule? classBusy = null;
                string? busyClassName = null;
                foreach (var sched in activeSameDate)
                {
                    var sClasses = sched.GetClassList();
                    busyClassName = reqClasses.FirstOrDefault(rc =>
                        sClasses.Any(sc => string.Equals(sc, rc, StringComparison.OrdinalIgnoreCase)));
                    if (busyClassName != null)
                    {
                        classBusy = sched;
                        break;
                    }
                }

                if (classBusy != null)
                {
                    ModelState.AddModelError(string.Empty, _lang.T(
                        $"Lớp {busyClassName} đã có lịch học môn {classBusy.Subject?.SubjectName} (Tiết {classBusy.StartPeriod}-{classBusy.EndPeriod}) vào ngày {req.TargetDate:dd/MM/yyyy}!",
                        $"Class {busyClassName} already has {classBusy.Subject?.SubjectName} (P{classBusy.StartPeriod}-P{classBusy.EndPeriod}) on {req.TargetDate:dd/MM/yyyy}!"
                    ));
                    await PopulateFormDropdownsAsync(req, teacherId);
                    return View(req);
                }

                var roomBusy = activeSameDate.FirstOrDefault(s => s.RoomId == req.RoomId);
                if (roomBusy != null)
                {
                    ModelState.AddModelError(string.Empty, _lang.T(
                        $"Phòng học đã bị trùng với lớp {roomBusy.ClassName} (Tiết {roomBusy.StartPeriod}-{roomBusy.EndPeriod})!",
                        $"Room is already occupied by class {roomBusy.ClassName} (P{roomBusy.StartPeriod}-P{roomBusy.EndPeriod})!"
                    ));
                    await PopulateFormDropdownsAsync(req, teacherId);
                    return View(req);
                }

                var teacherBusy = activeSameDate.FirstOrDefault(s => s.TeacherId == req.TeacherId);
                if (teacherBusy != null)
                {
                    ModelState.AddModelError(string.Empty, _lang.T(
                        $"Bạn đã có lịch dạy lớp {teacherBusy.ClassName} (Tiết {teacherBusy.StartPeriod}-{teacherBusy.EndPeriod}) vào khung giờ này!",
                        $"You already teach class {teacherBusy.ClassName} (P{teacherBusy.StartPeriod}-P{teacherBusy.EndPeriod}) at this time!"
                    ));
                    await PopulateFormDropdownsAsync(req, teacherId);
                    return View(req);
                }

                // Lưu yêu cầu dạy bù với thời gian gửi chính xác (giữ chỗ ngay lập tức!)
                req.Status = "Pending";
                req.CreatedAt = DateTime.Now;
                _context.MakeupRequests.Add(req);

                // Thông báo đến Admin
                var teacher = await _context.Teachers.FindAsync(teacherId);
                var subject = await _context.Subjects.FindAsync(req.SubjectId);
                var admins = await _context.Users.Where(u => u.Role == "Admin").ToListAsync();
                foreach (var admin in admins)
                {
                    _context.Notifications.Add(new AppNotification
                    {
                        UserId = admin.Id,
                        Title = "Yêu cầu duyệt lịch dạy bù mới",
                        Message = $"GV {teacher?.FullName} đăng ký dạy bù môn {subject?.SubjectName} cho lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}).",
                        Type = "MakeupRequest",
                        RelatedUrl = "/MakeupRequests",
                        CreatedAt = DateTime.Now
                    });
                }

                await _context.SaveChangesAsync();

                TempData["Success"] = _lang.T(
                    $"Đã gửi yêu cầu dạy bù cho lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}). Khung giờ đã được giữ chỗ chờ Admin phê duyệt!",
                    $"Makeup request submitted for {req.ClassName} on {req.TargetDate:dd/MM/yyyy} (P{req.StartPeriod}-P{req.EndPeriod}). Slot is now reserved pending Admin approval!"
                );
                return RedirectToAction(nameof(Index));
            }
            finally
            {
                _fcfsLock.Release();
            }
        }

        // 2c. AI ĐỌC ẢNH / PDF / WORD ĐƠN ĐỔI LỊCH DẠY HOẶC TIN NHẮN (AJAX TRẢ JSON)
        [Authorize(Roles = "Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ExtractFromMedia(IFormFile? mediaFile, string? messageText)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            if (teacherId <= 0)
            {
                return Json(new AiMakeupExtractResult { ErrorMessage = _lang.T("Tài khoản chưa liên kết Giảng viên!", "Account not linked to Lecturer!") });
            }

            byte[]? bytes = null;
            if (mediaFile != null && mediaFile.Length > 0)
            {
                if (mediaFile.Length > 8 * 1024 * 1024)
                {
                    return Json(new AiMakeupExtractResult { ErrorMessage = _lang.T("File quá lớn (tối đa 8MB)!", "File too large (max 8MB)!") });
                }
                using var ms = new MemoryStream();
                await mediaFile.CopyToAsync(ms);
                bytes = ms.ToArray();
            }

            var knownClasses = await _context.Classes.OrderBy(c => c.ClassCode).Select(c => c.ClassCode).ToListAsync();
            var assignedSubjects = (await GetTeacherAssignedSubjectsAsync(teacherId))
                .Select(s => (s.SubjectId, s.SubjectCode, s.SubjectName))
                .ToList();
            var knownRooms = (await _context.Rooms.OrderBy(r => r.RoomName).ToListAsync())
                .Select(r => (r.RoomId, r.RoomName))
                .ToList();
            var periods = (await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync())
                .Select(p => (p.PeriodNumber, p.PeriodName, p.TimeRange))
                .ToList();

            var result = await _mediaExtract.ExtractMakeupSessionsAsync(
                bytes, mediaFile?.FileName, mediaFile?.ContentType, messageText,
                knownClasses, assignedSubjects, knownRooms, periods);

            return Json(result);
        }

        // 2d. GỬI HÀNG LOẠT NHIỀU BUỔI DẠY BÙ TRÍCH XUẤT TỪ 1 ĐƠN PDF / WORD
        [Authorize(Roles = "Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateBatch(List<MakeupRequest>? sessions)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            if (teacherId <= 0 || sessions == null || !sessions.Any())
            {
                TempData["Error"] = _lang.T("Không có buổi dạy bù hợp lệ để gửi!", "No valid makeup sessions to submit!");
                return RedirectToAction(nameof(Create));
            }

            var allowedSubjects = await GetTeacherAssignedSubjectsAsync(teacherId);
            var allowedSubjectIds = allowedSubjects.Select(s => s.SubjectId).ToHashSet();
            var teacher = await _context.Teachers.FindAsync(teacherId);
            var admins = await _context.Users.Where(u => u.Role == "Admin").ToListAsync();

            int createdCount = 0;
            var errors = new List<string>();

            await _fcfsLock.WaitAsync();
            try
            {
                foreach (var req in sessions)
                {
                    var reqClasses = req.GetClassList();
                    if (!reqClasses.Any() || req.RoomId <= 0 || !allowedSubjectIds.Contains(req.SubjectId))
                    {
                        errors.Add($"{req.TargetDate:dd/MM/yyyy} ({req.ClassName}): " + _lang.T("Thiếu lớp/phòng hoặc môn không thuộc phụ trách.", "Missing class/room or unauthorized subject."));
                        continue;
                    }

                    req.TeacherId = teacherId;
                    req.ClassName = string.Join(", ", reqClasses);
                    req.TargetDate = req.TargetDate.Date;
                    req.DayOfWeek = ToVnDayOfWeek(req.TargetDate);
                    if (req.EndPeriod < req.StartPeriod) req.EndPeriod = req.StartPeriod;

                    // Kiểm tra trùng giữ chỗ FCFS
                    var pendingConflict = await _context.MakeupRequests
                        .Where(m => m.Status == "Pending"
                                 && m.TargetDate == req.TargetDate
                                 && m.StartPeriod <= req.EndPeriod
                                 && m.EndPeriod >= req.StartPeriod)
                        .ToListAsync();

                    bool hasClassPending = pendingConflict.Any(p =>
                        p.GetClassList().Any(pc => reqClasses.Any(rc => string.Equals(pc, rc, StringComparison.OrdinalIgnoreCase))));
                    if (hasClassPending)
                    {
                        errors.Add($"{req.TargetDate:dd/MM/yyyy} ({req.ClassName}, Tiết {req.StartPeriod}-{req.EndPeriod}): " +
                            _lang.T("Đã có giảng viên chọn buổi học này đang chờ duyệt.", "Slot already reserved pending approval."));
                        continue;
                    }

                    if (pendingConflict.Any(p => p.RoomId == req.RoomId))
                    {
                        errors.Add($"{req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}): " +
                            _lang.T("Phòng đang được giữ chỗ dạy bù.", "Room reserved pending approval."));
                        continue;
                    }

                    // Kiểm tra trùng lịch chính thức
                    var activeSameDate = (await _context.Schedules
                        .Include(s => s.Subject)
                        .Where(s => s.DayOfWeek == req.DayOfWeek && s.StartPeriod <= req.EndPeriod && s.EndPeriod >= req.StartPeriod)
                        .ToListAsync())
                        .Where(s => (!s.StartDate.HasValue || req.TargetDate >= s.StartDate.Value.Date) &&
                                    (!s.EndDate.HasValue || req.TargetDate <= s.EndDate.Value.Date))
                        .ToList();

                    if (activeSameDate.Any(s => s.GetClassList().Any(sc => reqClasses.Any(rc => string.Equals(sc, rc, StringComparison.OrdinalIgnoreCase)))) ||
                        activeSameDate.Any(s => s.RoomId == req.RoomId) ||
                        activeSameDate.Any(s => s.TeacherId == teacherId))
                    {
                        errors.Add($"{req.TargetDate:dd/MM/yyyy} ({req.ClassName}, Tiết {req.StartPeriod}-{req.EndPeriod}): " +
                            _lang.T("Trùng lịch học chính thức của lớp, phòng hoặc giảng viên.", "Conflicts with existing schedule."));
                        continue;
                    }

                    req.Status = "Pending";
                    req.CreatedAt = DateTime.Now;
                    _context.MakeupRequests.Add(req);
                    await _context.SaveChangesAsync();

                    var subj = allowedSubjects.FirstOrDefault(s => s.SubjectId == req.SubjectId);
                    foreach (var admin in admins)
                    {
                        _context.Notifications.Add(new AppNotification
                        {
                            UserId = admin.Id,
                            Title = "Yêu cầu duyệt lịch dạy bù mới",
                            Message = $"GV {teacher?.FullName} đăng ký dạy bù môn {subj?.SubjectName} cho lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}).",
                            Type = "MakeupRequest",
                            RelatedUrl = "/MakeupRequests",
                            CreatedAt = DateTime.Now
                        });
                    }
                    await _context.SaveChangesAsync();
                    createdCount++;
                }
            }
            finally
            {
                _fcfsLock.Release();
            }

            if (createdCount > 0)
            {
                TempData["Success"] = _lang.T(
                    $"Đã gửi thành công {createdCount}/{sessions.Count} buổi dạy bù chờ Admin phê duyệt!",
                    $"Successfully submitted {createdCount}/{sessions.Count} makeup session(s) pending Admin approval!"
                );
            }
            if (errors.Any())
            {
                TempData["Error"] = string.Join(" | ", errors);
            }

            return RedirectToAction(nameof(Index));
        }

        // 3. ADMIN PHÊ DUYỆT DẠY BÙ -> TẠO LỊCH BÙ + QUÉT TRÙNG LỊCH TỰ DO CÁ NHÂN (ĐÁNH DẤU ĐỎ & BÁO NGAY!)
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            var req = await _context.MakeupRequests
                .Include(m => m.Teacher)
                .Include(m => m.Subject)
                .Include(m => m.Room)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (req == null || req.Status != "Pending") return RedirectToAction(nameof(Index));

            // 1. Tạo bản ghi Schedule loại "Makeup" cho đúng ngày dạy bù
            var makeupSchedule = new Schedule
            {
                ClassName = req.ClassName,
                DayOfWeek = req.DayOfWeek,
                StartPeriod = req.StartPeriod,
                EndPeriod = req.EndPeriod,
                StartDate = req.TargetDate.Date,
                EndDate = req.TargetDate.Date,
                SubjectId = req.SubjectId,
                TeacherId = req.TeacherId,
                RoomId = req.RoomId,
                ScheduleType = "Makeup",
                Note = string.IsNullOrWhiteSpace(req.Reason) ? "Lịch dạy bù" : $"Dạy bù: {req.Reason}"
            };
            _context.Schedules.Add(makeupSchedule);

            req.Status = "Approved";
            req.ReviewedAt = DateTime.Now;
            if (int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId))
            {
                req.ReviewedByAdminId = adminId;
            }

            // 2. Thông báo cho Giảng viên đã được duyệt
            var teacherUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == req.TeacherId);
            if (teacherUser != null)
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = teacherUser.Id,
                    Title = "Lịch dạy bù đã được phê duyệt",
                    Message = $"Admin đã duyệt lịch dạy bù môn {req.Subject?.SubjectName} lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, Phòng {req.Room?.RoomName}).",
                    Type = "Info",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            // 3. Tìm toàn bộ Sinh viên của TẤT CẢ các lớp (hỗ trợ cả lớp ghép) + Giảng viên dạy bù để gửi thông báo & QUÉT TRÙNG LỊCH TỰ DO CÁ NHÂN
            var reqClassSet = req.GetClassList()
                .Select(c => c.ToLowerInvariant())
                .ToHashSet();

            var affectedStudents = (await _context.Users
                .Include(u => u.SchoolClass)
                .Where(u => u.Role == "Student")
                .ToListAsync())
                .Where(u =>
                {
                    var code = (u.SchoolClass?.ClassCode ?? u.ClassName ?? string.Empty).Trim().ToLowerInvariant();
                    return !string.IsNullOrEmpty(code) && reqClassSet.Contains(code);
                })
                .ToList();

            var affectedUserIds = affectedStudents.Select(s => s.Id).ToList();
            if (teacherUser != null) affectedUserIds.Add(teacherUser.Id);

            var conflictingPersonalEvents = await _context.PersonalEvents
                .Where(e => affectedUserIds.Contains(e.UserId)
                         && e.TargetDate == req.TargetDate.Date
                         && e.StartPeriod <= req.EndPeriod
                         && e.EndPeriod >= req.StartPeriod)
                .ToListAsync();

            var conflictUserSet = new HashSet<int>();
            foreach (var pev in conflictingPersonalEvents)
            {
                pev.IsConflictWithMakeup = true;
                pev.ConflictMessage = $"Trùng lịch học bù môn {req.Subject?.SubjectName} (Tiết {req.StartPeriod}-{req.EndPeriod})!";
                conflictUserSet.Add(pev.UserId);

                _context.Notifications.Add(new AppNotification
                {
                    UserId = pev.UserId,
                    Title = "⚠️ Trùng lịch học bù với lịch cá nhân!",
                    Message = $"Buổi học bù môn {req.Subject?.SubjectName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}) bị trùng với lịch tự do '{pev.Title}' của bạn. Lịch học bù được ưu tiên hiển thị!",
                    Type = "MakeupConflict",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            // Gửi thông báo lịch học bù mới cho sinh viên chưa bị trùng lịch cá nhân
            foreach (var st in affectedStudents.Where(s => !conflictUserSet.Contains(s.Id)))
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = st.Id,
                    Title = "⚡ Có lịch học bù mới",
                    Message = $"Lớp {req.ClassName} có buổi học bù môn {req.Subject?.SubjectName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, Phòng {req.Room?.RoomName}).",
                    Type = "Info",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();

            TempData["Success"] = _lang.T(
                $"Đã phê duyệt lịch dạy bù cho GV {req.Teacher?.FullName}! ({conflictingPersonalEvents.Count} lịch cá nhân bị trùng đã được đánh dấu đỏ & thông báo).",
                $"Approved makeup class for {req.Teacher?.FullName}! ({conflictingPersonalEvents.Count} overlapping personal events flagged in red & notified)."
            );
            return RedirectToAction(nameof(Index));
        }

        // 4. ADMIN TỪ CHỐI -> MỞ KHÓA LẠI BUỔI HỌC CHO GIẢNG VIÊN KHÁC
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id, string? rejectReason)
        {
            var req = await _context.MakeupRequests.Include(m => m.Subject).FirstOrDefaultAsync(m => m.Id == id);
            if (req == null || req.Status != "Pending") return RedirectToAction(nameof(Index));

            req.Status = "Rejected";
            req.RejectReason = rejectReason?.Trim();
            req.ReviewedAt = DateTime.Now;

            var teacherUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == req.TeacherId);
            if (teacherUser != null)
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = teacherUser.Id,
                    Title = "Yêu cầu dạy bù bị từ chối",
                    Message = $"Yêu cầu dạy bù môn {req.Subject?.SubjectName} lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} không được duyệt. {(string.IsNullOrEmpty(rejectReason) ? "" : $"Lý do: {rejectReason}")}",
                    Type = "Info",
                    RelatedUrl = "/MakeupRequests",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T("Đã từ chối yêu cầu dạy bù và mở lại khung giờ.", "Rejected makeup request and released the slot.");
            return RedirectToAction(nameof(Index));
        }

        // 5. GIẢNG VIÊN TỰ HỦY YÊU CẦU ĐANG CHỜ DUYỆT
        [Authorize(Roles = "Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            var req = await _context.MakeupRequests.FirstOrDefaultAsync(m => m.Id == id && m.TeacherId == teacherId && m.Status == "Pending");
            if (req != null)
            {
                req.Status = "Cancelled";
                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T("Đã hủy yêu cầu dạy bù.", "Cancelled makeup request.");
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
