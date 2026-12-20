using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SouqSofra.API.Services;
using SouqSofra.Infrastructure.CustomerAuth;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.API.Controllers
{
    public record GoogleSignInDto(string? Credential);

    /// <summary>
    /// Storefront customer sign-in. Tokens live only in HttpOnly cookies; responses carry the profile, never a token.
    /// New sign-in methods add one endpoint here plus one <see cref="ICustomerAuthProvider"/>; the rest is shared.
    /// </summary>
    [ApiController]
    [Route("api/customer-auth")]
    [EnableRateLimiting("customer-auth")]
    [RequireCustomerCsrfHeader]
    public class CustomerAuthController(
        AppDbContext db,
        IEnumerable<ICustomerAuthProvider> providers,
        ICustomerAccountService accounts,
        ICustomerSessionService sessions,
        CustomerTokenService tokens,
        IMemoryCache cache,
        ILogger<CustomerAuthController> logger) : ControllerBase
    {
        /// <summary>Which sign-in methods are switched on, plus the public Google client id the browser needs.</summary>
        [HttpGet("providers")]
        public IActionResult Providers([FromServices] Microsoft.Extensions.Options.IOptions<CustomerAuthOptions> options) => Ok(new
        {
            providers = providers.Where(p => p.IsEnabled).Select(p => p.Provider),
            googleClientId = options.Value.Google.Enabled ? options.Value.Google.ClientId : null
        });

        /// <summary>
        /// Starts a Google sign-in: returns a one-time nonce for Google Identity Services and stores it in a short-lived
        /// HttpOnly cookie. The ID token must carry the same nonce, so a token captured elsewhere cannot be replayed here.
        /// </summary>
        [HttpPost("google/nonce")]
        public IActionResult GoogleNonce()
        {
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Response.Cookies.Append(CustomerAuthDefaults.GoogleNonceCookie, nonce,
                tokens.CookieOptions(Response, CustomerAuthDefaults.RefreshCookiePath + "/google", DateTimeOffset.UtcNow.AddMinutes(10)));
            return Ok(new { nonce });
        }

        /// <summary>Signs in or signs up with a Google ID token. First sign-in creates the account; later ones log in.</summary>
        [HttpPost("google")]
        public async Task<IActionResult> Google([FromBody] GoogleSignInDto dto, CancellationToken cancellationToken)
        {
            var nonce = Request.Cookies[CustomerAuthDefaults.GoogleNonceCookie];
            // The nonce is single-use, whatever the outcome.
            Response.Cookies.Delete(CustomerAuthDefaults.GoogleNonceCookie, tokens.CookieOptions(Response, CustomerAuthDefaults.RefreshCookiePath + "/google", null));
            return await CompleteSignInAsync(new GoogleCredential(dto.Credential ?? string.Empty, nonce), cancellationToken);
        }

        /// <summary>Rotates the refresh cookie and issues a new access cookie.</summary>
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh(CancellationToken cancellationToken)
        {
            var refreshToken = Request.Cookies[CustomerAuthDefaults.RefreshCookie];
            if (string.IsNullOrEmpty(refreshToken))
                return Unauthorized(new { code = CustomerAuthErrors.SessionExpired, message = "Not signed in." });

            var result = await sessions.RotateAsync(refreshToken, UserAgent(), ClientIp(), cancellationToken);
            if (result.Outcome != RefreshOutcome.Rotated || result.Issued == null || result.Customer == null)
            {
                if (result.Outcome == RefreshOutcome.ReuseDetected)
                    logger.LogWarning("Customer refresh token reuse detected; session family revoked.");
                tokens.SignOut(Response);
                return Unauthorized(new { code = CustomerAuthErrors.SessionExpired, message = "Your session has ended. Please sign in again." });
            }

            tokens.SignIn(Response, result.Customer, result.Issued);
            return Ok(await ProfileAsync(result.Customer.CustomerId, cancellationToken));
        }

        [HttpPost("logout")]
        public async Task<IActionResult> Logout(CancellationToken cancellationToken)
        {
            var refreshToken = Request.Cookies[CustomerAuthDefaults.RefreshCookie];
            if (!string.IsNullOrEmpty(refreshToken)) await sessions.RevokeAsync(refreshToken, cancellationToken);
            var sessionClaim = (await HttpContext.AuthenticateAsync(CustomerAuthDefaults.Scheme)).Principal?.FindFirst(CustomerAuthDefaults.SessionClaim)?.Value;
            if (sessionClaim != null) cache.Remove($"customer-session:{sessionClaim}");
            tokens.SignOut(Response);
            return NoContent();
        }

        [Authorize(AuthenticationSchemes = CustomerAuthDefaults.Scheme)]
        [HttpGet("me")]
        public async Task<IActionResult> Me(CancellationToken cancellationToken)
        {
            var customerId = User.CustomerId();
            if (customerId == null) return Unauthorized();
            var profile = await ProfileAsync(customerId.Value, cancellationToken);
            return profile == null ? Unauthorized() : Ok(profile);
        }

        private async Task<IActionResult> CompleteSignInAsync(CustomerAuthCredential credential, CancellationToken cancellationToken)
        {
            try
            {
                var result = await accounts.SignInAsync(credential, cancellationToken);
                var issued = await sessions.CreateAsync(result.Customer, credential.Provider, UserAgent(), ClientIp(), cancellationToken);
                tokens.SignIn(Response, result.Customer, issued);
                var profile = await ProfileAsync(result.Customer.CustomerId, cancellationToken);
                return Ok(new { isNewCustomer = result.IsNewCustomer, linkedNewMethod = result.LinkedNewMethod, customer = profile });
            }
            catch (CustomerAuthException ex)
            {
                var status = ex.Code switch
                {
                    CustomerAuthErrors.ProviderDisabled => StatusCodes.Status503ServiceUnavailable,
                    CustomerAuthErrors.AccountDisabled => StatusCodes.Status403Forbidden,
                    _ => StatusCodes.Status401Unauthorized
                };
                return StatusCode(status, new { code = ex.Code, message = ex.Message });
            }
        }

        private async Task<object?> ProfileAsync(int customerId, CancellationToken cancellationToken) =>
            await db.Customers.AsNoTracking()
                .Where(c => c.CustomerId == customerId && c.IsActive)
                .Select(c => new
                {
                    c.CustomerId,
                    c.FullName,
                    c.Email,
                    c.PhoneNumber,
                    c.AvatarUrl,
                    providers = c.Identities.Select(i => i.Provider).ToList()
                })
                .FirstOrDefaultAsync(cancellationToken);

        private string? UserAgent() => Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;
        private string? ClientIp() => HttpContext.Connection.RemoteIpAddress?.ToString();
    }
}
