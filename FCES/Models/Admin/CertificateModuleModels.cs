using System.ComponentModel.DataAnnotations;

namespace FCES.Models.Admin
{
    // ======================================================================
    // Settings (appsettings.json)
    // ======================================================================

    /// <summary>Company details used on certificates and in emails (section "Company").</summary>
    public class CompanyOptions
    {
        public string Name { get; set; } = "Fourm Consulting and Engineers Services";
        public string ShortName { get; set; } = "FCES";
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string Address { get; set; } = "";
        /// <summary>Public address of the website, e.g. https://www.fces.in (used in QR codes and email links). Empty = current request host.</summary>
        public string WebsiteUrl { get; set; } = "";
        /// <summary>Path relative to the project folder.</summary>
        public string LogoPath { get; set; } = "wwwroot/Image/logo.jpeg";
    }

    /// <summary>Certificate generation settings (section "Certificates").</summary>
    public class CertificateOptions
    {
        /// <summary>Folder (relative to the project folder) where generated PDFs are stored. Outside wwwroot so files are not public.</summary>
        public string StorageFolder { get; set; } = "App_Data/Certificates";
        public string SignatureImagePath { get; set; } = "wwwroot/Image/certificate/signnew.jfif";
        public string StampImagePath { get; set; } = "wwwroot/Image/certificate/stamp.png";
        public string SignatoryName { get; set; } = "";
        public string SignatoryDesignation { get; set; } = "Authorized Signatory";
        public string NumberPrefix { get; set; } = "FCES";
    }

