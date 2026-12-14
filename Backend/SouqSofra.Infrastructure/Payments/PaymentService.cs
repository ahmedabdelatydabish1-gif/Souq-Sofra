using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.Infrastructure.Payments
{
    public sealed record PaymentResult(bool Success, string? Error = null, Order? Order = null, bool Conflict = false)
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
    }

    public sealed class PaymentService : IPaymentService
    {
        private readonly AppDbContext _context;
        private readonly IReadOnlyDictionary<string, IPaymentMethodHandler> _handlers;

        public PaymentService(AppDbContext context, IEnumerable<IPaymentMethodHandler> handlers)
        {
            _context = context;
            _handlers = handlers.ToDictionary(handler => handler.Method, StringComparer.Ordinal);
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

            var refundable = order.AmountPaid - order.AmountRefunded;
            if (amount > refundable)
                return PaymentResult.Fail($"أقصى مبلغ يمكن استرداده هو {refundable}.");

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
                if (order.OrderStatus == "Pending") order.OrderStatus = "Cancelled";
            }

            if (due.Count == 0) return 0;
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return due.Count;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another request (e.g. a payment confirmation) won the race; the next run will retry.
                _context.ChangeTracker.Clear();
                return 0;
            }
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
                return PaymentResult.Ok(order);
            }
            catch (DbUpdateConcurrencyException)
            {
                _context.ChangeTracker.Clear();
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
