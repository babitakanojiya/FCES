using System.Security.Claims;
using FCES.Models.Admin;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FCES.Controllers
{
    /// <summary>
    /// Certificate activation (Workflow A), certificate generation (Workflow C) and secure PDF download.
    /// Admin only. URLs: /Admin/Certificate/{action}/{id?}
    /// </summary>
    [Authorize(Roles = "Admin")]
    [Route("Admin/Certificate/[action]/{id?}")]
    public class AdminCertificateController : Controller
    {
        private readonly ICertificateRepository _certificates;
        private readonly IEmailLogRepository _emailLog;
        private readonly IEmailNotificationService _email;
        private readonly IEmailSender _sender;
        private readonly IEmailTemplateService _templates;
        private readonly ICertificatePdfGenerator _pdf;
        private readonly ICertificateFileStore _files;
        private readonly IModuleSchema _schema;
        private readonly CompanyOptions _company;
        private readonly CertificateOptions _options;
        private readonly ILogger<AdminCertificateController> _logger;
        private readonly IAppEmailNotifications _notifications;
        private readonly DashboardOptions _dashboard;

        public AdminCertificateController(ICertificateRepository certificates, IEmailLogRepository emailLog,
            IEmailNotificationService email, IEmailSender sender, IEmailTemplateService templates,
            ICertificatePdfGenerator pdf, ICertificateFileStore files, IModuleSchema schema,
            IOptions<CompanyOptions> company, IOptions<CertificateOptions> options, ILogger<AdminCertificateController> logger,
            IAppEmailNotifications notifications, IOptions<DashboardOptions> dashboard)
        {
            _notifications = notifications;
            _dashboard = dashboard.Value;
            _certificates = certificates;
            _emailLog = emailLog;
            _email = email;
            _sender = sender;
            _templates = templates;
            _pdf = pdf;
            _files = files;
            _schema = schema;
            _company = company.Value;
            _options = options.Value;
            _logger = logger;
        }

        // =====================================================================
        // WORKFLOW A - activate a certificate with validity dates
        // =====================================================================

        [HttpGet]
        public async Task<IActionResult> Activate(int id)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("SetupRequired");

            var cert = await _certificates.GetAsync(id);
            if (cert == null) return NotFound();

            var model = new ActivateCertificateViewModel
            {
                Certificate = cert,
                SmtpConfigured = _sender.IsConfigured,
                Input = new ActivateCertificateInput
                {
                    CertificateId = id,
                    StartDate = DateTime.Today,
                    EndDate = DateTime.Today.AddYears(5).AddDays(-1),
                    UserId = cert.UserId
                }
            };
            if (cert.UserId == null) model.Students = await _certificates.GetStudentsAsync();
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Activate(int id, ActivateCertificateInput input)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("SetupRequired");

            var cert = await _certificates.GetAsync(id);
            if (cert == null) return NotFound();

            if (!cert.CanActivate)
                ModelState.AddModelError("", $"This certificate is already {cert.Status.ToLower()} ({cert.ValidFrom:dd MMM yyyy} to {cert.ValidTo:dd MMM yyyy}). It can be activated again after it expires.");

            if (input.StartDate.HasValue && input.EndDate.HasValue && input.EndDate.Value.Date < input.StartDate.Value.Date)
                ModelState.AddModelError(nameof(input.EndDate), "The end date must be the same as or later than the start date.");
            if (input.EndDate.HasValue && input.EndDate.Value.Date < DateTime.Today)
                ModelState.AddModelError(nameof(input.EndDate), "The end date cannot be in the past.");
            if (input.StartDate.HasValue && input.StartDate.Value.Year < 2000)
                ModelState.AddModelError(nameof(input.StartDate), "Enter a valid start date.");

            // student: the certificate's own student, or the one selected now
            StudentOption? student = null;
            if (cert.UserId == null && input.UserId.HasValue)
            {
                student = await _certificates.GetStudentAsync(input.UserId.Value);
                if (student == null) ModelState.AddModelError(nameof(input.UserId), "Select a valid student.");
            }
            string? recipient = student?.Email ?? cert.StudentEmail;
            if (!EmailNotificationService.IsValidEmail(recipient))
                ModelState.AddModelError(nameof(input.UserId), "This certificate has no valid student email. Select the student it belongs to.");

            if (!ModelState.IsValid)
            {
                var model = new ActivateCertificateViewModel { Certificate = cert, Input = input, SmtpConfigured = _sender.IsConfigured };
                if (cert.UserId == null) model.Students = await _certificates.GetStudentsAsync();
                return View(model);
            }

            bool activated;
            try
            {
                activated = await _certificates.ActivateAsync(id, input.StartDate!.Value, input.EndDate!.Value, student, AdminName());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Activation of certificate {Id} failed", id);
                TempData["AdminError"] = "The certificate could not be activated. Please try again.";
                return RedirectToAction(nameof(Activate), new { id });
            }

            if (!activated)
            {
                TempData["AdminError"] = "This certificate was already activated (possibly from another window). No changes were made.";
                return RedirectToAction("Certificates", "Admin", new { q = cert.CertificateNo });
            }

            _logger.LogInformation("Certificate {No} activated by {Admin} for {From:d} - {To:d}", cert.CertificateNo, AdminName(), input.StartDate, input.EndDate);

            // activation email (certificate stays activated even if the email fails)
            cert = (await _certificates.GetAsync(id))!;
            string message = $"Certificate {cert.CertificateNo} activated ({input.StartDate:dd MMM yyyy} to {input.EndDate:dd MMM yyyy}).";
            if (input.SendEmail)
            {
                var result = await SendActivationEmailAsync(cert);
                if (result.Success) TempData["AdminSuccess"] = message + $" Activation email sent to {cert.StudentEmail}.";
                else TempData["AdminError"] = message + $" The activation email could not be sent: {result.Error} You can resend it from Email History.";
            }
            else
            {
                TempData["AdminSuccess"] = message;
            }

            return RedirectToAction("Certificates", "Admin", new { q = cert.CertificateNo });
        }

        private Task<EmailSendResult> SendActivationEmailAsync(CertificateRecord cert)
        {
            string subject = $"Your Certificate Is Now Active - {cert.CourseName ?? cert.CertificateName ?? cert.CertificateNo}";
            string content = _templates.RenderContent("CertificateActivation", new Dictionary<string, string?>
            {
                ["StudentName"] = cert.StudentName ?? "Student",
                ["CourseName"] = cert.CourseName ?? "-",
                ["CertificateName"] = cert.CertificateName ?? "Certificate",
                ["CertificateNo"] = cert.CertificateNo,
                ["StartDate"] = cert.ValidFrom?.ToString("dd MMM yyyy"),
                ["EndDate"] = cert.ValidTo?.ToString("dd MMM yyyy"),
                ["VerificationUrl"] = VerificationUrl(cert.CertificateNo)
            });
            return _email.SendAndLogAsync(new OutgoingEmail
            {
                EmailType = EmailTypes.CertificateActivation,
                UserId = cert.UserId,
                CertificateId = cert.Id,
                RecipientEmail = cert.StudentEmail ?? "",
                RecipientName = cert.StudentName,
                Subject = subject,
                LogBody = content,
                HtmlBody = _templates.WrapInLayout(subject, content),
                CreatedBy = AdminName()
            });
        }

        // =====================================================================
        // WORKFLOW C - generate a certificate PDF and email it
        // =====================================================================

        [HttpGet]
        public async Task<IActionResult> Generate(int? userId)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("SetupRequired");

            var model = await BuildGenerateModelAsync(new GenerateCertificateInput
            {
                CertificateNo = await _certificates.SuggestNumberAsync(_options.NumberPrefix),
                IssueDate = DateTime.Today,
                ValidFrom = DateTime.Today,
                ValidTo = DateTime.Today.AddYears(5).AddDays(-1)
            });

            if (userId.HasValue)
            {
                var s = model.Students.FirstOrDefault(x => x.Id == userId.Value);
                if (s != null)
                {
                    model.Input.UserId = s.Id;
                    model.Input.StudentName = s.Name;
                    model.Input.StudentEmail = s.Email;
                    model.Input.StudentMobile = s.Mobile;
                    model.Input.CourseName = s.Course ?? "";
                }
            }
            return View(model);
        }

        /// <summary>Student details for the form (no password or other sensitive data).</summary>
        [HttpGet]
        public async Task<IActionResult> Student(int id)
        {
            var s = await _certificates.GetStudentAsync(id);
            if (s == null) return NotFound();
            return Json(new { s.Id, s.Name, s.Email, s.Mobile, s.Course });
        }

        /// <summary>Returns the certificate as an unsaved PDF marked "PREVIEW" (nothing is stored or emailed).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Preview([Bind(Prefix = "Input")] GenerateCertificateInput input)
        {
            ValidateGenerateInput(input, checkUniqueNumber: false);
            if (!ModelState.IsValid)
            {
                var errors = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
                return Content("The preview could not be created: " + errors, "text/plain");
            }

            byte[] pdf = _pdf.Generate(ToPdfData(input, preview: true));
            Response.Headers["Content-Disposition"] = $"inline; filename=\"Preview-{SafeFileName(input.CertificateNo)}.pdf\"";
            return File(pdf, "application/pdf");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Generate([Bind(Prefix = "Input")] GenerateCertificateInput input)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("SetupRequired");

            // use the registered student's record when a student was selected
            if (input.UserId.HasValue)
            {
                var student = await _certificates.GetStudentAsync(input.UserId.Value);
                if (student == null) ModelState.AddModelError("Input.UserId", "The selected student was not found.");
                else if (string.IsNullOrWhiteSpace(input.StudentEmail)) input.StudentEmail = student.Email;
            }

            ValidateGenerateInput(input, checkUniqueNumber: false);
            if (ModelState.IsValid && await _certificates.NumberExistsAsync(input.CertificateNo.Trim()))
            {
                // A second click on "Generate" for the same certificate: show the existing one, do not create or email again
                var existing = await _certificates.GetByNumberAsync(input.CertificateNo.Trim());
                if (existing != null && string.Equals(existing.StudentEmail, input.StudentEmail.Trim(), StringComparison.OrdinalIgnoreCase)
                    && existing.ActivatedOn.HasValue && existing.ActivatedOn.Value > DateTime.Now.AddMinutes(-10))
                {
                    TempData["AdminSuccess"] = $"Certificate {existing.CertificateNo} was already generated. No duplicate was created and no extra email was sent.";
                    return RedirectToAction("Certificates", "Admin", new { q = existing.CertificateNo });
                }
                ModelState.AddModelError("Input.CertificateNo", "This certificate number already exists. Use a different number.");
            }

            if (!ModelState.IsValid)
                return View(await BuildGenerateModelAsync(input));

            var data = ToPdfData(input, preview: false);

            // 1. create and store the PDF
            string relativePath;
            try
            {
                byte[] pdf = _pdf.Generate(data);
                relativePath = _files.Save(data.CertificateNo, pdf);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDF generation failed for {No}", data.CertificateNo);
                ModelState.AddModelError("", "The certificate PDF could not be created. Please try again.");
                return View(await BuildGenerateModelAsync(input));
            }

            // 2. save the certificate record (the stored file is removed again if this fails)
            int certificateId;
            try
            {
                certificateId = await _certificates.InsertAsync(new NewCertificate
                {
                    CertificateNo = data.CertificateNo,
                    UserId = input.UserId,
                    StudentName = data.StudentName,
                    StudentEmail = input.StudentEmail.Trim(),
                    StudentMobile = string.IsNullOrWhiteSpace(input.StudentMobile) ? null : input.StudentMobile.Trim(),
                    CourseName = data.CourseName,
                    CertificateName = data.CertificateName,
                    Description = data.Description,
                    IssueDate = data.IssueDate,
                    ValidFrom = data.ValidFrom,
                    ValidTo = data.ValidTo,
                    TemplateCode = data.TemplateCode,
                    PdfPath = relativePath,
                    CreatedBy = AdminName()
                });
            }
            catch (DuplicateCertificateNumberException)
            {
                _files.TryDelete(relativePath);
                ModelState.AddModelError("Input.CertificateNo", "This certificate number already exists. Use a different number.");
                return View(await BuildGenerateModelAsync(input));
            }
            catch (Exception ex)
            {
                _files.TryDelete(relativePath);
                _logger.LogError(ex, "Saving certificate {No} failed", data.CertificateNo);
                ModelState.AddModelError("", "The certificate could not be saved in the database. Nothing was emailed. Please try again.");
                return View(await BuildGenerateModelAsync(input));
            }

            _logger.LogInformation("Certificate {No} generated by {Admin} (id {Id}, file {File})", data.CertificateNo, AdminName(), certificateId, relativePath);

            // 3. email the PDF (only once per certificate)
            string message = $"Certificate {data.CertificateNo} generated for {data.StudentName}.";
            if (input.SendEmail)
            {
                if (await _emailLog.HasSentAsync(certificateId, EmailTypes.CertificateGenerated))
                {
                    TempData["AdminSuccess"] = message + " The certificate email had already been sent.";
                }
                else
                {
                    var cert = (await _certificates.GetAsync(certificateId))!;
                    var result = await SendGeneratedEmailAsync(cert);
                    if (result.Success) TempData["AdminSuccess"] = message + $" The PDF was emailed to {cert.StudentEmail}.";
                    else TempData["AdminError"] = message + $" The email could not be sent: {result.Error} The certificate is saved; you can resend the email from Email History.";
                }
            }
            else
            {
                TempData["AdminSuccess"] = message;
            }

            return RedirectToAction("Certificates", "Admin", new { q = data.CertificateNo });
        }

        private Task<EmailSendResult> SendGeneratedEmailAsync(CertificateRecord cert)
        {
            string subject = $"Certificate Generated Successfully - {cert.CourseName}";
            string content = _templates.RenderContent("CertificateGenerated", new Dictionary<string, string?>
            {
                ["StudentName"] = cert.StudentName,
                ["CourseName"] = cert.CourseName,
                ["CertificateName"] = cert.CertificateName,
                ["CertificateNo"] = cert.CertificateNo,
                ["IssueDate"] = cert.IssueDate?.ToString("dd MMM yyyy"),
                ["ValidFrom"] = cert.ValidFrom?.ToString("dd MMM yyyy"),
                ["ValidTo"] = cert.ValidTo?.ToString("dd MMM yyyy"),
                ["VerificationUrl"] = VerificationUrl(cert.CertificateNo)
            });

            string? path = cert.PdfPath == null ? null : _files.GetFullPath(cert.PdfPath);
            return _email.SendAndLogAsync(new OutgoingEmail
            {
                EmailType = EmailTypes.CertificateGenerated,
                UserId = cert.UserId,
                CertificateId = cert.Id,
                RecipientEmail = cert.StudentEmail ?? "",
                RecipientName = cert.StudentName,
                Subject = subject,
                LogBody = content,
                HtmlBody = _templates.WrapInLayout(subject, content),
                AttachmentPath = path ?? "",
                AttachmentName = $"Certificate-{SafeFileName(cert.CertificateNo)}.pdf",
                CreatedBy = AdminName()
            });
        }

        // =====================================================================
        // Secure PDF download (admin only; files are stored outside wwwroot)
        // =====================================================================

        [HttpGet]
        public async Task<IActionResult> Download(int id, bool attachment = false)
        {
            var cert = await _certificates.GetAsync(id);
            if (cert == null || string.IsNullOrEmpty(cert.PdfPath)) return NotFound();

            string full;
            try { full = _files.GetFullPath(cert.PdfPath); }
            catch (UnauthorizedAccessException) { return NotFound(); }
            if (!System.IO.File.Exists(full)) return NotFound();

            string name = $"Certificate-{SafeFileName(cert.CertificateNo)}.pdf";
            if (attachment) return PhysicalFile(full, "application/pdf", name);
            Response.Headers["Content-Disposition"] = $"inline; filename=\"{name}\"";
            return PhysicalFile(full, "application/pdf");
        }

        // =====================================================================
        // helpers
        // =====================================================================

        private void ValidateGenerateInput(GenerateCertificateInput input, bool checkUniqueNumber)
        {
            if (input.ValidFrom.HasValue && input.ValidTo.HasValue && input.ValidTo.Value.Date < input.ValidFrom.Value.Date)
                ModelState.AddModelError("Input.ValidTo", "'Valid to' must be the same as or later than 'Valid from'.");
            if (input.ValidTo.HasValue && input.ValidTo.Value.Date < DateTime.Today)
                ModelState.AddModelError("Input.ValidTo", "'Valid to' cannot be in the past.");
            if (input.IssueDate.HasValue && input.IssueDate.Value.Date > DateTime.Today.AddYears(1))
                ModelState.AddModelError("Input.IssueDate", "Enter a valid issue date.");
            if (!string.IsNullOrWhiteSpace(input.StudentEmail) && !EmailNotificationService.IsValidEmail(input.StudentEmail.Trim()))
                ModelState.AddModelError("Input.StudentEmail", "Enter a valid email address.");
            if (!CertificateTemplates.IsValid(input.TemplateCode))
                ModelState.AddModelError("Input.TemplateCode", "Select a certificate template.");
        }

        private CertificatePdfData ToPdfData(GenerateCertificateInput input, bool preview) => new()
        {
            TemplateCode = input.TemplateCode,
            CompanyName = _company.Name,
            CompanyShortName = _company.ShortName,
            CertificateName = input.CertificateName.Trim(),
            StudentName = input.StudentName.Trim(),
            CourseName = input.CourseName.Trim(),
            Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            CertificateNo = input.CertificateNo.Trim(),
            IssueDate = input.IssueDate!.Value.Date,
            ValidFrom = input.ValidFrom!.Value.Date,
            ValidTo = input.ValidTo!.Value.Date,
            VerificationUrl = VerificationUrl(input.CertificateNo.Trim()),
            SignatoryName = _options.SignatoryName,
            SignatoryDesignation = _options.SignatoryDesignation,
            IsPreview = preview
        };

        private async Task<GenerateCertificateViewModel> BuildGenerateModelAsync(GenerateCertificateInput input) => new()
        {
            Input = input,
            Students = await _certificates.GetStudentsAsync(),
            Courses = await _certificates.GetCourseNamesAsync(),
            SmtpConfigured = _sender.IsConfigured
        };

        // =====================================================================
        // Renewal reminder email (expired, or expiring within the renewal window)
        // =====================================================================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendRenewal(int id, string? returnUrl)
        {
            if (!await _schema.IsCertificateModuleReadyAsync()) return View("SetupRequired");

            var cert = await _certificates.GetAsync(id);
            if (cert == null) return NotFound();

            if (!cert.CanSendRenewal(_dashboard.RenewalWindowDays))
            {
                TempData["AdminError"] = $"Certificate {cert.CertificateNo} is not due for renewal (or the student has no email address), so no reminder was sent.";
            }
            else
            {
                var result = await _notifications.SendRenewalReminderAsync(cert, VerificationUrl(cert.CertificateNo), AdminName());
                if (result.Success)
                    TempData["AdminSuccess"] = $"Renewal reminder for certificate {cert.CertificateNo} was emailed to {cert.StudentEmail}.";
                else if (result.LogId > 0)
                    TempData["AdminError"] = $"The renewal reminder could not be sent: {result.Error} You can resend it from Email History.";
                else
                    TempData["AdminError"] = result.Error ?? "The renewal reminder could not be sent.";
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
            return RedirectToAction("Certificates", "Admin", new { status = "renewal" });
        }

        private string VerificationUrl(string certificateNo)
        {
            string baseUrl = !string.IsNullOrWhiteSpace(_company.WebsiteUrl)
                ? _company.WebsiteUrl.TrimEnd('/')
                : $"{Request.Scheme}://{Request.Host}";
            return $"{baseUrl}/Certificate_Verification?certificateNo={Uri.EscapeDataString(certificateNo)}";
        }

        private string AdminName() => User.Identity?.Name ?? User.FindFirstValue(ClaimTypes.Email) ?? "Admin";

        private static string SafeFileName(string s) => string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '_'));
    }
}
