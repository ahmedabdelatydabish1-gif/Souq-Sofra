using SouqSofra.Domain.Entities;

namespace SouqSofra.Infrastructure.Payments
{
    /// <summary>Outcome of asking a payment method to return money.</summary>
    public sealed record RefundOutcome(bool Accepted, string TransactionStatus, string? ProviderReference = null, string? Error = null);

    /// <summary>What differs between Card, Cash and WhatsApp. Everything else lives in <see cref="PaymentService"/>.</summary>
    public interface IPaymentMethodHandler
    {
        string Method { get; }

        /// <summary>Status a new order starts in.</summary>
        string InitialStatus { get; }

        /// <summary>When an unpaid order expires, or null if it never does.</summary>
        DateTime? GetExpiry(DateTime now, PaymentSettings settings);

        /// <summary>Manual confirmations must carry a reference (transfer ID, receipt number).</summary>
        bool RequiresReferenceOnConfirm { get; }

        /// <summary>Return money to the customer. Manual methods succeed at once; card goes through the provider.</summary>
        Task<RefundOutcome> RefundAsync(Order order, decimal amount, string? reference, CancellationToken cancellationToken);
    }

    public sealed class CashPaymentHandler : IPaymentMethodHandler
    {
        public string Method => PaymentMethods.Cash;
        public string InitialStatus => PaymentStatuses.Pending;
        public bool RequiresReferenceOnConfirm => false;
        public DateTime? GetExpiry(DateTime now, PaymentSettings settings) => null;

        public Task<RefundOutcome> RefundAsync(Order order, decimal amount, string? reference, CancellationToken cancellationToken) =>
            Task.FromResult(new RefundOutcome(true, PaymentTransactionStatuses.Succeeded, reference));
    }

    public sealed class WhatsAppPaymentHandler : IPaymentMethodHandler
    {
        public string Method => PaymentMethods.WhatsApp;
        public string InitialStatus => PaymentStatuses.AwaitingPayment;
        public bool RequiresReferenceOnConfirm => true;
        public DateTime? GetExpiry(DateTime now, PaymentSettings settings) => now.AddMinutes(settings.WhatsAppTimeoutMinutes);

        public Task<RefundOutcome> RefundAsync(Order order, decimal amount, string? reference, CancellationToken cancellationToken) =>
            string.IsNullOrWhiteSpace(reference)
                ? Task.FromResult(new RefundOutcome(false, PaymentTransactionStatuses.Failed, Error: "أدخل مرجع التحويل الخاص بالاسترداد."))
                : Task.FromResult(new RefundOutcome(true, PaymentTransactionStatuses.Succeeded, reference));
    }

    /// <summary>
    /// Card payments are confirmed only by the provider webhook. Refunds go back to the
    /// original payment through the provider; they stay Pending until its webhook confirms them.
    /// </summary>
    public sealed class CardPaymentHandler : IPaymentMethodHandler
    {
        private readonly ICardPaymentGateway _gateway;

        public CardPaymentHandler(ICardPaymentGateway gateway) => _gateway = gateway;

        public string Method => PaymentMethods.Card;
        public string InitialStatus => PaymentStatuses.AwaitingPayment;
        public bool RequiresReferenceOnConfirm => true;
        public DateTime? GetExpiry(DateTime now, PaymentSettings settings) => now.AddMinutes(settings.CardTimeoutMinutes);

        public async Task<RefundOutcome> RefundAsync(Order order, decimal amount, string? reference, CancellationToken cancellationToken)
        {
            if (!_gateway.IsConfigured) return new RefundOutcome(false, PaymentTransactionStatuses.Failed, Error: "استرداد البطاقة غير متاح قبل ربط بوابة الدفع.");
            if (string.IsNullOrWhiteSpace(reference)) return new RefundOutcome(false, PaymentTransactionStatuses.Failed, Error: "لا توجد دفعة بطاقة ناجحة لاستردادها.");
            try
            {
                var refund = await _gateway.RefundAsync(reference, amount, order.OrderId, "Refund from admin", cancellationToken);
                if (refund.Failed) return new RefundOutcome(false, PaymentTransactionStatuses.Failed, refund.RefundId, "رفضت بوابة الدفع عملية الاسترداد.");
                return new RefundOutcome(true, refund.Succeeded ? PaymentTransactionStatuses.Succeeded : PaymentTransactionStatuses.Pending, refund.RefundId);
            }
            catch (Exception ex) when (ex is Stripe.StripeException or HttpRequestException)
            {
                return new RefundOutcome(false, PaymentTransactionStatuses.Failed, Error: $"تعذر الاسترداد عبر بوابة الدفع: {ex.Message}");
            }
        }
    }
}
