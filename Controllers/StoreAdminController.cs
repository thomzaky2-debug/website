using System.Text;
using NileShop.Data;
using NileShop.Models;
using NileShop.Services;
using NileShop.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
namespace NileShop.Controllers;
// Order, customer, payment and settings work stays administrator-only; catalog moderators never reach this controller.
[Authorize(Roles = StaffRoles.Admin)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class StoreAdminController(ApplicationDbContext db, CustomerAdminService customers, WalletService wallet, ProductImageService images, OrderOperations operations, NilePayService payments, AuditService audit, IDataProtectionProvider protection, NilePayClient gateway, IOptions<NilePayOptions> gatewayOptions, Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser> users) : Controller
{
    public async Task<IActionResult> Customers(string? q, string segment = "all", int page = 1)
    {
        q = q?.Trim(); if (q?.Length > 100) q = q[..100];
        page = Math.Clamp(page, 1, 100000);
        if (segment is not ("all" or "with-orders" or "without-orders")) segment = "all";
        var query = customers.Customers();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(user => (user.Email != null && user.Email.Contains(q))
            || (user.PhoneNumber != null && user.PhoneNumber.Contains(q))
            || db.UserClaims.Any(claim => claim.UserId == user.Id && (claim.ClaimType == CustomerProfileViewModel.FullNameClaim || claim.ClaimType == CustomerProfileViewModel.WhatsAppClaim || claim.ClaimType == CustomerProfileViewModel.AddressClaim) && claim.ClaimValue != null && claim.ClaimValue.Contains(q)));
        if (segment == "with-orders") query = query.Where(user => db.Orders.Any(order => order.CustomerUserId == user.Id));
        if (segment == "without-orders") query = query.Where(user => !db.Orders.Any(order => order.CustomerUserId == user.Id));
        var count = await query.CountAsync();
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(count / 30d)));
        var users = await query.OrderBy(user => user.Email).ThenBy(user => user.Id).Skip((page - 1) * 30).Take(30).ToListAsync();
        return View(new CustomersAdminViewModel(await customers.RowsAsync(users), q, page, (int)Math.Ceiling(count / 30d), count, segment));
    }
    [HttpGet]
    public async Task<IActionResult> Customer(string id, int page = 1)
    {
        if (string.IsNullOrWhiteSpace(id)) return NotFound();
        var user = await customers.Customers().SingleOrDefaultAsync(user => user.Id == id);
        if (user is null) return NotFound();
        var customer = (await customers.RowsAsync(new[] { user })).Single();
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(customer.Orders / 20d)));
        var orders = await db.Orders.AsNoTracking().Where(order => order.CustomerUserId == id)
            .OrderByDescending(order => order.Id).Skip((page - 1) * 20).Take(20).ToListAsync();
        await OrderStatusPresentation.LoadAsync(db, orders);
        var reviews = await db.ProductReviews.AsNoTracking().Where(review => review.UserId == id)
            .Include(review => review.Product).ThenInclude(product => product.Translations).OrderByDescending(review => review.Id).Take(5).ToListAsync();
        return View(new CustomerDetailAdminViewModel(customer, await wallet.GetBalanceAsync(id),
            await db.SavedProducts.CountAsync(saved => saved.UserId == id), await db.ProductReviews.CountAsync(review => review.UserId == id),
            orders, page, (int)Math.Ceiling(customer.Orders / 20d), await wallet.GetTransactionsAsync(id, 10), reviews, await new CustomerDiscountService(db).GetAsync(id)));
    }
    public async Task<IActionResult> Reviews(int page=1)
    {
        page=Math.Clamp(page,1,100000);var query=db.ProductReviews.AsNoTracking();
        ViewData["Page"]=page;ViewData["Pages"]=(int)Math.Ceiling(await query.CountAsync()/30d);
        return View(await query.Include(r=>r.Product).ThenInclude(p=>p.Translations).OrderBy(r=>r.IsApproved).ThenByDescending(r=>r.Id).Skip((page-1)*30).Take(30).ToListAsync());
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> ModerateReview(int id,bool approved)
    {
        var review=await db.ProductReviews.FindAsync(id);if(review is null)return NotFound();review.IsApproved=approved;
        await db.SaveChangesAsync();
        await audit.LogAsync("REVIEW_MODERATED","Product",$"Review {id}; approved {approved}");return RedirectToAction(nameof(Reviews));
    }
    public async Task<IActionResult> Index(string? q, string? status, int page = 1)
    {
        q = q?.Trim(); if (q?.Length > 100) q = q[..100]; page = Math.Clamp(page,1,100000);
        var query = db.Orders.AsNoTracking();
        if (!string.IsNullOrEmpty(q)) query = query.Where(o => o.OrderNumber.Contains(q) || o.CustomerName.Contains(q) || o.CustomerEmail.Contains(q));
        if (status is "Expired" or "PaymentCancelled" or "PaymentFailed" or "Incomplete" or "AwaitingPayment") query = OrderStatusPresentation.Filter(db, query, status);
        else if (status == "review") query = query.Where(o => o.NeedsPaymentReview);
        else if (status is "Overpaid" or "Underpaid") {
            var gatewayState = status == "Overpaid" ? "OVERPAID" : "UNDERPAID";
            query = query.Where(o => o.PaymentStatus == status || (o.Status == OrderStatuses.Pending && o.PaymentStatus == "Unpaid" && !o.NeedsPaymentReview && db.PaymentAttempts.Any(p => p.OrderId == o.Id && p.SessionId != null && p.GatewayStatus == gatewayState)));
        }
        else if (status is "Paid" or "Unpaid" or "Refunded") query = query.Where(o => o.PaymentStatus == status);
        else if (OrderStatuses.All.Contains(status)) query = query.Where(o => o.Status == status);
        var count = await query.CountAsync();
        var orders = await query.OrderByDescending(o => o.Id).Skip((page-1)*30).Take(30).ToListAsync();
        await OrderStatusPresentation.LoadAsync(db, orders);
        return View(new OperationsViewModel { Orders = orders, Page=page, TotalPages=(int)Math.Ceiling(count/30d), Search=q, Status=status,
            LowStock=await db.Products.AsNoTracking().Include(p=>p.Translations).Where(p=>p.IsActive && p.StockQuantity<=5).OrderBy(p=>p.StockQuantity).Take(50).ToListAsync(),
            PendingEmails=await db.OrderEmails.CountAsync(e=>!e.Kind.StartsWith("WA:") && e.SentAt==null), FailedEmails=await db.OrderEmails.CountAsync(e=>!e.Kind.StartsWith("WA:") && e.SentAt==null && e.Attempts>=8), EmailConfigured=await db.StoreMailSettings.AnyAsync(s=>s.Enabled && s.Host!="" && s.From!="") });
    }
    public async Task<IActionResult> Order(int id)
    {
        var order=await db.Orders.AsNoTracking().Include(o=>o.Items).Include(o=>o.Updates).AsSplitQuery().SingleOrDefaultAsync(o=>o.Id==id);
        if(order is null)return NotFound();
        await OrderStatusPresentation.LoadAsync(db, new[] { order });
        ViewData["Attempt"]=await db.PaymentAttempts.AsNoTracking().Where(p=>p.OrderId==id).OrderByDescending(p=>p.CreatedAt).ThenByDescending(p=>p.Id).FirstOrDefaultAsync();
        ViewData["Emails"]=await db.OrderEmails.AsNoTracking().Where(e=>e.OrderId==id && !e.Kind.StartsWith("WA:")).ToListAsync();
        var prefix=order.OrderNumber;
        ViewData["Audit"]=await db.AuditLogs.AsNoTracking().Where(a=>a.EntityName=="Order" && a.Details!=null && a.Details.StartsWith(prefix)).OrderByDescending(a=>a.Timestamp).Take(50).ToListAsync();
        return View(order);
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Reconcile(int id, CancellationToken ct)
    {
        var attempt=await db.PaymentAttempts.AsNoTracking().Where(p=>p.OrderId==id).OrderByDescending(p=>p.CreatedAt).ThenByDescending(p=>p.Id).FirstOrDefaultAsync(ct);
        try {
            if(attempt is not null) {
                if(attempt.SessionId is null) {
                    var order=await db.Orders.AsNoTracking().Include(o=>o.Items).SingleAsync(o=>o.Id==id,ct);
                    attempt=await payments.StartAsync(order,ct); // Same persisted key and payload resolve an uncertain creation.
                }
                await payments.ReconcileAsync(attempt.Id,ct);
                await audit.LogAsync("PAYMENT_RECONCILE","Order",$"Order {id}");
            }
        } catch(NilePayException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id,string reason,bool reviewed,CancellationToken ct)
    {
        if(!reviewed || string.IsNullOrWhiteSpace(reason) || reason.Length>200)return BadRequest();
        if(!await db.Orders.AnyAsync(o=>o.Id==id,ct))return NotFound();
        try{await operations.CancelUnpaidAsync(id,reason,ct);TempData["Success"]="Admin_Saved";}catch(NilePayException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Refund(int id,string reference,bool confirmed,bool restock,CancellationToken ct)
    {
        if(!confirmed || string.IsNullOrWhiteSpace(reference) || reference.Length>200)return BadRequest();
        if(!await db.Orders.AnyAsync(o=>o.Id==id,ct))return NotFound();
        try{await operations.RecordRefundAsync(id,reference.Trim(),restock,ct);TempData["Success"]="Admin_Saved";}catch(NilePayException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Dispatch(int id,string carrier,string trackingNumber,string? trackingUrl)
    {
        if(string.IsNullOrWhiteSpace(carrier)||carrier.Length>100||string.IsNullOrWhiteSpace(trackingNumber)||trackingNumber.Length>100){TempData["Error"]="Order_Dispatch_Invalid";return RedirectToAction(nameof(Order),new{id});}
        if(!string.IsNullOrWhiteSpace(trackingUrl) && (trackingUrl.Length>800 || !Uri.TryCreate(trackingUrl,UriKind.Absolute,out var url)||url.Scheme!="https"||!string.IsNullOrEmpty(url.UserInfo))){TempData["Error"]="Order_Dispatch_Invalid_Url";return RedirectToAction(nameof(Order),new{id});}
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var order=await db.Orders.SingleOrDefaultAsync(o=>o.Id==id);if(order is null)return NotFound();
        if(order.PaymentStatus is not ("Paid" or "Overpaid")||order.NeedsPaymentReview||order.Status is not (OrderStatuses.Processing or OrderStatuses.Shipped)){TempData["Error"]="Order_Dispatch_Unavailable";return RedirectToAction(nameof(Order),new{id});}
        var firstDispatch=order.Status!=OrderStatuses.Shipped;
        order.Carrier=carrier.Trim();order.TrackingNumber=trackingNumber.Trim();order.TrackingUrl=trackingUrl;
        if(firstDispatch){order.Status=OrderStatuses.Shipped;order.Updates.Add(new OrderUpdate{Status="Shipped"});db.OrderEmails.Add(new OrderEmail{OrderId=id,Kind="Shipped"});}
        await audit.LogAsync("DISPATCH","Order",order.OrderNumber);await tx.CommitAsync();
        TempData["Success"]=firstDispatch?"Order_Dispatched":"Order_Tracking_Updated";
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Deliver(int id)
    {
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var order=await db.Orders.SingleOrDefaultAsync(o=>o.Id==id);if(order is null)return NotFound();
        if(order.PaymentStatus is not ("Paid" or "Overpaid")||order.NeedsPaymentReview||order.Status!=OrderStatuses.Shipped)return BadRequest();
        order.Status=OrderStatuses.Delivered;
        order.Updates.Add(new OrderUpdate{Status=OrderStatuses.Delivered});
        if(!await db.OrderEmails.AnyAsync(e=>e.OrderId==id && e.Kind=="Delivered"))
            db.OrderEmails.Add(new OrderEmail{OrderId=id,Kind="Delivered"});
        await audit.LogAsync("DELIVER","Order",order.OrderNumber);await tx.CommitAsync();
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Order),new{id});
    }
    async Task<Microsoft.AspNetCore.Identity.IdentityUser?> CustomerForActionAsync(string id)
    {
        if(string.IsNullOrWhiteSpace(id))return null;
        var user=await users.FindByIdAsync(id);
        return user is null||await users.IsInRoleAsync(user,StaffRoles.Admin)||await users.IsInRoleAsync(user,StaffRoles.ContentManager)?null:user;
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> SetCustomerDiscount(string id,string amount)
    {
        var user=await CustomerForActionAsync(id);if(user is null)return NotFound();
        if(!decimal.TryParse((amount??"").Trim().Replace(',','.'),System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var value)||!await new CustomerDiscountService(db).SetAsync(id,value)){TempData["Error"]="Customer_Discount_Invalid";return RedirectToAction(nameof(Customer),new{id});}
        await audit.LogAsync("CUSTOMER_DISCOUNT","Customer",value>0?$"{user.Email}: {value:0.##} EGP off every unit":$"{user.Email}: customer discount removed");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Customer),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> BlockCustomer(string id,string reason,bool confirmed)
    {
        reason=(reason??"").Trim();
        if(!confirmed||reason.Length is 0 or > 120)return BadRequest();
        var user=await CustomerForActionAsync(id);if(user is null)return NotFound();
        await users.SetLockoutEnabledAsync(user,true);
        await users.SetLockoutEndDateAsync(user,AccountBlock.BlockedUntil);
        await users.UpdateSecurityStampAsync(user);
        await audit.LogAsync("CUSTOMER_BLOCK","Customer",$"{user.Email} blocked (reason: {reason})");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Customer),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> UnblockCustomer(string id)
    {
        var user=await CustomerForActionAsync(id);if(user is null)return NotFound();
        await users.SetLockoutEndDateAsync(user,null);
        await users.ResetAccessFailedCountAsync(user);
        await audit.LogAsync("CUSTOMER_UNBLOCK","Customer",$"{user.Email} unblocked");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Customer),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCustomer(string id,string confirmEmail,string reason,CancellationToken ct)
    {
        reason=(reason??"").Trim();
        var user=await CustomerForActionAsync(id);if(user is null)return NotFound();
        if(reason.Length is 0 or > 120||!string.Equals((confirmEmail??"").Trim(),user.Email,StringComparison.OrdinalIgnoreCase))return BadRequest();
        if(await wallet.GetBalanceAsync(id,ct)>0){TempData["Error"]="Customer_Delete_Wallet";return RedirectToAction(nameof(Customer),new{id});}
        var active=await db.Orders.AnyAsync(o=>o.CustomerUserId==id && o.Status!=OrderStatuses.Cancelled && o.Status!=OrderStatuses.Delivered,ct);
        if(active){TempData["Error"]="Customer_Delete_Active_Orders";return RedirectToAction(nameof(Customer),new{id});}
        var email=user.Email;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await db.Orders.Where(o=>o.CustomerUserId==id).ExecuteUpdateAsync(s=>s.SetProperty(o=>o.CustomerUserId,(string?)null),ct);
        await db.SavedProducts.Where(x=>x.UserId==id).ExecuteDeleteAsync(ct);
        await db.ProductReviews.Where(x=>x.UserId==id).ExecuteDeleteAsync(ct);
        await db.NotificationReads.Where(x=>x.UserId==id).ExecuteDeleteAsync(ct);
        await db.ConfirmedPhoneOwners.Where(x=>x.UserId==id).ExecuteDeleteAsync(ct);
        var result=await users.DeleteAsync(user);
        if(!result.Succeeded){await tx.RollbackAsync(ct);TempData["Error"]="Error";return RedirectToAction(nameof(Customer),new{id});}
        await tx.CommitAsync(ct);
        await audit.LogAsync("CUSTOMER_DELETE","Customer",$"{email} deleted; orders kept without account link (reason: {reason})");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Customers));
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> AddNote(int id,string note)
    {
        note=(note??"").Trim();
        if(note.Length is 0 or > 300)return BadRequest();
        var order=await db.Orders.AsNoTracking().SingleOrDefaultAsync(o=>o.Id==id);if(order is null)return NotFound();
        await audit.LogAsync("ORDER_NOTE","Order",$"{order.OrderNumber}: {note}");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> EditDetails(int id,string customerName,string customerEmail,string customerPhone,string shippingAddress,string reason,bool confirmed)
    {
        customerName=(customerName??"").Trim();customerEmail=(customerEmail??"").Trim();customerPhone=(customerPhone??"").Trim();shippingAddress=(shippingAddress??"").Trim();reason=(reason??"").Trim();
        if(!confirmed||reason.Length is 0 or > 120||customerName.Length is 0 or > 150||customerPhone.Length is 0 or > 30||shippingAddress.Length is 0 or > 1000||customerEmail.Length is 0 or > 254||!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(customerEmail))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var order=await db.Orders.SingleOrDefaultAsync(o=>o.Id==id);if(order is null)return NotFound();
        if(order.Status is not (OrderStatuses.Pending or OrderStatuses.Processing)){TempData["Error"]="Order_Edit_Locked";return RedirectToAction(nameof(Order),new{id});}
        var changes=new List<string>();
        void Diff(string label,string oldV,string newV){if(oldV!=newV)changes.Add($"{label}: {oldV} > {newV}");}
        Diff("name",order.CustomerName,customerName);Diff("email",order.CustomerEmail,customerEmail);Diff("phone",order.CustomerPhone,customerPhone);Diff("address",order.ShippingAddress,shippingAddress);
        if(changes.Count==0){await tx.RollbackAsync();return RedirectToAction(nameof(Order),new{id});}
        order.CustomerName=customerName;order.CustomerEmail=customerEmail;order.CustomerPhone=customerPhone;order.ShippingAddress=shippingAddress;
        await audit.LogAsync("ORDER_EDIT","Order",$"{order.OrderNumber}: {string.Join("; ",changes)} (reason: {reason})");
        await tx.CommitAsync();TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> RevertStatus(int id,string reason,bool confirmed)
    {
        reason=(reason??"").Trim();
        if(!confirmed||reason.Length is 0 or > 120)return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var order=await db.Orders.SingleOrDefaultAsync(o=>o.Id==id);if(order is null)return NotFound();
        var previous=order.Status switch{OrderStatuses.Delivered=>OrderStatuses.Shipped,OrderStatuses.Shipped=>OrderStatuses.Processing,_=>null};
        if(previous is null){TempData["Error"]="Order_Revert_Unavailable";return RedirectToAction(nameof(Order),new{id});}
        var from=order.Status;order.Status=previous;order.Updates.Add(new OrderUpdate{Status=previous});
        await audit.LogAsync("ORDER_REVERT","Order",$"{order.OrderNumber}: {from} > {previous} (reason: {reason})");
        await tx.CommitAsync();TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> ForceCancelUnpaid(int id,string reason,bool confirmed,CancellationToken ct)
    {
        reason=(reason??"").Trim();
        if(!confirmed||reason.Length is 0 or > 120)return BadRequest();
        var order=await db.Orders.AsNoTracking().SingleOrDefaultAsync(o=>o.Id==id,ct);if(order is null)return NotFound();
        if(order.PaymentStatus!="Unpaid"||order.PaidAt!=null||order.Status==OrderStatuses.Cancelled||order.InventoryReleased||order.Status is OrderStatuses.Shipped or OrderStatuses.Delivered){TempData["Error"]="Order_ForceCancel_Unavailable";return RedirectToAction(nameof(Order),new{id});}
        var done=await payments.ReleaseInventoryIfUnpaidAsync(id,"admin force-cancel: "+reason,ct);
        if(!done){TempData["Error"]="Order_ForceCancel_Unavailable";return RedirectToAction(nameof(Order),new{id});}
        await audit.LogAsync("ORDER_FORCE_CANCEL","Order",$"{order.OrderNumber}: unpaid order cancelled by admin, stock and wallet credit restored (reason: {reason})");
        TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Order),new{id});
    }
    public async Task<IActionResult> PaymentIssues()
    {
        var cutoff=DateTime.UtcNow.AddMinutes(-60);
        var orders=await db.Orders.AsNoTracking().Where(o=>o.NeedsPaymentReview||o.PaymentStatus=="Underpaid"||(o.PaymentStatus=="Unpaid"&&o.Status==OrderStatuses.Pending&&o.CreatedAt<cutoff))
            .OrderByDescending(o=>o.Id).Take(100).ToListAsync();
        await OrderStatusPresentation.LoadAsync(db,orders);
        var rows=orders.Select(o=>(Order:o,Kind:o.NeedsPaymentReview?"Review":o.PaymentStatus=="Underpaid"?"Underpaid":"Stuck")).ToList();
        return View(rows);
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkPaid(int id,string reference,string reason,bool confirmed,CancellationToken ct)
    {
        reference=(reference??"").Trim();reason=(reason??"").Trim();
        if(!confirmed||reference.Length is < 3 or > 120||reason.Length is 0 or > 120)return BadRequest();
        var order=await db.Orders.AsNoTracking().SingleOrDefaultAsync(o=>o.Id==id,ct);if(order is null)return NotFound();
        try{
            var amount=await operations.MarkPaidManuallyAsync(id,ct);
            await audit.LogAsync("PAYMENT_MANUAL_PAID","Order",$"{order.OrderNumber}: marked paid by admin, {amount.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)} EGP, ref {reference} (reason: {reason}). No gateway call.");
            TempData["Success"]="Admin_Saved";
        }catch(NilePayException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> DismissReview(int id,string reason,bool confirmed,CancellationToken ct)
    {
        reason=(reason??"").Trim();
        if(!confirmed||reason.Length is 0 or > 120)return BadRequest();
        if(!await db.Orders.AnyAsync(o=>o.Id==id,ct))return NotFound();
        try{
            var number=await operations.DismissReviewAsync(id,ct);
            await audit.LogAsync("PAYMENT_REVIEW_DISMISSED","Order",$"{number}: payment review flag cleared by admin (reason: {reason})");
            TempData["Success"]="Admin_Saved";
        }catch(NilePayException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Order),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryEmail(int id)
    {
        var email=await db.OrderEmails.FindAsync(id);if(email is null)return NotFound();
        if(email.SentAt is null){email.Attempts=0;email.NextAttemptAt=DateTime.UtcNow;email.LastError=null;await audit.LogAsync("EMAIL_RETRY","Order",$"Order {email.OrderId}");}
        return RedirectToAction(nameof(Order),new{id=email.OrderId});
    }
    async Task SettingsData() {
        ViewData["Shipping"]=await db.ShippingMethods.AsNoTracking().OrderBy(s=>s.Id).ToListAsync();
        ViewData["GatewayReady"]=gateway.Ready;
        ViewData["GatewayOrigin"]=gatewayOptions.Value.ApiUrl;
        ViewData["PublicUrl"]=gatewayOptions.Value.PublicUrl;
        var mail=await db.StoreMailSettings.AsNoTracking().OrderBy(s => s.Id).FirstAsync();
        ViewData["Mail"]=new MailSettingsViewModel { Enabled=mail.Enabled,Host=mail.Host,Port=mail.Port,Username=mail.Username,HasPassword=!string.IsNullOrEmpty(mail.EncryptedPassword),From=mail.From,EnableSsl=mail.EnableSsl };
    }
    public async Task<IActionResult> Settings()
    {
        await SettingsData();
        var settings = await db.StoreSettings.AsNoTracking().OrderBy(s => s.Id).FirstAsync();
        settings.ReturnsPolicyEn = ReturnPolicyWindow.Apply(settings.ReturnsPolicyEn, settings.ReturnDays, arabic: false);
        settings.ReturnsPolicyAr = ReturnPolicyWindow.Apply(settings.ReturnsPolicyAr, settings.ReturnDays, arabic: true);
        return View(settings);
    }
    // Each settings section posts only its own fields with a section key, so saving
    // one section can never overwrite the stored values of another.
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(StoreSettings model, string? section)
    {
        if(section=="social")
        {
            model.FacebookUrl = NormalizeSocialUrl(model.FacebookUrl, nameof(model.FacebookUrl));
            model.WhatsAppUrl = NormalizeSocialUrl(model.WhatsAppUrl, nameof(model.WhatsAppUrl), allowPhone: true);
        }
        if(section=="returns")
        {
            model.ReturnsPolicyEn = ReturnPolicyWindow.Apply(model.ReturnsPolicyEn, model.ReturnDays, arabic: false);
            model.ReturnsPolicyAr = ReturnPolicyWindow.Apply(model.ReturnsPolicyAr, model.ReturnDays, arabic: true);
        }
        if(!ModelState.IsValid){await SettingsData();return View(await SettingsPageModel(model,section));}
        var settings=await db.StoreSettings.OrderBy(s => s.Id).FirstAsync();
        var details=$"Updated {section} settings";
        switch(section)
        {
            case "contact":
                settings.ContactEmail=model.ContactEmail;settings.ContactPhone=model.ContactPhone;settings.AddressEn=model.AddressEn;settings.AddressAr=model.AddressAr;break;
            case "social":
                settings.FacebookUrl=model.FacebookUrl;settings.WhatsAppUrl=model.WhatsAppUrl;break;
            case "free-delivery":
                settings.FreeDeliveryOfferEnabled=model.FreeDeliveryOfferEnabled;settings.FreeDeliveryOfferThreshold=model.FreeDeliveryOfferThreshold;settings.FreeDeliveryOfferLabelEn=model.FreeDeliveryOfferLabelEn;settings.FreeDeliveryOfferLabelAr=model.FreeDeliveryOfferLabelAr;break;
            case "delivery":
                settings.DeliveryPolicyEn=model.DeliveryPolicyEn;settings.DeliveryPolicyAr=model.DeliveryPolicyAr;break;
            case "returns":
                settings.ReturnDays=model.ReturnDays;settings.CheckoutSessionLifetimeMinutes=model.CheckoutSessionLifetimeMinutes;settings.ReturnsPolicyEn=model.ReturnsPolicyEn;settings.ReturnsPolicyAr=model.ReturnsPolicyAr;break;
            case "content-pricing":
                details=$"Content manager markup {settings.ContentManagerMarkupPercent:0.##}% -> {model.ContentManagerMarkupPercent:0.##}%";
                settings.ContentManagerMarkupPercent=model.ContentManagerMarkupPercent;break;
            default:
                return BadRequest();
        }
        await db.SaveChangesAsync();
        await audit.LogAsync("STORE_SETTINGS","Store",details);TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Settings),new{anchor=section});
    }
    // On a validation error the view still needs every section's values: refill from
    // the database and overlay only the posted section so the admin keeps their input.
    async Task<StoreSettings> SettingsPageModel(StoreSettings? posted, string? section)
    {
        var settings=await db.StoreSettings.AsNoTracking().OrderBy(s => s.Id).FirstAsync();
        if(posted is not null)switch(section)
        {
            case "contact": settings.ContactEmail=posted.ContactEmail;settings.ContactPhone=posted.ContactPhone;settings.AddressEn=posted.AddressEn;settings.AddressAr=posted.AddressAr;break;
            case "social": settings.FacebookUrl=posted.FacebookUrl;settings.WhatsAppUrl=posted.WhatsAppUrl;break;
            case "free-delivery": settings.FreeDeliveryOfferEnabled=posted.FreeDeliveryOfferEnabled;settings.FreeDeliveryOfferThreshold=posted.FreeDeliveryOfferThreshold;settings.FreeDeliveryOfferLabelEn=posted.FreeDeliveryOfferLabelEn;settings.FreeDeliveryOfferLabelAr=posted.FreeDeliveryOfferLabelAr;break;
            case "delivery": settings.DeliveryPolicyEn=posted.DeliveryPolicyEn;settings.DeliveryPolicyAr=posted.DeliveryPolicyAr;break;
            case "returns": settings.ReturnDays=posted.ReturnDays;settings.CheckoutSessionLifetimeMinutes=posted.CheckoutSessionLifetimeMinutes;settings.ReturnsPolicyEn=posted.ReturnsPolicyEn;settings.ReturnsPolicyAr=posted.ReturnsPolicyAr;break;
            case "content-pricing": settings.ContentManagerMarkupPercent=posted.ContentManagerMarkupPercent;break;
        }
        settings.ReturnsPolicyEn = ReturnPolicyWindow.Apply(settings.ReturnsPolicyEn, settings.ReturnDays, arabic: false);
        settings.ReturnsPolicyAr = ReturnPolicyWindow.Apply(settings.ReturnsPolicyAr, settings.ReturnDays, arabic: true);
        return settings;
    }
    string? NormalizeSocialUrl(string? raw, string field, bool allowPhone = false)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (allowPhone && !value.Contains("://", StringComparison.Ordinal))
        {
            var digits = new string(value.Where(char.IsDigit).ToArray());
            if (digits.Length >= 8 && digits.Length <= 15 && value.All(c => char.IsDigit(c) || c is '+' or ' ' or '-' or '(' or ')'))
            {
                if (digits.StartsWith("01") && digits.Length == 11) digits = "2" + digits;
                return "https://wa.me/" + digits;
            }
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo))
            return uri.AbsoluteUri;
        ModelState.AddModelError(field, "Validation_SocialUrl");
        return value;
    }
    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<IActionResult> HeroImage(IFormFile? heroImage, bool reset = false)
    {
        var settings = await db.StoreSettings.OrderBy(s => s.Id).FirstAsync();
        if (reset) settings.HeroImageUrl = null;
        else {
            if (heroImage is null || heroImage.Length == 0) {
                TempData["Error"] = "Hero_Image_Required";
                return RedirectToAction(nameof(Settings), new { anchor = "appearance" });
            }
            try { settings.HeroImageUrl = (await images.SaveAsync(new[] { heroImage })).Single(); }
            catch (InvalidDataException) {
                TempData["Error"] = "Images_Invalid";
                return RedirectToAction(nameof(Settings), new { anchor = "appearance" });
            }
        }
        await audit.LogAsync("HERO_IMAGE_UPDATED", "Store", reset ? "Restored default homepage image" : "Updated homepage image");
        TempData["Success"] = "Admin_Saved";
        return RedirectToAction(nameof(Settings), new { anchor = "appearance" });
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Mail(MailSettingsViewModel model)
    {
        if(!ModelState.IsValid || model.NewPassword?.Length>500 || (model.Enabled && (string.IsNullOrWhiteSpace(model.Host)||string.IsNullOrWhiteSpace(model.From)||!model.EnableSsl)))return BadRequest();
        var mail=await db.StoreMailSettings.OrderBy(s => s.Id).FirstAsync();
        mail.Enabled=model.Enabled;mail.Host=model.Host?.Trim()??"";mail.Port=model.Port;mail.Username=model.Username?.Trim()??"";mail.From=model.From?.Trim()??"";mail.EnableSsl=model.EnableSsl;
        if(!string.IsNullOrEmpty(model.NewPassword))mail.EncryptedPassword=protection.CreateProtector("NileShop.SMTP.v1").Protect(model.NewPassword);
        await db.SaveChangesAsync();
        await audit.LogAsync("SMTP_SETTINGS","Store","Updated mail delivery settings");TempData["Success"]="Admin_Saved";return RedirectToAction(nameof(Settings),new{anchor="email"});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Shipping(ShippingMethod model)
    {
        if(!ModelState.IsValid||model.MaxDays<model.MinDays||decimal.Round(model.Fee,2)!=model.Fee)return BadRequest();
        if(model.Id==0)db.ShippingMethods.Add(model);
        else {var shipping=await db.ShippingMethods.FindAsync(model.Id);if(shipping is null)return NotFound();db.Entry(shipping).CurrentValues.SetValues(model);}
        await audit.LogAsync("SHIPPING_SETTINGS","Shipping",$"Method {model.Id}");return RedirectToAction(nameof(Settings));
    }
    async Task<ReportViewModel> Report(DateTime? from,DateTime? to)
    {
        var start=(from??CairoTime.Now.AddDays(-30)).Date;var end=(to??CairoTime.Now).Date;
        if(end<start)end=start;if((end-start).TotalDays>366)start=end.AddDays(-366);
        var until=end.AddDays(1);
        // Report days are Cairo days; stored times are UTC, so convert the day boundaries.
        var startUtc=CairoTime.ToUtc(start);var untilUtc=CairoTime.ToUtc(until);
        var paid=await db.Orders.AsNoTracking().Where(o=>o.PaidAt>=startUtc&&o.PaidAt<untilUtc).Select(o=>new {o.PaidAt,o.TotalAmount}).ToListAsync();
        var days=paid.GroupBy(o=>CairoTime.FromUtc(o.PaidAt!.Value).Date).Select(g=>new SalesDay(g.Key,g.Count(),g.Sum(o=>o.TotalAmount))).OrderBy(x=>x.Date).ToList();
        var refunds=(await db.Orders.AsNoTracking().Where(o=>o.RefundedAt>=startUtc&&o.RefundedAt<untilUtc).Select(o=>o.TotalAmount).ToListAsync()).Sum();
        return new(start,end,days,refunds);
    }
    static DateTime? ParseReportDate(string? value)
    {
        if(System.DateTime.TryParseExact(value,new[]{"dd/MM/yyyy","yyyy-MM-dd"},System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var d))return d;
        return null;
    }
    public async Task<IActionResult> Reports(string? from,string? to)=>View(await Report(ParseReportDate(from),ParseReportDate(to)));
    // Staff access is administrator-only: granting the content-manager role is a permission change.
    [HttpGet]
    public async Task<IActionResult> ContentManagers()
    {
        var managers = await users.GetUsersInRoleAsync(StaffRoles.ContentManager);
        return View(new ContentManagersViewModel(managers.OrderBy(user => user.Email, StringComparer.OrdinalIgnoreCase)
            .Select(user => new ContentManagerRow(user.Id, user.Email ?? "", user.EmailConfirmed)).ToList()));
    }
    // The administrator creates the staff account itself: email, initial password, role, one step.
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateContentManager(string email,string password,string confirmPassword)
    {
        email=(email??"").Trim();
        if(email.Length is 0 or > 254 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@')){TempData["Error"]="Staff_Email_Invalid";return RedirectToAction(nameof(ContentManagers));}
        if(string.IsNullOrWhiteSpace(password)){TempData["Error"]="Staff_Password_Required";return RedirectToAction(nameof(ContentManagers));}
        if(!string.Equals(password,confirmPassword,System.StringComparison.Ordinal)){TempData["Error"]="Staff_Password_Mismatch";return RedirectToAction(nameof(ContentManagers));}
        if(await users.FindByEmailAsync(email) is not null){TempData["Error"]="Staff_Email_Taken";return RedirectToAction(nameof(ContentManagers));}
        var user=new Microsoft.AspNetCore.Identity.IdentityUser{UserName=email,Email=email};
        if(!(await users.CreateAsync(user,password)).Succeeded){TempData["Error"]="Staff_Password_Weak";return RedirectToAction(nameof(ContentManagers));}
        if(!(await users.AddToRoleAsync(user,StaffRoles.ContentManager)).Succeeded){await users.DeleteAsync(user);TempData["Error"]="Staff_Change_Failed";return RedirectToAction(nameof(ContentManagers));}
        await audit.LogAsync("CONTENT_MANAGER_CREATED","User",$"{email} created with {StaffRoles.ContentManager}");
        TempData["Success"]="Staff_Created";return RedirectToAction(nameof(ContentManagers));
    }
    // Per-person trail: every audit row this account produced (product changes, sign-ins).
    [HttpGet]
    public async Task<IActionResult> ContentManagerActivity(string id,int page=1)
    {
        var user=string.IsNullOrWhiteSpace(id)?null:await users.FindByIdAsync(id);
        if(user is null)return NotFound();
        if(!await users.IsInRoleAsync(user,StaffRoles.ContentManager)&&!await users.IsInRoleAsync(user,StaffRoles.Admin))return NotFound();
        page=Math.Clamp(page,1,100000);
        var email=user.Email??"";
        var query=db.AuditLogs.AsNoTracking().Where(log=>log.UserEmail==email);
        var count=await query.CountAsync();
        var logs=await query.OrderByDescending(log=>log.Id).Skip((page-1)*50).Take(50).ToListAsync();
        return View(new ContentManagerActivityViewModel(user.Id,email,user.EmailConfirmed,logs,page,Math.Max(1,(int)Math.Ceiling(count/50d)),count));
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> AddContentManager(string email)
    {
        email=(email??"").Trim();
        if(email.Length is 0 or > 254){TempData["Error"]="Staff_UserNotFound";return RedirectToAction(nameof(ContentManagers));}
        var user=await users.FindByEmailAsync(email);
        if(user is null){TempData["Error"]="Staff_UserNotFound";return RedirectToAction(nameof(ContentManagers));}
        if(await users.IsInRoleAsync(user,StaffRoles.Admin)){TempData["Error"]="Staff_AlreadyAdmin";return RedirectToAction(nameof(ContentManagers));}
        if(await users.IsInRoleAsync(user,StaffRoles.ContentManager)){TempData["Error"]="Staff_AlreadyManager";return RedirectToAction(nameof(ContentManagers));}
        if(!(await users.AddToRoleAsync(user,StaffRoles.ContentManager)).Succeeded){TempData["Error"]="Staff_Change_Failed";return RedirectToAction(nameof(ContentManagers));}
        // Roles live in the auth cookie, so re-stamp the account to make the change take effect on the next request.
        await users.UpdateSecurityStampAsync(user);
        await audit.LogAsync("CONTENT_MANAGER_ADDED","User",$"{user.Email} granted {StaffRoles.ContentManager}");
        TempData["Success"]="Staff_Added";return RedirectToAction(nameof(ContentManagers));
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveContentManager(string id)
    {
        var user=string.IsNullOrWhiteSpace(id)?null:await users.FindByIdAsync(id);
        if(user is null)return NotFound();
        if(!(await users.RemoveFromRoleAsync(user,StaffRoles.ContentManager)).Succeeded){TempData["Error"]="Staff_Change_Failed";return RedirectToAction(nameof(ContentManagers));}
        await users.UpdateSecurityStampAsync(user);
        await audit.LogAsync("CONTENT_MANAGER_REMOVED","User",$"{user.Email} lost {StaffRoles.ContentManager}");
        TempData["Success"]="Staff_Removed";return RedirectToAction(nameof(ContentManagers));
    }
    public async Task<IActionResult> Export(string? from,string? to)
    {
        var report=await Report(ParseReportDate(from),ParseReportDate(to));var csv="Date,Orders,CollectedEGP\r\n"+string.Join("\r\n",report.Days.Select(d=>$"{d.Date:yyyy-MM-dd},{d.Orders},{d.Collected.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture)}"));
        return File(Encoding.UTF8.GetBytes(csv),"text/csv","nileshop-sales.csv");
    }
}
