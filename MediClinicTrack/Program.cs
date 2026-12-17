using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MediClinicTrack.Data;
using MediClinicTrack.Security;

const string applicationName = "MediClinicTrack";
const string transferCommand = "--transfer-local-protected-text";
var transferLocalText = args.Contains(transferCommand, StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != transferCommand).ToArray());

// 1. Database Setup (MySQL)
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));

// Keep the application name and purposes stable so instances can share protected data.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName(applicationName);
if (builder.Environment.IsEnvironment("Testing"))
{
    dataProtection.UseEphemeralDataProtectionProvider();
}
else
{
    builder.Services.AddSingleton<DatabaseKeyRepository>();
    builder.Services.AddOptions<KeyManagementOptions>()
        .Configure<DatabaseKeyRepository>((options, repository) => options.XmlRepository = repository);

    var certificatePath = builder.Configuration["DataProtection:CertificatePath"];
    if (!EF.IsDesignTime && !builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(certificatePath))
        throw new InvalidOperationException(
            $"DataProtection:CertificatePath is required in the {builder.Environment.EnvironmentName} environment.");

    if (!string.IsNullOrWhiteSpace(certificatePath))
    {
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
            builder.Configuration["DataProtection:CertificatePassword"]);
        dataProtection.ProtectKeysWithCertificate(certificate);
    }
}

// 2. Identity (ApplicationUser + roles, email confirmation off)
builder.Services.AddDefaultIdentity<ApplicationUser>(o => o.SignIn.RequireConfirmedAccount = false)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddUserManager<AppUserManager>()
    .AddSignInManager<AppSignInManager>()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>()
    .AddPasswordValidator<CommonPasswordValidator>()    // US07-2
    .AddTokenProvider<SetPasswordTokenProvider>(SetPasswordTokenProvider.ProviderName);

// New staff "set your password" links: valid 15 minutes, one use (see SetPasswordTokenProvider).
builder.Services.Configure<SetPasswordTokenProviderOptions>(o =>
{
    o.Name = SetPasswordTokenProvider.ProviderName;
    o.TokenLifespan = TimeSpan.FromMinutes(15);
});

// US06-5 / US07-3 / US08-2: re-check the user on every request, so a role change,
// deactivation or logout takes effect at the next request instead of after 30 minutes.
builder.Services.Configure<SecurityStampValidatorOptions>(o =>
    o.ValidationInterval = TimeSpan.Zero);

// US07 / US01 acceptance criteria: password, lockout and account rules
builder.Services.Configure<IdentityOptions>(o =>
{
    o.Password.RequiredLength = 10;
    o.Password.RequireNonAlphanumeric = false;
    o.Lockout.MaxFailedAccessAttempts = 5;
    o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    o.Lockout.AllowedForNewUsers = true;
    o.User.RequireUniqueEmail = true;
});

// Session: 30-minute sliding expiry, cookie only sent over HTTPS
builder.Services.ConfigureApplicationCookie(o =>
{
    o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    o.SlidingExpiration = true;
    o.Cookie.HttpOnly = true;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});

// Password-reset links expire after 60 minutes
builder.Services.Configure<DataProtectionTokenProviderOptions>(o =>
    o.TokenLifespan = TimeSpan.FromMinutes(60));

// US07: bcrypt instead of the default PBKDF2 hasher
builder.Services.AddScoped<IPasswordHasher<ApplicationUser>, BcryptPasswordHasher>();

// App services (rules and queries live here, not in controllers)
builder.Services.AddScoped<MediClinicTrack.Services.AdminDashboardService>();
builder.Services.AddScoped<MediClinicTrack.Services.StaffDashboardService>();
builder.Services.AddScoped<MediClinicTrack.Services.ManagerReportService>();
builder.Services.AddScoped<MediClinicTrack.Services.ManagerReportDetailsService>();
builder.Services.AddScoped<MediClinicTrack.Services.ManagerReportPageService>();
builder.Services.AddScoped<MediClinicTrack.Services.FollowUpReportService>();
builder.Services.AddScoped<MediClinicTrack.Services.PractitionerPerformanceService>();
builder.Services.AddScoped<MediClinicTrack.Services.AppointmentOutcomesReportService>();
builder.Services.AddScoped<MediClinicTrack.Services.ReportCsvExportService>();
builder.Services.AddScoped<MediClinicTrack.Services.PatientRegistrationService>();
builder.Services.AddScoped<MediClinicTrack.Services.StaffAccountService>();
builder.Services.AddScoped<MediClinicTrack.Services.AuditService>();
builder.Services.AddScoped<MediClinicTrack.Services.PractitionerService>();
builder.Services.AddSingleton<MediClinicTrack.Services.AccessMatrixService>();

// US04: Clinic time, appointment scheduling and booking services.
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);

builder.Services.AddSingleton<MediClinicTrack.Services.ClinicTime>();

builder.Services.AddScoped<MediClinicTrack.Services.SlotService>();

builder.Services.AddScoped<MediClinicTrack.Services.ScheduleService>();

builder.Services.AddScoped<MediClinicTrack.Services.TriageService>();

builder.Services.AddScoped<MediClinicTrack.Services.BookingService>();
// US05 tasks 5.2/5.3: confirm a request into an appointment (uses BookingService).
builder.Services.AddScoped<MediClinicTrack.Services.ConfirmationService>();

// US02: Patient appointment requests.
builder.Services.AddScoped<MediClinicTrack.Services.AppointmentRequestService>();

// US05 (5.4): the patient's own dashboard.
builder.Services.AddScoped<MediClinicTrack.Services.PatientDashboardService>();
// Task B2: the clinician's "My day".
builder.Services.AddScoped<MediClinicTrack.Services.ClinicianDayService>();
// Tasks C1-C3: follow-ups.
builder.Services.AddScoped<MediClinicTrack.Services.FollowUpService>();
builder.Services.AddScoped<MediClinicTrack.Services.FollowUpBookingService>();
// Task A4: reception moves an appointment to another free slot.
builder.Services.AddScoped<MediClinicTrack.Services.ReschedulingService>();
// Reception: find a patient (phone or walk-in) before booking for them.
builder.Services.AddScoped<MediClinicTrack.Services.PatientSearchService>();

// A3: Receptionist appointment cancellation.
builder.Services.AddScoped<MediClinicTrack.Services.AppointmentCancellationService>();

builder.Services.AddScoped<MediClinicTrack.Services.ManagerReportDetailsService>();
builder.Services.AddScoped<MediClinicTrack.Services.ReportFilterService>();

builder.Services.AddControllersWithViews();

var app = builder.Build();

if (transferLocalText)
{
    Environment.ExitCode = await LegacyProtectedTextTransfer.RunAsync(app.Services, applicationName);
    await app.DisposeAsync();
    return;
}

// Create roles and the first Admin. Skipped in tests so they run without MySQL.
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    await SeedData.InitialiseAsync(scope.ServiceProvider, app.Configuration);
    if (app.Environment.IsDevelopment())
        await DemoData.SeedAsync(scope.ServiceProvider, app.Configuration);
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseMiddleware<MustChangePasswordMiddleware>();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapRazorPages()
   .WithStaticAssets();

app.Run();

// Lets the test project (MediClinicTrack.Tests) start the app.
public partial class Program { }
