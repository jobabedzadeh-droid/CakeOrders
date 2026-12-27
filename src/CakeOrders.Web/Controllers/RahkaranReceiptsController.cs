using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.Integrations.Rahkaran;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = "Admin")]
public sealed class RahkaranReceiptsController(
    CakeOrdersDbContext db,
    RahkaranReceiptOutboxWorker receiptWorker) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var rawItems = await db.RahkaranReceiptOutbox
            .AsNoTracking()
            .Include(x => x.Order)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(100)
            .Select(x => new
            {
                x.Id,
                x.OrderId,
                OrderNumber = x.Order.OrderNumber,
                x.OrderCashPaymentId,
                x.PaymentTransactionId,
                x.Order.CustomerName,
                x.Order.CustomerPhone,
                x.Source,
                x.Purpose,
                x.IsRetailInvoice,
                x.InvoiceSubmissionUncertain,
                x.Status,
                x.Amount,
                x.CreatedAtUtc,
                x.RemoteReceiptId,
                x.RemoteReceiptNumber,
                x.LastError
            })
            .ToListAsync(cancellationToken);

        var items = rawItems
            .Select(x => new RahkaranReceiptOutboxRowViewModel
            {
                Id = x.Id,
                OrderId = x.OrderId,
                OrderNumber = x.OrderNumber,
                LocalDocumentNumber = RahkaranReceiptOutboxWorker.BuildDocumentNumber(
                    x.OrderNumber,
                    x.OrderCashPaymentId,
                    x.PaymentTransactionId,
                    x.Id),
                CustomerName = x.CustomerName,
                CustomerPhone = x.CustomerPhone,
                Source = x.Source,
                Purpose = x.Purpose,
                IsRetailInvoice = x.IsRetailInvoice,
                InvoiceSubmissionUncertain = x.InvoiceSubmissionUncertain,
                Status = x.Status,
                Amount = x.Amount,
                CreatedAtUtc = x.CreatedAtUtc,
                RemoteReceiptId = x.RemoteReceiptId,
                RemoteReceiptNumber = x.RemoteReceiptNumber,
                LastError = x.LastError
            })
            .ToList();

        return View(new RahkaranReceiptOutboxListViewModel { Items = items });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Dispatch(long id, long? returnOrderId, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return BadRequest();

        var status = await receiptWorker.DispatchSpecificAsync(id, cancellationToken);
        if (status is null)
        {
            TempData["Error"] = "این رسید دیگر در وضعیت «در انتظار ارسال» نیست یا قبلاً توسط پردازش دیگری دریافت شده است.";
            return RedirectBack(returnOrderId);
        }

        if (status == RahkaranReceiptSyncStatus.Succeeded)
            TempData["Success"] = "رسید انتخاب‌شده با موفقیت در راهکاران ثبت شد.";
        else
            TempData["Error"] = "ارسال رسید به نتیجه قطعی موفقیت نرسید و به وضعیت «نیازمند بررسی» منتقل شد. پیش از تلاش مجدد، جزئیات خطا و وضعیت راهکاران را بررسی کنید.";

        return RedirectBack(returnOrderId);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Retry(long id, long? returnOrderId, bool confirmedInvoiceAbsent, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return BadRequest();

        var outcome = await receiptWorker.RetryWithVerificationAsync(id, cancellationToken, confirmedInvoiceAbsent);
        if (outcome is null)
        {
            TempData["Error"] = "این رسید در وضعیت «در انتظار ارسال» یا «نیازمند بررسی» نیست.";
            return RedirectBack(returnOrderId);
        }

        if (outcome.AlreadyRegisteredInRahkaran)
        {
            TempData["Success"] = $"شماره رسید ({outcome.DocumentNumber}) قبلاً در راهکاران ثبت شده بود؛ از ارسال تکراری جلوگیری شد و وضعیت به «ثبت‌شده» تغییر یافت.";
        }
        else if (outcome.Status == RahkaranReceiptSyncStatus.Succeeded)
        {
            TempData["Success"] = $"شماره رسید ({outcome.DocumentNumber}) بررسی شد (قبلاً ثبت نشده بود) و با موفقیت در راهکاران ثبت شد.";
        }
        else
        {
            TempData["Error"] = outcome.ErrorMessage
                ?? "ارسال مجدد رسید ناموفق بود. جزئیات خطا در ردیف رسید ثبت شده است.";
        }

        return RedirectBack(returnOrderId);
    }

    private IActionResult RedirectBack(long? returnOrderId) =>
        returnOrderId is > 0
            ? RedirectToAction("Details", "Orders", new { id = returnOrderId.Value })
            : RedirectToAction(nameof(Index));
}
