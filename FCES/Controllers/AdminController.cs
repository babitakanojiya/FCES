using System.Security.Claims;
using FCES.Models.Admin;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FCES.Controllers
{
    /// <summary>
    /// Admin Dashboard. Every action requires a signed-in user with Role = Admin (checked on the server).
    /// Normal users who type an /Admin URL are sent to Account/AccessDenied.
    /// </summary>
    [Authorize(Roles = "Admin")]
    public class AdminController : Controller
    {
        private static readonly string[] UserStatuses = { "all", "active", "inactive" };
        private static readonly string[] CertificateStatuses = { "all", "active", "inactive", "renewal" };
        private static readonly string[] CertificateStatusesV2 = { "all", "active", "renewal", "pending", "inactive" };
        private static readonly string[] ContactStatuses = { "all", "pending", "replied" };
        private static readonly string[] AllStatuses = { "all" };

        private readonly IAdminRepository _repository;
        private readonly ICertificateRepository _certificates;
        private readonly IContactRepository _contacts;
        private readonly IModuleSchema _schema;
        private readonly ILogger<AdminController> _logger;

        public AdminController(IAdminRepository repository, ICertificateRepository certificates, IContactRepository contacts,
                               IModuleSchema schema, ILogger<AdminController> logger)
        {
            _repository = repository;
            _certificates = certificates;
            _contacts = contacts;
            _schema = schema;
            _logger = logger;
        }

        public IActionResult Index() => RedirectToAction(nameof(Dashboard));

        public async Task<IActionResult> Dashboard()
        {
            try
            {
                return View(await _repository.GetSummaryAsync());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load admin dashboard counts");
                ViewBag.Error = "Dashboard data could not be loaded. Please check the database connection and try again.";
                return View(new AdminDashboardSummary());
            }
        }

        public async Task<IActionResult> Users([FromQuery] ListQuery query)
        {
            query.Normalize("created", "desc", "all", UserStatuses);

            var model = new UserListViewModel
            {
                Action = nameof(Users),
                Query = query,
                Icon = "fas fa-users",
                CurrentUserId = CurrentUserId(),
                StatusTabs = new() { ("all", "All Users"), ("active", "Active"), ("inactive", "Inactive") }
            };
            (model.Title, model.Subtitle) = query.Status switch
            {
                "active" => ("Active Users", "Users who can log in to the application."),
                "inactive" => ("Inactive Users", "Users who have been deactivated and cannot log in."),
                _ => ("All Users", "Every registered account.")
            };

            try
            {
                model.HasStatusColumn = await _repository.UsersHaveStatusColumnAsync();
                (model.Items, model.TotalCount) = await _repository.GetUsersAsync(query, model.HasStatusColumn);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load users list");
                model.ErrorMessage = "Users could not be loaded. Please check the database connection and try again.";
            }

            return View(model);
        }

        /// <summary>Certificate Management: all certificates with status, search, filters and actions.</summary>
        public async Task<IActionResult> Certificates([FromQuery] ListQuery query)
        {
            bool ready = await _schema.IsCertificateModuleReadyAsync();
            query.Normalize("issued", "desc", "all", ready ? CertificateStatusesV2 : CertificateStatuses);

            var model = new CertificateListViewModel
            {
                Action = nameof(Certificates),
                Query = query,
                Icon = "fas fa-certificate",
                ModuleReady = ready,
                StatusTabs = ready
                    ? new() { ("all", "All"), ("active", "Active"), ("renewal", "Renewal Due"), ("pending", "Pending"), ("inactive", "Inactive / Expired") }
                    : new() { ("all", "All"), ("active", "Active"), ("renewal", "Renewal Due"), ("inactive", "Inactive") }
            };
            (model.Title, model.Subtitle) = query.Status switch
            {
                "active" => ("Active Certificates", "Certificates that are valid today."),
                "inactive" => ("Inactive Certificates", "Expired certificates and certificates that were never activated."),
                "renewal" => ("Renewal Certificates", "Valid certificates that expire soon and need renewal."),
                "pending" => ("Pending Certificates", "Activated certificates whose start date is in the future."),
                _ => ("Certificate Management", "All student certificates with their validity and status.")
            };

            try
            {
                if (ready)
                {
                    (model.Items, model.TotalCount) = await _certificates.ListAsync(query);
                }
                else
                {
                    // Database script 002 not run yet: show the certificates with the original columns
                    var (items, total) = await _repository.GetCertificatesAsync(query);
                    model.TotalCount = total;
                    model.Items = items.Select(c => new CertificateRecord
                    {
                        Id = c.Id,
                        CertificateNo = c.CertificateNo,
                        StudentName = c.Name,
                        CourseName = string.Join(" Level ", new[] { c.Method, c.Level }.Where(s => !string.IsNullOrWhiteSpace(s))),
                        IssueDate = c.IssueDate,
                        ExpiryDate = c.ExpiryDate,
                        Status = c.Status == "Renewal Due" ? CertificateStatus.Active : c.Status == "No Issue Date" ? CertificateStatus.Inactive : c.Status
                    }).ToList();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load certificates list");
                model.ErrorMessage = "Certificates could not be loaded. Please check the database connection and try again.";
            }

            return View(model);
        }

        /// <summary>Contact Management: enquiries with reply status and Reply action.</summary>
        public async Task<IActionResult> Contacts([FromQuery] ListQuery query)
        {
            bool ready = await _schema.IsCertificateModuleReadyAsync();
            query.Normalize("created", "desc", "all", ready ? ContactStatuses : AllStatuses);

            var model = new ContactListViewModel
            {
                Action = nameof(Contacts),
                Query = query,
                Icon = "fas fa-address-book",
                Title = "Contact Management",
                Subtitle = "Enquiries submitted through the Contact page.",
                ModuleReady = ready,
                StatusTabs = ready ? new() { ("all", "All"), ("pending", "Awaiting Reply"), ("replied", "Replied") } : new()
            };

            try
            {
                if (ready)
                {
                    (model.Items, model.TotalCount) = await _contacts.ListAsync(query);
                }
                else
                {
                    var (items, total) = await _repository.GetContactsAsync(query);
                    model.TotalCount = total;
                    model.Items = items.Select(c => new ContactListRow
                    {
                        Id = c.Id, FullName = c.FullName, Email = c.Email, MobileNumber = c.MobileNumber,
                        Message = c.Message, CreatedDate = c.CreatedDate
                    }).ToList();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load contacts list");
                model.ErrorMessage = "Contacts could not be loaded. Please check the database connection and try again.";
            }

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetUserStatus(int id, bool active, string? returnUrl)
        {
            if (id == CurrentUserId() && !active)
            {
                TempData["AdminError"] = "You cannot deactivate your own account.";
            }
            else
            {
                try
                {
                    bool updated = await _repository.SetUserActiveAsync(id, active);
                    if (updated)
                        TempData["AdminSuccess"] = active ? "User activated." : "User deactivated. They can no longer log in.";
                    else
                        TempData["AdminError"] = "The user status could not be changed (user not found, or the IsActive column has not been added yet).";
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to change status of user {UserId}", id);
                    TempData["AdminError"] = "The user status could not be changed. Please try again.";
                }
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            return RedirectToAction(nameof(Users));
        }

        private int CurrentUserId() =>
            int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out int id) ? id : 0;
    }
}
