using System.Threading.Channels;

namespace SouqSofra.Infrastructure.Payments
{
    public static class CustomerNoticeKinds
    {
        public const string OrderReceived = "OrderReceived";
        public const string PaymentConfirmed = "PaymentConfirmed";
        public const string PaymentExpired = "PaymentExpired";
        public const string RefundIssued = "RefundIssued";
    }

    /// <summary>A message to send to the customer about one order (email today; SMS can be added behind the same queue).</summary>
    public sealed record CustomerNotice(string Kind, int OrderId, decimal? Amount = null);

    /// <summary>
    /// In-memory queue between the request that changes an order and the background worker that
    /// sends the message, so a slow mail server never slows down checkout or a payment webhook.
    /// </summary>
    public interface ICustomerNotificationQueue
    {
        void Enqueue(CustomerNotice notice);
        IAsyncEnumerable<CustomerNotice> ReadAllAsync(CancellationToken cancellationToken);
    }

    public sealed class CustomerNotificationQueue : ICustomerNotificationQueue
    {
        private readonly Channel<CustomerNotice> _channel = Channel.CreateBounded<CustomerNotice>(
            new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public void Enqueue(CustomerNotice notice) => _channel.Writer.TryWrite(notice);

        public IAsyncEnumerable<CustomerNotice> ReadAllAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
