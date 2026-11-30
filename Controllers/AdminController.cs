using NileShop.Data;
using NileShop.Models;
using NileShop.Services;
using NileShop.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
namespace NileShop.Controllers;
// Catalog moderators reach this controller too; every action they must not run carries its own [Authorize(Roles = StaffRoles.Admin)].
[Authorize(Roles = StaffRoles.Any)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class AdminController(ApplicationDbContext db, AuditService audit, CatalogService catalog, ProductImageService images, IStringLocalizer<SharedResource> localizer) : Controller
{
    public IActionResult Index() => RedirectToAction(User.IsAdmin() ? nameof(Dashboard) : nameof(Products));
    public async Task<IActionResult> Dashboard()
    {
        // Store figures stay administrator-only; moderators land on their product list instead.
        if (!User.IsAdmin()) return RedirectToAction(nameof(Products));
        // Decimal aggregation is performed by SQL Server; bounded decimal conversion supports local SQLite QA.
        var revenue = db.Database.IsSqlite()
            ? (decimal)await db.Orders.Where(o => (o.PaymentStatus == "Paid" || o.PaymentStatus == "Overpaid") && o.Status != OrderStatuses.Cancelled).SumAsync(o => (double)o.TotalAmount)
            : await db.Orders.Where(o => (o.PaymentStatus == "Paid" || o.PaymentStatus == "Overpaid") && o.Status != OrderStatuses.Cancelled).SumAsync(o => (decimal?)o.TotalAmount) ?? 0;
        return View(new DashboardViewModel {
            Revenue = revenue, TotalOrders = await db.Orders.CountAsync(), ActiveProducts = await db.Products.CountAsync(p => p.IsActive),
            LowStock = await db.Products.CountAsync(p => p.IsActive && p.StockQuantity <= 5), TotalLogs = await db.AuditLogs.CountAsync(),

        });
    }
    [HttpGet]
    public async Task<IActionResult> Products(int page = 1, int? categoryId = null, bool review = false)
    {
        page = Math.Clamp(page, 1, 100000);
        var categories = await db.Categories.AsNoTracking().Include(c => c.Translations).OrderBy(c => c.Id).ToListAsync();
        if (categoryId.HasValue && !categories.Any(c => c.Id == categoryId)) return NotFound();
        var counts = await db.Products.GroupBy(p => p.CategoryId)
            .Select(group => new { CategoryId = group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.CategoryId, group => group.Count);
        var isAdmin = User.IsAdmin();
        review = review && isAdmin;
        var reviewCount = isAdmin ? await db.Products.CountAsync(p => p.NeedsReview) : 0;
        var query = db.Products.AsNoTracking().Where(p => (!categoryId.HasValue || p.CategoryId == categoryId) && (!review || p.NeedsReview));
        var count = await query.CountAsync();
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / 50d)));
        var products = await query.Include(p => p.Translations).Include(p => p.Category).ThenInclude(c => c.Translations)
            .OrderBy(p => isAdmin && p.NeedsReview ? 0 : 1).ThenBy(p => isAdmin && p.NeedsReview ? 0 : p.CategoryId).ThenBy(p => isAdmin && p.NeedsReview ? -p.Id : p.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync();
        ViewData["CmMarkupPercent"] = await ContentManagerMarkupPercentAsync();
        return View(new AdminProductsViewModel(products, page, (int)Math.Ceiling(count / 50d),
            categories.Select(category => new AdminCategorySummary(category, counts.GetValueOrDefault(category.Id))).ToList(), categoryId, reviewCount, review));
    }
    [HttpGet, Authorize(Roles = StaffRoles.Admin)]
    public async Task<IActionResult> Categories() => View(new AdminCategoriesViewModel(
        await db.Categories.AsNoTracking().Include(c => c.Translations).OrderBy(c => c.Id).ToListAsync()));
    [HttpGet, Authorize(Roles = StaffRoles.Admin)]
    public async Task<IActionResult> AuditLogs(string? q, int page = 1)
    {
        q = q?.Trim(); if (q?.Length > 100) q = q[..100];
        page = Math.Clamp(page, 1, 100000);
        var query = db.AuditLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(log => log.Action.Contains(q)
            || (log.UserEmail != null && log.UserEmail.Contains(q)) || (log.Details != null && log.Details.Contains(q)));
        var count = await query.CountAsync();
        var logs = await query.OrderByDescending(log => log.Id).Skip((page - 1) * 100).Take(100).ToListAsync();
        return View(new AdminAuditViewModel(logs, q, page, (int)Math.Ceiling(count / 100d)));
    }
    async Task<decimal> ContentManagerMarkupPercentAsync() => (await db.StoreSettings.AsNoTracking().OrderBy(s => s.Id).FirstOrDefaultAsync())?.ContentManagerMarkupPercent ?? 0m;
    [HttpGet] public async Task<IActionResult> CreateProduct()
    {
        ViewData["CmMarkupPercent"] = await ContentManagerMarkupPercentAsync();
        return View(new ProductFormViewModel { Categories = await catalog.CategoriesAsync(includeHidden: true) });
    }
    [HttpGet] public async Task<IActionResult> EditProduct(int id)
    {
        var p = await db.Products.AsNoTracking().Include(p => p.Translations).SingleOrDefaultAsync(p => p.Id == id);
        if (p is null) return NotFound();
        // A content manager sees and edits the base price they entered. An admin sees the customer-facing price; saving adopts it as the final price.
        var markupPercent = await ContentManagerMarkupPercentAsync();
        var adminView = User.IsAdmin() && p.PriceIsContentManagerBase;
        var shownPrice = adminView ? OfferPricing.Selling(p.Price, true, markupPercent) : p.Price;
        var shownOldPrice = adminView && p.OldPrice is decimal oldBase ? OfferPricing.Selling(oldBase, true, markupPercent) : p.OldPrice;
        ViewData["CmMarkupPercent"] = markupPercent;
        ViewData["CmBasePrice"] = p.PriceIsContentManagerBase ? p.Price : (decimal?)null;
        var en = p.Translations.FirstOrDefault(t => t.LanguageCode == "en"); var ar = p.Translations.FirstOrDefault(t => t.LanguageCode == "ar");
        return View(new ProductFormViewModel { Sizes = p.Sizes, Colors = p.Colors, GalleryImages = p.GalleryImages, Id = id, OriginalStockQuantity = p.StockQuantity, Slug = p.Slug, Price = shownPrice, OldPrice = shownOldPrice, StockQuantity = p.StockQuantity, ImageUrl = p.ImageUrl, CategoryId = p.CategoryId, IsActive = p.IsActive, IsFeatured = p.IsFeatured, NameEn = en?.Name ?? "", NameAr = ar?.Name ?? "", ShortDescriptionEn = en?.ShortDescription, ShortDescriptionAr = ar?.ShortDescription, FullDescriptionEn = en?.FullDescription ?? "", FullDescriptionAr = ar?.FullDescription ?? "", Categories = await catalog.CategoriesAsync(includeHidden: true) });
    }
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> CreateProduct(ProductFormViewModel model) => SaveProduct(model, false);
    [HttpPost, ValidateAntiForgeryToken] public Task<IActionResult> EditProduct(ProductFormViewModel model) => SaveProduct(model, true);
    async Task<IActionResult> SaveProduct(ProductFormViewModel m, bool edit)
    {
        // New products get a readable URL without requiring the merchant to type a slug.
        // Existing links and explicitly supplied URLs are always preserved.
        if (!edit && string.IsNullOrWhiteSpace(m.Slug)) {
            var englishName = m.NameEn;
            var stem = System.Text.RegularExpressions.Regex.Replace((englishName ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            stem = stem[..Math.Min(stem.Length, 170)].TrimEnd('-');
            if (stem.Length == 0) stem = "product-" + Guid.NewGuid().ToString("N")[..12];
            m.Slug = await db.Products.AnyAsync(p => p.Slug == stem) ? stem + "-" + Guid.NewGuid().ToString("N")[..8] : stem;
            ModelState.Remove(nameof(m.Slug));
        }
        if (!await db.Categories.AnyAsync(c => c.Id == m.CategoryId)) ModelState.AddModelError(nameof(m.CategoryId), localizer["Validation_Category"]);
        if (await db.Products.AnyAsync(p => p.Slug == m.Slug && (!edit || p.Id != m.Id))) ModelState.AddModelError(nameof(m.Slug), localizer["Validation_UniqueSlug"]);
        if (!images.ValidPath(m.ImageUrl)) ModelState.AddModelError(nameof(m.ImageUrl), localizer["Validation_Image"]);
        if ((m.GalleryImages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(path => !images.ValidPath(path))) ModelState.AddModelError(nameof(m.GalleryImages), localizer["Validation_Image"]);
        if (ProductOptions.Values(m.Sizes).Any(x => x.Length > 100) || ProductOptions.Values(m.Colors).Any(x => x.Length > 100)) ModelState.AddModelError("", localizer["Options_Invalid"]);
        if (string.IsNullOrWhiteSpace(m.ImageUrl) && m.Uploads.Count == 0) ModelState.AddModelError(nameof(m.Uploads), localizer["Images_Required"]);
        if (!ModelState.IsValid) {
            if (m.Uploads.Count > 0) ModelState.AddModelError(nameof(m.Uploads), localizer["Images_Reselect"]);
            m.Categories = await catalog.CategoriesAsync(includeHidden: true); return View(edit ? "EditProduct" : "CreateProduct", m);
        }
        try {
            var uploaded = await images.SaveAsync(m.Uploads);
            if (uploaded.Count > 0 && (m.ReplacePrimaryImage || string.IsNullOrEmpty(m.ImageUrl))) m.ImageUrl = uploaded[0];
            if (uploaded.Count > 0) m.GalleryImages = string.Join(',', (m.GalleryImages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(uploaded).Distinct().Take(12));
        } catch (InvalidDataException) { ModelState.AddModelError(nameof(m.Uploads), localizer["Images_Invalid"]); m.Categories = await catalog.CategoriesAsync(includeHidden: true); return View(edit ? "EditProduct" : "CreateProduct", m); }
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = edit ? await db.Products.Include(p => p.Translations).SingleOrDefaultAsync(p => p.Id == m.Id) : new Product();
        if (p is null) return NotFound();
        var oldStock = p.StockQuantity;
        var oldPrice = p.Price; var oldBaseFlag = p.PriceIsContentManagerBase;
        p.Sizes = m.Sizes; p.Colors = m.Colors; p.GalleryImages = m.GalleryImages;
        p.Slug = m.Slug; p.Price = m.Price; p.OldPrice = m.OldPrice; p.ImageUrl = m.ImageUrl; p.CategoryId = m.CategoryId; p.IsActive = m.IsActive; p.IsFeatured = m.IsFeatured;
        // Who sets the price owns its meaning: a content manager's price is a base the store markup rides on; an admin's price is final.
        // A content manager who leaves an admin-set price unchanged does not pull it under the markup.
        // Anything a content manager saves waits for an admin review; an admin saving the product counts as the review.
        p.NeedsReview = !User.IsAdmin();
        if (!edit) p.PriceIsContentManagerBase = !User.IsAdmin();
        else if (User.IsAdmin()) p.PriceIsContentManagerBase = false;
        else if (m.Price != oldPrice) p.PriceIsContentManagerBase = true;
        // Compare-and-swap inventory to avoid overwriting a checkout that races with an admin edit.
        if (edit) {
            var changed = await db.Products.Where(x => x.Id == p.Id && x.StockQuantity == m.OriginalStockQuantity).ExecuteUpdateAsync(s => s.SetProperty(x => x.StockQuantity, m.StockQuantity));
            if (changed != 1) { TempData["Error"] = "Error_StockChanged"; return RedirectToAction(nameof(EditProduct), new { id = p.Id }); }
        }
        p.StockQuantity = m.StockQuantity;
        if (edit) { db.Entry(p).Property(x => x.StockQuantity).OriginalValue = m.StockQuantity; db.Entry(p).Property(x => x.StockQuantity).IsModified = false; }
        foreach (var lang in new[] { "en", "ar" }) {
            var t = p.Translations.FirstOrDefault(t => t.LanguageCode == lang);
            if (t is null) { t = new ProductTranslation { LanguageCode = lang }; p.Translations.Add(t); }
            t.Name = lang == "en" ? m.NameEn : m.NameAr;
            t.ShortDescription = lang == "en" ? m.ShortDescriptionEn : m.ShortDescriptionAr;
            t.FullDescription = lang == "en" ? m.FullDescriptionEn : m.FullDescriptionAr;
        }
        if (!edit) db.Products.Add(p);
        await db.SaveChangesAsync();
        var priceNote = p.Price != oldPrice || p.PriceIsContentManagerBase != oldBaseFlag
            ? $"; price {oldPrice:0.##} -> {p.Price:0.##}" + (p.PriceIsContentManagerBase ? " (base before markup)" : " (final)")
            : "";
        await audit.LogAsync(edit ? "UPDATE" : "CREATE", "Product", $"Product {p.Id}: {p.Slug}; stock {oldStock} -> {m.StockQuantity}{priceNote}");
        await tx.CommitAsync(); TempData["Success"] = "Admin_Saved";
        if (Request.Headers["X-NileShop-Async"] == "true") return RedirectToAction(nameof(EditProduct), new { id = p.Id });
        return RedirectToAction(nameof(Products));
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)]
    public async Task<IActionResult> ApproveProduct(int id, int page = 1, int? categoryId = null, bool review = false)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Products.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.NeedsReview, false));
        if (changed == 0) return NotFound();
        await audit.LogAsync("PRODUCT_REVIEWED", "Product", $"Product {id}; marked reviewed");
        await tx.CommitAsync();
        return RedirectToAction(nameof(Products), new { page = Math.Clamp(page, 1, 100000), categoryId, review });
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetProductVisibility(int id, bool hidden, int page = 1, int? categoryId = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Products.Where(p => p.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, !hidden));
        if (changed == 0) return NotFound();
        await audit.LogAsync("PRODUCT_VISIBILITY", "Product", $"Product {id}; hidden {hidden}");
        await tx.CommitAsync();
        return RedirectToAction(nameof(Products), new { page = Math.Clamp(page, 1, 100000), categoryId });
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(int id)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Products.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, p => !p.IsActive));
        if (changed == 0) return NotFound();
        await audit.LogAsync("TOGGLE_ACTIVE", "Product", $"Product {id}"); await tx.CommitAsync();
        return RedirectToAction(nameof(Products));
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteProduct(int id, int page = 1, int? categoryId = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = await db.Products.FindAsync(id); if (p is null) return NotFound();
        try {
            if (!p.IsActive)
            {
                // Permanent delete of an archived product. Order history keeps its name/price snapshot;
                // only the link back to the product is removed (OrderItem.ProductId becomes NULL).
                await db.SavedProducts.Where(i => i.ProductId == id).ExecuteDeleteAsync();
                await db.ProductReviews.Where(i => i.ProductId == id).ExecuteDeleteAsync();
                await db.OrderItems.Where(i => i.ProductId == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ProductId, (int?)null));
                db.Products.Remove(p);
                TempData["Success"] = "Admin_Deleted_Permanently";
                await db.SaveChangesAsync(); await audit.LogAsync("PERMANENT_DELETE", "Product", $"Product {id}: {p.Slug}"); await tx.CommitAsync();
                return RedirectToAction(nameof(Products), new { page = Math.Clamp(page, 1, 100000), categoryId });
            }
            if (await db.OrderItems.AnyAsync(i => i.ProductId == id) || await db.SavedProducts.AnyAsync(i=>i.ProductId==id) || await db.ProductReviews.AnyAsync(i=>i.ProductId==id)) { p.IsActive = false; TempData["Success"] = "Admin_Archived"; }
            else db.Products.Remove(p);
            await db.SaveChangesAsync(); await audit.LogAsync("DELETE_OR_ARCHIVE", "Product", $"Product {id}: {p.Slug}"); await tx.CommitAsync();
        } catch (DbUpdateException) { await tx.RollbackAsync(); TempData["Error"] = "Error_InUse"; }
        return RedirectToAction(nameof(Products), new { page = Math.Clamp(page, 1, 100000), categoryId });
    }
    [HttpGet, Authorize(Roles = StaffRoles.Admin)] public IActionResult CreateCategory() => View(new CategoryFormViewModel());
    [HttpGet, Authorize(Roles = StaffRoles.Admin)] public async Task<IActionResult> EditCategory(int id)
    {
        var c = await db.Categories.AsNoTracking().Include(c => c.Translations).SingleOrDefaultAsync(c => c.Id == id);
        if (c is null) return NotFound();
        return View(new CategoryFormViewModel { Id = id, Slug = c.Slug, NameEn = c.Translations.FirstOrDefault(t => t.LanguageCode == "en")?.Name ?? "", NameAr = c.Translations.FirstOrDefault(t => t.LanguageCode == "ar")?.Name ?? "" });
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)] public Task<IActionResult> CreateCategory(CategoryFormViewModel model) => SaveCategory(model, false);
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)] public Task<IActionResult> EditCategory(CategoryFormViewModel model) => SaveCategory(model, true);
    async Task<IActionResult> SaveCategory(CategoryFormViewModel m, bool edit)
    {
        if (await db.Categories.AnyAsync(c => c.Slug == m.Slug && (!edit || c.Id != m.Id))) ModelState.AddModelError(nameof(m.Slug), localizer["Validation_UniqueSlug"]);
        if (!ModelState.IsValid) return View(edit ? "EditCategory" : "CreateCategory", m);
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = edit ? await db.Categories.Include(c => c.Translations).SingleOrDefaultAsync(c => c.Id == m.Id) : new Category();
        if (c is null) return NotFound(); c.Slug = m.Slug;
        foreach (var lang in new[] { "en", "ar" }) {
            var t = c.Translations.FirstOrDefault(t => t.LanguageCode == lang);
            if (t is null) { t = new CategoryTranslation { LanguageCode = lang }; c.Translations.Add(t); }
            t.Name = lang == "en" ? m.NameEn : m.NameAr;
        }
        if (!edit) db.Categories.Add(c);
        await db.SaveChangesAsync(); await audit.LogAsync(edit ? "UPDATE" : "CREATE", "Category", $"Category {c.Id}: {c.Slug}"); await tx.CommitAsync();
        TempData["Success"] = "Admin_Saved";
        if (Request.Headers["X-NileShop-Async"] == "true") return RedirectToAction(nameof(EditCategory), new { id = c.Id });
        return RedirectToAction(nameof(Categories));
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)]
    public async Task<IActionResult> SetCategoryVisibility(int id, bool hidden)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = await db.Categories.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsHidden, hidden));
        if (changed == 0) return NotFound();
        await audit.LogAsync("CATEGORY_VISIBILITY", "Category", $"Category {id}; hidden {hidden}");
        await tx.CommitAsync();
        if (Request.Headers.Accept.Any(value => value?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true))
            return Json(new { hidden, buttonText = localizer[hidden ? "Show_Category" : "Hide_Category"].Value,
                statusText = localizer[hidden ? "Category_Hidden" : "Category_Visible"].Value });
        TempData["Success"] = "Admin_Saved";
        return RedirectToAction(nameof(Categories));
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)] public async Task<IActionResult> DeleteCategory(int id)
    {
        var c = await db.Categories.FindAsync(id); if (c is null) return NotFound();
        if (await db.Products.AnyAsync(p => p.CategoryId == id)) { TempData["Error"] = "Error_InUse"; return RedirectToAction(nameof(Categories)); }
        await using var tx = await db.Database.BeginTransactionAsync(); db.Categories.Remove(c);
        try { await db.SaveChangesAsync(); await audit.LogAsync("DELETE", "Category", $"Category {id}: {c.Slug}"); await tx.CommitAsync(); }
        catch (DbUpdateException) { await tx.RollbackAsync(); TempData["Error"] = "Error_InUse"; }
        return RedirectToAction(nameof(Categories));
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)] public async Task<IActionResult> UpdateOrderStatus(int orderId, string status)
    {
        if (!OrderStatuses.All.Contains(status)) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync();
        var order = await db.Orders.AsNoTracking().Include(o => o.Items).SingleOrDefaultAsync(o => o.Id == orderId);
        if (order is null) return NotFound();
        if (!OrderStatuses.CanTransition(order.Status, status)) { TempData["Error"] = "Error_StatusTransition"; return RedirectToAction("Index", "StoreAdmin"); }
        if (order.Status == status) return RedirectToAction("Index", "StoreAdmin");
        if (status == OrderStatuses.Cancelled || (await db.PaymentAttempts.AnyAsync(p => p.OrderId == orderId) && order.PaymentStatus is not ("Paid" or "Overpaid"))) {
            TempData["Error"] = "Payment_AdminReview"; return RedirectToAction("Index", "StoreAdmin");
        }
        if ((order.PaymentStatus is not ("Paid" or "Overpaid") || order.NeedsPaymentReview) && (status is OrderStatuses.Processing or OrderStatuses.Shipped or OrderStatuses.Delivered)) {
            TempData["Error"] = "Payment_AdminReview"; return RedirectToAction("Index", "StoreAdmin");
        }
        var changed = await db.Orders.Where(o => o.Id == orderId && o.Status == order.Status).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, status));
        if (changed != 1) { TempData["Error"] = "Error_StatusTransition"; return RedirectToAction("Index", "StoreAdmin"); }
        if (status == OrderStatuses.Cancelled) foreach (var item in order.Items.OrderBy(i => i.ProductId))
            await db.Products.Where(p => p.Id == item.ProductId).ExecuteUpdateAsync(s => s.SetProperty(p => p.StockQuantity, p => p.StockQuantity + item.Quantity));
        db.OrderUpdates.Add(new OrderUpdate { OrderId = orderId, Status = status });
        if (status == OrderStatuses.Shipped && !await db.OrderEmails.AnyAsync(e => e.OrderId == orderId && e.Kind == "Shipped")) db.OrderEmails.Add(new OrderEmail { OrderId = orderId, Kind = "Shipped" });
        if (status == OrderStatuses.Delivered && !await db.OrderEmails.AnyAsync(e => e.OrderId == orderId && e.Kind == "Delivered")) db.OrderEmails.Add(new OrderEmail { OrderId = orderId, Kind = "Delivered" });
        await audit.LogAsync("ORDER_STATUS", "Order", $"{order.OrderNumber}: {order.Status} -> {status}"); await tx.CommitAsync();
        TempData["Success"] = "Admin_Saved"; return RedirectToAction("Index", "StoreAdmin");
    }
    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = StaffRoles.Admin)] public async Task<IActionResult> ClearOldLogs()
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var cutoff = DateTime.UtcNow.AddDays(-30); var count = await db.AuditLogs.Where(l => l.Timestamp < cutoff).ExecuteDeleteAsync();
        await audit.LogAsync("LOG_CLEANUP", "AuditLog", $"Deleted {count} records older than {cutoff:O}"); await tx.CommitAsync();
        TempData["Success"] = "Admin_LogsCleared"; return RedirectToAction(nameof(AuditLogs));
    }
}
