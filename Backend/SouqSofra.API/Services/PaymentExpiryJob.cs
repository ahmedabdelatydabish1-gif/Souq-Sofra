using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.API.Services
{
    /// <summary>Every minute: recovers card payments whose webhook was lost, then expires card and WhatsApp orders that were not paid in time.</summary>
    public sealed class PaymentExpiryJob : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PaymentExpiryJob> _logger;

        public PaymentExpiryJob(IServiceScopeFactory scopeFactory, ILogger<PaymentExpiryJob> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(Interval);
            do
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var payments = scope.ServiceProvider.GetRequiredService<IPaymentService>();
                    // First ask Stripe about checkouts whose webhook has not arrived, so a paid order is never expired as unpaid.
                    var recovered = await payments.ReconcileCardCheckoutsAsync(null, TimeSpan.FromMinutes(1), stoppingToken);
                    if (recovered > 0) _logger.LogWarning("Recovered {Count} card payments whose webhook did not arrive. Check the Stripe webhook setup.", recovered);
                    var expired = await payments.ExpireDueAsync(DateTime.UtcNow, stoppingToken);
                    if (expired > 0) _logger.LogInformation("Expired {Count} unpaid orders.", expired);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Never let one failed run (e.g. database briefly unavailable) stop the job.
                    _logger.LogError(ex, "Payment expiry run failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
