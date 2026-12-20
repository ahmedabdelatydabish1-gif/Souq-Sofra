using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SouqSofra.API.Services;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;

namespace SouqSofra.API.Controllers
{
    public record ChangePaymentMethodDto(string? PaymentMethod);

    /// <summary>
    /// "My Orders" for signed-in customers. Every query is filtered by the customer id from the auth cookie,
    /// so a customer can never read another customer's order, even by guessing ids (they get 404, not 403).
    /// </summary>
    [ApiController]
    [Route("api/customer/orders")]
    [Authorize(AuthenticationSchemes = CustomerAuthDefaults.Scheme)]
    [RequireCustomerCsrfHeader]
    public class CustomerOrdersController(AppDbContext db, OrderPricingService pricing, ICardPaymentGateway cardGateway, IPaymentService payments) : ControllerBase
    {
        private const int MaxNoShowsForCash = 2;
        private const int NoShowLookbackDays = 90;

        /// <summary>What the customer may do with an order right now. One place, used by list, detail and the actions.</summary>
        public sealed record OrderActions(bool NeedsConfirmation, bool PaymentProblem, bool CanCancel, bool CanRetryPayment, bool CanChangePaymentMethod);

        public static OrderActions ActionsFor(Order o, bool cardGatewayReady)
        {
            var closed = o.OrderStatus is "Cancelled" or "Completed" ||
                o.PaymentStatus is PaymentStatuses.Cancelled or PaymentStatuses.Expired or PaymentStatuses.Refunded;
            var kitchenNotStarted = o.OrderStatus == "Pending" && !closed;
            var isCard = o.PaymentMethod == PaymentMethods.Card;
            // Card order created but not paid (page closed, payment failed, or the page never opened).
            var paymentProblem = kitchenNotStarted && isCard && o.AmountPaid <= 0 &&
                o.PaymentStatus is PaymentStatuses.AwaitingPayment or PaymentStatuses.Failed;
            // Every order is confirmed on WhatsApp; card orders only once they are paid.
            var needsConfirmation = kitchenNotStarted && o.WhatsAppConfirmedAt == null && (!isCard || o.PaymentStatus == PaymentStatuses.Paid);
            var paidUnconfirmed = kitchenNotStarted && isCard && o.PaymentStatus == PaymentStatuses.Paid && o.WhatsAppConfirmedAt == null;
            var notExpired = o.PaymentExpiresAt == null || o.PaymentExpiresAt > DateTime.UtcNow;
            return new OrderActions(
                NeedsConfirmation: needsConfirmation,
                PaymentProblem: paymentProblem,
                CanCancel: paymentProblem || paidUnconfirmed,
                CanRetryPayment: paymentProblem && cardGatewayReady && notExpired,
                CanChangePaymentMethod: paymentProblem);
        }

        public static readonly string[] ActiveStatuses = ["Pending", "Preparing", "OutForDelivery"];
        public static readonly string[] ReorderableStatuses = ["Completed", "Cancelled"];

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? scope, [FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken cancellationToken = default)
        {
            var customerId = User.CustomerId();
            if (customerId == null) return Unauthorized();
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 50);

            var query = db.Orders.AsNoTracking().Where(o => o.CustomerId == customerId);
            query = scope?.ToLowerInvariant() switch
            {
                "active" => query.Where(o => ActiveStatuses.Contains(o.OrderStatus)),
                "past" => query.Where(o => !ActiveStatuses.Contains(o.OrderStatus)),
                _ => query
            };

            var total = await query.CountAsync(cancellationToken);
            var orders = await query
                .OrderByDescending(o => o.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(o => new
                {
                    o.OrderId,
                    o.OrderNumber,
                    o.CreatedAt,
                    o.OrderStatus,
                    o.PaymentMethod,
                    o.PaymentStatus,
                    o.DeliveryType,
                    o.TotalAmount,
                    o.AmountPaid,
                    o.WhatsAppConfirmedAt,
                    o.PaymentExpiresAt,
                    itemCount = o.Items.Sum(i => (int?)i.Quantity) ?? 0,
                    items = o.Items.OrderBy(i => i.OrderItemId).Take(3).Select(i => new { i.ProductNameAr, i.ProductNameEn, i.Quantity }).ToList()
                })
                .ToListAsync(cancellationToken);

            return Ok(new
            {
                total,
                page,
                pageSize,
                items = orders.Select(o => new
                {
                    actions = ActionsFor(new Order
                    {
                        OrderStatus = o.OrderStatus, PaymentMethod = o.PaymentMethod, PaymentStatus = o.PaymentStatus,
                        AmountPaid = o.AmountPaid, WhatsAppConfirmedAt = o.WhatsAppConfirmedAt, PaymentExpiresAt = o.PaymentExpiresAt
                    }, cardGateway.IsConfigured),
                    o.OrderId,
                    o.OrderNumber,
                    createdAt = Utc(o.CreatedAt),
                    o.OrderStatus,
                    o.PaymentMethod,
                    o.PaymentStatus,
                    o.DeliveryType,
                    o.TotalAmount,
                    o.itemCount,
                    o.items,
                    isActive = ActiveStatuses.Contains(o.OrderStatus),
                    canReorder = ReorderableStatuses.Contains(o.OrderStatus)
                })
            });
        }

