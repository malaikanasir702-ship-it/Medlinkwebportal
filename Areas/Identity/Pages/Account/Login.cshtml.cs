// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
#nullable disable

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using MedLinkPortal.Models;
using MedLinkPortal.Services;

namespace MedLinkPortal.Areas.Identity.Pages.Account
{
    public class LoginModel : PageModel
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<LoginModel> _logger;
        private readonly ApplicationDbContext _context;
        private readonly SupportAlertService _alertService;
        private readonly SupportAuditService _auditService;

        public LoginModel(
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            ILogger<LoginModel> logger,
            ApplicationDbContext context,
            SupportAlertService alertService,
            SupportAuditService auditService)
        {
            _signInManager = signInManager;
            _userManager = userManager;
            _logger = logger;
            _context = context;
            _alertService = alertService;
            _auditService = auditService;
        }

        /// <summary>
        ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
        ///     directly from your code. This API may change or be removed in future releases.
        /// </summary>
        [BindProperty]
        public InputModel Input { get; set; }

        /// <summary>
        ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
        ///     directly from your code. This API may change or be removed in future releases.
        /// </summary>
        public IList<AuthenticationScheme> ExternalLogins { get; set; }

        /// <summary>
        ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
        ///     directly from your code. This API may change or be removed in future releases.
        /// </summary>
        public string ReturnUrl { get; set; }

        /// <summary>
        ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
        ///     directly from your code. This API may change or be removed in future releases.
        /// </summary>
        [TempData]
        public string ErrorMessage { get; set; }

        /// <summary>
        ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
        ///     directly from your code. This API may change or be removed in future releases.
        /// </summary>
        public class InputModel
        {
            /// <summary>
            ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
            ///     directly from your code. This API may change or be removed in future releases.
            /// </summary>
            [Required]
            [EmailAddress]
            public string Email { get; set; }

            /// <summary>
            ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
            ///     directly from your code. This API may change or be removed in future releases.
            /// </summary>
            [Required]
            [DataType(DataType.Password)]
            public string Password { get; set; }

            /// <summary>
            ///     This API supports the ASP.NET Core Identity default UI infrastructure and is not intended to be used
            ///     directly from your code. This API may change or be removed in future releases.
            /// </summary>
            [Display(Name = "Remember me?")]
            public bool RememberMe { get; set; }
        }

        public async Task OnGetAsync(string returnUrl = null)
        {
            if (!string.IsNullOrEmpty(ErrorMessage))
            {
                ModelState.AddModelError(string.Empty, ErrorMessage);
            }

            returnUrl ??= Url.Content("~/");

            // Clear the existing external cookie to ensure a clean login process
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

            ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

            ReturnUrl = returnUrl;
        }

