using Microsoft.EntityFrameworkCore;
using SouqSofra.API.Controllers;
using SouqSofra.API.Services;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.Tests;

public class CustomerOrderActionTests
{
    private static Order Card(string paymentStatus, decimal paid = 0, DateTime? confirmed = null, string orderStatus = "Pending") => new()
    {
        PaymentMethod = PaymentMethods.Card, PaymentStatus = paymentStatus, AmountPaid = paid, WhatsAppConfirmedAt = confirmed, OrderStatus = orderStatus
    };

    [Fact]
    public void Paid_unconfirmed_card_order_can_be_confirmed_or_cancelled()
    {
        var a = CustomerOrdersController.ActionsFor(Card(PaymentStatuses.Paid, 100), true);
        Assert.True(a.NeedsConfirmation);
        Assert.True(a.CanCancel);
        Assert.False(a.PaymentProblem);
    }

    [Fact]
    public void Confirmed_card_order_can_no_longer_be_cancelled_by_the_customer()
    {
        var a = CustomerOrdersController.ActionsFor(Card(PaymentStatuses.Paid, 100, DateTime.UtcNow), true);
        Assert.False(a.NeedsConfirmation);
        Assert.False(a.CanCancel);
    }

    [Fact]
    public void Unpaid_card_order_offers_retry_change_and_cancel_but_not_confirmation()
    {
        var a = CustomerOrdersController.ActionsFor(Card(PaymentStatuses.AwaitingPayment), true);
        Assert.True(a.PaymentProblem);
        Assert.True(a.CanRetryPayment);
        Assert.True(a.CanChangePaymentMethod);
        Assert.True(a.CanCancel);
        Assert.False(a.NeedsConfirmation);
        Assert.False(CustomerOrdersController.ActionsFor(Card(PaymentStatuses.Failed), false).CanRetryPayment);
    }

    [Fact]
    public void Kitchen_started_or_cash_orders_are_not_customer_cancellable()
    {
        Assert.False(CustomerOrdersController.ActionsFor(Card(PaymentStatuses.Paid, 100, orderStatus: "Preparing"), true).CanCancel);
        var cash = CustomerOrdersController.ActionsFor(new Order { PaymentMethod = PaymentMethods.Cash, PaymentStatus = PaymentStatuses.Pending, OrderStatus = "Pending" }, true);
        Assert.True(cash.NeedsConfirmation);
        Assert.False(cash.CanCancel);
    }
}

public class WhatsAppOrderMessageTests
{
    private static Order Sample(string method, string deliveryType, decimal paid = 0) => new()
    {
        OrderId = 7, OrderNumber = "12", CustomerName = "Ali", CustomerPhone = "+971500000000", DeliveryAddress = "Dubai", DeliveryType = deliveryType,
        PaymentMethod = method, CashCollectionPoint = method == PaymentMethods.Cash ? (deliveryType == "pickup" ? CashCollectionPoints.Branch : CashCollectionPoints.Driver) : null,
        SubTotal = 50, TotalAmount = 50, AmountPaid = paid,
        Items = [new OrderItem { ProductNameAr = "شاورما", ProductNameEn = "Shawarma", Quantity = 2, TotalPrice = 50 }]
    };

    [Fact]
    public void Cash_messages_state_cash_and_fulfillment_type()
    {
        Assert.Contains("Cash payment - Cash at restaurant (pickup)", WhatsAppOrderMessage.Build(Sample(PaymentMethods.Cash, "pickup"), true));
        Assert.Contains("Cash payment - Cash on delivery", WhatsAppOrderMessage.Build(Sample(PaymentMethods.Cash, "delivery"), true));
    }

    [Fact]
    public void Account_name_is_included_and_a_different_recipient_is_kept()
    {
        var message = WhatsAppOrderMessage.Build(Sample(PaymentMethods.Card, "delivery", 50), true, accountName: "Sara Ahmed");
        Assert.Contains("Customer name: Sara Ahmed", message);
        Assert.Contains("Recipient name: Ali", message);
        Assert.Contains("Card - paid online", message);
    }

    [Fact]
    public void Payment_issue_message_has_order_details_and_problem()
    {
        var message = WhatsAppOrderMessage.Build(Sample(PaymentMethods.Card, "delivery"), true, WhatsAppPurpose.PaymentIssue, "Sara", "session_error");
        Assert.Contains("Payment problem", message);
        Assert.Contains("Shawarma × 2", message);
        Assert.Contains("could not be opened", message);
        // Unknown issue codes never pass through as text.
        Assert.Contains("I had a problem while paying", WhatsAppOrderMessage.Build(Sample(PaymentMethods.Card, "delivery"), true, WhatsAppPurpose.PaymentIssue, "Sara", "<script>"));
    }
}

