using Microsoft.EntityFrameworkCore;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.Tests;

public class PaymentStateMachineTests
{
    [Theory]
    [InlineData("Pending", "Paid")]
    [InlineData("Pending", "Cancelled")]
    [InlineData("AwaitingPayment", "Paid")]
    [InlineData("AwaitingPayment", "Failed")]
    [InlineData("AwaitingPayment", "Expired")]
    [InlineData("AwaitingPayment", "Cancelled")]
    [InlineData("Failed", "AwaitingPayment")]
    [InlineData("Failed", "Cancelled")]
    [InlineData("Paid", "PartiallyRefunded")]
    [InlineData("Paid", "Refunded")]
    [InlineData("PartiallyRefunded", "PartiallyRefunded")]
    [InlineData("PartiallyRefunded", "Refunded")]
    public void Allowed_changes(string from, string to) => Assert.True(PaymentStateMachine.CanTransition(from, to));

    [Theory]
    [InlineData("Pending", "Refunded")]
    [InlineData("Paid", "Pending")]
    [InlineData("Paid", "Cancelled")]
    [InlineData("Paid", "Expired")]
    [InlineData("Expired", "Paid")]
    [InlineData("Cancelled", "Paid")]
    [InlineData("Refunded", "Paid")]
    [InlineData("Refunded", "PartiallyRefunded")]
    [InlineData("Failed", "Paid")]
    [InlineData("AwaitingPayment", "Refunded")]
    public void Forbidden_changes(string from, string to) => Assert.False(PaymentStateMachine.CanTransition(from, to));
}

public class PaymentServiceTests
{
    private sealed class FakeGateway : ICardPaymentGateway
    {
        public bool IsConfigured => true;
        public List<string> Expired { get; } = new();
        public int Sessions;
        public bool RefundSucceedsAtOnce = true;

        public Task<CardSession> CreateCheckoutAsync(int orderId, string orderNumber, decimal amount, string? customerEmail, DateTime expiresAtUtc, string successUrl, string cancelUrl, CancellationToken cancellationToken) =>
            Task.FromResult(new CardSession($"cs_test_{++Sessions}", "https://checkout.example/" + Sessions));

        public Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken) { Expired.Add(sessionId); return Task.CompletedTask; }

