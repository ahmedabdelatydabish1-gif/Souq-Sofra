using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.Infrastructure.CustomerAuth
{
    public sealed record CustomerSignInResult(Customer Customer, bool IsNewCustomer, bool LinkedNewMethod);

    /// <summary>Turns a verified identity into a customer account: sign in, link, or sign up.</summary>
    public interface ICustomerAccountService
    {
        Task<CustomerSignInResult> SignInAsync(CustomerAuthCredential credential, CancellationToken cancellationToken);
    }

    public sealed class CustomerAccountService(AppDbContext db, IEnumerable<ICustomerAuthProvider> providers) : ICustomerAccountService
    {
        public async Task<CustomerSignInResult> SignInAsync(CustomerAuthCredential credential, CancellationToken cancellationToken)
        {
            var provider = providers.FirstOrDefault(p => p.Provider == credential.Provider);
            if (provider == null || !provider.IsEnabled)
                throw new CustomerAuthException(CustomerAuthErrors.ProviderDisabled, "This sign-in method is not available.");

            var identity = await provider.VerifyAsync(credential, cancellationToken);

            try
            {
                return await ResolveAsync(identity, cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Two parallel first sign-ins raced on a unique index; the other one created the account. Retry once.
                db.ChangeTracker.Clear();
                return await ResolveAsync(identity, cancellationToken);
            }
        }

        private async Task<CustomerSignInResult> ResolveAsync(VerifiedIdentity identity, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;

            // 1. Returning sign-in with this exact method.
            var existing = await db.CustomerAuthIdentities
                .Include(i => i.Customer)
                .FirstOrDefaultAsync(i => i.Provider == identity.Provider && i.ProviderSubject == identity.Subject, cancellationToken);
            if (existing?.Customer != null)
            {
                EnsureActive(existing.Customer);
                existing.LastUsedAt = now;
                existing.ProviderEmail = identity.Email ?? existing.ProviderEmail;
                RefreshProfile(existing.Customer, identity, now);
                await db.SaveChangesAsync(cancellationToken);
                return new CustomerSignInResult(existing.Customer, false, false);
            }

            // 2. Account linking: a new method whose *verified* email or phone matches an existing customer
            //    joins that account instead of creating a duplicate. Unverified values never link.
            Customer? customer = null;
            if (identity.EmailVerified && identity.Email != null)
                customer = await db.Customers.FirstOrDefaultAsync(c => c.Email == identity.Email, cancellationToken);
            if (customer == null && identity.PhoneVerified && identity.PhoneNumber != null)
                customer = await db.Customers.FirstOrDefaultAsync(c => c.PhoneNumber == identity.PhoneNumber, cancellationToken);

            var isNew = customer == null;
            if (customer == null)
            {
                // 3. First-time sign-up.
                customer = new Customer
                {
                    FullName = Truncate(identity.FullName, 150) ?? "Customer",
                    Email = identity.Email,
                    EmailVerified = identity.EmailVerified,
                    PhoneNumber = identity.PhoneNumber,
                    PhoneVerified = identity.PhoneVerified,
                    AvatarUrl = Truncate(identity.AvatarUrl, 500),
                    CreatedAt = now
                };
                db.Customers.Add(customer);
            }
            else
            {
                EnsureActive(customer);
            }

            customer.Identities.Add(new CustomerAuthIdentity
            {
                Provider = identity.Provider,
                ProviderSubject = identity.Subject,
                ProviderEmail = identity.Email,
                CreatedAt = now,
                LastUsedAt = now
            });
            RefreshProfile(customer, identity, now);
            await db.SaveChangesAsync(cancellationToken);
            return new CustomerSignInResult(customer, isNew, !isNew);
        }

        private static void EnsureActive(Customer customer)
        {
            if (!customer.IsActive)
                throw new CustomerAuthException(CustomerAuthErrors.AccountDisabled, "This account has been disabled.");
        }

        private static void RefreshProfile(Customer customer, VerifiedIdentity identity, DateTime now)
        {
            customer.LastLoginAt = now;
            if (identity.EmailVerified && identity.Email != null && customer.Email == identity.Email) customer.EmailVerified = true;
            if (identity.PhoneVerified && identity.PhoneNumber != null && customer.PhoneNumber == identity.PhoneNumber) customer.PhoneVerified = true;
            if (string.IsNullOrWhiteSpace(customer.AvatarUrl) && !string.IsNullOrWhiteSpace(identity.AvatarUrl))
                customer.AvatarUrl = Truncate(identity.AvatarUrl, 500);
        }

        private static string? Truncate(string? value, int max) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;
    }

    public sealed record IssuedSession(CustomerSession Session, string RefreshToken);

    public enum RefreshOutcome { Rotated, Invalid, ReuseDetected }

    public sealed record RefreshResult(RefreshOutcome Outcome, IssuedSession? Issued, Customer? Customer);

    /// <summary>Opaque, rotating refresh tokens. Only their SHA-256 hash is stored.</summary>
    public interface ICustomerSessionService
    {
        Task<IssuedSession> CreateAsync(Customer customer, string provider, string? userAgent, string? ip, CancellationToken cancellationToken);
        Task<RefreshResult> RotateAsync(string refreshToken, string? userAgent, string? ip, CancellationToken cancellationToken);
        Task RevokeAsync(string refreshToken, CancellationToken cancellationToken);
        Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken);
    }

    public sealed class CustomerSessionService(AppDbContext db, IOptions<CustomerAuthOptions> options) : ICustomerSessionService
    {
        private readonly CustomerAuthOptions _options = options.Value;

        public async Task<IssuedSession> CreateAsync(Customer customer, string provider, string? userAgent, string? ip, CancellationToken cancellationToken)
        {
            var issued = NewSession(customer.CustomerId, Guid.NewGuid(), provider, userAgent, ip);
            db.CustomerSessions.Add(issued.Session);
            await db.SaveChangesAsync(cancellationToken);
            return issued;
        }

        public async Task<RefreshResult> RotateAsync(string refreshToken, string? userAgent, string? ip, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200)
                return new RefreshResult(RefreshOutcome.Invalid, null, null);

            var hash = Hash(refreshToken);
            var session = await db.CustomerSessions.Include(s => s.Customer)
                .FirstOrDefaultAsync(s => s.RefreshTokenHash == hash, cancellationToken);
            if (session?.Customer == null) return new RefreshResult(RefreshOutcome.Invalid, null, null);

            var now = DateTime.UtcNow;
            if (session.RevokedAt != null)
            {
                // A token that was already rotated is being replayed: assume it was stolen and end the whole family.
                if (session.ReplacedBySessionId != null)
                {
                    var family = await db.CustomerSessions
                        .Where(s => s.FamilyId == session.FamilyId && s.RevokedAt == null)
                        .ToListAsync(cancellationToken);
                    foreach (var member in family) member.RevokedAt = now;
                    await db.SaveChangesAsync(cancellationToken);
                    return new RefreshResult(RefreshOutcome.ReuseDetected, null, null);
                }
                return new RefreshResult(RefreshOutcome.Invalid, null, null);
            }
            if (session.ExpiresAt <= now || !session.Customer.IsActive)
                return new RefreshResult(RefreshOutcome.Invalid, null, null);

            var next = NewSession(session.CustomerId, session.FamilyId, session.Provider, userAgent, ip);
            session.RevokedAt = now;
            session.ReplacedBySessionId = next.Session.CustomerSessionId;
            db.CustomerSessions.Add(next.Session);
            await db.SaveChangesAsync(cancellationToken);
            return new RefreshResult(RefreshOutcome.Rotated, next, session.Customer);
        }

        public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 200) return;
            var hash = Hash(refreshToken);
            var session = await db.CustomerSessions.FirstOrDefaultAsync(s => s.RefreshTokenHash == hash && s.RevokedAt == null, cancellationToken);
            if (session == null) return;
            session.RevokedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        public Task<bool> IsActiveAsync(Guid sessionId, CancellationToken cancellationToken) =>
            db.CustomerSessions.AsNoTracking().AnyAsync(s =>
                s.CustomerSessionId == sessionId && s.RevokedAt == null && s.ExpiresAt > DateTime.UtcNow && s.Customer!.IsActive, cancellationToken);

        private IssuedSession NewSession(int customerId, Guid familyId, string provider, string? userAgent, string? ip)
        {
            var token = Base64Url(RandomNumberGenerator.GetBytes(48));
            var session = new CustomerSession
            {
                CustomerSessionId = Guid.NewGuid(),
                CustomerId = customerId,
                FamilyId = familyId,
                Provider = provider,
                RefreshTokenHash = Hash(token),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddDays(Math.Clamp(_options.RefreshTokenDays, 1, 90)),
                UserAgent = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent,
                IpAddress = ip is { Length: > 64 } ? ip[..64] : ip
            };
            return new IssuedSession(session, token);
        }

        internal static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
