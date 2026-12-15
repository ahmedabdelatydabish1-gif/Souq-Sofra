using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.API.Controllers
{
    public record CollectCashDto(decimal AmountReceived, string? Notes);
    public record ManualConfirmDto(string Reference, decimal Amount, string? Notes);
    public record ReasonDto(string? Reason);
    public record ExtendPaymentDto(int Minutes = 30);
    public record RefundRequestDto(decimal Amount, string Reason, string? Reference);
    internal sealed record CashRow(string Type, decimal Amount, int? ProcessedByUserId, string? CollectionPoint);

    /// <summary>
    /// Staff payment actions for cash and WhatsApp orders (Phase 2 of docs/PAYMENT_PLAN.md).
    /// Card actions arrive with the payment provider (Phase 2.1).
    /// </summary>
    [ApiController]
    [Route("api/admin/payments")]
    public class PaymentsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IPaymentService _payments;

        public PaymentsController(AppDbContext context, IPaymentService payments)
        {
            _context = context;
            _payments = payments;
        }

        // ---------- Read ----------

        [Authorize(Policy = "Permission:payments.view")]
        [HttpGet("{orderId:int}")]
        public async Task<IActionResult> GetPayment(int orderId)
        {
            var order = await _context.Orders.AsNoTracking()
                .Where(o => o.OrderId == orderId)
                .Select(o => new
                {
                    o.OrderId, o.OrderNumber, o.CustomerName, o.CustomerPhone, o.TotalAmount, o.VatAmount,
                    o.PaymentMethod, o.PaymentStatus, o.CashCollectionPoint, o.AmountPaid, o.AmountRefunded,
                    o.PaymentExpiresAt, o.PaidAt, o.OrderStatus, o.CreatedAt, o.ViewToken, o.ReceiptIssuedAt
                })
                .FirstOrDefaultAsync();
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });

            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.UserId, u => u.FullName);
            var transactions = (await _context.PaymentTransactions.AsNoTracking()
                    .Where(t => t.OrderId == orderId).OrderBy(t => t.CreatedAt).ToListAsync())
                .Select(t => new
                {
                    t.PaymentTransactionId, t.Type, t.Method, t.Amount, t.Currency, t.Status, t.ProviderReference,
                    t.Reason, t.Notes, t.CreatedAt, t.ProcessedByUserId,
                    processedBy = t.ProcessedByUserId is { } id && users.TryGetValue(id, out var name) ? name : null
                });
            var events = (await _context.PaymentEvents.AsNoTracking()
                    .Where(e => e.OrderId == orderId).OrderBy(e => e.CreatedAt).ToListAsync())
                .Select(e => new
                {
                    e.FromStatus, e.ToStatus, e.Details, e.CreatedAt, e.Actor,
                    actorName = int.TryParse(e.Actor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && users.TryGetValue(id, out var name) ? name : e.Actor
                });

            var alreadyExtended = await _context.PaymentEvents.AnyAsync(e => e.OrderId == orderId && e.Details != null && e.Details.StartsWith(PaymentService.ExtendedMarker));
            return Ok(new
            {
                order,
                refundable = await _payments.RefundableAsync(orderId),
                canExtend = order.PaymentStatus == PaymentStatuses.AwaitingPayment && !alreadyExtended,
                transactions,
                events
            });
        }

        /// <summary>
        /// Work queues: whatsapp-awaiting (to confirm), cash-uncollected (to collect),
        /// completed-unpaid (delivered but cash not recorded), failed (rejected / declined).
        /// </summary>
        [Authorize(Policy = "Permission:payments.view")]
        [HttpGet("queue/{queue}")]
        public async Task<IActionResult> GetQueue(string queue)
        {
            var orders = _context.Orders.AsNoTracking();
            orders = queue switch
            {
                "whatsapp-awaiting" => orders.Where(o => o.PaymentMethod == PaymentMethods.WhatsApp && o.PaymentStatus == PaymentStatuses.AwaitingPayment),
                "cash-uncollected" => orders.Where(o => o.PaymentMethod == PaymentMethods.Cash && o.PaymentStatus == PaymentStatuses.Pending && o.OrderStatus != "Cancelled"),
                "completed-unpaid" => orders.Where(o => o.OrderStatus == "Completed" && (o.PaymentStatus == PaymentStatuses.Pending || o.PaymentStatus == PaymentStatuses.AwaitingPayment)),
                "failed" => orders.Where(o => o.PaymentStatus == PaymentStatuses.Failed),
                _ => null!
            };
            if (orders == null) return BadRequest(new { message = "Unknown queue. Use whatsapp-awaiting, cash-uncollected, completed-unpaid or failed." });

            var result = await orders
                .OrderBy(o => o.PaymentExpiresAt ?? o.CreatedAt)
                .Take(200)
                .Select(o => new
                {
                    o.OrderId, o.OrderNumber, o.CustomerName, o.CustomerPhone, o.TotalAmount, o.PaymentMethod,
                    o.PaymentStatus, o.CashCollectionPoint, o.PaymentExpiresAt, o.OrderStatus, o.CreatedAt
                })
                .ToListAsync();
            return Ok(result);
        }

        // ---------- Cash ----------

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/cash/collect")]
        public async Task<IActionResult> CollectCash(int orderId, [FromBody] CollectCashDto dto)
        {
            var order = await LoadAsync(orderId);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (order.PaymentMethod != PaymentMethods.Cash) return BadRequest(new { message = "هذا الطلب ليس بالدفع النقدي." });
            if (dto.AmountReceived < order.TotalAmount)
                return BadRequest(new { message = $"المبلغ المستلم أقل من إجمالي الطلب ({order.TotalAmount})." });

            var change = dto.AmountReceived - order.TotalAmount;
            var notes = $"Received {dto.AmountReceived}, change {change}" + (string.IsNullOrWhiteSpace(dto.Notes) ? string.Empty : $". {dto.Notes.Trim()}");
            return ToResponse(await _payments.ConfirmAsync(orderId, order.TotalAmount, null, Actor(), notes), new { change });
        }

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/cash/no-show")]
        public async Task<IActionResult> NoShow(int orderId, [FromBody] ReasonDto? dto) =>
            ToResponse(await _payments.MarkNoShowAsync(orderId, dto?.Reason, Actor()));

        // ---------- WhatsApp (manual) ----------

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/manual/confirm")]
        public async Task<IActionResult> ConfirmManual(int orderId, [FromBody] ManualConfirmDto dto)
        {
            var order = await LoadAsync(orderId);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (order.PaymentMethod != PaymentMethods.WhatsApp) return BadRequest(new { message = "التأكيد اليدوي متاح لطلبات واتساب فقط." });
            return ToResponse(await _payments.ConfirmAsync(orderId, dto.Amount, dto.Reference, Actor(), dto.Notes));
        }

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/manual/reject")]
        public async Task<IActionResult> RejectManual(int orderId, [FromBody] ReasonDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Reason)) return BadRequest(new { message = "سبب الرفض مطلوب." });
            var order = await LoadAsync(orderId);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (order.PaymentMethod != PaymentMethods.WhatsApp) return BadRequest(new { message = "الرفض اليدوي متاح لطلبات واتساب فقط." });
            return ToResponse(await _payments.FailAsync(orderId, dto.Reason.Trim(), Actor()));
        }

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/retry")]
        public async Task<IActionResult> Retry(int orderId) => ToResponse(await _payments.RetryAsync(orderId, Actor()));

        [Authorize(Policy = "Permission:payments.confirm")]
        [HttpPost("{orderId:int}/extend")]
        public async Task<IActionResult> Extend(int orderId, [FromBody] ExtendPaymentDto? dto) =>
            ToResponse(await _payments.ExtendAsync(orderId, dto?.Minutes ?? 30, Actor()));

        // ---------- Refunds (all methods) ----------

        [Authorize(Policy = "Permission:payments.refund")]
        [HttpPost("{orderId:int}/refund")]
        public async Task<IActionResult> Refund(int orderId, [FromBody] RefundRequestDto dto) =>
            ToResponse(await _payments.RefundAsync(orderId, dto.Amount, dto.Reason, Actor(), dto.Reference));

        // ---------- Reports ----------

        /// <summary>Cash reconciliation for one day (UAE time): per collection point and per staff member.</summary>
        [Authorize(Policy = "Permission:payments.reports")]
        [HttpGet("reports/cash")]
        public async Task<IActionResult> CashReport([FromQuery] DateOnly? date)
        {
            // UAE is UTC+4 all year (no daylight saving).
            var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            var fromUtc = day.ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var toUtc = fromUtc.AddDays(1);

            var transactions = await _context.PaymentTransactions.AsNoTracking()
                .Where(t => t.Method == PaymentMethods.Cash && t.Status == PaymentTransactionStatuses.Succeeded && t.CreatedAt >= fromUtc && t.CreatedAt < toUtc)
                .Select(t => new CashRow(t.Type, t.Amount, t.ProcessedByUserId, t.Order!.CashCollectionPoint))
                .ToListAsync();
            var users = await _context.Users.AsNoTracking().ToDictionaryAsync(u => u.UserId, u => u.FullName);

            static decimal Sum(IEnumerable<CashRow> rows, string type) => rows.Where(r => r.Type == type).Sum(r => r.Amount);

            var outstanding = await _context.Orders.AsNoTracking()
                .Where(o => o.PaymentMethod == PaymentMethods.Cash && o.PaymentStatus == PaymentStatuses.Pending && o.OrderStatus != "Cancelled" && o.CreatedAt >= fromUtc && o.CreatedAt < toUtc)
                .GroupBy(o => o.CashCollectionPoint)
                .Select(g => new { collectionPoint = g.Key, orders = g.Count(), amount = g.Sum(o => o.TotalAmount) })
                .ToListAsync();

            return Ok(new
            {
                date = day,
                collected = Sum(transactions, PaymentTransactionTypes.Charge),
                refunded = Sum(transactions, PaymentTransactionTypes.Refund),
                net = Sum(transactions, PaymentTransactionTypes.Charge) - Sum(transactions, PaymentTransactionTypes.Refund),
                byCollectionPoint = transactions.GroupBy(t => t.CollectionPoint ?? "Unknown").Select(g => new
                {
                    collectionPoint = g.Key,
                    collected = Sum(g, PaymentTransactionTypes.Charge),
                    refunded = Sum(g, PaymentTransactionTypes.Refund)
                }),
                byStaff = transactions.GroupBy(t => t.ProcessedByUserId).Select(g => new
                {
                    userId = g.Key,
                    name = g.Key is { } id && users.TryGetValue(id, out var name) ? name : "Unknown",
                    collected = Sum(g, PaymentTransactionTypes.Charge),
                    refunded = Sum(g, PaymentTransactionTypes.Refund),
                    handIn = Sum(g, PaymentTransactionTypes.Charge) - Sum(g, PaymentTransactionTypes.Refund)
                }),
                outstanding
            });
        }

        /// <summary>
        /// Daily payments summary (UAE time): money in and out per method, refunds,
        /// and orders that expired or failed that day.
        /// </summary>
        [Authorize(Policy = "Permission:payments.reports")]
        [HttpGet("reports/daily")]
        public async Task<IActionResult> DailyReport([FromQuery] DateOnly? date)
        {
            var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            var fromUtc = day.ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var toUtc = fromUtc.AddDays(1);

            var transactions = await _context.PaymentTransactions.AsNoTracking()
                .Where(t => t.Status == PaymentTransactionStatuses.Succeeded && t.CreatedAt >= fromUtc && t.CreatedAt < toUtc)
                .Select(t => new { t.Method, t.Type, t.Amount })
                .ToListAsync();

            var byMethod = PaymentMethods.All.Select(method =>
            {
                var rows = transactions.Where(t => t.Method == method).ToList();
                var charges = rows.Where(t => t.Type == PaymentTransactionTypes.Charge).ToList();
                var refunds = rows.Where(t => t.Type == PaymentTransactionTypes.Refund).ToList();
                return new
                {
                    method,
                    payments = charges.Count,
                    collected = charges.Sum(t => t.Amount),
                    refunds = refunds.Count,
                    refunded = refunds.Sum(t => t.Amount),
                    net = charges.Sum(t => t.Amount) - refunds.Sum(t => t.Amount)
                };
            }).ToList();

            var ordersOfDay = _context.Orders.AsNoTracking().Where(o => o.CreatedAt >= fromUtc && o.CreatedAt < toUtc);
            var statusCounts = await ordersOfDay
                .GroupBy(o => new { o.PaymentMethod, o.PaymentStatus })
                .Select(g => new { method = g.Key.PaymentMethod, status = g.Key.PaymentStatus, orders = g.Count(), amount = g.Sum(o => o.TotalAmount) })
                .ToListAsync();

            var problems = await ordersOfDay
                .Where(o => o.PaymentStatus == PaymentStatuses.Expired || o.PaymentStatus == PaymentStatuses.Failed)
                .OrderByDescending(o => o.CreatedAt)
                .Take(100)
                .Select(o => new { o.OrderId, o.OrderNumber, o.CustomerName, o.CustomerPhone, o.TotalAmount, o.PaymentMethod, o.PaymentStatus, o.CreatedAt })
                .ToListAsync();

            return Ok(new
            {
                date = day,
                collected = byMethod.Sum(m => m.collected),
                refunded = byMethod.Sum(m => m.refunded),
                net = byMethod.Sum(m => m.net),
                byMethod,
                statusCounts,
                problems
            });
        }

        // ---------- Helpers ----------

        private Task<Order?> LoadAsync(int orderId) => _context.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.OrderId == orderId);

        private PaymentActor Actor()
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) ? PaymentActor.Staff(userId) : PaymentActor.System;
        }

        private IActionResult ToResponse(PaymentResult result, object? extra = null)
        {
            if (!result.Success)
            {
                var body = new { message = result.Error };
                if (result.Error == "الطلب غير موجود.") return NotFound(body);
                return result.Conflict ? Conflict(body) : BadRequest(body);
            }
            var o = result.Order!;
            return Ok(new
            {
                success = true,
                orderId = o.OrderId,
                paymentStatus = o.PaymentStatus,
                orderStatus = o.OrderStatus,
                amountPaid = o.AmountPaid,
                amountRefunded = o.AmountRefunded,
                paymentExpiresAt = o.PaymentExpiresAt,
                extra
            });
        }
    }
}
