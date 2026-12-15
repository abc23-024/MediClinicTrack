using Microsoft.AspNetCore.Hosting;

namespace MediClinicTrack.Tests;

public class CertificateStartupTests
{
    [Theory]
    [InlineData("Production", "")]
    [InlineData("Staging", "   ")]
    [InlineData("ClinicDemo", "")]
    public void MissingCertificateStopsStartup(string environment, string path)
    {
        using var factory = new TestAppFactory().WithWebHostBuilder(builder =>
            builder.UseEnvironment(environment).UseSetting("DataProtection:CertificatePath", path));

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("DataProtection:CertificatePath", error.Message);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void CertificateIsOptionalInLocalEnvironments(string environment)
    {
        using var factory = new TestAppFactory().WithWebHostBuilder(builder =>
            builder.UseEnvironment(environment).UseSetting("DataProtection:CertificatePath", ""));
        using var client = factory.CreateClient();
    }
}
