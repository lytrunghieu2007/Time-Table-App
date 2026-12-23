using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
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
        private readonly AuditLogService _audit;

        public SchedulesController(
            TimetableContext context,
            LanguageService lang,
            TomorrowScheduleService tomorrowService,
            AuditLogService audit)
        {
            _context = context;
            _lang = lang;
            _tomorrowService = tomorrowService;
            _audit = audit;
        }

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

        private async Task<Semester?> GetActiveSemesterAsync()
        {
            return await _context.Semesters.FirstOrDefaultAsync(s => s.IsActive)
                ?? await _context.Semesters.OrderByDescending(s => s.StartDate).FirstOrDefaultAsync();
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

            var semesters = await _context.Semesters
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.StartDate)
                .ToListAsync();
            var defaultSemId = schedule?.SemesterId ?? semesters.FirstOrDefault(s => s.IsActive)?.SemesterId;

            ViewBag.SubjectId = new SelectList(_context.Subjects.OrderBy(s => s.SubjectName), "SubjectId", "SubjectName", schedule?.SubjectId);
            ViewBag.TeacherId = new SelectList(_context.Teachers.OrderBy(t => t.FullName), "TeacherId", "FullName", schedule?.TeacherId);
            ViewBag.RoomId = new SelectList(_context.Rooms.OrderBy(r => r.RoomName), "RoomId", "RoomName", schedule?.RoomId);
            ViewBag.SemesterId = new SelectList(semesters, "SemesterId", "Name", defaultSemId);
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

        private sealed class TimetableQueryResult
        {
            public DateTime WeekStart { get; set; }
            public DateTime WeekEnd { get; set; }
            public int? EffectiveTeacherId { get; set; }
            public int? SelectedSemesterId { get; set; }
            public Semester? ActiveSemester { get; set; }
            public List<Semester> AllSemesters { get; set; } = new();
            public List<Period> Periods { get; set; } = new();
            public List<Schedule> Schedules { get; set; } = new();
            public List<ClassActivityRequest> ApprovedActivities { get; set; } = new();
            public List<PersonalEvent> PersonalEvents { get; set; } = new();
        }

        private async Task<TimetableQueryResult> LoadFilteredTimetableAsync(
            string? className,
            int? teacherId,
            int? roomId,
            int? semesterId,
            DateTime? weekDate,
            bool viewAll)
        {
            var refDate = (weekDate ?? DateTime.Today).Date;
            int diffFromMonday = ((int)refDate.DayOfWeek + 6) % 7;
            DateTime weekStart = refDate.AddDays(-diffFromMonday);
            DateTime weekEnd = weekStart.AddDays(6);

            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId);
            int.TryParse(User.FindFirstValue("TeacherId"), out var currentTeacherId);
            int.TryParse(User.FindFirstValue("ClassId"), out var currentClassId);

            bool isTeacher = User.IsInRole("Teacher");
            bool isStudent = User.IsInRole("Student");
            string? studentClass = User.FindFirstValue("ClassName");

            var allSemesters = await _context.Semesters
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.StartDate)
                .ToListAsync();
            var activeSemester = allSemesters.FirstOrDefault(s => s.IsActive) ?? allSemesters.FirstOrDefault();

            // semesterId == 0 => xem Tất cả học kỳ; semesterId == null => mặc định học kỳ đang hoạt động
            int? effectiveSemesterId = semesterId.HasValue
                ? (semesterId.Value > 0 ? semesterId.Value : null)
                : activeSemester?.SemesterId;

            int? effectiveTeacherId = teacherId;
            if (isTeacher && !viewAll && string.IsNullOrWhiteSpace(className) && !teacherId.HasValue && currentTeacherId > 0)
            {
                effectiveTeacherId = currentTeacherId;
            }

            var query = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .Include(s => s.Semester)
                .AsQueryable();

            if (effectiveSemesterId.HasValue)
            {
                query = query.Where(s => s.SemesterId == effectiveSemesterId.Value || s.SemesterId == null);
            }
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

            var approvedActivities = await _context.ClassActivityRequests
                .Include(a => a.Room)
                .Include(a => a.SchoolClass)
                .Where(a => a.Status == "Approved" && a.TargetDate >= weekStart && a.TargetDate <= weekEnd)
                .ToListAsync();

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

            var personalEvents = new List<PersonalEvent>();
            if (currentUserId > 0)
            {
                personalEvents = await _context.PersonalEvents
                    .Where(e => e.UserId == currentUserId && e.TargetDate >= weekStart && e.TargetDate <= weekEnd)
                    .OrderBy(e => e.TargetDate)
                    .ThenBy(e => e.StartPeriod)
                    .ToListAsync();
            }

            var periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();

            return new TimetableQueryResult
            {
                WeekStart = weekStart,
                WeekEnd = weekEnd,
                EffectiveTeacherId = effectiveTeacherId,
                SelectedSemesterId = semesterId ?? activeSemester?.SemesterId ?? 0,
                ActiveSemester = activeSemester,
                AllSemesters = allSemesters,
                Periods = periods,
                Schedules = schedules,
                ApprovedActivities = approvedActivities,
                PersonalEvents = personalEvents
            };
        }

        // 1. HIỂN THỊ LƯỚI THỜI KHÓA BIỂU 3 BUỔI (SÁNG - CHIỀU - TỐI), LỌC HỌC KỲ, LỊCH CÁ NHÂN & HOẠT ĐỘNG LỚP
        [Authorize]
        public async Task<IActionResult> Index(string? className, int? teacherId, int? roomId, int? semesterId, DateTime? weekDate, bool viewAll = false, string? viewMode = null)
        {
            var data = await LoadFilteredTimetableAsync(className, teacherId, roomId, semesterId, weekDate, viewAll);

            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var currentUserId);
            int.TryParse(User.FindFirstValue("TeacherId"), out var currentTeacherId);

            bool isAdmin = User.IsInRole("Admin");
            bool isTeacher = User.IsInRole("Teacher");
            bool isStudent = User.IsInRole("Student");
            string? studentClass = User.FindFirstValue("ClassName");

            bool hasSpecificFilter = !string.IsNullOrWhiteSpace(className) || teacherId.HasValue || roomId.HasValue;
            bool adminSummaryMode = isAdmin && !hasSpecificFilter && !string.Equals(viewMode, "detail", StringComparison.OrdinalIgnoreCase);

            bool isClassLeader = false;
            if (isStudent && currentUserId > 0)
            {
                isClassLeader = await _context.Classes.AnyAsync(c =>
                    c.MonitorUserId == currentUserId || c.SecretaryUserId == currentUserId);
            }

            if (isTeacher && currentTeacherId > 0)
            {
                var myWeekSchedules = await _context.Schedules
                    .Include(s => s.Subject)
                    .Where(s => s.TeacherId == currentTeacherId)
                    .ToListAsync();

                var activeMyWeek = myWeekSchedules.Where(s =>
                {
                    var d = data.WeekStart.AddDays(s.DayOfWeek - 2);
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

            ViewBag.IsAdmin = isAdmin;
            ViewBag.IsTeacher = isTeacher;
            ViewBag.IsStudent = isStudent;
            ViewBag.IsClassLeader = isClassLeader;
            ViewBag.AdminSummaryMode = adminSummaryMode;
            ViewBag.HasSpecificFilter = hasSpecificFilter;
            ViewBag.ViewMode = adminSummaryMode ? "summary" : "detail";
            ViewBag.TotalRoomsCount = await _context.Rooms.CountAsync();
            ViewBag.StudentClass = studentClass;
            ViewBag.ClassList = await GetAllDistinctClassesAsync();
            ViewBag.SelectedClass = className;
            ViewBag.TeacherList = new SelectList(_context.Teachers.OrderBy(t => t.FullName), "TeacherId", "FullName", data.EffectiveTeacherId);
            ViewBag.RoomList = new SelectList(_context.Rooms.OrderBy(r => r.RoomName), "RoomId", "RoomName", roomId);
            ViewBag.Semesters = data.AllSemesters;
            ViewBag.SelectedSemesterId = data.SelectedSemesterId ?? 0;
            ViewBag.SelectedSemesterName = data.AllSemesters.FirstOrDefault(s => s.SemesterId == data.SelectedSemesterId)?.Name;
            ViewBag.SelectedTeacherId = data.EffectiveTeacherId;
            ViewBag.SelectedRoomId = roomId;
            ViewBag.WeekStart = data.WeekStart;
            ViewBag.WeekEnd = data.WeekEnd;
            ViewBag.Periods = data.Periods;
            ViewBag.ApprovedActivities = data.ApprovedActivities;
            ViewBag.PersonalEvents = data.PersonalEvents;
            ViewBag.HasConflictEvents = data.PersonalEvents.Any(e => e.IsConflictWithMakeup);

            if ((isStudent || isTeacher) && currentUserId > 0)
            {
                await _tomorrowService.EnsureTomorrowDigestNotificationAsync(currentUserId);
                ViewBag.TomorrowItems = await _tomorrowService.GetTomorrowItemsForUserAsync(currentUserId);
                ViewBag.TomorrowDate = DateTime.Today.AddDays(1);
            }

            return View(data.Schedules);
        }

        private static string ExtractBuildingName(string? roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName)) return "Khác";
            var clean = roomName.Trim().ToUpperInvariant();
            var dotIdx = clean.IndexOf('.');
            if (dotIdx > 0 && dotIdx <= 4) return clean.Substring(0, dotIdx);
            if (clean.Length >= 2 && char.IsLetter(clean[0]) && char.IsDigit(clean[1])) return clean.Substring(0, 2);
            return "Khác";
        }

        // 1d. TRANG CHI TIẾT & THỐNG KÊ TẤT CẢ CÁC LỚP HỌC TRONG 1 BUỔI CỤ THỂ (SÁNG / CHIỀU / TỐI / CẢ NGÀY)
        [Authorize(Roles = "Admin,Teacher")]
        [HttpGet]
        public async Task<IActionResult> SessionDetails(DateTime? date, string session = "Morning", int? semesterId = null, string? building = null, string? q = null)
        {
            var targetDate = (date ?? DateTime.Today).Date;
            int vnDay = targetDate.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)targetDate.DayOfWeek + 1;

            string normSession = (session ?? "Morning").Trim() switch
            {
                var s when s.Equals("Afternoon", StringComparison.OrdinalIgnoreCase) => "Afternoon",
                var s when s.Equals("Evening", StringComparison.OrdinalIgnoreCase) => "Evening",
                var s when s.Equals("All", StringComparison.OrdinalIgnoreCase) => "All",
                _ => "Morning"
            };

            var (minP, maxP) = normSession switch
            {
                "Morning" => (1, 5),
                "Afternoon" => (6, 10),
                "Evening" => (11, 15),
                _ => (1, 15)
            };

            var semesters = await _context.Semesters
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.StartDate)
                .ToListAsync();
            var activeSem = semesters.FirstOrDefault(s => s.IsActive) ?? semesters.FirstOrDefault();
            int selectedSemId = semesterId ?? activeSem?.SemesterId ?? 0;

            var schedQuery = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .Include(s => s.Semester)
                .Where(s => s.DayOfWeek == vnDay && s.StartPeriod <= maxP && s.EndPeriod >= minP);

            if (selectedSemId > 0)
            {
                schedQuery = schedQuery.Where(s => s.SemesterId == selectedSemId || s.SemesterId == null);
            }

            var allDaySessionSchedules = (await schedQuery.ToListAsync())
                .Where(s => (!s.StartDate.HasValue || targetDate >= s.StartDate.Value.Date) &&
                            (!s.EndDate.HasValue || targetDate <= s.EndDate.Value.Date))
                .OrderBy(s => s.Room?.RoomName ?? "ZZZ")
                .ThenBy(s => s.StartPeriod)
                .ThenBy(s => s.ClassName)
                .ToList();

            var allDaySessionActivities = await _context.ClassActivityRequests
                .Include(a => a.Room)
                .Include(a => a.SchoolClass)
                .Where(a => a.Status == "Approved" && a.TargetDate == targetDate && a.StartPeriod <= maxP && a.EndPeriod >= minP)
                .OrderBy(a => a.StartPeriod)
                .ToListAsync();

            var buildingCounts = allDaySessionSchedules
                .GroupBy(s => ExtractBuildingName(s.Room?.RoomName))
                .OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Count());

            var filteredSchedules = allDaySessionSchedules.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(building) && !building.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                var bTrim = building.Trim();
                filteredSchedules = filteredSchedules.Where(s =>
                    string.Equals(ExtractBuildingName(s.Room?.RoomName), bTrim, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                filteredSchedules = filteredSchedules.Where(s =>
                    s.ClassName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (s.Subject?.SubjectName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (s.Subject?.SubjectCode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (s.Teacher?.FullName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (s.Room?.RoomName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            var finalSchedules = filteredSchedules.ToList();

            var allRooms = await _context.Rooms.OrderBy(r => r.RoomName).ToListAsync();
            var busyRoomIds = allDaySessionSchedules.Select(s => s.RoomId)
                .Concat(allDaySessionActivities.Where(a => a.RoomId.HasValue).Select(a => a.RoomId!.Value))
                .ToHashSet();
            var freeRooms = allRooms.Where(r => !busyRoomIds.Contains(r.RoomId)).ToList();

            var periods = await _context.Periods.OrderBy(p => p.PeriodNumber).ToListAsync();
            var distinctClassCount = allDaySessionSchedules
                .SelectMany(s => s.GetClassList())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            ViewBag.TargetDate = targetDate;
            ViewBag.VnDay = vnDay;
            ViewBag.Session = normSession;
            ViewBag.MinPeriod = minP;
            ViewBag.MaxPeriod = maxP;
            ViewBag.SelectedSemesterId = selectedSemId;
            ViewBag.Semesters = semesters;
            ViewBag.SelectedBuilding = building ?? "All";
            ViewBag.Query = q;
            ViewBag.BuildingCounts = buildingCounts;
            ViewBag.TotalSessionSchedules = allDaySessionSchedules.Count;
            ViewBag.DistinctClassCount = distinctClassCount;
            ViewBag.MakeupCount = allDaySessionSchedules.Count(s => s.ScheduleType == "Makeup");
            ViewBag.CombinedClassCount = allDaySessionSchedules.Count(s => s.IsCombinedClass);
            ViewBag.Activities = allDaySessionActivities;
            ViewBag.AllRoomsCount = allRooms.Count;
            ViewBag.BusyRoomsCount = busyRoomIds.Count;
            ViewBag.FreeRooms = freeRooms;
            ViewBag.Periods = periods;
            ViewBag.IsAdmin = User.IsInRole("Admin");

            return View(finalSchedules);
        }

        // 1e. TRANG TỐI ƯU XẾP LỊCH & GHÉP KHE TIẾT TRỐNG (SỐ PHÒNG < SỐ LỚP - BLAZOR SERVER)
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public IActionResult AutoOptimize()
        {
            return View();
        }

        // 1b. XUẤT THỜI KHÓA BIỂU RA FILE EXCEL (.xlsx) — 2 SHEET (LƯỚI TUẦN + DANH SÁCH CHI TIẾT)
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ExportExcel(string? className, int? teacherId, int? roomId, int? semesterId, DateTime? weekDate, bool viewAll = false)
        {
            var data = await LoadFilteredTimetableAsync(className, teacherId, roomId, semesterId, weekDate, viewAll);
            var periodMap = data.Periods.ToDictionary(p => p.PeriodNumber, p => p);

            using var wb = new XLWorkbook();

            // SHEET 1: LƯỚI THỜI KHÓA BIỂU TUẦN
            var wsGrid = wb.Worksheets.Add("Lưới TKB Tuần");
            wsGrid.Cell(1, 1).Value = $"THỜI KHÓA BIỂU TUẦN ({data.WeekStart:dd/MM/yyyy} - {data.WeekEnd:dd/MM/yyyy})";
            wsGrid.Range(1, 1, 1, 8).Merge();
            wsGrid.Cell(1, 1).Style.Font.Bold = true;
            wsGrid.Cell(1, 1).Style.Font.FontSize = 14;
            wsGrid.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            wsGrid.Cell(1, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#1d4ed8");
            wsGrid.Cell(1, 1).Style.Font.FontColor = XLColor.White;

            var semName = data.AllSemesters.FirstOrDefault(s => s.SemesterId == data.SelectedSemesterId)?.Name ?? "Tất cả học kỳ";
            wsGrid.Cell(2, 1).Value = $"Học kỳ: {semName} | Xuất lúc: {DateTime.Now:dd/MM/yyyy HH:mm}";
            wsGrid.Range(2, 1, 2, 8).Merge();
            wsGrid.Cell(2, 1).Style.Font.Italic = true;
            wsGrid.Cell(2, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            wsGrid.Cell(3, 1).Value = "Tiết / Giờ";
            for (int day = 2; day <= 8; day++)
            {
                var d = data.WeekStart.AddDays(day - 2);
                wsGrid.Cell(3, day).Value = $"{_lang.DayName(day)}\n({d:dd/MM/yyyy})";
            }
            var headRange = wsGrid.Range(3, 1, 3, 8);
            headRange.Style.Font.Bold = true;
            headRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e293b");
            headRange.Style.Font.FontColor = XLColor.White;
            headRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            headRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            headRange.Style.Alignment.WrapText = true;
            wsGrid.Row(3).Height = 30;

            int rowIdx = 4;
            foreach (var p in data.Periods)
            {
                wsGrid.Cell(rowIdx, 1).Value = $"{p.PeriodName}\n{p.TimeRange}";
                wsGrid.Cell(rowIdx, 1).Style.Font.Bold = true;
                wsGrid.Cell(rowIdx, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#f1f5f9");
                wsGrid.Cell(rowIdx, 1).Style.Alignment.WrapText = true;
                wsGrid.Cell(rowIdx, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                wsGrid.Cell(rowIdx, 1).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

                for (int day = 2; day <= 8; day++)
                {
                    var lines = new List<string>();
                    foreach (var s in data.Schedules.Where(x => x.DayOfWeek == day && x.StartPeriod <= p.PeriodNumber && x.EndPeriod >= p.PeriodNumber))
                    {
                        var prefix = s.ScheduleType == "Makeup" ? "[HỌC BÙ] " : "";
                        lines.Add($"{prefix}{s.Subject?.SubjectName} | Lớp: {s.ClassName} | P.{s.Room?.RoomName} | GV: {s.Teacher?.FullName}");
                    }
                    foreach (var a in data.ApprovedActivities.Where(x => x.DayOfWeek == day && x.StartPeriod <= p.PeriodNumber && x.EndPeriod >= p.PeriodNumber))
                    {
                        lines.Add($"[HOẠT ĐỘNG] {a.Title} ({a.DisplayLocation})");
                    }
                    foreach (var ev in data.PersonalEvents.Where(x => x.DayOfWeek == day && x.StartPeriod <= p.PeriodNumber && x.EndPeriod >= p.PeriodNumber))
                    {
                        var loc = string.IsNullOrWhiteSpace(ev.Location) ? "" : $" - {ev.Location}";
                        lines.Add($"[CÁ NHÂN] {ev.Title}{loc}");
                    }

                    var cell = wsGrid.Cell(rowIdx, day);
                    cell.Value = string.Join("\n---\n", lines);
                    cell.Style.Alignment.WrapText = true;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                    if (lines.Any())
                    {
                        cell.Style.Fill.BackgroundColor = lines.Any(l => l.StartsWith("[HỌC BÙ]"))
                            ? XLColor.FromHtml("#fef3c7")
                            : XLColor.FromHtml("#eff6ff");
                    }
                }
                wsGrid.Row(rowIdx).Height = 42;
                rowIdx++;
            }

            var tableRange = wsGrid.Range(3, 1, rowIdx - 1, 8);
            tableRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            tableRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            wsGrid.Column(1).Width = 16;
            for (int c = 2; c <= 8; c++) wsGrid.Column(c).Width = 26;

            // SHEET 2: DANH SÁCH CHI TIẾT
            var wsList = wb.Worksheets.Add("Danh sách chi tiết");
            string[] headers = { "Ngày", "Thứ", "Tiết", "Giờ", "Loại", "Môn học / Nội dung", "Lớp", "Giảng viên", "Phòng / Địa điểm", "Ghi chú" };
            for (int i = 0; i < headers.Length; i++)
            {
                wsList.Cell(1, i + 1).Value = headers[i];
                wsList.Cell(1, i + 1).Style.Font.Bold = true;
                wsList.Cell(1, i + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#1e293b");
                wsList.Cell(1, i + 1).Style.Font.FontColor = XLColor.White;
            }

            int r = 2;
            foreach (var s in data.Schedules.OrderBy(x => x.DayOfWeek).ThenBy(x => x.StartPeriod))
            {
                var d = data.WeekStart.AddDays(s.DayOfWeek - 2);
                wsList.Cell(r, 1).Value = d.ToString("dd/MM/yyyy");
                wsList.Cell(r, 2).Value = _lang.DayName(s.DayOfWeek);
                wsList.Cell(r, 3).Value = $"{s.StartPeriod}-{s.EndPeriod}";
                wsList.Cell(r, 4).Value = FormatPeriodTimeRange(periodMap, s.StartPeriod, s.EndPeriod);
                wsList.Cell(r, 5).Value = s.ScheduleType == "Makeup" ? "Dạy bù" : "Chính khóa";
                wsList.Cell(r, 6).Value = s.Subject?.SubjectName ?? "";
                wsList.Cell(r, 7).Value = s.ClassName;
                wsList.Cell(r, 8).Value = s.Teacher?.FullName ?? "";
                wsList.Cell(r, 9).Value = s.Room?.RoomName ?? "";
                wsList.Cell(r, 10).Value = s.Note ?? "";
                r++;
            }
            foreach (var a in data.ApprovedActivities.OrderBy(x => x.TargetDate).ThenBy(x => x.StartPeriod))
            {
                wsList.Cell(r, 1).Value = a.TargetDate.ToString("dd/MM/yyyy");
                wsList.Cell(r, 2).Value = _lang.DayName(a.DayOfWeek);
                wsList.Cell(r, 3).Value = $"{a.StartPeriod}-{a.EndPeriod}";
                wsList.Cell(r, 4).Value = FormatPeriodTimeRange(periodMap, a.StartPeriod, a.EndPeriod);
                wsList.Cell(r, 5).Value = "Hoạt động lớp";
                wsList.Cell(r, 6).Value = a.Title;
                wsList.Cell(r, 7).Value = a.SchoolClass?.ClassCode ?? "";
                wsList.Cell(r, 8).Value = "";
                wsList.Cell(r, 9).Value = a.DisplayLocation;
                wsList.Cell(r, 10).Value = a.Description ?? "";
                r++;
            }
            foreach (var ev in data.PersonalEvents.OrderBy(x => x.TargetDate).ThenBy(x => x.StartPeriod))
            {
                wsList.Cell(r, 1).Value = ev.TargetDate.ToString("dd/MM/yyyy");
                wsList.Cell(r, 2).Value = _lang.DayName(ev.DayOfWeek);
                wsList.Cell(r, 3).Value = $"{ev.StartPeriod}-{ev.EndPeriod}";
                wsList.Cell(r, 4).Value = FormatPeriodTimeRange(periodMap, ev.StartPeriod, ev.EndPeriod);
                wsList.Cell(r, 5).Value = "Lịch cá nhân";
                wsList.Cell(r, 6).Value = ev.Title;
                wsList.Cell(r, 7).Value = "";
                wsList.Cell(r, 8).Value = "";
                wsList.Cell(r, 9).Value = ev.Location ?? "";
                wsList.Cell(r, 10).Value = ev.Note ?? "";
                r++;
            }
            wsList.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            wb.SaveAs(stream);
            var fileName = $"ThoiKhoaBieu_{data.WeekStart:yyyyMMdd}_{data.WeekEnd:yyyyMMdd}.xlsx";
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // 1c. XUẤT LỊCH CHUẨN .ICS (ĐỒNG BỘ GOOGLE CALENDAR / IPHONE CALENDAR / OUTLOOK)
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> ExportIcs(string? className, int? teacherId, int? roomId, int? semesterId, DateTime? weekDate, bool viewAll = false)
        {
            var data = await LoadFilteredTimetableAsync(className, teacherId, roomId, semesterId, weekDate, viewAll);
            var periodMap = data.Periods.ToDictionary(p => p.PeriodNumber, p => p);

            var sb = new StringBuilder();
            sb.Append("BEGIN:VCALENDAR\r\n");
            sb.Append("VERSION:2.0\r\n");
            sb.Append("PRODID:-//TimeTableApp//University Timetable//VI\r\n");
            sb.Append("CALSCALE:GREGORIAN\r\n");
            sb.Append("METHOD:PUBLISH\r\n");
            sb.Append("X-WR-CALNAME:TimeTableApp\r\n");
            sb.Append("X-WR-TIMEZONE:Asia/Ho_Chi_Minh\r\n");

            string dtStamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ");

            void AppendEvent(string uid, DateTime date, int startP, int endP, string summary, string location, string description)
            {
                var (startTime, endTime) = ResolvePeriodStartEnd(periodMap, startP, endP);
                var dtStart = date.Date.Add(startTime);
                var dtEnd = date.Date.Add(endTime);

                sb.Append("BEGIN:VEVENT\r\n");
                sb.Append($"UID:{uid}@timetableapp.local\r\n");
                sb.Append($"DTSTAMP:{dtStamp}\r\n");
                sb.Append($"DTSTART;TZID=Asia/Ho_Chi_Minh:{dtStart:yyyyMMddTHHmmss}\r\n");
                sb.Append($"DTEND;TZID=Asia/Ho_Chi_Minh:{dtEnd:yyyyMMddTHHmmss}\r\n");
                sb.Append($"SUMMARY:{EscapeIcs(summary)}\r\n");
                if (!string.IsNullOrWhiteSpace(location))
                    sb.Append($"LOCATION:{EscapeIcs(location)}\r\n");
                if (!string.IsNullOrWhiteSpace(description))
                    sb.Append($"DESCRIPTION:{EscapeIcs(description)}\r\n");
                sb.Append("END:VEVENT\r\n");
            }

            foreach (var s in data.Schedules)
            {
                var sessionDate = data.WeekStart.AddDays(s.DayOfWeek - 2);
                var tag = s.ScheduleType == "Makeup" ? "[Học bù] " : "";
                var summary = $"{tag}{s.Subject?.SubjectName} ({s.ClassName})";
                var desc = $"Giảng viên: {s.Teacher?.FullName} | Tiết {s.StartPeriod}-{s.EndPeriod}" +
                           (string.IsNullOrWhiteSpace(s.Note) ? "" : $" | Ghi chú: {s.Note}");
                AppendEvent($"sched-{s.ScheduleId}-{sessionDate:yyyyMMdd}", sessionDate, s.StartPeriod, s.EndPeriod, summary, s.Room?.RoomName ?? "", desc);
            }

            foreach (var a in data.ApprovedActivities)
            {
                var summary = $"[Hoạt động lớp] {a.Title} ({a.SchoolClass?.ClassCode})";
                var desc = $"{a.ActivityType} | Tiết {a.StartPeriod}-{a.EndPeriod}" +
                           (string.IsNullOrWhiteSpace(a.Description) ? "" : $" | {a.Description}");
                AppendEvent($"act-{a.Id}-{a.TargetDate:yyyyMMdd}", a.TargetDate, a.StartPeriod, a.EndPeriod, summary, a.DisplayLocation, desc);
            }

            foreach (var ev in data.PersonalEvents)
            {
                var summary = $"[Cá nhân] {ev.Title}";
                var desc = $"Tiết {ev.StartPeriod}-{ev.EndPeriod}" +
                           (string.IsNullOrWhiteSpace(ev.Note) ? "" : $" | {ev.Note}");
                AppendEvent($"pev-{ev.Id}-{ev.TargetDate:yyyyMMdd}", ev.TargetDate, ev.StartPeriod, ev.EndPeriod, summary, ev.Location ?? "", desc);
            }

            sb.Append("END:VCALENDAR\r\n");

            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            var fileName = $"TimeTable_{data.WeekStart:yyyyMMdd}.ics";
            return File(bytes, "text/calendar; charset=utf-8", fileName);
        }

        private static string EscapeIcs(string text)
        {
            return (text ?? string.Empty)
                .Replace("\\", "\\\\")
                .Replace(";", "\\;")
                .Replace(",", "\\,")
                .Replace("\r\n", "\\n")
                .Replace("\n", "\\n");
        }

        private static string FormatPeriodTimeRange(Dictionary<int, Period> periodMap, int startP, int endP)
        {
            var (st, en) = ResolvePeriodStartEnd(periodMap, startP, endP);
            return $"{st:hh\\:mm} - {en:hh\\:mm}";
        }

        private static (TimeSpan Start, TimeSpan End) ResolvePeriodStartEnd(Dictionary<int, Period> periodMap, int startP, int endP)
        {
            TimeSpan start = TimeSpan.FromHours(7);
            TimeSpan end = TimeSpan.FromHours(11);

            if (periodMap.TryGetValue(startP, out var ps) && !string.IsNullOrWhiteSpace(ps.TimeRange))
            {
                var first = ps.TimeRange.Split('-').FirstOrDefault()?.Trim();
                if (TimeSpan.TryParse(first, out var parsed)) start = parsed;
            }
            if (periodMap.TryGetValue(endP, out var pe) && !string.IsNullOrWhiteSpace(pe.TimeRange))
            {
                var last = pe.TimeRange.Split('-').LastOrDefault()?.Trim();
                if (TimeSpan.TryParse(last, out var parsed)) end = parsed;
            }
            if (end <= start) end = start.Add(TimeSpan.FromMinutes(50 * Math.Max(1, endP - startP + 1)));
            return (start, end);
        }

        // 2a. XẾP LỊCH MỚI (GET)
        [Authorize(Roles = "Admin")]
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var activeSem = await GetActiveSemesterAsync();
            var defaultSchedule = new Schedule
            {
                DayOfWeek = 2,
                StartPeriod = 1,
                EndPeriod = 4,
                SemesterId = activeSem?.SemesterId
            };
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
            if (!schedule.SemesterId.HasValue)
            {
                schedule.SemesterId = (await GetActiveSemesterAsync())?.SemesterId;
            }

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
                            RoomId = exactMatch.RoomId,
                            SemesterId = exactMatch.SemesterId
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
                            await _audit.LogAsync("MergeClass", "Schedule", exactMatch.ScheduleId.ToString(),
                                $"Tự động ghép lớp thành '{exactMatch.ClassName}' ({_lang.DayName(exactMatch.DayOfWeek)}, T{exactMatch.StartPeriod}-{exactMatch.EndPeriod}).");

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
                    await _audit.LogAsync("Create", "Schedule", schedule.ScheduleId.ToString(),
                        $"Xếp lịch mới lớp {schedule.ClassName} ({_lang.DayName(schedule.DayOfWeek)}, T{schedule.StartPeriod}-{schedule.EndPeriod}).");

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

            foreach (var cls in trulyNew)
            {
                if (!await _context.Classes.AnyAsync(c => c.ClassCode.ToLower() == cls.ToLower()))
                {
                    _context.Classes.Add(new SchoolClass { ClassCode = cls });
                }
            }

            await _context.SaveChangesAsync();
            await _audit.LogAsync("MergeClass", "Schedule", schedule.ScheduleId.ToString(),
                $"Ghép thêm lớp {string.Join(", ", trulyNew)} vào môn {schedule.Subject?.SubjectName} → {schedule.ClassName}.");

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
                await _audit.LogAsync("Update", "Schedule", schedule.ScheduleId.ToString(),
                    $"Cập nhật lịch học lớp {schedule.ClassName} ({_lang.DayName(schedule.DayOfWeek)}, T{schedule.StartPeriod}-{schedule.EndPeriod}).");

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
            var schedule = await _context.Schedules.Include(s => s.Subject).FirstOrDefaultAsync(s => s.ScheduleId == id);
            if (schedule != null)
            {
                var desc = $"Xóa lịch học lớp {schedule.ClassName} môn {schedule.Subject?.SubjectName} ({_lang.DayName(schedule.DayOfWeek)}, T{schedule.StartPeriod}-{schedule.EndPeriod}).";
                _context.Schedules.Remove(schedule);
                await _context.SaveChangesAsync();
                await _audit.LogAsync("Delete", "Schedule", id.ToString(), desc);
                TempData["Success"] = _lang.T("Đã xóa buổi học khỏi thời khóa biểu.", "Removed session from the timetable.");
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
