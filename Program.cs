using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

var builder = WebApplication.CreateBuilder(args);

// 1. Đăng ký SQLite DbContext
builder.Services.AddDbContext<TimetableContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("TimetableConnection")));

// 2. Đăng ký dịch vụ xác thực bằng Cookie
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(2);
    });

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<LanguageService>();
builder.Services.AddControllersWithViews();

var app = builder.Build();

// 3. Tự động tạo sẵn tài khoản Admin (admin / 123456) và 5 tiết học mặc định nếu chưa có trong SQLite
if (!EF.IsDesignTime)
{
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TimetableContext>();
        if (!db.Users.Any(u => u.Username == "admin"))
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("123456"));
            db.Users.Add(new User
            {
                Username = "admin",
                Password = Convert.ToBase64String(bytes),
                Role = "Admin"
            });
            db.SaveChanges();
        }

        // Tự động tạo sẵn 10 tiết học mặc định (Sáng: Tiết 1-5, Chiều: Tiết 6-10) nếu bảng Periods đang trống
        if (!db.Periods.Any())
        {
            db.Periods.AddRange(
                new Period { PeriodNumber = 1, PeriodName = "Tiết 1", TimeRange = "06:45 - 07:35" },
                new Period { PeriodNumber = 2, PeriodName = "Tiết 2", TimeRange = "07:40 - 08:30" },
                new Period { PeriodNumber = 3, PeriodName = "Tiết 3", TimeRange = "08:40 - 09:30" },
                new Period { PeriodNumber = 4, PeriodName = "Tiết 4", TimeRange = "09:35 - 10:25" },
                new Period { PeriodNumber = 5, PeriodName = "Tiết 5", TimeRange = "10:30 - 11:20" },
                new Period { PeriodNumber = 6, PeriodName = "Tiết 6", TimeRange = "13:00 - 13:50" },
                new Period { PeriodNumber = 7, PeriodName = "Tiết 7", TimeRange = "13:55 - 14:45" },
                new Period { PeriodNumber = 8, PeriodName = "Tiết 8", TimeRange = "14:55 - 15:45" },
                new Period { PeriodNumber = 9, PeriodName = "Tiết 9", TimeRange = "15:50 - 16:40" },
                new Period { PeriodNumber = 10, PeriodName = "Tiết 10", TimeRange = "16:45 - 17:35" }
            );
            db.SaveChanges();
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

// 4. Kích hoạt Authentication TRƯỚC Authorization
app.UseAuthentication();
app.UseAuthorization();

// 5. Mở web lên vào thẳng Thời khóa biểu
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Schedules}/{action=Index}/{id?}");

app.Run();