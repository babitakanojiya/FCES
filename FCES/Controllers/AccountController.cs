using System.Security.Claims;
using FCES.Data;
using FCES.Models;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;

namespace FCES.Controllers
{
    public class AccountController : Controller
    {
        private const string AdminRole = "Admin";
        private const string UserRole = "User";

        private readonly AppDbContext _context;
        private readonly IPasswordService _passwords;
        private readonly IAdminRepository _adminRepository;
        private readonly ILogger<AccountController> _logger;

        public AccountController(AppDbContext context, IPasswordService passwords,
                                 IAdminRepository adminRepository, ILogger<AccountController> logger)
        {
            _context = context;
            _passwords = passwords;
            _adminRepository = adminRepository;
            _logger = logger;
        }

        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            // Already signed in: go straight to the right dashboard
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToHome(User.IsInRole(AdminRole) ? AdminRole : UserRole, returnUrl);

            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
        {
            if (!ModelState.IsValid)
                return View(model);

            string username = model.Username.Trim();
            var user = _context.Users.FirstOrDefault(x => x.Email == username || x.Mobile == username);

            if (user == null || !_passwords.Verify(user.Password, model.Password, out bool needsUpgrade))
            {
                ViewBag.Error = "User not found. Please sign up.";
                ViewBag.HighlightSignup = true; // only highlight
                return View(model);
            }

            if (!await _adminRepository.IsUserActiveAsync(user.Id))
            {
                ViewBag.Error = "Your account is inactive. Please contact the administrator.";
                return View(model);
            }

            // Existing plain-text password: replace it with a secure hash now that we know it is correct
            if (needsUpgrade)
            {
                try
                {
                    user.Password = _passwords.Hash(model.Password);
                    _context.SaveChanges();
                }
                catch (Exception ex)
                {
                    // Login still succeeds; the password will be upgraded on the next login
                    _logger.LogError(ex, "Could not upgrade password hash for user {UserId}", user.Id);
                }
            }

            string role = string.Equals(user.Role?.Trim(), AdminRole, StringComparison.OrdinalIgnoreCase) ? AdminRole : UserRole;

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Name, user.Name),
                new(ClaimTypes.Email, user.Email ?? ""),
                new(ClaimTypes.Role, role)
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);

            // Kept for existing code that reads the session
            HttpContext.Session.SetString("UserName", user.Name);
            HttpContext.Session.SetString("UserRole", role);

            return RedirectToHome(role, returnUrl);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Register(User user, string ConfirmPassword)
        {
            if (user.Password != ConfirmPassword)
            {
                ViewBag.Error = "Passwords do not match";
                return View("Login");
            }

            if (_context.Users.Any(x => x.Email == user.Email || x.Mobile == user.Mobile))
            {
                ViewBag.Error = "An account with this email or mobile number already exists. Please log in.";
                return View("Login");
            }

            user.Role = UserRole;
            user.Password = _passwords.Hash(user.Password);
            user.CreatedDate = DateTime.Now;

            _context.Users.Add(user);
            _context.SaveChanges();

            return RedirectToAction("Login");
        }

        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            HttpContext.Session.Clear();
            return RedirectToAction("Login");
        }

        public IActionResult AccessDenied()
        {
            return View();
        }

        private IActionResult RedirectToHome(string role, string? returnUrl)
        {
            // Only follow a local return URL, and never send a normal user to an admin page
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                && (role == AdminRole || !returnUrl.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase)))
            {
                return LocalRedirect(returnUrl);
            }

            if (role == AdminRole)
                return RedirectToAction("Dashboard", "Admin");

            return RedirectToAction("Index", "PaidOnlineClass");
        }
    }
}
