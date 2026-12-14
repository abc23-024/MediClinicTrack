using System.Xml.Linq;
using MediClinicTrack.Data;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class DatabaseKeyRepositoryTests
{
    [Fact]
    public void IndependentProvidersCanReadTheSameProtectedText()
    {
        var database = Guid.NewGuid().ToString();
        var databaseRoot = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(database, databaseRoot).Options;
        using var writer = BuildProvider(options);
        using var reader = BuildProvider(options);

        AssertSharedKeys(writer, reader);
    }

    [MySqlFact]
    public async Task IndependentProvidersShareKeysOnTheMigratedMySqlSchema()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection)).Options;
        await using var db = new ApplicationDbContext(options);
        try
        {
            await db.Database.MigrateAsync();
            using var writer = BuildProvider(options);
            using var reader = BuildProvider(options);
            AssertSharedKeys(writer, reader);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static void AssertSharedKeys(IServiceProvider writer, IServiceProvider reader)
    {
        const string reason = "Synthetic reason for visit";
        const string note = "Synthetic request for a morning slot";
        var sharedReason = Protector(writer, ApplicationDbContext.ReasonProtectionPurpose).Protect(reason);
        var sharedNote = Protector(writer, ApplicationDbContext.FollowUpNoteProtectionPurpose).Protect(note);

        Assert.Equal(reason, Protector(reader, ApplicationDbContext.ReasonProtectionPurpose).Unprotect(sharedReason));
        Assert.Equal(note, Protector(reader, ApplicationDbContext.FollowUpNoteProtectionPurpose).Unprotect(sharedNote));

        XElement key = Assert.Single(reader.GetRequiredService<DatabaseKeyRepository>().GetAllElements());
        Assert.Equal("key", key.Name.LocalName);
    }

    private static IDataProtector Protector(IServiceProvider services, string purpose) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose);

    private static ServiceProvider BuildProvider(DbContextOptions<ApplicationDbContext> options)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(provider => new ApplicationDbContext(options,
            provider.GetRequiredService<IDataProtectionProvider>()));
        services.AddDataProtection().SetApplicationName("MediClinicTrack");
        services.AddSingleton<DatabaseKeyRepository>();
        services.AddOptions<KeyManagementOptions>()
            .Configure<DatabaseKeyRepository>((keyOptions, repository) => keyOptions.XmlRepository = repository);
        return services.BuildServiceProvider(validateScopes: true);
    }
}
