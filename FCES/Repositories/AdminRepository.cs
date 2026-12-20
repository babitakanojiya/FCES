using System.Data;
using System.Text;
using FCES.Models.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace FCES.Repositories
{
    /// <summary>
    /// Data access for the Admin Dashboard: card counts and the record lists.
    /// All queries are parameterised; sort columns come from fixed whitelists.
    /// Password values are never selected.
    /// </summary>
    public interface IAdminRepository
    {
        Task<AdminDashboardSummary> GetSummaryAsync();
        Task<bool> UsersHaveStatusColumnAsync();
        Task<(List<UserListItem> Items, int Total)> GetUsersAsync(ListQuery query, bool hasStatusColumn);
        Task<(List<CertificateListItem> Items, int Total)> GetCertificatesAsync(ListQuery query);
        Task<(List<ContactListItem> Items, int Total)> GetContactsAsync(ListQuery query);

        /// <summary>True when the user may log in. Always true until the IsActive column is added.</summary>
        Task<bool> IsUserActiveAsync(int userId);

        /// <summary>Activates / deactivates a user. Returns false if the IsActive column does not exist or the user was not found.</summary>
        Task<bool> SetUserActiveAsync(int userId, bool isActive);
    }

    public sealed class AdminRepository : IAdminRepository
    {
        private readonly string _connectionString;
        private readonly DashboardOptions _options;

        // Whitelisted sort columns (query-string value -> SQL column)
        private static readonly Dictionary<string, string> UserSort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "Id", ["name"] = "Name", ["email"] = "Email", ["mobile"] = "Mobile",
            ["course"] = "Course", ["role"] = "Role", ["created"] = "CreatedDate"
        };

        private static readonly Dictionary<string, string> CertificateSort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "Id", ["certno"] = "CertificateNo", ["name"] = "Name", ["company"] = "CompanyName",
            ["method"] = "Method", ["percentage"] = "Percentage", ["issued"] = "IssueDate", ["expiry"] = "IssueDate"
        };

        private static readonly Dictionary<string, string> ContactSort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "Id", ["name"] = "FullName", ["email"] = "Email", ["mobile"] = "MobileNumber", ["created"] = "CreatedDate"
        };

        public AdminRepository(IConfiguration configuration, IOptions<DashboardOptions> options)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
            _options = options.Value;
        }

        // ---------------------------------------------------------------- dashboard

        public async Task<AdminDashboardSummary> GetSummaryAsync()
        {
            await using var conn = await OpenAsync();
            bool hasStatus = await HasUserStatusColumnAsync(conn);
            bool hasValidity;
            await using (var check = new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.Certificates', 'ValidTo') IS NULL THEN 0 ELSE 1 END;", conn))
                hasValidity = Convert.ToInt32(await check.ExecuteScalarAsync()) == 1;

            string userCounts = hasStatus
                ? "(SELECT COUNT(*) FROM dbo.Users WHERE IsActive = 1) AS ActiveUsers, (SELECT COUNT(*) FROM dbo.Users WHERE IsActive = 0) AS InactiveUsers,"
                : "CAST(NULL AS int) AS ActiveUsers, CAST(NULL AS int) AS InactiveUsers,";

            // Certificate validity is derived from IssueDate (there is no expiry/status column):
            //   expiry = IssueDate + @years;  Active = expiry > today;  Renewal = Active and expiry <= today + @days;
            //   Inactive = expired or no IssueDate.  Conditions are written on IssueDate itself so an index can be used.
            string sql = hasValidity
                // Certificate module installed: status from ValidFrom / ValidTo (older rows fall back to IssueDate + years).
                // Active = valid today; Inactive = expired or never activated; Renewal = active and ending within @days.
                ? $@"
DECLARE @today date = CAST(GETDATE() AS date);
WITH s AS (SELECT {CertificateSql.Status} AS CertStatus, {CertificateSql.EffectiveTo} AS EffTo FROM dbo.Certificates c)
SELECT {userCounts}
       (SELECT COUNT(*) FROM s WHERE CertStatus = 'Active')                                            AS ActiveCertificates,
       (SELECT COUNT(*) FROM s WHERE CertStatus IN ('Expired', 'Inactive'))                            AS InactiveCertificates,
       (SELECT COUNT(*) FROM s WHERE CertStatus = 'Active' AND EffTo <= DATEADD(DAY, @days, @today))   AS RenewalCertificates,
       (SELECT COUNT(*) FROM dbo.ContactDetails)                                                       AS TotalContacts;"
                : CertificateDateVariables + $@"
SELECT {userCounts}
       (SELECT COUNT(*) FROM dbo.Certificates WHERE IssueDate > @activeFrom)                              AS ActiveCertificates,
       (SELECT COUNT(*) FROM dbo.Certificates WHERE IssueDate IS NULL OR IssueDate <= @activeFrom)        AS InactiveCertificates,
       (SELECT COUNT(*) FROM dbo.Certificates WHERE IssueDate > @activeFrom AND IssueDate <= @renewalTo) AS RenewalCertificates,
       (SELECT COUNT(*) FROM dbo.ContactDetails)                                                          AS TotalContacts;";

            await using var cmd = new SqlCommand(sql, conn);
            AddCertificateParameters(cmd);

            var summary = new AdminDashboardSummary
            {
                CertificateValidityYears = _options.CertificateValidityYears,
                RenewalWindowDays = _options.RenewalWindowDays
            };

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                summary.ActiveUsers = reader.IsDBNull(0) ? null : reader.GetInt32(0);
                summary.InactiveUsers = reader.IsDBNull(1) ? null : reader.GetInt32(1);
                summary.ActiveCertificates = reader.GetInt32(2);
                summary.InactiveCertificates = reader.GetInt32(3);
                summary.RenewalCertificates = reader.GetInt32(4);
                summary.TotalContacts = reader.GetInt32(5);
            }

            return summary;
        }

        public async Task<bool> UsersHaveStatusColumnAsync()
        {
            await using var conn = await OpenAsync();
            return await HasUserStatusColumnAsync(conn);
        }

        // ---------------------------------------------------------------- users

        public async Task<(List<UserListItem> Items, int Total)> GetUsersAsync(ListQuery query, bool hasStatusColumn)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null)
                where.Append(" AND (Name LIKE @q OR Email LIKE @q OR Mobile LIKE @q OR Course LIKE @q)");
            if (query.Role != null)
                where.Append(" AND Role = @role");
            if (hasStatusColumn && query.Status == "active")
                where.Append(" AND IsActive = 1");
            else if (hasStatusColumn && query.Status == "inactive")
                where.Append(" AND IsActive = 0");

            string statusColumn = hasStatusColumn ? "CAST(IsActive AS bit)" : "CAST(NULL AS bit)";
            string orderBy = BuildOrderBy(UserSort, query, "created");

            string sql = $@"
