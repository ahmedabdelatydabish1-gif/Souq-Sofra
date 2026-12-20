using Google.Apis.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SouqSofra.Infrastructure.CustomerAuth
{
    /// <summary>Settings bound from the "CustomerAuth" configuration section.</summary>
    public class CustomerAuthOptions
    {
        public const string SectionName = "CustomerAuth";

        /// <summary>Audience of customer access tokens. Different from staff tokens, so neither is accepted in place of the other.</summary>
        public string Audience { get; set; } = "SouqSofraCustomer";
        public int AccessTokenMinutes { get; set; } = 15;
        public int RefreshTokenDays { get; set; } = 30;
        public GoogleProviderOptions Google { get; set; } = new();
    }

    public class GoogleProviderOptions
    {
        /// <summary>OAuth 2.0 Web client id from Google Cloud Console. Empty = Google sign-in disabled.</summary>
        public string ClientId { get; set; } = string.Empty;
        public bool Enabled => !string.IsNullOrWhiteSpace(ClientId);
    }

    /// <summary>What a sign-in method proves about a person, once verified.</summary>
    public sealed record VerifiedIdentity(
        string Provider,
        string Subject,
        string? Email,
        bool EmailVerified,
        string? PhoneNumber,
        bool PhoneVerified,
        string? FullName,
        string? AvatarUrl);

    /// <summary>Input to a provider. Each sign-in method adds its own subtype.</summary>
    public abstract record CustomerAuthCredential(string Provider);

    /// <param name="IdToken">The credential JWT returned by Google Identity Services.</param>
    /// <param name="ExpectedNonce">The nonce this server issued to the browser for this attempt.</param>
    public sealed record GoogleCredential(string IdToken, string? ExpectedNonce) : CustomerAuthCredential(Domain.Entities.CustomerAuthProviders.Google);

    // Future methods plug in here without touching the account, session or token code, e.g.:
    // public sealed record EmailPasswordCredential(string Email, string Password) : CustomerAuthCredential(CustomerAuthProviders.EmailPassword);
    // public sealed record PhoneOtpCredential(string Phone, string Code) : CustomerAuthCredential(CustomerAuthProviders.PhoneOtp);

    public static class CustomerAuthErrors
    {
        public const string ProviderDisabled = "provider_disabled";
        public const string InvalidCredential = "invalid_credential";
        public const string EmailNotVerified = "email_not_verified";
        public const string AccountDisabled = "account_disabled";
        public const string SessionExpired = "session_expired";
    }

    public sealed class CustomerAuthException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    /// <summary>Strategy: one implementation per sign-in method. It only verifies; it never creates accounts.</summary>
    public interface ICustomerAuthProvider
    {
        string Provider { get; }
        bool IsEnabled { get; }
        Task<VerifiedIdentity> VerifyAsync(CustomerAuthCredential credential, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Verifies a Google ID token: Google's signature, issuer, audience (our client id), expiry,
    /// the nonce we issued (replay protection), and that Google has verified the email.
    /// </summary>
    public sealed class GoogleCustomerAuthProvider(IOptions<CustomerAuthOptions> options, ILogger<GoogleCustomerAuthProvider> logger) : ICustomerAuthProvider
    {
        private readonly GoogleProviderOptions _google = options.Value.Google;

        public string Provider => Domain.Entities.CustomerAuthProviders.Google;
        public bool IsEnabled => _google.Enabled;

        public async Task<VerifiedIdentity> VerifyAsync(CustomerAuthCredential credential, CancellationToken cancellationToken)
        {
            if (!IsEnabled)
                throw new CustomerAuthException(CustomerAuthErrors.ProviderDisabled, "Google sign-in is not configured.");
            if (credential is not GoogleCredential google || string.IsNullOrWhiteSpace(google.IdToken) || google.IdToken.Length > 4096)
                throw new CustomerAuthException(CustomerAuthErrors.InvalidCredential, "Missing Google credential.");

            GoogleJsonWebSignature.Payload payload;
            try
            {
                payload = await GoogleJsonWebSignature.ValidateAsync(google.IdToken, new GoogleJsonWebSignature.ValidationSettings
                {
                    Audience = [_google.ClientId],
                    IssuedAtClockTolerance = TimeSpan.FromMinutes(1),
                    ExpirationTimeClockTolerance = TimeSpan.FromMinutes(1)
                });
            }
            catch (InvalidJwtException ex)
            {
                logger.LogWarning("Rejected Google ID token: {Reason}", ex.Message);
                throw new CustomerAuthException(CustomerAuthErrors.InvalidCredential, "Google sign-in could not be verified.");
            }

            if (string.IsNullOrEmpty(google.ExpectedNonce) || !FixedTimeEquals(payload.Nonce, google.ExpectedNonce))
                throw new CustomerAuthException(CustomerAuthErrors.InvalidCredential, "Google sign-in expired. Please try again.");
            if (string.IsNullOrWhiteSpace(payload.Subject))
                throw new CustomerAuthException(CustomerAuthErrors.InvalidCredential, "Google sign-in could not be verified.");
            if (string.IsNullOrWhiteSpace(payload.Email) || !payload.EmailVerified)
                throw new CustomerAuthException(CustomerAuthErrors.EmailNotVerified, "Your Google account email is not verified.");

            return new VerifiedIdentity(
                Provider,
                payload.Subject,
                payload.Email.Trim().ToLowerInvariant(),
                EmailVerified: true,
                PhoneNumber: null,
                PhoneVerified: false,
                FullName: string.IsNullOrWhiteSpace(payload.Name) ? payload.Email.Split('@')[0] : payload.Name.Trim(),
                AvatarUrl: payload.Picture);
        }

        private static bool FixedTimeEquals(string? a, string b) =>
            a != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(a), System.Text.Encoding.UTF8.GetBytes(b));
    }
}
