using System.Data;
using System.Text;
using System.Text.RegularExpressions;
using FCES.Models.Admin;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace FCES.Repositories
{
    /// <summary>
    /// SQL pieces for the certificate status, shared by the dashboard and the certificate list.
    /// Status comes from the validity dates (ValidFrom / ValidTo). Older certificates without these dates
    /// use IssueDate + the configured validity years.
    /// Requires the variables @today (date) and @years (int).
    /// </summary>
    internal static class CertificateSql
    {
        public const string EffectiveFrom = "COALESCE(c.ValidFrom, c.IssueDate)";
        public const string EffectiveTo = "COALESCE(c.ValidTo, DATEADD(YEAR, @years, c.IssueDate))";

        public static readonly string Status = $@"CASE WHEN {EffectiveFrom} IS NULL THEN 'Inactive'
                 WHEN @today < {EffectiveFrom} THEN 'Pending'
                 WHEN @today > {EffectiveTo} THEN 'Expired'
                 ELSE 'Active' END";

        public static bool IsDuplicateKey(SqlException ex) => ex.Number == 2601 || ex.Number == 2627;
    }

    public class DuplicateCertificateNumberException : Exception
    {
        public DuplicateCertificateNumberException(string number)
            : base($"Certificate number '{number}' already exists.") { }
    }

    // ======================================================================
    // Certificates
    // ======================================================================

    public interface ICertificateRepository
    {
        Task<(List<CertificateRecord> Items, int Total)> ListAsync(ListQuery query);
        Task<CertificateRecord?> GetAsync(int id);
        Task<CertificateRecord?> GetByNumberAsync(string certificateNo);

        /// <summary>Saves the validity dates. Returns false when the certificate is already Active/Pending (no duplicate activation).</summary>
        Task<bool> ActivateAsync(int id, DateTime from, DateTime to, StudentOption? student, string activatedBy);

        Task<bool> NumberExistsAsync(string certificateNo);
        Task<string> SuggestNumberAsync(string prefix);
        Task<int> InsertAsync(NewCertificate certificate);

        Task<List<StudentOption>> GetStudentsAsync();
        Task<StudentOption?> GetStudentAsync(int userId);
        Task<List<string>> GetCourseNamesAsync();
    }

    public sealed class CertificateRepository : ICertificateRepository
    {
        private readonly string _connectionString;
        private readonly DashboardOptions _dashboard;

        private static readonly Dictionary<string, string> Sort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "Id", ["certno"] = "CertificateNo", ["name"] = "StudentName", ["email"] = "StudentEmail",
            ["course"] = "CourseName", ["certname"] = "CertificateName", ["issued"] = "IssueDate",
            ["expiry"] = "ExpiryDate", ["status"] = "CertStatus"
        };

        public CertificateRepository(IConfiguration configuration, IOptions<DashboardOptions> dashboard)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
            _dashboard = dashboard.Value;
        }

        private static readonly string SelectCertificates = $@"
SELECT c.Id, c.CertificateNo, c.UserId, c.Name AS StudentName,
       COALESCE(c.StudentEmail, u.Email) AS StudentEmail,
       COALESCE(c.StudentMobile, u.Mobile) AS StudentMobile,
       COALESCE(c.CourseName, NULLIF(LTRIM(RTRIM(CONCAT(c.Method, CASE WHEN c.Level IS NOT NULL THEN ' Level ' + c.Level END))), '')) AS CourseName,
       c.CertificateName, c.Description, c.IssueDate, c.ValidFrom, c.ValidTo,
       {CertificateSql.EffectiveTo} AS ExpiryDate,
       c.ActivatedOn, c.ActivatedBy, c.TemplateCode, c.PdfPath,
       {CertificateSql.Status} AS CertStatus,
       le.Status AS LastEmailStatus
