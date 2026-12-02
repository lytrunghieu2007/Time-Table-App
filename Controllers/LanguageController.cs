using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace TimetableApp.Controllers
{
    [AllowAnonymous]
    public class LanguageController : Controller
    {
        [HttpGet]
        public IActionResult Set(string lang, string? returnUrl = null)
        {
            var normalized = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";

            Response.Cookies.Append("AppLang", normalized, new CookieOptions
            {
                Expires = DateTimeOffset.UtcNow.AddYears(1),
                HttpOnly = false,
                IsEssential = true,
                SameSite = SameSiteMode.Lax,
                Path = "/"
            });

            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }

            return RedirectToAction("Index", "Schedules");
        }
    }
}
