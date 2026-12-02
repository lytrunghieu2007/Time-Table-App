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

        public SchedulesController(TimetableContext context, LanguageService lang)
        {
            _context = context;
            _lang = lang;
        }

        // Lấy danh sách tất cả các lớp đơn lẻ (tách từ cả lớp ghép & danh sách sinh viên)
        private async Task<List<string>> GetAllDistinctClassesAsync()
        {
            var scheduleClasses = await _context.Schedules
                .Select(s => s.ClassName)
                .ToListAsync();

            var userClasses = await _context.Users
                .Where(u => u.ClassName != null && u.ClassName != "")
                .Select(u => u.ClassName!)
                .ToListAsync();

            return scheduleClasses
                .Concat(userClasses)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .SelectMany(c => c.Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c)
                .ToList();
        }

        // Chuẩn hóa chuỗi tên lớp (VD: "CNTT-K21A, CNTT-K21B")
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

        // Kiểm tra 2 khoảng ngày có giao nhau không (null = không giới hạn đầu/cuối)
        private static bool DatesOverlap(DateTime? startA, DateTime? endA, DateTime? startB, DateTime? endB)
        {
            var sA = startA?.Date ?? DateTime.MinValue;
            var eA = endA?.Date ?? DateTime.MaxValue;
            var sB = startB?.Date ?? DateTime.MinValue;
            var eB = endB?.Date ?? DateTime.MaxValue;
            return sA <= eB && sB <= eA;
        }

        // Hàm phụ trợ: Nạp dữ liệu cho các Dropdown Môn học, Giảng viên, Phòng học, Từ tiết - Đến tiết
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

        // Hàm phụ trợ: Kiểm tra trùng Phòng học, Giảng viên và từng Lớp học (có xét khoảng ngày & lớp ghép)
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

            // 1. Kiểm tra trùng Phòng học
            var roomConflict = activeConflicts.FirstOrDefault(s => s.RoomId == schedule.RoomId);
            if (roomConflict != null)
            {
                return _lang.T(
                    $"Trùng phòng: Phòng này đã xếp cho lớp {roomConflict.ClassName} (môn {roomConflict.Subject?.SubjectName}, Tiết {roomConflict.StartPeriod} - {roomConflict.EndPeriod}) vào {dayText}! Nếu muốn học chung, hãy dùng chức năng Ghép lớp.",
                    $"Room conflict: This room is already booked for class {roomConflict.ClassName} ({roomConflict.Subject?.SubjectName}, Period {roomConflict.StartPeriod} - {roomConflict.EndPeriod}) on {dayText}! Use Merge Classes if they study together."
                );
            }

            // 2. Kiểm tra trùng Giảng viên
            var teacherConflict = activeConflicts.FirstOrDefault(s => s.TeacherId == schedule.TeacherId);
            if (teacherConflict != null)
            {
                return _lang.T(
                    $"Trùng giảng viên: Giảng viên này đã dạy lớp {teacherConflict.ClassName} (môn {teacherConflict.Subject?.SubjectName}, Tiết {teacherConflict.StartPeriod} - {teacherConflict.EndPeriod}) vào {dayText}!",
                    $"Lecturer conflict: This lecturer is already teaching class {teacherConflict.ClassName} ({teacherConflict.Subject?.SubjectName}, Period {teacherConflict.StartPeriod} - {teacherConflict.EndPeriod}) on {dayText}!"
                );
            }

            // 3. Kiểm tra trùng từng Lớp học (kể cả khi lớp nằm trong nhóm lớp ghép)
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
                        $"Class conflict: Class {dupClass} already has {existing.Subject?.SubjectName} (Period {existing.StartPeriod} - {existing.EndPeriod}) on {dayText}!"
                    );
                }
            }

            return null;
        }

        // 1. HIỂN THỊ LƯỚI THỜI KHÓA BIỂU THEO TUẦN (CÓ NGÀY THÁNG NĂM) & LỌC DỮ LIỆU
        [Authorize]
        public async Task<IActionResult> Index(string? className, int? teacherId, int? roomId, DateTime? weekDate)
        {
            var refDate = (weekDate ?? DateTime.Today).Date;
            int diffFromMonday = ((int)refDate.DayOfWeek + 6) % 7;
            DateTime weekStart = refDate.AddDays(-diffFromMonday); // Thứ 2 / Monday
            DateTime weekEnd = weekStart.AddDays(5);               // Thứ 7 / Saturday

            var query = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .AsQueryable();

            if (teacherId.HasValue)
            {
                query = query.Where(s => s.TeacherId == teacherId.Value);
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

            var schedules = allMatching.Where(s =>
            {
                var sessionDate = weekStart.AddDays(s.DayOfWeek - 2);
                if (s.StartDate.HasValue && sessionDate < s.StartDate.Value.Date) return false;
                if (s.EndDate.HasValue && sessionDate > s.EndDate.Value.Date) return false;
                return true;
            }).ToList();

            bool isStudent = User.IsInRole("Student");
            string? studentClass = User.FindFirstValue("ClassName");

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

            var classList = await GetAllDistinctClassesAsync();

            ViewBag.IsStudent = isStudent;
            ViewBag.StudentClass = studentClass;
            ViewBag.ClassList = classList;
            ViewBag.SelectedClass = className;
            ViewBag.TeacherList = new SelectList(_context.Teachers, "TeacherId", "FullName", teacherId);
            ViewBag.RoomList = new SelectList(_context.Rooms, "RoomId", "RoomName", roomId);
            ViewBag.SelectedTeacherId = teacherId;
            ViewBag.SelectedRoomId = roomId;
            ViewBag.WeekStart = weekStart;
            ViewBag.WeekEnd = weekEnd;
            ViewBag.Periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();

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

        // 2c. GHÉP THÊM LỚP NHANH TRỰC TIẾP TRÊN LƯỚI THỜI KHÓA BIỂU (POST)
        [Authorize(Roles = "Admin")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JoinClass(int scheduleId, string newClassName, string? weekDate, string? filterClassName, int? teacherId, int? roomId)
        {
            var schedule = await _context.Schedules
                .Include(s => s.Subject)
                .FirstOrDefaultAsync(s => s.ScheduleId == scheduleId);

            if (schedule == null) return NotFound();

            var addedClasses = NormalizeClassNames(newClassName)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .ToList();

            if (!addedClasses.Any())
            {
                TempData["Error"] = _lang.T("Vui lòng nhập tên lớp cần ghép!", "Please enter a class name to merge!");
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            var currentClasses = schedule.GetClassList();
            var trulyNew = addedClasses
                .Where(ac => !currentClasses.Any(cc => string.Equals(cc, ac, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (!trulyNew.Any())
            {
                TempData["Error"] = _lang.T(
                    $"Lớp {string.Join(", ", addedClasses)} đã có sẵn trong buổi học này!",
                    $"Class {string.Join(", ", addedClasses)} is already in this session!"
                );
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            var combinedClasses = currentClasses.Concat(trulyNew).ToList();
            schedule.ClassName = string.Join(", ", combinedClasses);

            var conflictError = await CheckConflictAsync(schedule);
            if (conflictError != null)
            {
                TempData["Error"] = conflictError;
                return RedirectToAction(nameof(Index), new { className = filterClassName, teacherId, roomId, weekDate });
            }

            await _context.SaveChangesAsync();
            TempData["Success"] = _lang.T(
                $"Đã ghép lớp học chung môn {schedule.Subject?.SubjectName}: {schedule.ClassName}!",
                $"Merged combined class for {schedule.Subject?.SubjectName}: {schedule.ClassName}!"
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