using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.ViewModels.UserManagement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.Admin)]
public sealed class UserManagementController(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    SignInManager<ApplicationUser> signInManager,
    CakeOrdersDbContext db) : Controller
{
    private bool IsSuperAdmin => User.IsInRole(AppRoles.SuperAdmin);

    private string[] AssignableRoles => IsSuperAdmin
        ? [AppRoles.User, AppRoles.OrderManager, AppRoles.Admin]
        : [AppRoles.User, AppRoles.OrderManager];

    private bool CanManageAccount(IList<string> roles) =>
        !roles.Contains(AppRoles.SuperAdmin) && (IsSuperAdmin || !roles.Contains(AppRoles.Admin));

    private static string PrimaryRole(IList<string> roles) => roles.Contains(AppRoles.SuperAdmin)
        ? AppRoles.SuperAdmin
        : roles.Contains(AppRoles.Admin) ? AppRoles.Admin : roles.FirstOrDefault() ?? AppRoles.User;

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var users = await userManager.Users
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync();

        var result = new List<UserListItemViewModel>();
        foreach (var user in users)
        {
            var roles = await userManager.GetRolesAsync(user);
            var primaryRole = PrimaryRole(roles);
            var isWorkshopMember = user.WorkshopId.HasValue;

            var canManageThisAccount = CanManageAccount(roles);
            var badges = new List<string>();
            if (primaryRole == AppRoles.User && !isWorkshopMember)
            {
                if (user.CanEditOrders) badges.Add("ویرایش سفارش");
                if (user.CanCancelOrders) badges.Add("لغو سفارش");
                if (user.CanManuallyConfirmOrders) badges.Add("تأیید دستی");
                if (user.CanViewReports) badges.Add("گزارش‌ها و مالی");
                if (user.CanManageCustomers) badges.Add("مشتریان");
                if (user.CanPrintOrderSlip) badges.Add("چاپ برگه");
            }
            else if (primaryRole == AppRoles.OrderManager)
            {
                badges.Add("مشاهدهٔ سفارش‌ها و تنظیم چاپ کارگاه");
            }

            result.Add(new UserListItemViewModel
            {
                Id = user.Id,
                DisplayName = user.DisplayName,
                UserName = user.UserName ?? string.Empty,
                Email = user.Email,
                PhoneNumber = user.PhoneNumber,
                Role = AppRoles.GetTitle(primaryRole, isWorkshopMember),
                RoleCode = primaryRole,
                IsWorkshopMember = isWorkshopMember,
                IsActive = user.IsActive,
                CanManageThisAccount = canManageThisAccount,
                PermissionBadges = badges,
                CreatedAtUtc = user.CreatedAtUtc
            });
        }

        return View(result);
    }

    [HttpGet]
    public IActionResult Create(string? role)
    {
        ViewBag.CanAssignAdmin = IsSuperAdmin;
        return View(new CreateUserViewModel
        {
            Role = role is not null && AssignableRoles.Contains(role, StringComparer.Ordinal) ? role : AppRoles.User
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateUserViewModel model)
    {
        ViewBag.CanAssignAdmin = IsSuperAdmin;

        if (!ModelState.IsValid)
            return View(model);

        var allowedRoles = AssignableRoles;

        if (!allowedRoles.Contains(model.Role, StringComparer.Ordinal))
        {
            ModelState.AddModelError(nameof(model.Role), "نقش انتخاب‌شده معتبر نیست یا خارج از سطح دسترسی شماست.");
            return View(model);
        }

        if (!await roleManager.RoleExistsAsync(model.Role))
        {
            ModelState.AddModelError(nameof(model.Role), "نقش انتخاب‌شده در سامانه تعریف نشده است.");
            return View(model);
        }

        var isSpecialist = model.Role == AppRoles.User;
        var user = new ApplicationUser
        {
            DisplayName = model.DisplayName.Trim(),
            UserName = model.UserName.Trim(),
            Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(model.PhoneNumber) ? null : model.PhoneNumber.Trim(),
            IsActive = true,
            CanManuallyConfirmOrders = isSpecialist && model.CanManuallyConfirmOrders,
            CanCancelOrders = isSpecialist && model.CanCancelOrders,
            CanEditOrders = !isSpecialist || model.CanEditOrders,
            CanViewReports = !isSpecialist || model.CanViewReports,
            CanManageCustomers = !isSpecialist || model.CanManageCustomers,
            CanPrintOrderSlip = !isSpecialist || model.CanPrintOrderSlip,
            CreatedAtUtc = DateTime.UtcNow
        };

        await using var transaction = await db.Database.BeginTransactionAsync();
        var createResult = await userManager.CreateAsync(user, model.Password);
        if (!createResult.Succeeded)
        {
            foreach (var error in createResult.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View(model);
        }

        var roleResult = await userManager.AddToRoleAsync(user, model.Role);
        if (!roleResult.Succeeded)
        {
            foreach (var error in roleResult.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View(model);
        }

        await transaction.CommitAsync();
        TempData["SuccessMessage"] = "کاربر جدید با موفقیت ایجاد شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(string id)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
            return NotFound();

        var targetRoles = await userManager.GetRolesAsync(user);
        if (!CanManageAccount(targetRoles))
            return Forbid();

        var currentUserId = userManager.GetUserId(User);
        if (user.Id == currentUserId)
        {
            TempData["ErrorMessage"] = "امکان غیرفعال‌کردن حساب کاربری خودتان وجود ندارد.";
            return RedirectToAction(nameof(Index));
        }

        if (user.IsActive && targetRoles.Contains(AppRoles.Admin))
        {
            var activeAdmins = (await userManager.GetUsersInRoleAsync(AppRoles.Admin))
                .Count(x => x.IsActive);
            if (activeAdmins <= 1)
            {
                TempData["ErrorMessage"] = "امکان غیرفعال‌کردن آخرین مدیر فعال سامانه وجود ندارد.";
                return RedirectToAction(nameof(Index));
            }
        }

        user.IsActive = !user.IsActive;
        user.UpdatedAtUtc = DateTime.UtcNow;

        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            TempData["ErrorMessage"] = string.Join("، ", result.Errors.Select(x => x.Description));
            return RedirectToAction(nameof(Index));
        }

        await userManager.UpdateSecurityStampAsync(user);
        TempData["SuccessMessage"] = user.IsActive
            ? "حساب کاربر با موفقیت فعال شد."
            : "حساب کاربر با موفقیت غیرفعال شد.";

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> ResetPassword(string id)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
            return NotFound();

        if (!CanManageAccount(await userManager.GetRolesAsync(user)))
            return Forbid();

        return View(new ResetUserPasswordViewModel
        {
            UserId = user.Id,
            DisplayName = user.DisplayName
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(ResetUserPasswordViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var user = await userManager.FindByIdAsync(model.UserId);
        if (user is null)
            return NotFound();

        if (!CanManageAccount(await userManager.GetRolesAsync(user)))
            return Forbid();

        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, token, model.NewPassword);

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            model.DisplayName = user.DisplayName;
            return View(model);
        }

        await userManager.UpdateSecurityStampAsync(user);
        TempData["SuccessMessage"] = $"رمز عبور حساب «{user.DisplayName}» با موفقیت بازنشانی شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
            return NotFound();

        var roles = await userManager.GetRolesAsync(user);
        var primaryRole = PrimaryRole(roles);

        if (!CanManageAccount(roles))
            return Forbid();

        ViewBag.CanAssignAdmin = IsSuperAdmin;

        var model = new EditUserViewModel
        {
            Id = user.Id,
            DisplayName = user.DisplayName,
            UserName = user.UserName ?? string.Empty,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            Role = primaryRole,
            IsActive = user.IsActive,
            CanManuallyConfirmOrders = user.CanManuallyConfirmOrders,
            CanCancelOrders = user.CanCancelOrders,
            CanEditOrders = user.CanEditOrders,
            CanViewReports = user.CanViewReports,
            CanManageCustomers = user.CanManageCustomers,
            CanPrintOrderSlip = user.CanPrintOrderSlip,
            CanConfigureSpecialistPermissions = primaryRole == AppRoles.User && user.WorkshopId is null,
            CanChangeRole = true
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(EditUserViewModel model)
    {
        ViewBag.CanAssignAdmin = IsSuperAdmin;

        var user = await userManager.FindByIdAsync(model.Id);
        if (user is null)
            return NotFound();

        var currentRoles = await userManager.GetRolesAsync(user);
        if (!CanManageAccount(currentRoles))
            return Forbid();

        model.CanChangeRole = true;
        model.CanConfigureSpecialistPermissions = model.Role == AppRoles.User && user.WorkshopId is null;

        if (!ModelState.IsValid)
            return View(model);

        var allowedRoles = AssignableRoles;

        if (!allowedRoles.Contains(model.Role, StringComparer.Ordinal))
        {
            ModelState.AddModelError(nameof(model.Role), "نقش انتخاب‌شده معتبر نیست.");
            return View(model);
        }

        if (!await roleManager.RoleExistsAsync(model.Role))
        {
            ModelState.AddModelError(nameof(model.Role), "نقش انتخاب‌شده در سامانه تعریف نشده است.");
            return View(model);
        }

        var currentUserId = userManager.GetUserId(User);
        if (user.Id == currentUserId && !model.IsActive)
        {
            ModelState.AddModelError(nameof(model.IsActive), "امکان غیرفعال‌کردن حساب خودتان وجود ندارد.");
            return View(model);
        }

        var wasAdmin = currentRoles.Contains(AppRoles.Admin);
        if (wasAdmin && user.IsActive && (!model.IsActive || model.Role != AppRoles.Admin))
        {
            var activeAdmins = (await userManager.GetUsersInRoleAsync(AppRoles.Admin))
                .Count(x => x.IsActive);
            if (activeAdmins <= 1)
            {
                ModelState.AddModelError(string.Empty, "تغییر نقش یا غیرفعال‌کردن آخرین مدیر فعال مجاز نیست.");
                return View(model);
            }
        }

        if (user.WorkshopId.HasValue && model.Role is AppRoles.Admin or AppRoles.OrderManager)
        {
            ModelState.AddModelError(nameof(model.Role), "کاربر عضو کارگاه را نمی‌توان به مدیر سیستم یا مسئول سفارشات تغییر نقش داد؛ ابتدا عضویت کارگاه را حذف کنید.");
            return View(model);
        }

        user.DisplayName = model.DisplayName.Trim();
        user.UserName = model.UserName.Trim();
        user.Email = string.IsNullOrWhiteSpace(model.Email) ? null : model.Email.Trim();
        user.PhoneNumber = string.IsNullOrWhiteSpace(model.PhoneNumber) ? null : model.PhoneNumber.Trim();
        user.IsActive = model.IsActive;

        var isSpecialist = model.Role == AppRoles.User && user.WorkshopId is null;
        if (isSpecialist)
        {
            user.CanManuallyConfirmOrders = model.CanManuallyConfirmOrders;
            user.CanCancelOrders = model.CanCancelOrders;
            user.CanEditOrders = model.CanEditOrders;
            user.CanViewReports = model.CanViewReports;
            user.CanManageCustomers = model.CanManageCustomers;
            user.CanPrintOrderSlip = model.CanPrintOrderSlip;
        }
        else
        {
            user.CanManuallyConfirmOrders = false;
            user.CanCancelOrders = false;
            user.CanEditOrders = true;
            user.CanViewReports = false;
            user.CanManageCustomers = true;
            user.CanPrintOrderSlip = true;
        }

        user.UpdatedAtUtc = DateTime.UtcNow;

        await using var transaction = await db.Database.BeginTransactionAsync();
        var updateResult = await userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            foreach (var error in updateResult.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return View(model);
        }

        if (!currentRoles.Contains(model.Role))
        {
            if (currentRoles.Count > 0)
            {
                var removeResult = await userManager.RemoveFromRolesAsync(user, currentRoles);
                if (!removeResult.Succeeded)
                {
                    TempData["ErrorMessage"] = "تغییر نقش انجام نشد و اطلاعات کاربر ذخیره نشد.";
                    return RedirectToAction(nameof(Index));
                }
            }

            var addResult = await userManager.AddToRoleAsync(user, model.Role);
            if (!addResult.Succeeded)
            {
                TempData["ErrorMessage"] = "تخصیص نقش انجام نشد و اطلاعات کاربر ذخیره نشد.";
                return RedirectToAction(nameof(Index));
            }
        }

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        if (!stampResult.Succeeded)
        {
            TempData["ErrorMessage"] = "به‌روزرسانی حساب انجام نشد. دوباره تلاش کنید.";
            return RedirectToAction(nameof(Index));
        }

        await transaction.CommitAsync();
        if (user.Id == currentUserId)
            await signInManager.RefreshSignInAsync(user);

        TempData["SuccessMessage"] = "اطلاعات و دسترسی‌های کاربر با موفقیت ویرایش شد.";
        return RedirectToAction(nameof(Index));
    }
}
