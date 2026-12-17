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
    public class SchedulesController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;
        private readonly TomorrowScheduleService _tomorrowService;

        public SchedulesController(TimetableContext context, LanguageService lang, TomorrowScheduleService tomorrowService)
        {
            _context = context;
            _lang = lang;
            _tomorrowService = tomorrowService;
        }

        // Lấy danh sách tất cả các lớp đơn lẻ (từ bảng Classes, Schedules và Users)
        private async Task<List<string>> GetAllDistinctClassesAsync()
        {
            var schoolClasses = await _context.Classes.Select(c => c.ClassCode).ToListAsync();
            var scheduleClasses = await _context.Schedules.Select(s => s.ClassName).ToListAsync();
            var userClasses = await _context.Users
                .Where(u => u.ClassName != null && u.ClassName != "")
                .Select(u => u.ClassName!)
                .ToListAsync();

            return schoolClasses
                .Concat(scheduleClasses)
                .Concat(userClasses)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .SelectMany(c => c.Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c)
                .ToList();
        }

        private static string NormalizeClassNames(string? rawClassName)
        {
            if (string.IsNullOrWhiteSpace(rawClassName)) return string.Empty;
            var list = rawClassName
                .Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return string.Join(", ", list);
        }

        private static bool DatesOverlap(DateTime? startA, DateTime? endA, DateTime? startB, DateTime? endB)
        {
            var sA = startA?.Date ?? DateTime.MinValue;
            var eA = endA?.Date ?? DateTime.MaxValue;
            var sB = startB?.Date ?? DateTime.MinValue;
            var eB = endB?.Date ?? DateTime.MaxValue;
            return sA <= eB && sB <= eA;
        }

        private async Task PopulateDropdownsAsync(Schedule? schedule = null)
        {
            var periodItems = (await _context.Periods
                .OrderBy(p => p.PeriodNumber)
                .ToListAsync())
                .Select(p =>
                {
                    var pName = _lang.PeriodDisplay(p.PeriodName, p.PeriodNumber);
                    return new
                    {
                        p.PeriodNumber,
                        DisplayText = string.IsNullOrWhiteSpace(p.TimeRange)
                            ? pName
                            : $"{pName} ({p.TimeRange})"
                    };
                })
                .ToList();

            ViewBag.SubjectId = new SelectList(_context.Subjects, "SubjectId", "SubjectName", schedule?.SubjectId);
            ViewBag.TeacherId = new SelectList(_context.Teachers, "TeacherId", "FullName", schedule?.TeacherId);
            ViewBag.RoomId = new SelectList(_context.Rooms, "RoomId", "RoomName", schedule?.RoomId);
            ViewBag.StartPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", schedule?.StartPeriod ?? 1);
            ViewBag.EndPeriod = new SelectList(periodItems, "PeriodNumber", "DisplayText", schedule?.EndPeriod ?? 4);
            ViewBag.ExistingClasses = await GetAllDistinctClassesAsync();
        }

        private async Task<string?> CheckConflictAsync(Schedule schedule)
        {
            var candidates = await _context.Schedules
                .Include(s => s.Subject)
                .Where(s => s.ScheduleId != schedule.ScheduleId
                         && s.DayOfWeek == schedule.DayOfWeek
                         && s.StartPeriod <= schedule.EndPeriod
                         && s.EndPeriod >= schedule.StartPeriod)
                .ToListAsync();

            var activeConflicts = candidates
                .Where(s => DatesOverlap(s.StartDate, s.EndDate, schedule.StartDate, schedule.EndDate))
                .ToList();

            var dayText = _lang.DayName(schedule.DayOfWeek);

            var roomConflict = activeConflicts.FirstOrDefault(s => s.RoomId == schedule.RoomId);
            if (roomConflict != null)
            {
                return _lang.T(
                    $"Trùng phòng: Phòng này đã xếp cho lớp {roomConflict.ClassName} (môn {roomConflict.Subject?.SubjectName}, Tiết {roomConflict.StartPeriod} - {roomConflict.EndPeriod}) vào {dayText}!",
                    $"Room conflict: This room is booked for class {roomConflict.ClassName} ({roomConflict.Subject?.SubjectName}, P{roomConflict.StartPeriod}-P{roomConflict.EndPeriod}) on {dayText}!"
                );
            }

            var teacherConflict = activeConflicts.FirstOrDefault(s => s.TeacherId == schedule.TeacherId);
            if (teacherConflict != null)
            {
                return _lang.T(
                    $"Trùng giảng viên: Giảng viên này đã dạy lớp {teacherConflict.ClassName} (môn {teacherConflict.Subject?.SubjectName}, Tiết {teacherConflict.StartPeriod} - {teacherConflict.EndPeriod}) vào {dayText}!",
                    $"Lecturer conflict: This lecturer already teaches {teacherConflict.ClassName} ({teacherConflict.Subject?.SubjectName}, P{teacherConflict.StartPeriod}-P{teacherConflict.EndPeriod}) on {dayText}!"
                );
            }

            var targetClasses = schedule.GetClassList();
            foreach (var existing in activeConflicts)
            {
                var existingClasses = existing.GetClassList();
                var dupClass = targetClasses.FirstOrDefault(tc =>
                    existingClasses.Any(ec => string.Equals(ec, tc, StringComparison.OrdinalIgnoreCase)));
                if (dupClass != null)
                {
                    return _lang.T(
                        $"Trùng lịch lớp: Lớp {dupClass} đã có lịch học môn {existing.Subject?.SubjectName} (Tiết {existing.StartPeriod} - {existing.EndPeriod}) vào {dayText}!",
                        $"Class conflict: Class {dupClass} already has {existing.Subject?.SubjectName} (P{existing.StartPeriod}-P{existing.EndPeriod}) on {dayText}!"
                    );
                }
            }

            return null;
        }

        // 1. HIỂN THỊ LƯỚI THỜI KHÓA BIỂU 3 BUỔI (SÁNG - CHIỀU - TỐI), LỊCH CÁ NHÂN, HOẠT ĐỘNG LỚP & THỐNG KÊ GV
        [Authorize]
        public async Task<IActionResult> Index(string? className, int? teacherId, int? roomId, DateTime? weekDate, bool viewAll = false)
        {
            var refDate = (weekDate ?? DateTime.Today).Date;
            int diffFromMonday = ((int)refDate.DayOfWeek + 6) % 7;
            DateTime weekStart = refDate.AddDays(-diffFromMonday); // Thứ 2
            DateTime weekEnd = weekStart.AddDays(6);               // Chủ nhật

            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId);
            int.TryParse(User.FindFirstValue("TeacherId"), out var currentTeacherId);
            int.TryParse(User.FindFirstValue("ClassId"), out var currentClassId);

            bool isAdmin = User.IsInRole("Admin");
            bool isTeacher = User.IsInRole("Teacher");
            bool isStudent = User.IsInRole("Student");
            string? studentClass = User.FindFirstValue("ClassName");

            // Nếu là Giảng viên và không chọn lọc lớp cụ thể & không bật viewAll -> mặc định lọc đúng lịch dạy của Giảng viên đó
            int? effectiveTeacherId = teacherId;
            if (isTeacher && !viewAll && string.IsNullOrWhiteSpace(className) && !teacherId.HasValue && currentTeacherId > 0)
            {
                effectiveTeacherId = currentTeacherId;
            }

            var query = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .AsQueryable();

            if (effectiveTeacherId.HasValue)
            {
                query = query.Where(s => s.TeacherId == effectiveTeacherId.Value);
            }
            if (roomId.HasValue)
            {
                query = query.Where(s => s.RoomId == roomId.Value);
            }

            var allMatching = await query
                .OrderBy(s => s.DayOfWeek)
                .ThenBy(s => s.StartPeriod)
                .ThenBy(s => s.EndPeriod)
                .ToListAsync();

            // Lọc lịch hoạt động trong tuần đang xem
            var schedules = allMatching.Where(s =>
            {
                var sessionDate = weekStart.AddDays(s.DayOfWeek - 2);
                if (s.StartDate.HasValue && sessionDate < s.StartDate.Value.Date) return false;
                if (s.EndDate.HasValue && sessionDate > s.EndDate.Value.Date) return false;
                return true;
            }).ToList();

            if (isStudent)
            {
                if (!string.IsNullOrWhiteSpace(studentClass))
                {
                    var target = studentClass.Trim();
                    schedules = schedules
                        .Where(s => s.GetClassList().Any(c => string.Equals(c, target, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
                else
                {
                    schedules = new List<Schedule>();
                }
            }
            else if (!string.IsNullOrWhiteSpace(className))
            {
                var target = className.Trim();
                schedules = schedules
                    .Where(s => s.GetClassList().Any(c => string.Equals(c, target, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            // Lấy các Hoạt động ngoài giờ đã được duyệt trong tuần đang xem
            var approvedActivitiesQuery = _context.ClassActivityRequests
                .Include(a => a.Room)
                .Include(a => a.SchoolClass)
                .Where(a => a.Status == "Approved" && a.TargetDate >= weekStart && a.TargetDate <= weekEnd);

            var approvedActivities = await approvedActivitiesQuery.ToListAsync();
            if (isStudent && currentClassId > 0)
            {
                approvedActivities = approvedActivities
                    .Where(a => a.ClassId == currentClassId && a.IsStudentIncluded(currentUserId))
                    .ToList();
            }
            else if (!string.IsNullOrWhiteSpace(className))
            {
                approvedActivities = approvedActivities
                    .Where(a => a.SchoolClass != null && string.Equals(a.SchoolClass.ClassCode, className.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            else if (isTeacher && effectiveTeacherId == currentTeacherId)
            {
                var hrClassIds = await _context.Classes
                    .Where(c => c.HomeroomTeacherId == currentTeacherId)
                    .Select(c => c.ClassId)
                    .ToListAsync();
                approvedActivities = approvedActivities.Where(a => hrClassIds.Contains(a.ClassId)).ToList();
            }

            // Lấy Lịch tự do cá nhân của người dùng đang đăng nhập trong tuần đang xem
            var personalEvents = new List<PersonalEvent>();
            if (currentUserId > 0)
            {
                personalEvents = await _context.PersonalEvents
                    .Where(e => e.UserId == currentUserId && e.TargetDate >= weekStart && e.TargetDate <= weekEnd)
                    .OrderBy(e => e.TargetDate)
                    .ThenBy(e => e.StartPeriod)
                    .ToListAsync();
            }

            // Kiểm tra quyền Lớp trưởng / Bí thư cho Sinh viên
            bool isClassLeader = false;
            if (isStudent && currentUserId > 0)
            {
                isClassLeader = await _context.Classes.AnyAsync(c =>
                    c.MonitorUserId == currentUserId || c.SecretaryUserId == currentUserId);
            }

            // Thống kê cho Giảng viên (số buổi dạy, tổng số tiết tuần này, lớp chủ nhiệm)
            if (isTeacher && currentTeacherId > 0)
            {
                var myWeekSchedules = await _context.Schedules
                    .Include(s => s.Subject)
                    .Where(s => s.TeacherId == currentTeacherId)
                    .ToListAsync();

                var activeMyWeek = myWeekSchedules.Where(s =>
                {
                    var d = weekStart.AddDays(s.DayOfWeek - 2);
                    return (!s.StartDate.HasValue || d >= s.StartDate.Value.Date) &&
                           (!s.EndDate.HasValue || d <= s.EndDate.Value.Date);
                }).ToList();

                ViewBag.TeacherSessionCount = activeMyWeek.Count;
                ViewBag.TeacherPeriodCount = activeMyWeek.Sum(s => Math.Max(1, s.EndPeriod - s.StartPeriod + 1));
                ViewBag.TeacherMakeupCount = activeMyWeek.Count(s => s.ScheduleType == "Makeup");
                ViewBag.TeacherHomeroomClasses = await _context.Classes
                    .Where(c => c.HomeroomTeacherId == currentTeacherId)
                    .Select(c => c.ClassCode)
                    .ToListAsync();
            }

            var classList = await GetAllDistinctClassesAsync();
            var periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();

            ViewBag.IsAdmin = isAdmin;
            ViewBag.IsTeacher = isTeacher;
            ViewBag.IsStudent = isStudent;
            ViewBag.IsClassLeader = isClassLeader;
            ViewBag.StudentClass = studentClass;
            ViewBag.ClassList = classList;
            ViewBag.SelectedClass = className;
            ViewBag.TeacherList = new SelectList(_context.Teachers.OrderBy(t => t.FullName), "TeacherId", "FullName", effectiveTeacherId);
            ViewBag.RoomList = new SelectList(_context.Rooms.OrderBy(r => r.RoomName), "RoomId", "RoomName", roomId);
            ViewBag.SelectedTeacherId = effectiveTeacherId;
            ViewBag.SelectedRoomId = roomId;
            ViewBag.WeekStart = weekStart;
            ViewBag.WeekEnd = weekEnd;
            ViewBag.Periods = periods;
            ViewBag.ApprovedActivities = approvedActivities;
            ViewBag.PersonalEvents = personalEvents;
            ViewBag.HasConflictEvents = personalEvents.Any(e => e.IsConflictWithMakeup);

            // Tóm tắt lịch ngày mai cho Sinh viên & Giảng viên (và đảm bảo đã sinh thông báo nhắc lịch trong ngày)
            if ((isStudent || isTeacher) && currentUserId > 0)
            {
                await _tomorrowService.EnsureTomorrowDigestNotificationAsync(currentUserId);
                ViewBag.TomorrowItems = await _tomorrowService.GetTomorrowItemsForUserAsync(currentUserId);
                ViewBag.TomorrowDate = DateTime.Today.AddDays(1);
            }

            return View(schedules);
        }

        // 2a. XẾP LỊCH MỚI (GET)
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var defaultSchedule = new Schedule { DayOfWeek = 2, StartPeriod = 1, EndPeriod = 4 };
            await PopulateDropdownsAsync(defaultSchedule);
            return View(defaultSchedule);
        }

        // 2b. XẾP LỊCH MỚI (POST)
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Schedule schedule, bool allowMerge = true)
        {
            schedule.ClassName = NormalizeClassNames(schedule.ClassName);
            schedule.ScheduleType = "Regular";

            if (string.IsNullOrWhiteSpace(schedule.ClassName))
            {
                ModelState.AddModelError("ClassName", _lang.T("Vui lòng nhập ít nhất 1 lớp học!", "Please enter at least one class!"));
            }
            if (schedule.EndPeriod < schedule.StartPeriod)
            {
                ModelState.AddModelError("EndPeriod", _lang.T("Tiết kết thúc phải lớn hơn hoặc bằng tiết bắt đầu!", "End period must be greater than or equal to start period!"));
            }
            if (schedule.StartDate.HasValue && schedule.EndDate.HasValue && schedule.EndDate.Value.Date < schedule.StartDate.Value.Date)
            {
                ModelState.AddModelError("EndDate", _lang.T("Ngày kết thúc phải lớn hơn hoặc bằng ngày bắt đầu!", "End date must be on or after start date!"));
            }

            if (ModelState.IsValid)
            {
                if (allowMerge)
                {
                    var sDate = schedule.StartDate?.Date;
                    var eDate = schedule.EndDate?.Date;
                    var sameSessions = await _context.Schedules
                        .Where(s => s.DayOfWeek == schedule.DayOfWeek
                                 && s.StartPeriod == schedule.StartPeriod
                                 && s.EndPeriod == schedule.EndPeriod
                                 && s.SubjectId == schedule.SubjectId
                                 && s.TeacherId == schedule.TeacherId
                                 && s.RoomId == schedule.RoomId)
                        .ToListAsync();

                    var exactMatch = sameSessions.FirstOrDefault(s =>
                        s.StartDate?.Date == sDate && s.EndDate?.Date == eDate);

                    if (exactMatch != null)
                    {
                        var mergedList = exactMatch.GetClassList()
                            .Concat(schedule.GetClassList())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();

                        var candidateMerged = new Schedule
                        {
                            ScheduleId = exactMatch.ScheduleId,
                            ClassName = string.Join(", ", mergedList),
                            DayOfWeek = exactMatch.DayOfWeek,
                            StartPeriod = exactMatch.StartPeriod,
                            EndPeriod = exactMatch.EndPeriod,
                            StartDate = exactMatch.StartDate,
                            EndDate = exactMatch.EndDate,
                            SubjectId = exactMatch.SubjectId,
                            TeacherId = exactMatch.TeacherId,
                            RoomId = exactMatch.RoomId
                        };

                        var mergeConflict = await CheckConflictAsync(candidateMerged);
                        if (mergeConflict != null)
                        {
                            ModelState.AddModelError(string.Empty, mergeConflict);
                        }
                        else
                        {
                            exactMatch.ClassName = candidateMerged.ClassName;
                            if (!string.IsNullOrWhiteSpace(schedule.Note) && string.IsNullOrWhiteSpace(exactMatch.Note))
                            {
                                exactMatch.Note = schedule.Note;
                            }
                            await _context.SaveChangesAsync();
                            TempData["Success"] = _lang.T(
                                $"Đã tự động ghép lớp học chung: {exactMatch.ClassName}!",
                                $"Successfully merged combined classes: {exactMatch.ClassName}!"
                            );
                            return RedirectToAction(nameof(Index), new { weekDate = schedule.StartDate?.ToString("yyyy-MM-dd") });
                        }
                    }
                }

                if (ModelState.IsValid)
                {
                    var conflictError = await CheckConflictAsync(schedule);
                    if (conflictError != null)
                    {
                        ModelState.AddModelError(string.Empty, conflictError);
                    }
                }

                if (ModelState.IsValid)
                {
                    _context.Add(schedule);
                    if (!await _context.TeacherSubjects.AnyAsync(ts => ts.TeacherId == schedule.TeacherId && ts.SubjectId == schedule.SubjectId))
                    {
                        _context.TeacherSubjects.Add(new TeacherSubject { TeacherId = schedule.TeacherId, SubjectId = schedule.SubjectId });
                    }
                    await _context.SaveChangesAsync();
                    TempData["Success"] = schedule.IsCombinedClass
                        ? _lang.T($"Đã xếp lịch học ghép cho các lớp: {schedule.ClassName}!", $"Created combined class schedule for: {schedule.ClassName}!")
                        : _lang.T($"Đã xếp lịch học cho lớp {schedule.ClassName}!", $"Created schedule for class {schedule.ClassName}!");
                    return RedirectToAction(nameof(Index), new { weekDate = schedule.StartDate?.ToString("yyyy-MM-dd") });
                }
            }

            await PopulateDropdownsAsync(schedule);
            return View(schedule);
        }

        // 2c. GHÉP THÊM 1 HOẶC NHIỀU LỚP (2, 3, 4+ LỚP HỌC CHUNG) NHANH
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JoinClass(int scheduleId, List<string>? selectedClasses, string? newClassName, string? weekDate, string? filterClassName, int? teacherId, int? roomId)
        {
            var schedule = await _context.Schedules
                .Include(s => s.Subject)
                .FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);

            if (schedule == null) return NotFound();

            var combinedInput = new List<string>();
            if (selectedClasses != null)
            {
                combinedInput.AddRange(selectedClasses.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(newClassName))
            {
                combinedInput.AddRange(NormalizeClassNames(newClassName)
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(c => c.Trim())
                    .Where(c => !string.IsNullOrEmpty(c)));
            }

            var addedClasses = combinedInput.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (!addedClasses.Any())
            {
                TempData["Error"] = _lang.T("Vui lòng chọn hoặc nhập ít nhất 1 lớp cần ghép!", "Please select or enter at least 1 class to merge!");
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            var currentClasses = schedule.GetClassList();
            var trulyNew = addedClasses
                .Where(ac => !currentClasses.Any(cc => string.Equals(cc, ac, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (!trulyNew.Any())
            {
                TempData["Error"] = _lang.T(
                    $"Các lớp {string.Join(", ", addedClasses)} đã có sẵn trong buổi học này!",
                    $"Classes {string.Join(", ", addedClasses)} are already in this session!"
                );
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            schedule.ClassName = string.Join(", ", currentClasses.Concat(trulyNew));

            var conflictError = await CheckConflictAsync(schedule);
            if (conflictError != null)
            {
                TempData["Error"] = conflictError;
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            // Tự động thêm lớp mới vào bảng Classes nếu Admin gõ tên lớp mới
            foreach (var cls in trulyNew)
            {
                if (!await _context.Classes.AnyAsync(c => c.ClassCode.ToLower() == cls.ToLower()))
                {
                    _context.Classes.Add(new SchoolClass { ClassCode = cls });
                }
            }

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T(
                $"Đã ghép chung {currentClasses.Count + trulyNew.Count} lớp môn {schedule.Subject?.SubjectName}: {schedule.ClassName}!",
                $"Merged {currentClasses.Count + trulyNew.Count} classes for {schedule.Subject?.SubjectName}: {schedule.ClassName}!"
            );
            return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
        }

        // 3a. SỬA LỊCH (GET)
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var schedule = await _context.Schedules.FindAsync(id);
            if (schedule == null) return NotFound();

            await PopulateDropdownsAsync(schedule);
            return View(schedule);
        }

        // 3b. SỬA LỊCH (POST)
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, Schedule schedule)
        {
            if (id != schedule.ScheduleId) return NotFound();

            schedule.ClassName = NormalizeClassNames(schedule.ClassName);
            if (string.IsNullOrWhiteSpace(schedule.ClassName))
            {
                ModelState.AddModelError("ClassName", _lang.T("Vui lòng nhập ít nhất 1 lớp học!", "Please enter at least one class!"));
            }
            if (schedule.EndPeriod < schedule.StartPeriod)
            {
                ModelState.AddModelError("EndPeriod", _lang.T("Tiết kết thúc phải lớn hơn hoặc bằng tiết bắt đầu!", "End period must be greater than or equal to start period!"));
            }
            if (schedule.StartDate.HasValue && schedule.EndDate.HasValue && schedule.EndDate.Value.Date < schedule.StartDate.Value.Date)
            {
                ModelState.AddModelError("EndDate", _lang.T("Ngày kết thúc phải lớn hơn hoặc bằng ngày bắt đầu!", "End date must be on or after start date!"));
            }

            if (ModelState.IsValid)
            {
                var conflictError = await CheckConflictAsync(schedule);
                if (conflictError != null)
                {
                    ModelState.AddModelError(string.Empty, conflictError);
                }
            }

            if (ModelState.IsValid)
            {
                _context.Update(schedule);
                if (!await _context.TeacherSubjects.AnyAsync(ts => ts.TeacherId == schedule.TeacherId && ts.SubjectId == schedule.SubjectId))
                {
                    _context.TeacherSubjects.Add(new TeacherSubject { TeacherId = schedule.TeacherId, SubjectId = schedule.SubjectId });
                }
                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T("Đã cập nhật lịch học thành công!", "Schedule updated successfully!");
                return RedirectToAction(nameof(Index), new { weekDate = schedule.StartDate?.ToString("yyyy-MM-dd") });
            }

            await PopulateDropdownsAsync(schedule);
            return View(schedule);
        }

        // 4a. XÓA LỊCH (GET)
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null) return NotFound();

            var schedule = await _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .FirstOrDefaultAsync(m => m.ScheduleId == id);

            if (schedule == null) return NotFound();

            return View(schedule);
        }

        // 4b. XÓA LỊCH (POST)
        [Authorize(Roles = "Admin")]
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var schedule = await _context.Schedules.FindAsync(id);
            if (schedule != null)
            {
                _context.Schedules.Remove(schedule);
                await _context.SaveChangesAsync();
                TempData["Success"] = _lang.T("Đã xóa buổi học khỏi thời khóa biểu.", "Removed session from the timetable.");
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
