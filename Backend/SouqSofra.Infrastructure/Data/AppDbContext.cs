using Microsoft.EntityFrameworkCore;
using SouqSofra.Domain.Entities;

namespace SouqSofra.Infrastructure.Data
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<Category> Categories => Set<Category>();
        public DbSet<Product> Products => Set<Product>();
        public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
        public DbSet<ProductAddon> ProductAddons => Set<ProductAddon>();
        public DbSet<AddonTemplate> AddonTemplates => Set<AddonTemplate>();
        public DbSet<OrderItemAddon> OrderItemAddons => Set<OrderItemAddon>();
        public DbSet<Branch> Branches => Set<Branch>();
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<OrderNumberSequence> OrderNumberSequences => Set<OrderNumberSequence>();
        public DbSet<OrderItem> OrderItems => Set<OrderItem>();
        public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
        public DbSet<PaymentEvent> PaymentEvents => Set<PaymentEvent>();
        public DbSet<User> Users => Set<User>();
        public DbSet<SiteSetting> SiteSettings => Set<SiteSetting>();
        public DbSet<RestaurantReview> RestaurantReviews => Set<RestaurantReview>();
        public DbSet<ProductReview> ProductReviews => Set<ProductReview>();
        public DbSet<SiteVisit> SiteVisits => Set<SiteVisit>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<CustomerAuthIdentity> CustomerAuthIdentities => Set<CustomerAuthIdentity>();
        public DbSet<CustomerSession> CustomerSessions => Set<CustomerSession>();
        public DbSet<OrderStatusHistory> OrderStatusHistory => Set<OrderStatusHistory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Category configuration
            modelBuilder.Entity<Category>(entity =>
            {
                entity.ToTable("Categories");
                entity.HasKey(c => c.CategoryId);
                entity.Property(c => c.NameAr).IsRequired().HasMaxLength(150);
                entity.Property(c => c.NameEn).IsRequired().HasMaxLength(150);
                entity.Property(c => c.Slug).IsRequired().HasMaxLength(150);
                entity.Property(c => c.IconUrl).HasMaxLength(500);
                entity.Property(c => c.ImageUrl).HasMaxLength(500);
            });

            // Product configuration
            modelBuilder.Entity<Product>(entity =>
            {
                entity.ToTable("Products");
                entity.HasKey(p => p.ProductId);
                entity.Property(p => p.NameAr).IsRequired().HasMaxLength(200);
                entity.Property(p => p.NameEn).IsRequired().HasMaxLength(200);
                entity.Property(p => p.DescriptionAr).HasMaxLength(1000);
                entity.Property(p => p.DescriptionEn).HasMaxLength(1000);
                entity.Property(p => p.BasePrice).HasPrecision(18, 2);
                entity.Property(p => p.DiscountPrice).HasPrecision(18, 2);
                entity.Property(p => p.ImageUrl).HasMaxLength(500);
                entity.Property(p => p.IsManuallyBestSelling).HasDefaultValue(false);

                entity.HasOne(p => p.Category)
                      .WithMany(c => c.Products)
                      .HasForeignKey(p => p.CategoryId)
                      .OnDelete(DeleteBehavior.Cascade);

                entity.HasIndex(p => p.CategoryId);
                entity.HasIndex(p => new { p.IsAvailable, p.IsFeatured, p.ProductId });
            });

            // ProductVariant configuration
            modelBuilder.Entity<ProductVariant>(entity =>
            {
                entity.ToTable("ProductVariants");
                entity.HasKey(v => v.VariantId);
                entity.Property(v => v.NameAr).IsRequired().HasMaxLength(100);
                entity.Property(v => v.NameEn).IsRequired().HasMaxLength(100);
                entity.Property(v => v.Price).HasPrecision(18, 2);

                entity.HasOne(v => v.Product)
                      .WithMany(p => p.Variants)
                      .HasForeignKey(v => v.ProductId)
                      .OnDelete(DeleteBehavior.Cascade);

                entity.HasIndex(v => v.ProductId);
            });

            // Product add-ons are priced and validated by the server.
            modelBuilder.Entity<ProductAddon>(entity =>
            {
                entity.ToTable("ProductAddons");
                entity.HasKey(a => a.AddonId);
                entity.Property(a => a.NameAr).IsRequired().HasMaxLength(100);
                entity.Property(a => a.NameEn).IsRequired().HasMaxLength(100);
                entity.Property(a => a.Price).HasPrecision(18, 2);
                entity.HasOne(a => a.Product)
                      .WithMany(p => p.Addons)
                      .HasForeignKey(a => a.ProductId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(a => a.ProductId);
                entity.HasIndex(a => a.CatalogTemplateId);
                entity.HasOne(a => a.CatalogTemplate)
                      .WithMany()
                      .HasForeignKey(a => a.CatalogTemplateId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AddonTemplate>(entity =>
            {
                entity.ToTable("AddonTemplates");
                entity.HasKey(a => a.AddonTemplateId);
                entity.Property(a => a.NameAr).IsRequired().HasMaxLength(100);
                entity.Property(a => a.NameEn).IsRequired().HasMaxLength(100);
                entity.Property(a => a.Price).HasPrecision(18, 2);
                entity.Property(a => a.ScopeType).IsRequired().HasMaxLength(20);
                entity.HasIndex(a => new { a.ScopeType, a.CategoryId, a.ProductId, a.IsAvailable });
            });

            // Branch configuration
            modelBuilder.Entity<Branch>(entity =>
            {
                entity.ToTable("Branches");
                entity.HasKey(b => b.BranchId);
                entity.Property(b => b.NameAr).IsRequired().HasMaxLength(150);
                entity.Property(b => b.NameEn).IsRequired().HasMaxLength(150);
                entity.Property(b => b.AddressAr).IsRequired().HasMaxLength(300);
                entity.Property(b => b.AddressEn).IsRequired().HasMaxLength(300);
                entity.Property(b => b.Phone).IsRequired().HasMaxLength(50);
                entity.Property(b => b.WhatsApp).IsRequired().HasMaxLength(50);
                entity.Property(b => b.Latitude).HasPrecision(10, 6);
                entity.Property(b => b.Longitude).HasPrecision(10, 6);
            });

            // Order configuration
            modelBuilder.Entity<Order>(entity =>
            {
                entity.ToTable("Orders");
                entity.HasKey(o => o.OrderId);
                entity.Property(o => o.OrderNumber).IsRequired().HasMaxLength(50);
                entity.Property(o => o.CustomerName).IsRequired().HasMaxLength(150);
                entity.Property(o => o.CustomerPhone).IsRequired().HasMaxLength(50);
                entity.Property(o => o.CustomerEmail).HasMaxLength(150);
                entity.Property(o => o.DeliveryAddress).IsRequired().HasMaxLength(500);
                entity.Property(o => o.PaymentMethod).IsRequired().HasMaxLength(50);
                entity.Property(o => o.OrderStatus).IsRequired().HasMaxLength(50);
                entity.Property(o => o.OrderChannel).IsRequired().HasMaxLength(30).HasDefaultValue("Website");
                entity.Property(o => o.Notes).HasMaxLength(500);
                entity.Property(o => o.SubTotal).HasPrecision(18, 2);
                entity.Property(o => o.DeliveryFee).HasPrecision(18, 2);
                entity.Property(o => o.TotalAmount).HasPrecision(18, 2);

                entity.HasOne(o => o.Branch)
                      .WithMany(b => b.Orders)
                      .HasForeignKey(o => o.BranchId)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.HasIndex(o => o.OrderNumber);
                entity.HasIndex(o => o.CreatedAt);
                entity.HasIndex(o => o.OrderStatus);
                entity.HasIndex(o => new { o.OrderStatus, o.CreatedAt })
                    .IncludeProperties(o => new { o.TotalAmount, o.OrderChannel });

                // Payment tracking (see docs/PAYMENT_PLAN.md)
                entity.Property(o => o.PaymentStatus).IsRequired().HasMaxLength(30).HasDefaultValue(PaymentStatuses.Pending);
                // Concurrency tokens: two simultaneous payment actions on one order cannot both succeed.
                entity.Property(o => o.PaymentStatus).IsConcurrencyToken();
                entity.Property(o => o.AmountRefunded).IsConcurrencyToken();
                entity.Property(o => o.CashCollectionPoint).HasMaxLength(20);
                entity.Property(o => o.AmountPaid).HasPrecision(18, 2);
                entity.Property(o => o.AmountRefunded).HasPrecision(18, 2);
                entity.Property(o => o.VatAmount).HasPrecision(18, 2);
                entity.Property(o => o.ViewToken).IsRequired().HasMaxLength(64).HasDefaultValue(string.Empty);
                entity.Property(o => o.IdempotencyKey).HasMaxLength(100);
                entity.HasIndex(o => o.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
                entity.HasIndex(o => new { o.PaymentStatus, o.PaymentExpiresAt });
                entity.HasIndex(o => new { o.PaymentMethod, o.PaymentStatus });

                // Customer accounts and structured delivery details (reorder prefill).
                entity.Property(o => o.DeliveryType).HasMaxLength(20);
                entity.Property(o => o.DeliveryZoneId).HasMaxLength(100);
                entity.Property(o => o.DeliveryAddressDetails).HasMaxLength(500);
                entity.HasOne(o => o.Customer)
                      .WithMany()
                      .HasForeignKey(o => o.CustomerId)
                      .OnDelete(DeleteBehavior.SetNull);
                entity.HasIndex(o => new { o.CustomerId, o.CreatedAt });
            });

            modelBuilder.Entity<OrderStatusHistory>(entity =>
            {
                entity.ToTable("OrderStatusHistory");
                entity.HasKey(h => h.OrderStatusHistoryId);
                entity.Property(h => h.Status).IsRequired().HasMaxLength(50);
                entity.HasOne(h => h.Order).WithMany(o => o.StatusHistory).HasForeignKey(h => h.OrderId).OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(h => new { h.OrderId, h.ChangedAt });
            });

            modelBuilder.Entity<Customer>(entity =>
            {
                entity.ToTable("Customers");
                entity.HasKey(c => c.CustomerId);
                entity.Property(c => c.FullName).IsRequired().HasMaxLength(150);
                entity.Property(c => c.Email).HasMaxLength(150);
                entity.Property(c => c.PhoneNumber).HasMaxLength(20);
                entity.Property(c => c.AvatarUrl).HasMaxLength(500);
                // Filtered unique indexes: many customers may have no email/phone, but never two with the same one.
                entity.HasIndex(c => c.Email).IsUnique().HasFilter("[Email] IS NOT NULL");
                entity.HasIndex(c => c.PhoneNumber).IsUnique().HasFilter("[PhoneNumber] IS NOT NULL");
            });

            modelBuilder.Entity<CustomerAuthIdentity>(entity =>
            {
                entity.ToTable("CustomerAuthIdentities");
                entity.HasKey(i => i.CustomerAuthIdentityId);
                entity.Property(i => i.Provider).IsRequired().HasMaxLength(30);
                entity.Property(i => i.ProviderSubject).IsRequired().HasMaxLength(255);
                entity.Property(i => i.SecretHash).HasMaxLength(500);
                entity.Property(i => i.ProviderEmail).HasMaxLength(150);
                entity.HasOne(i => i.Customer).WithMany(c => c.Identities).HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(i => new { i.Provider, i.ProviderSubject }).IsUnique();
                entity.HasIndex(i => i.CustomerId);
                entity.ToTable(t => t.HasCheckConstraint("CK_CustomerAuthIdentities_Provider", "[Provider] IN ('google','email_password','phone_otp')"));
            });

            modelBuilder.Entity<CustomerSession>(entity =>
            {
                entity.ToTable("CustomerSessions");
                entity.HasKey(s => s.CustomerSessionId);
                entity.Property(s => s.CustomerSessionId).ValueGeneratedNever();
                entity.Property(s => s.RefreshTokenHash).IsRequired().HasMaxLength(64);
                entity.Property(s => s.Provider).IsRequired().HasMaxLength(30);
                entity.Property(s => s.UserAgent).HasMaxLength(300);
                entity.Property(s => s.IpAddress).HasMaxLength(64);
                entity.HasOne(s => s.Customer).WithMany(c => c.Sessions).HasForeignKey(s => s.CustomerId).OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(s => s.RefreshTokenHash).IsUnique();
                entity.HasIndex(s => new { s.CustomerId, s.RevokedAt });
                entity.HasIndex(s => s.FamilyId);
            });

            modelBuilder.Entity<PaymentTransaction>(entity =>
            {
                entity.ToTable("PaymentTransactions");
                entity.HasKey(t => t.PaymentTransactionId);
                entity.Property(t => t.Type).IsRequired().HasMaxLength(20);
                entity.Property(t => t.Method).IsRequired().HasMaxLength(20);
                entity.Property(t => t.Amount).HasPrecision(18, 2);
                entity.Property(t => t.Currency).IsRequired().HasMaxLength(3);
                entity.Property(t => t.Status).IsRequired().HasMaxLength(20);
                entity.Property(t => t.ProviderReference).HasMaxLength(200);
                entity.Property(t => t.Reason).HasMaxLength(500);
                entity.Property(t => t.Notes).HasMaxLength(500);
                entity.HasOne(t => t.Order).WithMany(o => o.PaymentTransactions).HasForeignKey(t => t.OrderId).OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(t => t.OrderId);
                entity.HasIndex(t => t.ProviderReference);
            });

            modelBuilder.Entity<PaymentEvent>(entity =>
            {
                entity.ToTable("PaymentEvents");
                entity.HasKey(e => e.PaymentEventId);
                entity.Property(e => e.FromStatus).HasMaxLength(30);
                entity.Property(e => e.ToStatus).IsRequired().HasMaxLength(30);
                entity.Property(e => e.Actor).IsRequired().HasMaxLength(50);
                entity.Property(e => e.Details).HasMaxLength(1000);
                entity.HasOne(e => e.Order).WithMany(o => o.PaymentEvents).HasForeignKey(e => e.OrderId).OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(e => new { e.OrderId, e.CreatedAt });
            });

            modelBuilder.Entity<OrderNumberSequence>(entity =>
            {
                entity.ToTable("OrderNumberSequences");
                entity.HasKey(sequence => sequence.WindowId);
                // The window id is computed by the app, never generated by the database.
                entity.Property(sequence => sequence.WindowId).ValueGeneratedNever();
            });

            // OrderItem configuration
            modelBuilder.Entity<OrderItem>(entity =>
            {
                entity.ToTable("OrderItems");
                entity.HasKey(oi => oi.OrderItemId);
                entity.Property(oi => oi.ProductNameAr).IsRequired().HasMaxLength(200);
                entity.Property(oi => oi.ProductNameEn).IsRequired().HasMaxLength(200);
                entity.Property(oi => oi.VariantNameAr).HasMaxLength(100);
                entity.Property(oi => oi.VariantNameEn).HasMaxLength(100);
                entity.Property(oi => oi.UnitPrice).HasPrecision(18, 2);
                entity.Property(oi => oi.TotalPrice).HasPrecision(18, 2);

                entity.HasOne(oi => oi.Order)
                      .WithMany(o => o.Items)
                      .HasForeignKey(oi => oi.OrderId)
                      .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(oi => oi.Product)
                      .WithMany()
                      .HasForeignKey(oi => oi.ProductId)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(oi => oi.Variant)
                      .WithMany()
                      .HasForeignKey(oi => oi.VariantId)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.HasIndex(oi => oi.OrderId)
                    .IncludeProperties(oi => new { oi.ProductId, oi.Quantity });
                entity.HasIndex(oi => new { oi.ProductId, oi.OrderId })
                    .IncludeProperties(oi => oi.Quantity);
            });

            modelBuilder.Entity<OrderItemAddon>(entity =>
            {
                entity.ToTable("OrderItemAddons");
                entity.HasKey(a => a.OrderItemAddonId);
                entity.Property(a => a.NameAr).IsRequired().HasMaxLength(100);
                entity.Property(a => a.NameEn).IsRequired().HasMaxLength(100);
                entity.Property(a => a.Price).HasPrecision(18, 2);
                entity.HasOne(a => a.OrderItem)
                      .WithMany(item => item.Addons)
                      .HasForeignKey(a => a.OrderItemId)
                      .OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(a => a.OrderItemId);
            });

            // User configuration
            modelBuilder.Entity<User>(entity =>
            {
                entity.ToTable("Users");
                entity.HasKey(u => u.UserId);
                entity.Property(u => u.FullName).IsRequired().HasMaxLength(150);
                entity.Property(u => u.Email).IsRequired().HasMaxLength(150);
                entity.Property(u => u.PasswordHash).IsRequired().HasMaxLength(500);
                entity.Property(u => u.PhoneNumber).HasMaxLength(50);
                entity.Property(u => u.PermissionsJson).HasColumnType("nvarchar(max)");

                entity.HasIndex(u => u.Email).IsUnique();
            });

            // SiteSetting configuration
            modelBuilder.Entity<SiteSetting>(entity =>
            {
                entity.ToTable("SiteSettings");
                entity.HasKey(s => s.SettingKey);
                entity.Property(s => s.SettingKey).HasMaxLength(100);
                entity.Property(s => s.SettingValue).IsRequired().HasMaxLength(1000);
                entity.Property(s => s.Description).HasMaxLength(500);
            });

            // Anonymous first-party page analytics. The client session identifier is hashed by the API.
            modelBuilder.Entity<SiteVisit>(entity =>
            {
                entity.ToTable("SiteVisits");
                entity.HasKey(visit => visit.SiteVisitId);
                entity.Property(visit => visit.SessionKeyHash).IsRequired().HasMaxLength(64);
                entity.Property(visit => visit.PagePath).IsRequired().HasMaxLength(200);
                entity.HasIndex(visit => new { visit.VisitedAtUtc, visit.PagePath })
                    .IncludeProperties(visit => visit.SessionKeyHash);
                entity.HasIndex(visit => visit.PagePath);
                entity.HasIndex(visit => new { visit.VisitedAtUtc, visit.SessionKeyHash });
                entity.HasIndex(visit => new { visit.SessionKeyHash, visit.PagePath, visit.VisitedAtUtc });
            });

            // RestaurantReview configuration
            modelBuilder.Entity<RestaurantReview>(entity =>
            {
                entity.ToTable("RestaurantReviews");
                entity.HasKey(r => r.ReviewId);
                entity.Property(r => r.CustomerName).IsRequired().HasMaxLength(150);
                entity.Property(r => r.PhoneNumber).HasMaxLength(30);
                entity.Property(r => r.Comment).IsRequired().HasMaxLength(1000);
                entity.Property(r => r.AvatarUrl).HasMaxLength(500);
                entity.Property(r => r.VideoUrl).HasMaxLength(500);
                entity.Property(r => r.Rating).IsRequired();
            });

            // ProductReview configuration
            modelBuilder.Entity<ProductReview>(entity =>
            {
                entity.ToTable("ProductReviews");
                entity.HasKey(pr => pr.ProductReviewId);
                entity.Property(pr => pr.CustomerName).IsRequired().HasMaxLength(150);
                entity.Property(pr => pr.PhoneNumber).HasMaxLength(30);
                entity.Property(pr => pr.Comment).HasMaxLength(1000);
                entity.Property(pr => pr.Rating).IsRequired();

                entity.HasOne(pr => pr.Product)
                      .WithMany(p => p.Reviews)
                      .HasForeignKey(pr => pr.ProductId)
                      .OnDelete(DeleteBehavior.Cascade);

                entity.HasIndex(pr => pr.ProductId);
                // Cover public catalog rating summaries without scanning the full review table.
                entity.HasIndex(pr => new { pr.ProductId, pr.IsApproved })
                    .IncludeProperties(pr => pr.Rating);
            });
        }
    }
}
