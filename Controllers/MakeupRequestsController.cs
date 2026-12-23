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
        private readonly AiUsageGuardService _aiGuard;
        private readonly AuditLogService _audit;

        // Khóa đồng bộ đảm bảo First-Come-First-Served (ai gửi trước giữ chỗ trước) ngay cả khi 2 GV bấm cùng lúc
        private static readonly SemaphoreSlim _fcfsLock = new(1, 1);

        public MakeupRequestsController(TimetableContext context, LanguageService lang, AiMediaExtractService mediaExtract, AiUsageGuardService aiGuard, AuditLogService audit)
        {
            _context = context;
            _lang = lang;
            _mediaExtract = mediaExtract;
            _aiGuard = aiGuard;
            _audit = audit;
        }

        private static int ToVnDayOfWeek(DateTime date)
        {
            return date.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)date.DayOfWeek + 1;
        }

        private static string NormalizeRequestType(string? raw)
        {
            if (string.Equals(raw, "Reschedule", StringComparison.OrdinalIgnoreCase)) return "Reschedule";
            if (string.Equals(raw, "CancelSession", StringComparison.OrdinalIgnoreCase)) return "CancelSession";
            return "MakeupOnly";
        }

        private async Task<List<Subject>> GetTeacherAssignedSubjectsAsync(int teacherId)
        {
            if (teacherId <= 0) return new List<Subject>();

            var assigned = await _context.TeacherSubjects
                .Where(ts => ts.TeacherId == teacherId && ts.Subject != null)
                .Select(ts => ts.Subject!)
                .OrderBy(s => s.SubjectName)
                .ToListAsync();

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

                // Tải danh sách buổi học hiện có của Giảng viên để chọn nhanh khi muốn Xóa / Di chuyển buổi
                var mySchedules = await _context.Schedules
                    .Include(s => s.Subject)
                    .Include(s => s.Room)
                    .Where(s => s.TeacherId == teacherId.Value)
                    .OrderBy(s => s.StartDate ?? DateTime.MaxValue)
                    .ThenBy(s => s.DayOfWeek)
                    .ThenBy(s => s.StartPeriod)
                    .Take(100)
                    .ToListAsync();
                ViewBag.TeacherSchedules = mySchedules;
            }
            else
            {
                subjects = await _context.Subjects.OrderBy(s => s.SubjectName).ToListAsync();
                ViewBag.IsSubjectFilteredByTeacher = false;
                ViewBag.TeacherSchedules = new List<Schedule>();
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
            ViewBag.OrigStartPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.OriginalStartPeriod ?? 1);
            ViewBag.OrigEndPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", req?.OriginalEndPeriod ?? 4);

            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var uid);
            ViewBag.AiQuota = await _aiGuard.GetQuotaStatusAsync(uid, User.FindFirstValue(ClaimTypes.Role));
            ViewBag.HasAiApiKey = _mediaExtract.HasConfiguredApiKey;
        }

        // 1. DANH SÁCH YÊU CẦU ĐỔI / XÓA / DẠY BÙ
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
                .ThenBy(m => m.CreatedAt) // FCFS
                .ToListAsync();

            return View(list);
        }

        // 2a. GIẢNG VIÊN ĐĂNG KÝ ĐỔI LỊCH / XÓA BUỔI / DẠY BÙ (GET)
        [Authorize(Roles = "Teacher")]
        [HttpGet]
        public async Task<IActionResult> Create(string? className = null, DateTime? targetDate = null, int startPeriod = 1, int endPeriod = 4, string requestType = "Reschedule")
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            var req = new MakeupRequest
            {
                RequestType = NormalizeRequestType(requestType),
                ClassName = className ?? string.Empty,
                OriginalDate = DateTime.Today.AddDays(1),
                OriginalStartPeriod = startPeriod,
                OriginalEndPeriod = endPeriod,
                TargetDate = (targetDate ?? DateTime.Today.AddDays(2)).Date,
                StartPeriod = startPeriod,
                EndPeriod = endPeriod
            };
            await PopulateFormDropdownsAsync(req, teacherId);
            return View(req);
        }

        // 2b. GIẢNG VIÊN GỬI YÊU CẦU (POST - Hỗ trợ Đổi buổi / Xóa buổi / Dạy bù bổ sung + FCFS)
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
            req.RequestType = NormalizeRequestType(req.RequestType);
            var reqClasses = req.GetClassList();
            req.ClassName = string.Join(", ", reqClasses);
            req.OriginalRoomName = string.IsNullOrWhiteSpace(req.OriginalRoomName) ? null : req.OriginalRoomName.Trim();

            if (req.RequestType == "CancelSession")
            {
                // Chỉ xóa/xin nghỉ buổi cũ: gán TargetDate & Start/End = buổi cũ để hiển thị nhất quán, bỏ qua RoomId
                if (req.OriginalDate.HasValue)
                {
                    req.TargetDate = req.OriginalDate.Value.Date;
                }
                req.StartPeriod = req.OriginalStartPeriod ?? req.StartPeriod;
                req.EndPeriod = req.OriginalEndPeriod ?? req.EndPeriod;
                req.RoomId = null;
                ModelState.Remove(nameof(MakeupRequest.TargetDate));
                ModelState.Remove(nameof(MakeupRequest.RoomId));
            }
            else if (req.RequestType == "MakeupOnly")
            {
                req.OriginalScheduleId = null;
                req.OriginalDate = null;
                req.OriginalStartPeriod = null;
                req.OriginalEndPeriod = null;
                req.OriginalRoomName = null;
            }

            req.TargetDate = req.TargetDate.Date;
            req.DayOfWeek = ToVnDayOfWeek(req.TargetDate);
            ModelState.Remove(nameof(MakeupRequest.DayOfWeek));

            if (!reqClasses.Any())
            {
                ModelState.AddModelError(nameof(MakeupRequest.ClassName), _lang.T(
                    "Vui lòng chọn ít nhất 1 lớp học!",
                    "Please select at least one class!"
                ));
            }

            // Kiểm tra bảo mật phía server: giảng viên chỉ được thao tác trên môn mình phụ trách
            var allowedSubjects = await GetTeacherAssignedSubjectsAsync(teacherId);
            if (!allowedSubjects.Any(s => s.SubjectId == req.SubjectId))
            {
                ModelState.AddModelError("SubjectId", _lang.T(
                    "Bạn chỉ được gửi yêu cầu cho các môn học bạn phụ trách giảng dạy!",
                    "You can only submit requests for subjects assigned to you!"
                ));
            }

            if (req.RequestType == "Reschedule" || req.RequestType == "CancelSession")
            {
                if (!req.OriginalDate.HasValue)
                {
                    ModelState.AddModelError(nameof(MakeupRequest.OriginalDate), _lang.T(
                        "Vui lòng chọn ngày của buổi học cũ cần xóa / di chuyển!",
                        "Please choose the date of the old session to cancel/move!"
                    ));
                }
                else
                {
                    req.OriginalDate = req.OriginalDate.Value.Date;
                }

                if (req.OriginalStartPeriod.HasValue && req.OriginalEndPeriod.HasValue && req.OriginalEndPeriod < req.OriginalStartPeriod)
                {
                    ModelState.AddModelError(nameof(MakeupRequest.OriginalEndPeriod), _lang.T(
                        "Tiết kết thúc buổi cũ phải >= tiết bắt đầu!",
                        "Original end period must be >= start period!"
                    ));
                }
            }

            if (req.RequestType != "CancelSession")
            {
                if (!req.RoomId.HasValue || req.RoomId.Value <= 0)
                {
                    ModelState.AddModelError(nameof(MakeupRequest.RoomId), _lang.T(
                        "Vui lòng chọn Phòng học cho buổi dạy bù mới!",
                        "Please select a Room for the new makeup session!"
                    ));
                }
                if (req.EndPeriod < req.StartPeriod)
                {
                    ModelState.AddModelError("EndPeriod", _lang.T("Tiết kết thúc phải lớn hơn hoặc bằng tiết bắt đầu!", "End period must be >= start period!"));
                }
            }

            if (!ModelState.IsValid)
            {
                await PopulateFormDropdownsAsync(req, teacherId);
                return View(req);
            }

            await _fcfsLock.WaitAsync();
            try
            {
                // Nếu có xếp lịch dạy bù MỚI (Reschedule hoặc MakeupOnly) -> kiểm tra FCFS & trùng lịch chính thức
                if (req.RequestType != "CancelSession")
                {
                    var conflictErr = await CheckNewMakeupSlotConflictsAsync(req, reqClasses);
                    if (conflictErr != null)
                    {
                        ModelState.AddModelError(string.Empty, conflictErr);
                        await PopulateFormDropdownsAsync(req, teacherId);
                        return View(req);
                    }
                }

                req.Status = "Pending";
                req.CreatedAt = DateTime.Now;
                _context.MakeupRequests.Add(req);

                var teacher = await _context.Teachers.FindAsync(teacherId);
                var subject = await _context.Subjects.FindAsync(req.SubjectId);
                await NotifyAdminsNewRequestAsync(req, teacher?.FullName, subject?.SubjectName);

                await _context.SaveChangesAsync();

                TempData["Success"] = req.RequestType switch
                {
                    "Reschedule" => _lang.T(
                        $"Đã gửi yêu cầu ĐỔI LỊCH lớp {req.ClassName}: xóa buổi {req.OriginalDate:dd/MM/yyyy} (T{req.OriginalStartPeriod}-{req.OriginalEndPeriod}) → chuyển sang {req.TargetDate:dd/MM/yyyy} (T{req.StartPeriod}-{req.EndPeriod}). Đang giữ chỗ chờ Admin duyệt!",
                        $"Submitted RESCHEDULE for {req.ClassName}: cancel {req.OriginalDate:dd/MM/yyyy} → move to {req.TargetDate:dd/MM/yyyy}. Pending Admin approval!"
                    ),
                    "CancelSession" => _lang.T(
                        $"Đã gửi yêu cầu XÓA / XIN NGHỈ buổi học lớp {req.ClassName} ngày {req.OriginalDate:dd/MM/yyyy} (Tiết {req.OriginalStartPeriod}-{req.OriginalEndPeriod}) chờ Admin phê duyệt!",
                        $"Submitted CANCEL SESSION for {req.ClassName} on {req.OriginalDate:dd/MM/yyyy} pending Admin approval!"
                    ),
                    _ => _lang.T(
                        $"Đã gửi yêu cầu dạy bù cho lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}). Khung giờ đã được giữ chỗ chờ Admin phê duyệt!",
                        $"Makeup request submitted for {req.ClassName} on {req.TargetDate:dd/MM/yyyy} (P{req.StartPeriod}-P{req.EndPeriod}). Slot is now reserved pending Admin approval!"
                    )
                };
                return RedirectToAction(nameof(Index));
            }
            finally
            {
                _fcfsLock.Release();
            }
        }

        private async Task<string?> CheckNewMakeupSlotConflictsAsync(MakeupRequest req, List<string> reqClasses)
        {
            // BƯỚC 1: KIỂM TRA TRÙNG GIỮ CHỖ FCFS (Pending)
            var pendingConflict = await _context.MakeupRequests
                .Where(m => m.Status == "Pending"
                         && m.RequestType != "CancelSession"
                         && m.TargetDate == req.TargetDate
                         && m.StartPeriod <= req.EndPeriod
                         && m.EndPeriod >= req.StartPeriod)
                .ToListAsync();

            foreach (var pending in pendingConflict)
            {
                var pClasses = pending.GetClassList();
                var dupCls = reqClasses.FirstOrDefault(rc =>
                    pClasses.Any(pc => string.Equals(pc, rc, StringComparison.OrdinalIgnoreCase)));
                if (dupCls != null)
                {
                    return _lang.T(
                        $"Đã có giảng viên chọn buổi học này cho lớp {dupCls} vì đang chờ admin phê duyệt nên chưa hiện lịch học. Xin vui lòng chọn buổi khác.",
                        $"Another lecturer has already selected this session for class {dupCls} and is awaiting Admin approval. Please choose another slot."
                    );
                }
            }

            if (req.RoomId.HasValue && pendingConflict.Any(m => m.RoomId == req.RoomId))
            {
                return _lang.T(
                    "Phòng học này đã có giảng viên khác giữ chỗ dạy bù và đang chờ admin phê duyệt. Xin vui lòng chọn phòng hoặc buổi khác.",
                    "This room is currently reserved by another lecturer awaiting Admin approval. Please pick another room or slot."
                );
            }

            // BƯỚC 2: KIỂM TRA TRÙNG LỊCH HỌC CHÍNH THỨC (bỏ qua chính buổi cũ đang được di chuyển nếu trùng ngày)
            var schedulesSameDay = await _context.Schedules
                .Include(s => s.Subject)
                .Where(s => s.DayOfWeek == req.DayOfWeek
                         && s.StartPeriod <= req.EndPeriod
                         && s.EndPeriod >= req.StartPeriod)
                .ToListAsync();

            var activeSameDate = schedulesSameDay.Where(s =>
                (!s.StartDate.HasValue || req.TargetDate >= s.StartDate.Value.Date) &&
                (!s.EndDate.HasValue || req.TargetDate <= s.EndDate.Value.Date) &&
                !(req.RequestType == "Reschedule" && req.OriginalScheduleId.HasValue && s.ScheduleId == req.OriginalScheduleId.Value) &&
                !(req.RequestType == "Reschedule" && req.OriginalDate.HasValue && req.OriginalDate.Value.Date == req.TargetDate.Date
                  && s.TeacherId == req.TeacherId && s.SubjectId == req.SubjectId
                  && req.OriginalStartPeriod.HasValue && req.OriginalEndPeriod.HasValue
                  && s.StartPeriod <= req.OriginalEndPeriod.Value && s.EndPeriod >= req.OriginalStartPeriod.Value)
            ).ToList();

            foreach (var sched in activeSameDate)
            {
                var sClasses = sched.GetClassList();
                var busyCls = reqClasses.FirstOrDefault(rc =>
                    sClasses.Any(sc => string.Equals(sc, rc, StringComparison.OrdinalIgnoreCase)));
                if (busyCls != null)
                {
                    return _lang.T(
                        $"Lớp {busyCls} đã có lịch học môn {sched.Subject?.SubjectName} (Tiết {sched.StartPeriod}-{sched.EndPeriod}) vào ngày {req.TargetDate:dd/MM/yyyy}!",
                        $"Class {busyCls} already has {sched.Subject?.SubjectName} (P{sched.StartPeriod}-P{sched.EndPeriod}) on {req.TargetDate:dd/MM/yyyy}!"
                    );
                }
            }

            if (req.RoomId.HasValue)
            {
                var roomBusy = activeSameDate.FirstOrDefault(s => s.RoomId == req.RoomId.Value);
                if (roomBusy != null)
                {
                    return _lang.T(
                        $"Phòng học đã bị trùng với lớp {roomBusy.ClassName} (Tiết {roomBusy.StartPeriod}-{roomBusy.EndPeriod})!",
                        $"Room is already occupied by class {roomBusy.ClassName} (P{roomBusy.StartPeriod}-P{roomBusy.EndPeriod})!"
                    );
                }
            }

            var teacherBusy = activeSameDate.FirstOrDefault(s => s.TeacherId == req.TeacherId);
            if (teacherBusy != null)
            {
                return _lang.T(
                    $"Bạn đã có lịch dạy lớp {teacherBusy.ClassName} (Tiết {teacherBusy.StartPeriod}-{teacherBusy.EndPeriod}) vào khung giờ này!",
                    $"You already teach class {teacherBusy.ClassName} (P{teacherBusy.StartPeriod}-P{teacherBusy.EndPeriod}) at this time!"
                );
            }

            return null;
        }

        private async Task NotifyAdminsNewRequestAsync(MakeupRequest req, string? teacherName, string? subjectName)
        {
            var admins = await _context.Users.Where(u => u.Role == "Admin").ToListAsync();
            string title = req.RequestType switch
            {
                "Reschedule" => "🔄 Yêu cầu đổi/di chuyển lịch dạy",
                "CancelSession" => "🗑️ Yêu cầu xin nghỉ / xóa buổi dạy",
                _ => "📝 Yêu cầu duyệt lịch dạy bù mới"
            };
            string msg = req.RequestType switch
            {
                "Reschedule" => $"GV {teacherName} xin đổi lịch môn {subjectName} lớp {req.ClassName}: xóa buổi {req.OriginalDate:dd/MM/yyyy} (T{req.OriginalStartPeriod}-{req.OriginalEndPeriod}) → chuyển sang {req.TargetDate:dd/MM/yyyy} (T{req.StartPeriod}-{req.EndPeriod}).",
                "CancelSession" => $"GV {teacherName} xin nghỉ / xóa buổi môn {subjectName} lớp {req.ClassName} ngày {req.OriginalDate:dd/MM/yyyy} (T{req.OriginalStartPeriod}-{req.OriginalEndPeriod}).",
                _ => $"GV {teacherName} đăng ký dạy bù môn {subjectName} lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (T{req.StartPeriod}-{req.EndPeriod})."
            };

            foreach (var admin in admins)
            {
                _context.Notifications.Add(new AppNotification
                {
                    UserId = admin.Id,
                    Title = title,
                    Message = msg,
                    Type = "MakeupRequest",
                    RelatedUrl = "/MakeupRequests",
                    CreatedAt = DateTime.Now
                });
            }
        }

        // 2c. AI ĐỌC ẢNH / PDF / WORD ĐƠN ĐỔI LỊCH DẠY (CẢ LỊCH XIN NGHỈ CŨ & LỊCH DẠY BÙ MỚI)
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

            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId);
            var userRole = User.FindFirstValue(ClaimTypes.Role);
            var result = await _mediaExtract.ExtractMakeupSessionsAsync(
                bytes, mediaFile?.FileName, mediaFile?.ContentType, messageText,
                knownClasses, assignedSubjects, knownRooms, periods, userId, userRole);

            return Json(result);
        }

        // 2d. GỬI HÀNG LOẠT NHIỀU CẶP ĐỔI LỊCH / XÓA BUỔI / DẠY BÙ TỪ 1 ĐƠN PDF / WORD
        [Authorize(Roles = "Teacher")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateBatch(List<MakeupRequest>? sessions)
        {
            int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
            if (teacherId <= 0 || sessions == null || !sessions.Any())
            {
                TempData["Error"] = _lang.T("Không có yêu cầu đổi lịch/dạy bù hợp lệ để gửi!", "No valid sessions to submit!");
                return RedirectToAction(nameof(Create));
            }

            var allowedSubjects = await GetTeacherAssignedSubjectsAsync(teacherId);
            var allowedSubjectIds = allowedSubjects.Select(s => s.SubjectId).ToHashSet();
            var teacher = await _context.Teachers.FindAsync(teacherId);

            int createdCount = 0;
            var errors = new List<string>();

            await _fcfsLock.WaitAsync();
            try
            {
                foreach (var req in sessions)
                {
                    req.RequestType = NormalizeRequestType(req.RequestType);
                    var reqClasses = req.GetClassList();

                    if (req.RequestType == "CancelSession")
                    {
                        if (req.OriginalDate.HasValue) req.TargetDate = req.OriginalDate.Value.Date;
                        req.StartPeriod = req.OriginalStartPeriod ?? req.StartPeriod;
                        req.EndPeriod = req.OriginalEndPeriod ?? req.EndPeriod;
                        req.RoomId = null;
                    }

                    if (!reqClasses.Any() || !allowedSubjectIds.Contains(req.SubjectId) ||
                        (req.RequestType != "CancelSession" && (!req.RoomId.HasValue || req.RoomId.Value <= 0)))
                    {
                        errors.Add($"{req.TargetDate:dd/MM/yyyy} ({req.ClassName}): " + _lang.T("Thiếu lớp/phòng hoặc môn không thuộc phụ trách.", "Missing class/room or unauthorized subject."));
                        continue;
                    }

                    req.TeacherId = teacherId;
                    req.ClassName = string.Join(", ", reqClasses);
                    req.TargetDate = req.TargetDate.Date;
                    req.OriginalDate = req.OriginalDate?.Date;
                    req.DayOfWeek = ToVnDayOfWeek(req.TargetDate);
                    if (req.EndPeriod < req.StartPeriod) req.EndPeriod = req.StartPeriod;

                    if (req.RequestType != "CancelSession")
                    {
                        var conflictErr = await CheckNewMakeupSlotConflictsAsync(req, reqClasses);
                        if (conflictErr != null)
                        {
                            errors.Add($"{req.TargetDate:dd/MM/yyyy} ({req.ClassName}): {conflictErr}");
                            continue;
                        }
                    }

                    req.Status = "Pending";
                    req.CreatedAt = DateTime.Now;
                    _context.MakeupRequests.Add(req);
                    await _context.SaveChangesAsync();

                    var subj = allowedSubjects.FirstOrDefault(s => s.SubjectId == req.SubjectId);
                    await NotifyAdminsNewRequestAsync(req, teacher?.FullName, subj?.SubjectName);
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
                    $"Đã gửi thành công {createdCount}/{sessions.Count} yêu cầu đổi lịch / dạy bù chờ Admin phê duyệt!",
                    $"Successfully submitted {createdCount}/{sessions.Count} reschedule/makeup request(s) pending Admin approval!"
                );
            }
            if (errors.Any())
            {
                TempData["Error"] = string.Join(" | ", errors);
            }

            return RedirectToAction(nameof(Index));
        }

        // XÓA HOẶC TÁCH CHÍNH XÁC 1 NGÀY CỤ THỂ KHỎI LỊCH HỌC CŨ (KHÔNG LÀM HỎNG CÁC TUẦN KHÁC!)
        private async Task<int> RemoveOrSplitScheduleForDateAsync(MakeupRequest req)
        {
            if (!req.OriginalDate.HasValue) return 0;

            var origDate = req.OriginalDate.Value.Date;
            int origVnDay = ToVnDayOfWeek(origDate);
            var reqClasses = req.GetClassList();

            var matchedSchedules = new List<Schedule>();

            if (req.OriginalScheduleId.HasValue)
            {
                var exact = await _context.Schedules.FindAsync(req.OriginalScheduleId.Value);
                if (exact != null &&
                    (!exact.StartDate.HasValue || origDate >= exact.StartDate.Value.Date) &&
                    (!exact.EndDate.HasValue || origDate <= exact.EndDate.Value.Date))
                {
                    matchedSchedules.Add(exact);
                }
            }

            if (!matchedSchedules.Any())
            {
                var candidates = await _context.Schedules
                    .Where(s => s.TeacherId == req.TeacherId
                             && s.SubjectId == req.SubjectId
                             && s.DayOfWeek == origVnDay)
                    .ToListAsync();

                matchedSchedules = candidates.Where(s =>
                {
                    bool activeOnDate = (!s.StartDate.HasValue || origDate >= s.StartDate.Value.Date) &&
                                        (!s.EndDate.HasValue || origDate <= s.EndDate.Value.Date);
                    if (!activeOnDate) return false;

                    bool classMatches = !reqClasses.Any() || s.GetClassList().Any(sc =>
                        reqClasses.Any(rc => string.Equals(sc, rc, StringComparison.OrdinalIgnoreCase)));
                    if (!classMatches) return false;

                    if (req.OriginalStartPeriod.HasValue && req.OriginalEndPeriod.HasValue)
                    {
                        return s.StartPeriod <= req.OriginalEndPeriod.Value && s.EndPeriod >= req.OriginalStartPeriod.Value;
                    }
                    return true;
                }).ToList();
            }

            int affectedCount = 0;
            foreach (var sched in matchedSchedules)
            {
                affectedCount++;
                var schedClasses = sched.GetClassList();
                var remainingClasses = schedClasses
                    .Where(sc => !reqClasses.Any(rc => string.Equals(sc, rc, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                bool isSingleDay = sched.StartDate.HasValue && sched.EndDate.HasValue &&
                                   sched.StartDate.Value.Date == origDate && sched.EndDate.Value.Date == origDate;

                if (isSingleDay)
                {
                    if (!remainingClasses.Any())
                    {
                        _context.Schedules.Remove(sched);
                    }
                    else
                    {
                        sched.ClassName = string.Join(", ", remainingClasses);
                    }
                }
                else
                {
                    // Lịch lặp nhiều tuần -> tách đôi trước & sau ngày origDate để CHỈ xóa đúng ngày origDate!
                    var origStart = sched.StartDate?.Date;
                    var origEnd = sched.EndDate?.Date;
                    var beforeEnd = origDate.AddDays(-1);
                    var afterStart = origDate.AddDays(1);

                    bool hasBefore = !origStart.HasValue || origStart.Value <= beforeEnd;
                    bool hasAfter = !origEnd.HasValue || origEnd.Value >= afterStart;

                    if (hasBefore && hasAfter)
                    {
                        sched.EndDate = beforeEnd;
                        _context.Schedules.Add(new Schedule
                        {
                            ClassName = sched.ClassName,
                            DayOfWeek = sched.DayOfWeek,
                            StartPeriod = sched.StartPeriod,
                            EndPeriod = sched.EndPeriod,
                            StartDate = afterStart,
                            EndDate = origEnd,
                            ScheduleType = sched.ScheduleType,
                            Note = sched.Note,
                            SubjectId = sched.SubjectId,
                            TeacherId = sched.TeacherId,
                            RoomId = sched.RoomId,
                            SemesterId = sched.SemesterId
                        });
                    }
                    else if (hasBefore)
                    {
                        sched.EndDate = beforeEnd;
                    }
                    else if (hasAfter)
                    {
                        sched.StartDate = afterStart;
                    }
                    else
                    {
                        _context.Schedules.Remove(sched);
                    }

                    // Nếu là lớp ghép nhưng chỉ xin nghỉ 1 lớp con -> giữ lại các lớp không nghỉ trong ngày origDate
                    if (remainingClasses.Any())
                    {
                        _context.Schedules.Add(new Schedule
                        {
                            ClassName = string.Join(", ", remainingClasses),
                            DayOfWeek = sched.DayOfWeek,
                            StartPeriod = sched.StartPeriod,
                            EndPeriod = sched.EndPeriod,
                            StartDate = origDate,
                            EndDate = origDate,
                            ScheduleType = sched.ScheduleType,
                            Note = sched.Note,
                            SubjectId = sched.SubjectId,
                            TeacherId = sched.TeacherId,
                            RoomId = sched.RoomId,
                            SemesterId = sched.SemesterId
                        });
                    }
                }
            }

            return affectedCount;
        }

        // 3. ADMIN PHÊ DUYỆT -> XÓA/TÁCH LỊCH CŨ (NẾU CÓ) + THÊM LỊCH BÙ MỚI (NẾU CÓ) + QUÉT TRÙNG LỊCH CÁ NHÂN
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

            int removedOldCount = 0;
            // BƯỚC 1: Xóa / tách buổi học CŨ khỏi Thời khóa biểu nếu là Đổi lịch (Reschedule) hoặc Xóa buổi (CancelSession)
            if ((req.RequestType == "Reschedule" || req.RequestType == "CancelSession") && req.OriginalDate.HasValue)
            {
                removedOldCount = await RemoveOrSplitScheduleForDateAsync(req);
            }

            // BƯỚC 2: Tạo buổi học bù MỚI nếu là Đổi lịch (Reschedule) hoặc Dạy bù bổ sung (MakeupOnly)
            if (req.RequestType != "CancelSession" && req.RoomId.HasValue)
            {
                var activeSemId = (await _context.Semesters.FirstOrDefaultAsync(s => s.IsActive))?.SemesterId;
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
                    RoomId = req.RoomId.Value,
                    SemesterId = activeSemId,
                    ScheduleType = "Makeup",
                    Note = req.RequestType == "Reschedule" && req.OriginalDate.HasValue
                        ? $"Đổi từ {req.OriginalDate:dd/MM} {(string.IsNullOrWhiteSpace(req.Reason) ? "" : $"— {req.Reason}")}".Trim()
                        : (string.IsNullOrWhiteSpace(req.Reason) ? "Lịch dạy bù" : $"Dạy bù: {req.Reason}")
                };
                _context.Schedules.Add(makeupSchedule);
            }

            req.Status = "Approved";
            req.ReviewedAt = DateTime.Now;
            if (int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var adminId))
            {
                req.ReviewedByAdminId = adminId;
            }

            // BƯỚC 3: Thông báo cho Giảng viên & toàn bộ Sinh viên các lớp liên quan + quét trùng lịch tự do cá nhân
            var teacherUser = await _context.Users.FirstOrDefaultAsync(u => u.TeacherId == req.TeacherId);
            if (teacherUser != null)
            {
                string tTitle = req.RequestType switch
                {
                    "Reschedule" => "🔄 Yêu cầu đổi lịch dạy đã được duyệt",
                    "CancelSession" => "🗑️ Yêu cầu nghỉ/xóa buổi dạy đã được duyệt",
                    _ => "✅ Lịch dạy bù đã được phê duyệt"
                };
                string tMsg = req.RequestType switch
                {
                    "Reschedule" => $"Admin đã duyệt đổi lịch môn {req.Subject?.SubjectName} lớp {req.ClassName}: đã xóa buổi {req.OriginalDate:dd/MM/yyyy} và cập nhật lịch mới ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, P.{req.Room?.RoomName}).",
                    "CancelSession" => $"Admin đã duyệt hủy buổi dạy môn {req.Subject?.SubjectName} lớp {req.ClassName} ngày {req.OriginalDate:dd/MM/yyyy} (Tiết {req.OriginalStartPeriod}-{req.OriginalEndPeriod}).",
                    _ => $"Admin đã duyệt lịch dạy bù môn {req.Subject?.SubjectName} lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, P.{req.Room?.RoomName})."
                };

                _context.Notifications.Add(new AppNotification
                {
                    UserId = teacherUser.Id,
                    Title = tTitle,
                    Message = tMsg,
                    Type = "Info",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            var reqClassSet = req.GetClassList().Select(c => c.ToLowerInvariant()).ToHashSet();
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

            int conflictCount = 0;
            var conflictUserSet = new HashSet<int>();

            if (req.RequestType != "CancelSession")
            {
                var affectedUserIds = affectedStudents.Select(s => s.Id).ToList();
                if (teacherUser != null) affectedUserIds.Add(teacherUser.Id);

                var conflictingPersonalEvents = await _context.PersonalEvents
                    .Where(e => affectedUserIds.Contains(e.UserId)
                             && e.TargetDate == req.TargetDate.Date
                             && e.StartPeriod <= req.EndPeriod
                             && e.EndPeriod >= req.StartPeriod)
                    .ToListAsync();

                conflictCount = conflictingPersonalEvents.Count;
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
            }

            foreach (var st in affectedStudents.Where(s => !conflictUserSet.Contains(s.Id)))
            {
                string sTitle = req.RequestType switch
                {
                    "Reschedule" => "🔄 Thay đổi lịch học (Nghỉ buổi cũ → Chuyển sang buổi mới)",
                    "CancelSession" => "📢 Thông báo nghỉ buổi học",
                    _ => "⚡ Có lịch học bù mới"
                };
                string sMsg = req.RequestType switch
                {
                    "Reschedule" => $"Môn {req.Subject?.SubjectName} lớp {req.ClassName}: NGHỈ buổi ngày {req.OriginalDate:dd/MM/yyyy} (Tiết {req.OriginalStartPeriod}-{req.OriginalEndPeriod}) → chuyển sang học ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, P.{req.Room?.RoomName}).",
                    "CancelSession" => $"Lớp {req.ClassName} được nghỉ buổi học môn {req.Subject?.SubjectName} ngày {req.OriginalDate:dd/MM/yyyy} (Tiết {req.OriginalStartPeriod}-{req.OriginalEndPeriod}). {(string.IsNullOrWhiteSpace(req.Reason) ? "" : $"Lý do: {req.Reason}")}",
                    _ => $"Lớp {req.ClassName} có buổi học bù môn {req.Subject?.SubjectName} ngày {req.TargetDate:dd/MM/yyyy} (Tiết {req.StartPeriod}-{req.EndPeriod}, P.{req.Room?.RoomName})."
                };

                _context.Notifications.Add(new AppNotification
                {
                    UserId = st.Id,
                    Title = sTitle,
                    Message = sMsg,
                    Type = "Info",
                    RelatedUrl = $"/Schedules?weekDate={req.TargetDate:yyyy-MM-dd}",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();

            await _audit.LogAsync("Approve", "MakeupRequest", req.Id.ToString(),
                $"Duyệt {req.RequestType} cho GV {req.Teacher?.FullName} lớp {req.ClassName} môn {req.Subject?.SubjectName} (xóa/tách {removedOldCount} buổi cũ, ngày mới {req.TargetDate:dd/MM/yyyy}).");

            TempData["Success"] = req.RequestType switch
            {
                "Reschedule" => _lang.T(
                    $"Đã phê duyệt ĐỔI LỊCH cho GV {req.Teacher?.FullName}! Đã xóa/tách {removedOldCount} buổi cũ ngày {req.OriginalDate:dd/MM/yyyy} và thêm buổi mới ngày {req.TargetDate:dd/MM/yyyy} ({conflictCount} lịch cá nhân trùng đã cảnh báo).",
                    $"Approved RESCHEDULE for {req.Teacher?.FullName}! Removed/split {removedOldCount} old session(s) and added new session."
                ),
                "CancelSession" => _lang.T(
                    $"Đã phê duyệt XÓA / NGHỈ buổi học ngày {req.OriginalDate:dd/MM/yyyy} (đã gỡ {removedOldCount} lịch cũ khỏi Thời khóa biểu & thông báo tới {affectedStudents.Count} sinh viên).",
                    $"Approved CANCEL SESSION on {req.OriginalDate:dd/MM/yyyy} (removed {removedOldCount} schedule(s) & notified {affectedStudents.Count} students)."
                ),
                _ => _lang.T(
                    $"Đã phê duyệt lịch dạy bù cho GV {req.Teacher?.FullName}! ({conflictCount} lịch cá nhân bị trùng đã được đánh dấu đỏ & thông báo).",
                    $"Approved makeup class for {req.Teacher?.FullName}! ({conflictCount} overlapping personal events flagged in red & notified)."
                )
            };
            return RedirectToAction(nameof(Index));
        }

        // 4. ADMIN TỪ CHỐI -> MỞ KHÓA LẠI BUỔI HỌC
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
                    Title = "Yêu cầu đổi lịch / dạy bù bị từ chối",
                    Message = $"Yêu cầu môn {req.Subject?.SubjectName} lớp {req.ClassName} ngày {req.TargetDate:dd/MM/yyyy} không được duyệt. {(string.IsNullOrEmpty(rejectReason) ? "" : $"Lý do: {rejectReason}")}",
                    Type = "Info",
                    RelatedUrl = "/MakeupRequests",
                    CreatedAt = DateTime.Now
                });
            }

            await _context.SaveChangesAsync();
            await _audit.LogAsync("Reject", "MakeupRequest", req.Id.ToString(),
                $"Từ chối {req.RequestType} lớp {req.ClassName} môn {req.Subject?.SubjectName} ngày {req.TargetDate:dd/MM/yyyy}. Lý do: {rejectReason ?? "-"}");
            TempData["Success"] = _lang.T("Đã từ chối yêu cầu và mở lại khung giờ.", "Rejected request and released the slot.");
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
                TempData["Success"] = _lang.T("Đã hủy yêu cầu.", "Cancelled request.");
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