        public async Task<IActionResult> OnPostAsync(string returnUrl = null)
        {
            returnUrl ??= Url.Content("~/Dashboard/Doctors");

            ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

            if (ModelState.IsValid)
            {
                // This doesn't count login failures towards account lockout
                // To enable password failures to trigger account lockout, set lockoutOnFailure: true
                var result = await _signInManager.PasswordSignInAsync(Input.Email, Input.Password, Input.RememberMe, lockoutOnFailure: false);
                if (result.Succeeded)
                {
                    _logger.LogInformation("User logged in.");
                    
                    var user = await _userManager.FindByEmailAsync(Input.Email);
                    var roles = await _userManager.GetRolesAsync(user);
                    var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                    var ua = Request.Headers["User-Agent"].ToString();
                    if (ua.Length > 500) ua = ua[..500];

                    if (roles.Contains("SupportAgent"))
                    {
                        var pktNow = DateTime.UtcNow.AddHours(5);
                        bool offHours = pktNow.Hour >= 23 || pktNow.Hour < 6;
                        bool knownIp = await _context.SupportLoginAttempts
                            .AnyAsync(a => a.UserId == user.Id && a.IsSuccess && a.IpAddress == ip);
                        bool hasPriorLogins = await _context.SupportLoginAttempts
                            .AnyAsync(a => a.UserId == user.Id && a.IsSuccess);
                        bool newIp = hasPriorLogins && !knownIp;
                        bool isSuspicious = offHours || newIp;
                        var suspReason = new List<string>();
                        if (newIp) suspReason.Add($"New IP ({ip})");
                        if (offHours) suspReason.Add($"Off-hours login ({pktNow:HH:mm} PKT)");

                        _context.SupportLoginAttempts.Add(new SupportLoginAttempt
                        {
                            Email = Input.Email,
                            UserId = user.Id,
                            IpAddress = ip,
                            UserAgent = ua,
                            IsSuccess = true,
                            IsSuspicious = isSuspicious,
                            SuspiciousReason = isSuspicious ? string.Join("; ", suspReason) : null,
                            Timestamp = DateTime.UtcNow
                        });
                        await _context.SaveChangesAsync();

                        if (isSuspicious)
                        {
                            await _alertService.CreateAlertAsync(
                                "SUSPICIOUS_LOGIN",
                                newIp ? "Critical" : "Warning",
                                $"Suspicious SupportAgent login for {user.FullName} ({user.Email}): {string.Join("; ", suspReason)}.",
                                user.Id);
                            await _auditService.LogAsync(user.Id, "SUSPICIOUS_LOGIN", $"Suspicious login detected: {string.Join("; ", suspReason)}", forceFlag: true, flagReason: string.Join("; ", suspReason));
                        }
                    }

                    if (roles.Contains("Admin"))
                    {
                        return LocalRedirect("~/Admin/Admin/Index");
                    }
                    else if (roles.Contains("Doctor"))
                    {
                        return LocalRedirect("~/Doctor/Doctor/DoctorDashBoard");
                    }
                    else if (roles.Contains("Pharmacist"))
                    {
                        return LocalRedirect("~/Pharmacy/Dashboard");
                    }
                    else if (roles.Contains("LabAdmin"))
                    {
                        return LocalRedirect("~/Lab/Dashboard");
                    }
                    else if (roles.Contains("SupportAgent"))
                    {
                        return LocalRedirect("~/Support");
                    }
                    
                    // Default for Patients or others
                    if (Url.IsLocalUrl(returnUrl) && returnUrl != "/")
                    {
                        return LocalRedirect(returnUrl);
                    }
                    else
                    {
                        return LocalRedirect("~/Dashboard/Index");
                    }
                }
                if (result.RequiresTwoFactor)
                {
                    return RedirectToAction("Challenge", "TwoFactor", new { area = "", returnUrl });
                }
                if (result.IsLockedOut)
                {
                    _logger.LogWarning("User account locked out.");
                    return RedirectToPage("./Lockout");
                }
                else
                {
                    var user = await _userManager.FindByEmailAsync(Input.Email);
                    var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                    var ua = Request.Headers["User-Agent"].ToString();
                    if (ua.Length > 500) ua = ua[..500];

                    _context.SupportLoginAttempts.Add(new SupportLoginAttempt
                    {
                        Email = Input.Email,
                        UserId = user?.Id,
                        IpAddress = ip,
                        UserAgent = ua,
                        IsSuccess = false,
                        FailureReason = user == null ? "Unknown email" : "Invalid password",
                        Timestamp = DateTime.UtcNow
                    });
                    await _context.SaveChangesAsync();

                    var windowStart = DateTime.UtcNow.AddMinutes(-15);
                    var recentFailures = await _context.SupportLoginAttempts
                        .CountAsync(a => !a.IsSuccess && a.Timestamp >= windowStart && (a.Email == Input.Email || a.IpAddress == ip));
                    if (recentFailures >= 3)
                    {
                        bool isAgent = user != null && await _userManager.IsInRoleAsync(user, "SupportAgent");
                        await _alertService.CreateAlertAsync(
                            "MULTIPLE_FAILED_LOGINS",
                            isAgent ? "Critical" : "Warning",
                            $"Multiple failed login attempts ({recentFailures} in 15m) for {Input.Email} from IP {ip}.",
                            user?.Id);
                        if (user != null && isAgent)
                        {
                            await _auditService.LogAsync(user.Id, "FAILED_LOGIN_SPIKE", $"{recentFailures} failed login attempts from IP {ip}", forceFlag: true, flagReason: "Brute-force / failed login spike");
                        }
                    }

                    if (user == null)
                    {
                        ModelState.AddModelError(string.Empty, "Email address not found.");
                    }
                    else
                    {
                        ModelState.AddModelError(string.Empty, "Incorrect password. Please try again.");
                    }
                    return Page();
                }
            }

            // If we got this far, something failed, redisplay form
            return Page();
        }
    }
}