using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MedLinkPortal.Services
{
    /// <summary>
    /// RFC 6238 TOTP implementation — no external packages needed.
    /// Works with Google Authenticator, Authy, Microsoft Authenticator.
    /// </summary>
    public class TotpService
    {
        private const int CodeLength = 6;
        private const int WindowSeconds = 30;
        private const int AllowedWindowSteps = 1; // ±30 seconds tolerance

        // ── Key Generation ────────────────────────────────────────────────────

        /// <summary>Generates a cryptographically random 20-byte Base32 secret.</summary>
        public string GenerateSecret()
        {
            var bytes = RandomNumberGenerator.GetBytes(20);
            return Base32Encode(bytes);
        }

        // ── OTP Verification ──────────────────────────────────────────────────

        /// <summary>
        /// Verifies a 6-digit TOTP code against the secret.
        /// Allows ±1 time step (30 sec) for clock drift.
        /// </summary>
        public bool Verify(string secret, string code)
        {
            if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(code))
                return false;

            if (!long.TryParse(code, out _) || code.Length != CodeLength)
                return false;

            var keyBytes = Base32Decode(secret);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var step = now / WindowSeconds;

            for (int i = -AllowedWindowSteps; i <= AllowedWindowSteps; i++)
            {
                var candidate = GenerateOtp(keyBytes, step + i);
                if (candidate == code) return true;
            }

            return false;
        }

        /// <summary>Returns the current TOTP code (for testing only).</summary>
        public string GetCurrentCode(string secret)
        {
            var keyBytes = Base32Decode(secret);
            var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / WindowSeconds;
            return GenerateOtp(keyBytes, step);
        }

        // ── QR Code URI ───────────────────────────────────────────────────────

        /// <summary>
        /// Returns a otpauth:// URI for QR code generation.
        /// Scan this with Google Authenticator.
        /// </summary>
        public string GetOtpAuthUri(string secret, string email, string issuer = "MedLink")
        {
            var encodedEmail  = Uri.EscapeDataString(email);
            var encodedIssuer = Uri.EscapeDataString(issuer);
            return $"otpauth://totp/{encodedIssuer}:{encodedEmail}?secret={secret}&issuer={encodedIssuer}&algorithm=SHA1&digits=6&period=30";
        }

        // ── Recovery Codes ────────────────────────────────────────────────────

        /// <summary>Generates 8 random recovery codes (plain text, store hashed).</summary>
        public List<string> GenerateRecoveryCodes(int count = 8)
        {
            var codes = new List<string>();
            for (int i = 0; i < count; i++)
            {
                var bytes = RandomNumberGenerator.GetBytes(5);
                var hex = Convert.ToHexString(bytes).ToLowerInvariant();
                codes.Add($"{hex[..5]}-{hex[5..]}");
            }
            return codes;
        }

        /// <summary>Hashes recovery codes for storage.</summary>
        public string HashAndSerializeRecoveryCodes(List<string> codes)
        {
            var hashed = codes.Select(c => HashCode(c)).ToList();
            return JsonSerializer.Serialize(hashed);
        }

        /// <summary>Verifies a plain-text recovery code against stored hashes. Returns true and removes used code.</summary>
        public (bool Valid, string? UpdatedJson) VerifyAndConsumeRecoveryCode(string? storedJson, string inputCode)
        {
            if (string.IsNullOrEmpty(storedJson)) return (false, null);

            var hashes = JsonSerializer.Deserialize<List<string>>(storedJson) ?? new();
            var inputHash = HashCode(inputCode.Trim().ToLowerInvariant());

            var match = hashes.FirstOrDefault(h => TimingSafeEqual(h, inputHash));
            if (match == null) return (false, null);

            hashes.Remove(match);
            return (true, JsonSerializer.Serialize(hashes));
        }

        // ── Private Helpers ───────────────────────────────────────────────────

        private static string GenerateOtp(byte[] key, long step)
        {
            var stepBytes = BitConverter.GetBytes(step);
            if (BitConverter.IsLittleEndian) Array.Reverse(stepBytes);

            using var hmac = new HMACSHA1(key);
            var hash = hmac.ComputeHash(stepBytes);

            int offset = hash[^1] & 0x0F;
            int code = ((hash[offset] & 0x7F) << 24) |
                       ((hash[offset + 1] & 0xFF) << 16) |
                       ((hash[offset + 2] & 0xFF) << 8)  |
                        (hash[offset + 3] & 0xFF);

            return (code % (int)Math.Pow(10, CodeLength)).ToString($"D{CodeLength}");
        }

        private static string HashCode(string code)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(code.ToLowerInvariant()));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private static bool TimingSafeEqual(string a, string b)
        {
            if (a.Length != b.Length) return false;
            var ab = Encoding.UTF8.GetBytes(a);
            var bb = Encoding.UTF8.GetBytes(b);
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ab, bb);
        }

        // ── Base32 (RFC 4648) ─────────────────────────────────────────────────

        private static readonly string Base32Chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        private static string Base32Encode(byte[] bytes)
        {
            var sb = new StringBuilder();
            int buffer = 0, bitsLeft = 0;
            foreach (var b in bytes)
            {
                buffer = (buffer << 8) | b;
                bitsLeft += 8;
                while (bitsLeft >= 5)
                {
                    sb.Append(Base32Chars[(buffer >> (bitsLeft - 5)) & 31]);
                    bitsLeft -= 5;
                }
            }
            if (bitsLeft > 0) sb.Append(Base32Chars[(buffer << (5 - bitsLeft)) & 31]);
            return sb.ToString();
        }

        private static byte[] Base32Decode(string base32)
        {
            base32 = base32.TrimEnd('=').ToUpperInvariant();
            var result = new List<byte>();
            int buffer = 0, bitsLeft = 0;
            foreach (var c in base32)
            {
                int idx = Base32Chars.IndexOf(c);
                if (idx < 0) continue;
                buffer = (buffer << 5) | idx;
                bitsLeft += 5;
                if (bitsLeft >= 8)
                {
                    result.Add((byte)(buffer >> (bitsLeft - 8)));
                    bitsLeft -= 8;
                }
            }
            return result.ToArray();
        }
    }
}
