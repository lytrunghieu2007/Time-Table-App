namespace TimetableApp.Models
{
    public class ProfileSubjectTeacherItem
    {
        public string SubjectCode { get; set; } = string.Empty;
        public string SubjectName { get; set; } = string.Empty;
        public int Credits { get; set; }
        public List<string> TeacherNames { get; set; } = new();
    }

    public class HomeroomClassSummary
    {
        public int ClassId { get; set; }
        public string ClassCode { get; set; } = string.Empty;
        public string? Department { get; set; }
        public int StudentCount { get; set; }
        public string? MonitorName { get; set; }
        public string? SecretaryName { get; set; }
    }

    public class UserProfileViewModel
    {
        public User CurrentUser { get; set; } = new();

        // Thông tin lớp học dành cho Sinh viên
        public SchoolClass? StudentClass { get; set; }
        public User? ClassMonitor { get; set; }
        public User? ClassSecretary { get; set; }
        public List<User> Classmates { get; set; } = new();
        public List<ProfileSubjectTeacherItem> ClassSubjects { get; set; } = new();
        public bool IsMonitor { get; set; }
        public bool IsSecretary { get; set; }

        // Thông tin giảng dạy & chủ nhiệm dành cho Giảng viên
        public Teacher? TeacherProfile { get; set; }
        public List<Subject> AssignedSubjects { get; set; } = new();
        public List<string> ClassesTaught { get; set; } = new();
        public int WeeklyScheduleSessions { get; set; }
        public int WeeklyTotalPeriods { get; set; }
        public List<HomeroomClassSummary> HomeroomClasses { get; set; } = new();
        public int PendingMakeupCount { get; set; }

        // Lịch tự do cá nhân (Sinh viên & Giảng viên)
        public int UpcomingPersonalEventCount { get; set; }

        // Thống kê tổng quan dành cho Admin
        public int TotalClasses { get; set; }
        public int TotalStudents { get; set; }
        public int TotalTeachers { get; set; }
        public int TotalSubjects { get; set; }
        public int TotalRooms { get; set; }
        public int TotalPendingMakeup { get; set; }
        public int TotalPendingActivities { get; set; }
        public int TotalPendingPasswordResets { get; set; }

        // Thống kê & Hạn mức AI (Cache SHA-256 + Quota/ngày)
        public int AiDailyLimit { get; set; }
        public int AiUsedToday { get; set; }
        public int AiTodayGlobalCalls { get; set; }
        public long AiTotalCacheHits { get; set; }
    }
}
