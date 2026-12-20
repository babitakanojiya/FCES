using System.Security.Cryptography;
using System.Text;

namespace FCES.Services
{
    /// <summary>
    /// Hashes and verifies user passwords.
    /// </summary>
    public interface IPasswordService
    {
        /// <summary>Creates a salted PBKDF2 hash for a new password.</summary>
        string Hash(string password);

        /// <summary>
        /// Checks a password against the stored value.
        /// Supports old plain-text values so existing users can still log in;
        /// <paramref name="needsUpgrade"/> is true when the stored value should be replaced with a new hash.
        /// </summary>
        bool Verify(string? storedValue, string password, out bool needsUpgrade);
    }

    /// <summary>
    /// PBKDF2 (HMAC-SHA256) password hashing using only built-in .NET APIs (no extra packages).
    /// Stored format: PBKDF2$SHA256$iterations$saltBase64$hashBase64  (about 90 characters).
    /// </summary>
    public sealed class PasswordService : IPasswordService
    {
        private const string Prefix = "PBKDF2";
        private const string Algorithm = "SHA256";
        private const int Iterations = 100_000;
        private const int SaltSize = 16;
        private const int KeySize = 32;

        public string Hash(string password)
        {
            ArgumentNullException.ThrowIfNull(password);

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

            return $"{Prefix}${Algorithm}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
        }

        public bool Verify(string? storedValue, string password, out bool needsUpgrade)
        {
            needsUpgrade = false;

            if (string.IsNullOrEmpty(storedValue) || password == null)
                return false;

            if (storedValue.StartsWith(Prefix + "$", StringComparison.Ordinal))
            {
                string[] parts = storedValue.Split('$');
                if (parts.Length != 5 || parts[1] != Algorithm || !int.TryParse(parts[2], out int iterations) || iterations <= 0)
                    return false;

                byte[] salt, expected;
                try
                {
                    salt = Convert.FromBase64String(parts[3]);
                    expected = Convert.FromBase64String(parts[4]);
                }
                catch (FormatException)
                {
                    return false;
                }

                byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
                bool ok = CryptographicOperations.FixedTimeEquals(actual, expected);

                // Re-hash later if the iteration count has been increased since this hash was created.
                needsUpgrade = ok && iterations < Iterations;
                return ok;
            }

            // Legacy plain-text password (stored before hashing was introduced).
            bool legacyOk = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(storedValue),
                Encoding.UTF8.GetBytes(password));

            needsUpgrade = legacyOk;
            return legacyOk;
        }
    }
}
