using System.Xml.Linq;
using MediClinicTrack.Data;
using MediClinicTrack.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MediClinicTrack.Tests;

public class DatabaseKeyRepositoryTests
{
    [Fact]
    public void IndependentProvidersCanReadTheSameProtectedText()
    {
        var database = Guid.NewGuid().ToString();
        var databaseRoot = new InMemoryDatabaseRoot();
        void ConfigureDatabase(DbContextOptionsBuilder options) => options.UseInMemoryDatabase(database, databaseRoot);
        using var writer = BuildProvider(ConfigureDatabase);
        using var reader = BuildProvider(ConfigureDatabase);

        AssertSharedKeys(writer, reader);
    }

    [MySqlFact]
    public async Task IndependentProvidersShareKeysOnTheMigratedMySqlSchema()
    {
        var server = Environment.GetEnvironmentVariable(MySqlFactAttribute.EnvironmentVariable)!;
        var connection = $"{server.TrimEnd(';')};Database=mct_test_{Guid.NewGuid():N}";
        var version = ServerVersion.AutoDetect(connection);
        void ConfigureDatabase(DbContextOptionsBuilder options) => options.UseMySql(connection, version);
        using var writer = BuildProvider(ConfigureDatabase);
        using var reader = BuildProvider(ConfigureDatabase);
        await using var scope = writer.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        try
        {
            await db.Database.MigrateAsync();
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

    private static ServiceProvider BuildProvider(Action<DbContextOptionsBuilder> configureDatabase)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDefaultIdentity<ApplicationUser>().AddEntityFrameworkStores<ApplicationDbContext>();
        services.AddDbContext<ApplicationDbContext>(configureDatabase);
        services.AddDataProtection().SetApplicationName("MediClinicTrack");
        services.AddSingleton<DatabaseKeyRepository>();
        services.AddOptions<KeyManagementOptions>()
            .Configure<DatabaseKeyRepository>((keyOptions, repository) => keyOptions.XmlRepository = repository);
        return services.BuildServiceProvider(validateScopes: true);
    }
}
