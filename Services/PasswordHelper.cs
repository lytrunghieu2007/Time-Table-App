using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TimetableApp.Services
{
    public static class PasswordHelper
    {
        // Chuẩn PBKDF2-HMAC-SHA512 có Salt ngẫu nhiên 128-bit của ASP.NET Core Identity
        private static readonly PasswordHasher<string> _hasher = new();

        public static string HashPassword(string password)
        {
            return _hasher.HashPassword("timetable-user", password ?? string.Empty);
        }

        // Hỗ trợ tương thích ngược mượt mà: tài khoản cũ (SHA-256) đăng nhập vẫn thành công và tự động nâng cấp sang PBKDF2 có muối!
        public static bool VerifyPassword(string inputPassword, string? storedHash, out bool needsRehash)
        {
            needsRehash = false;
            if (string.IsNullOrEmpty(storedHash) || inputPassword == null) return false;

            // 1. Định dạng PBKDF2 chuẩn ASP.NET Core Identity
            if (storedHash.StartsWith("AQAAAA", StringComparison.Ordinal))
            {
                var result = _hasher.VerifyHashedPassword("timetable-user", storedHash, inputPassword);
                if (result == PasswordVerificationResult.SuccessRehashNeeded)
                {
                    needsRehash = true;
                    return true;
                }
                return result == PasswordVerificationResult.Success;
            }

            // 2. Tương thích ngược với các tài khoản cũ dùng SHA-256 trước khi nâng cấp
            var legacySha256 = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(inputPassword)));
            var a = Encoding.UTF8.GetBytes(legacySha256);
            var b = Encoding.UTF8.GetBytes(storedHash);
            if (a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b))
            {
                needsRehash = true;
                return true;
            }

            return false;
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
