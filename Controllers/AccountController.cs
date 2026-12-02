using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using TimetableApp.Data;
using TimetableApp.Models;
using TimetableApp.Services;

namespace TimetableApp.Controllers
{
    public class AccountController : Controller
    {
        private readonly TimetableContext _context;
        private readonly LanguageService _lang;

        public AccountController(TimetableContext context, LanguageService lang)
        {
            _context = context;
            _lang = lang;
        }

        private string HashPassword(string password)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            return Convert.ToBase64String(bytes);
        }

        // Lấy danh sách từng lớp riêng lẻ đã có trong TKB (tách cả các lớp ghép) để gợi ý khi sinh viên đăng ký
        private async Task LoadExistingClassesAsync()
        {
            var rawClasses = await _context.Schedules
                .Select(s => s.ClassName)
                .ToListAsync();

            ViewBag.ExistingClasses = rawClasses
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .SelectMany(c => c.Split(new[] { ',', ';', '+' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c)
                .ToList();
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
                ViewBag.Error = _lang.T("Sai tên đăng nhập hoặc mật khẩu!", "Invalid username or password!");
                ViewBag.ReturnUrl = returnUrl;
                return View();
            }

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
                ViewBag.Error = _lang.T("Vui lòng nhập hoặc chọn lớp học của bạn!", "Please enter or select your class!");
                await LoadExistingClassesAsync();
                return View(user);
            }

            user.ClassName = user.ClassName.Trim();

            if (ModelState.IsValid)
            {
                if (await _context.Users.AnyAsync(u => u.Username == user.Username))
                {
                    ViewBag.Error = _lang.T("Tên đăng nhập này đã tồn tại!", "This username is already taken!");
                    await LoadExistingClassesAsync();
                    return View(user);
                }

                user.Password = HashPassword(user.Password);
                _context.Users.Add(user);
                await _context.SaveChangesAsync();

                TempData["Success"] = _lang.T(
                    $"Đăng ký thành công tài khoản lớp {user.ClassName}! Vui lòng đăng nhập.",
                    $"Successfully registered student account for class {user.ClassName}! Please log in."
                );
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
            TempData["AdminRequired"] = _lang.T(
                "Chức năng này chỉ dành cho Quản trị viên (Admin). Vui lòng đăng nhập tài khoản Admin!",
                "This feature requires Administrator (Admin) access. Please log in with an Admin account!"
            );
            return RedirectToAction(nameof(Login), new { returnUrl });
        }
    }
}