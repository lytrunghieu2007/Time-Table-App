using ClosedXML.Excel;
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
        private readonly AuditLogService _audit;

        public ClassActivitiesController(TimetableContext context, LanguageService lang, AuditLogService audit)
        {
            _context = context;
            _lang = lang;
            _audit = audit;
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

        private async Task<bool> CanManageActivityAsync(ClassActivityRequest req)
        {
            var userId = GetUserId();
            if (User.IsInRole("Admin") || req.CreatedByUserId == userId) return true;

            if (User.IsInRole("Teacher"))
            {
                int.TryParse(User.FindFirstValue("TeacherId"), out var teacherId);
                var cls = await _context.Classes.FindAsync(req.ClassId);
                return cls != null && cls.HomeroomTeacherId == teacherId;
            }

            if (User.IsInRole("Student"))
            {
                var leaderClass = await GetLeaderClassAsync(userId);
                return leaderClass != null && leaderClass.ClassId == req.ClassId;
            }

            return false;
        }

        private async Task<List<User>> GetStudentsOfClassAsync(int classId, string classCode)
        {
            var codeLower = classCode.Trim().ToLower();
            var students = await _context.Users
                .Where(u => u.Role == "Student" &&
                            u.ApprovalStatus == "Approved" &&
                            (u.ClassId == classId ||
                             (u.ClassName != null && u.ClassName.ToLower() == codeLower)))
                .ToListAsync();
            return students.OrderByVietnameseName();
        }

        private async Task<List<User>> GetEligibleStudentsForActivityAsync(ClassActivityRequest act)
        {
            var classCode = act.SchoolClass?.ClassCode ?? (await _context.Classes.FindAsync(act.ClassId))?.ClassCode ?? string.Empty;
            var allClassStudents = await GetStudentsOfClassAsync(act.ClassId, classCode);

            if (string.Equals(act.ParticipantScope, "Selected", StringComparison.OrdinalIgnoreCase))
            {
                var ids = act.GetParticipantUserIdList().ToHashSet();
                var selected = allClassStudents.Where(s => ids.Contains(s.Id)).ToList();
                if (selected.Count < ids.Count)
                {
                    var found = selected.Select(s => s.Id).ToHashSet();
                    var extra = await _context.Users.Where(u => ids.Contains(u.Id) && !found.Contains(u.Id)).ToListAsync();
                    selected = selected.Concat(extra).OrderByVietnameseName();
                }
                return selected;
            }

            return allClassStudents;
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

            var actIds = list.Select(a => a.Id).ToList();
            var attendanceSummary = actIds.Any()
                ? (await _context.ActivityAttendances
                    .Where(att => actIds.Contains(att.ClassActivityRequestId))
                    .ToListAsync())
                    .GroupBy(att => att.ClassActivityRequestId)
                    .ToDictionary(
                        g => g.Key,
                        g => (Present: g.Count(x => x.Status == "Present"), Total: g.Count()))
                : new Dictionary<int, (int Present, int Total)>();

            bool canCreate = isAdmin || isLeader || (isTeacher && managedClassIds.Any());

            ViewBag.CanCreate = canCreate;
            ViewBag.IsLeader = isLeader;
            ViewBag.CanManage = canCreate;
            ViewBag.ManagedClassIds = managedClassIds;
            ViewBag.CurrentUserId = userId;
            ViewBag.ParticipantNameMap = userNameMap;
            ViewBag.AttendanceSummary = attendanceSummary;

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
            if (!allowedClasses.Any()) return Forbid();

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
                        m.Status == "Pending" && m.RoomId.HasValue && m.RequestType != "CancelSession" && m.TargetDate == req.TargetDate &&
                        m.StartPeriod <= req.EndPeriod && m.EndPeriod >= req.StartPeriod &&
                        m.RoomId.Value == req.RoomId.Value);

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

                req.Status = "Approved";
                req.CreatedAt = DateTime.Now;
                req.ApprovedByUserId = userId;
                req.ApprovedByRole = posterRole;
                req.ApprovedAt = DateTime.Now;
                _context.ClassActivityRequests.Add(req);

                var room = req.RoomId.HasValue ? await _context.Rooms.FindAsync(req.RoomId.Value) : null;
                var locDisplay = !string.IsNullOrWhiteSpace(req.CustomLocation) ? req.CustomLocation : (room?.RoomName ?? "-");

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
                await _audit.LogAsync("Create", "ClassActivity", req.Id.ToString(),
                    $"{posterRole} đăng hoạt động '{req.Title}' lớp {targetClass.ClassCode} ngày {req.TargetDate:dd/MM/yyyy} tại {locDisplay}.");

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

        // 3a. ĐIỂM DANH HOẠT ĐỘNG LỚP (GET) — LỚP TRƯỞNG / BÍ THƯ / GVCN / ADMIN
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpGet]
        public async Task<IActionResult> Attendance(int id)
        {
            var act = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .Include(a => a.Room)
                .Include(a => a.CreatedByUser)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (act == null) return NotFound();

            if (!await CanManageActivityAsync(act)) return Forbid();

            var students = await GetEligibleStudentsForActivityAsync(act);
            var existingMap = (await _context.ActivityAttendances
                .Where(a => a.ClassActivityRequestId == id)
                .ToListAsync())
                .ToDictionary(a => a.StudentUserId, a => a);

            ViewBag.Students = students;
            ViewBag.AttendanceMap = existingMap;
            return View(act);
        }

        // 3b. LƯU ĐIỂM DANH HOẠT ĐỘNG LỚP (POST)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveAttendance(int id, List<int>? studentIds, List<string>? statuses, List<string?>? notes)
        {
            var act = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (act == null) return NotFound();

            if (!await CanManageActivityAsync(act)) return Forbid();

            studentIds ??= new List<int>();
            statuses ??= new List<string>();
            notes ??= new List<string?>();

            var existingMap = (await _context.ActivityAttendances
                .Where(a => a.ClassActivityRequestId == id)
                .ToListAsync())
                .ToDictionary(a => a.StudentUserId, a => a);

            var markerId = GetUserId();
            int presentCount = 0;
            int absentCount = 0;
            int excusedCount = 0;

            for (int i = 0; i < studentIds.Count; i++)
            {
                int sid = studentIds[i];
                if (sid <= 0) continue;

                var rawStatus = i < statuses.Count ? statuses[i] : "Present";
                string status = rawStatus switch
                {
                    "Absent" => "Absent",
                    "Excused" => "Excused",
                    _ => "Present"
                };

                if (status == "Present") presentCount++;
                else if (status == "Absent") absentCount++;
                else excusedCount++;

                var note = i < notes.Count && !string.IsNullOrWhiteSpace(notes[i]) ? notes[i]!.Trim() : null;

                if (existingMap.TryGetValue(sid, out var row))
                {
                    row.Status = status;
                    row.Note = note;
                    row.MarkedAt = DateTime.Now;
                    row.MarkedByUserId = markerId;
                }
                else
                {
                    _context.ActivityAttendances.Add(new ActivityAttendance
                    {
                        ClassActivityRequestId = id,
                        StudentUserId = sid,
                        Status = status,
                        Note = note,
                        MarkedAt = DateTime.Now,
                        MarkedByUserId = markerId
                    });
                }
            }

            await _context.SaveChangesAsync();
            await _audit.LogAsync("Attendance", "ClassActivity", id.ToString(),
                $"Điểm danh hoạt động '{act.Title}' lớp {act.SchoolClass?.ClassCode}: Có mặt {presentCount}, Vắng {absentCount}, Có phép {excusedCount}.");

            TempData["Success"] = _lang.T(
                $"Đã lưu điểm danh hoạt động '{act.Title}': Có mặt {presentCount}, Vắng {absentCount}, Có phép {excusedCount}!",
                $"Saved attendance for '{act.Title}': Present {presentCount}, Absent {absentCount}, Excused {excusedCount}!"
            );
            return RedirectToAction(nameof(Attendance), new { id });
        }

        // 3c. XUẤT EXCEL MINH CHỨNG ĐIỂM RÈN LUYỆN HOẠT ĐỘNG LỚP (.xlsx)
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpGet]
        public async Task<IActionResult> ExportAttendanceExcel(int id)
        {
            var act = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                    .ThenInclude(c => c!.HomeroomTeacher)
                .Include(a => a.Room)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (act == null) return NotFound();

            if (!await CanManageActivityAsync(act)) return Forbid();

            var students = await GetEligibleStudentsForActivityAsync(act);
            var existingMap = (await _context.ActivityAttendances
                .Where(a => a.ClassActivityRequestId == id)
                .ToListAsync())
                .ToDictionary(a => a.StudentUserId, a => a);

            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Điểm danh ĐRL");

            ws.Cell(1, 1).Value = "BẢNG ĐIỂM DANH HOẠT ĐỘNG LỚP (MINH CHỨNG ĐIỂM RÈN LUYỆN)";
            ws.Range(1, 1, 1, 6).Merge();
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 13;
            ws.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(1, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#15803d");
            ws.Cell(1, 1).Style.Font.FontColor = XLColor.White;

            ws.Cell(2, 1).Value = $"Hoạt động: {act.Title} ({act.ActivityType})";
            ws.Range(2, 1, 2, 6).Merge();
            ws.Cell(2, 1).Style.Font.Bold = true;

            ws.Cell(3, 1).Value = $"Lớp: {act.SchoolClass?.ClassCode} | Ngày: {act.TargetDate:dd/MM/yyyy} (Tiết {act.StartPeriod}-{act.EndPeriod}) | Địa điểm: {act.DisplayLocation}";
            ws.Range(3, 1, 3, 6).Merge();

            string[] headers = { "STT", "Mã SV / Tài khoản", "Họ và tên", "Email trường", "Trạng thái", "Ghi chú" };
            for (int c = 0; c < headers.Length; c++)
            {
                ws.Cell(5, c + 1).Value = headers[c];
                ws.Cell(5, c + 1).Style.Font.Bold = true;
                ws.Cell(5, c + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#1e293b");
                ws.Cell(5, c + 1).Style.Font.FontColor = XLColor.White;
                ws.Cell(5, c + 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            int r = 6;
            int idx = 1;
            int present = 0, absent = 0, excused = 0, unmarked = 0;

            foreach (var st in students)
            {
                existingMap.TryGetValue(st.Id, out var att);
                string statusText;
                if (att == null)
                {
                    statusText = "Chưa điểm danh";
                    unmarked++;
                }
                else if (att.Status == "Present")
                {
                    statusText = "Có mặt";
                    present++;
                }
                else if (att.Status == "Absent")
                {
                    statusText = "Vắng";
                    absent++;
                }
                else
                {
                    statusText = "Có phép";
                    excused++;
                }

                ws.Cell(r, 1).Value = idx++;
                ws.Cell(r, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                ws.Cell(r, 2).Value = st.Username;
                ws.Cell(r, 3).Value = st.FullName ?? st.Username;
                ws.Cell(r, 4).Value = st.SchoolEmail ?? "";
                ws.Cell(r, 5).Value = statusText;
                ws.Cell(r, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                if (att?.Status == "Present") ws.Cell(r, 5).Style.Font.FontColor = XLColor.FromHtml("#15803d");
                else if (att?.Status == "Absent") ws.Cell(r, 5).Style.Font.FontColor = XLColor.FromHtml("#b91c1c");
                ws.Cell(r, 6).Value = att?.Note ?? "";
                r++;
            }

            var dataRange = ws.Range(5, 1, Math.Max(5, r - 1), 6);
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

            r++;
            double rate = students.Count > 0 ? Math.Round(100.0 * present / students.Count, 1) : 0;
            ws.Cell(r, 1).Value = $"TỔNG KẾT: Tổng số {students.Count} SV | Có mặt: {present} ({rate}%) | Vắng: {absent} | Có phép: {excused}" +
                                  (unmarked > 0 ? $" | Chưa điểm danh: {unmarked}" : "");
            ws.Range(r, 1, r, 6).Merge();
            ws.Cell(r, 1).Style.Font.Bold = true;

            r += 2;
            ws.Cell(r, 2).Value = "Người lập danh sách (Lớp trưởng / Bí thư)";
            ws.Cell(r, 5).Value = $"Giảng viên chủ nhiệm ({act.SchoolClass?.HomeroomTeacher?.FullName ?? ""})";
            ws.Cell(r, 2).Style.Font.Bold = true;
            ws.Cell(r, 5).Style.Font.Bold = true;

            ws.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            wb.SaveAs(stream);
            var safeClass = (act.SchoolClass?.ClassCode ?? "Lop").Replace(" ", "_");
            var fileName = $"DiemDanh_{safeClass}_{act.TargetDate:yyyyMMdd}.xlsx";
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // 4. HỦY / XÓA HOẠT ĐỘNG
        [Authorize(Roles = "Student,Teacher,Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var req = await _context.ClassActivityRequests
                .Include(a => a.SchoolClass)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (req == null) return RedirectToAction(nameof(Index));

            if (!await CanManageActivityAsync(req)) return Forbid();

            var title = req.Title;
            var clsCode = req.SchoolClass?.ClassCode ?? $"#{req.ClassId}";
            _context.ClassActivityRequests.Remove(req);
            await _context.SaveChangesAsync();

            await _audit.LogAsync("Delete", "ClassActivity", id.ToString(),
                $"Hủy/xóa hoạt động '{title}' lớp {clsCode} (ngày {req.TargetDate:dd/MM/yyyy}).");

            TempData["Success"] = _lang.T($"Đã hủy/xóa hoạt động '{title}'.", $"Removed activity '{title}'.");
            return RedirectToAction(nameof(Index));
        }

        // Giữ lại Approve cho yêu cầu Pending cũ nếu tồn tại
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
