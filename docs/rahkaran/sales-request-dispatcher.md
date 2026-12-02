# Dispatcher سفارش فروش خرده‌فروشی راهکاران (Retail API + Outbox)

## رفتار اجرایی
- سفارش فقط از رکورد Outbox ایجاد می‌شود؛ Outbox در همان تراکنش تغییر وضعیت سفارش به `Confirmed` درج می‌شود.
- پس از لاگین RSA (`AuthenticationService.svc/session` و `login` و بررسی `GetAllCashes`)، در صورت تنظیم `Rahkaran:MachineName` (پیش‌فرض `IT-ADMIN`) متد `POST /Services/Retail/RetailAuthenticationService.svc/CashierLogin` فراخوانی می‌شود تا نشست صندوق فعال شود. خطاهای هدر `ERROR_MESSAGE` (Base64 UTF-8) نیز رمزگشایی می‌شوند.
- در حالت پیش‌فرض (`Rahkaran:UseRetailSalesOrderApi=true`)، به جای سرویس قدیمی SLS، سرویس یکپارچه خرده‌فروشی `POST /Retail/Api/RetailDocuments/SalesOrderService.svc/saveSalesOrder` صدا زده می‌شود که همزمان سفارش کیک، سیاست پیش‌دریافت ۴۷ (`50%`) و رسیدهای بیعانه (`Cash` / `EReceipt`) را ثبت می‌کند.
- در حالت `Rahkaran:UseRetailSalesOrderApi=false`، مسیر قدیمی `PlaceSaleRequestInPendingState` همچنان قابل استفاده است.
- شناسه‌های واقعی آزمایش‌شده روی `padidehcnf.rahkaran.ir` (انبار ۵، حوزه فروش ۴، الگوی سند ۴، نوع سند ۲، سیاست تسویه ۲، سیاست پیش‌دریافت ۴۷ با ۵۰٪):
  - `484` (کد `600048` — کیک خامه ای سفید، واحد `2`)
  - `522` (کد `600086` — کیک سفارشی خامه ای، واحد `2`)
  - `520` / `521` (کد `600084` / `600085` — نیمه فوندانت / فوندانت، واحد `2`)
- رسیدهای بیعانه به صورت خودکار از `OrderCashPayments` (`Cash`) و تراکنش‌های موفق POS (`EReceipt` شامل `bankId`, `bankAccountId`, `type=2`, `trackingNumber`, `transactionNumber`, `terminalNumber`) ساخته می‌شوند.
- هر پاسخ ناموفق، Timeout یا پاسخ فاقد شناسه معتبر به `NeedsReview` می‌رود و Retry خودکار انجام نمی‌شود تا از ثبت تکراری جلوگیری شود.
