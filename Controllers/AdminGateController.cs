using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Models;

namespace MedLinkPortal.Controllers
{
    /// <summary>
    /// Multi-layer admin protection:
    ///
    /// Layer 1 — Secret tokenized URL
    ///   GET /sysgate/{key}  →  verify key with timing-safe HMAC comparison
    ///   Any other path including /Admin → 404
    ///
    /// Layer 2 — Passcode login
    ///   POST /sysgate/{key}/auth  →  verify passcode, return HMAC-SHA256 session token
    ///   Session token lives only in browser memory (not localStorage)
    ///
    /// Layer 3 — Link rotation (from admin dashboard)
    ///   POST /sysgate/rotate  →  requires valid session token, generates new 32-byte key
    /// </summary>
    [ApiController]
    public class AdminGateController : ControllerBase
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguration _config;
        private readonly ILogger<AdminGateController> _logger;

        // Session tokens expire after this duration
        private static readonly TimeSpan SessionDuration = TimeSpan.FromHours(8);

        public AdminGateController(ApplicationDbContext db, IConfiguration config, ILogger<AdminGateController> logger)
        {
            _db = db;
            _config = config;
            _logger = logger;
        }

        // ── Layer 1: Verify Secret URL ────────────────────────────────────────

        /// <summary>
        /// GET /sysgate/{key}
        /// Returns 200 + {valid:true} if key matches, otherwise 404.
        /// Timing-safe comparison to prevent timing attacks.
        /// </summary>
        [HttpGet("sysgate/{key}")]
        public async Task<IActionResult> VerifyGate(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length != 64)
                return NotFound();

            var stored = await GetOrCreateActiveKey();

            // Timing-safe comparison using CryptographicOperations.FixedTimeEquals
            var storedBytes = Encoding.UTF8.GetBytes(stored.Key.ToLowerInvariant());
            var inputBytes  = Encoding.UTF8.GetBytes(key.ToLowerInvariant());

            bool match = storedBytes.Length == inputBytes.Length &&
                         CryptographicOperations.FixedTimeEquals(storedBytes, inputBytes);

            if (!match)
            {
                _logger.LogWarning("[AdminGate] Invalid key attempt from {IP}", HttpContext.Connection.RemoteIpAddress);
                return NotFound();
            }

