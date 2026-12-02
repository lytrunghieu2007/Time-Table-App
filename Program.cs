using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using TimetableApp.Data;
using TimetableApp.Models;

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

builder.Services.AddControllersWithViews();

var app = builder.Build();

// 3. Tự động tạo sẵn tài khoản Admin (admin / 123456) nếu chưa có trong SQLite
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