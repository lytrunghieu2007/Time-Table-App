using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TimetableApp.Services
{
    public static class PasswordHelper
    {
        public static string HashPassword(string password)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(password));
            return Convert.ToBase64String(bytes);
        }

        // Yêu cầu: khớp 2 lần nhập, ít nhất 6 ký tự, có ký tự viết hoa (A-Z), KHÔNG dấu (chỉ ASCII in được, không khoảng trắng)
        public static string? ValidatePassword(string? password, string? confirmPassword, LanguageService lang)
        {
            if (string.IsNullOrEmpty(password))
            {
                return lang.T("Vui lòng nhập mật khẩu!", "Please enter a password!");
            }

            if (password != confirmPassword)
            {
                return lang.T("Mật khẩu xác nhận không khớp!", "Confirmation password does not match!");
            }

            if (password.Length < 6)
            {
                return lang.T("Mật khẩu phải có ít nhất 6 ký tự!", "Password must be at least 6 characters!");
            }

            // Kiểm tra chỉ chứa ký tự ASCII không dấu, không khoảng trắng
            if (!Regex.IsMatch(password, @"^[\x21-\x7E]+$"))
            {
                return lang.T(
                    "Mật khẩu không được chứa dấu tiếng Việt hoặc khoảng trắng!",
                    "Password must not contain accented characters or spaces!"
                );
            }

            // Bắt buộc có ít nhất 1 ký tự viết hoa không dấu (A-Z)
            if (!Regex.IsMatch(password, @"[A-Z]"))
            {
                return lang.T(
                    "Mật khẩu phải có ít nhất 1 chữ cái viết hoa không dấu (A-Z)!",
                    "Password must include at least one uppercase letter (A-Z)!"
                );
            }

            return null;
        }

        public static string GetDefaultResetPassword(string? role)
        {
            return string.Equals(role, "Teacher", StringComparison.OrdinalIgnoreCase)
                ? "Gv@123456"
                : "Sv@123456";
        }

        public static string GenerateTemporaryPassword()
        {
            return "Sv@123456";
        }
    }
}
