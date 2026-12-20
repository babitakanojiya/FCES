using FCES.Models;
using FCES.Models.Admin;
using FCES.Repositories;
using Microsoft.Extensions.Options;

namespace FCES.Services
{
    /// <summary>
    /// Automatic emails sent by the public website and the admin renewal reminder:
    /// student registration confirmation, contact enquiry notification (to the admin) and certificate renewal reminder.
    /// Every email goes through <see cref="IEmailNotificationService"/>, so it is written to EmailLog
    /// (Pending → Sent / Failed) and a failed email can be resent from Admin → Email History.
    /// None of these methods throw: a failed email never breaks the page that triggered it.
    /// </summary>
    public interface IAppEmailNotifications
    {
        Task<EmailSendResult?> SendRegistrationConfirmationAsync(Registration registration);
        Task<EmailSendResult?> SendContactNotificationAsync(int? contactId, ContactModel contact);
        Task<EmailSendResult> SendRenewalReminderAsync(CertificateRecord certificate, string verificationUrl, string requestedBy);
    }

    public sealed class AppEmailNotifications : IAppEmailNotifications
    {
        private readonly IEmailNotificationService _email;
        private readonly IEmailTemplateService _templates;
        private readonly IEmailLogRepository _log;
        private readonly IModuleSchema _schema;
        private readonly NotificationOptions _options;
        private readonly SmtpOptions _smtp;
        private readonly CompanyOptions _company;
        private readonly ILogger<AppEmailNotifications> _logger;

        public AppEmailNotifications(IEmailNotificationService email, IEmailTemplateService templates, IEmailLogRepository log,
                                     IModuleSchema schema, IOptions<NotificationOptions> options, IOptions<SmtpOptions> smtp,
                                     IOptions<CompanyOptions> company, ILogger<AppEmailNotifications> logger)
        {
            _email = email;
            _templates = templates;
            _log = log;
            _schema = schema;
            _options = options.Value;
            _smtp = smtp.Value;
            _company = company.Value;
            _logger = logger;
        }

