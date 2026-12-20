namespace SouqSofra.Domain.Entities
{
    public class Order
    {
        public int OrderId { get; set; }
        public string OrderNumber { get; set; } = Guid.NewGuid().ToString("N")[..8].ToUpper();
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhone { get; set; } = string.Empty;
        public string? CustomerEmail { get; set; }
        public string DeliveryAddress { get; set; } = string.Empty;
        public int BranchId { get; set; } = 1;
        public decimal SubTotal { get; set; }
        public decimal DeliveryFee { get; set; } = 10;
        public decimal TotalAmount { get; set; }
        public string PaymentMethod { get; set; } = PaymentMethods.Cash;
        public string PaymentStatus { get; set; } = PaymentStatuses.Pending;
        /// <summary>Cash orders only: Branch (pickup) or Driver (delivery).</summary>
        public string? CashCollectionPoint { get; set; }
        public decimal AmountPaid { get; set; }
        public decimal AmountRefunded { get; set; }
        public DateTime? PaymentExpiresAt { get; set; }
        public DateTime? PaidAt { get; set; }
        /// <summary>VAT included in <see cref="TotalAmount"/> (prices are VAT-inclusive).</summary>
        public decimal VatAmount { get; set; }
        public DateTime? ReceiptIssuedAt { get; set; }
        /// <summary>Random secret that lets the customer view this order without logging in.</summary>
        public string ViewToken { get; set; } = string.Empty;
        /// <summary>Client-supplied key that stops a double submission creating two orders.</summary>
        public string? IdempotencyKey { get; set; }
        public string OrderStatus { get; set; } = "Pending";
        public string OrderChannel { get; set; } = "Website";
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>Signed-in customer who placed the order; null for guest checkout.</summary>
        public int? CustomerId { get; set; }
        /// <summary>"delivery" or "pickup". Stored structured so a reorder can prefill checkout.</summary>
        public string? DeliveryType { get; set; }
        public string? DeliveryZoneId { get; set; }
        public double? DeliveryLatitude { get; set; }
        public double? DeliveryLongitude { get; set; }
        /// <summary>The address text the customer typed (without the zone prefix in <see cref="DeliveryAddress"/>).</summary>
        public string? DeliveryAddressDetails { get; set; }

        /// <summary>
        /// When the customer first opened the restaurant's WhatsApp with the confirmation message.
        /// Every order is confirmed this way; for card orders it is the step after a successful payment.
        /// </summary>
        public DateTime? WhatsAppConfirmedAt { get; set; }

        public Customer? Customer { get; set; }
        public ICollection<OrderStatusHistory> StatusHistory { get; set; } = new List<OrderStatusHistory>();
        public Branch? Branch { get; set; }
        public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
        public ICollection<PaymentTransaction> PaymentTransactions { get; set; } = new List<PaymentTransaction>();
        public ICollection<PaymentEvent> PaymentEvents { get; set; } = new List<PaymentEvent>();
    }

    public class OrderItem
    {
        public int OrderItemId { get; set; }
        public int OrderId { get; set; }
        public int ProductId { get; set; }
        public int? VariantId { get; set; }
        public string ProductNameAr { get; set; } = string.Empty;
        public string ProductNameEn { get; set; } = string.Empty;
        public string? VariantNameAr { get; set; }
        public string? VariantNameEn { get; set; }
        public decimal UnitPrice { get; set; }
        public int Quantity { get; set; } = 1;
        public decimal TotalPrice { get; set; }

        public ICollection<OrderItemAddon> Addons { get; set; } = new List<OrderItemAddon>();

        public Order? Order { get; set; }
        public Product? Product { get; set; }
        public ProductVariant? Variant { get; set; }
    }

    public class OrderItemAddon
    {
        public int OrderItemAddonId { get; set; }
        public int OrderItemId { get; set; }
        public int AddonId { get; set; }
        public string NameAr { get; set; } = string.Empty;
        public string NameEn { get; set; } = string.Empty;
        public decimal Price { get; set; }

        public OrderItem? OrderItem { get; set; }
    }
}
