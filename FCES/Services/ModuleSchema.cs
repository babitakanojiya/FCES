using Microsoft.Data.SqlClient;

namespace FCES.Services
{
    /// <summary>
    /// Tells whether the database changes from Database/Scripts/002_Certificate_Email_Module.sql have been applied.
    /// Until they are, the new certificate / email screens show a "database update required" message
    /// and the existing pages keep working exactly as before.
    /// </summary>
    public interface IModuleSchema
    {
        Task<bool> IsCertificateModuleReadyAsync();
    }

    public sealed class ModuleSchema : IModuleSchema
    {
        private readonly string _connectionString;
        private readonly ILogger<ModuleSchema> _logger;
        private volatile bool _ready;
        private DateTime _lastCheck = DateTime.MinValue;
        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);

        public ModuleSchema(IConfiguration configuration, ILogger<ModuleSchema> logger)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
            _logger = logger;
        }

        public async Task<bool> IsCertificateModuleReadyAsync()
        {
            if (_ready) return true;                                     // once ready, always ready
            if (DateTime.UtcNow - _lastCheck < RecheckInterval) return false;
            _lastCheck = DateTime.UtcNow;

            try
            {
                await using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await using var cmd = new SqlCommand(@"
SELECT CASE WHEN COL_LENGTH('dbo.Certificates', 'ValidTo') IS NOT NULL
             AND COL_LENGTH('dbo.Certificates', 'StudentEmail') IS NOT NULL
             AND COL_LENGTH('dbo.ContactDetails', 'Subject') IS NOT NULL
             AND OBJECT_ID('dbo.EmailLog', 'U') IS NOT NULL
            THEN 1 ELSE 0 END;", conn);
                _ready = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not check the certificate module database schema");
            }
            return _ready;
        }
    }
}