    /// <summary>SMTP settings (section "Smtp"). The password is read from user-secrets or an environment variable, never from source code.</summary>
    public class SmtpOptions
    {
        public string Host { get; set; } = "";
        public int Port { get; set; } = 587;
        public bool EnableSsl { get; set; } = true;
        public string UserName { get; set; } = "";
        public string Password { get; set; } = "";
        public string FromEmail { get; set; } = "";
        public string FromName { get; set; } = "FCES";
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>Host and sender are set, and - when a user name is used - the password was supplied (user-secrets / environment variable).</summary>
        public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromEmail)
                                    && (string.IsNullOrWhiteSpace(UserName) || !string.IsNullOrWhiteSpace(Password));
    }

    /// <summary>Automatic notification emails (section "Notifications").</summary>
    public class NotificationOptions
    {
        /// <summary>Who receives new contact-form enquiries. Empty = the SMTP sender address.</summary>
        public string AdminEmail { get; set; } = "";
        public bool SendRegistrationConfirmation { get; set; } = true;
        public bool SendContactNotification { get; set; } = true;
        /// <summary>A renewal reminder is not sent again for the same certificate within this many days.</summary>
        public int RenewalReminderIntervalDays { get; set; } = 30;
    }

    // ======================================================================
    // Certificates
    // ======================================================================

    public static class CertificateStatus
    {
        public const string Active = "Active";
        public const string Pending = "Pending";
        public const string Expired = "Expired";
        public const string Inactive = "Inactive";
    }

    public static class CertificateTemplates
    {
        public const string Classic = "classic";
        public const string Modern = "modern";

        public static readonly (string Code, string Name, string Description)[] All =
        {
            (Classic, "Classic", "Cream background, navy frame with gold lines and centred layout."),
            (Modern, "Modern", "White background with a navy side band and brand-colour accents.")
        };

        public static bool IsValid(string? code) => code == Classic || code == Modern;
    }

    /// <summary>One certificate in the Certificate Management list / activation page.</summary>
    public class CertificateRecord
    {
        public int Id { get; set; }
        public string CertificateNo { get; set; } = "";
        public int? UserId { get; set; }
        public string? StudentName { get; set; }
        public string? StudentEmail { get; set; }
        public string? StudentMobile { get; set; }
        public string? CourseName { get; set; }
        public string? CertificateName { get; set; }
        public string? Description { get; set; }
        public DateTime? IssueDate { get; set; }
        public DateTime? ValidFrom { get; set; }
        public DateTime? ValidTo { get; set; }

        /// <summary>ValidTo, or IssueDate + validity years for older certificates.</summary>
        public DateTime? ExpiryDate { get; set; }
        public DateTime? ActivatedOn { get; set; }
        public string? ActivatedBy { get; set; }
        public string? TemplateCode { get; set; }
        public string? PdfPath { get; set; }
        public string Status { get; set; } = CertificateStatus.Inactive;

        /// <summary>Status of the last email sent for this certificate (Sent / Failed / null).</summary>
        public string? LastEmailStatus { get; set; }

        public bool HasPdf => !string.IsNullOrEmpty(PdfPath);

        /// <summary>Activation is allowed when the certificate was never activated with dates, or has expired (renewal).</summary>
        public bool CanActivate => ValidFrom == null || Status == CertificateStatus.Expired;

        /// <summary>A renewal reminder can be emailed when the certificate has expired or expires within the renewal window.</summary>
        public bool CanSendRenewal(int renewalWindowDays) =>
            ExpiryDate.HasValue && !string.IsNullOrWhiteSpace(StudentEmail) &&
            (Status == CertificateStatus.Expired ||
             (Status == CertificateStatus.Active && ExpiryDate.Value.Date <= DateTime.Today.AddDays(renewalWindowDays)));
    }

    public class ActivateCertificateInput
    {
        public int CertificateId { get; set; }

        [Required(ErrorMessage = "Select the certificate start date.")]
        [DataType(DataType.Date)]
        [Display(Name = "Start date")]
        public DateTime? StartDate { get; set; }

        [Required(ErrorMessage = "Select the certificate end date.")]
        [DataType(DataType.Date)]
        [Display(Name = "End date")]
        public DateTime? EndDate { get; set; }

        /// <summary>Student to link when the certificate has no registered student yet.</summary>
        public int? UserId { get; set; }

        public bool SendEmail { get; set; } = true;
    }

    public class ActivateCertificateViewModel
    {
        public CertificateRecord Certificate { get; set; } = new();
        public ActivateCertificateInput Input { get; set; } = new();
        public List<StudentOption> Students { get; set; } = new();
        public bool SmtpConfigured { get; set; }
    }

    public class StudentOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public string Mobile { get; set; } = "";
        public string? Course { get; set; }
    }

    /// <summary>Generate Certificate form.</summary>
    public class GenerateCertificateInput
    {
        [Display(Name = "Student")]
        public int? UserId { get; set; }

        [Required, StringLength(100), Display(Name = "Student name")]
        public string StudentName { get; set; } = "";

        [Required, EmailAddress, StringLength(300), Display(Name = "Student email")]
        public string StudentEmail { get; set; } = "";

        [StringLength(30), RegularExpression(@"^[0-9+\-\s]{7,30}$", ErrorMessage = "Enter a valid mobile number.")]
        [Display(Name = "Mobile number")]
        public string? StudentMobile { get; set; }

        [Required, StringLength(200), Display(Name = "Course name")]
        public string CourseName { get; set; } = "";

        [Required, StringLength(200), Display(Name = "Certificate name")]
        public string CertificateName { get; set; } = "Certificate of Completion";

        [Required, StringLength(50), RegularExpression(@"^[A-Za-z0-9\-/]+$", ErrorMessage = "Use letters, numbers, '-' or '/' only.")]
        [Display(Name = "Certificate number")]
        public string CertificateNo { get; set; } = "";

        [Required, DataType(DataType.Date), Display(Name = "Issue date")]
        public DateTime? IssueDate { get; set; }

        [Required, DataType(DataType.Date), Display(Name = "Valid from")]
        public DateTime? ValidFrom { get; set; }

        [Required, DataType(DataType.Date), Display(Name = "Valid to")]
        public DateTime? ValidTo { get; set; }

        [StringLength(1000), Display(Name = "Certificate description")]
        public string? Description { get; set; }

        [Required, Display(Name = "Certificate template")]
        public string TemplateCode { get; set; } = CertificateTemplates.Classic;

        public bool SendEmail { get; set; } = true;
    }

    public class GenerateCertificateViewModel
    {
        public GenerateCertificateInput Input { get; set; } = new();
        public List<StudentOption> Students { get; set; } = new();
        public List<string> Courses { get; set; } = new();
        public bool SmtpConfigured { get; set; }
    }

    /// <summary>Everything printed on a certificate PDF.</summary>
    public class CertificatePdfData
    {
        public string TemplateCode { get; set; } = CertificateTemplates.Classic;
        public string CompanyName { get; set; } = "";
        public string CompanyShortName { get; set; } = "";
        public string CertificateName { get; set; } = "";
        public string StudentName { get; set; } = "";
        public string CourseName { get; set; } = "";
        public string? Description { get; set; }
        public string CertificateNo { get; set; } = "";
        public DateTime IssueDate { get; set; }
        public DateTime ValidFrom { get; set; }
        public DateTime ValidTo { get; set; }
        public string VerificationUrl { get; set; } = "";
        public string SignatoryName { get; set; } = "";
        public string SignatoryDesignation { get; set; } = "";
        public bool IsPreview { get; set; }
    }

    /// <summary>Data needed to insert a generated certificate.</summary>
    public class NewCertificate
    {
        public string CertificateNo { get; set; } = "";
        public int? UserId { get; set; }
        public string StudentName { get; set; } = "";
        public string StudentEmail { get; set; } = "";
        public string? StudentMobile { get; set; }
        public string CourseName { get; set; } = "";
        public string CertificateName { get; set; } = "";
        public string? Description { get; set; }
        public DateTime IssueDate { get; set; }
        public DateTime ValidFrom { get; set; }
        public DateTime ValidTo { get; set; }
        public string TemplateCode { get; set; } = "";
        public string PdfPath { get; set; } = "";
        public string CreatedBy { get; set; } = "";
    }

    // ======================================================================
    // Contacts & emails
    // ======================================================================

    public static class EmailTypes
    {
        public const string CertificateActivation = "CertificateActivation";
        public const string CertificateGenerated = "CertificateGenerated";
        public const string ContactReply = "ContactReply";
        public const string RegistrationConfirmation = "RegistrationConfirmation";
        public const string ContactNotification = "ContactNotification";
        public const string CertificateRenewal = "CertificateRenewal";
    }

    public static class EmailStatus
    {
        public const string Pending = "Pending";
        public const string Sent = "Sent";
        public const string Failed = "Failed";
    }

    public class ContactRecord
    {
        public int Id { get; set; }
        public string? FullName { get; set; }
        public string? Email { get; set; }
        public string? MobileNumber { get; set; }
        public string? Subject { get; set; }
        public string? Message { get; set; }
        public DateTime? CreatedDate { get; set; }
    }

    public class ContactReplyInput
    {
        public int ContactId { get; set; }

        [Required, StringLength(300)]
        public string Subject { get; set; } = "";

        [Required(ErrorMessage = "Write the reply message.")]
        [StringLength(10000)]
        [Display(Name = "Message")]
        public string Body { get; set; } = "";
    }

    public class ContactReplyViewModel
    {
        public ContactRecord Contact { get; set; } = new();
        public ContactReplyInput Input { get; set; } = new();
        public List<EmailLogItem> History { get; set; } = new();
        public bool SmtpConfigured { get; set; }
    }

    public class EmailLogItem
    {
        public int Id { get; set; }
        public string EmailType { get; set; } = "";
        public int? UserId { get; set; }
        public int? CertificateId { get; set; }
        public int? ContactId { get; set; }
        public string? SenderEmail { get; set; }
        public string RecipientEmail { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Body { get; set; } = "";
        public string? AttachmentName { get; set; }
        public string Status { get; set; } = EmailStatus.Pending;
        public string? ErrorMessage { get; set; }
        public DateTime CreatedDate { get; set; }
        public DateTime? SentDate { get; set; }
        public string? CreatedBy { get; set; }
    }

    /// <summary>A message to be sent and logged.</summary>
    public class OutgoingEmail
    {
        public string EmailType { get; set; } = "";
        public int? UserId { get; set; }
        public int? CertificateId { get; set; }
        public int? ContactId { get; set; }
        public string RecipientEmail { get; set; } = "";
        public string? RecipientName { get; set; }
        public string Subject { get; set; } = "";
        /// <summary>Complete HTML email (header, content, footer).</summary>
        public string HtmlBody { get; set; } = "";
        /// <summary>The part stored in the log (the content written / generated, without the branding wrapper).</summary>
        public string LogBody { get; set; } = "";
        public string? AttachmentPath { get; set; }
        public string? AttachmentName { get; set; }
        public string CreatedBy { get; set; } = "";
    }

    public class EmailSendResult
    {
        public int LogId { get; set; }
        public bool Success { get; set; }
        public string? Error { get; set; }
    }

    public class CertificateListViewModel : AdminListViewModel<CertificateRecord>
    {
        public bool ModuleReady { get; set; }
    }

    public class ContactListViewModel : AdminListViewModel<FCES.Repositories.ContactListRow>
    {
        public bool ModuleReady { get; set; }
    }

    public class EmailLogListViewModel : AdminListViewModel<EmailLogItem>
    {
        public string? EmailType { get; set; }
        public bool ModuleReady { get; set; }
        public bool SmtpConfigured { get; set; }
    }
}