        public Task<CardRefund> RefundAsync(string paymentIntentId, decimal amount, int orderId, string reason, CancellationToken cancellationToken) =>
            Task.FromResult(new CardRefund($"re_{Guid.NewGuid():N}", RefundSucceedsAtOnce, false));
    }

    private sealed class ListQueue : ICustomerNotificationQueue
    {
        public List<CustomerNotice> Items { get; } = new();
        public void Enqueue(CustomerNotice notice) => Items.Add(notice);
        public IAsyncEnumerable<CustomerNotice> ReadAllAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private readonly AppDbContext _db;
    private readonly FakeGateway _gateway = new();
    private readonly ListQueue _queue = new();
    private readonly PaymentService _service;
    private static readonly PaymentActor Staff = PaymentActor.Staff(1);

    public PaymentServiceTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        _service = new PaymentService(_db, [new CashPaymentHandler(), new WhatsAppPaymentHandler(), new CardPaymentHandler(_gateway)], _gateway, _queue);
    }

    private async Task<Order> NewOrderAsync(string method, decimal total = 100m, bool pickup = false)
    {
        var order = new Order { CustomerName = "Test", CustomerPhone = "+971500000000", TotalAmount = total, SubTotal = total, DeliveryFee = 0, PaymentMethod = method, OrderNumber = "1" };
        _service.InitializeNewOrder(order, pickup, PaymentSettings.From(new Dictionary<string, string>()), DateTime.UtcNow);
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return order;
    }

    [Fact]
    public async Task Cash_starts_pending_with_collection_point()
    {
        var delivery = await NewOrderAsync(PaymentMethods.Cash);
        var pickup = await NewOrderAsync(PaymentMethods.Cash, pickup: true);
        Assert.Equal(PaymentStatuses.Pending, delivery.PaymentStatus);
        Assert.Equal(CashCollectionPoints.Driver, delivery.CashCollectionPoint);
        Assert.Equal(CashCollectionPoints.Branch, pickup.CashCollectionPoint);
        Assert.Null(delivery.PaymentExpiresAt);
    }

    [Fact]
    public async Task WhatsApp_confirm_needs_reference_and_exact_amount()
    {
        var order = await NewOrderAsync(PaymentMethods.WhatsApp);
        Assert.False((await _service.ConfirmAsync(order.OrderId, 100m, null, Staff)).Success);
        Assert.False((await _service.ConfirmAsync(order.OrderId, 90m, "TRX1", Staff)).Success);
        var ok = await _service.ConfirmAsync(order.OrderId, 100m, "TRX1", Staff);
        Assert.True(ok.Success);
        Assert.Equal(PaymentStatuses.Paid, ok.Order!.PaymentStatus);
        Assert.Contains(_queue.Items, n => n.Kind == CustomerNoticeKinds.PaymentConfirmed);
    }

    [Fact]
    public async Task Refund_cannot_exceed_what_was_paid()
    {
        var order = await NewOrderAsync(PaymentMethods.Cash);
        await _service.ConfirmAsync(order.OrderId, 100m, null, Staff);

        Assert.False((await _service.RefundAsync(order.OrderId, 100.01m, "too much", Staff)).Success);
        Assert.False((await _service.RefundAsync(order.OrderId, 10m, "  ", Staff)).Success);
        Assert.False((await _service.RefundAsync(order.OrderId, 0m, "zero", Staff)).Success);

        var partial = await _service.RefundAsync(order.OrderId, 40m, "missing item", Staff);
        Assert.Equal(PaymentStatuses.PartiallyRefunded, partial.Order!.PaymentStatus);
        Assert.False((await _service.RefundAsync(order.OrderId, 60.01m, "rest+", Staff)).Success);

        var rest = await _service.RefundAsync(order.OrderId, 60m, "rest", Staff);
        Assert.Equal(PaymentStatuses.Refunded, rest.Order!.PaymentStatus);
        Assert.Equal(100m, rest.Order.AmountRefunded);
        Assert.False((await _service.RefundAsync(order.OrderId, 1m, "again", Staff)).Success);
    }

    [Fact]
    public async Task Refund_on_unpaid_order_is_refused()
    {
        var order = await NewOrderAsync(PaymentMethods.Cash);
        var result = await _service.RefundAsync(order.OrderId, 10m, "no money yet", Staff);
        Assert.False(result.Success);
        Assert.True(result.Conflict);
    }

    [Fact]
    public async Task WhatsApp_refund_needs_reference()
    {
        var order = await NewOrderAsync(PaymentMethods.WhatsApp);
        await _service.ConfirmAsync(order.OrderId, 100m, "TRX1", Staff);
        Assert.False((await _service.RefundAsync(order.OrderId, 10m, "reason", Staff)).Success);
        Assert.True((await _service.RefundAsync(order.OrderId, 10m, "reason", Staff, "TRX-BACK")).Success);
    }

    [Fact]
    public async Task Expiry_job_expires_only_overdue_awaiting_orders()
    {
        var overdue = await NewOrderAsync(PaymentMethods.WhatsApp);
        var fresh = await NewOrderAsync(PaymentMethods.WhatsApp);
        var cash = await NewOrderAsync(PaymentMethods.Cash);

        var count = await _service.ExpireDueAsync(DateTime.UtcNow.AddMinutes(61));
        Assert.Equal(2, count);
        _db.ChangeTracker.Clear();
        Assert.Equal(PaymentStatuses.Expired, (await _db.Orders.FindAsync(overdue.OrderId))!.PaymentStatus);
        Assert.Equal("Cancelled", (await _db.Orders.FindAsync(overdue.OrderId))!.OrderStatus);
        Assert.Equal(PaymentStatuses.Pending, (await _db.Orders.FindAsync(cash.OrderId))!.PaymentStatus);
        Assert.Contains(_queue.Items, n => n.Kind == CustomerNoticeKinds.PaymentExpired && n.OrderId == fresh.OrderId);

        Assert.Equal(0, await _service.ExpireDueAsync(DateTime.UtcNow.AddMinutes(61)));
    }

    [Fact]
    public async Task Expiry_job_ignores_orders_still_in_time()
    {
        await NewOrderAsync(PaymentMethods.WhatsApp);
        Assert.Equal(0, await _service.ExpireDueAsync(DateTime.UtcNow.AddMinutes(30)));
    }

    [Fact]
    public async Task Extend_is_allowed_once()
    {
        var order = await NewOrderAsync(PaymentMethods.WhatsApp);
        Assert.True((await _service.ExtendAsync(order.OrderId, 30, Staff)).Success);
        _db.ChangeTracker.Clear();
        Assert.False((await _service.ExtendAsync(order.OrderId, 30, Staff)).Success);
    }

    [Fact]
    public async Task Card_checkout_paid_by_webhook_and_duplicate_ignored()
    {
        var order = await NewOrderAsync(PaymentMethods.Card);
        var start = await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        Assert.True(start.Success);
        Assert.NotNull(start.RedirectUrl);
        _db.ChangeTracker.Clear();

        var paid = await _service.CompleteCardCheckoutAsync("cs_test_1", "pi_1", 100m);
        Assert.Equal(PaymentStatuses.Paid, paid.Order!.PaymentStatus);
        _db.ChangeTracker.Clear();

        var again = await _service.CompleteCardCheckoutAsync("cs_test_1", "pi_1", 100m);
        Assert.True(again.Success);
        _db.ChangeTracker.Clear();
        var saved = await _db.Orders.FindAsync(order.OrderId);
        Assert.Equal(100m, saved!.AmountPaid);
        Assert.Single(_db.PaymentTransactions.Where(t => t.OrderId == order.OrderId && t.Status == PaymentTransactionStatuses.Succeeded));
    }

    [Fact]
    public async Task Card_new_checkout_closes_the_old_one()
    {
        var order = await NewOrderAsync(PaymentMethods.Card);
        await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        _db.ChangeTracker.Clear();
        await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        Assert.Contains("cs_test_1", _gateway.Expired);
    }

    [Fact]
    public async Task Card_wrong_amount_is_not_marked_paid()
    {
        var order = await NewOrderAsync(PaymentMethods.Card);
        await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        _db.ChangeTracker.Clear();
        Assert.False((await _service.CompleteCardCheckoutAsync("cs_test_1", "pi_1", 1m)).Success);
    }

    [Fact]
    public async Task Card_partial_then_pending_refund_limits_and_webhook_completion()
    {
        var order = await NewOrderAsync(PaymentMethods.Card);
        await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        _db.ChangeTracker.Clear();
        await _service.CompleteCardCheckoutAsync("cs_test_1", "pi_1", 100m);
        _db.ChangeTracker.Clear();

        var partial = await _service.RefundAsync(order.OrderId, 30m, "partial", Staff);
        Assert.Equal(PaymentStatuses.PartiallyRefunded, partial.Order!.PaymentStatus);
        _db.ChangeTracker.Clear();

        _gateway.RefundSucceedsAtOnce = false;
        var pending = await _service.RefundAsync(order.OrderId, 70m, "rest", Staff);
        Assert.True(pending.Success);
        Assert.Equal(30m, pending.Order!.AmountRefunded); // not counted until the webhook confirms
        _db.ChangeTracker.Clear();
        Assert.Equal(0m, await _service.RefundableAsync(order.OrderId)); // pending refund reserves the money

        var refundId = _db.PaymentTransactions.Single(t => t.Type == PaymentTransactionTypes.Refund && t.Status == PaymentTransactionStatuses.Pending).ProviderReference!;
        var done = await _service.CompleteCardRefundAsync(refundId, succeeded: true, failed: false);
        Assert.Equal(PaymentStatuses.Refunded, done.Order!.PaymentStatus);
        Assert.Equal(100m, done.Order.AmountRefunded);
        _db.ChangeTracker.Clear();

        var duplicate = await _service.CompleteCardRefundAsync(refundId, succeeded: true, failed: false);
        Assert.Equal(100m, duplicate.Order!.AmountRefunded);
    }

    [Fact]
    public async Task Card_paid_after_expiry_is_refunded_automatically()
    {
        var order = await NewOrderAsync(PaymentMethods.Card);
        await _service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        _db.ChangeTracker.Clear();
        await _service.ExpireDueAsync(DateTime.UtcNow.AddHours(2));
        _db.ChangeTracker.Clear();

        var late = await _service.CompleteCardCheckoutAsync("cs_test_1", "pi_late", 100m);
        Assert.True(late.Success);
        Assert.Equal(PaymentStatuses.Expired, late.Order!.PaymentStatus);
        Assert.Equal(100m, late.Order.AmountPaid);
        Assert.Equal(100m, late.Order.AmountRefunded);
    }

    [Fact]
    public async Task No_show_cancels_cash_order_and_is_counted()
    {
        var order = await NewOrderAsync(PaymentMethods.Cash);
        var result = await _service.MarkNoShowAsync(order.OrderId, null, Staff);
        Assert.Equal(PaymentStatuses.Cancelled, result.Order!.PaymentStatus);
        Assert.Equal(1, await _service.CountRecentNoShowsAsync("+971500000000", 90));
    }

    [Fact]
    public void Vat_is_extracted_from_inclusive_total() => Assert.Equal(4.76m, PaymentService.VatIncluded(100m, 5m));
}
