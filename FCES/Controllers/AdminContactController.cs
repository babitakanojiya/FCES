using System.Security.Claims;
using FCES.Models.Admin;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FCES.Controllers
{
    /// <summary>
    /// Workflow B - reply to a contact enquiry by email and keep the conversation history.
    /// Admin only. URLs: /Admin/Contact/{action}/{id}
    /// </summary>
    [Authorize(Roles = "Admin")]
    [Route("Admin/Contact/[action]/{id?}")]
    public class AdminContactController : Controller
    {
        private const string DefaultSubject = "Your enquiry to FCES";

        private readonly IContactRepository _contacts;
        private readonly IEmailLogRepository _emailLog;
        private readonly IEmailNotificationService _email;
        private readonly IEmailSender _sender;
        private readonly IEmailTemplateService _templates;
        private readonly IModuleSchema _schema;
        private readonly ILogger<AdminContactController> _logger;

        public AdminContactController(IContactRepository contacts, IEmailLogRepository emailLog, IEmailNotificationService email,
            IEmailSender sender, IEmailTemplateService templates, IModuleSchema schema, ILogger<AdminContactController> logger)
        {
            _contacts = contacts;
            _emailLog = emailLog;
            _email = email;
            _sender = sender;
            _templates = templates;
            _schema = schema;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> Reply(int id)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("~/Views/AdminCertificate/SetupRequired.cshtml");

            var contact = await _contacts.GetAsync(id);
            if (contact == null) return NotFound();

            return View(new ContactReplyViewModel
            {
                Contact = contact,
                History = await _emailLog.GetForContactAsync(id),
                SmtpConfigured = _sender.IsConfigured,
                Input = new ContactReplyInput
                {
                    ContactId = id,
                    Subject = "Re: " + (string.IsNullOrWhiteSpace(contact.Subject) ? DefaultSubject : contact.Subject.Trim())
                }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reply(int id, [Bind(Prefix = "Input")] ContactReplyInput input)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("~/Views/AdminCertificate/SetupRequired.cshtml");

            var contact = await _contacts.GetAsync(id);
            if (contact == null) return NotFound();

            if (!EmailNotificationService.IsValidEmail(contact.Email))
                ModelState.AddModelError("", "This enquiry does not have a valid email address, so a reply cannot be emailed.");

            if (!ModelState.IsValid)
            {
                return View(new ContactReplyViewModel
                {
                    Contact = contact,
                    Input = input,
                    History = await _emailLog.GetForContactAsync(id),
                    SmtpConfigured = _sender.IsConfigured
                });
            }

            string adminName = User.Identity?.Name ?? "FCES Team";
            string content = _templates.RenderContent("ContactReply", new Dictionary<string, string?>
            {
                ["ContactName"] = string.IsNullOrWhiteSpace(contact.FullName) ? "Sir / Madam" : contact.FullName,
                ["ReplyHtml"] = _templates.TextToHtml(input.Body),
                ["AdminName"] = adminName,
                ["EnquiryDate"] = contact.CreatedDate?.ToString("dd MMM yyyy") ?? "",
                ["OriginalMessage"] = contact.Message ?? ""
            });
            string subject = input.Subject.Trim();

            var result = await _email.SendAndLogAsync(new OutgoingEmail
            {
                EmailType = EmailTypes.ContactReply,
                ContactId = id,
                RecipientEmail = contact.Email!.Trim(),
                RecipientName = contact.FullName,
                Subject = subject,
                LogBody = content,
                HtmlBody = _templates.WrapInLayout(subject, content),
                CreatedBy = User.FindFirstValue(ClaimTypes.Email) is { Length: > 0 } email ? email : adminName
            });

            if (result.Success)
            {
                try { await _contacts.MarkRepliedAsync(id, adminName); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not mark contact {Id} as replied", id); }
                TempData["AdminSuccess"] = $"Reply sent to {contact.Email}.";
            }
            else
            {
                TempData["AdminError"] = $"The reply could not be sent: {result.Error} Your message is saved in the history below; you can resend it from Email History.";
            }

            return RedirectToAction(nameof(Reply), new { id });
        }
    }
}