public class ChangePaymentMethodTests
{
    private sealed class Gateway : ICardPaymentGateway
    {
        public bool IsConfigured => true;
        public List<string> Expired { get; } = new();
        public Task<CardSession> CreateCheckoutAsync(int orderId, string orderNumber, decimal amount, string? customerEmail, DateTime expiresAtUtc, string successUrl, string cancelUrl, CancellationToken cancellationToken) =>
            Task.FromResult(new CardSession("cs_1", "https://checkout.example/1"));
        public Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken) { Expired.Add(sessionId); return Task.CompletedTask; }
        public Task<CardRefund> RefundAsync(string paymentIntentId, decimal amount, int orderId, string reason, CancellationToken cancellationToken) =>
            Task.FromResult(new CardRefund("re_1", true, false));
    }

    private sealed class Queue : ICustomerNotificationQueue
    {
        public void Enqueue(CustomerNotice notice) { }
        public IAsyncEnumerable<CustomerNotice> ReadAllAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Unpaid_card_order_switches_to_cash_and_closes_open_checkout()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var gateway = new Gateway();
        var service = new PaymentService(db, [new CashPaymentHandler(), new WhatsAppPaymentHandler(), new CardPaymentHandler(gateway)], gateway, new Queue());
        var order = new Order { CustomerName = "T", CustomerPhone = "+971500000000", TotalAmount = 80, SubTotal = 80, PaymentMethod = PaymentMethods.Card, OrderNumber = "1", DeliveryType = "pickup" };
        service.InitializeNewOrder(order, true, PaymentSettings.From(new Dictionary<string, string>()), DateTime.UtcNow);
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        await service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);

        var result = await service.ChangeCardOrderMethodAsync(order.OrderId, PaymentMethods.Cash, PaymentActor.Customer);

        Assert.True(result.Success);
        Assert.Equal(PaymentMethods.Cash, result.Order!.PaymentMethod);
        Assert.Equal(PaymentStatuses.Pending, result.Order.PaymentStatus);
        Assert.Equal(CashCollectionPoints.Branch, result.Order.CashCollectionPoint);
        Assert.Contains("cs_1", gateway.Expired);
        Assert.False((await service.ChangeCardOrderMethodAsync(order.OrderId, PaymentMethods.WhatsApp, PaymentActor.Customer)).Success); // no longer a card order
    }
}

public class CardReconciliationTests
{
    private sealed class Gateway : ICardPaymentGateway
    {
        public bool IsConfigured => true;
        public CardCheckoutState? State { get; set; }
        public int Lookups;
        public Task<CardSession> CreateCheckoutAsync(int orderId, string orderNumber, decimal amount, string? customerEmail, DateTime expiresAtUtc, string successUrl, string cancelUrl, CancellationToken cancellationToken) =>
            Task.FromResult(new CardSession($"cs_{orderId}", "https://checkout.example"));
        public Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<CardRefund> RefundAsync(string paymentIntentId, decimal amount, int orderId, string reason, CancellationToken cancellationToken) =>
            Task.FromResult(new CardRefund("re_1", true, false));
        public Task<CardCheckoutState?> GetCheckoutStateAsync(string sessionId, CancellationToken cancellationToken) { Lookups++; return Task.FromResult(State); }
    }

    private sealed class Queue : ICustomerNotificationQueue
    {
        public void Enqueue(CustomerNotice notice) { }
        public IAsyncEnumerable<CustomerNotice> ReadAllAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static async Task<(AppDbContext Db, PaymentService Service, Gateway Gateway, Order Order)> CardOrderWithOpenCheckoutAsync()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var gateway = new Gateway();
        var service = new PaymentService(db, [new CashPaymentHandler(), new WhatsAppPaymentHandler(), new CardPaymentHandler(gateway)], gateway, new Queue());
        var order = new Order { CustomerName = "T", CustomerPhone = "+971500000000", TotalAmount = 80, SubTotal = 80, PaymentMethod = PaymentMethods.Card, OrderNumber = "1" };
        service.InitializeNewOrder(order, false, PaymentSettings.From(new Dictionary<string, string>()), DateTime.UtcNow);
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        await service.StartCardCheckoutAsync(order.OrderId, "s", "c", PaymentActor.Customer);
        db.ChangeTracker.Clear();
        return (db, service, gateway, order);
    }

    [Fact]
    public async Task Paid_checkout_without_webhook_is_applied_once()
    {
        var (db, service, gateway, order) = await CardOrderWithOpenCheckoutAsync();
        gateway.State = new CardCheckoutState(true, false, "pi_1", 80);

        Assert.Equal(1, await service.ReconcileCardCheckoutsAsync(order.OrderId, TimeSpan.Zero));
        Assert.Equal(0, await service.ReconcileCardCheckoutsAsync(order.OrderId, TimeSpan.Zero)); // nothing left open

        var saved = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal(PaymentStatuses.Paid, saved.PaymentStatus);
        Assert.Equal(80, saved.AmountPaid);
    }

    [Fact]
    public async Task Unpaid_open_checkout_is_left_alone_and_young_checkouts_are_skipped_by_the_job()
    {
        var (db, service, gateway, order) = await CardOrderWithOpenCheckoutAsync();
        gateway.State = new CardCheckoutState(false, false, null, 80);

        Assert.Equal(0, await service.ReconcileCardCheckoutsAsync(null, TimeSpan.FromMinutes(1)));
        Assert.Equal(0, gateway.Lookups); // opened seconds ago: the background job waits for the webhook first
        Assert.Equal(0, await service.ReconcileCardCheckoutsAsync(order.OrderId, TimeSpan.Zero));
        Assert.Equal(PaymentStatuses.AwaitingPayment, (await db.Orders.AsNoTracking().SingleAsync()).PaymentStatus);
    }

    [Fact]
    public async Task Reconciling_before_expiry_saves_a_paid_order_from_being_cancelled()
    {
        var (db, service, gateway, order) = await CardOrderWithOpenCheckoutAsync();
        gateway.State = new CardCheckoutState(true, false, "pi_2", 80);

        // What the background job does each minute: reconcile, then expire due orders.
        await service.ReconcileCardCheckoutsAsync(null, TimeSpan.Zero);
        var expired = await service.ExpireDueAsync(DateTime.UtcNow.AddHours(2));

        Assert.Equal(0, expired);
        Assert.Equal(PaymentStatuses.Paid, (await db.Orders.AsNoTracking().SingleAsync()).PaymentStatus);
    }
}