        [HttpGet("{orderId:int}")]
        public async Task<IActionResult> Detail(int orderId, CancellationToken cancellationToken)
        {
            var order = await LoadOwnedOrderAsync(orderId, cancellationToken);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });

            var history = order.StatusHistory.OrderBy(h => h.ChangedAt).ToList();
            // Orders placed before status history existed: at least show when they were received.
            if (history.Count == 0) history.Add(new OrderStatusHistory { Status = "Pending", ChangedAt = order.CreatedAt });

            var actions = ActionsFor(order, cardGateway.IsConfigured);
            return Ok(new
            {
                actions,
                alternativePaymentMethods = actions.CanChangePaymentMethod ? await AlternativeMethodsAsync(order) : [],
                whatsAppConfirmedAt = order.WhatsAppConfirmedAt.HasValue ? Utc(order.WhatsAppConfirmedAt.Value) : (DateTime?)null,
                order.CashCollectionPoint,
                order.OrderId,
                order.OrderNumber,
                createdAt = Utc(order.CreatedAt),
                order.OrderStatus,
                isActive = ActiveStatuses.Contains(order.OrderStatus),
                canReorder = ReorderableStatuses.Contains(order.OrderStatus),
                order.DeliveryType,
                order.DeliveryAddress,
                order.CustomerName,
                order.CustomerPhone,
                order.CustomerEmail,
                order.Notes,
                order.PaymentMethod,
                order.PaymentStatus,
                order.SubTotal,
                order.DeliveryFee,
                order.VatAmount,
                order.TotalAmount,
                order.AmountPaid,
                order.AmountRefunded,
                hasReceipt = order.ReceiptIssuedAt != null && order.AmountPaid > 0,
                // The owner may open the existing public status / receipt pages for this order.
                order.ViewToken,
                steps = TimelineSteps(order.DeliveryType),
                timeline = history.Select(h => new { status = h.Status, at = Utc(h.ChangedAt) }),
                items = order.Items.OrderBy(i => i.OrderItemId).Select(i => new
                {
                    i.ProductId,
                    i.ProductNameAr,
                    i.ProductNameEn,
                    i.VariantNameAr,
                    i.VariantNameEn,
                    i.UnitPrice,
                    i.Quantity,
                    i.TotalPrice,
                    addons = i.Addons.Select(a => new { a.NameAr, a.NameEn, a.Price })
                })
            });
        }

        /// <summary>
        /// Re-checks a past order against the live menu: availability of every product, size and add-on, and current
        /// prices, delivery fee and VAT. Read-only: placing the order still goes through POST /api/orders, which
        /// validates and prices everything again on the server, so the browser never supplies a trusted price.
        /// </summary>
        [HttpPost("{orderId:int}/reorder-preview")]
        public async Task<IActionResult> ReorderPreview(int orderId, CancellationToken cancellationToken)
        {
            var order = await LoadOwnedOrderAsync(orderId, cancellationToken);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (!ReorderableStatuses.Contains(order.OrderStatus))
                return Conflict(new { message = "يمكن إعادة الطلب بعد اكتماله فقط." });

            var products = await pricing.LoadAvailableProductsAsync(order.Items.Select(i => i.ProductId));
            var settings = await pricing.GetSiteSettingsAsync();
            var paymentSettings = PaymentSettings.From(settings);

            var items = new List<object>();
            decimal originalSubTotal = 0, subTotal = 0;
            bool anyUnavailable = false, anyPriceChange = false, anyOptionChange = false;
            var unavailableCount = 0;

            foreach (var item in order.Items.OrderBy(i => i.OrderItemId))
            {
                var originalUnit = item.UnitPrice + item.Addons.Sum(a => a.Price);
                originalSubTotal += originalUnit * item.Quantity;
                products.TryGetValue(item.ProductId, out var product);
                var variant = product != null && item.VariantId.HasValue ? product.Variants.FirstOrDefault(v => v.VariantId == item.VariantId.Value) : null;

                string status;
                string? reason = null;
                decimal? currentUnit = null;
                var addonResults = item.Addons.Select(a =>
                {
                    var live = product?.Addons.FirstOrDefault(p => p.AddonId == a.AddonId && p.IsAvailable);
                    return new { a.AddonId, a.NameAr, a.NameEn, originalPrice = a.Price, currentPrice = live?.Price, available = live != null };
                }).ToList();

                if (product == null)
                {
                    status = "unavailable";
                    reason = "product_unavailable";
                }
                else if (item.VariantId.HasValue && variant == null)
                {
                    status = "unavailable";
                    reason = "variant_unavailable";
                }
                else
                {
                    // Unavailable add-ons are dropped; the item itself can still be ordered.
                    currentUnit = OrderPricingService.UnitPrice(product, variant) + addonResults.Where(a => a.available).Sum(a => a.currentPrice!.Value);
                    var optionsChanged = addonResults.Any(a => !a.available);
                    status = optionsChanged ? "options_changed" : currentUnit != originalUnit ? "price_changed" : "ok";
                    if (optionsChanged) reason = "addon_unavailable";
                    subTotal += currentUnit.Value * item.Quantity;
                }

                if (status == "unavailable") unavailableCount++;
                anyUnavailable |= status == "unavailable";
                anyOptionChange |= status == "options_changed";
                anyPriceChange |= currentUnit.HasValue && currentUnit != originalUnit;

                items.Add(new
                {
                    item.OrderItemId,
                    item.ProductId,
                    item.VariantId,
                    nameAr = product?.NameAr ?? item.ProductNameAr,
                    nameEn = product?.NameEn ?? item.ProductNameEn,
                    variantNameAr = variant?.NameAr ?? item.VariantNameAr,
                    variantNameEn = variant?.NameEn ?? item.VariantNameEn,
                    imageUrl = product?.ImageUrl,
                    item.Quantity,
                    status,
                    reason,
                    originalUnitPrice = originalUnit,
                    currentUnitPrice = currentUnit,
                    currentLineTotal = currentUnit * item.Quantity,
                    addons = addonResults,
                    availableAddonIds = addonResults.Where(a => a.available).Select(a => a.AddonId)
                });
            }

            // Delivery: same zone as last time, priced at today's fee.
            var isPickup = order.DeliveryType == "pickup" || (order.DeliveryType == null && order.DeliveryFee == 0);
            DeliveryZoneSetting? zone = null;
            if (!isPickup && order.DeliveryZoneId != null)
                zone = OrderPricingService.DeliveryZones(settings).FirstOrDefault(z => z.Id == order.DeliveryZoneId && z.Enabled);
            // Legacy orders have no stored zone/pin: the customer must pick the address again.
            var deliveryReady = isPickup || (zone != null && order.DeliveryLatitude.HasValue && order.DeliveryLongitude.HasValue);
            var deliveryFee = isPickup ? 0m : zone?.Fee ?? 0m;

            var paymentAvailable = paymentSettings.IsEnabled(order.PaymentMethod) && (order.PaymentMethod != PaymentMethods.Card || cardGateway.IsConfigured);
            var total = subTotal + deliveryFee;
            if (paymentAvailable && order.PaymentMethod == PaymentMethods.Cash && paymentSettings.CashMaxOrderAmount is { } cashMax && total > cashMax)
                paymentAvailable = false;

            var orderableCount = items.Count - unavailableCount;

            return Ok(new
            {
                sourceOrderId = order.OrderId,
                sourceOrderNumber = order.OrderNumber,
                items,
                contact = new { name = order.CustomerName, phone = order.CustomerPhone, email = order.CustomerEmail },
                delivery = new
                {
                    type = isPickup ? "pickup" : "delivery",
                    zoneId = order.DeliveryZoneId,
                    zoneAvailable = isPickup || zone != null,
                    zoneEmirate = zone?.Emirate,
                    zoneName = zone?.Name,
                    latitude = order.DeliveryLatitude,
                    longitude = order.DeliveryLongitude,
                    addressDetails = order.DeliveryAddressDetails,
                    displayAddress = order.DeliveryAddress,
                    originalFee = order.DeliveryFee,
                    currentFee = deliveryFee,
                    ready = deliveryReady
                },
                paymentMethod = order.PaymentMethod,
                paymentMethodAvailable = paymentAvailable,
                notes = order.Notes,
                totals = new
                {
                    originalSubTotal,
                    originalDeliveryFee = order.DeliveryFee,
                    originalTotal = order.TotalAmount,
                    subTotal,
                    deliveryFee,
                    total,
                    vatAmount = PaymentService.VatIncluded(total, paymentSettings.VatPercent)
                },
                hasUnavailableItems = anyUnavailable,
                hasOptionChanges = anyOptionChange,
                hasPriceChanges = anyPriceChange || deliveryFee != order.DeliveryFee,
                orderableItemCount = orderableCount,
                // "Confirm with the same details" needs nothing from the customer except accepting the changes shown.
                canConfirmDirectly = orderableCount > 0 && deliveryReady && paymentAvailable,
                checkedAt = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Customer cancels a card order the kitchen has not started: unpaid, or paid but not yet confirmed on WhatsApp.
        /// Paid orders are refunded in full through the payment provider (the card refund may finish a little later).
        /// </summary>
        [HttpPost("{orderId:int}/cancel")]
        public async Task<IActionResult> Cancel(int orderId, CancellationToken cancellationToken)
        {
            var order = await LoadOwnedOrderAsync(orderId, cancellationToken);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (!ActionsFor(order, cardGateway.IsConfigured).CanCancel)
                return Conflict(new { message = "لا يمكن إلغاء هذا الطلب من الموقع. تواصل مع المطعم على واتساب." });

            var wasPaid = order.AmountPaid > 0;
            var result = await payments.CancelAsync(orderId, "Cancelled by customer", PaymentActor.Customer, cancellationToken: cancellationToken);
            if (!result.Success)
                return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });

            var tracked = result.Order ?? await db.Orders.FirstAsync(o => o.OrderId == orderId, cancellationToken);
            if (tracked.OrderStatus != "Cancelled")
            {
                tracked.OrderStatus = "Cancelled";
                db.OrderStatusHistory.Add(new OrderStatusHistory { OrderId = orderId, Status = "Cancelled", ChangedAt = DateTime.UtcNow });
                await db.SaveChangesAsync(cancellationToken);
            }

            var refund = !wasPaid ? "none" : tracked.PaymentStatus == PaymentStatuses.Refunded ? "refunded" : "pending";
            return Ok(new { success = true, orderStatus = tracked.OrderStatus, paymentStatus = tracked.PaymentStatus, refund });
        }

        /// <summary>Customer switches an unpaid card order to Cash or WhatsApp, under the same rules as checkout.</summary>
        [HttpPost("{orderId:int}/payment-method")]
        public async Task<IActionResult> ChangePaymentMethod(int orderId, [FromBody] ChangePaymentMethodDto dto, CancellationToken cancellationToken)
        {
            var order = await LoadOwnedOrderAsync(orderId, cancellationToken);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            if (!ActionsFor(order, cardGateway.IsConfigured).CanChangePaymentMethod)
                return Conflict(new { message = "لا يمكن تغيير طريقة الدفع لهذا الطلب." });

            var method = PaymentMethods.Normalize(dto.PaymentMethod);
            if (method == null || !(await AlternativeMethodsAsync(order)).Contains(method))
                return BadRequest(new { message = "طريقة الدفع المختارة غير متاحة لهذا الطلب." });

            var result = await payments.ChangeCardOrderMethodAsync(orderId, method, PaymentActor.Customer, cancellationToken);
            if (!result.Success)
                return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
            return Ok(new { success = true, paymentMethod = result.Order!.PaymentMethod, paymentStatus = result.Order.PaymentStatus });
        }

        /// <summary>Non-card methods this order could switch to: enabled, within the cash limit, and no repeated cash no-shows.</summary>
        private async Task<string[]> AlternativeMethodsAsync(Order order)
        {
            var settings = PaymentSettings.From(await pricing.GetSiteSettingsAsync());
            var methods = new List<string>();
            if (settings.IsEnabled(PaymentMethods.Cash) &&
                (settings.CashMaxOrderAmount is not { } max || order.TotalAmount <= max) &&
                await payments.CountRecentNoShowsAsync(order.CustomerPhone, NoShowLookbackDays) < MaxNoShowsForCash)
                methods.Add(PaymentMethods.Cash);
            if (settings.IsEnabled(PaymentMethods.WhatsApp)) methods.Add(PaymentMethods.WhatsApp);
            return methods.ToArray();
        }

        private Task<Order?> LoadOwnedOrderAsync(int orderId, CancellationToken cancellationToken)
        {
            var customerId = User.CustomerId();
            if (customerId == null) return Task.FromResult<Order?>(null);
            return db.Orders.AsNoTracking().AsSplitQuery()
                .Include(o => o.Items).ThenInclude(i => i.Addons)
                .Include(o => o.StatusHistory)
                .FirstOrDefaultAsync(o => o.OrderId == orderId && o.CustomerId == customerId, cancellationToken);
        }

        /// <summary>The happy-path steps for this kind of order. Pickup orders have no delivery step.</summary>
        private static string[] TimelineSteps(string? deliveryType) =>
            deliveryType == "pickup" ? ["Pending", "Preparing", "Completed"] : ["Pending", "Preparing", "OutForDelivery", "Completed"];

        private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
