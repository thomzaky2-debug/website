using System.ComponentModel.DataAnnotations;
using NileShop.Models;
using NileShop.Services;
namespace NileShop.ViewModels;
public record ProductCard(int Id, string Slug, string Name, string Category, string ImageUrl, decimal Price, decimal? OldPrice, int StockQuantity, bool IsFeatured, bool HasOptions = false, bool IsNew = false)
{
    public string? OfferLabel { get; init; }
    public IReadOnlyList<string> Sizes { get; init; } = [];
    public IReadOnlyList<string> Colors { get; init; } = [];
    public bool HasDiscount => OldPrice.HasValue && OldPrice.Value > Price;
    public int DiscountPercentage => HasDiscount ? (int)Math.Round(100.0 * (double)(OldPrice!.Value - Price) / (double)OldPrice.Value) : 0;
}
public record CategoryLink(int Id, string Slug, string Name);
public record CategoryProductGroup(CategoryLink Category, int Count, IReadOnlyList<ProductCard> Products);
public class CatalogViewModel
{
    public IReadOnlyList<CategoryProductGroup> CategoryGroups { get; set; } = [];
    public bool GroupByCategory { get; set; }
    public int TotalMatches { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string Sort { get; set; } = "relevance";
    public bool InStock { get; set; }
    public IReadOnlyList<ProductCard> Products { get; set; } = [];
    public IReadOnlyList<ProductCard> Featured { get; set; } = [];
    public IReadOnlyList<CategoryLink> Categories { get; set; } = [];
    public string? Search { get; set; }
    public string? Category { get; set; }
    public int Page { get; set; } = 1;
    public int TotalPages { get; set; }
}
public record ProductDetailsViewModel(ProductCard Product, string ShortDescription, string FullDescription, IReadOnlyList<ProductCard> Related, string[]? Gallery = null, string[]? Sizes = null, string[]? Colors = null, string CategorySlug = "", int ReturnDays = 14, IReadOnlyList<ShippingMethod>? Shipping = null);
public record CartLine(ProductCard Product, int Quantity, string Key = "", string? Size = null, string? Color = null, decimal DiscountPerUnit = 0m) { public decimal ListTotal => Product.Price * Quantity; public decimal Total => (Product.Price - DiscountPerUnit) * Quantity; }
public class CartViewModel
{
    public IReadOnlyList<CartLine> Lines { get; set; } = [];
    public decimal Total => Lines.Sum(x => x.Total);
    public decimal ListTotal => Lines.Sum(x => x.ListTotal);
    public decimal CustomerDiscount => ListTotal - Total;
    public decimal OrderDiscount => OfferPricing.OrderDiscount(Total, OfferContext.Live).Amount;
    public string? OrderDiscountLabel { get { var o = OfferPricing.OrderDiscount(Total, OfferContext.Live).Offer; return o is null ? null : (CatalogService.Language == "ar" ? o.TitleAr : o.TitleEn); } }
    public decimal TotalAfterDiscount => Total - OrderDiscount;
}
public class CheckoutViewModel : IValidatableObject
{
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public string? CustomerUserId { get; set; }
    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever] public decimal WalletBalance { get; set; }
    public bool UseWallet { get; set; }
    public int ShippingMethodId { get; set; }
    public IReadOnlyList<ShippingMethod> ShippingMethods { get; set; } = [];
    public bool FreeDeliveryOfferEnabled { get; set; }
    public decimal FreeDeliveryOfferThreshold { get; set; }
    public string? FreeDeliveryOfferLabel { get; set; }
    public bool IsFreeDeliveryQualified => FreeDeliveryOfferEnabled && Cart.Total >= FreeDeliveryOfferThreshold;
    public decimal StandardShippingFee => ShippingMethods.FirstOrDefault(s => s.Id == ShippingMethodId)?.Fee ?? 0;
    public decimal ShippingFee => 0m; // Fee is set by the shipping company: checkout never adds it to the products total.
    public decimal TotalWithShipping => Cart.TotalAfterDiscount + ShippingFee;
    public decimal WalletAppliedPreview => UseWallet ? Math.Min(WalletBalance, TotalWithShipping) : 0m;
    public decimal PayablePreview => Math.Max(0m, TotalWithShipping - WalletAppliedPreview);
    private string instaPayUsername = "";
    [StringLength(100)]
    public string InstaPayUsername { get => instaPayUsername; set => instaPayUsername = value?.Trim() ?? ""; }
    [Required, StringLength(150)] public string CustomerName { get; set; } = "";
    [Required, EmailAddress, StringLength(254)] public string CustomerEmail { get; set; } = "";
    [Required, Phone, StringLength(30)] public string CustomerPhone { get; set; } = "";
    [Required, StringLength(1000)] public string ShippingAddress { get; set; } = "";
    public bool SaveAddressToProfile { get; set; }
    [Required, StringLength(64)] public string CheckoutToken { get; set; } = "";
    public CartViewModel Cart { get; set; } = new();

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        var fullyCovered = UseWallet && WalletBalance > 0 && TotalWithShipping > 0 && WalletBalance >= TotalWithShipping;
        if (!fullyCovered)
        {
            if (string.IsNullOrWhiteSpace(InstaPayUsername))
                yield return new ValidationResult("InstaPay_Required", [nameof(InstaPayUsername)]);
            else if (!System.Text.RegularExpressions.Regex.IsMatch(InstaPayUsername, InstaPayHandle.UsernamePattern))
                yield return new ValidationResult("InstaPay_Invalid", [nameof(InstaPayUsername)]);
        }
    }
}
public class ProductFormViewModel : IValidatableObject
{
    [StringLength(500)] public string? Sizes { get; set; }
    [StringLength(500)] public string? Colors { get; set; }
    [StringLength(6000)] public string? GalleryImages { get; set; }
    public List<IFormFile> Uploads { get; set; } = [];
    public bool ReplacePrimaryImage { get; set; } = true;
    public int OriginalStockQuantity { get; set; }
    public int Id { get; set; }
    [Required, StringLength(200), RegularExpression("^[a-z0-9]+(?:-[a-z0-9]+)*$", ErrorMessage = "Validation_Slug")] public string Slug { get; set; } = "";
    [Range(typeof(decimal), "0.01", "99999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] public decimal Price { get; set; }
    [Range(typeof(decimal), "0.01", "99999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] public decimal? OldPrice { get; set; }
    [Range(0, 1000000)] public int StockQuantity { get; set; } = 10;
    [StringLength(500), RegularExpression(@"^/assets/[a-zA-Z0-9_./-]+\.(jpg|jpeg|png|webp|gif)$", ErrorMessage = "Validation_Image")] public string? ImageUrl { get; set; }
    [Range(1, int.MaxValue)] public int CategoryId { get; set; }
    public bool IsActive { get; set; } = true;
    public bool IsFeatured { get; set; }
    [Required, StringLength(250)] public string NameEn { get; set; } = "";
    [Required, StringLength(250)] public string NameAr { get; set; } = "";
    [StringLength(500)] public string? ShortDescriptionEn { get; set; }
    [StringLength(500)] public string? ShortDescriptionAr { get; set; }
    [Required, StringLength(20000)] public string FullDescriptionEn { get; set; } = "";
    [Required, StringLength(20000)] public string FullDescriptionAr { get; set; } = "";
    public IReadOnlyList<CategoryLink> Categories { get; set; } = [];
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (decimal.Round(Price,2)!=Price || (OldPrice.HasValue && decimal.Round(OldPrice.Value,2)!=OldPrice.Value)) yield return new ValidationResult("Validation_PricePrecision", [nameof(Price),nameof(OldPrice)]);
        if (OldPrice < Price) yield return new ValidationResult("Validation_OldPrice", [nameof(OldPrice)]);
        if (ImageUrl?.Contains("..") == true) yield return new ValidationResult("Validation_Image", [nameof(ImageUrl)]);
    }
}
public class CategoryFormViewModel
{
    public int Id { get; set; }
    [Required, StringLength(150), RegularExpression("^[a-z0-9]+(?:-[a-z0-9]+)*$", ErrorMessage = "Validation_Slug")] public string Slug { get; set; } = "";
    [Required, StringLength(150)] public string NameEn { get; set; } = "";
    [Required, StringLength(150)] public string NameAr { get; set; } = "";
}
public class DashboardViewModel
{
    public decimal Revenue { get; set; }
    public int TotalOrders { get; set; }
    public int ActiveProducts { get; set; }
    public int LowStock { get; set; }
    public int TotalLogs { get; set; }

}

public class LandingViewModel
{
    public string HeroImageUrl { get; set; } = "/assets/img/slider/slider0.jpg";
    public IReadOnlyList<CategoryProductGroup> Categories { get; set; } = [];
    public IReadOnlyList<ProductCard> Featured { get; set; } = [];
    public IReadOnlyList<ProductCard> Latest { get; set; } = [];
}

public record AdminCategorySummary(Category Category, int ProductCount);
public record AdminProductsViewModel(IReadOnlyList<Product> Products, int Page, int TotalPages, IReadOnlyList<AdminCategorySummary> Categories, int? CategoryId, int ReviewCount = 0, bool Review = false);
public record AdminCategoriesViewModel(IReadOnlyList<Category> Categories);
public record AdminAuditViewModel(IReadOnlyList<AuditLog> Logs, string? Search, int Page, int TotalPages);
