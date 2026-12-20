using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.CustomerAuth;

namespace SouqSofra.API.Services
{
    public static class CustomerAuthDefaults
    {
        /// <summary>Authentication scheme for storefront customers. Staff keep the default JWT bearer scheme.</summary>
        public const string Scheme = "Customer";
        public const string AccessCookie = "ss_cat";
        public const string RefreshCookie = "ss_crt";
        public const string GoogleNonceCookie = "ss_gnonce";
        /// <summary>
        /// Custom header required on customer requests that change state. Browsers cannot send a custom header
        /// cross-origin without a CORS preflight, and CORS only allows our own sites, so this blocks CSRF.
        /// </summary>
        public const string CsrfHeader = "X-Customer-Request";
        public const string SessionClaim = "sid";
        public const string RefreshCookiePath = "/api/customer-auth";
    }

    /// <summary>Issues short-lived customer access tokens and writes/clears the HttpOnly auth cookies.</summary>
    public sealed class CustomerTokenService(IConfiguration configuration, IOptions<CustomerAuthOptions> options, IWebHostEnvironment environment)
    {
        private readonly CustomerAuthOptions _options = options.Value;

        public string Issuer => configuration["Jwt:Issuer"] ?? "SouqSofraAPI";
        public string Audience => _options.Audience;
        public SymmetricSecurityKey SigningKey => new(Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!));

        public void SignIn(HttpResponse response, Customer customer, IssuedSession issued)
        {
            var expires = DateTime.UtcNow.AddMinutes(Math.Clamp(_options.AccessTokenMinutes, 1, 60));
            var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                claims:
                [
                    new Claim(JwtRegisteredClaimNames.Sub, customer.CustomerId.ToString()),
                    new Claim(CustomerAuthDefaults.SessionClaim, issued.Session.CustomerSessionId.ToString()),
                    new Claim(ClaimTypes.Role, "Customer")
                ],
                expires: expires,
                signingCredentials: new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256)));

            response.Cookies.Append(CustomerAuthDefaults.AccessCookie, token, CookieOptions(response, "/api", expires));
            response.Cookies.Append(CustomerAuthDefaults.RefreshCookie, issued.RefreshToken,
                CookieOptions(response, CustomerAuthDefaults.RefreshCookiePath, issued.Session.ExpiresAt));
        }

        public void SignOut(HttpResponse response)
        {
            response.Cookies.Delete(CustomerAuthDefaults.AccessCookie, CookieOptions(response, "/api", null));
            response.Cookies.Delete(CustomerAuthDefaults.RefreshCookie, CookieOptions(response, CustomerAuthDefaults.RefreshCookiePath, null));
        }

        public CookieOptions CookieOptions(HttpResponse response, string path, DateTimeOffset? expires) => new()
        {
            HttpOnly = true,
            // Secure everywhere except plain-HTTP local development.
            Secure = response.HttpContext.Request.IsHttps || !environment.IsDevelopment(),
            // Lax: sent on same-site requests (shop.example ↔ api.shop.example, or localhost ports), never on cross-site POSTs.
            SameSite = SameSiteMode.Lax,
            Path = path,
            Expires = expires,
            IsEssential = true
        };
    }

    /// <summary>Rejects state-changing requests that lack <see cref="CustomerAuthDefaults.CsrfHeader"/>.</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class RequireCustomerCsrfHeaderAttribute : Attribute, IActionFilter
    {
        public void OnActionExecuting(ActionExecutingContext context)
        {
            var request = context.HttpContext.Request;
            if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method)) return;
            if (request.Headers[CustomerAuthDefaults.CsrfHeader] != "1")
                context.Result = new ObjectResult(new { message = "Missing request header.", code = "csrf" }) { StatusCode = StatusCodes.Status403Forbidden };
        }

        public void OnActionExecuted(ActionExecutedContext context) { }
    }

    public static class CustomerClaims
    {
        public static int? CustomerId(this ClaimsPrincipal user) =>
            int.TryParse(user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    }
}
