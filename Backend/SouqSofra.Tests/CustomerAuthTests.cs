using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.CustomerAuth;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.Tests;

public class CustomerAuthTests
{
    /// <summary>A provider that "verifies" whatever identity the test hands it.</summary>
    private sealed class FakeProvider(string provider) : ICustomerAuthProvider
    {
        public string Provider => provider;
        public bool IsEnabled => true;
        public Task<VerifiedIdentity> VerifyAsync(CustomerAuthCredential credential, CancellationToken cancellationToken) =>
            Task.FromResult(((FakeCredential)credential).Identity);
    }

    private sealed record FakeCredential(VerifiedIdentity Identity) : CustomerAuthCredential(Identity.Provider);

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static CustomerAccountService Accounts(AppDbContext db) =>
        new(db, [new FakeProvider(CustomerAuthProviders.Google), new FakeProvider(CustomerAuthProviders.PhoneOtp)]);

    private static VerifiedIdentity Google(string sub, string email, bool verified = true) =>
        new(CustomerAuthProviders.Google, sub, email, verified, null, false, "Test User", null);

    [Fact]
    public async Task First_google_sign_in_creates_customer_then_returning_sign_in_reuses_it()
    {
        using var db = NewDb();
        var first = await Accounts(db).SignInAsync(new FakeCredential(Google("g-1", "a@example.com")), default);
        var again = await Accounts(db).SignInAsync(new FakeCredential(Google("g-1", "a@example.com")), default);

        Assert.True(first.IsNewCustomer);
        Assert.False(again.IsNewCustomer);
        Assert.Equal(first.Customer.CustomerId, again.Customer.CustomerId);
        Assert.Equal(1, await db.Customers.CountAsync());
        Assert.Equal(1, await db.CustomerAuthIdentities.CountAsync());
    }

    [Fact]
    public async Task New_method_with_same_verified_email_links_instead_of_duplicating()
    {
        using var db = NewDb();
        var existing = new Customer { FullName = "Existing", Email = "a@example.com", EmailVerified = true };
        db.Customers.Add(existing);
        await db.SaveChangesAsync();

        var result = await Accounts(db).SignInAsync(new FakeCredential(Google("g-2", "a@example.com")), default);

        Assert.False(result.IsNewCustomer);
        Assert.True(result.LinkedNewMethod);
        Assert.Equal(existing.CustomerId, result.Customer.CustomerId);
        Assert.Equal(1, await db.Customers.CountAsync());
    }

    [Fact]
    public async Task Unverified_email_never_links_to_an_existing_account()
    {
        using var db = NewDb();
        db.Customers.Add(new Customer { FullName = "Victim", Email = "a@example.com", EmailVerified = true });
        await db.SaveChangesAsync();
        var phoneIdentity = new VerifiedIdentity(CustomerAuthProviders.PhoneOtp, "+971500000000", null, false, "+971500000000", true, "Other", null);

        var result = await Accounts(db).SignInAsync(new FakeCredential(phoneIdentity), default);

        Assert.True(result.IsNewCustomer);
        Assert.Equal(2, await db.Customers.CountAsync());
    }

    [Fact]
    public async Task Disabled_customer_cannot_sign_in()
    {
        using var db = NewDb();
        await Accounts(db).SignInAsync(new FakeCredential(Google("g-3", "b@example.com")), default);
        (await db.Customers.SingleAsync()).IsActive = false;
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<CustomerAuthException>(() => Accounts(db).SignInAsync(new FakeCredential(Google("g-3", "b@example.com")), default));
        Assert.Equal(CustomerAuthErrors.AccountDisabled, ex.Code);
    }

    [Fact]
    public async Task Refresh_rotates_and_replaying_an_old_token_revokes_the_family()
    {
        using var db = NewDb();
        var sessions = new CustomerSessionService(db, Options.Create(new CustomerAuthOptions()));
        var customer = (await Accounts(db).SignInAsync(new FakeCredential(Google("g-4", "c@example.com")), default)).Customer;

        var first = await sessions.CreateAsync(customer, CustomerAuthProviders.Google, null, null, default);
        var rotated = await sessions.RotateAsync(first.RefreshToken, null, null, default);
        Assert.Equal(RefreshOutcome.Rotated, rotated.Outcome);
        Assert.NotEqual(first.RefreshToken, rotated.Issued!.RefreshToken);
        Assert.DoesNotContain(db.CustomerSessions, s => s.RefreshTokenHash == first.RefreshToken); // only hashes are stored

        var replay = await sessions.RotateAsync(first.RefreshToken, null, null, default);
        Assert.Equal(RefreshOutcome.ReuseDetected, replay.Outcome);
        Assert.False(await sessions.IsActiveAsync(rotated.Issued.Session.CustomerSessionId, default));
        Assert.Equal(RefreshOutcome.Invalid, (await sessions.RotateAsync(rotated.Issued.RefreshToken, null, null, default)).Outcome);
    }

    [Fact]
    public async Task Logout_revokes_session()
    {
        using var db = NewDb();
        var sessions = new CustomerSessionService(db, Options.Create(new CustomerAuthOptions()));
        var customer = (await Accounts(db).SignInAsync(new FakeCredential(Google("g-5", "d@example.com")), default)).Customer;
        var issued = await sessions.CreateAsync(customer, CustomerAuthProviders.Google, null, null, default);

        await sessions.RevokeAsync(issued.RefreshToken, default);

        Assert.False(await sessions.IsActiveAsync(issued.Session.CustomerSessionId, default));
        Assert.Equal(RefreshOutcome.Invalid, (await sessions.RotateAsync(issued.RefreshToken, null, null, default)).Outcome);
    }
}
