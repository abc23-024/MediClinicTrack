using System.Net;
using MediClinicTrack.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediClinicTrack.Tests;

// Starts the real app for tests, with two changes:
// 1. "Testing" environment, so start-up seeding (roles, admin) is skipped.
// 2. A throwaway in-memory database instead of MySQL, so tests run on any
//    machine and in GitHub's build check without a database server.
public class TestAppFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = "MediClinicTrackTests-" + Guid.NewGuid();

    // Optional: pretend every request comes from this IP address. The test server sets none,
    // so tests of "who is allowed to forward headers" (tunnel links) need one.
    public IPAddress? RemoteIp { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            // Remove the app's MySQL set-up...
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();

            // ...and use an in-memory database instead.
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseInMemoryDatabase(_databaseName));

            if (RemoteIp is not null)
                services.AddTransient<IStartupFilter>(_ => new RemoteIpStartupFilter(RemoteIp));
        });
    }

    // The login cookie is HTTPS-only, so tests must talk HTTPS too.
    public HttpClient CreateHttpsClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
}

// Runs before the app's own middleware and sets the caller's IP address.
internal class RemoteIpStartupFilter : IStartupFilter
{
    private readonly IPAddress _ip;

    public RemoteIpStartupFilter(IPAddress ip) => _ip = ip;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = _ip;
            return nextMiddleware(context);
        });
        next(app);
    };
}
