namespace FCES.Models.Admin
{
    /// <summary>
    /// Settings for the Admin Dashboard (section "Dashboard" in appsettings.json).
    /// </summary>
    public class DashboardOptions
    {
        /// <summary>How many years a certificate is valid after its IssueDate.</summary>
        public int CertificateValidityYears { get; set; } = 5;

        /// <summary>A valid certificate is "due for renewal" when it expires within this many days.</summary>
        public int RenewalWindowDays { get; set; } = 90;
    }

    /// <summary>
    /// Counts shown on the six dashboard cards.
    /// User counts are null when the Users table has no IsActive column yet.
    /// </summary>
    public class AdminDashboardSummary
    {
        public int? ActiveUsers { get; set; }
        public int? InactiveUsers { get; set; }
        public int ActiveCertificates { get; set; }
        public int InactiveCertificates { get; set; }
        public int RenewalCertificates { get; set; }
        public int TotalContacts { get; set; }

        public bool UserStatusAvailable => ActiveUsers.HasValue && InactiveUsers.HasValue;

        public int CertificateValidityYears { get; set; }
        public int RenewalWindowDays { get; set; }
    }

    /// <summary>
    /// Search, sorting, filtering and paging options for the admin record lists (bound from the query string).
    /// </summary>
    public class ListQuery
    {
        public static readonly int[] AllowedPageSizes = { 10, 25, 50, 100 };

        public string? Q { get; set; }
        public string? Sort { get; set; }
        public string? Dir { get; set; }
        public string? Status { get; set; }
        public string? Role { get; set; }
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 10;

        public bool Descending => string.Equals(Dir, "desc", StringComparison.OrdinalIgnoreCase);

        /// <summary>Makes the values safe to use (page &gt;= 1, page size from the allowed list, trimmed search).</summary>
        public void Normalize(string defaultSort, string defaultDir, string defaultStatus, string[] allowedStatuses)
        {
            Q = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();
            if (Q != null && Q.Length > 100) Q = Q.Substring(0, 100);

            Sort = string.IsNullOrWhiteSpace(Sort) ? defaultSort : Sort.Trim().ToLowerInvariant();
            Dir = string.Equals(Dir, "asc", StringComparison.OrdinalIgnoreCase) || string.Equals(Dir, "desc", StringComparison.OrdinalIgnoreCase)
                ? Dir!.ToLowerInvariant()
                : defaultDir;

            Status = Status?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(Status) || !allowedStatuses.Contains(Status)) Status = defaultStatus;

            Role = Role?.Trim();
            if (!string.Equals(Role, "Admin", StringComparison.OrdinalIgnoreCase) && !string.Equals(Role, "User", StringComparison.OrdinalIgnoreCase))
                Role = null;

            if (Page < 1) Page = 1;
            if (!AllowedPageSizes.Contains(PageSize)) PageSize = 10;
        }
    }

    /// <summary>One page of records plus the information needed to draw the search bar, tabs, sorting and pager.</summary>
    public class AdminListViewModel
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string Icon { get; set; } = "fas fa-list";
        public string Action { get; set; } = "";
        public ListQuery Query { get; set; } = new ListQuery();
        public int TotalCount { get; set; }
        public int TotalPages => Query.PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(TotalCount / (double)Query.PageSize));
        public string? ErrorMessage { get; set; }

        /// <summary>Status tabs: (value, label).</summary>
        public List<(string Value, string Label)> StatusTabs { get; set; } = new();

        /// <summary>Extra filter values kept in tab, sort and page links (e.g. the email type).</summary>
        public Dictionary<string, string?> ExtraRouteValues { get; set; } = new();
    }

    public class AdminListViewModel<T> : AdminListViewModel
    {
        public List<T> Items { get; set; } = new();
    }

    public class UserListItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public string Mobile { get; set; } = "";
        public string? Course { get; set; }
        public string Role { get; set; } = "";
        public DateTime? CreatedDate { get; set; }

        /// <summary>Null when the Users table has no IsActive column.</summary>
        public bool? IsActive { get; set; }
    }

    public class CertificateListItem
    {
        public int Id { get; set; }
        public string CertificateNo { get; set; } = "";
        public string? Name { get; set; }
        public string? CompanyName { get; set; }
        public string? Method { get; set; }
        public string? Level { get; set; }
        public int? Percentage { get; set; }
        public DateTime? IssueDate { get; set; }
        public DateTime? ExpiryDate { get; set; }

        /// <summary>Active, Renewal Due, Expired or No Issue Date.</summary>
        public string Status { get; set; } = "";
    }

    public class ContactListItem
    {
        public int Id { get; set; }
        public string? FullName { get; set; }
        public string? Email { get; set; }
        public string? MobileNumber { get; set; }
        public string? Message { get; set; }
        public DateTime? CreatedDate { get; set; }
    }

    /// <summary>Extra list information for the users page.</summary>
    public class UserListViewModel : AdminListViewModel<UserListItem>
    {
        public bool HasStatusColumn { get; set; }
        public int CurrentUserId { get; set; }
    }
}
