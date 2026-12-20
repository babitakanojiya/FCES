using Microsoft.AspNetCore.Mvc;
using FCES.Models;
using FCES.Services;
using Microsoft.Data.SqlClient;

namespace FCES.Controllers
{
    public class ContactController : Controller
    {
        private readonly IConfiguration _config;
        private readonly IModuleSchema _schema;
        private readonly IAppEmailNotifications _notifications;
        private readonly ILogger<ContactController> _logger;

        public ContactController(IConfiguration config, IModuleSchema schema, IAppEmailNotifications notifications,
                                 ILogger<ContactController> logger)
        {
            _config = config;
            _schema = schema;
            _notifications = notifications;
            _logger = logger;
        }

        // GET
        public IActionResult Index()
        {
            return View();
        }

        // POST
        [HttpPost]
        public async Task<IActionResult> Index(ContactModel model)
        {
            if (ModelState.IsValid)
            {
                string connStr = _config.GetConnectionString("DefaultConnection")!;

                // Subject is saved once the certificate/email database update (script 002) has added the column
                bool hasSubject = await _schema.IsCertificateModuleReadyAsync();
                int? contactId;

                using (SqlConnection conn = new SqlConnection(connStr))
                {
                    string query = hasSubject
                        ? @"INSERT INTO ContactDetails 
                                    (FullName, MobileNumber, Email, Subject, Message, CreatedDate) 
                                    VALUES (@FullName, @Mobile, @Email, @Subject, @Message, GETDATE());
                            SELECT CAST(SCOPE_IDENTITY() AS INT);"
                        : @"INSERT INTO ContactDetails 
                                    (FullName, MobileNumber, Email, Message, CreatedDate) 
                                    VALUES (@FullName, @Mobile, @Email, @Message, GETDATE());
                            SELECT CAST(SCOPE_IDENTITY() AS INT);";

                    using SqlCommand cmd = new SqlCommand(query, conn);

                    cmd.Parameters.AddWithValue("@FullName", model.FullName);
                    cmd.Parameters.AddWithValue("@Mobile", model.MobileNumber);
                    cmd.Parameters.AddWithValue("@Email", model.Email);
                    if (hasSubject)
                        cmd.Parameters.AddWithValue("@Subject", string.IsNullOrWhiteSpace(model.Subject) ? DBNull.Value : model.Subject.Trim());
                    cmd.Parameters.AddWithValue("@Message", model.Message ?? "");

                    await conn.OpenAsync();
                    var newId = await cmd.ExecuteScalarAsync();
                    contactId = newId == null || newId == DBNull.Value ? null : Convert.ToInt32(newId);
                }

                // Notify the admin about the new enquiry (logged in Email History; a failure does not affect the visitor)
                var mail = await _notifications.SendContactNotificationAsync(contactId, model);
                if (mail != null && !mail.Success)
                    _logger.LogWarning("Contact notification email failed (EmailLog {LogId})", mail.LogId);

                TempData["Success"] = "Thank you! Our team will contact you soon.";

                return RedirectToAction("Index");
            }

            return View(model);
        }
    }
}