        // ------------------------------------------------------------------
        // 1. Student registration confirmation
        // ------------------------------------------------------------------
        public async Task<EmailSendResult?> SendRegistrationConfirmationAsync(Registration registration)
        {
            try
            {
                if (!_options.SendRegistrationConfirmation) return null;
                if (!EmailNotificationService.IsValidEmail(registration.Email)) return null;   // email is optional on the form
                if (!await _schema.IsCertificateModuleReadyAsync()) return null;               // EmailLog table not created yet

                string name = string.Join(" ", new[] { registration.FirstName, registration.LastName }
                                                .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
                if (name.Length == 0) name = "Student";

                string subject = $"Registration Received - {registration.RegistrationNo}";
                string content = _templates.RenderContent("RegistrationConfirmation", new Dictionary<string, string?>
                {
                    ["StudentName"] = name,
                    ["RegistrationNo"] = registration.RegistrationNo,
                    ["CourseName"] = string.IsNullOrWhiteSpace(registration.CourseName) ? "-" : registration.CourseName,
                    ["CourseMode"] = string.IsNullOrWhiteSpace(registration.CourseMode) ? "-" : registration.CourseMode,
                    ["Phone"] = registration.Phone,
                    ["RegisteredOn"] = registration.CreatedDate.ToString("dd MMM yyyy, hh:mm tt")
                });

                return await _email.SendAndLogAsync(new OutgoingEmail
                {
                    EmailType = EmailTypes.RegistrationConfirmation,
                    RecipientEmail = registration.Email!.Trim(),
                    RecipientName = name,
                    Subject = subject,
                    LogBody = content,
                    HtmlBody = _templates.WrapInLayout(subject, content),
                    CreatedBy = "Website (registration form)"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Registration confirmation email could not be prepared");
                return null;
            }
        }

        // ------------------------------------------------------------------
        // 2. Contact form enquiry notification (to the admin)
        // ------------------------------------------------------------------
        public async Task<EmailSendResult?> SendContactNotificationAsync(int? contactId, ContactModel contact)
        {
            try
            {
                if (!_options.SendContactNotification) return null;
                string adminEmail = !string.IsNullOrWhiteSpace(_options.AdminEmail) ? _options.AdminEmail.Trim() : _smtp.FromEmail;
                if (!EmailNotificationService.IsValidEmail(adminEmail)) return null;
                if (!await _schema.IsCertificateModuleReadyAsync()) return null;

                string subject = $"New Website Enquiry - {Shorten(contact.FullName, 80)}";
                string content = _templates.RenderContent("ContactNotification", new Dictionary<string, string?>
                {
                    ["ContactName"] = contact.FullName,
                    ["ContactEmail"] = contact.Email,
                    ["ContactMobile"] = contact.MobileNumber,
                    ["EnquirySubject"] = string.IsNullOrWhiteSpace(contact.Subject) ? "-" : contact.Subject,
                    ["EnquiryMessage"] = contact.Message ?? "",
                    ["ReceivedOn"] = DateTime.Now.ToString("dd MMM yyyy, hh:mm tt"),
                    ["ReplyUrl"] = contactId.HasValue && !string.IsNullOrWhiteSpace(_company.WebsiteUrl)
                        ? $"{_company.WebsiteUrl.TrimEnd('/')}/Admin/Contact/Reply/{contactId.Value}"
                        : null
                });

                return await _email.SendAndLogAsync(new OutgoingEmail
                {
                    EmailType = EmailTypes.ContactNotification,
                    ContactId = contactId,
                    RecipientEmail = adminEmail,
                    RecipientName = _company.ShortName + " Admin",
                    Subject = subject,
                    LogBody = content,
                    HtmlBody = _templates.WrapInLayout(subject, content),
                    CreatedBy = "Website (contact form)"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Contact notification email could not be prepared");
                return null;
            }
        }

        // ------------------------------------------------------------------
        // 3. Certificate renewal reminder (sent by an admin, never twice within the interval)
        // ------------------------------------------------------------------
        public async Task<EmailSendResult> SendRenewalReminderAsync(CertificateRecord cert, string verificationUrl, string requestedBy)
        {
            try
            {
                if (cert.ExpiryDate == null)
                    return new EmailSendResult { Error = "This certificate has no expiry date, so no renewal reminder is needed." };

                int interval = Math.Max(1, _options.RenewalReminderIntervalDays);
                var last = await _log.LastSentAsync(cert.Id, EmailTypes.CertificateRenewal);
                if (last.HasValue && last.Value > DateTime.Now.AddDays(-interval))
                    return new EmailSendResult
                    {
                        Error = $"A renewal reminder was already sent on {last.Value:dd MMM yyyy}. " +
                                $"Another one can be sent after {last.Value.AddDays(interval):dd MMM yyyy}."
                    };

                bool expired = cert.ExpiryDate.Value.Date < DateTime.Today;
                int daysLeft = (cert.ExpiryDate.Value.Date - DateTime.Today).Days;
                string subject = expired
                    ? $"Your Certificate Has Expired - Renewal Required ({cert.CertificateNo})"
                    : $"Certificate Renewal Reminder - Expires on {cert.ExpiryDate.Value:dd MMM yyyy}";

                string content = _templates.RenderContent("CertificateRenewal", new Dictionary<string, string?>
                {
                    ["StudentName"] = cert.StudentName ?? "Student",
                    ["CourseName"] = cert.CourseName ?? "-",
                    ["CertificateName"] = cert.CertificateName ?? "Certificate",
                    ["CertificateNo"] = cert.CertificateNo,
                    ["ExpiryDate"] = cert.ExpiryDate.Value.ToString("dd MMM yyyy"),
                    ["StatusLine"] = expired
                        ? $"expired on {cert.ExpiryDate.Value:dd MMM yyyy}"
                        : daysLeft == 0 ? "expires today" : $"will expire in {daysLeft} day{(daysLeft == 1 ? "" : "s")} ({cert.ExpiryDate.Value:dd MMM yyyy})",
                    ["VerificationUrl"] = verificationUrl
                });

                return await _email.SendAndLogAsync(new OutgoingEmail
                {
                    EmailType = EmailTypes.CertificateRenewal,
                    UserId = cert.UserId,
                    CertificateId = cert.Id,
                    RecipientEmail = cert.StudentEmail ?? "",
                    RecipientName = cert.StudentName,
                    Subject = subject,
                    LogBody = content,
                    HtmlBody = _templates.WrapInLayout(subject, content),
                    CreatedBy = requestedBy
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Renewal reminder for certificate {Id} could not be prepared", cert.Id);
                return new EmailSendResult { Error = "The renewal reminder could not be prepared. Please try again." };
            }
        }

        private static string Shorten(string? s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length <= max ? s : s[..max] + "…";
        }
    }
}
