using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

var builder = WebApplication.CreateBuilder(args);

// Đọc thêm cấu hình local (lưu Gemini API Key riêng trên máy, không đẩy lên Git)
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// 1. Đăng ký SQLite DbContextFactory (Singleton cho Blazor Server) & DbContext (Scoped cho MVC)
var connectionString = builder.Configuration.GetConnectionString("TimetableConnection");
builder.Services.AddDbContextFactory<TimetableContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddScoped(sp =>
    sp.GetRequiredService<IDbContextFactory<TimetableContext>>().CreateDbContext());

// 2. Đăng ký dịch vụ xác thực bằng Cookie
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(4);
    });

builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<AiUsageGuardService>();
builder.Services.AddSingleton<GeminiApiClientService>();
builder.Services.AddScoped<LanguageService>();
builder.Services.AddScoped<AiExcelImportService>();
builder.Services.AddScoped<AiStudentImportService>();
builder.Services.AddScoped<AiMediaExtractService>();
builder.Services.AddScoped<AuditLogService>();
builder.Services.AddSingleton<SmartRoomSchedulerService>();
builder.Services.AddSingleton<TomorrowScheduleService>();
builder.Services.AddHostedService<TomorrowReminderBackgroundService>();
builder.Services.AddControllersWithViews();

// 3. Tích hợp Blazor Interactive Server cho các component thời gian thực (Chuông thông báo, tìm phòng trống...)
builder.Services.AddServerSideBlazor();

var app = builder.Build();

// 4. Tự động tạo dữ liệu mặc định (Admin, 13 tiết Sáng-Chiều-Tối, đồng bộ danh sách Lớp học)
if (!EF.IsDesignTime)
{
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TimetableContext>();

        if (!db.Users.Any(u => u.Username == "admin"))
        {
            db.Users.Add(new User
            {
                Username = "admin",
                FullName = "Quản trị viên hệ thống",
                SchoolEmail = "admin@school.edu.vn",
                Password = PasswordHelper.HashPassword("123456"),
                Role = "Admin"
            });
            db.SaveChanges();
        }

        // Tạo sẵn 13 tiết học mặc định (Sáng: 1-5, Chiều: 6-10, Tối: 11-13)
        var defaultPeriods = new List<Period>
        {
            new Period { PeriodNumber = 1, PeriodName = "Tiết 1", TimeRange = "06:45 - 07:35" },
            new Period { PeriodNumber = 2, PeriodName = "Tiết 2", TimeRange = "07:40 - 08:30" },
            new Period { PeriodNumber = 3, PeriodName = "Tiết 3", TimeRange = "08:40 - 09:30" },
            new Period { PeriodNumber = 4, PeriodName = "Tiết 4", TimeRange = "09:35 - 10:25" },
            new Period { PeriodNumber = 5, PeriodName = "Tiết 5", TimeRange = "10:30 - 11:20" },
            new Period { PeriodNumber = 6, PeriodName = "Tiết 6", TimeRange = "13:00 - 13:50" },
            new Period { PeriodNumber = 7, PeriodName = "Tiết 7", TimeRange = "13:55 - 14:45" },
            new Period { PeriodNumber = 8, PeriodName = "Tiết 8", TimeRange = "14:55 - 15:45" },
            new Period { PeriodNumber = 9, PeriodName = "Tiết 9", TimeRange = "15:50 - 16:40" },
            new Period { PeriodNumber = 10, PeriodName = "Tiết 10", TimeRange = "16:45 - 17:35" },
            new Period { PeriodNumber = 11, PeriodName = "Tiết 11", TimeRange = "18:00 - 18:50" },
            new Period { PeriodNumber = 12, PeriodName = "Tiết 12", TimeRange = "18:55 - 19:45" },
            new Period { PeriodNumber = 13, PeriodName = "Tiết 13", TimeRange = "19:50 - 20:40" }
        };

        if (!db.Periods.Any())
        {
            db.Periods.AddRange(defaultPeriods);
            db.SaveChanges();
        }
        else if (!db.Periods.Any(p => p.PeriodNumber >= 11))
        {
            // Bổ sung 3 tiết buổi Tối nếu DB cũ mới chỉ có Sáng + Chiều
            db.Periods.AddRange(defaultPeriods.Where(p => p.PeriodNumber >= 11));
            db.SaveChanges();
        }

        // Đồng bộ danh sách lớp từ Schedules sang bảng Classes nếu bảng Classes đang trống
        if (!db.Classes.Any())
        {
            var existingClassNames = db.Schedules
                .Select(s => s.ClassName)
                .ToList()
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .SelectMany(c => c.Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var clsName in existingClassNames)
            {
                db.Classes.Add(new SchoolClass { ClassCode = clsName });
            }
            if (existingClassNames.Any())
            {
                db.SaveChanges();
            }
        }

        // Tự động đồng bộ phân công Giảng viên - Môn học từ các lịch học đã xếp nếu bảng TeacherSubjects còn trống
        if (!db.TeacherSubjects.Any())
        {
            var pairs = db.Schedules
                .Select(s => new { s.TeacherId, s.SubjectId })
                .Distinct()
                .ToList();

            foreach (var p in pairs)
            {
                db.TeacherSubjects.Add(new TeacherSubject { TeacherId = p.TeacherId, SubjectId = p.SubjectId });
            }
            if (pairs.Any())
            {
                db.SaveChanges();
            }
        }

        // Tự động liên kết ClassId cho các tài khoản Sinh viên cũ mới chỉ lưu ClassName (chưa gắn ClassId)
        var unlinkedStudents = db.Users
            .Where(u => u.Role == "Student" && u.ClassId == null && u.ClassName != null && u.ClassName != "")
            .ToList();

        if (unlinkedStudents.Any())
        {
            var allClasses = db.Classes.ToList();
            bool updatedAny = false;
            foreach (var st in unlinkedStudents)
            {
                var stClassNorm = st.ClassName!.Trim().Replace(',', '.');
                var matched = allClasses.FirstOrDefault(c =>
                    string.Equals(c.ClassCode.Trim(), st.ClassName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.ClassCode.Trim().Replace(',', '.'), stClassNorm, StringComparison.OrdinalIgnoreCase));

                if (matched != null)
                {
                    st.ClassId = matched.ClassId;
                    st.ClassName = matched.ClassCode;
                    updatedAny = true;
                }
            }
            if (updatedAny)
            {
                db.SaveChanges();
            }
        }

        // Khởi tạo Học kỳ mặc định nếu bảng Semesters đang trống và gắn cho các lịch học cũ chưa có SemesterId
        if (!db.Semesters.Any())
        {
            var defaultSem = new Semester
            {
                Code = "HK1-2026-2027",
                Name = "Học kỳ 1 (2026 - 2027)",
                AcademicYear = "2026-2027",
                StartDate = new DateTime(2026, 8, 15),
                EndDate = new DateTime(2027, 1, 31),
                IsActive = true
            };
            db.Semesters.Add(defaultSem);
            db.SaveChanges();

            var unlinkedSchedules = db.Schedules.Where(s => s.SemesterId == null).ToList();
            if (unlinkedSchedules.Any())
            {
                foreach (var sc in unlinkedSchedules) sc.SemesterId = defaultSem.SemesterId;
                db.SaveChanges();
            }
        }
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

// 5. Kích hoạt Authentication TRƯỚC Authorization
app.UseAuthentication();
app.UseAuthorization();

// 6. Endpoints cho Blazor Server Hub & MVC Routes
app.MapBlazorHub();
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Schedules}/{action=Index}/{id?}");

app.Run();
