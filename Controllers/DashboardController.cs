using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Controllers
{
    public class DashboardViewModel
    {
        public bool IsAdmin { get; set; }
        public string? TeacherName { get; set; }
        public List<Semester> Semesters { get; set; } = new();
        public int SelectedSemesterId { get; set; }
        public string? SelectedSemesterName { get; set; }

        // KPI chung (Admin)
        public int TotalClasses { get; set; }
        public int TotalStudents { get; set; }
        public int TotalTeachers { get; set; }
        public int TotalRooms { get; set; }
        public int PendingMakeupCount { get; set; }
        public int PendingResetPasswordCount { get; set; }
        public int TotalSchedules { get; set; }
        public int TotalActivities { get; set; }

        // Phân bổ theo ca Sáng / Chiều / Tối
        public int MorningSessions { get; set; }
        public int AfternoonSessions { get; set; }
        public int EveningSessions { get; set; }

        // Top phòng sử dụng nhiều nhất
        public List<RoomUsageStat> TopRooms { get; set; } = new();

        // Tổng hợp đơn đổi lịch / nghỉ / dạy bù
        public int RescheduleCount { get; set; }
        public int CancelCount { get; set; }
        public int MakeupOnlyCount { get; set; }
        public int ApprovedRequestCount { get; set; }
        public List<MakeupRequest> RecentMakeupRequests { get; set; } = new();

        // Tiến độ giảng dạy (Teacher chi tiết từng Lớp-Môn; Admin tổng hợp theo GV)
        public int TeacherRegularSessions { get; set; }
        public int TeacherScheduledPeriods { get; set; }
        public int TeacherCancelledPeriods { get; set; }
        public int TeacherMakeupPeriods { get; set; }
        public List<TeachingProgressRow> TeachingProgress { get; set; } = new();
        public List<LecturerLoadRow> LecturerLoads { get; set; } = new();
    }

    public class RoomUsageStat
    {
        public string RoomName { get; set; } = string.Empty;
        public int Capacity { get; set; }
        public int SessionCount { get; set; }
        public int PeriodCount { get; set; }
    }

    public class TeachingProgressRow
    {
        public string ClassName { get; set; } = string.Empty;
        public string SubjectName { get; set; } = string.Empty;
        public string SubjectCode { get; set; } = string.Empty;
        public int RegularSessionSlots { get; set; }
        public int EstimatedTotalPeriods { get; set; }
        public int CancelledPeriods { get; set; }
        public int MakeupPeriods { get; set; }
        public int PendingRequests { get; set; }
        public int NetDelta => MakeupPeriods - CancelledPeriods;
    }

    public class LecturerLoadRow
    {
        public string TeacherName { get; set; } = string.Empty;
        public string Department { get; set; } = string.Empty;
        public int SessionSlots { get; set; }
        public int TotalPeriods { get; set; }
        public int CancelledPeriods { get; set; }
        public int MakeupPeriods { get; set; }
    }

    [Authorize(Roles = "Admin,Teacher")]
    public class DashboardController : Controller
    {
        private readonly TimetableContext _context;

        public DashboardController(TimetableContext context)
        {
            _context = context;
        }

        // Ước lượng số tuần thực tế của 1 dòng lịch học (1 nếu lịch đơn 1 ngày, hoặc số lần lặp thứ đó trong StartDate..EndDate)
        private static int CountScheduleOccurrences(Schedule s, Semester? sem)
        {
            var start = s.StartDate?.Date ?? sem?.StartDate.Date;
            var end = s.EndDate?.Date ?? sem?.EndDate.Date;
            if (!start.HasValue || !end.HasValue || end.Value < start.Value) return 1;
            if (start.Value == end.Value) return 1;

            int totalDays = (int)(end.Value - start.Value).TotalDays + 1;
            int weeks = Math.Max(1, (int)Math.Ceiling(totalDays / 7.0));
            return Math.Min(weeks, 30);
        }

        public async Task<IActionResult> Index(int? semesterId = null)
        {
            bool isAdmin = User.IsInRole("Admin");
            int.TryParse(User.FindFirstValue("TeacherId"), out var currentTeacherId);

            var semesters = await _context.Semesters
                .OrderByDescending(s => s.IsActive)
                .ThenByDescending(s => s.StartDate)
                .ToListAsync();
            var activeSem = semesters.FirstOrDefault(s => s.IsActive) ?? semesters.FirstOrDefault();

            int selectedSemId = semesterId ?? activeSem?.SemesterId ?? 0;
            var selectedSem = semesters.FirstOrDefault(s => s.SemesterId == selectedSemId);

            var schedQuery = _context.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .AsQueryable();

            if (selectedSemId > 0)
            {
                schedQuery = schedQuery.Where(s => s.SemesterId == selectedSemId || s.SemesterId == null);
            }
            if (!isAdmin && currentTeacherId > 0)
            {
                schedQuery = schedQuery.Where(s => s.TeacherId == currentTeacherId);
            }

            var schedules = await schedQuery.ToListAsync();

            var makeupQuery = _context.MakeupRequests
                .Include(m => m.Teacher)
                .Include(m => m.Subject)
                .Include(m => m.Room)
                .AsQueryable();

            if (!isAdmin && currentTeacherId > 0)
            {
                makeupQuery = makeupQuery.Where(m => m.TeacherId == currentTeacherId);
            }
            var allMakeups = await makeupQuery.OrderByDescending(m => m.CreatedAt).ToListAsync();

            var vm = new DashboardViewModel
            {
                IsAdmin = isAdmin,
                Semesters = semesters,
                SelectedSemesterId = selectedSemId,
                SelectedSemesterName = selectedSem?.Name,
                TotalSchedules = schedules.Count,
                MorningSessions = schedules.Count(s => s.StartPeriod <= 5),
                AfternoonSessions = schedules.Count(s => s.StartPeriod >= 6 && s.StartPeriod <= 10),
                EveningSessions = schedules.Count(s => s.StartPeriod >= 11),
                PendingMakeupCount = allMakeups.Count(m => m.Status == "Pending"),
                ApprovedRequestCount = allMakeups.Count(m => m.Status == "Approved"),
                RescheduleCount = allMakeups.Count(m => m.RequestType == "Reschedule"),
                CancelCount = allMakeups.Count(m => m.RequestType == "CancelSession"),
                MakeupOnlyCount = allMakeups.Count(m => m.RequestType != "Reschedule" && m.RequestType != "CancelSession"),
                RecentMakeupRequests = allMakeups.Take(8).ToList()
            };

            if (isAdmin)
            {
                vm.TotalClasses = await _context.Classes.CountAsync();
                vm.TotalStudents = await _context.Users.CountAsync(u => u.Role == "Student");
                vm.TotalTeachers = await _context.Teachers.CountAsync();
                vm.TotalRooms = await _context.Rooms.CountAsync();
                vm.PendingResetPasswordCount = await _context.PasswordResetRequests.CountAsync(r => r.Status == "Pending");
                vm.TotalActivities = await _context.ClassActivityRequests.CountAsync(a => a.Status == "Approved");

                vm.TopRooms = schedules
                    .Where(s => s.Room != null)
                    .GroupBy(s => s.RoomId)
                    .Select(g =>
                    {
                        var room = g.First().Room!;
                        return new RoomUsageStat
                        {
                            RoomName = room.RoomName,
                            Capacity = room.Capacity,
                            SessionCount = g.Count(),
                            PeriodCount = g.Sum(s => Math.Max(1, s.EndPeriod - s.StartPeriod + 1))
                        };
                    })
                    .OrderByDescending(r => r.PeriodCount)
                    .Take(8)
                    .ToList();

                var approvedMakeups = allMakeups.Where(m => m.Status == "Approved").ToList();
                vm.LecturerLoads = schedules
                    .Where(s => s.Teacher != null)
                    .GroupBy(s => s.TeacherId)
                    .Select(g =>
                    {
                        var teacher = g.First().Teacher!;
                        var tMakeups = approvedMakeups.Where(m => m.TeacherId == teacher.TeacherId).ToList();
                        int cancelled = tMakeups
                            .Where(m => m.RequestType == "CancelSession" || m.RequestType == "Reschedule")
                            .Sum(m => Math.Max(1, (m.OriginalEndPeriod ?? m.EndPeriod) - (m.OriginalStartPeriod ?? m.StartPeriod) + 1));
                        int added = tMakeups
                            .Where(m => m.RequestType != "CancelSession")
                            .Sum(m => Math.Max(1, m.EndPeriod - m.StartPeriod + 1));

                        return new LecturerLoadRow
                        {
                            TeacherName = teacher.FullName,
                            Department = teacher.Department ?? "-",
                            SessionSlots = g.Count(),
                            TotalPeriods = g.Sum(s => Math.Max(1, s.EndPeriod - s.StartPeriod + 1) * CountScheduleOccurrences(s, selectedSem)),
                            CancelledPeriods = cancelled,
                            MakeupPeriods = added
                        };
                    })
                    .OrderByDescending(x => x.TotalPeriods)
                    .Take(12)
                    .ToList();
            }
            else
            {
                var teacher = currentTeacherId > 0 ? await _context.Teachers.FindAsync(currentTeacherId) : null;
                vm.TeacherName = teacher?.FullName ?? User.Identity?.Name;

                var regularScheds = schedules.Where(s => s.ScheduleType != "Makeup").ToList();
                var approvedMakeups = allMakeups.Where(m => m.Status == "Approved").ToList();

                vm.TeacherRegularSessions = regularScheds.Count;
                vm.TeacherScheduledPeriods = regularScheds.Sum(s => Math.Max(1, s.EndPeriod - s.StartPeriod + 1) * CountScheduleOccurrences(s, selectedSem));
                vm.TeacherCancelledPeriods = approvedMakeups
                    .Where(m => m.RequestType == "CancelSession" || m.RequestType == "Reschedule")
                    .Sum(m => Math.Max(1, (m.OriginalEndPeriod ?? m.EndPeriod) - (m.OriginalStartPeriod ?? m.StartPeriod) + 1));
                vm.TeacherMakeupPeriods = approvedMakeups
                    .Where(m => m.RequestType != "CancelSession")
                    .Sum(m => Math.Max(1, m.EndPeriod - m.StartPeriod + 1));

                // Tổng hợp theo từng cặp (Lớp, Môn học)
                var progressMap = new Dictionary<string, TeachingProgressRow>(StringComparer.OrdinalIgnoreCase);

                foreach (var s in regularScheds)
                {
                    var key = $"{s.ClassName}|{s.SubjectId}";
                    if (!progressMap.TryGetValue(key, out var row))
                    {
                        row = new TeachingProgressRow
                        {
                            ClassName = s.ClassName,
                            SubjectName = s.Subject?.SubjectName ?? $"#{s.SubjectId}",
                            SubjectCode = s.Subject?.SubjectCode ?? ""
                        };
                        progressMap[key] = row;
                    }
                    row.RegularSessionSlots++;
                    row.EstimatedTotalPeriods += Math.Max(1, s.EndPeriod - s.StartPeriod + 1) * CountScheduleOccurrences(s, selectedSem);
                }

                foreach (var m in allMakeups)
                {
                    var key = $"{m.ClassName}|{m.SubjectId}";
                    if (!progressMap.TryGetValue(key, out var row))
                    {
                        row = new TeachingProgressRow
                        {
                            ClassName = m.ClassName,
                            SubjectName = m.Subject?.SubjectName ?? $"#{m.SubjectId}",
                            SubjectCode = m.Subject?.SubjectCode ?? ""
                        };
                        progressMap[key] = row;
                    }

                    if (m.Status == "Pending")
                    {
                        row.PendingRequests++;
                    }
                    else if (m.Status == "Approved")
                    {
                        if (m.RequestType == "CancelSession" || m.RequestType == "Reschedule")
                        {
                            row.CancelledPeriods += Math.Max(1, (m.OriginalEndPeriod ?? m.EndPeriod) - (m.OriginalStartPeriod ?? m.StartPeriod) + 1);
                        }
                        if (m.RequestType != "CancelSession")
                        {
                            row.MakeupPeriods += Math.Max(1, m.EndPeriod - m.StartPeriod + 1);
                        }
                    }
                }

                vm.TeachingProgress = progressMap.Values
                    .OrderBy(r => r.ClassName)
                    .ThenBy(r => r.SubjectName)
                    .ToList();
            }

            return View(vm);
        }
    }
}
