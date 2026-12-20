using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using FCES.Models.Admin;
using FCES.Repositories;
using Microsoft.Extensions.Options;

namespace FCES.Services
{
    // ======================================================================
    // SMTP sender
    // ======================================================================

    public interface IEmailSender
    {
        bool IsConfigured { get; }
        string FromAddress { get; }

        /// <summary>Sends the message. Throws if the SMTP server reports a failure.</summary>
        Task SendAsync(string toEmail, string? toName, string subject, string html, string? attachmentPath, string? attachmentName);
    }

    /// <summary>
    /// Sends email through the SMTP server configured in appsettings.json ("Smtp").
    /// The password comes from user-secrets / environment variable "Smtp__Password", never from source code.
    /// The company logo is embedded in the message (inline image), so it shows without loading external images.
    /// </summary>
    public sealed class SmtpEmailSender : IEmailSender
    {
        public const string LogoContentId = "company-logo";

        private readonly SmtpOptions _smtp;
        private readonly CompanyOptions _company;
        private readonly IWebHostEnvironment _env;

        public SmtpEmailSender(IOptions<SmtpOptions> smtp, IOptions<CompanyOptions> company, IWebHostEnvironment env)
        {
            _smtp = smtp.Value;
            _company = company.Value;
            _env = env;
        }

        public bool IsConfigured => _smtp.IsConfigured;
        public string FromAddress => _smtp.FromEmail;

        public async Task SendAsync(string toEmail, string? toName, string subject, string html, string? attachmentPath, string? attachmentName)
        {
            if (!IsConfigured)
                throw new InvalidOperationException("Email is not configured. Set Smtp:Host and Smtp:FromEmail in appsettings.json.");

            using var message = new MailMessage
            {
                From = new MailAddress(_smtp.FromEmail, _smtp.FromName),
                Subject = subject,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8
            };
            message.To.Add(new MailAddress(toEmail, toName ?? ""));

            // plain-text version for email clients that do not show HTML
            var plain = AlternateView.CreateAlternateViewFromString(HtmlToText(html), Encoding.UTF8, MediaTypeNames.Text.Plain);
            var htmlView = AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html);

            string logoPath = Path.GetFullPath(Path.Combine(_env.ContentRootPath, _company.LogoPath));
            if (File.Exists(logoPath))
            {
                var logo = new LinkedResource(logoPath, MediaTypeNames.Image.Jpeg) { ContentId = LogoContentId, TransferEncoding = TransferEncoding.Base64 };
                htmlView.LinkedResources.Add(logo);
            }
            message.AlternateViews.Add(plain);
            message.AlternateViews.Add(htmlView);

            if (!string.IsNullOrEmpty(attachmentPath))
            {
                var attachment = new Attachment(attachmentPath, MediaTypeNames.Application.Pdf);
                if (!string.IsNullOrEmpty(attachmentName)) attachment.Name = attachmentName;
                message.Attachments.Add(attachment);
            }

            using var client = new SmtpClient(_smtp.Host, _smtp.Port)
            {
                EnableSsl = _smtp.EnableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = Math.Max(5, _smtp.TimeoutSeconds) * 1000
            };
            if (!string.IsNullOrEmpty(_smtp.UserName))
            {
                client.UseDefaultCredentials = false;
                client.Credentials = new NetworkCredential(_smtp.UserName, _smtp.Password);
            }

            await client.SendMailAsync(message);
        }