FROM dbo.Certificates c
LEFT JOIN dbo.Users u ON u.Id = c.UserId
OUTER APPLY (SELECT TOP 1 e.Status FROM dbo.EmailLog e WHERE e.CertificateId = c.Id ORDER BY e.Id DESC) le";

        public async Task<(List<CertificateRecord> Items, int Total)> ListAsync(ListQuery query)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null)
                where.Append(" AND (CertificateNo LIKE @q OR StudentName LIKE @q OR StudentEmail LIKE @q OR CourseName LIKE @q OR CertificateName LIKE @q)");
            switch (query.Status)
            {
                case "active": where.Append(" AND CertStatus = 'Active'"); break;
                case "pending": where.Append(" AND CertStatus = 'Pending'"); break;
                case "inactive": where.Append(" AND CertStatus IN ('Inactive', 'Expired')"); break;
                case "renewal": where.Append(" AND CertStatus = 'Active' AND ExpiryDate <= DATEADD(DAY, @days, @today)"); break;
            }

            string column = Sort.TryGetValue(query.Sort ?? "", out var col) ? col : "IssueDate";
            string dir = query.Descending ? "DESC" : "ASC";

            string sql = $@"
DECLARE @today date = CAST(GETDATE() AS date);
WITH list AS ({SelectCertificates})
SELECT *, COUNT(*) OVER () AS TotalRows
FROM list
{where}
ORDER BY {column} {dir}, Id {dir}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            AddCommon(cmd);
            cmd.Parameters.Add("@q", SqlDbType.NVarChar, 210).Value = query.Q == null ? DBNull.Value : "%" + EscapeLike(query.Q) + "%";
            cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (query.Page - 1) * query.PageSize;
            cmd.Parameters.Add("@take", SqlDbType.Int).Value = query.PageSize;

            var items = new List<CertificateRecord>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(Read(r));
                total = r.GetInt32(r.GetOrdinal("TotalRows"));
            }

            if (items.Count == 0 && query.Page > 1)
            {
                query.Page = 1;
                return await ListAsync(query);
            }
            return (items, total);
        }

        public Task<CertificateRecord?> GetAsync(int id) => GetOneAsync("c.Id = @key", SqlDbType.Int, id);

        public Task<CertificateRecord?> GetByNumberAsync(string certificateNo) =>
            GetOneAsync("c.CertificateNo = @key", SqlDbType.VarChar, certificateNo);

        private async Task<CertificateRecord?> GetOneAsync(string condition, SqlDbType type, object key)
        {
            string sql = $"DECLARE @today date = CAST(GETDATE() AS date);\n{SelectCertificates}\nWHERE {condition};";
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            AddCommon(cmd);
            cmd.Parameters.Add("@key", type, type == SqlDbType.VarChar ? 50 : 0).Value = key;
            await using var r = await cmd.ExecuteReaderAsync();
            return await r.ReadAsync() ? Read(r) : null;
        }

        public async Task<bool> ActivateAsync(int id, DateTime from, DateTime to, StudentOption? student, string activatedBy)
        {
            // Single atomic UPDATE: the WHERE clause blocks a second activation of an Active / Pending certificate,
            // even if the form is submitted twice at the same time.
            const string sql = @"
DECLARE @today date = CAST(GETDATE() AS date);
UPDATE dbo.Certificates
SET ValidFrom = @from,
    ValidTo = @to,
    ActivatedOn = GETDATE(),
    ActivatedBy = @by,
    IssueDate = COALESCE(IssueDate, @from),
    UserId = COALESCE(@userId, UserId),
    Name = CASE WHEN @name IS NOT NULL AND (Name IS NULL OR LTRIM(Name) = '') THEN @name ELSE Name END,
    StudentEmail = COALESCE(@email, StudentEmail),
    StudentMobile = COALESCE(@mobile, StudentMobile)
WHERE Id = @id
  AND (ValidFrom IS NULL OR ValidTo < @today);";

            await using var conn = await OpenAsync();
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();
            try
            {
                await using var cmd = new SqlCommand(sql, conn, tx);
                cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
                cmd.Parameters.Add("@from", SqlDbType.Date).Value = from.Date;
                cmd.Parameters.Add("@to", SqlDbType.Date).Value = to.Date;
                cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = Trim(activatedBy, 200);
                cmd.Parameters.Add("@userId", SqlDbType.Int).Value = (object?)student?.Id ?? DBNull.Value;
                cmd.Parameters.Add("@name", SqlDbType.VarChar, 100).Value = (object?)Trim(student?.Name, 100) ?? DBNull.Value;
                cmd.Parameters.Add("@email", SqlDbType.NVarChar, 300).Value = (object?)student?.Email ?? DBNull.Value;
                cmd.Parameters.Add("@mobile", SqlDbType.NVarChar, 30).Value = (object?)Trim(student?.Mobile, 30) ?? DBNull.Value;
                int rows = await cmd.ExecuteNonQueryAsync();
                await tx.CommitAsync();
                return rows == 1;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<bool> NumberExistsAsync(string certificateNo)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.Certificates WHERE CertificateNo = @no;", conn);
            cmd.Parameters.Add("@no", SqlDbType.VarChar, 50).Value = certificateNo;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
        }

        public async Task<string> SuggestNumberAsync(string prefix)
        {
            string start = $"{prefix}-{DateTime.Now.Year}-";
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("SELECT CertificateNo FROM dbo.Certificates WHERE CertificateNo LIKE @p;", conn);
            cmd.Parameters.Add("@p", SqlDbType.VarChar, 60).Value = EscapeLike(start) + "%";
            int max = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var m = Regex.Match(r.GetString(0), @"(\d+)$");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int n) && n > max) max = n;
            }
            return $"{start}{max + 1:0000}";
        }

        public async Task<int> InsertAsync(NewCertificate c)
        {
            await using var conn = await OpenAsync();
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.Serializable);
            try
            {
                // Certificates.Id may or may not be an IDENTITY column in the existing database
                bool identity;
                await using (var check = new SqlCommand("SELECT ISNULL(COLUMNPROPERTY(OBJECT_ID('dbo.Certificates'), 'Id', 'IsIdentity'), 0);", conn, tx))
                    identity = Convert.ToInt32(await check.ExecuteScalarAsync()) == 1;

                string columns = "CertificateNo, Name, IssueDate, UserId, StudentEmail, StudentMobile, CourseName, CertificateName, Description, " +
                                 "ValidFrom, ValidTo, TemplateCode, PdfPath, CreatedDate, CreatedBy, ActivatedOn, ActivatedBy";
                string values = "@no, @name, @issue, @userId, @email, @mobile, @course, @certName, @desc, @from, @to, @template, @pdf, GETDATE(), @by, GETDATE(), @by";

                string sql = identity
                    ? $"INSERT INTO dbo.Certificates ({columns}) OUTPUT INSERTED.Id VALUES ({values});"
                    : $@"DECLARE @newId int = (SELECT ISNULL(MAX(Id), 0) + 1 FROM dbo.Certificates WITH (UPDLOCK, HOLDLOCK));
INSERT INTO dbo.Certificates (Id, {columns}) VALUES (@newId, {values});
SELECT @newId;";

                await using var cmd = new SqlCommand(sql, conn, tx);
                cmd.Parameters.Add("@no", SqlDbType.VarChar, 50).Value = c.CertificateNo;
                cmd.Parameters.Add("@name", SqlDbType.VarChar, 100).Value = Trim(c.StudentName, 100);
                cmd.Parameters.Add("@issue", SqlDbType.Date).Value = c.IssueDate.Date;
                cmd.Parameters.Add("@userId", SqlDbType.Int).Value = (object?)c.UserId ?? DBNull.Value;
                cmd.Parameters.Add("@email", SqlDbType.NVarChar, 300).Value = c.StudentEmail;
                cmd.Parameters.Add("@mobile", SqlDbType.NVarChar, 30).Value = (object?)c.StudentMobile ?? DBNull.Value;
                cmd.Parameters.Add("@course", SqlDbType.NVarChar, 200).Value = c.CourseName;
                cmd.Parameters.Add("@certName", SqlDbType.NVarChar, 200).Value = c.CertificateName;
                cmd.Parameters.Add("@desc", SqlDbType.NVarChar, 1000).Value = (object?)c.Description ?? DBNull.Value;
                cmd.Parameters.Add("@from", SqlDbType.Date).Value = c.ValidFrom.Date;
                cmd.Parameters.Add("@to", SqlDbType.Date).Value = c.ValidTo.Date;
                cmd.Parameters.Add("@template", SqlDbType.VarChar, 30).Value = c.TemplateCode;
                cmd.Parameters.Add("@pdf", SqlDbType.NVarChar, 400).Value = c.PdfPath;
                cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = Trim(c.CreatedBy, 200);

                int id = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                await tx.CommitAsync();
                return id;
            }
            catch (SqlException ex) when (CertificateSql.IsDuplicateKey(ex))
            {
                await tx.RollbackAsync();
                throw new DuplicateCertificateNumberException(c.CertificateNo);
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<List<StudentOption>> GetStudentsAsync()
        {
            await using var conn = await OpenAsync();
            bool hasStatus;
            await using (var check = new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.Users', 'IsActive') IS NULL THEN 0 ELSE 1 END;", conn))
                hasStatus = Convert.ToInt32(await check.ExecuteScalarAsync()) == 1;

            string sql = "SELECT Id, Name, Email, Mobile, Course FROM dbo.Users WHERE Role <> 'Admin'"
                         + (hasStatus ? " AND IsActive = 1" : "") + " ORDER BY Name;";
            await using var cmd = new SqlCommand(sql, conn);
            var list = new List<StudentOption>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(ReadStudent(r));
            return list;
        }

        public async Task<StudentOption?> GetStudentAsync(int userId)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("SELECT Id, Name, Email, Mobile, Course FROM dbo.Users WHERE Id = @id AND Role <> 'Admin';", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = userId;
            await using var r = await cmd.ExecuteReaderAsync();
            return await r.ReadAsync() ? ReadStudent(r) : null;
        }

        public async Task<List<string>> GetCourseNamesAsync()
        {
            const string sql = @"
SELECT Name FROM (
    SELECT DISTINCT LTRIM(RTRIM(ParentCourse)) AS Name FROM dbo.CourseMaster WHERE ISNULL(IsActive, 1) = 1
    UNION SELECT DISTINCT LTRIM(RTRIM(CourseName)) FROM dbo.Registration
    UNION SELECT DISTINCT LTRIM(RTRIM(Course)) FROM dbo.Users
    UNION SELECT DISTINCT LTRIM(RTRIM(CourseName)) FROM dbo.Certificates
) x
WHERE Name IS NOT NULL AND Name <> ''
ORDER BY Name;";
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            var list = new List<string>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(r.GetValue(0).ToString()!);
            return list;
        }

        // ---------------------------------------------------------------- helpers

        private void AddCommon(SqlCommand cmd)
        {
            cmd.Parameters.Add("@years", SqlDbType.Int).Value = _dashboard.CertificateValidityYears;
            cmd.Parameters.Add("@days", SqlDbType.Int).Value = _dashboard.RenewalWindowDays;
        }

        private static CertificateRecord Read(SqlDataReader r) => new()
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            CertificateNo = Str(r, "CertificateNo") ?? "",
            UserId = Int(r, "UserId"),
            StudentName = Str(r, "StudentName"),
            StudentEmail = Str(r, "StudentEmail"),
            StudentMobile = Str(r, "StudentMobile"),
            CourseName = Str(r, "CourseName"),
            CertificateName = Str(r, "CertificateName"),
            Description = Str(r, "Description"),
            IssueDate = Date(r, "IssueDate"),
            ValidFrom = Date(r, "ValidFrom"),
            ValidTo = Date(r, "ValidTo"),
            ExpiryDate = Date(r, "ExpiryDate"),
            ActivatedOn = Date(r, "ActivatedOn"),
            ActivatedBy = Str(r, "ActivatedBy"),
            TemplateCode = Str(r, "TemplateCode"),
            PdfPath = Str(r, "PdfPath"),
            Status = Str(r, "CertStatus") ?? CertificateStatus.Inactive,
            LastEmailStatus = Str(r, "LastEmailStatus")
        };

        private static StudentOption ReadStudent(SqlDataReader r) => new()
        {
            Id = r.GetInt32(0),
            Name = r.IsDBNull(1) ? "" : r.GetValue(1).ToString()!,
            Email = r.IsDBNull(2) ? "" : r.GetValue(2).ToString()!,
            Mobile = r.IsDBNull(3) ? "" : r.GetValue(3).ToString()!,
            Course = r.IsDBNull(4) ? null : r.GetValue(4).ToString()
        };

        internal static string? Str(SqlDataReader r, string name) { int i = r.GetOrdinal(name); return r.IsDBNull(i) ? null : r.GetValue(i).ToString(); }
        internal static int? Int(SqlDataReader r, string name) { int i = r.GetOrdinal(name); return r.IsDBNull(i) ? null : Convert.ToInt32(r.GetValue(i)); }
        internal static DateTime? Date(SqlDataReader r, string name) { int i = r.GetOrdinal(name); return r.IsDBNull(i) ? null : Convert.ToDateTime(r.GetValue(i)); }
        internal static string EscapeLike(string value) => value.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
        internal static string? Trim(string? value, int max) => value == null ? null : (value.Length > max ? value.Substring(0, max) : value);

        private async Task<SqlConnection> OpenAsync()
        {
            var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            return conn;
        }
    }

    // ======================================================================
    // Contacts
    // ======================================================================

    public class ContactListRow : ContactRecord
    {
        public int ReplyCount { get; set; }
        public DateTime? LastReplyDate { get; set; }
        public string ReplyStatus => ReplyCount > 0 ? "Replied" : "Pending";
    }

    public interface IContactRepository
    {
        Task<(List<ContactListRow> Items, int Total)> ListAsync(ListQuery query);
        Task<ContactRecord?> GetAsync(int id);
        Task MarkRepliedAsync(int id, string repliedBy);
    }

    public sealed class ContactRepository : IContactRepository
    {
        private readonly string _connectionString;

        private static readonly Dictionary<string, string> Sort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "c.Id", ["name"] = "c.FullName", ["email"] = "c.Email", ["mobile"] = "c.MobileNumber",
            ["subject"] = "c.Subject", ["created"] = "c.CreatedDate", ["reply"] = "ISNULL(rs.ReplyCount, 0)"
        };

        public ContactRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
        }

        public async Task<(List<ContactListRow> Items, int Total)> ListAsync(ListQuery query)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null)
                where.Append(" AND (c.FullName LIKE @q OR c.Email LIKE @q OR c.MobileNumber LIKE @q OR c.Subject LIKE @q OR c.Message LIKE @q)");
            if (query.Status == "replied") where.Append(" AND ISNULL(rs.ReplyCount, 0) > 0");
            else if (query.Status == "pending") where.Append(" AND ISNULL(rs.ReplyCount, 0) = 0");

            string column = Sort.TryGetValue(query.Sort ?? "", out var col) ? col : "c.CreatedDate";
            string dir = query.Descending ? "DESC" : "ASC";

            string sql = $@"
