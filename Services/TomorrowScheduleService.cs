using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Services
{
    public class TomorrowScheduleItem
    {
        public string Kind { get; set; } = "Regular"; // Makeup | Regular | Activity | Personal
        public int Priority { get; set; }
        public int StartPeriod { get; set; }
        public int EndPeriod { get; set; }
        public string TimeRange { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public string Extra { get; set; } = string.Empty;
    }

    public class TomorrowScheduleService
    {
        private readonly IDbContextFactory<TimetableContext> _dbFactory;

        public TomorrowScheduleService(IDbContextFactory<TimetableContext> dbFactory)
        {
            _dbFactory = dbFactory;
        }

        private static int ToVnDayOfWeek(DateTime date)
        {
            return date.DayOfWeek == System.DayOfWeek.Sunday ? 8 : (int)date.DayOfWeek + 1;
        }

        private static string VnDayName(int vnDay) => vnDay == 8 ? "Chủ nhật" : $"Thứ {vnDay}";

        public async Task<List<TomorrowScheduleItem>> GetTomorrowItemsForUserAsync(int userId)
        {
            var items = new List<TomorrowScheduleItem>();
            if (userId <= 0) return items;

            await using var db = await _dbFactory.CreateDbContextAsync();
            var user = await db.Users
                .Include(u => u.SchoolClass)
                .FirstOrDefaultAsync(u => u.Id == userId);

            if (user == null || (user.Role != "Student" && user.Role != "Teacher"))
                return items;

            var tomorrow = DateTime.Today.AddDays(1);
            int vnDay = ToVnDayOfWeek(tomorrow);

            var periods = await db.Periods.ToDictionaryAsync(p => p.PeriodNumber, p => p.TimeRange ?? string.Empty);

            string SpanTime(int sp, int ep)
            {
                periods.TryGetValue(sp, out var sTime);
                periods.TryGetValue(ep, out var eTime);
                if (string.IsNullOrWhiteSpace(sTime)) return string.Empty;
                if (sp == ep || string.IsNullOrWhiteSpace(eTime)) return sTime;
                var startPart = sTime.Split('-').FirstOrDefault()?.Trim();
                var endPart = eTime.Split('-').LastOrDefault()?.Trim();
                return (!string.IsNullOrEmpty(startPart) && !string.IsNullOrEmpty(endPart))
                    ? $"{startPart} - {endPart}"
                    : sTime;
            }

            // 1. Lịch học cố định & Lịch học bù trong ngày mai
            var daySchedules = (await db.Schedules
                .Include(s => s.Subject)
                .Include(s => s.Teacher)
                .Include(s => s.Room)
                .Where(s => s.DayOfWeek == vnDay)
                .ToListAsync())
                .Where(s => (!s.StartDate.HasValue || tomorrow >= s.StartDate.Value.Date) &&
                            (!s.EndDate.HasValue || tomorrow <= s.EndDate.Value.Date))
                .ToList();

            if (user.Role == "Student")
            {
                var studentClassCode = (user.SchoolClass?.ClassCode ?? user.ClassName ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(studentClassCode))
                {
                    foreach (var s in daySchedules.Where(s => s.GetClassList().Any(c => string.Equals(c, studentClassCode, StringComparison.OrdinalIgnoreCase))))
                    {
                        bool isMakeup = s.ScheduleType == "Makeup";
                        items.Add(new TomorrowScheduleItem
                        {
                            Kind = isMakeup ? "Makeup" : "Regular",
                            Priority = isMakeup ? 0 : 1,
                            StartPeriod = s.StartPeriod,
                            EndPeriod = s.EndPeriod,
                            TimeRange = SpanTime(s.StartPeriod, s.EndPeriod),
                            Title = (isMakeup ? "[Học bù] " : "") + (s.Subject?.SubjectName ?? "Môn học"),
                            Location = s.Room?.RoomName ?? "",
                            Extra = s.Teacher != null ? $"GV: {s.Teacher.FullName}" : ""
                        });
                    }
                }

                // 2. Hoạt động lớp đã duyệt (đúng theo phạm vi Toàn lớp hoặc Chỉ định sinh viên)
                if (user.ClassId.HasValue)
                {
                    var acts = (await db.ClassActivityRequests
                        .Include(a => a.Room)
                        .Where(a => a.Status == "Approved" && a.ClassId == user.ClassId.Value && a.TargetDate == tomorrow)
                        .ToListAsync())
                        .Where(a => a.IsStudentIncluded(user.Id))
                        .ToList();

                    foreach (var a in acts)
                    {
                        items.Add(new TomorrowScheduleItem
                        {
                            Kind = "Activity",
                            Priority = 2,
                            StartPeriod = a.StartPeriod,
                            EndPeriod = a.EndPeriod,
                            TimeRange = SpanTime(a.StartPeriod, a.EndPeriod),
                            Title = a.Title,
                            Location = a.DisplayLocation,
                            Extra = a.ParticipantScope == "Selected" ? "Nhóm chỉ định" : a.ActivityType
                        });
                    }
                }
            }
            else if (user.Role == "Teacher" && user.TeacherId.HasValue)
            {
                foreach (var s in daySchedules.Where(s => s.TeacherId == user.TeacherId.Value))
                {
                    bool isMakeup = s.ScheduleType == "Makeup";
                    items.Add(new TomorrowScheduleItem
                    {
                        Kind = isMakeup ? "Makeup" : "Regular",
                        Priority = isMakeup ? 0 : 1,
                        StartPeriod = s.StartPeriod,
                        EndPeriod = s.EndPeriod,
                        TimeRange = SpanTime(s.StartPeriod, s.EndPeriod),
                        Title = (isMakeup ? "[Dạy bù] " : "") + (s.Subject?.SubjectName ?? "Môn học"),
                        Location = s.Room?.RoomName ?? "",
                        Extra = $"Lớp: {s.ClassName}"
                    });
                }

                var hrClassIds = await db.Classes
                    .Where(c => c.HomeroomTeacherId == user.TeacherId.Value)
                    .Select(c => c.ClassId)
                    .ToListAsync();

                if (hrClassIds.Any())
                {
                    var acts = await db.ClassActivityRequests
                        .Include(a => a.Room)
                        .Include(a => a.SchoolClass)
                        .Where(a => a.Status == "Approved" && hrClassIds.Contains(a.ClassId) && a.TargetDate == tomorrow)
                        .ToListAsync();

                    foreach (var a in acts)
                    {
                        items.Add(new TomorrowScheduleItem
                        {
                            Kind = "Activity",
                            Priority = 2,
                            StartPeriod = a.StartPeriod,
                            EndPeriod = a.EndPeriod,
                            TimeRange = SpanTime(a.StartPeriod, a.EndPeriod),
                            Title = $"{a.Title} ({a.SchoolClass?.ClassCode})",
                            Location = a.DisplayLocation,
                            Extra = a.ActivityType
                        });
                    }
                }
            }

            // 3. Lịch tự do cá nhân trong ngày mai
            var personalEvents = await db.PersonalEvents
                .Where(e => e.UserId == user.Id && e.TargetDate == tomorrow)
                .ToListAsync();

            foreach (var p in personalEvents)
            {
                items.Add(new TomorrowScheduleItem
                {
                    Kind = "Personal",
                    Priority = 3,
                    StartPeriod = p.StartPeriod,
                    EndPeriod = p.EndPeriod,
                    TimeRange = SpanTime(p.StartPeriod, p.EndPeriod),
                    Title = p.Title,
                    Location = p.Location ?? "",
                    Extra = p.Note ?? ""
                });
            }

            return items
                .OrderBy(i => i.StartPeriod)
                .ThenBy(i => i.Priority)
                .ToList();
        }

        // Tự động tạo đúng 1 thông báo nhắc lịch ngày mai mỗi ngày cho người dùng (không trùng lặp)
        public async Task EnsureTomorrowDigestNotificationAsync(int userId)
        {
            if (userId <= 0) return;

            await using var db = await _dbFactory.CreateDbContextAsync();
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);

            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null || (user.Role != "Student" && user.Role != "Teacher"))
                return;

            bool alreadySentToday = await db.Notifications.AnyAsync(n =>
                n.UserId == userId &&
                n.Type == "TomorrowDigest" &&
                n.CreatedAt >= today &&
                n.CreatedAt < tomorrow);

            if (alreadySentToday) return;

            var items = await GetTomorrowItemsForUserAsync(userId);
            int vnDay = ToVnDayOfWeek(tomorrow);
            var dayLabel = $"{VnDayName(vnDay)}, {tomorrow:dd/MM/yyyy}";

            string title;
            string message;

            if (items.Any())
            {
                title = $"📅 Lịch ngày mai ({dayLabel}): Có {items.Count} lịch";
                var summaryLines = items.Take(4).Select(i =>
                {
                    var pText = i.StartPeriod == i.EndPeriod ? $"T{i.StartPeriod}" : $"T{i.StartPeriod}-{i.EndPeriod}";
                    var locText = !string.IsNullOrWhiteSpace(i.Location) ? $" ({i.Location})" : "";
                    return $"• {pText}: {i.Title}{locText}";
                }).ToList();
                if (items.Count > 4)
                {
                    summaryLines.Add($"... và {items.Count - 4} lịch khác");
                }
                message = string.Join(" | ", summaryLines);
            }
            else
            {
                title = $"📅 Lịch ngày mai ({dayLabel}): Trống lịch";
                message = "Ngày mai bạn không có lịch học hay hoạt động nào. Bạn có thể sắp xếp lịch tự do cá nhân!";
            }

            db.Notifications.Add(new AppNotification
            {
                UserId = userId,
                Title = title,
                Message = message,
                Type = "TomorrowDigest",
                RelatedUrl = $"/Schedules?weekDate={tomorrow:yyyy-MM-dd}",
                IsRead = false,
                CreatedAt = DateTime.Now
            });
            await db.SaveChangesAsync();
        }

        public async Task EnsureAllUsersTomorrowDigestAsync()
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var userIds = await db.Users
                .Where(u => u.Role == "Student" || u.Role == "Teacher")
                .Select(u => u.Id)
                .ToListAsync();

            foreach (var uid in userIds)
            {
                try
                {
                    await EnsureTomorrowDigestNotificationAsync(uid);
                }
                catch
                {
                    // Bỏ qua an toàn từng tài khoản
                }
            }
        }
    }
}
