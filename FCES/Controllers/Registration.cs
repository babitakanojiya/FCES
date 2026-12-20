using Microsoft.AspNetCore.Mvc;
using FCES.Data;
using FCES.Models;
using FCES.Services;
using System;
using System.IO;
using System.Linq;

namespace FCES.Controllers
{
    public class RegistrationController : Controller
    {
        private readonly AppDbContext _context;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<RegistrationController> _logger;
        private readonly IAppEmailNotifications _notifications;

        // Allowed upload types (files are saved under wwwroot/uploads, so only safe document/image types are accepted)
        private const long MaxUploadBytes = 5 * 1024 * 1024;
        private static readonly string[] PhotoExtensions = { ".jpg", ".jpeg", ".png", ".webp" };
        private static readonly string[] DocumentExtensions = { ".pdf", ".doc", ".docx", ".jpg", ".jpeg", ".png" };

        public RegistrationController(AppDbContext context, IWebHostEnvironment env, ILogger<RegistrationController> logger,
                                      IAppEmailNotifications notifications)
        {
            _context = context;
            _env = env;
            _logger = logger;
            _notifications = notifications;
        }

        public IActionResult Index()
        {
            return View("Registration");
        }

        public IActionResult Create()
        {
            return View("Registration");
        }

        [HttpPost]
        public async Task<IActionResult> Register(Registration model, IFormFile? Photo, IFormFile? Resume, IFormFile? Certificate)
        {
            ModelState.Remove("RegistrationNo");
            ModelState.Remove("PhotoPath");
            ModelState.Remove("ResumePath");
            ModelState.Remove("CertificatePath");
            ModelState.Remove("Photo");
            ModelState.Remove("Resume");
            ModelState.Remove("Certificate");

            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage)
                    .ToList();

                foreach (var err in errors)
                {
                    _logger.LogWarning("Registration validation error: {Error}", err);
                }

                return View("Registration");
            }

            string? uploadError = ValidateUpload(Photo, "Photo", PhotoExtensions)
                                  ?? ValidateUpload(Resume, "Resume", DocumentExtensions)
                                  ?? ValidateUpload(Certificate, "Certificate", DocumentExtensions);
            if (uploadError != null)
            {
                ViewBag.Error = uploadError;
                return View("Registration");
            }

            string regNo = "FCES" + Guid.NewGuid().ToString("N").Substring(0, 10).ToUpper();
            model.RegistrationNo = regNo;

            string folder = Path.Combine(_env.WebRootPath, "uploads");

            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder);

            // PHOTO
            if (Photo != null)
            {
                string photoName = regNo + "_photo" + Path.GetExtension(Photo.FileName).ToLowerInvariant();
                string path = Path.Combine(folder, photoName);

                using (var stream = new FileStream(path, FileMode.Create))
                {
                    Photo.CopyTo(stream);
                }

                model.PhotoPath = "/uploads/" + photoName;
            }

            // RESUME
            if (Resume != null)
            {
                string resumeName = regNo + "_resume" + Path.GetExtension(Resume.FileName).ToLowerInvariant();
                string path = Path.Combine(folder, resumeName);

                using (var stream = new FileStream(path, FileMode.Create))
                {
                    Resume.CopyTo(stream);
                }

                model.ResumePath = "/uploads/" + resumeName;
            }

            // CERTIFICATE
            if (Certificate != null)
            {
                string certName = regNo + "_certificate" + Path.GetExtension(Certificate.FileName).ToLowerInvariant();
                string path = Path.Combine(folder, certName);

                using (var stream = new FileStream(path, FileMode.Create))
                {
                    Certificate.CopyTo(stream);
                }

                model.CertificatePath = "/uploads/" + certName;
            }

            try
            {
                _context.Registration.Add(model);
                _context.SaveChanges();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Registration save failed for {RegNo}", regNo);
                // the technical details are in the log; visitors get a plain message (database errors are not shown publicly)
                ViewBag.Error = "Your registration could not be saved. Please try again in a few minutes.";
                return View("Registration");
            }

            // Confirmation email (only when the student entered an email address). Never blocks the registration:
            // the result is written to Email History, where the admin can resend a failed email.
            await _notifications.SendRegistrationConfirmationAsync(model);

            // RETURN SAME PAGE WITH SUCCESS MESSAGE
            ViewBag.RegNo = regNo;
            ViewBag.Success = true;

            return View("Registration");
        }

        private static string? ValidateUpload(IFormFile? file, string label, string[] allowedExtensions)
        {
            if (file == null || file.Length == 0) return null;
            if (file.Length > MaxUploadBytes) return $"{label} must be smaller than {MaxUploadBytes / (1024 * 1024)} MB.";
            string ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(ext))
                return $"{label}: only {string.Join(", ", allowedExtensions)} files are allowed.";
            return null;
        }
    }
}