SELECT c.Id, c.FullName, c.Email, c.MobileNumber, c.Subject, c.Message, c.CreatedDate,
       ISNULL(rs.ReplyCount, 0) AS ReplyCount, rs.LastReplyDate,
       COUNT(*) OVER () AS TotalRows
FROM dbo.ContactDetails c
OUTER APPLY (SELECT COUNT(*) AS ReplyCount, MAX(e.SentDate) AS LastReplyDate
             FROM dbo.EmailLog e
             WHERE e.ContactId = c.Id AND e.EmailType = 'ContactReply' AND e.Status = 'Sent') rs
{where}
ORDER BY {column} {dir}, c.Id {dir}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@q", SqlDbType.NVarChar, 210).Value = query.Q == null ? DBNull.Value : "%" + CertificateRepository.EscapeLike(query.Q) + "%";
            cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (query.Page - 1) * query.PageSize;
            cmd.Parameters.Add("@take", SqlDbType.Int).Value = query.PageSize;

            var items = new List<ContactListRow>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(new ContactListRow
                {
                    Id = r.GetInt32(0),
                    FullName = CertificateRepository.Str(r, "FullName"),
                    Email = CertificateRepository.Str(r, "Email"),
                    MobileNumber = CertificateRepository.Str(r, "MobileNumber"),
                    Subject = CertificateRepository.Str(r, "Subject"),
                    Message = CertificateRepository.Str(r, "Message"),
                    CreatedDate = CertificateRepository.Date(r, "CreatedDate"),
                    ReplyCount = r.GetInt32(r.GetOrdinal("ReplyCount")),
                    LastReplyDate = CertificateRepository.Date(r, "LastReplyDate")
                });
                total = r.GetInt32(r.GetOrdinal("TotalRows"));
            }

            if (items.Count == 0 && query.Page > 1)
            {
                query.Page = 1;
                return await ListAsync(query);
            }
            return (items, total);
        }

        public async Task<ContactRecord?> GetAsync(int id)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(
                "SELECT Id, FullName, Email, MobileNumber, Subject, Message, CreatedDate FROM dbo.ContactDetails WHERE Id = @id;", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            return new ContactRecord
            {
                Id = r.GetInt32(0),
                FullName = CertificateRepository.Str(r, "FullName"),
                Email = CertificateRepository.Str(r, "Email"),
                MobileNumber = CertificateRepository.Str(r, "MobileNumber"),
                Subject = CertificateRepository.Str(r, "Subject"),
                Message = CertificateRepository.Str(r, "Message"),
                CreatedDate = CertificateRepository.Date(r, "CreatedDate")
            };
        }

        /// <summary>Uses the existing UpdateBy / Updatedatetime columns of ContactDetails.</summary>
        public async Task MarkRepliedAsync(int id, string repliedBy)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("UPDATE dbo.ContactDetails SET UpdateBy = @by, Updatedatetime = GETDATE() WHERE Id = @id;", conn);
            cmd.Parameters.Add("@by", SqlDbType.VarChar, 50).Value = CertificateRepository.Trim(repliedBy, 50) ?? "";
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
            await cmd.ExecuteNonQueryAsync();
        }

        private async Task<SqlConnection> OpenAsync()
        {
            var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            return conn;
        }
    }

    // ======================================================================
    // Email log
    // ======================================================================

    public interface IEmailLogRepository
    {
        Task<int> InsertAsync(OutgoingEmail email, string senderEmail);
        Task MarkSentAsync(int id);
        Task MarkFailedAsync(int id, string error);
        Task<EmailLogItem?> GetAsync(int id);
        Task<List<EmailLogItem>> GetForContactAsync(int contactId);
        Task<bool> HasSentAsync(int certificateId, string emailType);
        Task<DateTime?> LastSentAsync(int certificateId, string emailType);
        Task<(List<EmailLogItem> Items, int Total)> ListAsync(ListQuery query, string? emailType);
    }

    public sealed class EmailLogRepository : IEmailLogRepository
    {
        private readonly string _connectionString;
        private const string Columns = "Id, EmailType, UserId, CertificateId, ContactId, SenderEmail, RecipientEmail, Subject, Body, AttachmentName, Status, ErrorMessage, CreatedDate, SentDate, CreatedBy";

        private static readonly Dictionary<string, string> Sort = new(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = "Id", ["type"] = "EmailType", ["to"] = "RecipientEmail", ["subject"] = "Subject",
            ["status"] = "Status", ["created"] = "CreatedDate", ["sent"] = "SentDate"
        };

        public EmailLogRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");
        }

        public async Task<int> InsertAsync(OutgoingEmail e, string senderEmail)
        {
            const string sql = @"
INSERT INTO dbo.EmailLog (EmailType, UserId, CertificateId, ContactId, SenderEmail, RecipientEmail, Subject, Body, AttachmentName, Status, CreatedDate, CreatedBy)
OUTPUT INSERTED.Id
VALUES (@type, @userId, @certId, @contactId, @sender, @to, @subject, @body, @attachment, 'Pending', GETDATE(), @by);";
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@type", SqlDbType.VarChar, 40).Value = e.EmailType;
            cmd.Parameters.Add("@userId", SqlDbType.Int).Value = (object?)e.UserId ?? DBNull.Value;
            cmd.Parameters.Add("@certId", SqlDbType.Int).Value = (object?)e.CertificateId ?? DBNull.Value;
            cmd.Parameters.Add("@contactId", SqlDbType.Int).Value = (object?)e.ContactId ?? DBNull.Value;
            cmd.Parameters.Add("@sender", SqlDbType.NVarChar, 300).Value = (object?)NullIfEmpty(senderEmail) ?? DBNull.Value;
            cmd.Parameters.Add("@to", SqlDbType.NVarChar, 300).Value = CertificateRepository.Trim(e.RecipientEmail ?? "", 300);
            cmd.Parameters.Add("@subject", SqlDbType.NVarChar, 300).Value = CertificateRepository.Trim(e.Subject, 300);
            cmd.Parameters.Add("@body", SqlDbType.NVarChar, -1).Value = e.LogBody;
            cmd.Parameters.Add("@attachment", SqlDbType.NVarChar, 260).Value = (object?)e.AttachmentName ?? DBNull.Value;
            cmd.Parameters.Add("@by", SqlDbType.NVarChar, 200).Value = (object?)CertificateRepository.Trim(e.CreatedBy, 200) ?? DBNull.Value;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }

        public async Task MarkSentAsync(int id)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("UPDATE dbo.EmailLog SET Status = 'Sent', SentDate = GETDATE(), ErrorMessage = NULL WHERE Id = @id;", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task MarkFailedAsync(int id, string error)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand("UPDATE dbo.EmailLog SET Status = 'Failed', SentDate = NULL, ErrorMessage = @err WHERE Id = @id;", conn);
            cmd.Parameters.Add("@err", SqlDbType.NVarChar, 1000).Value = CertificateRepository.Trim(error, 1000);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<EmailLogItem?> GetAsync(int id)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand($"SELECT {Columns} FROM dbo.EmailLog WHERE Id = @id;", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = id;
            await using var r = await cmd.ExecuteReaderAsync();
            return await r.ReadAsync() ? Read(r) : null;
        }

        public async Task<List<EmailLogItem>> GetForContactAsync(int contactId)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand($"SELECT {Columns} FROM dbo.EmailLog WHERE ContactId = @id ORDER BY Id DESC;", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = contactId;
            var list = new List<EmailLogItem>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(Read(r));
            return list;
        }

        public async Task<bool> HasSentAsync(int certificateId, string emailType)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(
                "SELECT COUNT(*) FROM dbo.EmailLog WHERE CertificateId = @id AND EmailType = @type AND Status = 'Sent';", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = certificateId;
            cmd.Parameters.Add("@type", SqlDbType.VarChar, 40).Value = emailType;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
        }

        public async Task<DateTime?> LastSentAsync(int certificateId, string emailType)
        {
            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(
                "SELECT MAX(ISNULL(SentDate, CreatedDate)) FROM dbo.EmailLog WHERE CertificateId = @id AND EmailType = @type AND Status = 'Sent';", conn);
            cmd.Parameters.Add("@id", SqlDbType.Int).Value = certificateId;
            cmd.Parameters.Add("@type", SqlDbType.VarChar, 40).Value = emailType;
            var value = await cmd.ExecuteScalarAsync();
            return value == null || value == DBNull.Value ? null : (DateTime)value;
        }

        public async Task<(List<EmailLogItem> Items, int Total)> ListAsync(ListQuery query, string? emailType)
        {
            var where = new StringBuilder("WHERE 1 = 1");
            if (query.Q != null) where.Append(" AND (RecipientEmail LIKE @q OR Subject LIKE @q)");
            if (query.Status == "sent") where.Append(" AND Status = 'Sent'");
            else if (query.Status == "failed") where.Append(" AND Status = 'Failed'");
            else if (query.Status == "pending") where.Append(" AND Status = 'Pending'");
            if (emailType != null) where.Append(" AND EmailType = @type");

            string column = Sort.TryGetValue(query.Sort ?? "", out var col) ? col : "CreatedDate";
            string dir = query.Descending ? "DESC" : "ASC";

            string sql = $@"
SELECT {Columns}, COUNT(*) OVER () AS TotalRows
FROM dbo.EmailLog
{where}
ORDER BY {column} {dir}, Id {dir}
OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;";

            await using var conn = await OpenAsync();
            await using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@q", SqlDbType.NVarChar, 210).Value = query.Q == null ? DBNull.Value : "%" + CertificateRepository.EscapeLike(query.Q) + "%";
            cmd.Parameters.Add("@type", SqlDbType.VarChar, 40).Value = (object?)emailType ?? DBNull.Value;
            cmd.Parameters.Add("@skip", SqlDbType.Int).Value = (query.Page - 1) * query.PageSize;
            cmd.Parameters.Add("@take", SqlDbType.Int).Value = query.PageSize;

            var items = new List<EmailLogItem>();
            int total = 0;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                items.Add(Read(r));
                total = r.GetInt32(r.GetOrdinal("TotalRows"));
            }

            if (items.Count == 0 && query.Page > 1)
            {
                query.Page = 1;
                return await ListAsync(query, emailType);
            }
            return (items, total);
        }

        private static EmailLogItem Read(SqlDataReader r) => new()
        {
            Id = r.GetInt32(r.GetOrdinal("Id")),
            EmailType = CertificateRepository.Str(r, "EmailType") ?? "",
            UserId = CertificateRepository.Int(r, "UserId"),
            CertificateId = CertificateRepository.Int(r, "CertificateId"),
            ContactId = CertificateRepository.Int(r, "ContactId"),
            SenderEmail = CertificateRepository.Str(r, "SenderEmail"),
            RecipientEmail = CertificateRepository.Str(r, "RecipientEmail") ?? "",
            Subject = CertificateRepository.Str(r, "Subject") ?? "",
            Body = CertificateRepository.Str(r, "Body") ?? "",
            AttachmentName = CertificateRepository.Str(r, "AttachmentName"),
            Status = CertificateRepository.Str(r, "Status") ?? EmailStatus.Pending,
            ErrorMessage = CertificateRepository.Str(r, "ErrorMessage"),
            CreatedDate = CertificateRepository.Date(r, "CreatedDate") ?? DateTime.MinValue,
            SentDate = CertificateRepository.Date(r, "SentDate"),
            CreatedBy = CertificateRepository.Str(r, "CreatedBy")
        };

        private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

        private async Task<SqlConnection> OpenAsync()
        {
            var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            return conn;
        }
    }
}
