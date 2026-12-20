namespace SouqSofra.Domain.Entities
{
    /// <summary>
    /// A storefront customer. Separate from <see cref="User"/>, which is staff only.
    /// Holds profile data only: how the customer signs in lives in <see cref="CustomerAuthIdentity"/>,
    /// so new sign-in methods never change this table.
    /// </summary>
    public class Customer
    {
        public int CustomerId { get; set; }
        public string FullName { get; set; } = string.Empty;
        /// <summary>Lower-cased. Unique when set. Used to link sign-in methods to one account.</summary>
        public string? Email { get; set; }
        public bool EmailVerified { get; set; }
        /// <summary>E.164 (+9715XXXXXXXX). Unique when set.</summary>
        public string? PhoneNumber { get; set; }
        public bool PhoneVerified { get; set; }
        public string? AvatarUrl { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastLoginAt { get; set; }

        public ICollection<CustomerAuthIdentity> Identities { get; set; } = new List<CustomerAuthIdentity>();
        public ICollection<CustomerSession> Sessions { get; set; } = new List<CustomerSession>();
    }

    /// <summary>Sign-in methods. Stored as strings so adding one needs no schema change.</summary>
    public static class CustomerAuthProviders
    {
        public const string Google = "google";
        public const string EmailPassword = "email_password";
        public const string PhoneOtp = "phone_otp";

        public static readonly string[] All = [Google, EmailPassword, PhoneOtp];
    }

    /// <summary>
    /// One way a customer can sign in. A customer may have several (Google + phone, …).
    /// (Provider, ProviderSubject) is unique, so one Google account or phone number can never belong to two customers.
    /// </summary>
    public class CustomerAuthIdentity
    {
        public int CustomerAuthIdentityId { get; set; }
        public int CustomerId { get; set; }
        /// <summary>One of <see cref="CustomerAuthProviders"/>.</summary>
        public string Provider { get; set; } = string.Empty;
        /// <summary>Google: the stable "sub" claim. Email/password: the lower-cased email. Phone OTP: the E.164 number.</summary>
        public string ProviderSubject { get; set; } = string.Empty;
        /// <summary>Email/password only: the password hash. Null for providers without a local secret.</summary>
        public string? SecretHash { get; set; }
        /// <summary>The email the provider reported at the last sign-in (informational).</summary>
        public string? ProviderEmail { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastUsedAt { get; set; }

        public Customer? Customer { get; set; }
    }

    /// <summary>
    /// A signed-in device. The refresh token is stored only as a SHA-256 hash and rotated on every use;
    /// presenting an already-rotated token revokes the whole family (token theft detection).
    /// </summary>
    public class CustomerSession
    {
        public Guid CustomerSessionId { get; set; } = Guid.NewGuid();
        public int CustomerId { get; set; }
        public string RefreshTokenHash { get; set; } = string.Empty;
        /// <summary>All sessions created by rotating one sign-in share a family id.</summary>
        public Guid FamilyId { get; set; }
        public string Provider { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime ExpiresAt { get; set; }
        public DateTime? RevokedAt { get; set; }
        public Guid? ReplacedBySessionId { get; set; }
        public string? UserAgent { get; set; }
        public string? IpAddress { get; set; }

        public Customer? Customer { get; set; }
    }
}
