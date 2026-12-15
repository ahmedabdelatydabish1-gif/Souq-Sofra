using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Data.SqlClient;
using System.Text.Json;
using System.Data;
using System.Globalization;
using SouqSofra.Application.DTOs;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;
using SouqSofra.Infrastructure.Payments;
using SouqSofra.API.Services;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using System.Text.RegularExpressions;

namespace SouqSofra.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class OrdersController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly ILogger<OrdersController> _logger;
        private readonly IPaymentService _payments;
        private readonly ICardPaymentGateway _cardGateway;
        private readonly ICustomerNotificationQueue _notifications;

        /// <summary>Kitchen/delivery statuses staff may set.</summary>
        private static readonly string[] OrderStatuses = ["Pending", "Preparing", "OutForDelivery", "Completed", "Cancelled"];
        private static readonly string[] ActiveKitchenStatuses = ["Preparing", "OutForDelivery", "Completed"];
        private const int MaxOrdersPerPhonePer10Minutes = 5;
        private const int MaxNoShowsForCash = 2;
        private const int NoShowLookbackDays = 90;

        public OrdersController(AppDbContext context, IMemoryCache cache, ILogger<OrdersController> logger, IPaymentService payments,
            ICardPaymentGateway cardGateway, ICustomerNotificationQueue notifications)
        {
            _cardGateway = cardGateway;
            _notifications = notifications;
            _context = context;
            _cache = cache;
            _logger = logger;
            _payments = payments;
        }

        [Authorize(Policy = "Permission:orders.view")]
        [HttpGet]
        public async Task<IActionResult> GetAll()
        {
            var orders = await _context.Orders
                .AsNoTracking()
                .AsSplitQuery()
                .Include(o => o.Items).ThenInclude(item => item.Addons)
                .OrderByDescending(o => o.CreatedAt)
                .Select(o => new OrderDto(
                    o.OrderId,
                    o.OrderNumber,
                    o.CustomerName,
                    o.CustomerPhone,
                    o.CustomerEmail,
                    o.DeliveryAddress,
                    o.BranchId,
                    o.SubTotal,
                    o.DeliveryFee,
                    o.TotalAmount,
                    o.PaymentMethod,
                    o.OrderStatus,
                    o.Notes,
                    o.CreatedAt,
                    o.Items.Select(i => new OrderItemDto(
                        i.OrderItemId,
                        i.ProductId,
                        i.VariantId,
                        i.ProductNameAr,
                        i.ProductNameEn,
                        i.VariantNameAr,
                        i.VariantNameEn,
                        i.UnitPrice,
                        i.Quantity,
                        i.TotalPrice,
                        i.Addons.Select(addon => new OrderItemAddonDto(addon.AddonId, addon.NameAr, addon.NameEn, addon.Price)).ToList()
                    )).ToList(),
                    o.OrderChannel,
                    o.PaymentStatus,
                    o.AmountPaid,
                    o.AmountRefunded,
                    o.PaymentExpiresAt,
                    o.CashCollectionPoint,
                    _context.PaymentTransactions
                        .Where(t => t.OrderId == o.OrderId && t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Succeeded)
                        .OrderByDescending(t => t.CreatedAt)
                        .Select(t => t.ProviderReference)
                        .FirstOrDefault()
                ))
                .ToListAsync();

            return Ok(orders);
        }

        [Authorize(Policy = "Permission:orders.view")]
        [HttpGet("{id}")]
        public async Task<IActionResult> GetById(int id)
        {
            var o = await _context.Orders.AsSplitQuery().Include(x => x.Items).ThenInclude(item => item.Addons).FirstOrDefaultAsync(x => x.OrderId == id);
            if (o == null) return NotFound(new { message = "الطلب غير موجود." });

            var dto = new OrderDto(
                o.OrderId, o.OrderNumber, o.CustomerName, o.CustomerPhone, o.CustomerEmail,
                o.DeliveryAddress, o.BranchId, o.SubTotal, o.DeliveryFee, o.TotalAmount,
                o.PaymentMethod, o.OrderStatus, o.Notes, o.CreatedAt,
                o.Items.Select(i => new OrderItemDto(
                    i.OrderItemId, i.ProductId, i.VariantId, i.ProductNameAr, i.ProductNameEn,
                    i.VariantNameAr, i.VariantNameEn, i.UnitPrice, i.Quantity, i.TotalPrice,
                    i.Addons.Select(addon => new OrderItemAddonDto(addon.AddonId, addon.NameAr, addon.NameEn, addon.Price)).ToList()
                )).ToList(),
                o.OrderChannel,
                o.PaymentStatus,
                o.AmountPaid,
                o.AmountRefunded,
                o.PaymentExpiresAt,
                o.CashCollectionPoint,
                await _context.PaymentTransactions
                    .Where(t => t.OrderId == o.OrderId && t.Type == PaymentTransactionTypes.Charge && t.Status == PaymentTransactionStatuses.Succeeded)
                    .OrderByDescending(t => t.CreatedAt)
                    .Select(t => t.ProviderReference)
                    .FirstOrDefaultAsync()
            );

            return Ok(dto);
        }

        // Public order submission from Angular storefront
        [HttpPost]
        [EnableRateLimiting("orders")]
        public async Task<IActionResult> CreateOrder([FromBody] OrderCreateDto dto, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey)
        {
            if (dto.Items == null || !dto.Items.Any())
            {
                return BadRequest(new { message = "لا يمكن إتمام الطلب بدون إضافة أصناف." });
            }

            idempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
            if (idempotencyKey is { Length: > 100 })
                return BadRequest(new { message = "Idempotency-Key must not exceed 100 characters." });
            if (idempotencyKey != null)
            {
                // Same request sent twice (double-click, retry after a timeout): return the order already created.
                var existing = await _context.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.IdempotencyKey == idempotencyKey);
                if (existing != null) return Ok(CreatedOrderResponse(existing));
            }

            var customerName = (dto.CustomerName ?? string.Empty).Trim();
            if (customerName.Length < 2 || customerName.Length > 150)
                return BadRequest(new { message = "اكتب اسم العميل (من 2 إلى 150 حرفاً)." });

            var customerPhone = NormalizeUaeMobile(dto.CustomerPhone);
            if (customerPhone == null)
                return BadRequest(new { message = "رقم الهاتف غير صحيح. استخدم رقم جوال إماراتي مثل 05XXXXXXXX." });

            var customerEmail = string.IsNullOrWhiteSpace(dto.CustomerEmail) ? null : dto.CustomerEmail.Trim();
            if (customerEmail is { Length: > 150 } || (customerEmail != null && !customerEmail.Contains('@')))
                return BadRequest(new { message = "البريد الإلكتروني غير صحيح." });

            var notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
            if (notes is { Length: > 500 })
                return BadRequest(new { message = "الملاحظات طويلة جداً (الحد الأقصى 500 حرف)." });

            var paymentMethod = PaymentMethods.Normalize(dto.PaymentMethod);
            if (paymentMethod == null)
                return BadRequest(new { message = "طريقة الدفع غير صحيحة." });

            var orderChannel = string.Equals(dto.OrderChannel, "WhatsApp", StringComparison.OrdinalIgnoreCase) ? "WhatsApp" : "Website";

            var tenMinutesAgo = DateTime.UtcNow.AddMinutes(-10);
            var recentByPhone = await _context.Orders.CountAsync(o => o.CustomerPhone == customerPhone && o.CreatedAt >= tenMinutesAgo);
            if (recentByPhone >= MaxOrdersPerPhonePer10Minutes)
                return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "تم إرسال طلبات كثيرة من هذا الرقم. حاول مرة أخرى بعد قليل." });

            var isPickup = string.Equals(dto.DeliveryType, "pickup", StringComparison.OrdinalIgnoreCase);
            decimal deliveryFee = 0m;
            string deliveryAddress;

            Dictionary<string, string> siteSettings;
            try
            {
                // Share the already-warmed public settings cache so checkout does not query
                // SiteSettings again for every order submission.
                siteSettings = await _cache.GetOrCreateAsync(SettingsController.SettingsCacheKey, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
                    return await _context.SiteSettings
                        .AsNoTracking()
                        .ToDictionaryAsync(setting => setting.SettingKey, setting => setting.SettingValue);
                }) ?? new Dictionary<string, string>();
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database timed out while loading settings for order creation.");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new
                {
                    message = "خدمة قاعدة البيانات بطيئة حالياً، تعذر التحقق من مناطق التوصيل. حاول مرة أخرى بعد قليل."
                });
            }

            var paymentSettings = PaymentSettings.From(siteSettings);
            if (!paymentSettings.IsEnabled(paymentMethod) || (paymentMethod == PaymentMethods.Card && !_cardGateway.IsConfigured))
                return BadRequest(new { message = "طريقة الدفع المختارة غير متاحة حالياً." });

            // Customers who repeatedly did not pay for cash orders must pay in advance.
            if (paymentMethod == PaymentMethods.Cash &&
                await _payments.CountRecentNoShowsAsync(customerPhone, NoShowLookbackDays) >= MaxNoShowsForCash)
                return BadRequest(new { message = "الدفع النقدي غير متاح لهذا الرقم. اختر الدفع بالبطاقة أو عبر واتساب." });

            if (isPickup)
            {
                deliveryAddress = "استلام من الفرع";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(dto.DeliveryZoneId))
                    return BadRequest(new { message = "اختر منطقة توصيل متاحة أولاً." });

                var zoneSettings = siteSettings
                    .Where(setting => setting.Key == "DeliveryZones" || setting.Key == "DeliveryZonesChunkCount" || setting.Key.StartsWith("DeliveryZonesChunk_", StringComparison.Ordinal))
                    .ToDictionary(setting => setting.Key, setting => setting.Value);
                var zonesJson = zoneSettings.TryGetValue("DeliveryZonesChunkCount", out var countValue) &&
                    int.TryParse(countValue, out var chunkCount) && chunkCount > 0
                    ? string.Concat(Enumerable.Range(0, chunkCount).Select(index => zoneSettings.GetValueOrDefault($"DeliveryZonesChunk_{index}", string.Empty)))
                    : zoneSettings.GetValueOrDefault("DeliveryZones", null);
                var zones = ParseDeliveryZones(zonesJson);
                var zone = zones.FirstOrDefault(candidate => candidate.Id == dto.DeliveryZoneId && candidate.Enabled);
                if (zone == null)
                    return BadRequest(new { message = "منطقة التوصيل المختارة غير متاحة. اختر منطقة أخرى." });
                if (!dto.DeliveryLatitude.HasValue || !dto.DeliveryLongitude.HasValue ||
                    dto.DeliveryLatitude.Value < 22.5 || dto.DeliveryLatitude.Value > 26.5 ||
                    dto.DeliveryLongitude.Value < 51.4 || dto.DeliveryLongitude.Value > 56.5)
                    return BadRequest(new { message = "حدد موقع التوصيل على الخريطة داخل دولة الإمارات." });
                deliveryFee = zone.Fee;
                var coordinates = dto.DeliveryLatitude.HasValue && dto.DeliveryLongitude.HasValue
                    ? $" (الموقع: {dto.DeliveryLatitude.Value:F6}, {dto.DeliveryLongitude.Value:F6})" : string.Empty;
                deliveryAddress = $"توصيل - {zone.Emirate}، {zone.Name} - {dto.DeliveryAddress?.Trim()}{coordinates}";
            }

            var order = new Order
            {
                CustomerName = customerName,
                CustomerPhone = customerPhone,
                CustomerEmail = customerEmail,
                DeliveryAddress = deliveryAddress.Length > 500 ? deliveryAddress[..500] : deliveryAddress,
                BranchId = dto.BranchId > 0 ? dto.BranchId : 1,
                PaymentMethod = paymentMethod,
                Notes = notes,
                DeliveryFee = deliveryFee,
                OrderStatus = "Pending",
                OrderChannel = orderChannel,
                IdempotencyKey = idempotencyKey,
                CreatedAt = DateTime.UtcNow
            };

            // Load every requested product and its options in one bounded set of queries.
            // The previous per-item lookup made checkout latency grow linearly with cart size.
            var requestedProductIds = dto.Items.Select(item => item.ProductId).Distinct().ToArray();
            var productsById = await _context.Products
                .AsNoTracking()
                .AsSplitQuery()
                .Include(product => product.Variants)
                .Include(product => product.Addons)
                .Where(product => requestedProductIds.Contains(product.ProductId) && product.IsAvailable)
                .ToDictionaryAsync(product => product.ProductId);

            decimal subTotal = 0;
            foreach (var item in dto.Items)
            {
                if (item.Quantity <= 0)
                    return BadRequest(new { message = "كمية المنتج يجب أن تكون أكبر من صفر." });

                if (!productsById.TryGetValue(item.ProductId, out var prod))
                    return BadRequest(new { message = "أحد المنتجات غير متاح حالياً. حدّث السلة وحاول مرة أخرى." });

                decimal unitPrice;
                string? variantNameAr = null;
                string? variantNameEn = null;
                if (item.VariantId.HasValue)
                {
                    var variant = prod.Variants.FirstOrDefault(candidate => candidate.VariantId == item.VariantId.Value);
                    if (variant == null)
                        return BadRequest(new { message = "اختيار الحجم غير صالح لهذا المنتج." });

                    unitPrice = variant.Price;
                    variantNameAr = variant.NameAr;
                    variantNameEn = variant.NameEn;
                    if (variant.IsDefault && prod.DiscountPrice.HasValue && prod.DiscountPrice.Value > 0 && prod.DiscountPrice.Value < prod.BasePrice)
                        unitPrice = decimal.Round(variant.Price * (prod.DiscountPrice.Value / prod.BasePrice), 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    unitPrice = prod.DiscountPrice.HasValue && prod.DiscountPrice.Value > 0 && prod.DiscountPrice.Value < prod.BasePrice
                        ? prod.DiscountPrice.Value
                        : prod.BasePrice;
                }

                var selectedAddonIds = item.AddonIds ?? new List<int>();
                if (selectedAddonIds.Count != selectedAddonIds.Distinct().Count())
                    return BadRequest(new { message = "لا يمكن اختيار الإضافة أكثر من مرة." });

                var selectedAddons = prod.Addons
                    .Where(addon => addon.IsAvailable && selectedAddonIds.Contains(addon.AddonId))
                    .ToList();
                if (selectedAddons.Count != selectedAddonIds.Count)
                    return BadRequest(new { message = "إحدى الإضافات غير صالحة أو غير متاحة لهذا المنتج." });

                var addonUnitTotal = selectedAddons.Sum(addon => addon.Price);
                var lineUnitPrice = unitPrice + addonUnitTotal;
                var total = lineUnitPrice * item.Quantity;
                subTotal += total;

                var orderItem = new OrderItem
                {
                    ProductId = prod.ProductId,
                    VariantId = item.VariantId,
                    ProductNameAr = prod.NameAr,
                    ProductNameEn = prod.NameEn,
                    VariantNameAr = variantNameAr,
                    VariantNameEn = variantNameEn,
                    UnitPrice = unitPrice,
                    Quantity = item.Quantity,
                    TotalPrice = total
                };
                foreach (var addon in selectedAddons)
                    orderItem.Addons.Add(new OrderItemAddon
                    {
                        AddonId = addon.AddonId,
                        NameAr = addon.NameAr,
                        NameEn = addon.NameEn,
                        Price = addon.Price
                    });
                order.Items.Add(orderItem);
            }

            order.SubTotal = subTotal;
            order.TotalAmount = subTotal + order.DeliveryFee;

            if (paymentMethod == PaymentMethods.Cash && paymentSettings.CashMaxOrderAmount is { } cashMax && order.TotalAmount > cashMax)
                return BadRequest(new { message = $"الدفع النقدي متاح للطلبات حتى {cashMax} درهم. اختر طريقة دفع أخرى." });

            _payments.InitializeNewOrder(order, isPickup, paymentSettings, order.CreatedAt);

            // Persist a sequential order number that restarts every fixed 48-hour UTC window.
            // Serializable isolation ensures concurrent checkouts receive distinct numbers.
            var windowId = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / (48 * 60 * 60);
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var lockResource = $"SouqSofra.OrderNumber.{windowId}";
            await _context.Database.ExecuteSqlInterpolatedAsync($"DECLARE @lockResult int; EXEC @lockResult = sp_getapplock @Resource = {lockResource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; IF @lockResult < 0 THROW 51000, 'Could not reserve an order number.', 1;");
            var sequence = await _context.OrderNumberSequences.SingleOrDefaultAsync(item => item.WindowId == windowId);
            if (sequence == null)
            {
                sequence = new OrderNumberSequence { WindowId = windowId, LastNumber = 1 };
                _context.OrderNumberSequences.Add(sequence);
            }
            else
            {
                sequence.LastNumber++;
            }

            order.OrderNumber = sequence.LastNumber.ToString(CultureInfo.InvariantCulture);
            _context.Orders.Add(order);
            try
            {
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                _notifications.Enqueue(new CustomerNotice(CustomerNoticeKinds.OrderReceived, order.OrderId));
            }
            catch (DbUpdateException) when (idempotencyKey != null)
            {
                // A parallel request with the same key won the unique index; return its order.
                await transaction.RollbackAsync();
                _context.ChangeTracker.Clear();
                var winner = await _context.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.IdempotencyKey == idempotencyKey);
                if (winner == null) throw;
                return Ok(CreatedOrderResponse(winner));
            }

            return Ok(CreatedOrderResponse(order));
        }

        /// <summary>
        /// Public: the WhatsApp message for a saved order, built from what the server stored
        /// (never from the browser's cart). Requires the order's secret view token.
        /// </summary>
        [HttpGet("{orderId:int}/whatsapp")]
        [EnableRateLimiting("pageviews")]
        public async Task<IActionResult> GetWhatsAppMessage(int orderId, [FromQuery] string? token, [FromQuery] string? lang)
        {
            var order = await _context.Orders.AsNoTracking().AsSplitQuery()
                .Include(o => o.Items).ThenInclude(item => item.Addons)
                .FirstOrDefaultAsync(o => o.OrderId == orderId);
            if (order == null || !TokenMatches(order.ViewToken, token))
                return NotFound(new { message = "الطلب غير موجود." });

            var settings = await _context.SiteSettings.AsNoTracking()
                .Where(setting => setting.SettingKey == "WhatsApp")
                .Select(setting => setting.SettingValue)
                .FirstOrDefaultAsync();
            var phone = Regex.Replace(settings ?? string.Empty, "[^0-9]", string.Empty);
            if (phone.Length < 9) phone = DefaultWhatsAppNumber;

            var message = WhatsAppOrderMessage.Build(order, english: string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase));
            return Ok(new { phone, message, url = $"https://wa.me/{phone}?text={Uri.EscapeDataString(message)}" });
        }

        /// <summary>
        /// Public order status page data. Requires the order's secret view token.
        /// Exposes only what the customer already knows plus status; no staff names or internal notes.
        /// </summary>
        [HttpGet("{orderId:int}/track")]
        [EnableRateLimiting("pageviews")]
        public async Task<IActionResult> Track(int orderId, [FromQuery] string? token)
        {
            var order = await _context.Orders.AsNoTracking().AsSplitQuery()
                .Include(o => o.Items).ThenInclude(item => item.Addons)
                .FirstOrDefaultAsync(o => o.OrderId == orderId);
            if (order == null || !TokenMatches(order.ViewToken, token))
                return NotFound(new { message = "الطلب غير موجود." });

            var timeline = await _context.PaymentEvents.AsNoTracking()
                .Where(e => e.OrderId == orderId && e.FromStatus != e.ToStatus)
                .OrderBy(e => e.CreatedAt)
                .Select(e => new { status = e.ToStatus, at = e.CreatedAt })
                .ToListAsync();
            var utcTimeline = timeline.Select(e => new { e.status, at = Utc(e.at) });

            return Ok(new
            {
                order.OrderId,
                order.OrderNumber,
                CreatedAt = Utc(order.CreatedAt),
                order.OrderStatus,
                order.PaymentMethod,
                order.PaymentStatus,
                PaymentExpiresAt = Utc(order.PaymentExpiresAt),
                order.CashCollectionPoint,
                order.DeliveryAddress,
                order.SubTotal,
                order.DeliveryFee,
                order.VatAmount,
                order.TotalAmount,
                order.AmountPaid,
                order.AmountRefunded,
                items = order.Items.Select(i => new
                {
                    i.ProductNameAr, i.ProductNameEn, i.VariantNameAr, i.VariantNameEn, i.Quantity, i.TotalPrice,
                    addons = i.Addons.Select(a => new { a.NameAr, a.NameEn, a.Price })
                }),
                paymentTimeline = utcTimeline,
                serverTime = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Public VAT tax invoice for a paid order, plus a credit note for each completed refund (Phase 5).
        /// Requires the order's view token.
        /// </summary>
        [HttpGet("{orderId:int}/receipt")]
        [EnableRateLimiting("pageviews")]
        public async Task<IActionResult> Receipt(int orderId, [FromQuery] string? token)
        {
            var order = await _context.Orders.AsNoTracking().AsSplitQuery()
                .Include(o => o.Items).ThenInclude(item => item.Addons)
                .Include(o => o.PaymentTransactions)
                .FirstOrDefaultAsync(o => o.OrderId == orderId);
            if (order == null || !TokenMatches(order.ViewToken, token))
                return NotFound(new { message = "الطلب غير موجود." });
            if (order.AmountPaid <= 0 || order.ReceiptIssuedAt == null)
                return Conflict(new { message = "الفاتورة تصدر بعد تأكيد الدفع." });

            var keys = new[] { "LegalBusinessName", "LegalBusinessNameEn", "VatTrn", "TradeLicenseNumber", "SupportPhone", "SupportEmail", "VATPercentage" };
            var settings = await _context.SiteSettings.AsNoTracking().Where(s => keys.Contains(s.SettingKey))
                .ToDictionaryAsync(s => s.SettingKey, s => s.SettingValue);
            var vatPercent = PaymentSettings.From(settings).VatPercent;
            var branch = await _context.Branches.AsNoTracking().Where(b => b.BranchId == order.BranchId)
                .Select(b => new { b.NameAr, b.NameEn, b.AddressAr, b.AddressEn, b.Phone }).FirstOrDefaultAsync();

            var succeeded = order.PaymentTransactions.Where(t => t.Status == PaymentTransactionStatuses.Succeeded).OrderBy(t => t.CreatedAt).ToList();
            var creditNotes = succeeded.Where(t => t.Type == PaymentTransactionTypes.Refund).Select(t => new
            {
                number = $"CN-{t.PaymentTransactionId:D6}",
                issuedAt = Utc(t.CreatedAt),
                amount = t.Amount,
                vatAmount = PaymentService.VatIncluded(t.Amount, vatPercent),
                reason = t.Reason
            });

            return Ok(new
            {
                invoiceNumber = $"INV-{order.OrderId:D6}",
                issuedAt = Utc(order.ReceiptIssuedAt.Value),
                seller = new
                {
                    nameAr = settings.GetValueOrDefault("LegalBusinessName"),
                    nameEn = settings.GetValueOrDefault("LegalBusinessNameEn"),
                    trn = settings.GetValueOrDefault("VatTrn"),
                    tradeLicense = settings.GetValueOrDefault("TradeLicenseNumber"),
                    phone = settings.GetValueOrDefault("SupportPhone") ?? branch?.Phone,
                    email = settings.GetValueOrDefault("SupportEmail"),
                    branch
                },
                customer = new { order.CustomerName, order.CustomerPhone, order.DeliveryAddress },
                order.OrderNumber,
                vatPercent,
                items = order.Items.Select(i => new
                {
                    i.ProductNameAr, i.ProductNameEn, i.VariantNameAr, i.VariantNameEn, i.Quantity, i.UnitPrice, i.TotalPrice,
                    addons = i.Addons.Select(a => new { a.NameAr, a.NameEn, a.Price })
                }),
                order.SubTotal,
                order.DeliveryFee,
                totalExclVat = order.TotalAmount - order.VatAmount,
                order.VatAmount,
                order.TotalAmount,
                order.PaymentMethod,
                payments = succeeded.Where(t => t.Type == PaymentTransactionTypes.Charge).Select(t => new { t.Amount, paidAt = Utc(t.CreatedAt) }),
                creditNotes,
                order.AmountRefunded
            });
        }

        /// <summary>Database dates are stored in UTC but read back without a kind; mark them so JSON ends in "Z".</summary>
        private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
        private static DateTime? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;

        /// <summary>Used only when the WhatsApp site setting is empty.</summary>
        private const string DefaultWhatsAppNumber = "201001415548";

        private static bool TokenMatches(string expected, string? provided) =>
            !string.IsNullOrEmpty(expected) && provided != null &&
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(provided));

        private static object CreatedOrderResponse(Order order) => new
        {
            success = true,
            orderId = order.OrderId,
            orderNumber = order.OrderNumber,
            total = order.TotalAmount,
            vatAmount = order.VatAmount,
            paymentMethod = order.PaymentMethod,
            paymentStatus = order.PaymentStatus,
            paymentExpiresAt = Utc(order.PaymentExpiresAt),
            cashCollectionPoint = order.CashCollectionPoint,
            nextAction = order.PaymentMethod switch
            {
                PaymentMethods.Card => "redirect",
                PaymentMethods.WhatsApp => "whatsapp",
                _ => "none"
            },
            viewToken = order.ViewToken,
            message = "تم استلام طلبك بنجاح وسيتواصل معك فريق سوق وسفرة."
        };

        /// <summary>Accepts 05XXXXXXXX, 5XXXXXXXX, 9715XXXXXXXX, +9715…, 009715…; returns +9715XXXXXXXX or null.</summary>
        internal static string? NormalizeUaeMobile(string? input)
        {
            var digits = Regex.Replace(input ?? string.Empty, "[^0-9]", string.Empty);
            if (digits.StartsWith("00", StringComparison.Ordinal)) digits = digits[2..];
            if (digits.StartsWith("971", StringComparison.Ordinal)) digits = digits[3..];
            if (digits.StartsWith('0')) digits = digits[1..];
            return Regex.IsMatch(digits, "^5[0-9]{8}$") ? "+971" + digits : null;
        }

        private static List<DeliveryZoneSetting> ParseDeliveryZones(string? json)
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    var configured = JsonSerializer.Deserialize<List<DeliveryZoneSetting>>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (configured != null)
                    {
                        if (!configured.Any(zone => zone.Enabled))
                        {
                            var defaultEmirates = new[] { "أبوظبي", "دبي", "الشارقة", "عجمان", "أم القيوين", "رأس الخيمة", "الفجيرة" };
                            var defaults = defaultEmirates.Select((name, index) => new DeliveryZoneSetting($"uae-{index + 1}", name, name, 10m, true));
                            return configured.Where(zone => !zone.Id.StartsWith("uae-", StringComparison.OrdinalIgnoreCase))
                                .Concat(defaults).ToList();
                        }
                        return configured;
                    }
                }
                catch (JsonException) { }
            }

            var emirates = new[] { "أبوظبي", "دبي", "الشارقة", "عجمان", "أم القيوين", "رأس الخيمة", "الفجيرة" };
            return emirates.Select((name, index) => new DeliveryZoneSetting($"uae-{index + 1}", name, name, 10m, true)).ToList();
        }

        private sealed record DeliveryZoneSetting(string Id, string Emirate, string Name, decimal Fee, bool Enabled);

        [Authorize(Policy = "Permission:orders.update")]
        [HttpPatch("{id}/status")]
        public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateOrderStatusDto dto)
        {
            var status = OrderStatuses.FirstOrDefault(value => string.Equals(value, dto.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (status == null)
                return BadRequest(new { message = "حالة الطلب غير صحيحة." });

            var order = await _context.Orders.FindAsync(id);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });

            if (ActiveKitchenStatuses.Contains(status) && !PaymentStateMachine.CanStartPreparation(order.PaymentMethod, order.PaymentStatus))
                return Conflict(new { message = "لا يمكن تجهيز الطلب قبل تأكيد الدفع.", paymentStatus = order.PaymentStatus });

            if (status == "Cancelled" && order.OrderStatus != "Cancelled")
            {
                // Cancelling an order also cancels its payment; money already received is refunded in full.
                var actor = CurrentActor();
                var result = await _payments.CancelAsync(order.OrderId, "Order cancelled by staff", actor);
                if (!result.Success)
                    return result.Conflict ? Conflict(new { message = result.Error }) : BadRequest(new { message = result.Error });
                order = result.Order ?? await _context.Orders.FindAsync(id);
                if (order == null) return NotFound(new { message = "الطلب غير موجود." });
            }

            order.OrderStatus = status;
            await _context.SaveChangesAsync();

            return Ok(new { success = true, orderId = order.OrderId, status = order.OrderStatus, paymentStatus = order.PaymentStatus });
        }

        private PaymentActor CurrentActor()
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) ? PaymentActor.Staff(userId) : PaymentActor.System;
        }

        [Authorize(Policy = "Permission:orders.delete")]
        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(int id)
        {
            var order = await _context.Orders.FindAsync(id);
            if (order == null) return NotFound(new { message = "الطلب غير موجود." });

            _context.Orders.Remove(order);
            await _context.SaveChangesAsync();

            return NoContent();
        }
    }
}