SELECT Id, Name, Email, Mobile, Course, Role, CreatedDate, {statusColumn} AS IsActive, COUNT(*) OVER () AS TotalRows
FROM dbo.Users
{where}
ORDER BY {orderBy}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            AddPaging(cmd, query);
            if (query.Role != null) cmd.Parameters.Add("@role", SqlDbType.NVarChar, 100).Value = query.Role;

            var items = new List<UserListItem>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(new UserListItem
                {
                    Id = r.GetInt32(0),
                    Name = GetString(r, 1) ?? "",
                    Email = GetString(r, 2) ?? "",
                    Mobile = GetString(r, 3) ?? "",
                    Course = GetString(r, 4),
                    Role = GetString(r, 5) ?? "",
                    CreatedDate = r.IsDBNull(6) ? null : r.GetDateTime(6),
                    IsActive = r.IsDBNull(7) ? null : r.GetBoolean(7)
                });
                total = r.GetInt32(8);
            }

            return (items, items.Count == 0 ? await CountAsync("dbo.Users", where.ToString(), cmd) : total);
        }

        public async Task<bool> IsUserActiveAsync(int userId)
        {
            await using var conn = await OpenAsync();
            if (!await HasUserStatusColumnAsync(conn)) return true;

            await using var cmd = new SqlCommand("SELECT IsActive FROM dbo.Users WHERE Id = @id;", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            object? value = await cmd.ExecuteScalarAsync();
            return value == null || value == DBNull.Value || Convert.ToBoolean(value);
        }

        public async Task<bool> SetUserActiveAsync(int userId, bool isActive)
        {
            await using var conn = await OpenAsync();
            if (!await HasUserStatusColumnAsync(conn)) return false;

            await using var cmd = new SqlCommand("UPDATE dbo.Users SET IsActive = @active WHERE Id = @id;", conn);
            cmd.Parameters.Add("@active", SqlDbType.Bit).Value = isActive;
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            return await cmd.ExecuteNonQueryAsync() == 1;
        }

        // ---------------------------------------------------------------- certificates

        public async Task<(List<CertificateListItem> Items, int Total)> GetCertificatesAsync(ListQuery query)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null)
                where.Append(" AND (CertificateNo LIKE @q OR Name LIKE @q OR CompanyName LIKE @q OR Method LIKE @q OR Level LIKE @q)");

            switch (query.Status)
            {
                case "active":
                    where.Append(" AND IssueDate > @activeFrom");
                    break;
                case "inactive":
                    where.Append(" AND (IssueDate IS NULL OR IssueDate <= @activeFrom)");
                    break;
                case "renewal":
                    where.Append(" AND IssueDate > @activeFrom AND IssueDate <= @renewalTo");
                    break;
            }

            string orderBy = BuildOrderBy(CertificateSort, query, "issued");

            string sql = CertificateDateVariables + $@"
