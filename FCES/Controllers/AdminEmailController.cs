using FCES.Models.Admin;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FCES.Controllers
{
    /// <summary>
    /// Email History: every email sent by the application (activation, generated certificate, contact reply)
    /// with its status and error message. Failed emails can be sent again. Admin only. URLs: /Admin/Emails/...
    /// </summary>
    [Authorize(Roles = "Admin")]
    [Route("Admin/Emails/{action=Index}/{id?}")]
    public class AdminEmailController : Controller
    {
        private static readonly string[] Statuses = { "all", "sent", "failed", "pending" };
        private static readonly string[] Types = { EmailTypes.CertificateActivation, EmailTypes.CertificateGenerated, EmailTypes.ContactReply,
                                                           EmailTypes.RegistrationConfirmation, EmailTypes.ContactNotification, EmailTypes.CertificateRenewal };

        private readonly IEmailLogRepository _log;
        private readonly IEmailNotificationService _email;
        private readonly IEmailSender _sender;
        private readonly IModuleSchema _schema;
        private readonly ILogger<AdminEmailController> _logger;

        public AdminEmailController(IEmailLogRepository log, IEmailNotificationService email, IEmailSender sender,
                                    IModuleSchema schema, ILogger<AdminEmailController> logger)
        {
            _log = log;
            _email = email;
            _sender = sender;
            _schema = schema;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> Index([FromQuery] ListQuery query, string? type)
        {
            bool ready = await _schema.IsCertificateModuleReadyAsync();
            query.Normalize("created", "desc", "all", Statuses);
            if (type != null && !Types.Contains(type)) type = null;

            var model = new EmailLogListViewModel
            {
                Action = nameof(Index),
                Query = query,
                EmailType = type,
                Icon = "fas fa-envelope-open-text",
                Title = "Email History",
                Subtitle = "All emails sent by the application, with delivery status.",
                ModuleReady = ready,
                SmtpConfigured = _sender.IsConfigured,
                StatusTabs = new() { ("all", "All"), ("sent", "Sent"), ("failed", "Failed"), ("pending", "Pending") }
            };

            if (!ready) return View(model);

            try
            {
                (model.Items, model.TotalCount) = await _log.ListAsync(query, type);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load email history");
                model.ErrorMessage = "Email history could not be loaded. Please check the database connection and try again.";
            }
            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var item = await _log.GetAsync(id);
            if (item == null) return NotFound();
            return View(item);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Retry(int id, string? returnUrl)
        {
            var result = await _email.RetryAsync(id, User.Identity?.Name ?? "Admin");
            if (result.Success) TempData["AdminSuccess"] = "The email was sent successfully.";
            else TempData["AdminError"] = "The email could not be sent: " + result.Error;

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
            return RedirectToAction(nameof(Index));
        }
    }
}
