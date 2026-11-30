using Microsoft.EntityFrameworkCore;
using NileShop.Data;
using System.Globalization;
namespace NileShop.Services;

/// <summary>A fixed amount (EGP) an admin takes off every unit a chosen customer account buys. Stored as a claim on the account, so it needs no database change.</summary>
public class CustomerDiscountService(ApplicationDbContext db)
{
    public const string ClaimType = "nileshop:customer-discount-per-unit";
    public const decimal Max = 100000m;
    /// <summary>Unit price after the customer discount, rounded to piasters, never below 0.01.</summary>
    public static decimal Apply(decimal unitPrice, decimal discount) => discount <= 0 || unitPrice <= 0.01m ? unitPrice : Math.Max(decimal.Round(unitPrice - discount, 2, MidpointRounding.AwayFromZero), 0.01m);
    public static decimal Parse(string? value) => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0 && v <= Max ? decimal.Round(v, 2) : 0m;
    public async Task<decimal> GetAsync(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return 0m;
        return Parse(await db.UserClaims.AsNoTracking().Where(c => c.UserId == userId && c.ClaimType == ClaimType).OrderByDescending(c => c.Id).Select(c => c.ClaimValue).FirstOrDefaultAsync());
    }
    /// <summary>Sets the amount, or removes it when amount is 0. Returns false when the amount is invalid.</summary>
    public async Task<bool> SetAsync(string userId, decimal amount)
    {
        if (amount < 0 || amount > Max || decimal.Round(amount, 2) != amount) return false;
        var rows = await db.UserClaims.Where(c => c.UserId == userId && c.ClaimType == ClaimType).ToListAsync();
        db.UserClaims.RemoveRange(rows);
        if (amount > 0) db.UserClaims.Add(new Microsoft.AspNetCore.Identity.IdentityUserClaim<string> { UserId = userId, ClaimType = ClaimType, ClaimValue = amount.ToString("0.##", CultureInfo.InvariantCulture) });
        await db.SaveChangesAsync();
        return true;
    }
}
