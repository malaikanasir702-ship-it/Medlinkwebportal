using MedLinkPortal.Areas.Identity.Pages.Account;
using MedLinkPortal.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using QRCoder;

namespace MedLinkPortal.Controllers
{
    /// <summary>
    /// Handles all 2FA (TOTP) setup, verification, and management.
    /// All routes require authenticated users.
    /// </summary>
    [Authorize]
    public class TwoFactorController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly TotpService _totp;
        private readonly ILogger<TwoFactorController> _logger;

        public TwoFactorController(
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            TotpService totp,
            ILogger<TwoFactorController> logger)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _totp = totp;
            _logger = logger;
        }

        // ── GET: /TwoFactor/Setup ─────────────────────────────────────────────
        // Returns QR code + secret for scanning with authenticator app

        [HttpGet]
        public async Task<IActionResult> Setup()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();

            // If 2FA already setup, return current state
            if (user.TwoFactorEnabled && user.TwoFactorSetupComplete)
                return Json(new { alreadyEnabled = true });

            // Generate a new secret each time Setup is called (until verified)
            var secret = _totp.GenerateSecret();
            user.TwoFactorSecretKey = secret;
            user.TwoFactorSetupComplete = false;
            await _userManager.UpdateAsync(user);

            var email = user.Email ?? user.UserName ?? "user";
            var uri = _totp.GetOtpAuthUri(secret, email);

            // Generate QR code as base64 PNG
            var qrBase64 = GenerateQrBase64(uri);

            return Json(new
            {
                secret,
                qrCodeBase64 = qrBase64,
                manualEntryKey = FormatSecret(secret)
            });
        }

        // ── POST: /TwoFactor/Enable ───────────────────────────────────────────
        // Verifies the first OTP code to confirm setup

        [HttpPost]
        public async Task<IActionResult> Enable([FromBody] TotpVerifyRequest req)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();

            if (string.IsNullOrEmpty(user.TwoFactorSecretKey))
                return BadRequest(new { success = false, message = "Call /TwoFactor/Setup first." });

            if (!_totp.Verify(user.TwoFactorSecretKey, req.Code))
                return BadRequest(new { success = false, message = "Invalid code. Check your authenticator app." });

            // Generate recovery codes
            var plainCodes = _totp.GenerateRecoveryCodes();
            user.TwoFactorRecoveryCodes = _totp.HashAndSerializeRecoveryCodes(plainCodes);
            user.TwoFactorSetupComplete = true;
            await _userManager.UpdateAsync(user);

            // Enable 2FA via ASP.NET Identity
            var enableResult = await _userManager.SetTwoFactorEnabledAsync(user, true);
            if (!enableResult.Succeeded)
            {
                return StatusCode(500, new { success = false, message = "Failed to enable two-factor authentication." });
            }

            _logger.LogInformation("[2FA] Enabled for user {Email}", user.Email);

            return Ok(new
            {
                success = true,
                message = "Two-factor authentication enabled.",
                recoveryCodes = plainCodes  // Show once — user must save these
            });
        }

        // ── POST: /TwoFactor/Disable ──────────────────────────────────────────
        // Requires current OTP or password to disable

        [HttpPost]
        public async Task<IActionResult> Disable([FromBody] TotpVerifyRequest req)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();

            // Verify current OTP before disabling
            if (!_totp.Verify(user.TwoFactorSecretKey ?? "", req.Code))
                return BadRequest(new { success = false, message = "Invalid code." });

            await _userManager.SetTwoFactorEnabledAsync(user, false);
            user.TwoFactorSetupComplete = false;
            user.TwoFactorSecretKey = null;
            user.TwoFactorRecoveryCodes = null;
            await _userManager.UpdateAsync(user);

            _logger.LogInformation("[2FA] Disabled for user {Email}", user.Email);
            return Ok(new { success = true, message = "Two-factor authentication disabled." });
        }

        // ── GET: /TwoFactor/Status ────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Status()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return Unauthorized();

            return Ok(new
            {
                enabled = user.TwoFactorEnabled && user.TwoFactorSetupComplete,
                hasRecoveryCodes = !string.IsNullOrEmpty(user.TwoFactorRecoveryCodes)
            });
        }

        // ── GET: /TwoFactor/Challenge ─────────────────────────────────────────
        // Shown after first-factor login when 2FA is required

        [AllowAnonymous]
        [HttpGet]
        public IActionResult Challenge(string? returnUrl = null)
        {
            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        // ── POST: /TwoFactor/Challenge ────────────────────────────────────────

        [AllowAnonymous]
        [HttpPost]
        public async Task<IActionResult> Challenge([FromBody] TwoFactorChallengeRequest req)
        {
            var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (user == null)
                return BadRequest(new { success = false, message = "Session expired. Please login again." });

            // Try TOTP code
            if (!string.IsNullOrEmpty(req.Code) && req.Code.Length == 6 && long.TryParse(req.Code, out _))
            {
                var signInResult = await _signInManager.TwoFactorSignInAsync("TOTP", req.Code, req.RememberMe, false);
                if (signInResult.Succeeded)
                {
                    var redirectUrl = await GetPostLoginRedirectUrlAsync(user, req.ReturnUrl);
                    return Ok(new { success = true, redirectUrl });
                }
                if (signInResult.IsLockedOut)
                {
                    return BadRequest(new { success = false, message = "Account locked out. Please try again later." });
                }
                return BadRequest(new { success = false, message = "Invalid authenticator code." });
            }

            // Try recovery code
            if (!string.IsNullOrEmpty(req.RecoveryCode))
            {
                var (valid, updatedJson) = _totp.VerifyAndConsumeRecoveryCode(user.TwoFactorRecoveryCodes, req.RecoveryCode);
                if (valid)
                {
                    user.TwoFactorRecoveryCodes = updatedJson;
                    await _userManager.UpdateAsync(user);
                    await _signInManager.SignInAsync(user, req.RememberMe);
                    await HttpContext.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
                    _logger.LogWarning("[2FA] Recovery code used for {Email}", user.Email);
                    var redirectUrl = await GetPostLoginRedirectUrlAsync(user, req.ReturnUrl);
                    return Ok(new { success = true, redirectUrl });
                }
                return BadRequest(new { success = false, message = "Invalid recovery code." });
            }

            return BadRequest(new { success = false, message = "Please enter a code." });
        }

        private async Task<string> GetPostLoginRedirectUrlAsync(ApplicationUser user, string? returnUrl)
        {
            if (!string.IsNullOrWhiteSpace(returnUrl) &&
                Url.IsLocalUrl(returnUrl) &&
                returnUrl != "/" &&
                !returnUrl.StartsWith("/Identity/Account/Login", StringComparison.OrdinalIgnoreCase))
            {
                return returnUrl;
            }

            var roles = await _userManager.GetRolesAsync(user);
            if (roles.Contains("Admin")) return "/Admin/Admin/Index";
            if (roles.Contains("Doctor")) return "/Doctor/Doctor/DoctorDashBoard";
            if (roles.Contains("Pharmacist")) return "/Pharmacy/Dashboard";
            if (roles.Contains("LabAdmin")) return "/Lab/Dashboard";
            if (roles.Contains("SupportAgent")) return "/Support";
            return "/Dashboard/Index";
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private static string GenerateQrBase64(string uri)
        {
            try
            {
                using var qrGenerator = new QRCodeGenerator();
                using var qrData = qrGenerator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.Q);
                using var qrCode = new PngByteQRCode(qrData);
                var pngBytes = qrCode.GetGraphic(8);
                return Convert.ToBase64String(pngBytes);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string FormatSecret(string secret)
        {
            // Format as XXXX XXXX XXXX for readability
            return string.Join(" ", Enumerable.Range(0, secret.Length / 4)
                .Select(i => secret.Substring(i * 4, Math.Min(4, secret.Length - i * 4))));
        }
    }

    public class TotpVerifyRequest
    {
        public string Code { get; set; } = string.Empty;
    }

    public class TwoFactorChallengeRequest
    {
        public string? Code { get; set; }
        public string? RecoveryCode { get; set; }
        public bool RememberMe { get; set; }
        public string? ReturnUrl { get; set; }
    }
}
