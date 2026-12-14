namespace SouqSofra.Domain.Entities
{
    /// <summary>Allowed values for <see cref="Order.PaymentMethod"/>.</summary>
    public static class PaymentMethods
    {
        public const string Card = "Card";
        public const string Cash = "Cash";
        public const string WhatsApp = "WhatsApp";

        public static readonly string[] All = [Card, Cash, WhatsApp];

        /// <summary>Maps client input (including the legacy "CashOnDelivery") to a known method, or null.</summary>
        public static string? Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (string.Equals(value, "CashOnDelivery", StringComparison.OrdinalIgnoreCase)) return Cash;
            return All.FirstOrDefault(method => string.Equals(method, value.Trim(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Allowed values for <see cref="Order.PaymentStatus"/>. Separate from the kitchen <c>OrderStatus</c>.</summary>
    public static class PaymentStatuses
    {
        public const string Pending = "Pending";
        public const string AwaitingPayment = "AwaitingPayment";
        public const string Paid = "Paid";
        public const string Failed = "Failed";
        public const string Expired = "Expired";
        public const string Cancelled = "Cancelled";
        public const string PartiallyRefunded = "PartiallyRefunded";
        public const string Refunded = "Refunded";

        public static readonly string[] All = [Pending, AwaitingPayment, Paid, Failed, Expired, Cancelled, PartiallyRefunded, Refunded];
    }

    public static class CashCollectionPoints
    {
        public const string Branch = "Branch";
        public const string Driver = "Driver";
    }

    public static class PaymentTransactionTypes
    {
        public const string Charge = "Charge";
        public const string Refund = "Refund";
    }

    public static class PaymentTransactionStatuses
    {
        public const string Pending = "Pending";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";
    }

    /// <summary>Single source of truth for which payment-status changes are allowed.</summary>
    public static class PaymentStateMachine
    {
        private static readonly Dictionary<string, string[]> Transitions = new(StringComparer.Ordinal)
        {
            [PaymentStatuses.Pending] = [PaymentStatuses.Paid, PaymentStatuses.Cancelled],
            [PaymentStatuses.AwaitingPayment] = [PaymentStatuses.Paid, PaymentStatuses.Failed, PaymentStatuses.Expired, PaymentStatuses.Cancelled],
            [PaymentStatuses.Failed] = [PaymentStatuses.AwaitingPayment, PaymentStatuses.Cancelled],
            [PaymentStatuses.Paid] = [PaymentStatuses.PartiallyRefunded, PaymentStatuses.Refunded],
            [PaymentStatuses.PartiallyRefunded] = [PaymentStatuses.PartiallyRefunded, PaymentStatuses.Refunded],
            [PaymentStatuses.Expired] = [],
            [PaymentStatuses.Cancelled] = [],
            [PaymentStatuses.Refunded] = []
        };

        public static bool CanTransition(string from, string to) =>
            Transitions.TryGetValue(from, out var targets) && targets.Contains(to, StringComparer.Ordinal);

        /// <summary>
        /// Kitchen rule: an order may start preparation only when it is paid,
        /// or when it is a cash order whose payment is collected later.
        /// </summary>
        public static bool CanStartPreparation(string paymentMethod, string paymentStatus) =>
            paymentStatus == PaymentStatuses.Paid ||
            (paymentMethod == PaymentMethods.Cash && paymentStatus == PaymentStatuses.Pending);

        /// <summary>Statuses in which money has been received and may need to be returned.</summary>
        public static bool HoldsMoney(string paymentStatus) =>
            paymentStatus is PaymentStatuses.Paid or PaymentStatuses.PartiallyRefunded;
    }

    /// <summary>One movement of money: a charge or a refund.</summary>
    public class PaymentTransaction
    {
        public int PaymentTransactionId { get; set; }
        public int OrderId { get; set; }
        public string Type { get; set; } = PaymentTransactionTypes.Charge;
        public string Method { get; set; } = PaymentMethods.Cash;
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "AED";
        public string Status { get; set; } = PaymentTransactionStatuses.Pending;
        public string? ProviderReference { get; set; }
        public int? ProcessedByUserId { get; set; }
        public string? Reason { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Order? Order { get; set; }
    }

    /// <summary>Append-only audit log of payment-status changes.</summary>
    public class PaymentEvent
    {
        public long PaymentEventId { get; set; }
        public int OrderId { get; set; }
        public string? FromStatus { get; set; }
        public string ToStatus { get; set; } = string.Empty;
        /// <summary>A staff user id, or "provider" / "system" / "customer".</summary>
        public string Actor { get; set; } = "system";
        public string? Details { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Order? Order { get; set; }
    }
}