SELECT Id, CertificateNo, Name, CompanyName, Method, Level, Percentage, IssueDate,
       DATEADD(YEAR, @years, IssueDate) AS ExpiryDate,
       CASE WHEN IssueDate IS NULL         THEN 'No Issue Date'
            WHEN IssueDate <= @activeFrom  THEN 'Expired'
            WHEN IssueDate <= @renewalTo   THEN 'Renewal Due'
            ELSE 'Active' END AS CertStatus,
       COUNT(*) OVER () AS TotalRows
FROM dbo.Certificates
{where}
ORDER BY {orderBy}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            AddCertificateParameters(cmd);
            AddPaging(cmd, query);

            var items = new List<CertificateListItem>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(new CertificateListItem
                {
                    Id = r.GetInt32(0),
                    CertificateNo = GetString(r, 1) ?? "",
                    Name = GetString(r, 2),
                    CompanyName = GetString(r, 3),
                    Method = GetString(r, 4),
                    Level = GetString(r, 5),
                    Percentage = r.IsDBNull(6) ? null : r.GetInt32(6),
                    IssueDate = r.IsDBNull(7) ? null : r.GetDateTime(7),
                    ExpiryDate = r.IsDBNull(8) ? null : r.GetDateTime(8),
                    Status = GetString(r, 9) ?? ""
                });
                total = r.GetInt32(10);
            }

            return (items, items.Count == 0 ? await CountAsync("dbo.Certificates", where.ToString(), cmd, CertificateDateVariables) : total);
        }

        // ---------------------------------------------------------------- contacts

        public async Task<(List<ContactListItem> Items, int Total)> GetContactsAsync(ListQuery query)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null)
                where.Append(" AND (FullName LIKE @q OR Email LIKE @q OR MobileNumber LIKE @q OR Message LIKE @q)");

            string orderBy = BuildOrderBy(ContactSort, query, "created");

            string sql = $@"
SELECT Id, FullName, Email, MobileNumber, Message, CreatedDate, COUNT(*) OVER () AS TotalRows
FROM dbo.ContactDetails
{where}
ORDER BY {orderBy}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            AddPaging(cmd, query);

            var items = new List<ContactListItem>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(new ContactListItem
                {
                    Id = r.GetInt32(0),
                    FullName = GetString(r, 1),
                    Email = GetString(r, 2),
                    MobileNumber = GetString(r, 3),
                    Message = GetString(r, 4),
                    CreatedDate = r.IsDBNull(5) ? null : r.GetDateTime(5)
                });
                total = r.GetInt32(6);
            }

            return (items, items.Count == 0 ? await CountAsync("dbo.ContactDetails", where.ToString(), cmd) : total);
        }

        // ---------------------------------------------------------------- helpers

        private const string CertificateDateVariables = @"
DECLARE @today date = CAST(GETDATE() AS date);
DECLARE @activeFrom date = DATEADD(YEAR, -@years, @today);                     -- issued after this date = still valid
DECLARE @renewalTo date = DATEADD(YEAR, -@years, DATEADD(DAY, @days, @today)); -- issued on/before this date = expires within the renewal window
";

        private void AddCertificateParameters(SqlCommand cmd)
        {
            cmd.Parameters.Add("@years", SqlDbType.Int).Value = _options.CertificateValidityYears;
            cmd.Parameters.Add("@days", SqlDbType.Int).Value = _options.RenewalWindowDays;
        }

        private static void AddPaging(SqlCommand cmd, ListQuery query)
        {
            cmd.Parameters.Add("@q", SqlDbType.NVarChar, 210).Value = query.Q == null ? DBNull.Value : "%" + EscapeLike(query.Q) + "%";
            cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (query.Page - 1) * query.PageSize;
            cmd.Parameters.Add("@take", SqlDbType.Int).Value = query.PageSize;
        }

        private static string BuildOrderBy(Dictionary<string, string> map, ListQuery query, string defaultKey)
        {
            string column = map.TryGetValue(query.Sort ?? defaultKey, out var c) ? c : map[defaultKey];
            string dir = query.Descending ? "DESC" : "ASC";
            return column == "Id" ? $"Id {dir}" : $"{column} {dir}, Id {dir}";
        }

        /// <summary>Total count when the requested page is empty (e.g. page number beyond the last page).</summary>
        private async Task<int> CountAsync(string table, string where, SqlCommand source, string prefix = "")
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand($"{prefix} SELECT COUNT(*) FROM {table} {where};", conn);
            foreach (SqlParameter p in source.Parameters)
                cmd.Parameters.Add(new SqlParameter(p.ParameterName, p.SqlDbType, p.Size) { Value = p.Value });
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }

        private static string EscapeLike(string value) =>
            value.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

        private static string? GetString(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i).ToString();

        private async Task<SqlConnection> OpenAsync()
        {
            var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            return conn;
        }

        private static async Task<bool> HasUserStatusColumnAsync(SqlConnection conn)
        {
            await using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.Users', 'IsActive') IS NULL THEN 0 ELSE 1 END;", conn);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }
    }
}