        private static string HtmlToText(string html)
        {
            string text = Regex.Replace(html, "<(br|/p|/tr|/h[1-6]|/div)[^>]*>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<style[^>]*>.*?</style>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", "");
            text = WebUtility.HtmlDecode(text);
            text = Regex.Replace(text, "[ \t]+", " ");
            text = Regex.Replace(text, "\n\\s*\n\\s*\n+", "\n\n");
            return text.Trim();
        }
    }

    // ======================================================================
    // HTML templates
    // ======================================================================

    public interface IEmailTemplateService
    {
        /// <summary>Renders EmailTemplates/{templateName}.html. Values are HTML-encoded; keys ending in "Html" are inserted as-is.</summary>
        string RenderContent(string templateName, IDictionary<string, string?> values);

        /// <summary>Wraps content in the shared branded layout (logo, header, footer with contact details).</summary>
        string WrapInLayout(string subject, string contentHtml);

        /// <summary>Converts text typed by the admin into safe HTML paragraphs.</summary>
        string TextToHtml(string text);
    }

    public sealed class EmailTemplateService : IEmailTemplateService
    {
        private static readonly Regex Placeholder = new(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}", RegexOptions.Compiled);
        private static readonly Regex HtmlComment = new(@"<!--.*?-->\s*", RegexOptions.Compiled | RegexOptions.Singleline);
        private readonly IWebHostEnvironment _env;
        private readonly CompanyOptions _company;

        public EmailTemplateService(IWebHostEnvironment env, IOptions<CompanyOptions> company)
        {
            _env = env;
            _company = company.Value;
        }

        public string RenderContent(string templateName, IDictionary<string, string?> values)
        {
            return Fill(Load(templateName), values);
        }

        public string WrapInLayout(string subject, string contentHtml)
        {
            var values = new Dictionary<string, string?>
            {
                ["Subject"] = subject,
                ["ContentHtml"] = contentHtml,
                ["LogoCid"] = "cid:" + SmtpEmailSender.LogoContentId,
                ["Year"] = DateTime.Now.Year.ToString()
            };
            return Fill(Load("_Layout"), values);
        }

        public string TextToHtml(string text)
        {
            var paragraphs = (text ?? "").Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder();
            foreach (var p in paragraphs)
            {
                string encoded = HtmlEncoder.Default.Encode(p.Trim()).Replace("\n", "<br>");
                sb.Append("<p style=\"margin:0 0 14px;\">").Append(encoded).Append("</p>");
            }
            return sb.ToString();
        }

        private string Fill(string template, IDictionary<string, string?> values)
        {
            // company details are available in every template
            var all = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["CompanyName"] = _company.Name,
                ["CompanyShortName"] = _company.ShortName,
                ["CompanyEmail"] = _company.Email,
                ["CompanyPhone"] = _company.Phone,
                ["CompanyAddress"] = _company.Address
            };
            foreach (var kv in values) all[kv.Key] = kv.Value;

            return Placeholder.Replace(template, m =>
            {
                string key = m.Groups[1].Value;
                if (!all.TryGetValue(key, out var value) || value == null) return "";
                return key.EndsWith("Html", StringComparison.OrdinalIgnoreCase) || key.Equals("LogoCid", StringComparison.OrdinalIgnoreCase)
                    ? value
                    : HtmlEncoder.Default.Encode(value);
            });
        }

        private string Load(string name)
        {
            if (!Regex.IsMatch(name, "^[A-Za-z0-9_]+$")) throw new ArgumentException("Invalid template name.");
            string path = Path.Combine(_env.ContentRootPath, "EmailTemplates", name + ".html");
            if (!File.Exists(path)) throw new FileNotFoundException($"Email template '{name}' was not found.", path);
            // HTML comments in the template files are notes for whoever edits them; they are not sent
            return HtmlComment.Replace(File.ReadAllText(path, Encoding.UTF8), "");
        }
    }

    // ======================================================================
    // Send + log
    // ======================================================================

    public interface IEmailNotificationService
    {
        /// <summary>Saves the email in EmailLog (Pending), sends it, then marks it Sent or Failed. Never throws.</summary>
        Task<EmailSendResult> SendAndLogAsync(OutgoingEmail email);

        /// <summary>Sends a Failed email again (same content and attachment) and records the result as a new log entry.</summary>
        Task<EmailSendResult> RetryAsync(int logId, string requestedBy);
    }

    public sealed class EmailNotificationService : IEmailNotificationService
    {
        private const long MaxAttachmentBytes = 10 * 1024 * 1024;

        private readonly IEmailSender _sender;
        private readonly IEmailTemplateService _templates;
        private readonly IEmailLogRepository _log;
        private readonly ICertificateRepository _certificates;
        private readonly ICertificateFileStore _files;
        private readonly ILogger<EmailNotificationService> _logger;

        public EmailNotificationService(IEmailSender sender, IEmailTemplateService templates, IEmailLogRepository log,
                                        ICertificateRepository certificates, ICertificateFileStore files,
                                        ILogger<EmailNotificationService> logger)
        {
            _sender = sender;
            _templates = templates;
            _log = log;
            _certificates = certificates;
            _files = files;
            _logger = logger;
        }

        public async Task<EmailSendResult> SendAndLogAsync(OutgoingEmail email)
        {
            var result = new EmailSendResult();

            if (!IsValidEmail(email.RecipientEmail))
            {
                result.Error = "The recipient email address is not valid.";
                _logger.LogWarning("Email {Type} not sent: invalid recipient address", email.EmailType);
                // still logged below (as Failed) when it can be stored
            }

            try
            {
                result.LogId = await _log.InsertAsync(email, _sender.FromAddress);
            }
            catch (Exception ex)
            {
                // Without a log row we do not send, so nothing is ever sent "untracked".
                _logger.LogError(ex, "Could not write EmailLog entry for {Type}", email.EmailType);
                result.Error = "The email could not be recorded in the database, so it was not sent.";
                return result;
            }

            if (result.Error == null && !_sender.IsConfigured)
                result.Error = "Email is not configured on the server (SMTP settings are missing).";

            if (result.Error == null && email.AttachmentPath != null)
                result.Error = ValidateAttachment(email.AttachmentPath);

            if (result.Error == null)
            {
                try
                {
                    await _sender.SendAsync(email.RecipientEmail, email.RecipientName, email.Subject, email.HtmlBody,
                                            email.AttachmentPath, email.AttachmentName);
                    result.Success = true;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SMTP failure sending {Type} email (log {LogId})", email.EmailType, result.LogId);
                    result.Error = CleanError(ex);
                }
            }

            try
            {
                if (result.Success) await _log.MarkSentAsync(result.LogId);
                else await _log.MarkFailedAsync(result.LogId, result.Error ?? "Unknown error");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not update EmailLog {LogId}", result.LogId);
            }

            return result;
        }

        public async Task<EmailSendResult> RetryAsync(int logId, string requestedBy)
        {
            var item = await _log.GetAsync(logId);
            if (item == null) return new EmailSendResult { Error = "Email record not found." };
            if (item.Status == EmailStatus.Sent) return new EmailSendResult { LogId = logId, Error = "This email was already sent successfully." };

            string? attachmentPath = null;
            if (!string.IsNullOrEmpty(item.AttachmentName) && item.CertificateId.HasValue)
            {
                var cert = await _certificates.GetAsync(item.CertificateId.Value);
                attachmentPath = cert?.PdfPath == null ? null : _files.GetFullPath(cert.PdfPath);
                if (attachmentPath == null || !File.Exists(attachmentPath))
                    return new EmailSendResult { LogId = logId, Error = "The certificate PDF for this email no longer exists." };
            }

            return await SendAndLogAsync(new OutgoingEmail
            {
                EmailType = item.EmailType,
                UserId = item.UserId,
                CertificateId = item.CertificateId,
                ContactId = item.ContactId,
                RecipientEmail = item.RecipientEmail,
                Subject = item.Subject,
                LogBody = item.Body,
                HtmlBody = _templates.WrapInLayout(item.Subject, item.Body),
                AttachmentPath = attachmentPath,
                AttachmentName = item.AttachmentName,
                CreatedBy = requestedBy
            });
        }

        public static bool IsValidEmail(string? email)
        {
            if (string.IsNullOrWhiteSpace(email) || email.Length > 300) return false;
            try
            {
                var addr = new MailAddress(email.Trim());
                return addr.Address == email.Trim() && addr.Host.Contains('.');
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private string? ValidateAttachment(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "The certificate PDF file was not found, so the email was not sent.";
            if (!_files.IsInsideStorage(path)) return "The attachment is not a stored certificate file.";
            if (!File.Exists(path)) return "The certificate PDF file was not found, so the email was not sent.";
            var info = new FileInfo(path);
            if (!string.Equals(info.Extension, ".pdf", StringComparison.OrdinalIgnoreCase)) return "Only PDF attachments are allowed.";
            if (info.Length == 0 || info.Length > MaxAttachmentBytes) return "The certificate PDF is empty or larger than 10 MB.";
            using var fs = File.OpenRead(path);
            var head = new byte[5];
            if (fs.Read(head, 0, 5) != 5 || Encoding.ASCII.GetString(head) != "%PDF-") return "The attachment is not a valid PDF file.";
            return null;
        }

        /// <summary>Short, safe error text for the log (no credentials, no stack traces).</summary>
        private static string CleanError(Exception ex)
        {
            string msg = ex.Message;
            if (ex.InnerException != null && !string.IsNullOrWhiteSpace(ex.InnerException.Message))
                msg += " (" + ex.InnerException.Message + ")";
            msg = msg.Replace("\r", " ").Replace("\n", " ");
            return msg.Length > 900 ? msg.Substring(0, 900) : msg;
        }
    }

    // ======================================================================
    // Certificate PDF storage (outside wwwroot, so files are only reachable through the Admin download action)
    // ======================================================================

    public interface ICertificateFileStore
    {
        /// <summary>Saves the PDF and returns the relative path stored in the database.</summary>
        string Save(string certificateNo, byte[] pdf);
        string GetFullPath(string relativePath);
        bool IsInsideStorage(string fullPath);
        void TryDelete(string relativePath);
    }

    public sealed class CertificateFileStore : ICertificateFileStore
    {
        private readonly string _root;
        private readonly ILogger<CertificateFileStore> _logger;

        public CertificateFileStore(IWebHostEnvironment env, IOptions<CertificateOptions> options, ILogger<CertificateFileStore> logger)
        {
            _root = Path.GetFullPath(Path.Combine(env.ContentRootPath, options.Value.StorageFolder));
            _logger = logger;
        }

        public string Save(string certificateNo, byte[] pdf)
        {
            string year = DateTime.Now.Year.ToString();
            string safeName = Regex.Replace(certificateNo, @"[^A-Za-z0-9\-]", "_");
            string folder = Path.Combine(_root, year);
            Directory.CreateDirectory(folder);

            string fileName = $"{safeName}.pdf";
            string full = Path.Combine(folder, fileName);
            if (File.Exists(full))
                fileName = $"{safeName}_{DateTime.Now:yyyyMMddHHmmss}.pdf";   // never overwrite an existing certificate file
            full = Path.Combine(folder, fileName);

            File.WriteAllBytes(full, pdf);
            return Path.Combine(year, fileName).Replace('\\', '/');
        }

        public string GetFullPath(string relativePath)
        {
            string full = Path.GetFullPath(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsInsideStorage(full)) throw new UnauthorizedAccessException("Invalid certificate file path.");
            return full;
        }

        public bool IsInsideStorage(string fullPath)
        {
            string full = Path.GetFullPath(fullPath);
            string root = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
            return full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        public void TryDelete(string relativePath)
        {
            try
            {
                string full = GetFullPath(relativePath);
                if (File.Exists(full)) File.Delete(full);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not delete certificate file {Path}", relativePath);
            }
        }
    }
}
