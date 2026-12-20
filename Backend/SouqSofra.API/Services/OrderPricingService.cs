using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SouqSofra.API.Controllers;
using SouqSofra.Domain.Entities;
using SouqSofra.Infrastructure.Data;

namespace SouqSofra.API.Services
{
    public sealed record DeliveryZoneSetting(string Id, string Emirate, string Name, decimal Fee, bool Enabled);

    /// <summary>
    /// The one place that turns live menu data and site settings into prices. Used by checkout
    /// (<see cref="OrdersController.CreateOrder"/>) and by the reorder preview, so both always agree.
    /// </summary>
    public sealed class OrderPricingService(AppDbContext db, IMemoryCache cache)
    {
        /// <summary>Shares the public settings cache so checkout does not query SiteSettings on every order.</summary>
        public async Task<Dictionary<string, string>> GetSiteSettingsAsync() =>
            await cache.GetOrCreateAsync(SettingsController.SettingsCacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
                return await db.SiteSettings.AsNoTracking().ToDictionaryAsync(setting => setting.SettingKey, setting => setting.SettingValue);
            }) ?? new Dictionary<string, string>();

        /// <summary>Products (with variants and add-ons) that exist and are available, keyed by id.</summary>
        public Task<Dictionary<int, Product>> LoadAvailableProductsAsync(IEnumerable<int> productIds)
        {
            var ids = productIds.Distinct().ToArray();
            return db.Products.AsNoTracking().AsSplitQuery()
                .Include(product => product.Variants)
                .Include(product => product.Addons)
                .Where(product => ids.Contains(product.ProductId) && product.IsAvailable)
                .ToDictionaryAsync(product => product.ProductId);
        }

        /// <summary>Current unit price of a product or one of its variants, discounts applied. Excludes add-ons.</summary>
        public static decimal UnitPrice(Product product, ProductVariant? variant)
        {
            var hasDiscount = product.DiscountPrice.HasValue && product.DiscountPrice.Value > 0 && product.DiscountPrice.Value < product.BasePrice;
            if (variant != null)
            {
                return variant.IsDefault && hasDiscount
                    ? decimal.Round(variant.Price * (product.DiscountPrice!.Value / product.BasePrice), 2, MidpointRounding.AwayFromZero)
                    : variant.Price;
            }
            return hasDiscount ? product.DiscountPrice!.Value : product.BasePrice;
        }

        public static List<DeliveryZoneSetting> DeliveryZones(Dictionary<string, string> siteSettings)
        {
            var zoneSettings = siteSettings
                .Where(setting => setting.Key == "DeliveryZones" || setting.Key == "DeliveryZonesChunkCount" || setting.Key.StartsWith("DeliveryZonesChunk_", StringComparison.Ordinal))
                .ToDictionary(setting => setting.Key, setting => setting.Value);
            var zonesJson = zoneSettings.TryGetValue("DeliveryZonesChunkCount", out var countValue) &&
                int.TryParse(countValue, out var chunkCount) && chunkCount > 0
                ? string.Concat(Enumerable.Range(0, chunkCount).Select(index => zoneSettings.GetValueOrDefault($"DeliveryZonesChunk_{index}", string.Empty)))
                : zoneSettings.GetValueOrDefault("DeliveryZones", null);
            return ParseDeliveryZones(zonesJson);
        }

        private static readonly string[] DefaultEmirates = ["أبوظبي", "دبي", "الشارقة", "عجمان", "أم القيوين", "رأس الخيمة", "الفجيرة"];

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
                            var defaults = DefaultEmirates.Select((name, index) => new DeliveryZoneSetting($"uae-{index + 1}", name, name, 10m, true));
                            return configured.Where(zone => !zone.Id.StartsWith("uae-", StringComparison.OrdinalIgnoreCase))
                                .Concat(defaults).ToList();
                        }
                        return configured;
                    }
                }
                catch (JsonException) { }
            }

            return DefaultEmirates.Select((name, index) => new DeliveryZoneSetting($"uae-{index + 1}", name, name, 10m, true)).ToList();
        }
    }
}
