using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using TimetableApp.Data;
using TimetableApp.Models;

namespace TimetableApp.Controllers
{
    public class AccountController : Controller
    {
        private readonly TimetableContext _context;

        public AccountController(TimetableContext context)
        {
            _context = context;
        }

        private string HashPassword(string password)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            return Convert.ToBase64String(bytes);
        }

        // Lấy danh sách lớp đã có trong TKB để gợi ý khi sinh viên đăng ký
        private async Task LoadExistingClassesAsync()
        {
            ViewBag.ExistingClasses = await _context.Schedules
                .Select(s => s.ClassName)
                .Distinct()
                .OrderBy(c => c)
                .ToListAsync();
        }

        // 1. ĐĂNG NHẬP
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string username, string password, string? returnUrl = null)
        {
            var hashedPassword = HashPassword(password);
            var user = await _context.Users
                .FirstOrDefaultAsync(u => u.Username == username && u.Password == hashedPassword);

            if (user == null)
            {
                ViewBag.Error = "Sai tên đăng nhập hoặc mật khẩu!";
                ViewBag.ReturnUrl = returnUrl;
                return View();
            }

            // Lưu Username, Role và ClassName vào Cookie Claims
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("ClassName", user.ClassName ?? string.Empty)
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return RedirectToAction("Index", "Schedules");
        }

        // 2. ĐĂNG KÝ TÀI KHOẢN SINH VIÊN (CÓ LỚP HỌC)
        [HttpGet]
        public async Task<IActionResult> Register()
        {
            await LoadExistingClassesAsync();
            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(User user)
        {
            user.Role = "Student";

            if (string.IsNullOrWhiteSpace(user.ClassName))
            {
                ViewBag.Error = "Vui lòng nhập hoặc chọn lớp học của bạn!";
                await LoadExistingClassesAsync();
                return View(user);
            }

            user.ClassName = user.ClassName.Trim();

            if (ModelState.IsValid)
            {
                if (await _context.Users.AnyAsync(u => u.Username == user.Username))
                {
                    ViewBag.Error = "Tên đăng nhập này đã tồn tại!";
                    await LoadExistingClassesAsync();
                    return View(user);
                }

                user.Password = HashPassword(user.Password);
                _context.Users.Add(user);
                await _context.SaveChangesAsync();

                TempData["Success"] = $"Đăng ký thành công tài khoản lớp {user.ClassName}! Vui lòng đăng nhập.";
                return RedirectToAction(nameof(Login));
            }

            await LoadExistingClassesAsync();
            return View(user);
        }

        // 3. ĐĂNG XUẤT
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        // 4. KHÔNG ĐỦ QUYỀN
        public IActionResult AccessDenied(string? returnUrl = null)
        {
            TempData["AdminRequired"] = "Chức năng này chỉ dành cho Quản trị viên (Admin). Vui lòng đăng nhập tài khoản Admin!";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }
    }
}