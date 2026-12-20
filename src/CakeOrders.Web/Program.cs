using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Infrastructure.Rahkaran;
using CakeOrders.Web.Identity;
using CakeOrders.Web.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<CakeOrders.Web.Services.RahkaranDevelopmentLog>();
builder.Services.AddScoped<CakeOrders.Web.Services.IUserPermissionService, CakeOrders.Web.Services.UserPermissionService>();
builder.Services.AddScoped<CakeOrders.Web.Services.IUserNotificationService, CakeOrders.Web.Services.UserNotificationService>();
builder.Services.AddScoped<CakeOrders.Web.Services.IOrderProductionRoutingService, CakeOrders.Web.Services.OrderProductionRoutingService>();
builder.Services.AddHttpClient<CakeOrders.Web.Services.IMelliPayamakClient, CakeOrders.Web.Services.MelliPayamakClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddScoped<CakeOrders.Web.Services.INotificationDispatcherService, CakeOrders.Web.Services.NotificationDispatcherService>();
builder.Services.AddHostedService<CakeOrders.Web.Services.NotificationSchedulerWorker>();

builder.Services.AddScoped<CakeOrders.Web.Services.OrderNumberAllocator>();
builder.Services.AddScoped<CakeOrders.Web.Services.RahkaranProductPricing>();

builder.Services.AddControllersWithViews();
builder.Services.AddDbContext<CakeOrdersDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("CakeOrders")));

builder.Services.Configure<RahkaranOptions>(
    builder.Configuration.GetSection(RahkaranOptions.SectionName));

builder.Services.AddSingleton<System.Net.CookieContainer>();
builder.Services.AddDataProtection();
builder.Services.AddSingleton<CakeOrders.Web.Services.RahkaranCredentialStore>();
builder.Services.AddSingleton<IRahkaranCredentialSource>(services =>
    services.GetRequiredService<CakeOrders.Web.Services.RahkaranCredentialStore>());
builder.Services.AddSingleton<RahkaranAuthenticationSession>();
builder.Services.AddTransient<RahkaranAuthenticationHandler>();

// Every Rahkaran client shares the same CookieContainer and authenticated session.

builder.Services.AddHttpClient<IRahkaranReceiptClient, RahkaranReceiptClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));
})
    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services.AddHttpClient<IRahkaranDepositReceiptClient, RahkaranDepositReceiptClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));
})

    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services.AddHttpClient<IRahkaranCustomerClient, RahkaranCustomerClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));
    if (Uri.TryCreate(rahkaran.ServiceBaseUrl, UriKind.Absolute, out var baseAddress))
        client.BaseAddress = baseAddress.AbsoluteUri.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
})
    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services.AddHttpClient<IRahkaranRetailSalesOrderClient, RahkaranRetailSalesOrderClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));
    if (Uri.TryCreate(rahkaran.ServiceBaseUrl, UriKind.Absolute, out var baseAddress))
        client.BaseAddress = baseAddress.AbsoluteUri.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
})
    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services.AddHttpClient<IRahkaranSalesRequestClient, RahkaranSalesRequestClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));
    if (Uri.TryCreate(rahkaran.ServiceBaseUrl, UriKind.Absolute, out var baseAddress))
        client.BaseAddress = baseAddress.AbsoluteUri.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
})
    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services.AddHostedService<CakeOrders.Web.Services.RahkaranSalesRequestOutboxWorker>();
builder.Services.AddSingleton<CakeOrders.Web.Services.RahkaranReceiptOutboxWorker>();
builder.Services.AddHostedService(serviceProvider =>
    serviceProvider.GetRequiredService<CakeOrders.Web.Services.RahkaranReceiptOutboxWorker>());

builder.Services.AddHttpClient<IRahkaranMasterDataClient, RahkaranMasterDataClient>((serviceProvider, client) =>
{
    var rahkaran = serviceProvider.GetRequiredService<IOptions<RahkaranOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(rahkaran.TimeoutSeconds, 5, 120));

    if (Uri.TryCreate(rahkaran.ServiceBaseUrl, UriKind.Absolute, out var baseAddress))
        client.BaseAddress = baseAddress.AbsoluteUri.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/");
})
    .ConfigurePrimaryHttpMessageHandler(serviceProvider => new HttpClientHandler
    {
        CookieContainer = serviceProvider.GetRequiredService<System.Net.CookieContainer>(),
        UseCookies = true
    })
    .AddHttpMessageHandler<RahkaranAuthenticationHandler>();

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = false;
        options.User.AllowedUserNameCharacters =
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+";
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
        options.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<CakeOrdersDbContext>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

// SadadBridge uses a separate header-based scheme. The Identity cookie remains
// the default scheme for the MVC administration area.
builder.Services
    .AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, BridgeAuthenticationHandler>(
        BridgeAuthenticationDefaults.Scheme,
        _ => { });

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "CakeOrders.Admin";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.LoginPath = "/AdminAuth/Login";
    options.AccessDeniedPath = "/Home/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
});

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(BridgeAuthenticationDefaults.Policy, policy =>
    {
        policy.AddAuthenticationSchemes(BridgeAuthenticationDefaults.Scheme);
        policy.RequireAuthenticatedUser();
    });
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Events.OnValidatePrincipal = async context =>
    {
        await SecurityStampValidator.ValidatePrincipalAsync(context);

        if (context.Principal?.Identity?.IsAuthenticated != true)
            return;

        var userManager = context.HttpContext.RequestServices
            .GetRequiredService<UserManager<ApplicationUser>>();

        var user = await userManager.GetUserAsync(context.Principal);

        if (user is null || !user.IsActive)
        {
            context.RejectPrincipal();

            await context.HttpContext.SignOutAsync(
                IdentityConstants.ApplicationScheme);
        }
    };
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// Attribute-routed API controllers (SadadBridge).
app.MapControllers();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

if (args.Any(x =>
    string.Equals(x, "--bootstrap-admin",
        StringComparison.OrdinalIgnoreCase)))
{
    await AdminBootstrapper.RunAsync(app.Services);
    return;
}

try
{
    await AdminBootstrapper.EnsureRolesAsync(app.Services);
}
catch (Exception exception)
{
    app.Logger.LogWarning("Could not initialize application roles ({ErrorType}).", exception.GetType().Name);
}

app.Run();
