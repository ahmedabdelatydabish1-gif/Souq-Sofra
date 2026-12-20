namespace SouqSofra.Domain.Entities
{
    /// <summary>One row each time an order's kitchen/delivery status changes; drives the customer timeline.</summary>
    public class OrderStatusHistory
    {
        public int OrderStatusHistoryId { get; set; }
        public int OrderId { get; set; }
        public string Status { get; set; } = string.Empty;
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;

        public Order? Order { get; set; }
    }
}
