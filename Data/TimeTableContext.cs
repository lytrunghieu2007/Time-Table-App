using Microsoft.EntityFrameworkCore;
using TimetableApp.Models;

namespace TimetableApp.Data
{
    public class TimetableContext : DbContext
    {
        public TimetableContext(DbContextOptions<TimetableContext> options) : base(options)
        {
        }

        public DbSet<Subject> Subjects { get; set; }
        public DbSet<Teacher> Teachers { get; set; }
        public DbSet<Room> Rooms { get; set; }
        public DbSet<Schedule> Schedules { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<Period> Periods { get; set; }

        // Bảng mới cho TimeTableApp v2.0
        public DbSet<SchoolClass> Classes { get; set; }
        public DbSet<PasswordResetRequest> PasswordResetRequests { get; set; }
        public DbSet<MakeupRequest> MakeupRequests { get; set; }
        public DbSet<ClassActivityRequest> ClassActivityRequests { get; set; }
        public DbSet<PersonalEvent> PersonalEvents { get; set; }
        public DbSet<AppNotification> Notifications { get; set; }
        public DbSet<TeacherSubject> TeacherSubjects { get; set; }
        public DbSet<AiDailyUsage> AiDailyUsages { get; set; }
        public DbSet<Semester> Semesters { get; set; }
        public DbSet<ActivityAttendance> ActivityAttendances { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<User>()
                .HasOne(u => u.SchoolClass)
                .WithMany(c => c.Students)
                .HasForeignKey(u => u.ClassId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<User>()
                .HasOne(u => u.Teacher)
                .WithMany()
                .HasForeignKey(u => u.TeacherId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<SchoolClass>()
                .HasOne(c => c.HomeroomTeacher)
                .WithMany()
                .HasForeignKey(c => c.HomeroomTeacherId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<ClassActivityRequest>()
                .HasOne(r => r.CreatedByUser)
                .WithMany()
                .HasForeignKey(r => r.CreatedByUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ClassActivityRequest>()
                .HasOne(r => r.Room)
                .WithMany()
                .HasForeignKey(r => r.RoomId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<MakeupRequest>()
                .HasOne(m => m.Room)
                .WithMany()
                .HasForeignKey(m => m.RoomId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<TeacherSubject>()
                .HasIndex(ts => new { ts.TeacherId, ts.SubjectId })
                .IsUnique();

            modelBuilder.Entity<TeacherSubject>()
                .HasOne(ts => ts.Teacher)
                .WithMany(t => t.TeacherSubjects)
                .HasForeignKey(ts => ts.TeacherId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TeacherSubject>()
                .HasOne(ts => ts.Subject)
                .WithMany(s => s.TeacherSubjects)
                .HasForeignKey(ts => ts.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AiDailyUsage>()
                .HasIndex(a => new { a.UserId, a.UsageDate })
                .IsUnique();

            modelBuilder.Entity<AiDailyUsage>()
                .HasOne(a => a.User)
                .WithMany()
                .HasForeignKey(a => a.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Schedule>()
                .HasOne(s => s.Semester)
                .WithMany(sem => sem.Schedules)
                .HasForeignKey(s => s.SemesterId)
                .OnDelete(DeleteBehavior.SetNull);

            modelBuilder.Entity<Semester>()
                .HasIndex(s => s.Code)
                .IsUnique();

            modelBuilder.Entity<ActivityAttendance>()
                .HasIndex(a => new { a.ClassActivityRequestId, a.StudentUserId })
                .IsUnique();

            modelBuilder.Entity<ActivityAttendance>()
                .HasOne(a => a.ClassActivityRequest)
                .WithMany()
                .HasForeignKey(a => a.ClassActivityRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ActivityAttendance>()
                .HasOne(a => a.StudentUser)
                .WithMany()
                .HasForeignKey(a => a.StudentUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AuditLog>()
                .HasIndex(a => a.CreatedAt);
        }
    }
}
