namespace TimetableApp.Services
{
    public class LanguageService
    {
        private readonly IHttpContextAccessor _httpContextAccessor;

        public LanguageService(IHttpContextAccessor httpContextAccessor)
        {
            _httpContextAccessor = httpContextAccessor;
        }

        public string Current
        {
            get
            {
                var cookie = _httpContextAccessor.HttpContext?.Request.Cookies["AppLang"];
                return string.Equals(cookie, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
            }
        }

        public bool IsEnglish => Current == "en";

        public string T(string vi, string en) => IsEnglish ? en : vi;

        public string DayName(int dayOfWeek)
        {
            if (!IsEnglish) return dayOfWeek == 8 ? "Chủ nhật" : $"Thứ {dayOfWeek}";
            return dayOfWeek switch
            {
                2 => "Monday",
                3 => "Tuesday",
                4 => "Wednesday",
                5 => "Thursday",
                6 => "Friday",
                7 => "Saturday",
                8 => "Sunday",
                _ => $"Day {dayOfWeek}"
            };
        }

        public string PeriodDisplay(string? periodName, int periodNumber)
        {
            if (string.IsNullOrWhiteSpace(periodName))
                return IsEnglish ? $"Period {periodNumber}" : $"Tiết {periodNumber}";

            if (IsEnglish && periodName.Trim().StartsWith("Tiết ", StringComparison.OrdinalIgnoreCase))
            {
                var suffix = periodName.Trim().Substring(5).Trim();
                return $"Period {suffix}";
            }

            return periodName;
        }
    }
}