            return Ok(new { valid = true });
        }

        // ── Layer 2: Passcode Authentication ─────────────────────────────────

        /// <summary>
        /// POST /sysgate/{key}/auth
        /// Body: { "passcode": "..." }
        /// Returns HMAC-SHA256 signed session token (memory-only, not set as cookie).
        /// </summary>
        [HttpPost("sysgate/{key}/auth")]
        public async Task<IActionResult> Authenticate(string key, [FromBody] PasscodeRequest req)
        {
            // Re-verify key first
            var stored = await GetOrCreateActiveKey();
            if (!TimingSafeEqual(stored.Key, key))
                return NotFound();

            if (string.IsNullOrWhiteSpace(req?.Passcode))
                return BadRequest(new { success = false, message = "Passcode required." });

            // Get admin passcode hash from env var or config
            var expectedHash = Environment.GetEnvironmentVariable("ADMIN_PASSCODE_HASH")
                            ?? _config["AdminGate:PasscodeHash"]
                            ?? string.Empty;

            if (string.IsNullOrEmpty(expectedHash))
            {
                _logger.LogError("[AdminGate] ADMIN_PASSCODE_HASH is not configured.");
                return StatusCode(503, new { success = false, message = "Admin authentication not configured." });
            }

            // Verify passcode using PBKDF2 (scrypt not built-in; PBKDF2 is the .NET standard equivalent)
            bool valid = VerifyPasscode(req.Passcode, expectedHash);
            if (!valid)
            {
                _logger.LogWarning("[AdminGate] Failed passcode attempt from {IP}", HttpContext.Connection.RemoteIpAddress);
                return Unauthorized(new { success = false, message = "Invalid passcode." });
            }

            // Generate HMAC-SHA256 signed session token
            var token = GenerateSessionToken();
            _logger.LogInformation("[AdminGate] Admin authenticated from {IP}", HttpContext.Connection.RemoteIpAddress);

            return Ok(new { success = true, token, expiresInSeconds = (int)SessionDuration.TotalSeconds });
        }

        // ── Layer 3: Session Token Verification (used by admin API routes) ────

        /// <summary>
        /// POST /sysgate/verify-token
        /// Body: { "token": "..." }
        /// Used by admin CRUD routes to verify session token server-side.
        /// </summary>
        [HttpPost("sysgate/verify-token")]
        public IActionResult VerifyToken([FromBody] TokenRequest req)
        {
            if (string.IsNullOrWhiteSpace(req?.Token))
                return Unauthorized(new { valid = false });

            bool valid = ValidateSessionToken(req.Token);
            if (!valid) return Unauthorized(new { valid = false });

            return Ok(new { valid = true });
        }

        // ── Link Rotation ────────────────────────────────────────────────────

        /// <summary>
        /// POST /sysgate/rotate
        /// Header: X-Admin-Token: {session_token}
        /// Generates a new 32-byte key, invalidating the old URL immediately.
        /// Returns the new secret URL path segment.
        /// </summary>
        [HttpPost("sysgate/rotate")]
        public async Task<IActionResult> RotateLink()
        {
            // Require valid session token
            if (!Request.Headers.TryGetValue("X-Admin-Token", out var tokenHeader))
                return Unauthorized(new { success = false, message = "Session token required." });

            if (!ValidateSessionToken(tokenHeader.ToString()))
                return Unauthorized(new { success = false, message = "Invalid or expired session token." });

            var stored = await GetOrCreateActiveKey();
            var newKey = GenerateRouteKey();

            stored.Key = newKey;
            stored.LastRotatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            _logger.LogInformation("[AdminGate] Link rotated from {IP}", HttpContext.Connection.RemoteIpAddress);

            return Ok(new { success = true, newKey });
        }

        /// <summary>
        /// GET /sysgate/current-key
        /// Header: X-Admin-Token: {session_token}
        /// Returns the current secret key (for copy-to-clipboard in dashboard).
        /// </summary>
        [HttpGet("sysgate/current-key")]
        public async Task<IActionResult> GetCurrentKey()
        {
            if (!Request.Headers.TryGetValue("X-Admin-Token", out var tokenHeader))
                return Unauthorized(new { success = false });

            if (!ValidateSessionToken(tokenHeader.ToString()))
                return Unauthorized(new { success = false });

            var stored = await GetOrCreateActiveKey();
            return Ok(new { success = true, key = stored.Key, rotatedAt = stored.LastRotatedAt });
        }

        // ── Utility: Hash passcode (call once to generate ADMIN_PASSCODE_HASH) ─

        /// <summary>
        /// GET /sysgate/setup/hash?passcode=YourPasscodeHere
        /// ONLY available when ADMIN_GATE_SETUP=true env var is set.
        /// Use once to generate your passcode hash, then remove the env var.
        /// </summary>
        [HttpGet("sysgate/setup/hash")]
        public IActionResult GenerateHash([FromQuery] string passcode)
        {
            var setupEnabled = Environment.GetEnvironmentVariable("ADMIN_GATE_SETUP");
            if (!string.Equals(setupEnabled, "true", StringComparison.OrdinalIgnoreCase))
                return NotFound();

            if (string.IsNullOrWhiteSpace(passcode))
                return BadRequest("passcode query param required.");

            var hash = HashPasscode(passcode);
            return Ok(new
            {
                passcode,
                hash,
                instruction = "Set ADMIN_PASSCODE_HASH=" + hash + " in Railway env vars, then remove ADMIN_GATE_SETUP."
            });
        }

        // ── Private Helpers ───────────────────────────────────────────────────

        private async Task<AdminRouteKey> GetOrCreateActiveKey()
        {
            var existing = await _db.AdminRouteKeys.FirstOrDefaultAsync(k => k.Id == 1);
            if (existing != null) return existing;

            // Auto-generate on first boot
            var newRecord = new AdminRouteKey
            {
                Id = 1,
                Key = GenerateRouteKey(),
                CreatedAt = DateTime.UtcNow
            };
            _db.AdminRouteKeys.Add(newRecord);
            await _db.SaveChangesAsync();
            _logger.LogInformation("[AdminGate] Auto-generated initial route key.");
            return newRecord;
        }

        private static string GenerateRouteKey()
        {
            var bytes = RandomNumberGenerator.GetBytes(32);
            return Convert.ToHexString(bytes).ToLowerInvariant(); // 64-char hex
        }

        private static bool TimingSafeEqual(string a, string b)
        {
            if (a.Length != b.Length) return false;
            var aBytes = Encoding.UTF8.GetBytes(a.ToLowerInvariant());
            var bBytes = Encoding.UTF8.GetBytes(b.ToLowerInvariant());
            return CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
        }

        // ── Passcode Hashing (PBKDF2 with 310,000 iterations — OWASP recommendation) ──

        private static string HashPasscode(string passcode)
        {
            var salt = RandomNumberGenerator.GetBytes(32);
            var hash = Rfc2898DeriveBytes.Pbkdf2(
                passcode,
                salt,
                310_000,
                HashAlgorithmName.SHA256,
                32);

            // Store as: iterations:salt_hex:hash_hex
            return $"310000:{Convert.ToHexString(salt)}:{Convert.ToHexString(hash)}";
        }

        private static bool VerifyPasscode(string passcode, string storedHash)
        {
            try
            {
                var parts = storedHash.Split(':');
                if (parts.Length != 3) return false;

                var iterations = int.Parse(parts[0]);
                var salt = Convert.FromHexString(parts[1]);
                var expectedHash = Convert.FromHexString(parts[2]);

                var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                    passcode,
                    salt,
                    iterations,
                    HashAlgorithmName.SHA256,
                    32);

                return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
            }
            catch
            {
                return false;
            }
        }

        // ── HMAC-SHA256 Session Token ──────────────────────────────────────────

        private string GenerateSessionToken()
        {
            var hmacSecret = GetHmacSecret();
            var payload = $"admin:{DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds()}:{Guid.NewGuid()}";
            var payloadBytes = Encoding.UTF8.GetBytes(payload);
            var keyBytes = Encoding.UTF8.GetBytes(hmacSecret);

            using var hmac = new HMACSHA256(keyBytes);
            var sig = hmac.ComputeHash(payloadBytes);

            // token = base64(payload).base64(sig)
            return Convert.ToBase64String(payloadBytes) + "." + Convert.ToBase64String(sig);
        }

        private bool ValidateSessionToken(string token)
        {
            try
            {
                var parts = token.Split('.');
                if (parts.Length != 2) return false;

                var payloadBytes = Convert.FromBase64String(parts[0]);
                var sigBytes     = Convert.FromBase64String(parts[1]);

                var hmacSecret = GetHmacSecret();
                var keyBytes   = Encoding.UTF8.GetBytes(hmacSecret);

                using var hmac = new HMACSHA256(keyBytes);
                var expectedSig = hmac.ComputeHash(payloadBytes);

                if (!CryptographicOperations.FixedTimeEquals(expectedSig, sigBytes))
                    return false;

                // Check expiry
                var payload = Encoding.UTF8.GetString(payloadBytes);
                var fields = payload.Split(':');
                if (fields.Length < 3) return false;

                var expiryUnix = long.Parse(fields[1]);
                return DateTimeOffset.UtcNow.ToUnixTimeSeconds() < expiryUnix;
            }
            catch
            {
                return false;
            }
        }

        private string GetHmacSecret()
        {
            return Environment.GetEnvironmentVariable("ADMIN_GATE_HMAC_SECRET")
                ?? _config["AdminGate:HmacSecret"]
                ?? Environment.GetEnvironmentVariable("JWT_SECRET")
                ?? throw new InvalidOperationException("ADMIN_GATE_HMAC_SECRET not configured.");
        }
    }

    public class PasscodeRequest
    {
        public string? Passcode { get; set; }
    }

    public class TokenRequest
    {
        public string? Token { get; set; }
    }
}
