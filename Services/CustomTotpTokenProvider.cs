using MedLinkPortal.Areas.Identity.Pages.Account;
using Microsoft.AspNetCore.Identity;

namespace MedLinkPortal.Services
{
    /// <summary>
    /// Bridges ASP.NET Core Identity's 2FA token provider pipeline with <see cref="TotpService"/>
    /// and the custom TwoFactorSecretKey / TwoFactorSetupComplete columns on <see cref="ApplicationUser"/>.
    /// </summary>
    public class CustomTotpTokenProvider : IUserTwoFactorTokenProvider<ApplicationUser>
    {
        private readonly TotpService _totp;

        public CustomTotpTokenProvider(TotpService totp)
        {
            _totp = totp;
        }

        public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
        {
            var canUse = user.TwoFactorEnabled
                      && user.TwoFactorSetupComplete
                      && !string.IsNullOrWhiteSpace(user.TwoFactorSecretKey);
            return Task.FromResult(canUse);
        }

        public Task<string> GenerateAsync(string purpose, UserManager<ApplicationUser> manager, ApplicationUser user)
        {
            // TOTP codes are generated client-side by the user's authenticator app.
            return Task.FromResult(string.Empty);
        }

        public Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
        {
            if (string.IsNullOrWhiteSpace(user.TwoFactorSecretKey) || string.IsNullOrWhiteSpace(token))
                return Task.FromResult(false);

            return Task.FromResult(_totp.Verify(user.TwoFactorSecretKey, token.Trim()));
        }
    }
}

