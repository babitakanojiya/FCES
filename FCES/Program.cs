using FCES.Data;
using FCES.Models.Admin;
using FCES.Repositories;
using FCES.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ✅ DB Context
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// ✅ MVC
builder.Services.AddControllersWithViews();

// ✅ Application services (Admin Dashboard, password hashing)
builder.Services.Configure<DashboardOptions>(builder.Configuration.GetSection("Dashboard"));
builder.Services.AddScoped<IAdminRepository, AdminRepository>();
builder.Services.AddSingleton<IPasswordService, PasswordService>();

// ✅ Certificate management, certificate generation (PDF) and email
//    SMTP password: set with user-secrets or the environment variable Smtp__Password (never in source code)
builder.Services.Configure<CompanyOptions>(builder.Configuration.GetSection("Company"));
builder.Services.Configure<CertificateOptions>(builder.Configuration.GetSection("Certificates"));
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.AddSingleton<IModuleSchema, ModuleSchema>();
builder.Services.AddScoped<ICertificateRepository, CertificateRepository>();
builder.Services.AddScoped<IContactRepository, ContactRepository>();
builder.Services.AddScoped<IEmailLogRepository, EmailLogRepository>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<IEmailTemplateService, EmailTemplateService>();
builder.Services.AddScoped<IEmailNotificationService, EmailNotificationService>();
builder.Services.AddSingleton<ICertificatePdfGenerator, CertificatePdfGenerator>();
builder.Services.AddSingleton<ICertificateFileStore, CertificateFileStore>();

// ✅ Automatic emails: registration confirmation, contact enquiry notification, certificate renewal reminder
builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection("Notifications"));
builder.Services.AddScoped<IAppEmailNotifications, AppEmailNotifications>();

// ✅ Keep login/antiforgery encryption keys in App_Data, so users stay signed in after the host restarts or redeploys
//    (App_Data is not part of the GitHub repository and is not overwritten by deployments)
builder.Services.AddDataProtection()
    .SetApplicationName("FCES")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys")));

// ✅ REQUIRED for Session
builder.Services.AddDistributedMemoryCache();

// ✅ Session Config
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

// ✅ Cookie Authentication (role is stored as a claim; [Authorize(Roles = "Admin")] checks it on the server)
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromMinutes(30);   // same as the session timeout
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// ✅ Error handling
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

// ✅ Basic security headers for every response
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});

app.UseStaticFiles();

app.UseRouting();

// ✅ IMPORTANT ORDER
app.UseSession();          // FIRST
app.UseAuthentication();   // SECOND
app.UseAuthorization();    // THIRD

// ✅ Routing
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
