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
        /// If key matches → show passcode login page (HTML)
        /// If key is wrong → 404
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

            // Return a sleek passcode login page
            var html = $@"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8""/>
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0""/>
<title>Secure Access</title>
<script src=""https://cdn.tailwindcss.com""></script>
<style>
  body {{ font-family: system-ui, sans-serif; }}
  .shake {{ animation: shake 0.4s ease-in-out; }}
  @keyframes shake {{
    0%,100% {{ transform: translateX(0); }}
    20%,60% {{ transform: translateX(-8px); }}
    40%,80% {{ transform: translateX(8px); }}
  }}
</style>
</head>
<body class=""min-h-screen bg-gray-950 flex items-center justify-center p-4"">
  <div class=""w-full max-w-sm"">
    <div class=""text-center mb-8"">
      <div class=""w-16 h-16 bg-gray-900 border border-gray-800 rounded-2xl flex items-center justify-center mx-auto mb-4"">
        <svg class=""w-8 h-8 text-amber-400"" fill=""none"" viewBox=""0 0 24 24"" stroke=""currentColor""><path stroke-linecap=""round"" stroke-linejoin=""round"" stroke-width=""1.5"" d=""M9 12.75L11.25 15 15 9.75m-3-7.036A11.959 11.959 0 013.598 6 11.99 11.99 0 003 9.749c0 5.592 3.824 10.29 9 11.623 5.176-1.332 9-6.03 9-11.622 0-1.31-.21-2.571-.598-3.751h-.152c-3.196 0-6.1-1.248-8.25-3.285z""/></svg>
      </div>
      <h1 class=""text-xl font-bold text-white"">Secure Access</h1>
      <p class=""text-gray-500 text-sm mt-1"">Enter your admin passcode to continue</p>
    </div>
    <div class=""bg-gray-900 border border-gray-800 rounded-2xl p-6"">
      <div id=""errorMsg"" class=""hidden mb-4 p-3 bg-red-900/30 border border-red-800 rounded-xl text-red-400 text-sm text-center""></div>
      <div class=""space-y-4"">
        <div>
          <label class=""block text-xs font-semibold text-gray-400 uppercase tracking-widest mb-2"">Passcode</label>
          <input type=""password"" id=""passcode"" placeholder=""Enter passcode...""
                 class=""w-full bg-gray-800 border border-gray-700 rounded-xl px-4 py-3 text-white placeholder-gray-600 focus:outline-none focus:border-amber-500 focus:ring-1 focus:ring-amber-500 transition-all""
                 onkeydown=""if(event.key==='Enter') submitPasscode()"" autofocus/>
        </div>
        <button onclick=""submitPasscode()""
                id=""submitBtn""
                class=""w-full py-3 bg-amber-500 hover:bg-amber-400 text-black font-bold rounded-xl transition-all active:scale-95"">
          Access Panel →
        </button>
      </div>
    </div>
    <p class=""text-center text-gray-700 text-xs mt-6"">Unauthorized access is logged and monitored</p>
  </div>
  <script>
    const KEY = '{key}';
    async function submitPasscode() {{
      const passcode = document.getElementById('passcode').value.trim();
      if (!passcode) return;
      const btn = document.getElementById('submitBtn');
      btn.disabled = true;
      btn.textContent = 'Verifying...';
      try {{
        const res = await fetch('/sysgate/' + KEY + '/auth', {{
          method: 'POST',
          headers: {{'Content-Type': 'application/json'}},
          body: JSON.stringify({{passcode}})
        }});
        const data = await res.json();
        if (data.success) {{
          sessionStorage.setItem('__adm_st', data.token);
          btn.textContent = '✓ Redirecting...';
          btn.style.background = '#16a34a';
          setTimeout(() => window.location.href = '/Admin/Admin/Index', 800);
        }} else {{
          showError(data.message || 'Invalid passcode.');
          document.getElementById('passcode').value = '';
          document.getElementById('passcode').focus();
          btn.disabled = false;
          btn.textContent = 'Access Panel →';
        }}
      }} catch(e) {{
        showError('Connection error. Please try again.');
        btn.disabled = false;
        btn.textContent = 'Access Panel →';
      }}
    }}
    function showError(msg) {{
      const el = document.getElementById('errorMsg');
      el.textContent = msg;
      el.classList.remove('hidden');
      el.classList.add('shake');
      setTimeout(() => el.classList.remove('shake'), 500);
    }}
  </script>
</body>
</html>";
            return Content(html, "text/html");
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
