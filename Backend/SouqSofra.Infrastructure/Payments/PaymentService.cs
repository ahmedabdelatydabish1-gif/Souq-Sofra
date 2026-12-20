using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.Infrastructure.Payments
{
    public sealed record PaymentResult(bool Success, string? Error = null, Order? Order = null, bool Conflict = false, string? RedirectUrl = null)
    {
        public static PaymentResult Ok(Order order) => new(true, null, order);
        public static PaymentResult Fail(string error, bool conflict = false) => new(false, error, null, conflict);
    }

    /// <summary>Who performed a payment action: a staff user, or "provider" / "system" / "customer".</summary>
    public sealed record PaymentActor(string Name, int? UserId = null)
    {
        public static readonly PaymentActor System = new("system");
        public static readonly PaymentActor Provider = new("provider");
        public static readonly PaymentActor Customer = new("customer");
        public static PaymentActor Staff(int userId) => new(userId.ToString(global::System.Globalization.CultureInfo.InvariantCulture), userId);
    }

    public interface IPaymentService
    {
        IPaymentMethodHandler Handler(string method);

        /// <summary>Sets the starting payment fields on a new, unsaved order and logs the first event.</summary>
        void InitializeNewOrder(Order order, bool isPickup, PaymentSettings settings, DateTime now);

        Task<PaymentResult> ConfirmAsync(int orderId, decimal amount, string? reference, PaymentActor actor, string? notes = null, CancellationToken cancellationToken = default);
        Task<PaymentResult> FailAsync(int orderId, string reason, PaymentActor actor, CancellationToken cancellationToken = default);
        Task<PaymentResult> RetryAsync(int orderId, PaymentActor actor, CancellationToken cancellationToken = default);

        /// <summary>Cancels payment. If money was received, refunds the remaining amount first.</summary>
        Task<PaymentResult> CancelAsync(int orderId, string reason, PaymentActor actor, string? refundReference = null, CancellationToken cancellationToken = default);

        Task<PaymentResult> RefundAsync(int orderId, decimal amount, string reason, PaymentActor actor, string? reference = null, CancellationToken cancellationToken = default);

        /// <summary>Gives the customer more time to pay. Allowed once per order.</summary>
        Task<PaymentResult> ExtendAsync(int orderId, int minutes, PaymentActor actor, CancellationToken cancellationToken = default);

        /// <summary>Cash customer never paid or collected: cancels payment and order, and flags the phone number.</summary>
        Task<PaymentResult> MarkNoShowAsync(int orderId, string? notes, PaymentActor actor, CancellationToken cancellationToken = default);

        /// <summary>No-shows recorded for this phone number in the last <paramref name="days"/> days.</summary>
        Task<int> CountRecentNoShowsAsync(string customerPhone, int days, CancellationToken cancellationToken = default);

        /// <summary>Expires unpaid orders whose time is up. Returns how many were expired.</summary>
        Task<int> ExpireDueAsync(DateTime now, CancellationToken cancellationToken = default);

        // ---------- Card (provider) ----------

        /// <summary>Opens a provider checkout for a card order (also from Failed, as a retry). Returns the page URL in <see cref="PaymentResult.RedirectUrl"/>.</summary>
        Task<PaymentResult> StartCardCheckoutAsync(int orderId, string successUrl, string cancelUrl, PaymentActor actor, CancellationToken cancellationToken = default);

        /// <summary>Webhook: the provider says a checkout was paid. Safe to call more than once.</summary>
        Task<PaymentResult> CompleteCardCheckoutAsync(string sessionId, string? paymentIntentId, decimal amount, CancellationToken cancellationToken = default);

        /// <summary>Webhook: a checkout ended unpaid at the provider.</summary>
        Task<PaymentResult> CardCheckoutEndedAsync(string sessionId, CancellationToken cancellationToken = default);

        /// <summary>Webhook: a provider refund finished. Safe to call more than once.</summary>
        Task<PaymentResult> CompleteCardRefundAsync(string refundId, bool succeeded, bool failed, CancellationToken cancellationToken = default);

        /// <summary>Money received but not yet refunded, minus refunds still being processed.</summary>
        Task<decimal> RefundableAsync(int orderId, CancellationToken cancellationToken = default);
        /// <summary>
        /// Customer switches an unpaid card order (awaiting payment or failed) to Cash or WhatsApp. Closes any open
        /// card checkout first. Business rules (method enabled, cash limit, no-shows) are checked by the caller.
        /// </summary>
        Task<PaymentResult> ChangeCardOrderMethodAsync(int orderId, string newMethod, PaymentActor actor, CancellationToken cancellationToken = default);

        /// <summary>
        /// Safety net for lost webhooks: asks the provider about open card checkouts and applies the result through the
        /// same code as the webhook (so a payment is never counted twice). With <paramref name="orderId"/>, checks that
        /// order now; without it, checks checkouts open for at least <paramref name="minAge"/>. Returns payments applied.
        /// </summary>
        Task<int> ReconcileCardCheckoutsAsync(int? orderId, TimeSpan minAge, CancellationToken cancellationToken = default);
    }

    public sealed class PaymentService : IPaymentService
    {
        private readonly AppDbContext _context;
        private readonly IReadOnlyDictionary<string, IPaymentMethodHandler> _handlers;
        private readonly ICardPaymentGateway _gateway;
        private readonly ICustomerNotificationQueue _notifications;
        /// <summary>Messages for the customer, sent only once the change that caused them is saved.</summary>
        private readonly List<CustomerNotice> _pendingNotices = new();

        public PaymentService(AppDbContext context, IEnumerable<IPaymentMethodHandler> handlers, ICardPaymentGateway gateway, ICustomerNotificationQueue notifications)
        {
            _context = context;
            _handlers = handlers.ToDictionary(handler => handler.Method, StringComparer.Ordinal);
            _gateway = gateway;
            _notifications = notifications;
        }

        public IPaymentMethodHandler Handler(string method) =>
            _handlers.TryGetValue(method, out var handler) ? handler : throw new InvalidOperationException($"No payment handler for '{method}'.");

        public void InitializeNewOrder(Order order, bool isPickup, PaymentSettings settings, DateTime now)
        {
            var handler = Handler(order.PaymentMethod);
            order.PaymentStatus = handler.InitialStatus;
            order.PaymentExpiresAt = handler.GetExpiry(now, settings);
            order.CashCollectionPoint = order.PaymentMethod == PaymentMethods.Cash
                ? (isPickup ? CashCollectionPoints.Branch : CashCollectionPoints.Driver)
                : null;
            order.VatAmount = VatIncluded(order.TotalAmount, settings.VatPercent);
            order.ViewToken = NewViewToken();
            order.PaymentEvents.Add(new PaymentEvent
            {
                FromStatus = null,
                ToStatus = order.PaymentStatus,
                Actor = PaymentActor.Customer.Name,
                Details = $"Order created with {order.PaymentMethod}",
                CreatedAt = now
            });
        }

        public async Task<PaymentResult> ConfirmAsync(int orderId, decimal amount, string? reference, PaymentActor actor, string? notes = null, CancellationToken cancellationToken = default)
        {
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (!PaymentStateMachine.CanTransition(order.PaymentStatus, PaymentStatuses.Paid))
                return PaymentResult.Fail($"لا يمكن تأكيد الدفع لطلب حالته {order.PaymentStatus}.", conflict: true);
            if (Handler(order.PaymentMethod).RequiresReferenceOnConfirm && string.IsNullOrWhiteSpace(reference))
                return PaymentResult.Fail("مرجع الدفع مطلوب لتأكيد هذا الطلب.");
            if (amount != order.TotalAmount)
                return PaymentResult.Fail($"المبلغ المستلم ({amount}) لا يطابق إجمالي الطلب ({order.TotalAmount}).");

            var now = DateTime.UtcNow;
            order.PaymentTransactions.Add(new PaymentTransaction
            {
                Type = PaymentTransactionTypes.Charge,
                Method = order.PaymentMethod,
                Amount = amount,
                Status = PaymentTransactionStatuses.Succeeded,
                ProviderReference = Trim(reference, 200),
                ProcessedByUserId = actor.UserId,
                Notes = Trim(notes, 500),
                CreatedAt = now
            });
            order.AmountPaid = amount;
            order.PaidAt = now;
            order.PaymentExpiresAt = null;
            order.ReceiptIssuedAt ??= now;
            Transition(order, PaymentStatuses.Paid, actor, reference == null ? null : $"Reference {reference}", now);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> FailAsync(int orderId, string reason, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (!PaymentStateMachine.CanTransition(order.PaymentStatus, PaymentStatuses.Failed))
                return PaymentResult.Fail($"لا يمكن رفض الدفع لطلب حالته {order.PaymentStatus}.", conflict: true);

            var now = DateTime.UtcNow;
            order.PaymentExpiresAt = null;
            Transition(order, PaymentStatuses.Failed, actor, reason, now);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> RetryAsync(int orderId, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (!PaymentStateMachine.CanTransition(order.PaymentStatus, PaymentStatuses.AwaitingPayment))
                return PaymentResult.Fail($"لا يمكن إعادة محاولة الدفع لطلب حالته {order.PaymentStatus}.", conflict: true);

            var now = DateTime.UtcNow;
            var settings = await LoadSettingsAsync(cancellationToken);
            order.PaymentExpiresAt = Handler(order.PaymentMethod).GetExpiry(now, settings);
            Transition(order, PaymentStatuses.AwaitingPayment, actor, "Retry", now);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> CancelAsync(int orderId, string reason, PaymentActor actor, string? refundReference = null, CancellationToken cancellationToken = default)
        {
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");

            if (PaymentStateMachine.HoldsMoney(order.PaymentStatus))
            {
                var remaining = order.AmountPaid - order.AmountRefunded;
                return remaining <= 0
                    ? PaymentResult.Ok(order)
                    : await RefundAsync(orderId, remaining, reason, actor, refundReference, cancellationToken);
            }

            if (order.PaymentStatus is PaymentStatuses.Cancelled or PaymentStatuses.Expired or PaymentStatuses.Refunded)
                return PaymentResult.Ok(order);
            if (!PaymentStateMachine.CanTransition(order.PaymentStatus, PaymentStatuses.Cancelled))
                return PaymentResult.Fail($"لا يمكن إلغاء الدفع لطلب حالته {order.PaymentStatus}.", conflict: true);

            order.PaymentExpiresAt = null;
            Transition(order, PaymentStatuses.Cancelled, actor, reason, DateTime.UtcNow);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> RefundAsync(int orderId, decimal amount, string reason, PaymentActor actor, string? reference = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(reason)) return PaymentResult.Fail("سبب الاسترداد مطلوب.");
            if (amount <= 0) return PaymentResult.Fail("مبلغ الاسترداد يجب أن يكون أكبر من صفر.");

            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (!PaymentStateMachine.HoldsMoney(order.PaymentStatus))
                return PaymentResult.Fail($"لا يمكن الاسترداد لطلب حالته {order.PaymentStatus}.", conflict: true);

            var refundable = await RefundableAsync(orderId, cancellationToken);
            if (amount > refundable)
                return PaymentResult.Fail($"أقصى مبلغ يمكن استرداده هو {refundable}.");

            if (order.PaymentMethod == PaymentMethods.Card)
            {
                // Card refunds go back to the original payment; staff do not type a reference.
                reference = await _context.PaymentTransactions
                    .Where(t => t.OrderId == orderId && t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Succeeded)
                    .OrderByDescending(t => t.CreatedAt)
                    .Select(t => t.ProviderReference)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            var outcome = await Handler(order.PaymentMethod).RefundAsync(order, amount, reference, cancellationToken);
            if (!outcome.Accepted) return PaymentResult.Fail(outcome.Error ?? "تعذر تنفيذ الاسترداد.");

            var now = DateTime.UtcNow;
            order.PaymentTransactions.Add(new PaymentTransaction
            {
                Type = PaymentTransactionTypes.Refund,
                Method = order.PaymentMethod,
                Amount = amount,
                Status = outcome.TransactionStatus,
                ProviderReference = Trim(outcome.ProviderReference ?? reference, 200),
                ProcessedByUserId = actor.UserId,
                Reason = Trim(reason, 500),
                CreatedAt = now
            });

            // A provider refund that is still pending changes the totals only when its webhook succeeds (Phase 2.1).
            if (outcome.TransactionStatus == PaymentTransactionStatuses.Succeeded)
            {
                order.AmountRefunded += amount;
                var target = order.AmountRefunded >= order.AmountPaid ? PaymentStatuses.Refunded : PaymentStatuses.PartiallyRefunded;
                Transition(order, target, actor, $"Refund {amount}: {reason}", now);
            }
            else
            {
                AddEvent(order, order.PaymentStatus, actor, $"Refund {amount} requested: {reason}", now);
            }

            return await SaveAsync(order, cancellationToken);
        }

        public const string ExtendedMarker = "Payment time extended";
        public const string NoShowMarker = "No-show";

        public async Task<PaymentResult> ExtendAsync(int orderId, int minutes, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            if (minutes is < 5 or > 24 * 60) return PaymentResult.Fail("مدة التمديد يجب أن تكون بين 5 دقائق و24 ساعة.");
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (order.PaymentStatus != PaymentStatuses.AwaitingPayment)
                return PaymentResult.Fail("يمكن تمديد المهلة فقط لطلب ينتظر الدفع.", conflict: true);
            var alreadyExtended = await _context.PaymentEvents.AnyAsync(e => e.OrderId == orderId && e.Details != null && e.Details.StartsWith(ExtendedMarker), cancellationToken);
            if (alreadyExtended) return PaymentResult.Fail("تم تمديد مهلة هذا الطلب من قبل. التمديد مسموح مرة واحدة فقط.", conflict: true);

            var now = DateTime.UtcNow;
            var from = order.PaymentExpiresAt is { } current && current > now ? current : now;
            order.PaymentExpiresAt = from.AddMinutes(minutes);
            AddEvent(order, order.PaymentStatus, actor, $"{ExtendedMarker} by {minutes} min", now);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> MarkNoShowAsync(int orderId, string? notes, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            var order = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (order.PaymentMethod != PaymentMethods.Cash || order.PaymentStatus != PaymentStatuses.Pending)
                return PaymentResult.Fail("تسجيل عدم الحضور متاح فقط لطلبات الدفع النقدي غير المحصّلة.", conflict: true);

            var now = DateTime.UtcNow;
            Transition(order, PaymentStatuses.Cancelled, actor, string.IsNullOrWhiteSpace(notes) ? NoShowMarker : $"{NoShowMarker}: {notes}", now);
            if (order.OrderStatus != "Cancelled")
                _context.OrderStatusHistory.Add(new OrderStatusHistory { OrderId = order.OrderId, Status = "Cancelled", ChangedAt = now });
            order.OrderStatus = "Cancelled";
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<int> CountRecentNoShowsAsync(string customerPhone, int days, CancellationToken cancellationToken = default)
        {
            var since = DateTime.UtcNow.AddDays(-days);
            return await _context.PaymentEvents
                .Where(e => e.CreatedAt >= since && e.Details != null && e.Details.StartsWith(NoShowMarker) && e.Order!.CustomerPhone == customerPhone)
                .Select(e => e.OrderId)
                .Distinct()
                .CountAsync(cancellationToken);
        }

        public async Task<int> ExpireDueAsync(DateTime now, CancellationToken cancellationToken = default)
        {
            var due = await _context.Orders
                .Where(o => o.PaymentStatus == PaymentStatuses.AwaitingPayment && o.PaymentExpiresAt != null && o.PaymentExpiresAt <= now)
                .OrderBy(o => o.PaymentExpiresAt)
                .Take(100)
                .ToListAsync(cancellationToken);

            foreach (var order in due)
            {
                Transition(order, PaymentStatuses.Expired, PaymentActor.System, "Payment time ran out", now);
                order.PaymentExpiresAt = null;
                // The order never reached the kitchen, so take it off the active list.
                if (order.OrderStatus == "Pending")
                {
                    order.OrderStatus = "Cancelled";
                    _context.OrderStatusHistory.Add(new OrderStatusHistory { OrderId = order.OrderId, Status = "Cancelled", ChangedAt = now });
                }
            }

            if (due.Count == 0) return 0;

            var dueIds = due.Select(o => o.OrderId).ToList();
            var openCheckouts = await _context.PaymentTransactions
                .Where(t => dueIds.Contains(t.OrderId) && t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Pending)
                .ToListAsync(cancellationToken);
            foreach (var checkout in openCheckouts)
            {
                checkout.Status = PaymentTransactionStatuses.Failed;
                checkout.Notes = Trim($"{checkout.Notes} · expired with the order", 500);
            }

            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another request (e.g. a payment confirmation) won the race; the next run will retry.
                _context.ChangeTracker.Clear();
                _pendingNotices.Clear();
                return 0;
            }

            FlushNotices();
            // Stop the provider pages so a customer cannot pay an order we already expired.
            foreach (var checkout in openCheckouts.Where(c => !string.IsNullOrEmpty(c.ProviderReference)))
                await _gateway.ExpireCheckoutAsync(checkout.ProviderReference!, cancellationToken);
            return due.Count;
        }

        public async Task<decimal> RefundableAsync(int orderId, CancellationToken cancellationToken = default)
        {
            var totals = await _context.Orders.AsNoTracking().Where(o => o.OrderId == orderId)
                .Select(o => new { o.AmountPaid, o.AmountRefunded }).FirstOrDefaultAsync(cancellationToken);
            if (totals == null) return 0;
            var pendingRefunds = await _context.PaymentTransactions
                .Where(t => t.OrderId == orderId && t.Type == PaymentTransactionTypes.Refund && t.Status == PaymentTransactionStatuses.Pending)
                .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0;
            return Math.Max(0, totals.AmountPaid - totals.AmountRefunded - pendingRefunds);
        }

        // ---------- Card (provider) ----------

        private const string CheckoutNote = "Card checkout ";

        public async Task<PaymentResult> StartCardCheckoutAsync(int orderId, string successUrl, string cancelUrl, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            if (!_gateway.IsConfigured) return PaymentResult.Fail("الدفع بالبطاقة غير متاح حالياً.");
            var order = await _context.Orders.Include(o => o.PaymentTransactions).FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (order.PaymentMethod != PaymentMethods.Card) return PaymentResult.Fail("هذا الطلب ليس بالدفع بالبطاقة.");

            var now = DateTime.UtcNow;
            if (order.PaymentStatus == PaymentStatuses.Failed)
            {
                var settings = await LoadSettingsAsync(cancellationToken);
                order.PaymentExpiresAt = Handler(order.PaymentMethod).GetExpiry(now, settings);
                Transition(order, PaymentStatuses.AwaitingPayment, actor, "Retry", now);
            }
            if (order.PaymentStatus != PaymentStatuses.AwaitingPayment)
                return PaymentResult.Fail("لا يحتاج هذا الطلب إلى دفع.", conflict: true);
            if (order.PaymentExpiresAt is { } expires && expires <= now)
                return PaymentResult.Fail("انتهت مهلة الدفع لهذا الطلب.", conflict: true);

            // One open checkout per order: close any earlier page first.
            foreach (var open in order.PaymentTransactions.Where(t => t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Pending).ToList())
            {
                if (!string.IsNullOrEmpty(open.ProviderReference)) await _gateway.ExpireCheckoutAsync(open.ProviderReference, cancellationToken);
                open.Status = PaymentTransactionStatuses.Failed;
                open.Notes = Trim($"{open.Notes} · replaced by a new checkout", 500);
            }

            CardSession session;
            try
            {
                session = await _gateway.CreateCheckoutAsync(order.OrderId, order.OrderNumber, order.TotalAmount, order.CustomerEmail,
                    order.PaymentExpiresAt ?? now.AddMinutes(30), successUrl, cancelUrl, cancellationToken);
            }
            catch (Exception ex) when (ex is Stripe.StripeException or HttpRequestException)
            {
                return PaymentResult.Fail("تعذر فتح صفحة الدفع الآن. حاول مرة أخرى بعد قليل.");
            }

            order.PaymentTransactions.Add(new PaymentTransaction
            {
                Type = PaymentTransactionTypes.Charge,
                Method = PaymentMethods.Card,
                Amount = order.TotalAmount,
                Status = PaymentTransactionStatuses.Pending,
                ProviderReference = session.SessionId,
                Notes = CheckoutNote + session.SessionId,
                CreatedAt = now
            });
            AddEvent(order, order.PaymentStatus, actor, "Card checkout opened", now);
            var result = await SaveAsync(order, cancellationToken);
            return result.Success ? result with { RedirectUrl = session.Url } : result;
        }

        public async Task<PaymentResult> CompleteCardCheckoutAsync(string sessionId, string? paymentIntentId, decimal amount, CancellationToken cancellationToken = default)
        {
            var note = CheckoutNote + sessionId;
            var charge = await _context.PaymentTransactions
                .FirstOrDefaultAsync(t => t.Type == PaymentTransactionTypes.Charge && (t.ProviderReference == sessionId || t.Notes!.StartsWith(note)), cancellationToken);
            if (charge == null) return PaymentResult.Fail("Unknown checkout session.");
            var order = await _context.Orders.FirstAsync(o => o.OrderId == charge.OrderId, cancellationToken);
            if (charge.Status == PaymentTransactionStatuses.Succeeded) return PaymentResult.Ok(order); // duplicate delivery
            if (amount != charge.Amount)
                return PaymentResult.Fail($"Paid amount {amount} does not match the checkout amount {charge.Amount}.");

            var now = DateTime.UtcNow;
            charge.Status = PaymentTransactionStatuses.Succeeded;
            charge.ProviderReference = Trim(paymentIntentId, 200) ?? sessionId;
            charge.CreatedAt = now;
            order.AmountPaid += amount;

            if (PaymentStateMachine.CanTransition(order.PaymentStatus, PaymentStatuses.Paid))
            {
                order.PaidAt = now;
                order.PaymentExpiresAt = null;
                order.ReceiptIssuedAt ??= now;
                Transition(order, PaymentStatuses.Paid, PaymentActor.Provider, $"Card payment {charge.ProviderReference}", now);
                return await SaveAsync(order, cancellationToken);
            }

            // Paid after the order expired or was cancelled (or paid twice): give the money straight back.
            AddEvent(order, order.PaymentStatus, PaymentActor.Provider, $"Late card payment {charge.ProviderReference} received; refunding automatically", now);
            var saved = await SaveAsync(order, cancellationToken);
            if (!saved.Success || paymentIntentId == null) return saved;
            try
            {
                var refund = await _gateway.RefundAsync(paymentIntentId, amount, order.OrderId, "Order was no longer payable", cancellationToken);
                order.PaymentTransactions.Add(new PaymentTransaction
                {
                    Type = PaymentTransactionTypes.Refund,
                    Method = PaymentMethods.Card,
                    Amount = amount,
                    Status = refund.Succeeded ? PaymentTransactionStatuses.Succeeded : refund.Failed ? PaymentTransactionStatuses.Failed : PaymentTransactionStatuses.Pending,
                    ProviderReference = refund.RefundId,
                    Reason = "Automatic refund: order was no longer payable",
                    CreatedAt = DateTime.UtcNow
                });
                if (refund.Succeeded) order.AmountRefunded += amount;
            }
            catch (Exception ex) when (ex is Stripe.StripeException or HttpRequestException)
            {
                AddEvent(order, order.PaymentStatus, PaymentActor.System, $"Automatic refund failed, refund {amount} by hand in the provider dashboard: {ex.Message}", DateTime.UtcNow);
            }
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> CardCheckoutEndedAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            var charge = await _context.PaymentTransactions
                .FirstOrDefaultAsync(t => t.Type == PaymentTransactionTypes.Charge && t.ProviderReference == sessionId, cancellationToken);
            if (charge == null || charge.Status != PaymentTransactionStatuses.Pending) return PaymentResult.Fail("No open checkout.");
            var order = await _context.Orders.FirstAsync(o => o.OrderId == charge.OrderId, cancellationToken);
            charge.Status = PaymentTransactionStatuses.Failed;
            charge.Notes = Trim($"{charge.Notes} · ended unpaid at the provider", 500);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> CompleteCardRefundAsync(string refundId, bool succeeded, bool failed, CancellationToken cancellationToken = default)
        {
            var refund = await _context.PaymentTransactions
                .FirstOrDefaultAsync(t => t.Type == PaymentTransactionTypes.Refund && t.ProviderReference == refundId, cancellationToken);
            if (refund == null) return PaymentResult.Fail("Unknown refund.");
            var order = await _context.Orders.FirstAsync(o => o.OrderId == refund.OrderId, cancellationToken);
            if (refund.Status != PaymentTransactionStatuses.Pending || (!succeeded && !failed)) return PaymentResult.Ok(order);

            var now = DateTime.UtcNow;
            if (failed)
            {
                refund.Status = PaymentTransactionStatuses.Failed;
                AddEvent(order, order.PaymentStatus, PaymentActor.Provider, $"Card refund {refundId} failed", now);
                return await SaveAsync(order, cancellationToken);
            }

            refund.Status = PaymentTransactionStatuses.Succeeded;
            order.AmountRefunded += refund.Amount;
            if (PaymentStateMachine.HoldsMoney(order.PaymentStatus))
            {
                var target = order.AmountRefunded >= order.AmountPaid ? PaymentStatuses.Refunded : PaymentStatuses.PartiallyRefunded;
                Transition(order, target, PaymentActor.Provider, $"Card refund {refundId} completed ({refund.Amount})", now);
            }
            else
            {
                AddEvent(order, order.PaymentStatus, PaymentActor.Provider, $"Card refund {refundId} completed ({refund.Amount})", now);
            }
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<PaymentResult> ChangeCardOrderMethodAsync(int orderId, string newMethod, PaymentActor actor, CancellationToken cancellationToken = default)
        {
            if (newMethod is not (PaymentMethods.Cash or PaymentMethods.WhatsApp))
                return PaymentResult.Fail("طريقة الدفع غير صحيحة.");
            var order = await _context.Orders.Include(o => o.PaymentTransactions).FirstOrDefaultAsync(o => o.OrderId == orderId, cancellationToken);
            if (order == null) return PaymentResult.Fail("الطلب غير موجود.");
            if (order.PaymentMethod != PaymentMethods.Card || order.AmountPaid > 0 ||
                order.PaymentStatus is not (PaymentStatuses.AwaitingPayment or PaymentStatuses.Failed))
                return PaymentResult.Fail("لا يمكن تغيير طريقة الدفع لهذا الطلب.", conflict: true);

            // Close any card page still open, so a late payment cannot arrive after the switch.
            foreach (var open in order.PaymentTransactions.Where(t => t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Pending).ToList())
            {
                if (!string.IsNullOrEmpty(open.ProviderReference))
                {
                    try { await _gateway.ExpireCheckoutAsync(open.ProviderReference, cancellationToken); }
                    catch (Exception ex) when (ex is Stripe.StripeException or HttpRequestException)
                    {
                        return PaymentResult.Fail("تعذر إغلاق صفحة الدفع المفتوحة. حاول مرة أخرى بعد قليل.");
                    }
                }
                open.Status = PaymentTransactionStatuses.Failed;
                open.Notes = Trim($"{open.Notes} · closed: payment method changed", 500);
            }

            var now = DateTime.UtcNow;
            var settings = await LoadSettingsAsync(cancellationToken);
            var handler = Handler(newMethod);
            var from = order.PaymentStatus;
            order.PaymentMethod = newMethod;
            order.PaymentStatus = handler.InitialStatus;
            order.PaymentExpiresAt = handler.GetExpiry(now, settings);
            order.CashCollectionPoint = newMethod == PaymentMethods.Cash
                ? (order.DeliveryType == "pickup" ? CashCollectionPoints.Branch : CashCollectionPoints.Driver)
                : null;
            if (newMethod == PaymentMethods.WhatsApp) order.OrderChannel = "WhatsApp";
            // A method change restarts payment, so it is logged as its own event rather than a state-machine transition.
            AddEvent(order, from, actor, $"Payment method changed from Card to {newMethod}", now, order.PaymentStatus);
            return await SaveAsync(order, cancellationToken);
        }

        public async Task<int> ReconcileCardCheckoutsAsync(int? orderId, TimeSpan minAge, CancellationToken cancellationToken = default)
        {
            if (!_gateway.IsConfigured) return 0;
            var now = DateTime.UtcNow;
            var openedBefore = now - minAge;
            var oldest = now.AddDays(-2); // Stripe checkouts live at most 24 hours.
            var query = _context.PaymentTransactions.AsNoTracking()
                .Where(t => t.Type == PaymentTransactionTypes.Charge && t.Method == PaymentMethods.Card &&
                            t.Status == PaymentTransactionStatuses.Pending && t.ProviderReference != null &&
                            t.CreatedAt <= openedBefore && t.CreatedAt >= oldest);
            if (orderId.HasValue) query = query.Where(t => t.OrderId == orderId.Value);
            var sessions = await query.OrderBy(t => t.CreatedAt).Take(25).Select(t => t.ProviderReference!).ToListAsync(cancellationToken);

            var applied = 0;
            foreach (var sessionId in sessions)
            {
                CardCheckoutState? state;
                try { state = await _gateway.GetCheckoutStateAsync(sessionId, cancellationToken); }
                catch (Exception ex) when (ex is Stripe.StripeException or HttpRequestException) { continue; }
                if (state == null) continue;

                _context.ChangeTracker.Clear();
                if (state.Paid)
                {
                    var result = await CompleteCardCheckoutAsync(sessionId, state.PaymentIntentId, state.AmountTotal, cancellationToken);
                    if (result.Success) applied++;
                }
                else if (state.Ended)
                {
                    await CardCheckoutEndedAsync(sessionId, cancellationToken);
                }
            }
            _context.ChangeTracker.Clear();
            return applied;
        }

        public static decimal VatIncluded(decimal total, decimal vatPercent) =>
            vatPercent <= 0 ? 0m : decimal.Round(total * vatPercent / (100m + vatPercent), 2, MidpointRounding.AwayFromZero);

        private void Transition(Order order, string to, PaymentActor actor, string? details, DateTime now)
        {
            var from = order.PaymentStatus;
            if (!PaymentStateMachine.CanTransition(from, to))
                throw new InvalidOperationException($"Payment status change {from} -> {to} is not allowed.");
            order.PaymentStatus = to;
            AddEvent(order, from, actor, details, now, to);

            var kind = to switch
            {
                PaymentStatuses.Paid => CustomerNoticeKinds.PaymentConfirmed,
                PaymentStatuses.Expired => CustomerNoticeKinds.PaymentExpired,
                PaymentStatuses.Refunded or PaymentStatuses.PartiallyRefunded => CustomerNoticeKinds.RefundIssued,
                _ => null
            };
            if (kind != null) _pendingNotices.Add(new CustomerNotice(kind, order.OrderId));
        }

        private void FlushNotices()
        {
            foreach (var notice in _pendingNotices) _notifications.Enqueue(notice);
            _pendingNotices.Clear();
        }

        private static void AddEvent(Order order, string? from, PaymentActor actor, string? details, DateTime now, string? to = null) =>
            order.PaymentEvents.Add(new PaymentEvent
            {
                FromStatus = from,
                ToStatus = to ?? order.PaymentStatus,
                Actor = actor.Name,
                Details = Trim(details, 1000),
                CreatedAt = now
            });

        private async Task<PaymentResult> SaveAsync(Order order, CancellationToken cancellationToken)
        {
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                FlushNotices();
                return PaymentResult.Ok(order);
            }
            catch (DbUpdateConcurrencyException)
            {
                _context.ChangeTracker.Clear();
                _pendingNotices.Clear();
                return PaymentResult.Fail("تم تعديل حالة الدفع لهذا الطلب في نفس الوقت. حدّث الصفحة وحاول مرة أخرى.", conflict: true);
            }
        }

        private async Task<PaymentSettings> LoadSettingsAsync(CancellationToken cancellationToken)
        {
            var values = await _context.SiteSettings.AsNoTracking()
                .ToDictionaryAsync(setting => setting.SettingKey, setting => setting.SettingValue, cancellationToken);
            return PaymentSettings.From(values);
        }

        private static string NewViewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

        private static string? Trim(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            return trimmed.Length <= max ? trimmed : trimmed[..max];
        }
    }
}
