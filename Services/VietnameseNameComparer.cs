using System.Globalization;
using TimetableApp.Models;

namespace TimetableApp.Services
{
    /// <summary>
    /// So sánh và sắp xếp Họ tên tiếng Việt chuẩn A-B-C (theo Tên trước, sau đó Họ & tên đệm theo bảng chữ cái vi-VN).
    /// VD: Trần Đức Anh -> Hoàng Trần Đình Bách -> Nguyễn Tiến Đạt -> Lý Trung Hiếu -> Đặng Anh Quân...
    /// </summary>
    public sealed class VietnameseNameComparer : IComparer<string?>
    {
        public static readonly VietnameseNameComparer Instance = new();
        private static readonly StringComparer ViComparer = StringComparer.Create(CultureInfo.GetCultureInfo("vi-VN"), ignoreCase: true);

        public static (string GivenName, string FamilyAndMiddle) SplitVietnameseName(string? fullName)
        {
            var trimmed = (fullName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed)) return (string.Empty, string.Empty);

            var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1) return (parts[0], string.Empty);

            var givenName = parts[^1];
            var familyAndMiddle = string.Join(' ', parts, 0, parts.Length - 1);
            return (givenName, familyAndMiddle);
        }

        public int Compare(string? x, string? y)
        {
            var (gx, fx) = SplitVietnameseName(x);
            var (gy, fy) = SplitVietnameseName(y);

            int cmp = ViComparer.Compare(gx, gy);
            if (cmp != 0) return cmp;

            cmp = ViComparer.Compare(fx, fy);
            if (cmp != 0) return cmp;

            return ViComparer.Compare(x ?? string.Empty, y ?? string.Empty);
        }
    }

    public static class StudentSortExtensions
    {
        public static List<User> OrderByVietnameseName(this IEnumerable<User> users)
        {
            return users
                .OrderBy(u => string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName, VietnameseNameComparer.Instance)
                .ThenBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<Teacher> OrderByVietnameseName(this IEnumerable<Teacher> teachers, bool descending = false)
        {
            return descending
                ? teachers
                    .OrderByDescending(t => t.FullName, VietnameseNameComparer.Instance)
                    .ThenBy(t => t.Email, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : teachers
                    .OrderBy(t => t.FullName, VietnameseNameComparer.Instance)
                    .ThenBy(t => t.Email, StringComparer.OrdinalIgnoreCase)
                    .ToList();
        }
    }
}
