# Dispatcher سفارش فروش خرده‌فروشی و درخواست فروش راهکاران (Retail API + Legacy Outbox)

## رفتار اجرایی
- درخواست/سفارش فروش فقط از رکورد Outbox ایجاد می‌شود؛ Outbox در همان تراکنش تغییر وضعیت سفارش به `Confirmed` درج می‌شود.
- سه مسیر تأیید دستی، دریافت کامل بیعانه نقدی و تأیید قطعی پرداخت کارت‌خوان از Enqueuer مشترک استفاده می‌کنند.
- احراز هویت عمومی با لاگین RSA (`AuthenticationService.svc/session` و `login` و بررسی `GetAllCashes`) انجام می‌شود. کلاینت Retail در صورت تنظیم `Rahkaran:MachineName` (پیش‌فرض `IT-ADMIN`) برای فعال‌سازی صندوق، جداگانه `POST /Services/Retail/RetailAuthenticationService.svc/CashierLogin` را فراخوانی می‌کند. نام باید با صندوق پیکربندی‌شده در راهکاران مطابقت داشته باشد. خطاهای هدر `ERROR_MESSAGE` (Base64 UTF-8) رمزگشایی می‌شوند.
- در حالت پیش‌فرض (`Rahkaran:UseRetailSalesOrderApi=true`)، به جای سرویس قدیمی SLS، سرویس یکپارچه خرده‌فروشی `POST /Retail/Api/RetailDocuments/SalesOrderService.svc/saveSalesOrder` صدا زده می‌شود که همزمان سفارش کیک، سیاست پیش‌دریافت ۴۷ (`50%`) و رسیدهای بیعانه (`Cash` / `EReceipt`) را ثبت می‌کند.
- در حالت `Rahkaran:UseRetailSalesOrderApi=false`، مسیر قدیمی `PlaceSaleRequestInPendingState` همچنان قابل استفاده است و قبل از ارسال منتظر تکمیل رسیدهای بیعانه در `RahkaranReceiptOutbox` می‌ماند.
- مشتریان سامانه در جدول داخلی `Customers` نگهداری و با راهکاران همگام‌سازی می‌شوند (`Customers/SyncFromRahkaran` و صفحه مدیریت مشتریان `/Customers`). در حالت Retail در صورت فعال بودن `Rahkaran:RetailAutoCreateCustomer` و نداشتن تطبیق چندگانه، ایجاد خودکار مشتری نیز از طریق `Retail/Api/Structure/CustomerService.svc/Customer` پشتیبانی می‌شود.
- شناسه‌های واقعی آزمایش‌شده روی `padidehcnf.rahkaran.ir` (انبار ۵، حوزه فروش ۴، الگوی سند ۴، نوع سند ۲، سیاست تسویه ۲، سیاست پیش‌دریافت ۴۷ با ۵۰٪):
  - `484` (کد `600048` — کیک خامه ای سفید، واحد `2`)
  - `522` (کد `600086` — کیک سفارشی خامه ای، واحد `2`)
  - `520` / `521` (کد `600084` / `600085` — نیمه فوندانت / فوندانت، واحد `2`)
- رسیدهای بیعانه در حالت Retail به صورت خودکار از `OrderCashPayments` (`Cash`) و تراکنش‌های موفق POS (`EReceipt` شامل `bankId`, `bankAccountId`, `type=2`, `trackingNumber`, `transactionNumber`, `terminalNumber`) ساخته می‌شوند.
- هر پاسخ ناموفق، Timeout، قطع برنامه در حین پردازش یا پاسخ فاقد شناسه معتبر به `NeedsReview` می‌رود و Retry خودکار انجام نمی‌شود تا از ثبت تکراری جلوگیری شود.
